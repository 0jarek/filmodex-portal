using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Plugin;

/// <summary>
/// Pierwszy import serwera. Kończy się po przetworzeniu pełnego przebiegu i przyjściu okładek. Stan wynika z bazy
/// i sprawdza go każde zapytanie pluginu lub otwarcie ekranu, więc restart w trakcie niczego nie gubi.
/// </summary>
public sealed class FirstImport(
    [FromKeyedServices(DbRole.Availability)] NpgsqlDataSource availability, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog)
{
    /// <param name="CompletedAt">Null także przy serwerach podłączonych, zanim portal zaczął to zapisywać.</param>
    public readonly record struct State(bool IsComplete, bool IsActive, DateTime? CompletedAt)
    {
        public string Name => IsComplete ? "complete" : "importing";
    }

    public async Task<State> ReadAsync(Guid instanceId, CancellationToken cancellationToken)
    {
        var (state, ranAt) = (await availability.QueryAsync(
            "SELECT is_initialized, is_active, initialized_at, last_run_at FROM availability.instances WHERE instance_id = $1",
            row => (new State(row.GetBoolean(0), row.GetBoolean(1), row.Nullable<DateTime?>(2)), row.Nullable<DateTime?>(3)), cancellationToken, instanceId)).FirstOrDefault();
        // last_run_at ustawia dopiero skończony przebieg bez nieudanych partii, także niepełny.
        if (state.IsComplete || !state.IsActive || ranAt is null) return state;

        // Okładka odrzucona ma wiersz bez danych, więc na nią nie czekamy. Po godzinie ciszy nie czekamy na żadną.
        var ready = (await catalog.QueryAsync(
            """
            SELECT count(*) = count(c.sha256) OR greatest($2, max(c.created_at)) < now() - interval '1 hour'
            FROM (SELECT DISTINCT cover_sha256 FROM catalog.media WHERE cover_instance_id = $1 AND cover_sha256 IS NOT NULL) m
            LEFT JOIN catalog.covers c ON c.sha256 = m.cover_sha256
            """, row => row.GetBoolean(0), cancellationToken, instanceId, ranAt)).Single();
        if (!ready) return state;
        await availability.ExecuteAsync(
            "UPDATE availability.instances SET is_initialized = true, initialized_at = now() WHERE instance_id = $1 AND NOT is_initialized", cancellationToken, instanceId);
        return state with { IsComplete = true, CompletedAt = DateTime.UtcNow };
    }
}
