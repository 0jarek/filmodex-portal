using System.Text.Json;

namespace Filmodex.Worker.Vod;

/// <summary>Jak skończyło się pytanie. Paused: coś je wstrzymało, zanim wyszło. Stopped: usługa odmówiła i pytania stoją.</summary>
public enum Asked { Done, Paused, Unavailable, Stopped }

/// <summary>Wspólna droga każdego pytania do jednej usługi: limit tempa, przerwy i reakcja na błędy.</summary>
/// <param name="keys">Null, gdy usługa nie wymaga klucza.</param>
/// <param name="limit">Nazwa limitu tempa.</param>
public sealed class SourceGate(SourceKey? keys, TmdbLimiter limiter, SourceState state, string service, string limit, ILogger logger)
{
    /// <param name="fetch">Pyta usługę i zapisuje wynik.</param>
    /// <param name="beforeNext">Czekanie przed drugim i każdym następnym zapytaniem.</param>
    public async Task<Asked> AskAsync(Func<byte[]?, SourceTurn, Task> fetch, Func<Task>? beforeNext, CancellationToken cancellationToken)
    {
        var startedAt = DateTime.UtcNow;
        byte[]? stored = null;
        var requests = 0;
        async Task<JsonElement?> TurnAsync(Func<Task<JsonElement?>> request)
        {
            if (requests++ > 0 && beforeNext is not null) await beforeNext();
            var slot = await limiter.EnterAsync(limit, cancellationToken);
            var success = false;
            try
            {
                // W czasie czekania inne zapytanie mogło dostać odmowę.
                if (!await state.MayAskAsync(cancellationToken)) throw new PausedException();
                startedAt = slot.StartedAt;
                var reply = await request();
                success = true;
                return reply;
            }
            finally
            {
                await limiter.LeaveAsync(slot, success);
            }
        }

        try
        {
            stored = keys is null ? null : await keys.StoredAsync(cancellationToken);
            await fetch(stored, TurnAsync);
            await state.SucceedAsync(startedAt, cancellationToken);
            return Asked.Done;
        }
        catch (PausedException)
        {
            return Asked.Paused;
        }
        catch (SourceException problem)
        {
            logger.LogWarning("Nie udało się zapytać {Service}: {Error}", service.ToUpperInvariant(), problem.Message);
            if (problem.Message == SourceException.Unavailable)
            {
                await state.FailAsync(startedAt, cancellationToken);
                return Asked.Unavailable;
            }

            // Administrator mógł właśnie wpisać dobry klucz. Odmowa dla poprzedniego nie może go zablokować.
            if (problem.Message == SourceException.RateLimited || keys is null || SourceKey.Same(stored, await keys.StoredAsync(cancellationToken))) await state.StopAsync(problem, cancellationToken);
            return Asked.Stopped;
        }
    }
}
