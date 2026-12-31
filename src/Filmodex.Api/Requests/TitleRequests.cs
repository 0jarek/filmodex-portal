using Filmodex.Api.Http;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Requests;

/// <summary>Otwarta prośba o tytuł na jednym z moich serwerów.</summary>
/// <param name="People">Ile osób tego chce. Nazwisk nie podajemy.</param>
public sealed record OpenRequest(Guid RequestId, Guid InstanceId, int[] Seasons, string State, int People, bool Mine);

public sealed record RequestCounts(int New, int Accepted, int Rejected, int Done);

/// <summary>
/// Prośby o tytuł. Widzą je osoby, które o tytuł proszą, oraz administratorzy serwera. Ta sama prośba kilku osób to jeden wpis.
/// O spełnieniu decyduje baza (user_data.collect_events), a o powiadomieniach jej wyzwalacze.
/// </summary>
public sealed class TitleRequests(
    [FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database, [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource identity, AskedTitles titles)
{
    public const int MaxReason = 300;
    private const int PageSize = 50;
    private const int MaxSeason = 200;
    private const string Mine = "r.request_id IN (SELECT request_id FROM user_data.request_people WHERE user_id = $1) AND r.instance_id IN (SELECT instance_id FROM user_data.servers($1))";
    public static readonly string[] States = ["new", "accepted", "rejected", "done"];

    private static readonly ApiError NoRequest = new(404, "not_found", "Nie ma takiej prośby.");
    private static readonly ApiError NoServer = new(404, "not_found", "Nie masz takiego serwera.");
    private static readonly ApiError AlreadyHere = new(409, "already_here", "Ten tytuł już jest na Twoim serwerze.");
    private static readonly ApiError TooMany = new(409, "too_many_requests_open", "Masz już najwięcej otwartych próśb, ile wolno.");

    public Task<int> LimitAsync(CancellationToken cancellationToken) => ScalarAsync("SELECT max_open FROM user_data.request_settings", cancellationToken);

    public Task SetLimitAsync(int limit, CancellationToken cancellationToken) => database.ExecuteAsync("UPDATE user_data.request_settings SET max_open = $1", cancellationToken, limit);

    public Task<int> OpenCountAsync(Guid viewer, CancellationToken cancellationToken) =>
        ScalarAsync($"SELECT count(*)::integer FROM user_data.requests r WHERE state IN ('new', 'accepted') AND {Mine}", cancellationToken, viewer);

    /// <summary>Otwarte prośby o ten tytuł na moich serwerach, żeby można było dołączyć.</summary>
    public async Task<List<OpenRequest>> OpenAsync(Guid viewer, Guid askedId, CancellationToken cancellationToken) => await database.QueryAsync(
        """
        SELECT r.request_id, r.instance_id, r.seasons, r.state, p.people, p.mine FROM user_data.requests r
        CROSS JOIN LATERAL (SELECT count(*)::integer AS people, coalesce(bool_or(user_id = $1), false) AS mine FROM user_data.request_people WHERE request_id = r.request_id) p
        WHERE r.asked_id = ANY ($2) AND r.state IN ('new', 'accepted') AND r.instance_id IN (SELECT instance_id FROM user_data.servers($1)) ORDER BY r.seasons, r.created_at
        """, row => new OpenRequest(row.GetGuid(0), row.GetGuid(1), row.GetFieldValue<int[]>(2), row.GetString(3), row.GetInt32(4), row.GetBoolean(5)), cancellationToken,
        viewer, (await titles.AliasesAsync(askedId, cancellationToken)).ToArray());

    /// <summary>Tytuły z katalogu, o które ktoś już prosi na moich serwerach. True, gdy to także moja prośba.</summary>
    public async Task<Dictionary<Guid, bool>> AskedAsync(Guid viewer, Guid[] mediaIds, CancellationToken cancellationToken) => (await database.QueryAsync(
        """
        SELECT t.media_id, bool_or(p.user_id = $1) FROM user_data.title_requests(ARRAY(SELECT instance_id FROM user_data.servers($1))) t
        JOIN user_data.request_people p USING (request_id) WHERE t.media_id = ANY ($2) GROUP BY t.media_id
        """, row => (row.GetGuid(0), row.GetBoolean(1)), cancellationToken, viewer, mediaIds)).ToDictionary();

    /// <summary>Ile osób prosi o tytuły na tych serwerach.</summary>
    /// <param name="servers">Null: wszystkie.</param>
    /// <param name="mediaIds">Null: wszystkie tytuły z otwartą prośbą.</param>
    public async Task<Dictionary<Guid, int>> WantedAsync(Guid[]? servers, Guid[]? mediaIds, CancellationToken cancellationToken) => (await database.QueryAsync(
        """
        SELECT t.media_id, count(DISTINCT p.user_id)::integer FROM user_data.title_requests($1) t JOIN user_data.request_people p USING (request_id)
        WHERE t.media_id IS NOT NULL AND ($2::uuid[] IS NULL OR t.media_id = ANY ($2)) GROUP BY t.media_id
        """, row => (row.GetGuid(0), row.GetInt32(1)), cancellationToken, servers, mediaIds)).ToDictionary();

    /// <param name="chosenType">Potrzebny tylko wtedy, gdy portal nie zna typu.</param>
    public async Task<(Guid? RequestId, ApiError? Error)> AskAsync(Guid viewer, Guid askedId, Guid instanceId, string? chosenType, int[] wanted, CancellationToken cancellationToken)
    {
        if (await titles.FindAsync(viewer, askedId, null, cancellationToken) is not { } title || title.Status is "waiting" or "unknown")
            return (null, new ApiError(404, "title_unknown", "Nie ma takiego tytułu."));
        if ((title.Type ?? chosenType) is not ("movie" or "series") || title.Servers.FirstOrDefault(server => server.InstanceId == instanceId) is not { } target)
            return (null, title.Servers.Any(server => server.InstanceId == instanceId) ? Invalid("type") : NoServer);
        var type = (title.Type ?? chosenType)!;
        int[] seasons = [.. wanted.Distinct().Order()];
        if (seasons.Any(season => season is < 1 or > MaxSeason) || type == "movie" && seasons.Length > 0 || title.Seasons.Length > 0 && seasons.Except(title.Seasons.Select(season => season.Number)).Any())
            return (null, Invalid("seasons"));
        // Cały tytuł, który gdziekolwiek już mam, nie wymaga prośby. O sezony można prosić tam, gdzie czegoś w nich brakuje.
        if (seasons.Length == 0 && title.Servers.Any(server => server.Here)) return (null, AlreadyHere);
        if (seasons.Length > 0 && title.Servers.Any(server => seasons.All(server.Complete.Contains))) return (null, AlreadyHere);
        seasons = [.. seasons.Except(target.Complete)];

        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (await LockAsync(transaction, viewer, instanceId, cancellationToken) is { } refused) return (null, refused);
        // Między naszym zapisem a odczytem prośba mogła zostać spełniona albo wycofana. Wtedy powstaje nowa.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await transaction.ExecuteAsync(
                "INSERT INTO user_data.requests (instance_id, asked_id, type, seasons) VALUES ($1, $2, $3, $4) ON CONFLICT (instance_id, asked_id, type, seasons) WHERE state IN ('new', 'accepted') DO NOTHING",
                cancellationToken, instanceId, title.AskedId, type, seasons);
            var found = await transaction.QueryAsync(
                "SELECT request_id FROM user_data.requests WHERE instance_id = $1 AND asked_id = $2 AND type = $3 AND seasons = $4 AND state IN ('new', 'accepted') FOR KEY SHARE",
                row => row.GetGuid(0), cancellationToken, instanceId, title.AskedId, type, seasons);
            if (found is not [var requestId]) continue;
            if (await AddPersonAsync(transaction, viewer, requestId, cancellationToken) is { } error) return (null, error);
            await transaction.CommitAsync(cancellationToken);
            return (requestId, null);
        }

        return (null, new ApiError(409, "changed", "Ta prośba właśnie się zmieniła. Spróbuj ponownie."));
    }

    /// <summary>„Też chcę”.</summary>
    public async Task<ApiError?> JoinAsync(Guid viewer, Guid requestId, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var instances = await transaction.QueryAsync("SELECT instance_id FROM user_data.requests WHERE request_id = $1", row => row.GetGuid(0), cancellationToken, requestId);
        if (instances is not [var instanceId] || await LockAsync(transaction, viewer, instanceId, cancellationToken) is not null) return NoRequest;
        var open = await transaction.QueryAsync("SELECT 1 FROM user_data.requests WHERE request_id = $1 AND state IN ('new', 'accepted') FOR KEY SHARE", row => true, cancellationToken, requestId);
        if (open.Count == 0) return NoRequest;
        if (await AddPersonAsync(transaction, viewer, requestId, cancellationToken) is { } error) return error;
        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    /// <summary>Wycofuje moją prośbę albo usuwa zakończoną z listy. Prośba bez chętnych znika.</summary>
    public Task LeaveAsync(Guid viewer, Guid requestId, CancellationToken cancellationToken) =>
        database.ExecuteAsync("DELETE FROM user_data.request_people WHERE request_id = $1 AND user_id = $2", cancellationToken, requestId, viewer);

    /// <summary>Odebranie serwera czeka na koniec zapisu, a potem usuwa także tę prośbę. Druga blokada pilnuje limitu przy kliknięciach naraz.</summary>
    private static async Task<ApiError?> LockAsync(NpgsqlTransaction transaction, Guid viewer, Guid instanceId, CancellationToken cancellationToken)
    {
        await transaction.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended('requests:' || $1::text, 0))", cancellationToken, viewer);
        return (await transaction.QueryAsync("SELECT user_data.lock_assignment($1, $2)", row => row.GetBoolean(0), cancellationToken, instanceId, viewer)).Single() ? null : NoServer;
    }

    private static async Task<ApiError?> AddPersonAsync(NpgsqlTransaction transaction, Guid viewer, Guid requestId, CancellationToken cancellationToken)
    {
        var added = await transaction.ExecuteAsync("INSERT INTO user_data.request_people (request_id, user_id) VALUES ($1, $2) ON CONFLICT DO NOTHING", cancellationToken, requestId, viewer);
        if (added == 0) return null;
        var fits = await transaction.QueryAsync(
            $"SELECT (SELECT count(*) FROM user_data.requests r WHERE state IN ('new', 'accepted') AND {Mine}) <= (SELECT max_open FROM user_data.request_settings)", row => row.GetBoolean(0), cancellationToken, viewer);
        return fits.Single() ? null : TooMany;
    }

    public async Task<object> ListMineAsync(Guid viewer, string? lang, CancellationToken cancellationToken)
    {
        var rows = await database.QueryAsync(
            $"""
            SELECT r.request_id, r.asked_id, r.type, r.seasons, r.state, r.reason, r.created_at, r.changed_at, s.name, r.instance_id,
                (SELECT count(*)::integer FROM user_data.request_people p WHERE p.request_id = r.request_id)
            FROM user_data.requests r JOIN user_data.servers($1) s USING (instance_id) WHERE {Mine}
            ORDER BY r.state IN ('new', 'accepted') DESC, r.changed_at DESC, r.request_id LIMIT 200
            """, row => (AskedId: row.GetGuid(1), Row: Row(row)), cancellationToken, viewer);
        var names = await titles.NamesAsync(viewer, [.. rows.Select(row => row.AskedId).Distinct()], lang, cancellationToken);
        return new
        {
            limit = await LimitAsync(cancellationToken),
            open = await OpenCountAsync(viewer, cancellationToken),
            servers = await ScalarAsync("SELECT count(*)::integer FROM user_data.servers($1)", cancellationToken, viewer),
            requests = rows.Select(row => new { request = row.Row, title = names.GetValueOrDefault(row.AskedId) }),
        };
    }

    private static object Row(System.Data.Common.DbDataReader row) => new
    {
        requestId = row.GetGuid(0), type = row.GetString(2), seasons = row.GetFieldValue<int[]>(3), state = row.GetString(4), reason = row.Nullable<string>(5),
        createdAt = row.GetDateTime(6), changedAt = row.GetDateTime(7), server = row.GetString(8), serverId = row.GetGuid(9), people = row.GetInt32(10),
    };

    // ---------- dla administratorów ----------

    /// <param name="servers">Serwery, którymi ta osoba zarządza. Null: wszystkie.</param>
    public Task<int> NewCountAsync(Guid[]? servers, CancellationToken cancellationToken) =>
        ScalarAsync("SELECT count(*)::integer FROM user_data.requests WHERE state = 'new' AND ($1::uuid[] IS NULL OR instance_id = ANY ($1))", cancellationToken, (object?)servers);

    /// <param name="mediaId">Tylko otwarte prośby o ten tytuł, bez względu na stan. Null: wszystkie prośby w tym stanie.</param>
    public async Task<object> ListAsync(Guid viewer, Guid[]? servers, string state, Guid? mediaId, int page, string? lang, CancellationToken cancellationToken)
    {
        const string allowed = "($1::uuid[] IS NULL OR r.instance_id = ANY ($1))";
        page = Math.Clamp(page, 1, 100_000);
        var counts = (await database.QueryAsync(
            $"""
            SELECT count(*) FILTER (WHERE state = 'new')::integer, count(*) FILTER (WHERE state = 'accepted')::integer, count(*) FILTER (WHERE state = 'rejected')::integer,
                count(*) FILTER (WHERE state = 'done')::integer FROM user_data.requests r WHERE {allowed}
            """, row => new RequestCounts(row.GetInt32(0), row.GetInt32(1), row.GetInt32(2), row.GetInt32(3)), cancellationToken, (object?)servers)).Single();
        // Nowe i przyjęte od tych, na które czeka najwięcej osób, a zakończone od ostatnich.
        var rows = await database.QueryAsync(
            $"""
            SELECT r.request_id, r.asked_id, r.type, r.seasons, r.state, r.reason, r.created_at, r.changed_at, coalesce(user_data.server_name(r.instance_id), ''), r.instance_id, p.people, p.ids
            FROM user_data.requests r
            CROSS JOIN LATERAL (SELECT count(*)::integer AS people, array_agg(user_id ORDER BY added_at, user_id) AS ids FROM user_data.request_people WHERE request_id = r.request_id) p
            WHERE {allowed} AND CASE WHEN $5::uuid IS NULL THEN r.state = $2 ELSE r.request_id IN (SELECT request_id FROM user_data.title_requests($1) WHERE media_id = $5) END
            ORDER BY CASE WHEN r.state IN ('new', 'accepted') THEN p.people END DESC NULLS LAST, CASE WHEN r.state IN ('new', 'accepted') THEN r.created_at END, r.changed_at DESC, r.request_id
            LIMIT $3 OFFSET $4
            """, row => (AskedId: row.GetGuid(1), Row: Row(row), People: row.GetFieldValue<Guid[]>(11)), cancellationToken, servers, state, PageSize, (page - 1) * PageSize, mediaId);
        var names = await titles.NamesAsync(viewer, [.. rows.Select(row => row.AskedId).Distinct()], lang, cancellationToken);
        var people = (await identity.QueryAsync("SELECT user_id, display_name FROM identity.users WHERE user_id = ANY ($1)", row => (row.GetGuid(0), row.GetString(1)), cancellationToken,
            rows.SelectMany(row => row.People).Distinct().ToArray())).ToDictionary();
        return new
        {
            page, pageSize = PageSize, counts,
            requests = rows.Select(row => new { request = row.Row, title = names.GetValueOrDefault(row.AskedId), people = row.People.Where(people.ContainsKey).Select(id => people[id]), personIds = row.People.Where(people.ContainsKey) }),
        };
    }

    public async Task<Guid?> ServerAsync(Guid requestId, CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT instance_id FROM user_data.requests WHERE request_id = $1", row => (Guid?)row.GetGuid(0), cancellationToken, requestId)).FirstOrDefault();

    /// <summary>Ponowienie tej samej decyzji niczego nie zmienia i nie wysyła drugiego powiadomienia.</summary>
    public async Task<ApiError?> DecideAsync(Guid requestId, string state, string? reason, CancellationToken cancellationToken)
    {
        try
        {
            if (await database.ExecuteAsync("UPDATE user_data.requests SET state = $2, reason = $3, changed_at = now() WHERE request_id = $1 AND state NOT IN ('done', $2)",
                cancellationToken, requestId, state, reason) > 0) return null;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return new ApiError(409, "request_exists", "Jest już nowsza prośba o ten sam tytuł.");
        }

        return (await database.QueryAsync("SELECT state FROM user_data.requests WHERE request_id = $1", row => row.GetString(0), cancellationToken, requestId)) is not [var now] ? NoRequest
            : now == state ? null : new ApiError(409, "request_done", "Ta prośba jest już spełniona.");
    }

    public static ApiError Invalid(string field) => new(422, "invalid_data", "Brak pola albo ma złą wartość.", field);

    private async Task<int> ScalarAsync(string sql, CancellationToken cancellationToken, params object?[] parameters) => (await database.QueryAsync(sql, row => row.GetInt32(0), cancellationToken, parameters)).Single();
}
