using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Integrations;
using Filmodex.Api.Movies;
using Filmodex.Api.Personal;
using Filmodex.Api.Requests;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Adaptations;

public sealed record WikidataRequest(bool Enabled);

/// <summary>
/// Kolekcje „na podstawie tego samego”: ekranizacje jednej książki, sztuki albo komiksu i wersje jednego filmu.
/// „Mam” oznacza plik na serwerze widocznym dla tej osoby, tak samo jak w kolekcjach serii.
/// </summary>
public sealed class Works([FromKeyedServices(DbRole.Search)] NpgsqlDataSource database, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, MovieSearch search, TileMarks marks, RateLimiter limiter)
{
    private const int PageSize = 48, InRow = 12;

    // Ukrytych tytułów widok nie podaje. Kolekcja jest dopiero od dwóch tytułów, z których choć jeden jest w katalogu.
    private const string Counted = """
        titles AS MATERIALIZED (SELECT t.* FROM catalog.all_work_titles t JOIN catalog.known_works w USING (work_id) WHERE w.shown),
        counted AS (SELECT work_id, count(*) FILTER (WHERE NOT vague)::int AS total, count(media_id)::int AS known FROM titles GROUP BY work_id HAVING count(*) FILTER (WHERE NOT vague) >= 2 AND count(media_id) > 0)
        """;

    private static string Name(string column) => $"CASE WHEN $1 = 'en' THEN w.{column}_en ELSE w.{column}_pl END";

    public async Task<object> ListAsync(Guid viewer, int page, string? lang, CancellationToken cancellationToken)
    {
        page = Math.Clamp(page, 1, 100_000);
        var collation = lang == "pl" ? "pl-x-icu" : "en-x-icu";
        var rows = await database.QueryAsync(
            $"""
            WITH {Counted}, mine AS MATERIALIZED (SELECT DISTINCT media_id FROM availability.visible_copies($2)),
            -- IN, a nie JOIN: baza myli się co do liczby tytułów tej osoby i przy dużej bibliotece porównywałaby każdy z każdym.
            known AS MATERIALIZED (SELECT work_id, media_id, media_id IN (SELECT media_id FROM mine) AS own FROM titles WHERE media_id IS NOT NULL), shown AS (
                SELECT w.work_id, {Name("title")} AS title, {Name("author")} AS author, w.kind, c.total, count(*) OVER ()::int AS found
                FROM counted c JOIN catalog.known_works w USING (work_id) ORDER BY ({Name("title")}) COLLATE "{collation}", w.work_id LIMIT {PageSize} OFFSET {(page - 1) * PageSize}
            )
            SELECT work_id, title, author, kind, total, found, (SELECT count(*)::int FROM known t WHERE t.work_id = shown.work_id AND own), ARRAY(
                SELECT '/api/covers/' || v.sha256 FROM known t JOIN catalog.media m USING (media_id) JOIN catalog.covers v ON v.sha256 = m.cover_sha256 AND v.picture IS NOT NULL
                WHERE t.work_id = shown.work_id ORDER BY t.own DESC, m.year DESC NULLS LAST, m.media_id LIMIT 4)
            FROM shown ORDER BY title COLLATE "{collation}", work_id
            """,
            row => (Found: row.GetInt32(5), Item: new
            {
                workId = row.GetInt32(0), title = row.GetString(1), author = row.Nullable<string>(2), kind = row.GetString(3), total = row.GetInt32(4), owned = row.GetInt32(6), coverUrls = row.GetFieldValue<string[]>(7),
            }), cancellationToken, lang ?? "", viewer);
        return new { total = rows.Count > 0 ? rows[0].Found : 0, page, pageSize = PageSize, works = rows.Select(row => row.Item) };
    }

    private sealed record Title(int WorkId, int ItemId, Guid? MediaId, string Type, string? Name, int? Year, int? Tmdb, string? Imdb, bool Original, bool Vague, bool Unknown);

    /// <summary>Jedno dzieło ze wszystkimi tytułami, od najnowszego. Null, gdy nie ma z niego kolekcji.</summary>
    public async Task<object?> OneAsync(Guid viewer, int workId, string? lang, CancellationToken cancellationToken) => (await ReadAsync(viewer, [workId], null, lang, cancellationToken)).FirstOrDefault();

    /// <summary>Inne adaptacje tego samego, do strony tytułu. Najpierw te, które ta osoba ma.</summary>
    public async Task<object> OfTitleAsync(Guid viewer, Guid mediaId, string? lang, CancellationToken cancellationToken)
    {
        var works = await database.QueryAsync("SELECT o FROM catalog.works_of($1) o JOIN catalog.known_works w ON w.work_id = o WHERE w.shown", row => row.GetInt32(0), cancellationToken, mediaId);
        return new { works = works.Count == 0 ? [] : await ReadAsync(viewer, [.. works], mediaId, lang, cancellationToken) };
    }

    private async Task<List<object>> ReadAsync(Guid viewer, int[] works, Guid? except, string? lang, CancellationToken cancellationToken)
    {
        var names = await database.QueryAsync($"SELECT w.work_id, {Name("title")}, {Name("author")}, w.kind, w.year FROM catalog.known_works w WHERE w.work_id = ANY ($2) AND w.shown ORDER BY w.kind IN ('film', 'series'), w.year NULLS LAST, w.work_id",
            row => (Id: row.GetInt32(0), Title: row.GetString(1), Author: row.Nullable<string>(2), Kind: row.GetString(3), Year: row.Nullable<int?>(4)), cancellationToken, lang ?? "", works);
        if (names.Count == 0) return [];
        var titles = (await database.QueryAsync(
            """
            SELECT work_id, item_id, media_id, type, CASE WHEN $1 = 'en' THEN coalesce(title_en, title_pl) ELSE coalesce(title_pl, title_en) END, year, tmdb_id, imdb_id, original, vague, unknown
            FROM catalog.work_titles WHERE work_id = ANY ($2)
            """, row => new Title(row.GetInt32(0), row.GetInt32(1), row.Nullable<Guid?>(2), row.GetString(3), row.Nullable<string>(4), row.Nullable<int?>(5), row.Nullable<int?>(6), row.Nullable<string>(7), row.GetBoolean(8), row.GetBoolean(9), row.GetBoolean(10)),
            cancellationToken, lang ?? "", works)).Where(title => !title.Vague || title.Name is not null).ToLookup(title => title.WorkId);
        Guid[] ids = [.. titles.SelectMany(group => group).Select(title => title.MediaId).OfType<Guid>().Distinct()];
        var movies = ids.Length == 0 ? [] : (await search.FindAsync(viewer, new MovieFilter(lang), ids, cancellationToken, ids.Length)).Movies.ToDictionary(movie => movie.MediaId);
        var mine = await marks.ReadAsync(viewer, ids, [], cancellationToken);
        var thisYear = DateTime.UtcNow.Year;
        List<object> found = [];
        foreach (var work in names)
        {
            var all = titles[work.Id].Select(title => (Title: title, Movie: title.MediaId is { } id ? movies.GetValueOrDefault(id) : null)).ToList();
            var total = all.Count(item => !item.Title.Vague);
            if (total < 2 || all.TrueForAll(item => item.Movie is null)) continue;
            var sorted = all.OrderByDescending(item => item.Movie?.Year ?? item.Title.Year ?? 0).ThenBy(item => item.Movie?.Title ?? item.Title.Name, StringComparer.Ordinal).ThenBy(item => item.Title.ItemId).ToList();
            var shown = except is null ? sorted
                : [.. sorted.Where(item => item.Title.MediaId != except).OrderByDescending(item => item.Movie?.ServerCount > 0).ThenByDescending(item => item.Movie is not null).ThenBy(item => item.Title.Vague).Take(InRow)];
            found.Add(new
            {
                workId = work.Id, title = work.Title, author = work.Author, kind = work.Kind, year = work.Year, total, owned = all.Count(item => item.Movie?.ServerCount > 0),
                // Czy tytuł, z którego strony ktoś pyta, sam jest pierwowzorem.
                isOriginal = except is not null && all.Exists(item => item.Title.MediaId == except && item.Title.Original),
                parts = shown.Select(item => new
                {
                    itemId = item.Title.ItemId, type = item.Movie?.Type ?? item.Title.Type, title = item.Movie?.Title ?? item.Title.Name, year = item.Movie?.Year ?? item.Title.Year, original = item.Title.Original, released = (string?)null,
                    state = item.Movie switch { { ServerCount: > 0 } => "here", { IsAnnouncement: true } => "announced", not null => "catalog", _ => item.Title.Year > thisYear ? "announced" : "missing" },
                    watched = item.Title.MediaId is { } seen && mine.History.GetValueOrDefault(seen)?.IsWatched == true,
                    movie = item.Movie is null ? null : MovieEndpoints.Tile(item.Movie, mine),
                    // Do prośby o tytuł spoza katalogu. Adres składa portal z samego numeru.
                    link = item.Movie is not null ? null : TitleLink.Address(item.Title.Type, item.Title.Tmdb, item.Title.Imdb),
                    // Śledzić da się tylko tytuł z numerem TMDB, bo z niego portal bierze daty premier.
                    canTrack = item.Movie is null && item.Title is { Tmdb: not null, Unknown: false },
                }),
            });
        }

        return found;
    }

    /// <summary>
    /// Tytuł spoza katalogu, który ktoś chce śledzić. Trafia do katalogu tą samą drogą i z tym samym dziennym limitem co prośba, a dane i plakat pobierze potem worker.
    /// </summary>
    public async Task<(Guid? MediaId, ApiError? Error)> AddAsync(Guid viewer, int itemId, CancellationToken cancellationToken)
    {
        var missing = new ApiError(404, "not_found", "Nie ma takiego tytułu.");
        var found = (await catalog.QueryAsync(
            """
            SELECT t.media_id, t.tmdb_id IS NOT NULL AND NOT t.unknown AND NOT EXISTS (SELECT FROM catalog.media m WHERE m.media_id = catalog.known_title(t.type, t.tmdb_id, t.imdb_id) AND NOT m.incomplete), (SELECT enabled FROM catalog.vod_settings)
            FROM catalog.work_titles t JOIN catalog.known_works w USING (work_id) WHERE t.item_id = $1 AND w.shown LIMIT 1
            """, row => (MediaId: row.Nullable<Guid?>(0), IsNew: row.GetBoolean(1), Enabled: row.GetBoolean(2)), cancellationToken, itemId)).ToArray();
        if (found is not [var title]) return (null, missing);
        if (title.MediaId is not null) return (title.MediaId, null);
        if (!title.IsNew || !title.Enabled) return (null, missing);
        if (await limiter.HitAsync($"new-titles:{viewer}", AskedTitles.NewPerDay, TimeSpan.FromDays(1), cancellationToken) is not null)
            return (null, new ApiError(429, "too_many_new_titles", $"W ciągu doby można dodać do katalogu najwyżej {AskedTitles.NewPerDay} nowych tytułów."));
        // Tytuł w kwarantannie, który ktoś chce śledzić, widać od razu, tak jak po prośbie.
        await catalog.ExecuteAsync("UPDATE catalog.media SET added_by = 'request' WHERE incomplete AND media_id = (SELECT catalog.known_title(i.type, i.tmdb_id, i.imdb_id) FROM catalog.work_items i WHERE i.item_id = $1)", cancellationToken, itemId);
        // Gdy ktoś inny dodał go w tej samej chwili, bierzemy tamten wpis.
        var added = (await catalog.QueryAsync(
            """
            SELECT coalesce(catalog.add_title(i.type, i.tmdb_id, i.imdb_id, i.title_pl, i.title_en, i.year, NULL, coalesce(i.year > extract(year FROM now()), false), 'request', NULL, now()), catalog.known_title(i.type, i.tmdb_id, i.imdb_id))
            FROM catalog.work_items i WHERE i.item_id = $1
            """, row => row.Nullable<Guid?>(0), cancellationToken, itemId)).FirstOrDefault();
        return added is null ? (null, missing) : (added, null);
    }
}

public static class AdaptationEndpoints
{
    public static void MapAdaptations(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/works", (ClaimsPrincipal user, Works works, CancellationToken cancellationToken, int page = 1, string? lang = null) => works.ListAsync(user.Id(), page, lang, cancellationToken));
        app.MapGet("/api/works/{workId:int}", async Task<IResult> (int workId, ClaimsPrincipal user, Works works, CancellationToken cancellationToken, string? lang = null) =>
            await works.OneAsync(user.Id(), workId, lang, cancellationToken) is { } work ? Results.Ok(work) : new ApiError(404, "not_found", "Nie ma takiej kolekcji."));
        app.MapGet("/api/movies/{mediaId:guid}/adaptations", (Guid mediaId, ClaimsPrincipal user, Works works, CancellationToken cancellationToken, string? lang = null) => works.OfTitleAsync(user.Id(), mediaId, lang, cancellationToken));

        // Pobiera worker. API tylko zapisuje decyzję głównego administratora.
        var settings = app.MapGroup("/api/admin/wikidata").RequireAuthorization(SessionAuthentication.MainAdmin);
        settings.MapGet("", async ([FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, CancellationToken cancellationToken) => (await catalog.QueryAsync(
            """
            SELECT s.enabled, s.error, s.error_at, CASE WHEN isfinite(s.paused_until) AND s.paused_until > now() THEN s.paused_until END, l.last_success_at,
                (SELECT count(*)::int FROM catalog.wikidata_checks c JOIN catalog.media m USING (media_id) WHERE m.hidden_at IS NULL AND m.added_by IS DISTINCT FROM 'work' AND c.checked_at IS NOT NULL),
                (SELECT count(DISTINCT e.media_id)::int FROM catalog.external_ids e JOIN catalog.media m USING (media_id) WHERE m.hidden_at IS NULL AND m.added_by IS DISTINCT FROM 'work' AND e.provider IN ('tmdb', 'imdb')),
                (SELECT count(*)::int FROM catalog.works WHERE shown AND NOT repeats)
            FROM catalog.wikidata_settings s JOIN catalog.tmdb_limiter l ON l.name = 'wikidata'
            """, row => new
            {
                enabled = row.GetBoolean(0), error = row.Nullable<string>(1), errorAt = row.Nullable<DateTime?>(2), pausedUntil = row.Nullable<DateTime?>(3), lastSuccessAt = row.Nullable<DateTime?>(4),
                titles = new { @checked = row.GetInt32(5), total = row.GetInt32(6) }, works = row.GetInt32(7),
            }, cancellationToken)).Single());
        settings.MapPut("", async (WikidataRequest request, ClaimsPrincipal user, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, AuditLog audit, CancellationToken cancellationToken) =>
        {
            // Tytuły powiązane dodają i usuwają cogodzinne porządki.
            // Ponowne włączenie zdejmuje blokadę, ale nie przerwę, o którą poprosiła usługa.
            await catalog.ExecuteAsync(
                """
                UPDATE catalog.wikidata_settings SET enabled = $1, error = CASE WHEN paused_until = 'infinity' THEN NULL ELSE error END, failures = CASE WHEN paused_until = 'infinity' THEN 0 ELSE failures END,
                    paused_until = CASE WHEN paused_until = 'infinity' THEN NULL ELSE paused_until END
                """, cancellationToken, request.Enabled);
            await audit.WriteAsync(user.Id(), "wikidata_settings_changed", cancellationToken, details: new { enabled = request.Enabled });
            return Results.NoContent();
        });
        WorkEditor.Map(app);
    }
}
