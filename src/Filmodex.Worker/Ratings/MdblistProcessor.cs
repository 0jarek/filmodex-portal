using System.Text.Json;
using Filmodex.Data;
using Filmodex.Worker.Vod;
using Npgsql;

namespace Filmodex.Worker.Ratings;

/// <summary>
/// Oceny z MDBList. Jedno zapytanie obejmuje do 200 tytułów i liczy się jako jedno, więc portal łączy tytuły w paczki.
/// Dzienny limit ma dwie części: rezerwę na tytuły otwierane i właśnie dodane oraz kolejkę, która tej rezerwy nigdy nie rusza.
/// Liczniki są w bazie i po każdej odpowiedzi zgadzają się z tym, co podaje usługa.
/// </summary>
public sealed class MdblistProcessor(NpgsqlDataSource catalog, SourceKey keys, MdblistClient client, TmdbLimiter limiter, SourceState state, ILogger<MdblistProcessor> logger)
{
    /// <summary>Tyle nowych tytułów naraz to jeszcze „właśnie dodane”. Cały nowy serwer nie może zjeść rezerwy.</summary>
    private const int MaxNew = MdblistClient.MaxTitles;

    /// <summary>Tytuł mógł wypaść z kolejki, odkąd go wybraliśmy: sprawdził go drugi worker albo jest teraz w toku.</summary>
    private const string Due =
        "(c.claimed_until IS NULL OR c.claimed_until <= now()) AND (c.checked_at IS NULL OR c.lookup IS DISTINCT FROM t.lookup OR c.checked_at <= now() - make_interval(hours => s.min_hours))";

    public TimeSpan PlanEvery { get; init; } = TimeSpan.FromSeconds(5);
    private long _planned;

    private sealed record Batch(bool IsReserve, string Provider, string Type, List<(Guid Id, string Value)> Titles);

    /// <returns>False, gdy teraz nie ma o co pytać.</returns>
    public async Task<bool> ProcessNextAsync(CancellationToken cancellationToken)
    {
        if (_planned == 0 || Environment.TickCount64 - _planned >= PlanEvery.TotalMilliseconds)
        {
            // Bez klucza portal nie pyta o nic i nie pokazuje ocen z MDBList.
            var hasKey = await keys.StoredAsync(cancellationToken) is not null;
            await catalog.ExecuteAsync("UPDATE catalog.mdblist_settings SET enabled = $1 WHERE enabled <> $1", cancellationToken, hasKey);
            await catalog.ExecuteAsync(
                $"""
                WITH fresh AS (
                    SELECT t.media_id, count(*) OVER () AS size FROM catalog.mdblist_titles t
                    WHERE t.created_at > now() - interval '1 hour' AND NOT EXISTS (SELECT FROM catalog.mdblist_checks c WHERE c.media_id = t.media_id))
                INSERT INTO catalog.mdblist_checks (media_id, wanted_at) SELECT media_id, now() FROM fresh WHERE size <= {MaxNew} AND (SELECT enabled FROM catalog.mdblist_settings)
                ON CONFLICT DO NOTHING
                """, cancellationToken);
            _planned = Environment.TickCount64;
        }

        if (!await state.MayAskAsync(cancellationToken)) return false;
        // Dzień się skończył, a usługa jeszcze nie podała nowych liczb. Według jej opisu limit wraca o północy UTC.
        await catalog.ExecuteAsync(
            """
            UPDATE catalog.mdblist_settings SET queue_used = 0, reserve_used = 0, account_left = account_limit, resets_at = date_trunc('day', now(), 'UTC') + interval '1 day'
            WHERE resets_at IS NULL OR resets_at <= now()
            """, cancellationToken);
        if (await NextAsync(cancellationToken) is not { } batch) return false;

        var isKnown = (await catalog.QueryAsync("SELECT account_limit IS NOT NULL FROM catalog.mdblist_settings", row => row.GetBoolean(0), cancellationToken)).Single();
        Dictionary<string, List<OutsideRating>>? found = null;
        var asked = await new SourceGate(keys, limiter, state, "mdblist", TmdbLimiter.Mdblist, logger).AskAsync(async (stored, turn) =>
        {
            // Klucz właśnie usunięto. To nie jest błąd usługi.
            if (stored is null) throw new PausedException();
            var key = keys.Open(stored);
            // Zanim cokolwiek zużyjemy, musi być wiadomo, ile zostało. Pytanie o konto nic nie kosztuje.
            if (!isKnown) await client.TestAsync(key, usage => SaveUsageAsync(usage, cancellationToken), turn, cancellationToken);
            found = await client.FindAsync(batch.Provider, batch.Type, [.. batch.Titles.Select(title => title.Value)], key,
                () => SpendAsync(batch.IsReserve, cancellationToken), usage => SaveUsageAsync(usage, cancellationToken), turn, cancellationToken);
        }, null, cancellationToken);

        var ids = batch.Titles.Select(title => title.Id).ToArray();
        if (asked == Asked.Done) await SaveAsync(batch, found!, cancellationToken);
        else if (asked == Asked.Unavailable)
            // Nieudane połączenie to nie sprawdzenie. Tytuł, który zawodzi kilka razy, ustępuje miejsca innym.
            await catalog.ExecuteAsync("UPDATE catalog.mdblist_checks SET claimed_until = NULL, attempts = attempts + 1, wanted_at = CASE WHEN attempts < 2 THEN wanted_at END WHERE media_id = ANY ($1)", cancellationToken, ids);
        else await catalog.ExecuteAsync("UPDATE catalog.mdblist_checks SET claimed_until = NULL WHERE media_id = ANY ($1)", cancellationToken, ids);
        return asked == Asked.Done;
    }

    /// <summary>Wybiera i zajmuje następną paczkę: najpierw z rezerwy, potem z kolejki. Null, gdy nie ma tytułów albo limitu.</summary>
    private async Task<Batch?> NextAsync(CancellationToken cancellationToken)
    {
        var (queue, reserve) = (await catalog.QueryAsync(
            """
            SELECT queue_used < queue_limit AND coalesce(account_left, 2147483647) > greatest(0, reserve_limit - reserve_used), reserve_used < reserve_limit AND coalesce(account_left, 1) > 0
            FROM catalog.mdblist_settings
            """, row => (row.GetBoolean(0), row.GetBoolean(1)), cancellationToken)).Single();
        return reserve && await ClaimAsync(true, cancellationToken) is { } urgent ? urgent : queue ? await ClaimAsync(false, cancellationToken) : null;
    }

    private async Task<Batch?> ClaimAsync(bool isReserve, CancellationToken cancellationToken)
    {
        // Kolejka zbiera pełne paczki. Niepełna rusza dopiero wtedy, gdy ktoś czeka albo tytuły czekają już za długo.
        var rows = await catalog.QueryAsync(
            $"""
            WITH s AS (SELECT min_hours FROM catalog.mdblist_settings), due AS MATERIALIZED (
                SELECT t.media_id, t.provider, t.type, t.value, t.lookup, c.wanted_at IS NOT NULL AS is_wanted, coalesce(c.attempts, 0) AS attempts,
                    coalesce(c.found AND c.lookup = t.lookup, false) AS has_ratings, CASE WHEN c.lookup = t.lookup THEN c.checked_at END AS checked_at,
                    c.wanted_at IS NOT NULL OR CASE WHEN c.checked_at IS NULL THEN t.created_at < now() - interval '10 minutes' ELSE c.checked_at < now() - make_interval(hours => s.min_hours + 6) END AS is_ripe
                FROM catalog.mdblist_titles t CROSS JOIN s LEFT JOIN catalog.mdblist_checks c ON c.media_id = t.media_id
                WHERE {Due} {(isReserve ? "AND c.wanted_at IS NOT NULL" : "")}
            ), ranked AS (
                SELECT *, row_number() OVER (ORDER BY is_wanted DESC, attempts, has_ratings, checked_at NULLS FIRST, media_id) AS place FROM due
            ), chosen AS (
                SELECT provider, type FROM ranked GROUP BY provider, type HAVING bool_or(is_ripe) OR count(*) >= {MdblistClient.MaxTitles} ORDER BY min(place) LIMIT 1
            )
            INSERT INTO catalog.mdblist_checks AS c (media_id, claimed_until)
            SELECT media_id, now() + interval '2 minutes' FROM (SELECT * FROM ranked JOIN chosen USING (provider, type) ORDER BY place LIMIT {MdblistClient.MaxTitles}) x ORDER BY media_id
            ON CONFLICT (media_id) DO UPDATE SET claimed_until = excluded.claimed_until
            WHERE (c.claimed_until IS NULL OR c.claimed_until <= now()) AND (c.checked_at IS NULL OR c.checked_at <= now() - make_interval(hours => (SELECT min_hours FROM s))
                OR c.lookup IS DISTINCT FROM (SELECT lookup FROM due WHERE due.media_id = c.media_id))
            RETURNING media_id, (SELECT provider FROM due WHERE due.media_id = c.media_id), (SELECT type FROM due WHERE due.media_id = c.media_id), (SELECT value FROM due WHERE due.media_id = c.media_id)
            """, row => (Id: row.GetGuid(0), Provider: row.GetString(1), Type: row.GetString(2), Value: row.GetString(3)), cancellationToken);
        return rows.Count == 0 ? null : new Batch(isReserve, rows[0].Provider, rows[0].Type, rows.ConvertAll(row => (row.Id, row.Value)));
    }

    /// <summary>Zajmuje jedno zapytanie. Drugi worker mógł w międzyczasie wziąć ostatnie.</summary>
    private async Task SpendAsync(bool isReserve, CancellationToken cancellationToken)
    {
        var spent = await catalog.ExecuteAsync(isReserve
            ? "UPDATE catalog.mdblist_settings SET reserve_used = reserve_used + 1, account_left = account_left - 1 WHERE enabled AND reserve_used < reserve_limit AND coalesce(account_left, 1) > 0"
            : """
              UPDATE catalog.mdblist_settings SET queue_used = queue_used + 1, account_left = account_left - 1
              WHERE enabled AND queue_used < queue_limit AND coalesce(account_left, 2147483647) > greatest(0, reserve_limit - reserve_used)
              """, cancellationToken);
        if (spent == 0) throw new PausedException();
    }

    /// <summary>
    /// Liczby usługi są ważniejsze od naszych. Gdy usługa naliczyła mniej, bo zapytanie nie doszło albo zaczął się nowy dzień, nasze liczniki maleją.
    /// Gdy naliczyła więcej, ktoś używa klucza poza portalem: portal pokazuje różnicę, a kolejka i tak zostawia miejsce na rezerwę.
    /// </summary>
    private Task SaveUsageAsync(MdblistUsage usage, CancellationToken cancellationToken) => catalog.ExecuteAsync(
        """
        UPDATE catalog.mdblist_settings SET account_limit = $1, account_left = $2, resets_at = coalesce($3::timestamptz, resets_at),
            queue_used = greatest(0, queue_used - greatest(0, queue_used + reserve_used - ($1::int - $2::int))), reserve_used = least(reserve_used, $1::int - $2::int)
        """, cancellationToken, usage.Limit, usage.Left, usage.ResetsAt);

    private async Task SaveAsync(Batch batch, Dictionary<string, List<OutsideRating>> found, CancellationToken cancellationToken)
    {
        var ratings = batch.Titles.SelectMany(title => found.GetValueOrDefault(title.Value, []).Select(rating => new
        {
            media_id = title.Id, lookup = $"{batch.Provider}:{title.Value}", source = rating.Source, value = rating.Value, votes = rating.Votes,
        }));
        await using var connection = await catalog.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var ids = batch.Titles.Select(title => title.Id).ToArray();
        await transaction.ExecuteAsync("DELETE FROM catalog.outside_ratings WHERE origin = 'mdblist' AND media_id = ANY ($1)", cancellationToken, ids);
        // Tytuł mógł w międzyczasie zniknąć z katalogu.
        await transaction.ExecuteAsync(
            """
            INSERT INTO catalog.outside_ratings (media_id, source, origin, lookup, value, votes)
            SELECT r.media_id, r.source, 'mdblist', r.lookup, r.value, r.votes FROM jsonb_to_recordset($1::jsonb) AS r (media_id uuid, source text, lookup text, value numeric, votes integer)
            JOIN catalog.media m ON m.media_id = r.media_id
            ON CONFLICT (media_id, source, origin) DO UPDATE SET lookup = excluded.lookup, value = excluded.value, votes = excluded.votes, updated_at = now()
            """, cancellationToken, JsonSerializer.Serialize(ratings));
        await transaction.ExecuteAsync(
            """
            UPDATE catalog.mdblist_checks c SET lookup = $2 || ':' || n.value, checked_at = now(), found = n.found, attempts = 0, wanted_at = NULL, claimed_until = NULL
            FROM unnest($1::uuid[], $3::text[], $4::boolean[]) AS n (media_id, value, found) WHERE c.media_id = n.media_id
            """, cancellationToken, ids, batch.Provider, batch.Titles.Select(title => title.Value).ToArray(),
            batch.Titles.Select(title => found.GetValueOrDefault(title.Value) is { Count: > 0 }).ToArray());
        await transaction.CommitAsync(cancellationToken);
    }
}
