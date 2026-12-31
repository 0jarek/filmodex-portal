using System.Security.Claims;
using System.Text.RegularExpressions;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Personal;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Movies;

/// <summary>
/// Kolekcje filmów. „Mam” oznacza plik na serwerze widocznym dla tej osoby. O pozostałych filmach mówimy tylko to,
/// co i tak widać w katalogu, więc cudzych serwerów nie zdradzamy.
/// </summary>
public sealed partial class Collections(
    [FromKeyedServices(DbRole.Search)] NpgsqlDataSource database, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog,
    MovieSearch search, TileMarks marks, WatchHistory history, RateLimiter limiter)
{
    private const int PageSize = 48;
    public static readonly string[] Filters = ["incomplete", "started"];

    /// <summary>Warunek dla <c>catalog.collections c</c>: na stronie kolekcji jest coś poza tym jednym filmem. Inaczej link do niej nic nie daje.</summary>
    public const string HasMore = "(SELECT count(*) FROM catalog.collection_titles t WHERE t.collection_id = c.collection_id) > 1";

    /// <summary>Kolekcja, do której należy film, albo null. Także null, gdy portal zna z niej tylko ten film.</summary>
    public static async Task<object?> OfTitleAsync(Guid mediaId, string? lang, NpgsqlDataSource database, CancellationToken cancellationToken) => (await database.QueryAsync(
        $"SELECT collection_id, CASE WHEN $2 = 'en' THEN n.name_en ELSE n.name_pl END, c.name FROM catalog.collections c LEFT JOIN catalog.collection_names n USING (collection_id) WHERE media_id = $1 AND {HasMore}",
        row => new { collectionId = row.GetInt32(0), name = ShortName(row.Nullable<string>(1) ?? row.GetString(2)) }, cancellationToken, mediaId, lang ?? "")).FirstOrDefault();

    /// <summary>„Obcy (Kolekcja)” i „Alien Collection” bez ostatniego słowa, bo obok i tak piszemy, że to kolekcja.</summary>
    public static string ShortName(string name) => SuffixPattern().Replace(name, "") is { Length: > 0 } text ? text : name;

    [GeneratedRegex(@"[\s\-–—:]*[(\[]?\b(kolekcja|collection)\b[)\]]?\s*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SuffixPattern();

    // Zapowiedziana część liczy się dopiero wtedy, gdy ktoś ją ma. $1 to użytkownik, a $2 obejrzane tytuły.
    private const string Counted = """
        mine AS MATERIALIZED (SELECT DISTINCT media_id FROM availability.visible_copies($1)),
        parts AS MATERIALIZED (
            SELECT t.*, mine.media_id IS NOT NULL AS here, t.media_id = ANY ($2::uuid[]) IS TRUE AS watched FROM catalog.collection_titles t LEFT JOIN mine USING (media_id)
        ), counted AS (
            SELECT collection_id, min(collection_name) AS name, count(*) FILTER (WHERE here)::int AS owned, count(*) FILTER (WHERE here OR NOT announced)::int AS total, count(*)::int AS parts,
                count(*) FILTER (WHERE watched)::int AS watched
            FROM parts GROUP BY collection_id
        )
        """;

    private async Task<Guid[]> WatchedAsync(Guid viewer, CancellationToken cancellationToken) =>
        [.. (await history.TitlesAsync(viewer, null, cancellationToken)).Where(title => title.IsWatched).Select(title => title.MediaId)];

    public async Task<object> ListAsync(Guid viewer, string? filter, int page, string? lang, CancellationToken cancellationToken)
    {
        page = Math.Clamp(page, 1, 100_000);
        // Jeden film to nie kolekcja. Zapowiedź liczy się tu jak każda część, jeśli TMDB ją zna.
        // Bez listy części nie wiemy, czy czegoś brakuje.
        var condition = filter switch { "incomplete" => "ready AND owned < total", "started" => "watched > 0 AND watched < total", _ => "true" };
        var rows = await database.QueryAsync(
            $"""
            WITH {Counted}, chosen AS (
                SELECT c.collection_id, coalesce(CASE WHEN $3 = 'en' THEN n.name_en ELSE n.name_pl END, c.name, '') AS name, c.owned, c.total, c.parts, c.watched, coalesce(n.ready, false) AS ready
                FROM counted c LEFT JOIN catalog.collection_names n USING (collection_id)
            ), shown AS (
                SELECT *, count(*) OVER ()::int AS found FROM chosen WHERE parts > 1 AND {condition}
                ORDER BY name COLLATE "{(lang == "pl" ? "pl-x-icu" : "en-x-icu")}", collection_id LIMIT {PageSize} OFFSET {(page - 1) * PageSize}
            )
            SELECT collection_id, name, owned, total, watched, ready, found, parts - total, ARRAY(
                SELECT '/api/covers/' || v.sha256 FROM parts p JOIN catalog.media m USING (media_id) JOIN catalog.covers v ON v.sha256 = m.cover_sha256 AND v.picture IS NOT NULL
                WHERE p.collection_id = shown.collection_id ORDER BY p.here DESC, p.year, p.tmdb_id LIMIT 4)
            FROM shown ORDER BY name COLLATE "{(lang == "pl" ? "pl-x-icu" : "en-x-icu")}", collection_id
            """,
            row => (Found: row.GetInt32(6), Item: new
            {
                collectionId = row.GetInt32(0), name = ShortName(row.GetString(1)), owned = row.GetInt32(2), total = row.GetInt32(3), watched = row.GetInt32(4), ready = row.GetBoolean(5), announced = row.GetInt32(7), coverUrls = row.GetFieldValue<string[]>(8),
            }), cancellationToken, viewer, await WatchedAsync(viewer, cancellationToken), lang ?? "");
        return new { total = rows.Count > 0 ? rows[0].Found : 0, page, pageSize = PageSize, collections = rows.Select(row => row.Item) };
    }

    /// <summary>Wszystkie części w kolejności premier. Null, gdy z kolekcji nic nie ma w katalogu.</summary>
    public async Task<object?> OneAsync(Guid viewer, int collectionId, string? lang, CancellationToken cancellationToken)
    {
        var parts = await database.QueryAsync(
            """
            SELECT t.media_id, catalog.title_in((SELECT catalog.titles_for($3, $2)), t.title_pl, t.title_en, t.own_pl, t.own_en, t.original_title), t.released, t.year, t.announced, t.collection_name, t.tmdb_id
            FROM catalog.collection_titles t WHERE t.collection_id = $1 ORDER BY coalesce(t.released, make_date(t.year, 1, 1)) NULLS LAST, t.position, t.tmdb_id
            """,
            row => (MediaId: row.Nullable<Guid?>(0), Title: row.Nullable<string>(1), Released: row.Nullable<DateOnly?>(2), Year: row.Nullable<int?>(3), Announced: row.GetBoolean(4), Collection: row.Nullable<string>(5), TmdbId: row.GetInt32(6)),
            cancellationToken, collectionId, lang ?? "", viewer);
        if (parts.All(part => part.MediaId is null)) return null;

        var names = await database.QueryAsync("SELECT CASE WHEN $2 = 'en' THEN name_en ELSE name_pl END, ready FROM catalog.collection_names WHERE collection_id = $1",
            row => (Name: row.Nullable<string>(0), Ready: row.GetBoolean(1)), cancellationToken, collectionId, lang ?? "");
        var ready = names.Count > 0 && names[0].Ready;
        Guid[] ids = [.. parts.Select(part => part.MediaId).OfType<Guid>()];
        var movies = (await search.FindAsync(viewer, new MovieFilter(lang), ids, cancellationToken, ids.Length)).Movies.ToDictionary(movie => movie.MediaId);
        var mine = await marks.ReadAsync(viewer, ids, [], cancellationToken);
        var rows = parts.Select(part =>
        {
            var movie = part.MediaId is { } id ? movies.GetValueOrDefault(id) : null;
            return new
            {
                title = movie?.Title ?? part.Title,
                year = movie?.Year ?? part.Year,
                released = part.Released,
                // here: na moim serwerze. catalog: tylko w katalogu. missing: nigdzie. announced: jeszcze bez premiery.
                state = movie?.ServerCount > 0 ? "here" : part.Announced ? "announced" : movie is not null ? "catalog" : "missing",
                watched = part.MediaId is { } seen && mine.History.GetValueOrDefault(seen)?.IsWatched == true,
                movie = movie is null ? null : MovieEndpoints.Tile(movie, mine),
                // Do prośby o brakującą część. Ujemny numer portal nadał sam, więc do niczego nie prowadzi.
                tmdbId = part.TmdbId > 0 ? part.TmdbId : (int?)null,
            };
        }).ToList();
        return new
        {
            collectionId,
            name = ShortName(names.FirstOrDefault().Name ?? parts.FirstOrDefault(part => part.Collection is not null).Collection ?? ""),
            owned = rows.Count(part => part.state == "here"),
            total = rows.Count(part => part.state != "announced"),
            watched = rows.Count(part => part.watched),
            ready,
            waiting = !ready && await AskAsync(viewer, collectionId, cancellationToken),
            parts = rows,
        };
    }

    /// <summary>Listę części, której jeszcze nie ma, worker pobierze przed innymi. False, gdy na razie nie można.</summary>
    private async Task<bool> AskAsync(Guid viewer, int collectionId, CancellationToken cancellationToken)
    {
        var states = await catalog.QueryAsync(
            "SELECT attempts > 0, next_check_at = '-infinity' FROM catalog.film_collections WHERE collection_id = $1 AND (SELECT enabled AND NOT paused FROM catalog.vod_settings)",
            row => (Tried: row.GetBoolean(0), Asked: row.GetBoolean(1)), cancellationToken, collectionId);
        if (states.Count == 0) return false;
        if (states[0].Tried || states[0].Asked) return true;
        if (!await People.MayAskAsync(limiter, viewer, cancellationToken)) return false;
        await catalog.ExecuteAsync("UPDATE catalog.film_collections SET next_check_at = '-infinity' WHERE collection_id = $1 AND attempts = 0 AND checked_at IS NULL", cancellationToken, collectionId);
        return true;
    }
}

public static class CollectionEndpoints
{
    public static void MapCollections(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/collections", async Task<IResult> (ClaimsPrincipal user, Collections collections, CancellationToken cancellationToken, string? filter = null, int page = 1, string? lang = null) =>
            string.IsNullOrEmpty(filter) || Collections.Filters.Contains(filter) ? Results.Ok(await collections.ListAsync(user.Id(), filter, page, lang, cancellationToken))
                : new ApiError(400, "invalid_filter", "Nieznany filtr.", "filter"));
        app.MapGet("/api/collections/{collectionId:int}", async Task<IResult> (int collectionId, ClaimsPrincipal user, Collections collections, CancellationToken cancellationToken, string? lang = null) =>
            await collections.OneAsync(user.Id(), collectionId, lang, cancellationToken) is { } collection ? Results.Ok(collection) : new ApiError(404, "not_found", "Nie ma takiej kolekcji."));
    }
}
