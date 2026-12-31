using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Integrations;
using Filmodex.Api.Plugin;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Movies;

public sealed record RefreshRequest(Guid[]? MediaIds);

/// <summary>
/// Ręczne odświeżanie. Każda informacja wraca ze swojego źródła: z TMDB i TVDB przez kolejkę workera, a z Jellyfina
/// przez prośbę, którą plugin odbiera w /status. Pola poprawione ręcznie i wyłączone w zakresie importu chroni zwykły import.
/// </summary>
public sealed class RefreshService(
    [FromKeyedServices(DbRole.Availability)] NpgsqlDataSource availability, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog,
    InstanceStore instances, ImportSettings import, AuditLog audit)
{
    private const int MaxSelected = 500;

    /// <summary>Plugin, który dostał prośbę, wysyła dane najwyżej dwa razy w odstępie godziny.</summary>
    private static readonly TimeSpan NoReply = TimeSpan.FromHours(2);

    /// <summary>Czyje serwery i czy wolno użyć TMDB i TVDB. Null oznacza wszystkie serwery.</summary>
    private readonly record struct Scope(Guid[]? Instances, bool Sources)
    {
        public static Scope For(ClaimsPrincipal user) => user.CanModerate() ? new Scope(null, true) : new Scope(user.OwnInstances(), false);
    }

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin/refresh").RequireAuthorization(SessionAuthentication.RefreshTitles);
        group.MapPost("", async Task<IResult> (RefreshRequest request, ClaimsPrincipal user, RefreshService service, CancellationToken cancellationToken) =>
            request.MediaIds is { Length: >= 1 and <= MaxSelected } titles
                ? Results.Ok(await service.RequestAsync([.. titles.Distinct()], Scope.For(user), user.Id(), cancellationToken))
                : new ApiError(422, "invalid_data", $"Wskaż od 1 do {MaxSelected} tytułów.", "mediaIds"));
        // Filtry są w adresie, tak samo jak przy liście, więc obejmują dokładnie te tytuły, które widać.
        group.MapPost("/matching", async (MovieFilter filter, ClaimsPrincipal user, MovieSearch search, RefreshService service, CancellationToken cancellationToken) =>
            await service.RequestAsync(await search.MatchingAsync(user.Id(), filter, cancellationToken), Scope.For(user), user.Id(), cancellationToken))
            .WithMetadata(new LoadAttribute(Load.Search)).AddEndpointFilter(MovieFilter.RefuseWrong);
        group.MapGet("", async (ClaimsPrincipal user, RefreshService service, CancellationToken cancellationToken, Guid[]? mediaIds = null) =>
            await service.QueueAsync(mediaIds ?? [], Scope.For(user), cancellationToken));
        group.MapGet("/{mediaId:guid}", async (Guid mediaId, ClaimsPrincipal user, RefreshService service, CancellationToken cancellationToken) =>
            await service.TitleAsync(mediaId, Scope.For(user), cancellationToken));
    }

    /// <summary>
    /// Do 100 kopii, o które portal prosi ten serwer. Do setki lista jest stała, aż przyjdą nowsze dane. Dłuższa kolejka się przewija,
    /// żeby kopie, których plugin nie może teraz przysłać, nie zajęły jej na dobę.
    /// </summary>
    public Task<List<string>> TakeAsync(Guid instanceId, CancellationToken cancellationToken) => availability.QueryAsync(
        """
        UPDATE availability.refresh_requests SET asked_at = now(), first_asked_at = coalesce(first_asked_at, now())
        WHERE instance_id = $1 AND copy_id IN (
            SELECT copy_id FROM availability.refresh_states WHERE instance_id = $1 AND state IN ('waiting', 'asked')
            ORDER BY asked_at NULLS FIRST, requested_at, copy_id LIMIT 100)
        RETURNING copy_id
        """, row => row.GetString(0), cancellationToken, instanceId);

    private async Task<object> RequestAsync(Guid[] titles, Scope scope, Guid user, CancellationToken cancellationToken)
    {
        // Danych nowszych niż doba nikt nie pobiera ponownie. Zajęte też są w wyniku, bo osoba, która klika drugi raz, ma zobaczyć tę samą kolejkę.
        var tmdb = scope.Sources ? await StateAsync(SourceTables.Tmdb, cancellationToken) : null;
        var (asked, newTmdb) = await AskAsync(SourceTables.Tmdb, tmdb, titles, cancellationToken);
        var tvdb = scope.Sources ? await StateAsync(SourceTables.Tvdb, cancellationToken) : null;
        var (lists, newTvdb) = await AskAsync(SourceTables.Tvdb, tvdb, titles, cancellationToken);

        await availability.ExecuteAsync(
            CopyRequest("c.media_id = ANY ($2) AND EXISTS (SELECT FROM availability.instances i WHERE i.instance_id = c.instance_id AND i.is_active) AND ($3::uuid[] IS NULL OR c.instance_id = ANY ($3))"),
            cancellationToken, user, titles, scope.Instances);
        var copies = await availability.QueryAsync(
            """
            SELECT s.instance_id, i.name, s.media_id FROM availability.refresh_states s JOIN availability.instances i USING (instance_id)
            WHERE s.media_id = ANY ($1) AND s.state IN ('waiting', 'asked') AND i.is_active AND ($2::uuid[] IS NULL OR s.instance_id = ANY ($2)) ORDER BY i.name, 1
            """, row => (Server: (Id: row.GetGuid(0), Name: row.GetString(1)), Title: row.GetGuid(2)), cancellationToken, titles, scope.Instances);
        var servers = copies.GroupBy(row => row.Server).Select(server => new { name = server.Key.Name, files = server.Count() }).ToArray();
        await audit.WriteAsync(user, "refresh_requested", cancellationToken, details: new { titles = titles.Length, tmdb = asked.Count, files = copies.Count, fresh = newTmdb.Union(newTvdb).Count() });
        return new
        {
            titles = titles.Length,
            tmdb,
            tmdbTitles = asked.Count,
            tvdbTitles = lists.Count,
            // O tyle tytułów portal nie zapytał TMDB albo TVDB, bo ich dane są nowe.
            fresh = newTmdb.Union(newTvdb).Count(),
            servers,
            // Tych nie ma skąd odświeżyć.
            nowhere = titles.Except(asked).Except(lists).Except(newTmdb).Except(newTvdb).Except(copies.Select(row => row.Title)).Count(),
        };
    }

    /// <summary>
    /// Zapytanie, które prosi serwery o ponowne przysłanie kopii. $1 to osoba. Dopóki kopia nie przyjdzie, jej suma w porównaniu jest pusta
    /// (SyncCompare), więc plugin przyśle ją także wtedy, gdy nic się w niej nie zmieniło.
    /// </summary>
    private static string CopyRequest(string copies) =>
        $"""
        INSERT INTO availability.refresh_requests AS r (instance_id, copy_id, revision, requested_by)
        SELECT c.instance_id, c.copy_id, c.revision, $1 FROM availability.copies c WHERE c.removed_at IS NULL AND {copies} ORDER BY 1, 2
        ON CONFLICT (instance_id, copy_id) DO UPDATE SET revision = excluded.revision, requested_by = excluded.requested_by, requested_at = now(),
            first_asked_at = NULL, asked_at = NULL
        WHERE NOT EXISTS (SELECT FROM availability.refresh_states s WHERE s.instance_id = r.instance_id AND s.copy_id = r.copy_id AND s.state IN ('waiting', 'asked'))
        """;

    /// <summary>Po decyzji moderatora: opis, gatunki i tytuły pozycji portal zapisuje dopiero przy filmie. Odcinki biorą wszystko z serialu.</summary>
    public static Task RereadGroupAsync(NpgsqlTransaction copies, Guid user, Guid instanceId, string key, CancellationToken cancellationToken) =>
        copies.ExecuteAsync(CopyRequest("c.type <> 'episode' AND c.instance_id = $2 AND c.match_key = $3"), cancellationToken, user, instanceId, key);

    /// <summary>
    /// Po ręcznej zmianie tytułów: pole oddane importowi wraca z serwera, a po zmianie ID kopie z tymi ID trzeba dopasować od nowa,
    /// także te, które czekają na moderację.
    /// </summary>
    public static Task RereadAsync(NpgsqlDataSource availability, Guid user, Guid[] titles, string[] ids, CancellationToken cancellationToken) =>
        availability.ExecuteAsync(CopyRequest("c.type <> 'episode' AND (c.media_id = ANY ($2) OR c.source_imdb = ANY ($3) OR c.source_tmdb = ANY ($3) OR c.source_tvdb = ANY ($3))"),
            cancellationToken, user, titles, ids);

    /// <summary>Po włączeniu automatycznego dodawania: nowe filmy, które na nie czekały.</summary>
    public Task RereadNewAsync(Guid user, CancellationToken cancellationToken) => availability.ExecuteAsync(CopyRequest("c.pending_reason = 'new_film'"), cancellationToken, user);

    /// <summary>Stawia tytuły na początku kolejki usługi.</summary>
    /// <returns>Te, o które da się zapytać, także czekające już wcześniej, oraz te, których dane są nowe.</returns>
    private async Task<(List<Guid> Asked, List<Guid> New)> AskAsync(SourceTables tables, string? state, Guid[] titles, CancellationToken cancellationToken)
    {
        if (state is not ("ready" or "delayed")) return ([], []);
        var found = await catalog.QueryAsync(
            $"""
            WITH wanted AS (
                SELECT v.media_id, EXISTS (SELECT FROM catalog.data_ages a WHERE a.media_id = v.media_id AND a.service = '{tables.Service}' AND a.is_new) AS is_new
                FROM {tables.Titles} v JOIN catalog.media m USING (media_id) WHERE v.media_id = ANY ($1) AND v.lookup IS NOT NULL AND m.hidden_at IS NULL),
            added AS (
                INSERT INTO {tables.Queue} AS q (media_id, priority) SELECT media_id, 1 FROM wanted WHERE NOT is_new ORDER BY media_id
                ON CONFLICT (media_id) DO UPDATE SET priority = 1, attempts = 0 WHERE q.priority > 1)
            SELECT media_id, is_new FROM wanted
            """, row => (Id: row.GetGuid(0), IsNew: row.GetBoolean(1)), cancellationToken, titles);
        return ([.. found.Where(title => !title.IsNew).Select(title => title.Id)], [.. found.Where(title => title.IsNew).Select(title => title.Id)]);
    }

    /// <summary>ready, delayed (przerwa albo wstrzymanie), disabled albo rejected (klucz odrzucony, więc nie ma na co czekać).</summary>
    private async Task<string> StateAsync(SourceTables tables, CancellationToken cancellationToken) => (await catalog.QueryAsync(
        $"""
        SELECT CASE WHEN NOT enabled THEN 'disabled' WHEN error IN ('invalid_key', 'account_blocked') THEN 'rejected'
            WHEN paused OR paused_until > now() THEN 'delayed' ELSE 'ready' END FROM {tables.Settings}
        """, row => row.GetString(0), cancellationToken)).Single();

    /// <summary>Cała kolejka ręcznych próśb i to, które z podanych filmów jeszcze czekają.</summary>
    private async Task<object> QueueAsync(Guid[] titles, Scope scope, CancellationToken cancellationToken)
    {
        async Task<List<Guid>> AskedAsync(SourceTables tables) => !scope.Sources ? []
            : await catalog.QueryAsync($"SELECT media_id FROM {tables.Queue} WHERE priority = 1", row => row.GetGuid(0), cancellationToken);
        var (tmdb, tvdb) = (await AskedAsync(SourceTables.Tmdb), await AskedAsync(SourceTables.Tvdb));
        var copies = await availability.QueryAsync(
            """
            SELECT i.name, count(*)::int, array_agg(DISTINCT s.media_id) FILTER (WHERE s.media_id = ANY ($2)) FROM availability.refresh_states s
            JOIN availability.instances i USING (instance_id)
            WHERE s.state IN ('waiting', 'asked') AND ($1::uuid[] IS NULL OR s.instance_id = ANY ($1)) GROUP BY i.instance_id, i.name ORDER BY i.name, i.instance_id
            """, row => (Name: row.GetString(0), Files: row.GetInt32(1), Titles: row.Nullable<Guid[]>(2) ?? []), cancellationToken, scope.Instances, titles);
        return new
        {
            tmdb = scope.Sources ? await StateAsync(SourceTables.Tmdb, cancellationToken) : null,
            tvdb = scope.Sources ? await StateAsync(SourceTables.Tvdb, cancellationToken) : null,
            fields = await import.FieldsAsync(cancellationToken),
            tmdbTitles = tmdb.Count,
            tmdbSeconds = (long)(tmdb.Count * ScanEstimate.Interval("normal").TotalSeconds),
            tvdbTitles = tvdb.Count,
            // Zwykle dwa zapytania na serial.
            tvdbSeconds = (long)(tvdb.Count * 2 * ScanEstimate.Interval("normal").TotalSeconds),
            servers = copies.Select(server => new { name = server.Name, files = server.Files }),
            waiting = titles.Intersect([.. tmdb, .. tvdb, .. copies.SelectMany(server => server.Titles)]),
        };
    }

    private async Task<object> TitleAsync(Guid mediaId, Scope scope, CancellationToken cancellationToken)
    {
        // Film nie ma wpisu w TVDB, więc dostanie null.
        async Task<object?> TitleStateAsync(SourceTables tables) => !scope.Sources ? null : (await catalog.QueryAsync(
            $"""
            SELECT v.lookup IS NOT NULL, EXISTS (SELECT FROM {tables.Queue} q WHERE q.media_id = v.media_id), v.checked_at, v.error IS NOT NULL,
                EXISTS (SELECT FROM catalog.data_ages a WHERE a.media_id = v.media_id AND a.service = '{tables.Service}' AND a.is_new) FROM {tables.Titles} v WHERE v.media_id = $1
            """, row => new { hasId = row.GetBoolean(0), waiting = row.GetBoolean(1), checkedAt = row.Nullable<DateTime?>(2), failed = row.GetBoolean(3), isNew = row.GetBoolean(4) }, cancellationToken, mediaId)).FirstOrDefault();
        // Tytuł spoza serwerów ma z TMDB także opis, gatunki i plakat.
        var fromTmdb = (await catalog.QueryAsync("SELECT from_tmdb FROM catalog.media WHERE media_id = $1", row => row.GetBoolean(0), cancellationToken, mediaId)).FirstOrDefault();
        var rows = await availability.QueryAsync(
            """
            SELECT i.instance_id, i.name, i.is_active, i.plugin_version, count(*) FILTER (WHERE c.removed_at IS NULL)::int,
                count(*) FILTER (WHERE s.state IN ('waiting', 'asked'))::int, min(s.first_asked_at) FILTER (WHERE s.state = 'asked'),
                count(*) FILTER (WHERE s.state = 'done')::int, count(*) FILTER (WHERE s.state = 'expired')::int, count(*) FILTER (WHERE s.state = 'removed')::int, max(s.finished_at)
            FROM availability.copies c JOIN availability.instances i USING (instance_id) LEFT JOIN (
                SELECT *, max(requested_at) OVER (PARTITION BY instance_id) AS last FROM availability.refresh_states WHERE media_id = $1
            -- Usunięty plik liczy się tylko wtedy, gdy ostatnia prośba też o niego pytała.
            ) s ON s.instance_id = c.instance_id AND s.copy_id = c.copy_id AND (s.state <> 'removed' OR s.requested_at = s.last)
            WHERE c.media_id = $1 AND ($2::uuid[] IS NULL OR c.instance_id = ANY ($2)) AND (c.removed_at IS NULL OR s.state IS NOT NULL)
            GROUP BY i.instance_id ORDER BY i.name, i.instance_id
            """, row => (Id: row.GetGuid(0), Name: row.GetString(1), Active: row.GetBoolean(2), Plugin: row.Nullable<string>(3), Files: row.GetInt32(4), Open: row.GetInt32(5),
                AskedAt: row.Nullable<DateTime?>(6), Came: row.GetInt32(7), Missed: row.GetInt32(8), Gone: row.GetInt32(9), FinishedAt: row.Nullable<DateTime?>(10)), cancellationToken, mediaId, scope.Instances);
        var seen = await instances.LastSeenAsync(cancellationToken);
        var now = DateTime.UtcNow;
        return new
        {
            tmdbState = scope.Sources ? await StateAsync(SourceTables.Tmdb, cancellationToken) : null,
            tmdb = await TitleStateAsync(SourceTables.Tmdb),
            tvdbState = scope.Sources ? await StateAsync(SourceTables.Tvdb, cancellationToken) : null,
            tvdb = await TitleStateAsync(SourceTables.Tvdb),
            fromTmdb,
            // Co przychodzi z Jellyfina poza tytułem, okładką i plikami.
            fields = await import.FieldsAsync(cancellationToken),
            servers = rows.Select(row =>
            {
                var lastSeen = seen.GetValueOrDefault(row.Id);
                return new
                {
                    name = row.Name, files = row.Files, pluginVersion = row.Plugin, lastSeenAt = lastSeen, finishedAt = row.FinishedAt,
                    // Ile plików z ostatniej prośby odświeżono, ile nie przyszło na czas i ile zniknęło z serwera.
                    came = row.Came, missed = row.Missed, gone = row.Gone,
                    // idle: nikt jeszcze nie prosił. waiting: plugin jeszcze nie odebrał prośby, a asked: już ją ma. partly: przyszła tylko część plików.
                    state = !row.Active ? "inactive"
                        : row.Open == 0 ? (row.Came, row.Missed, row.Gone) switch { (0, 0, 0) => "idle", (> 0, 0, 0) => "done", (> 0, _, _) => "partly", (_, > 0, _) => "expired", _ => "removed" }
                        : lastSeen is null || now - lastSeen > InstanceRow.Silence ? "silent" : row.AskedAt is null ? "waiting" : now - row.AskedAt > NoReply ? "noReply" : "asked",
                };
            }),
        };
    }
}
