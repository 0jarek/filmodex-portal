using Filmodex.Data;
using Npgsql;

namespace Filmodex.Worker.Vod;

/// <summary>Przerwy i zatrzymania pytań do jednej usługi, wspólne dla całej aplikacji.</summary>
public sealed class SourceState(NpgsqlDataSource catalog, SourceTables tables)
{
    private const int MaxFailures = 3;

    public async Task<bool> MayAskAsync(CancellationToken cancellationToken) => (await catalog.QueryAsync(
        $"SELECT enabled AND NOT paused AND (paused_until IS NULL OR paused_until <= now()) FROM {tables.Settings}", row => row.GetBoolean(0), cancellationToken)).Single();

    public async Task<bool> IsRateLimitedAsync(CancellationToken cancellationToken) => (await catalog.QueryAsync(
        $"SELECT coalesce(error = 'rate_limited' AND paused_until > now(), false) FROM {tables.Settings}", row => row.GetBoolean(0), cancellationToken)).Single();

    /// <summary>
    /// Odrzucony klucz blokuje wszystko, aż ktoś go poprawi. Po 429 bieżące zmiany ruszą same po podanym czasie.
    /// Skany w obu przypadkach czekają na administratora.
    /// </summary>
    public async Task StopAsync(SourceException problem, CancellationToken cancellationToken)
    {
        DateTime? resumeAt = null;
        if (problem.Message == SourceException.RateLimited)
            resumeAt = (await catalog.QueryAsync(
                $"""
                UPDATE {tables.Settings} SET error = $1, error_at = clock_timestamp(),
                    paused_until = CASE WHEN paused_until = 'infinity' THEN paused_until ELSE greatest(paused_until, now() + $2) END RETURNING now() + $2
                """, row => row.GetDateTime(0), cancellationToken, problem.Message, problem.RetryAfter)).Single();
        else
            await catalog.ExecuteAsync($"UPDATE {tables.Settings} SET error = $1, error_at = clock_timestamp(), paused_until = 'infinity'", cancellationToken, problem.Message);
        await StopScansAsync(problem.Message, resumeAt, cancellationToken);
    }

    /// <summary>
    /// Brak sieci lub błąd serwera: przerwa 10 i 30 sekund, a po trzeciej próbie skany stają. Bieżące zmiany próbują dalej, najwyżej co godzinę.
    /// Kilka zapytań w toku, które zawiodły razem, to jedna próba.
    /// </summary>
    public async Task FailAsync(DateTime startedAt, CancellationToken cancellationToken)
    {
        var failures = (await catalog.QueryAsync(
            $"""
            UPDATE {tables.Settings} SET failures = failures + 1, last_failure_at = clock_timestamp(), error = 'unavailable', error_at = clock_timestamp(),
                paused_until = CASE WHEN paused_until > now() + interval '1 hour' THEN paused_until
                    ELSE now() + CASE failures WHEN 0 THEN interval '10 seconds' WHEN 1 THEN interval '30 seconds'
                        ELSE least(interval '1 hour', interval '5 minutes' * power(2, least(failures - 2, 10))) END END
            WHERE last_failure_at IS NULL OR last_failure_at < $1
            RETURNING failures
            """, row => row.GetInt32(0), cancellationToken, startedAt)).FirstOrDefault();
        if (failures >= MaxFailures) await StopScansAsync(SourceException.Unavailable, null, cancellationToken);
    }

    /// <summary>Udana odpowiedź kasuje wcześniejszy błąd. Nie kasuje takiego, który przyszedł już po jej wysłaniu.</summary>
    public Task SucceedAsync(DateTime startedAt, CancellationToken cancellationToken) => catalog.ExecuteAsync(
        $"UPDATE {tables.Settings} SET error = NULL, paused_until = NULL, failures = 0 WHERE error IS NOT NULL AND error_at < $1", cancellationToken, startedAt);

    public Task KeyWorksAsync(CancellationToken cancellationToken) => catalog.ExecuteAsync(
        $"UPDATE {tables.Settings} SET error = NULL, paused_until = NULL, failures = 0 WHERE error IN ('invalid_key', 'account_blocked')", cancellationToken);

    private Task StopScansAsync(string reason, DateTime? resumeAt, CancellationToken cancellationToken) => tables.Scans is null ? Task.CompletedTask : catalog.ExecuteAsync(
        $"UPDATE {tables.Scans} SET state = 'stopped', reason = $1, stopped_at = now(), resume_at = $2, recent = '{{}}' WHERE state = 'running'",
        cancellationToken, reason, resumeAt);
}
