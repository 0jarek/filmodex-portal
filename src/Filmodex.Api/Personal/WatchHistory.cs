using Filmodex.Api.Http;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Personal;

/// <summary>Jedna pozycja od pluginu, już sprawdzona.</summary>
public sealed record WatchItem(string CopyId, bool? Watched, DateTime? WatchedAt, string DateKind, int? Progress, DateTime? ProgressAt);

/// <summary>Wynik partii, taki jak w kontrakcie.</summary>
public sealed record IntakeResult(int Applied, int Outdated, string[] UnknownCopyIds);

/// <param name="IsWatched">Film obejrzany, a przy serialu wszystkie odcinki, które trzeba.</param>
/// <param name="InProgress">Zaczęty i nieskończony, także przy ponownym oglądaniu.</param>
/// <param name="Total">Ile odcinków trzeba obejrzeć. Null przy filmie i gdy tej liczby nie wolno lub nie da się podać.</param>
/// <param name="Listed">Liczba pochodzi z listy TVDB, a nie z plików na serwerach.</param>
public sealed record TitleState(Guid MediaId, bool IsWatched, bool InProgress, int Watched, int? Total, bool Listed, int? Percent, DateTime? PlayedAt, DateTime? LastAt);

/// <param name="Servers">Serwery, na których ta część jest teraz obejrzana.</param>
public sealed record PartState(string Part, bool Watched, DateTime? PlayedAt, Guid[] Servers, int? Percent);

/// <summary>
/// Historia oglądania. Każde zapytanie dotyczy jednej osoby, a jedyny wyjątek to PeopleAsync: liczba i zgoda na pokazanie nazwy.
/// Tytułów z historii nie ma w dzienniku ani w logach.
/// </summary>
public sealed class WatchHistory(
    [FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database, AccountLinks accounts)
{
    // ---------- od pluginu ----------

    /// <summary>Zapisuje partię w jednej transakcji. Pozycje ze starą rewizją pomija, więc ponowienie niczego nie psuje.</summary>
    public async Task<(IntakeResult? Result, ApiError? Error)> SaveAsync(
        Guid instanceId, Guid linkId, long revision, IReadOnlyList<WatchItem> sent, CancellationToken cancellationToken)
    {
        // Powtórzona kopia: obowiązuje ostatnia pozycja.
        var items = sent.GroupBy(item => item.CopyId).Select(group => group.Last()).ToList();
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (await LockAsync(transaction, instanceId, linkId, "history_revision", revision, cancellationToken) is { } error) return (null, error);
        var known = (await transaction.QueryAsync(
            """
            WITH item AS (
                SELECT * FROM unnest($4, $5, $6, $7, $8, $9) AS i (copy_id, watched, watched_at, date_kind, progress, progress_at)
            ), found AS MATERIALIZED (
                SELECT i.*, c.media_id, c.parts, l.user_id, l.cleared_at,
                    -- Po „usuń całą moją historię” stary stan nie wraca, chyba że serwer przyśle coś nowszego albo zmianę znanego wiersza.
                    l.cleared_at IS NULL OR w.copy_id IS NOT NULL OR i.watched_at > l.cleared_at AS watch_ok,
                    l.cleared_at IS NULL OR w.copy_id IS NOT NULL OR i.progress_at > l.cleared_at AS progress_ok
                FROM item i JOIN user_data.lock_copies($2, $4) c USING (copy_id) JOIN user_data.links l ON l.link_id = $1
                LEFT JOIN user_data.watch_states w ON w.link_id = $1 AND w.copy_id = i.copy_id
            ), saved AS (
                INSERT INTO user_data.watch_states AS w (link_id, copy_id, user_id, instance_id, revision, media_id, parts, watched, date_kind, seen, seen_at, played_at, progress, progress_at)
                SELECT $1, copy_id, user_id, $2, $3, media_id, parts, CASE WHEN watch_ok THEN watched END,
                    CASE WHEN watch_ok AND watched THEN date_kind END, coalesce(watch_ok AND watched, false),
                    CASE WHEN watch_ok AND watched THEN watched_at END, CASE WHEN watch_ok AND watched AND date_kind = 'played' THEN watched_at END,
                    CASE WHEN progress_ok THEN progress END, CASE WHEN progress_ok THEN progress_at END
                FROM found WHERE watch_ok IS TRUE OR (progress_ok AND progress IS NOT NULL)
                ON CONFLICT (link_id, copy_id) DO UPDATE SET revision = excluded.revision, media_id = coalesce(excluded.media_id, w.media_id),
                    parts = CASE WHEN excluded.media_id IS NULL AND w.media_id IS NOT NULL THEN w.parts ELSE excluded.parts END,
                    watched = coalesce(excluded.watched, w.watched), date_kind = coalesce(excluded.date_kind, w.date_kind),
                    seen = w.seen OR excluded.seen, seen_at = greatest(w.seen_at, excluded.seen_at), played_at = greatest(w.played_at, excluded.played_at),
                    turned_at = CASE WHEN excluded.watched AND w.watched IS FALSE AND excluded.date_kind <> 'played' THEN now() ELSE w.turned_at END,
                    progress = excluded.progress, progress_at = excluded.progress_at
                WHERE w.revision < excluded.revision
                RETURNING copy_id
            )
            SELECT f.copy_id, EXISTS (SELECT FROM saved s WHERE s.copy_id = f.copy_id)
                OR NOT EXISTS (SELECT FROM user_data.watch_states w WHERE w.link_id = $1 AND w.copy_id = f.copy_id) FROM found f
            """, row => (CopyId: row.GetString(0), Applied: row.GetBoolean(1)), cancellationToken, linkId, instanceId, revision,
            items.Select(item => item.CopyId).ToArray(), items.Select(item => item.Watched).ToArray(), items.Select(item => item.WatchedAt).ToArray(),
            items.Select(item => item.DateKind).ToArray(), items.Select(item => item.Progress).ToArray(), items.Select(item => item.ProgressAt).ToArray()))
            .ToDictionary(row => row.CopyId, row => row.Applied);
        await transaction.CommitAsync(cancellationToken);
        return (Count(items.Select(item => item.CopyId), known), null);
    }

    public static IntakeResult Count(IEnumerable<string> copies, Dictionary<string, bool> known)
    {
        var all = copies.ToList();
        return new IntakeResult(known.Values.Count(applied => applied), known.Values.Count(applied => !applied), [.. all.Where(copy => !known.ContainsKey(copy))]);
    }

    /// <summary>
    /// Blokuje powiązanie na czas partii, więc równoczesne partie i rozłączenie idą po kolei, i zapamiętuje najwyższą rewizję.
    /// </summary>
    public static async Task<ApiError?> LockAsync(
        NpgsqlTransaction transaction, Guid instanceId, Guid linkId, string counter, long revision, CancellationToken cancellationToken)
    {
        var links = await transaction.QueryAsync(
            "SELECT user_id IS NOT NULL, ended_at IS NOT NULL FROM user_data.links WHERE link_id = $1 AND instance_id = $2 FOR UPDATE",
            row => (Linked: row.GetBoolean(0), Ended: row.GetBoolean(1)), cancellationToken, linkId, instanceId);
        if (links is not [var link]) return AccountLinks.UnknownLink;
        if (link.Ended) return AccountLinks.Ended;
        if (!link.Linked) return AccountLinks.UnknownLink;
        await transaction.ExecuteAsync($"UPDATE user_data.links SET {counter} = greatest({counter}, $2) WHERE link_id = $1", cancellationToken, linkId, revision);
        return null;
    }

    // ---------- własna historia ----------

    /// <summary>Stan tytułów jednej osoby. Bez listy: wszystkich, które ma w historii.</summary>
    public async Task<List<TitleState>> TitlesAsync(Guid userId, Guid[]? titles, CancellationToken cancellationToken) => titles is [] ? [] : await database.QueryAsync(
        """
        WITH mine AS MATERIALIZED (
            SELECT media_id, part, played_at, seen_at FROM user_data.watched WHERE user_id = $1 AND ($2::uuid[] IS NULL OR media_id = ANY ($2))
        ), going AS MATERIALIZED (
            SELECT media_id, part, max(progress)::int AS progress, max(progress_at) AS progress_at FROM user_data.in_progress
            WHERE user_id = $1 AND ($2::uuid[] IS NULL OR media_id = ANY ($2)) GROUP BY media_id, part
        ), due AS MATERIALIZED (
            SELECT d.media_id, d.episode, d.basis, bool_or(m.part IS NOT NULL) AS seen
            FROM user_data.episodes_due(ARRAY[$1], ARRAY(SELECT DISTINCT media_id FROM mine WHERE part <> '')) d
            CROSS JOIN LATERAL unnest(d.parts) p(part) LEFT JOIN mine m ON m.media_id = d.media_id AND m.part = p.part
            GROUP BY d.media_id, d.episode, d.basis
        ), series AS MATERIALIZED (
            SELECT media_id, min(basis) AS basis, count(*)::int AS total, count(*) FILTER (WHERE seen)::int AS seen FROM due GROUP BY media_id
        ), counted AS MATERIALIZED (
            SELECT media_id, bool_or(part = '') AS is_movie, count(*)::int AS parts, max(played_at) AS played_at, max(seen_at) AS seen_at FROM mine GROUP BY media_id
        ), started AS MATERIALIZED (
            SELECT media_id, (array_agg(progress ORDER BY progress_at DESC NULLS LAST))[1] AS progress, max(progress_at) AS progress_at FROM going GROUP BY media_id
        )
        SELECT media_id,
            coalesce(c.is_movie OR s.total = s.seen, false), g.media_id IS NOT NULL OR coalesce(s.seen > 0 AND s.seen < s.total, false),
            coalesce(s.seen, c.parts, 0), CASE WHEN s.basis <> 'elsewhere' THEN s.total END, coalesce(s.basis = 'list', false),
            g.progress, c.played_at, greatest(c.played_at, g.progress_at)
        FROM counted c FULL JOIN started g USING (media_id) LEFT JOIN series s USING (media_id)
        ORDER BY greatest(c.played_at, g.progress_at) DESC NULLS LAST, c.seen_at DESC NULLS LAST, media_id
        """, row => new TitleState(row.GetGuid(0), row.GetBoolean(1), row.GetBoolean(2), row.GetInt32(3), row.Nullable<int?>(4), row.GetBoolean(5),
            row.Nullable<int?>(6), row.Nullable<DateTime?>(7), row.Nullable<DateTime?>(8)), cancellationToken, userId, titles);

    /// <summary>Części jednego tytułu: film albo odcinki.</summary>
    public Task<List<PartState>> PartsAsync(Guid userId, Guid mediaId, CancellationToken cancellationToken) => database.QueryAsync(
        """
        WITH mine AS (SELECT part, played_at FROM user_data.watched WHERE user_id = $1 AND media_id = $2),
        here AS (
            SELECT p.part, array_agg(DISTINCT w.instance_id) AS servers FROM user_data.watch_states w CROSS JOIN LATERAL unnest(w.parts) p(part)
            WHERE w.user_id = $1 AND w.media_id = $2 AND w.watched AND w.instance_id IN (SELECT instance_id FROM user_data.servers($1)) GROUP BY p.part
        ), going AS (
            SELECT part, (array_agg(progress ORDER BY progress_at DESC NULLS LAST))[1]::int AS progress FROM user_data.in_progress WHERE user_id = $1 AND media_id = $2 GROUP BY part
        )
        SELECT part, m.part IS NOT NULL, m.played_at, coalesce(h.servers, '{}'), g.progress FROM mine m FULL JOIN here h USING (part) FULL JOIN going g USING (part)
        """, row => new PartState(row.GetString(0), row.GetBoolean(1), row.Nullable<DateTime?>(2), row.GetFieldValue<Guid[]>(3), row.Nullable<int?>(4)),
        cancellationToken, userId, mediaId);

    /// <summary>„Obejrzane”. Bez części: cały tytuł, a przy serialu bez odcinków specjalnych. Zapisuje tylko to, co ta osoba widzi na stronie. Zwraca liczbę części.</summary>
    public Task<int> MarkAsync(Guid userId, Guid mediaId, string[]? parts, CancellationToken cancellationToken) => database.ExecuteAsync(
        """
        INSERT INTO user_data.watch_marks AS m (user_id, media_id, part, watched)
        SELECT $1, $2, part, true FROM user_data.title_parts($1, $2) part WHERE CASE WHEN $3::text[] IS NULL THEN part NOT LIKE '0x%' ELSE part = ANY ($3) END
        ON CONFLICT (user_id, media_id, part) DO UPDATE SET watched = true, at = now()
        """, cancellationToken, userId, mediaId, parts);

    /// <summary>„Nie oglądałem”. Bez części: cały tytuł. Znany stan z serwerów już tego nie cofnie, zrobi to dopiero nowe obejrzenie.</summary>
    public Task UnmarkAsync(Guid userId, Guid mediaId, string[]? parts, CancellationToken cancellationToken) => database.ExecuteAsync(
        """
        INSERT INTO user_data.watch_marks AS m (user_id, media_id, part, watched, at)
        SELECT $1, $2, part, false, greatest(now(), max(seen_at)) FROM (
            SELECT p.part, greatest(w.seen_at, w.progress_at) AS seen_at FROM user_data.watch_states w CROSS JOIN LATERAL unnest(w.parts) p(part) WHERE w.user_id = $1 AND w.media_id = $2
            UNION ALL SELECT part, NULL FROM user_data.watch_marks WHERE user_id = $1 AND media_id = $2
        ) mine WHERE $3::text[] IS NULL OR part = ANY ($3) GROUP BY part
        ON CONFLICT (user_id, media_id, part) DO UPDATE SET watched = false, at = greatest(m.at, excluded.at)
        """, cancellationToken, userId, mediaId, parts);

    /// <summary>Usuwa całą historię. Powiązania działają dalej, ale przyniosą już tylko nowe obejrzenia.</summary>
    public async Task ClearAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await transaction.ExecuteAsync("UPDATE user_data.links SET cleared_at = now() WHERE user_id = $1", cancellationToken, userId);
        await transaction.ExecuteAsync("DELETE FROM user_data.watch_states WHERE user_id = $1", cancellationToken, userId);
        await transaction.ExecuteAsync("DELETE FROM user_data.watch_marks WHERE user_id = $1", cancellationToken, userId);
        await transaction.CommitAsync(cancellationToken);
    }

    // ---------- inni ----------

    public async Task<string> VisibilityAsync(Guid userId, CancellationToken cancellationToken) => (await database.QueryAsync(
        "SELECT history_visibility FROM user_data.preferences WHERE user_id = $1", row => row.GetString(0), cancellationToken, userId)).FirstOrDefault() ?? "me";

    public Task SetVisibilityAsync(Guid userId, string visibility, CancellationToken cancellationToken) => database.ExecuteAsync(
        "INSERT INTO user_data.preferences (user_id, history_visibility) VALUES ($1, $2) ON CONFLICT (user_id) DO UPDATE SET history_visibility = excluded.history_visibility",
        cancellationToken, userId, visibility);

    /// <summary>
    /// Ile osób obejrzało tytuł, a przy serialu wszystkie odcinki, i nazwy tych, którzy udostępnili historię pytającemu: wszystkim albo znajomym i grupom.
    /// Nie mówi, co kto obejrzał z odcinków, więc nie zdradza zawartości cudzego serwera. Dla administratora wynik jest taki sam.
    /// </summary>
    public async Task<(int Count, KeyValuePair<Guid, string>[] Shared)> PeopleAsync(Guid viewer, Guid mediaId, CancellationToken cancellationToken)
    {
        var people = await database.QueryAsync(
            """
            WITH w AS MATERIALIZED (SELECT user_id, part FROM user_data.watched WHERE media_id = $1),
            due AS (
                SELECT d.user_id, d.episode, bool_or(w.part IS NOT NULL) AS seen
                FROM user_data.episodes_due(ARRAY(SELECT DISTINCT user_id FROM w WHERE part <> ''), ARRAY[$1]) d
                CROSS JOIN LATERAL unnest(d.parts) p(part) LEFT JOIN w ON w.user_id = d.user_id AND w.part = p.part GROUP BY d.user_id, d.episode
            ), whole AS (SELECT user_id FROM w WHERE part = '' UNION SELECT user_id FROM due GROUP BY user_id HAVING bool_and(seen))
            SELECT user_id, user_id <> $2 AND CASE p.history_visibility WHEN 'everyone' THEN NOT user_data.apart(user_id, $2) WHEN 'friends' THEN user_id IN (SELECT user_data.circle($2)) ELSE false END
                OR user_id = $2 AND coalesce(p.history_visibility, 'me') <> 'me'
            FROM whole LEFT JOIN user_data.preferences p USING (user_id)
            """, row => (UserId: row.GetGuid(0), Shared: row.GetBoolean(1)), cancellationToken, mediaId, viewer);
        var names = await accounts.NamesAsync([.. people.Where(person => person.Shared).Select(person => person.UserId)], false, cancellationToken);
        return (people.Count, [.. names.OrderBy(person => person.Value, StringComparer.CurrentCultureIgnoreCase)]);
    }
}
