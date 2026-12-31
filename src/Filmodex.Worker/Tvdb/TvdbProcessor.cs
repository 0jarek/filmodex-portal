using Filmodex.Data;
using Filmodex.Worker.Vod;
using Npgsql;

namespace Filmodex.Worker.Tvdb;

/// <summary>
/// Listy sezonów i odcinków z TVDB. Raz pobrana lista zakończonego serialu sama już nie wraca, a o trwający portal pyta, gdy dane są stare,
/// i zwykle tylko o to, czy coś się zmieniło. To, czy odcinek był już wyemitowany, wynika z daty, więc nie wymaga zapytań.
/// </summary>
public sealed class TvdbProcessor(
    NpgsqlDataSource catalog, SourceKey keys, SourceKey pin, TvdbClient tvdb, TmdbLimiter limiter, SourceState state, ScanPlanner planner, ILogger<TvdbProcessor> logger)
    : TitleProcessor(catalog, SourceTables.Tvdb, "catalog.tvdb_checks", keys, limiter, state, planner, logger)
{
    private readonly NpgsqlDataSource _catalog = catalog;
    private readonly SourceKey _keys = keys;

    protected override string Limit => TmdbLimiter.Tvdb;

    /// <summary>Bez zapisanego klucza portal nie pyta TVDB o nic i nie pokazuje jego danych.</summary>
    protected override async Task BeforePlanAsync(CancellationToken cancellationToken)
    {
        var hasKey = await _keys.StoredAsync(cancellationToken) is not null;
        await _catalog.ExecuteAsync("UPDATE catalog.tvdb_settings SET enabled = $1 WHERE enabled <> $1", cancellationToken, hasKey);
    }

    private const string Next = "ORDER BY c.next_check_at LIMIT 1 FOR UPDATE OF c SKIP LOCKED";
    private const string Due = """
        SELECT c.media_id FROM catalog.tvdb_checks c JOIN catalog.tvdb t ON t.media_id = c.media_id AND t.lookup = c.lookup
        JOIN catalog.media m ON m.media_id = c.media_id AND m.hidden_at IS NULL
        WHERE c.next_check_at <= now() AND NOT EXISTS (SELECT FROM catalog.tvdb_queue q WHERE q.media_id = c.media_id)
        """;

    protected override async Task<Work?> RefreshAsync(CancellationToken cancellationToken) => (await _catalog.QueryAsync(
        $"""
        UPDATE catalog.tvdb_checks SET attempts = attempts + 1, next_check_at = now() + least(interval '1 day', interval '10 minutes' * power(3, least(attempts, 10)))
        WHERE media_id = coalesce(({Due} AND catalog.is_used(c.media_id) {Next}), ({Due} {Next}))
        RETURNING media_id, old.next_check_at, lookup
        """, row => new Work(row.GetGuid(0), null, row.GetDateTime(1), row.GetString(2)), cancellationToken)).FirstOrDefault();

    protected override async Task FetchAsync(Work work, byte[]? key, SourceTurn turn, CancellationToken cancellationToken)
    {
        // Klucz właśnie usunięto. To nie jest błąd usługi.
        if (key is null) throw new PausedException();
        // Ręczna prośba i raz na jakiś czas zwykłe sprawdzenie pobierają całość, bo dokumentacja nie mówi, jakie zmiany TVDB zauważa.
        var since = work.DueAt is null ? null : (await _catalog.QueryAsync(
            "SELECT checked_at - interval '10 minutes' FROM catalog.tvdb_checks WHERE media_id = $1 AND lookup = $2 AND found AND checked_at IS NOT NULL AND full_at > now() - interval '60 days'",
            row => (DateTime?)row.GetDateTime(0), cancellationToken, work.MediaId, work.Lookup)).FirstOrDefault();
        var code = await pin.StoredAsync(cancellationToken) is { } stored ? pin.Open(stored) : null;
        await SaveAsync(work, await tvdb.FindAsync(work.Lookup, since, _keys.Open(key), code, turn, cancellationToken), cancellationToken);
    }

    protected override Task GiveUpAsync(Work work, int attempts, CancellationToken cancellationToken) => _catalog.ExecuteAsync(
        """
        WITH gone AS (DELETE FROM catalog.tvdb_queue WHERE media_id = $1)
        INSERT INTO catalog.tvdb_checks AS c (media_id, lookup, attempts, next_check_at, error) VALUES ($1, $2, $3, now() + interval '1 day', 'unavailable')
        ON CONFLICT (media_id) DO UPDATE SET lookup = excluded.lookup, attempts = excluded.attempts, next_check_at = excluded.next_check_at, error = excluded.error,
            checked_at = CASE WHEN c.lookup = excluded.lookup THEN c.checked_at END
        """, cancellationToken, work.MediaId, work.Lookup, attempts);

    private async Task SaveAsync(Work work, TvdbAnswer answer, CancellationToken cancellationToken)
    {
        await using var connection = await _catalog.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Odpowiedź na pytanie, które przestało być aktualne, odrzucamy. Tytuł zostaje w kolejce.
        var current = await transaction.QueryAsync("SELECT true FROM catalog.tvdb WHERE media_id = $1 AND lookup = $2", row => true, cancellationToken, work.MediaId, work.Lookup);
        if (current.Count == 0)
        {
            await transaction.ExecuteAsync("UPDATE catalog.tvdb_queue SET claimed_until = NULL WHERE media_id = $1", cancellationToken, work.MediaId);
            await transaction.CommitAsync(cancellationToken);
            return;
        }

        // Serial, który trwa, ma zapowiedziane odcinki albo jest nieznany, wraca, gdy dane będą stare. Śledzony co 4-5 dni. Losowo, żeby duży skan nie wracał jako fala.
        // Zakończony odświeży tylko ręczna prośba albo otwarcie strony ze starymi danymi.
        const string next = "now() + CASE WHEN catalog.is_tracked($1) THEN interval '4 days' + random() * interval '1 day' ELSE (SELECT make_interval(days => old_days) * (1 + random() / 3) FROM catalog.data_age) END";
        if (answer.IsUnchanged)
            await transaction.ExecuteAsync($"UPDATE catalog.tvdb_checks SET attempts = 0, error = NULL, checked_at = now(), next_check_at = {next} WHERE media_id = $1", cancellationToken, work.MediaId);
        else
        {
            var (series, today) = (answer.Series, DateOnly.FromDateTime(DateTime.UtcNow));
            var isOver = series?.Status == "Ended" && !series.Episodes.Any(episode => episode.AirDate >= today);
            var shown = await PremiereMoves.ShownAsync(transaction, work.MediaId, "tvdb", cancellationToken);
            await transaction.ExecuteAsync(
                $"""
                INSERT INTO catalog.tvdb_checks (media_id, lookup, next_check_at, checked_at, full_at, found, status)
                VALUES ($1, $2, CASE WHEN $5 THEN 'infinity' ELSE {next} END, now(), now(), $3, $4)
                ON CONFLICT (media_id) DO UPDATE SET lookup = excluded.lookup, attempts = 0, next_check_at = excluded.next_check_at, checked_at = now(), full_at = now(),
                    found = excluded.found, status = excluded.status, error = NULL, dates_known = true
                """, cancellationToken, work.MediaId, work.Lookup, series is not null, series?.Status, isOver);
            await transaction.ExecuteAsync("DELETE FROM catalog.episodes WHERE media_id = $1 AND source = 'tvdb'", cancellationToken, work.MediaId);
            if (series is not null)
                await transaction.ExecuteAsync(
                    """
                    INSERT INTO catalog.episodes (media_id, source, season_number, episode_number, air_date, title_pl, title_en, runtime_minutes)
                    SELECT $1, 'tvdb', * FROM unnest($2::int[], $3::int[], $4::date[], $5::text[], $6::text[], $7::int[])
                    """, cancellationToken, work.MediaId, series.Episodes.Select(episode => episode.Season).ToArray(), series.Episodes.Select(episode => episode.Number).ToArray(),
                    series.Episodes.Select(episode => episode.AirDate).ToArray(), series.Episodes.Select(episode => episode.Polish).ToArray(), series.Episodes.Select(episode => episode.English).ToArray(), series.Episodes.Select(episode => episode.Runtime).ToArray());
            await PremiereMoves.NoteAsync(transaction, work.MediaId, shown, cancellationToken);
        }

        await transaction.ExecuteAsync("DELETE FROM catalog.tvdb_queue WHERE media_id = $1", cancellationToken, work.MediaId);
        await transaction.CommitAsync(cancellationToken);
    }
}
