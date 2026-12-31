using System.Security.Cryptography;
using System.Text;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Personal;

/// <summary>Czynne powiązanie i ostatnie rewizje, które portal od niego przyjął.</summary>
public sealed record ActiveLink(Guid LinkId, long HistoryRevision, long FavoritesRevision);

/// <summary>
/// Powiązania kont portalu z kontami Jellyfina. Nie dają żadnych uprawnień.
/// Portal zna tylko losowe linkId, a osobę po stronie Jellyfina zna wyłącznie plugin.
/// </summary>
public sealed class AccountLinks(
    [FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database, [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource identity, AuditLog audit)
{
    private const string Alphabet = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";
    private const int CodeLength = 10;
    private const int MaxWaiting = 10;

    public static readonly ApiError UnknownLink = new(404, "unknown_link", "Nie ma takiego powiązania.");
    public static readonly ApiError Ended = new(410, "link_ended", "To powiązanie jest zakończone.");
    private static readonly ApiError AlreadyLinked = new(409, "already_linked", "To konto jest już połączone z tym serwerem.");

    // ---------- dla pluginu ----------

    /// <summary>Kod ważny 10 minut. W bazie zostaje tylko jego skrót. Null, gdy na tym serwerze czeka już za dużo kodów.</summary>
    public async Task<(Guid LinkId, string Code, DateTime ExpiresAt)?> CreateCodeAsync(Guid instanceId, CancellationToken cancellationToken)
    {
        var code = RandomNumberGenerator.GetString(Alphabet, CodeLength);
        var linkId = Guid.NewGuid();
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Równoczesne prośby o kod liczymy po kolei, inaczej ominęłyby limit.
        await transaction.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended('link-codes:' || $1::text, 0))", cancellationToken, instanceId);
        var expiresAt = await transaction.QueryAsync(
            $"""
            INSERT INTO user_data.links (link_id, instance_id, code_hash, expires_at)
            SELECT $1, $2, $3, now() + interval '10 minutes'
            WHERE (SELECT count(*) FROM user_data.links WHERE instance_id = $2 AND user_id IS NULL AND ended_at IS NULL AND expires_at > now()) < {MaxWaiting}
            RETURNING expires_at
            """, row => row.GetDateTime(0), cancellationToken, linkId, instanceId, Hash(code));
        await transaction.CommitAsync(cancellationToken);
        return expiresAt is [var expires] ? (linkId, $"{code[..5]}-{code[5..]}", expires) : null;
    }

    /// <summary>Stan powiązania i nazwa konta portalu. Null, gdy ten serwer nie ma takiego powiązania.</summary>
    public async Task<(string State, string? AccountName)?> FindAsync(Guid instanceId, Guid linkId, CancellationToken cancellationToken)
    {
        var found = await database.QueryAsync(
            """
            SELECT CASE WHEN ended_at IS NOT NULL THEN 'ended' WHEN user_id IS NOT NULL THEN 'active' WHEN expires_at > now() THEN 'waiting' ELSE 'expired' END, user_id
            FROM user_data.links WHERE link_id = $1 AND instance_id = $2
            """, row => (State: row.GetString(0), UserId: row.Nullable<Guid?>(1)), cancellationToken, linkId, instanceId);
        if (found is not [var link]) return null;
        return (link.State, link is { State: "active", UserId: { } userId } ? (await NamesAsync([userId], true, cancellationToken)).GetValueOrDefault(userId) : null);
    }

    /// <summary>Osoby przypisane do serwera, pod losowym numerem ważnym tylko na nim.</summary>
    public async Task<IEnumerable<object>> AccountsAsync(Guid instanceId, CancellationToken cancellationToken)
    {
        await database.ExecuteAsync(
            "INSERT INTO user_data.account_refs (instance_id, user_id) SELECT $1, person FROM user_data.server_people($1) person ON CONFLICT DO NOTHING", cancellationToken, instanceId);
        var people = await database.QueryAsync(
            """
            SELECT r.account_ref, r.user_id, EXISTS (SELECT FROM user_data.links l WHERE l.instance_id = $1 AND l.user_id = r.user_id AND l.ended_at IS NULL)
            FROM user_data.account_refs r WHERE r.instance_id = $1 AND r.user_id IN (SELECT user_data.server_people($1))
            """, row => (Ref: row.GetGuid(0), UserId: row.GetGuid(1), Linked: row.GetBoolean(2)), cancellationToken, instanceId);
        var names = await NamesAsync([.. people.Select(person => person.UserId)], false, cancellationToken);
        return people.Where(person => names.ContainsKey(person.UserId)).OrderBy(person => names[person.UserId], StringComparer.CurrentCultureIgnoreCase)
            .Select(person => new { accountRef = person.Ref, name = names[person.UserId], linked = person.Linked });
    }

    /// <summary>Łączy administrator Jellyfina. Ponowienie z tym samym linkId i kontem daje ten sam wynik.</summary>
    public async Task<ApiError?> LinkByServerAsync(Guid instanceId, Guid linkId, Guid accountRef, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var people = await transaction.QueryAsync("SELECT user_id FROM user_data.account_refs WHERE instance_id = $1 AND account_ref = $2",
            row => row.GetGuid(0), cancellationToken, instanceId, accountRef);
        if (people is not [var person] || !await HasServerAsync(transaction, instanceId, person, cancellationToken)
            || !(await NamesAsync([person], false, cancellationToken)).ContainsKey(person))
            return new ApiError(404, "unknown_account", "Nie ma takiego konta na tym serwerze.");

        var added = 0;
        try
        {
            added = await transaction.ExecuteAsync(
                "INSERT INTO user_data.links (link_id, instance_id, user_id, linked_at, by_server) VALUES ($1, $2, $3, now(), true) ON CONFLICT (link_id) DO NOTHING",
                cancellationToken, linkId, instanceId, person);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return AlreadyLinked;
        }

        if (added == 0)
        {
            var known = await transaction.QueryAsync("SELECT user_id, ended_at IS NOT NULL FROM user_data.links WHERE link_id = $1 AND instance_id = $2",
                row => (UserId: row.Nullable<Guid?>(0), Ended: row.GetBoolean(1)), cancellationToken, linkId, instanceId);
            // Numer innego serwera wygląda tak samo jak nieznany.
            return known is not [var link] ? UnknownLink : link.Ended ? Ended : link.UserId == person ? null : AlreadyLinked;
        }

        await StartAsync(transaction, linkId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await audit.WriteAsync(null, "account_linked", cancellationToken, person, instanceId);
        return null;
    }

    /// <summary>Rozłączenie po stronie Jellyfina. Historia zostaje.</summary>
    public Task EndByServerAsync(Guid instanceId, Guid linkId, CancellationToken cancellationToken) =>
        EndAsync(null, "instance_id", instanceId, linkId, cancellationToken);

    public Task<List<ActiveLink>> ActiveAsync(Guid instanceId, CancellationToken cancellationToken) => database.QueryAsync(
        "SELECT link_id, history_revision, favorites_revision FROM user_data.links WHERE instance_id = $1 AND user_id IS NOT NULL AND ended_at IS NULL ORDER BY linked_at, link_id",
        row => new ActiveLink(row.GetGuid(0), row.GetInt64(1), row.GetInt64(2)), cancellationToken, instanceId);

    // ---------- dla zalogowanej osoby ----------

    /// <summary>Do czego prowadzi kod, żeby osoba mogła to potwierdzić. Null, gdy nic jej nie da: zły, stary, zużyty albo z serwera, którego nie ma.</summary>
    public async Task<(Guid InstanceId, string Name, bool Linked)?> CheckAsync(Guid userId, string? typed, CancellationToken cancellationToken) =>
        Normalize(typed) is { } code && await database.QueryAsync(
            """
            SELECT s.instance_id, s.name, EXISTS (SELECT FROM user_data.links o WHERE o.instance_id = s.instance_id AND o.user_id = $2 AND o.ended_at IS NULL)
            FROM user_data.links l JOIN user_data.servers($2) s USING (instance_id)
            WHERE l.code_hash = $1 AND l.user_id IS NULL AND l.ended_at IS NULL AND l.expires_at > now()
            """, row => (row.GetGuid(0), row.GetString(1), row.GetBoolean(2)), cancellationToken, Hash(code), userId) is [var found] ? found : null;

    /// <summary>Zużywa kod i łączy konta.</summary>
    public async Task<(bool Linked, ApiError? Error)> LinkAsync(Guid userId, string? typed, CancellationToken cancellationToken)
    {
        if (await CheckAsync(userId, typed, cancellationToken) is not { } server) return (false, null);
        if (server.Linked) return (false, AlreadyLinked);
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (!await HasServerAsync(transaction, server.InstanceId, userId, cancellationToken)) return (false, null);
        try
        {
            var links = await transaction.QueryAsync(
                """
                UPDATE user_data.links SET user_id = $2, linked_at = now(), code_hash = NULL
                WHERE code_hash = $1 AND user_id IS NULL AND ended_at IS NULL AND expires_at > now() RETURNING link_id
                """, row => row.GetGuid(0), cancellationToken, Hash(Normalize(typed)!), userId);
            if (links is not [var linkId]) return (false, null);
            await StartAsync(transaction, linkId, cancellationToken);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return (false, AlreadyLinked);
        }

        await transaction.CommitAsync(cancellationToken);
        await audit.WriteAsync(userId, "account_linked", cancellationToken, userId, server.InstanceId);
        return (true, null);
    }

    /// <summary>„Rozłącz”: historia zostaje.</summary>
    public Task EndByPersonAsync(Guid userId, Guid linkId, CancellationToken cancellationToken) =>
        EndAsync(userId, "user_id", userId, linkId, cancellationToken);

    /// <summary>
    /// „To nie moje konto”: kończy powiązanie i kasuje wszystko, co z niego przyszło. Obejrzane na innym serwerze
    /// i oznaczone ręcznie zostaje samo, bo to osobne wiersze. False, gdy to nie jest powiązanie tej osoby.
    /// </summary>
    public async Task<bool> DisownAsync(Guid userId, Guid linkId, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Blokada wiersza czeka na partię, która właśnie się zapisuje, a następna dostanie już 410.
        var links = await transaction.QueryAsync("SELECT instance_id, ended_at IS NULL FROM user_data.links WHERE link_id = $1 AND user_id = $2 FOR UPDATE",
            row => (InstanceId: row.GetGuid(0), Active: row.GetBoolean(1)), cancellationToken, linkId, userId);
        if (links is not [var link]) return false;
        await transaction.ExecuteAsync("UPDATE user_data.links SET ended_at = now() WHERE link_id = $1 AND ended_at IS NULL", cancellationToken, linkId);
        await transaction.ExecuteAsync("DELETE FROM user_data.watch_states WHERE link_id = $1", cancellationToken, linkId);
        await transaction.CommitAsync(cancellationToken);
        if (link.Active) await audit.WriteAsync(userId, "account_unlinked", cancellationToken, userId, link.InstanceId);
        return true;
    }

    /// <summary>Ile tytułów coś straci po „To nie moje konto”. Null, gdy to nie jest powiązanie tej osoby.</summary>
    public async Task<int?> CountOwnedAsync(Guid userId, Guid linkId, CancellationToken cancellationToken) => (await database.QueryAsync(
        """
        WITH states AS (
            -- „Nie oglądałem” liczy się tylko do następnego obejrzenia, tak samo jak w widokach watched i in_progress.
            SELECT w.media_id, p.part, w.link_id, w.seen AND (m.watched IS NOT FALSE OR w.seen_at > m.at OR w.turned_at > m.at) AS seen,
                w.progress IS NOT NULL AND (m.at IS NULL OR w.progress_at > m.at) AS started
            FROM user_data.watch_states w CROSS JOIN LATERAL unnest(w.parts) p(part)
            LEFT JOIN user_data.watch_marks m ON m.user_id = w.user_id AND m.media_id = w.media_id AND m.part = p.part
            WHERE w.user_id = $1 AND w.media_id IS NOT NULL
        ), mine AS (
            SELECT media_id, part FROM states WHERE link_id = $2 AND (seen IS TRUE OR started IS TRUE)
        ), others AS (
            SELECT media_id, part FROM states WHERE link_id <> $2 AND seen IS TRUE
            UNION SELECT media_id, part FROM user_data.watch_marks WHERE user_id = $1 AND watched
        )
        SELECT (SELECT count(DISTINCT media_id)::int FROM (SELECT * FROM mine EXCEPT SELECT * FROM others) gone)
        FROM user_data.links WHERE link_id = $2 AND user_id = $1
        """, row => (int?)row.GetInt32(0), cancellationToken, userId, linkId)).FirstOrDefault();

    /// <summary>Serwery tej osoby ze stanem połączenia i historią, która została po zakończonych powiązaniach.</summary>
    public async Task<object> OverviewAsync(Guid userId, CancellationToken cancellationToken)
    {
        var rows = await database.QueryAsync(
            """
            SELECT coalesce(s.instance_id, l.instance_id), s.name, l.link_id, l.linked_at, l.by_server, l.link_id IS NOT NULL AND l.ended_at IS NULL, l.by_server AND l.notice_seen_at IS NULL
            FROM user_data.servers($1) s FULL JOIN (SELECT * FROM user_data.links l WHERE user_id = $1
                AND (ended_at IS NULL OR EXISTS (SELECT FROM user_data.watch_states w WHERE w.link_id = l.link_id))) l USING (instance_id)
            ORDER BY lower(s.name), 1, l.linked_at DESC
            """, row => (InstanceId: row.GetGuid(0), Name: row.Nullable<string>(1), LinkId: row.Nullable<Guid?>(2), LinkedAt: row.Nullable<DateTime?>(3),
                ByServer: row.Nullable<bool?>(4) == true, Active: row.Nullable<bool?>(5) == true, Notice: row.Nullable<bool?>(6) == true),
            cancellationToken, userId);
        return rows.GroupBy(row => row.InstanceId).Select(server => new
        {
            instanceId = server.Key,
            // Nazwy serwera, którego ta osoba już nie ma, nie podajemy.
            name = server.First().Name,
            link = server.Where(row => row.Active).Select(row => new { linkId = row.LinkId, linkedAt = row.LinkedAt, byServer = row.ByServer, notice = row.Notice }).FirstOrDefault(),
            past = server.Where(row => row.LinkId is not null && !row.Active).Select(row => new { linkId = row.LinkId, linkedAt = row.LinkedAt }),
        });
    }

    public async Task<Guid[]> LinkedServersAsync(Guid userId, CancellationToken cancellationToken) => [.. await database.QueryAsync(
        "SELECT instance_id FROM user_data.links WHERE user_id = $1 AND ended_at IS NULL", row => row.GetGuid(0), cancellationToken, userId)];

    public Task<int> CloseNoticeAsync(Guid userId, Guid linkId, CancellationToken cancellationToken) =>
        database.ExecuteAsync("UPDATE user_data.links SET notice_seen_at = now() WHERE link_id = $1 AND user_id = $2", cancellationToken, linkId, userId);

    // ---------- wspólne ----------

    /// <summary>Usuwa wszystkie prywatne dane usuwanego konta. Najpierw powiązania, żeby partia w drodze niczego już nie dopisała.</summary>
    public static async Task ForgetPersonAsync(NpgsqlDataSource userData, Guid userId, CancellationToken cancellationToken)
    {
        await using var connection = await userData.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        foreach (var table in new[] { "links", "account_refs", "watch_states", "watch_marks", "ratings", "preferences", "avatars", "avatar_downloads", "subscriptions", "taste", "watchlist", "tracks", "track_told", "calendar_links", "searches", "file_filters", "hidden_filters", "lists", "list_saves", "list_reports" })
            await transaction.ExecuteAsync($"DELETE FROM user_data.{table} WHERE user_id = $1", cancellationToken, userId);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Nazwy kont. Zablokowanych nie podajemy, chyba że pytamy o już połączone.</summary>
    public async Task<Dictionary<Guid, string>> NamesAsync(Guid[] people, bool withBlocked, CancellationToken cancellationToken) => people.Length == 0 ? [] : (await identity.QueryAsync(
        "SELECT user_id, display_name FROM identity.users WHERE user_id = ANY ($1) AND ($2 OR blocked_at IS NULL)",
        row => (row.GetGuid(0), row.GetString(1)), cancellationToken, people, withBlocked)).ToDictionary();

    private async Task EndAsync(Guid? actor, string column, Guid owner, Guid linkId, CancellationToken cancellationToken)
    {
        var ended = await database.QueryAsync(
            $"UPDATE user_data.links SET ended_at = now(), code_hash = NULL WHERE link_id = $1 AND {column} = $2 AND ended_at IS NULL RETURNING user_id, instance_id",
            row => (UserId: row.Nullable<Guid?>(0), InstanceId: row.GetGuid(1)), cancellationToken, linkId, owner);
        if (ended is [{ UserId: { } person } link]) await audit.WriteAsync(actor, "account_unlinked", cancellationToken, person, link.InstanceId);
    }

    /// <summary>Nowe dane zastępują stare z tego samego serwera. To, co już jest obejrzane w portalu, zostaje.</summary>
    private static Task StartAsync(NpgsqlTransaction transaction, Guid linkId, CancellationToken cancellationToken) => transaction.ExecuteAsync(
        """
        UPDATE user_data.watch_states w SET watched = NULL, progress = NULL, progress_at = NULL
        FROM user_data.links l WHERE l.link_id = $1 AND w.user_id = l.user_id AND w.instance_id = l.instance_id AND w.link_id <> $1
        """, cancellationToken, linkId);

    private static async Task<bool> HasServerAsync(NpgsqlTransaction transaction, Guid instanceId, Guid person, CancellationToken cancellationToken) =>
        (await transaction.QueryAsync("SELECT user_data.lock_assignment($1, $2)", row => row.GetBoolean(0), cancellationToken, instanceId, person)).Single();

    /// <summary>Wielkość liter, myślniki i spacje nie mają znaczenia.</summary>
    private static string? Normalize(string? typed)
    {
        if (typed is null || typed.Length > 40) return null;
        var code = string.Concat(typed.Where(character => character != '-' && !char.IsWhiteSpace(character))).ToUpperInvariant();
        return code.Length == CodeLength && code.All(Alphabet.Contains) ? code : null;
    }

    /// <summary>Kod ma prawie 50 losowych bitów i 10 minut życia, więc zwykły skrót wystarcza.</summary>
    private static byte[] Hash(string code) => SHA256.HashData(Encoding.UTF8.GetBytes("link-code|" + code));
}
