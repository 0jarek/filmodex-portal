using Filmodex.Data;
using Npgsql;

namespace Filmodex.Worker.Vod;

/// <summary>Jak sprawdzić klucz jednej usługi.</summary>
/// <param name="Limit">Nazwa limitu tempa.</param>
public sealed record KeyProbe(string Service, string Limit, SourceKey Keys, SourceState State, Func<string, SourceTurn, CancellationToken, Task> TestAsync);

/// <summary>Sprawdza klucz na życzenie administratora. Mieści się we wspólnym limicie.</summary>
public sealed class KeyTester([FromKeyedServices(DbRole.SecretsWorker)] NpgsqlDataSource secrets, TmdbLimiter limiter, IEnumerable<KeyProbe> probes)
{
    public async Task<bool> ProcessNextAsync(CancellationToken cancellationToken)
    {
        await secrets.ExecuteAsync("DELETE FROM integration.key_tests WHERE created_at < now() - interval '10 minutes'", cancellationToken);
        var test = (await secrets.QueryAsync(
            "SELECT test_id, is_saved, ciphertext, service FROM integration.key_tests WHERE finished_at IS NULL ORDER BY created_at LIMIT 1",
            row => (Id: row.GetGuid(0), IsSaved: row.GetBoolean(1), Ciphertext: row.Nullable<byte[]>(2), Service: row.GetString(3)), cancellationToken)).FirstOrDefault();
        if (test.Id == default) return false;

        var (_, limit, keys, state, testAsync) = probes.Single(probe => probe.Service == test.Service);
        var result = "works";
        try
        {
            // Po 429 nie wolno pytać nawet o klucz.
            if (await state.IsRateLimitedAsync(cancellationToken)) throw new SourceException(SourceException.RateLimited);
            var stored = await keys.StoredAsync(cancellationToken);
            var key = test.IsSaved ? keys.Open(stored) : keys.Open(test.Ciphertext, test.Id.ToString());
            await testAsync(key, async request =>
            {
                var slot = await limiter.EnterAsync(limit, cancellationToken);
                var success = false;
                try
                {
                    var reply = await request();
                    success = true;
                    return reply;
                }
                finally
                {
                    await limiter.LeaveAsync(slot, success);
                }
            }, cancellationToken);
            // Działający zapisany klucz kończy blokadę, na przykład gdy usługa odwiesiła konto.
            if (test.IsSaved) await state.KeyWorksAsync(cancellationToken);
        }
        catch (SourceException exception)
        {
            result = exception.Message;
            if (exception.RetryAfter > TimeSpan.Zero) await state.StopAsync(exception, cancellationToken);
        }

        await secrets.ExecuteAsync("UPDATE integration.key_tests SET result = $2, ciphertext = NULL, finished_at = now() WHERE test_id = $1", cancellationToken, test.Id, result);
        return true;
    }
}
