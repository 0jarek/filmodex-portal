using Filmodex.Data;
using Npgsql;

namespace Filmodex.Worker.Vod;

/// <param name="DueAt">Termin odświeżenia. Null dla tytułu z kolejki.</param>
/// <param name="Lookup">O co pytać. Zapis zależy od usługi.</param>
/// <param name="Country">Kraj oferty, tylko dla TMDB.</param>
public sealed record Work(Guid MediaId, Guid? ScanId, DateTime? DueAt, string Lookup, string Country = "");

/// <summary>Coś wstrzymało pytania, zanim zapytanie wyszło. Tytuł wraca do kolejki bez utraty próby.</summary>
public sealed class PausedException : Exception;

/// <summary>
/// Kolejka tytułów jednej usługi: ręczne, bieżące, skany, części kolekcji, odświeżanie. Tytuł jest zajmowany przed pytaniem,
/// więc dwa workery nie zapytają o to samo, a po awarii zajęcie wygasa.
/// </summary>
/// <param name="checks">Tabela z wynikami i terminami następnych sprawdzeń.</param>
public abstract class TitleProcessor(
    NpgsqlDataSource catalog, SourceTables tables, string checks, SourceKey keys, TmdbLimiter limiter, SourceState state, ScanPlanner planner, ILogger logger)
{
    /// <summary>Po tylu nieudanych próbach tytuł ustępuje miejsca innym i wraca następnego dnia.</summary>
    private const int MaxAttempts = 3;

    /// <summary>Co ile szukać nowych tytułów.</summary>
    public TimeSpan PlanEvery { get; init; } = TimeSpan.FromSeconds(5);
    private long _planned;

    /// <summary>Nazwa limitu tempa.</summary>
    protected abstract string Limit { get; }

    protected virtual Task BeforePlanAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Zajmuje tytuł, którego wynik trzeba odświeżyć.</summary>
    protected abstract Task<Work?> RefreshAsync(CancellationToken cancellationToken);

    /// <summary>Pyta usługę o tytuł i zapisuje wynik.</summary>
    protected abstract Task FetchAsync(Work work, byte[]? key, SourceTurn turn, CancellationToken cancellationToken);

    /// <summary>Zdejmuje z kolejki tytuł, dla którego usługa kilka razy nie odpowiedziała, i ustala następny termin.</summary>
    protected abstract Task GiveUpAsync(Work work, int attempts, CancellationToken cancellationToken);

    /// <summary>Wybiera i sprawdza jeden tytuł.</summary>
    /// <returns>False, gdy teraz nie ma o co pytać.</returns>
    public async Task<bool> ProcessNextAsync(CancellationToken cancellationToken) =>
        await TakeAsync(cancellationToken) is { } work && await AskAsync(work, cancellationToken);

    public async Task<Work?> TakeAsync(CancellationToken cancellationToken)
    {
        if (_planned == 0 || Environment.TickCount64 - _planned >= PlanEvery.TotalMilliseconds)
        {
            await BeforePlanAsync(cancellationToken);
            await planner.PlanAsync(cancellationToken);
            _planned = Environment.TickCount64;
        }

        while (await state.MayAskAsync(cancellationToken))
        {
            // Skan wolniejszy niż ogólny limit ma własny termin. Dzień i godziny liczą się w strefie administratora.
            var queued = (await catalog.QueryAsync(
                $"""
                WITH ready AS MATERIALIZED (
                    SELECT scan_id FROM {tables.Scans} s CROSS JOIN LATERAL (SELECT now() AT TIME ZONE s.time_zone AS here) t
                    WHERE state = 'running' AND next_at <= now() AND (daily_limit IS NULL OR day IS DISTINCT FROM here::date OR day_count < daily_limit)
                        AND (hour_from IS NULL OR CASE WHEN hour_from < hour_to THEN extract(hour FROM here) >= hour_from AND extract(hour FROM here) < hour_to
                            ELSE extract(hour FROM here) >= hour_from OR extract(hour FROM here) < hour_to END)
                )
                UPDATE {tables.Queue} SET claimed_until = now() + interval '2 minutes' WHERE media_id = (
                    SELECT media_id FROM {tables.Queue} WHERE (claimed_until IS NULL OR claimed_until <= now()) AND (priority <> 3 OR scan_id IN (SELECT scan_id FROM ready))
                    ORDER BY priority, attempts, added_at, media_id LIMIT 1 FOR UPDATE SKIP LOCKED)
                RETURNING media_id, CASE WHEN priority = 3 THEN scan_id END
                """, row => (Id: row.GetGuid(0), Scan: row.Nullable<Guid?>(1)), cancellationToken)).FirstOrDefault();
            if (queued.Id == default) return await RefreshAsync(cancellationToken);

            var lookup = (await catalog.QueryAsync($"SELECT v.lookup FROM {tables.Titles} v JOIN catalog.media m USING (media_id) WHERE v.media_id = $1 AND (m.hidden_at IS NULL OR m.away)",
                row => row.Nullable<string>(0), cancellationToken, queued.Id)).FirstOrDefault();
            if (lookup is null)
            {
                await catalog.ExecuteAsync($"DELETE FROM {tables.Queue} WHERE media_id = $1", cancellationToken, queued.Id);
                continue;
            }

            if (queued.Scan is { } scan && await StepAsync(scan, first: true, cancellationToken) is null)
            {
                // Drugi worker był szybszy albo skan właśnie stanął.
                await ReleaseAsync(queued.Id, cancellationToken);
                return null;
            }

            return new Work(queued.Id, queued.Scan, null, lookup);
        }

        return null;
    }

    /// <summary>Rezerwuje w skanie termin zapytania. Pierwsze zapytanie o tytuł musi mieć go teraz, następne może poczekać.</summary>
    private async Task<TimeSpan?> StepAsync(Guid scan, bool first, CancellationToken cancellationToken)
    {
        var waits = await catalog.QueryAsync(
            $"""
            UPDATE {tables.Scans} SET next_at = greatest(clock_timestamp(), next_at) + CASE mode WHEN 'very_slow' THEN interval '10 seconds' WHEN 'slow' THEN interval '1 second' ELSE interval '0' END,
                recent = (recent || greatest(clock_timestamp(), next_at))[greatest(1, cardinality(recent) - 18):],
                day_count = CASE WHEN $2 THEN CASE WHEN day = (now() AT TIME ZONE time_zone)::date THEN day_count + 1 ELSE 1 END ELSE day_count END,
                day = CASE WHEN $2 THEN (now() AT TIME ZONE time_zone)::date ELSE day END
            WHERE scan_id = $1 AND (NOT $2 OR state = 'running' AND next_at <= clock_timestamp())
            RETURNING greatest(0, extract(epoch FROM recent[cardinality(recent)] - clock_timestamp()))::float8
            """, row => TimeSpan.FromSeconds(row.GetDouble(0)), cancellationToken, scan, first);
        return waits.Count == 0 ? null : waits[0];
    }

    /// <returns>False po błędzie całej usługi.</returns>
    public async Task<bool> AskAsync(Work work, CancellationToken cancellationToken)
    {
        async Task WaitAsync()
        {
            if (work.ScanId is { } scan && await StepAsync(scan, first: false, cancellationToken) is { } wait) await Task.Delay(wait, cancellationToken);
        }

        var asked = await new SourceGate(keys, limiter, state, tables.Service, Limit, logger).AskAsync((key, turn) => FetchAsync(work, key, turn, cancellationToken), WaitAsync, cancellationToken);
        if (asked == Asked.Unavailable) await RetryLaterAsync(work, cancellationToken);
        else if (asked != Asked.Done) await GiveBackAsync(work, cancellationToken);
        return asked == Asked.Done;
    }

    private Task ReleaseAsync(Guid mediaId, CancellationToken cancellationToken) =>
        catalog.ExecuteAsync($"UPDATE {tables.Queue} SET claimed_until = NULL WHERE media_id = $1", cancellationToken, mediaId);

    private Task GiveBackAsync(Work work, CancellationToken cancellationToken) => work.DueAt is { } due
        ? catalog.ExecuteAsync($"UPDATE {checks} SET next_check_at = $2, attempts = greatest(0, attempts - 1) WHERE media_id = $1", cancellationToken, work.MediaId, due)
        : ReleaseAsync(work.MediaId, cancellationToken);

    /// <summary>Jeden kłopotliwy tytuł nie może zatrzymać kolejki, więc idzie na jej koniec, a po trzech próbach z niej wypada.</summary>
    private async Task RetryLaterAsync(Work work, CancellationToken cancellationToken)
    {
        if (work.DueAt is not null) return; // Nowy termin już ma.
        var attempts = await catalog.QueryAsync($"UPDATE {tables.Queue} SET claimed_until = NULL, attempts = attempts + 1 WHERE media_id = $1 RETURNING attempts",
            row => row.GetInt32(0), cancellationToken, work.MediaId);
        if (attempts.Count == 0 || attempts[0] < MaxAttempts) return;
        await GiveUpAsync(work, attempts[0], cancellationToken);
    }
}
