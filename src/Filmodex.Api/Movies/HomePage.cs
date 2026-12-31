using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Calendar;
using Filmodex.Api.Http;
using Filmodex.Api.Personal;
using Filmodex.Api.Suggestions;
using Filmodex.Api.Plugin;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Movies;

/// <summary>Strona główna: wyróżniony tytuł i części w ustalonej kolejności.</summary>
public static class HomePage
{
    public const int Size = 20;

    /// <summary>Kolejność rejestracji to kolejność na stronie.</summary>
    public static void AddHome(this IServiceCollection services) => services
        .AddSingleton<IHomeSection, NewMovies>()
        .AddSingleton<IHomeSection, NewSeries>()
        .AddSingleton<IHomeSection, ThisWeek>()
        .AddSingleton<IHomeSection, ComingSoon>()
        .AddSingleton<IHomeSection, ArrivedFromWatchlist>()
        .AddSingleton<IHomeSection, NewElsewhere>()
        .AddSingleton<IHomeSection, Announcements>();

    public static void MapHome(this IEndpointRouteBuilder app) =>
        app.MapGet("/api/home", ReadAsync).WithMetadata(new LoadAttribute(Load.Search));

    private static async Task<object> ReadAsync(
        ClaimsPrincipal user, IEnumerable<IHomeSection> sections, MovieSearch search, Watchlist list, TileMarks marks, Suggestions.Suggestions suggestions,
        Subscriptions subscriptions, InstanceStore instances, [FromKeyedServices(DbRole.Search)] NpgsqlDataSource database, ILogger<Suggestions.Suggestions> logger, CancellationToken cancellationToken, string? lang = null)
    {
        var viewer = user.Id();
        var suggesting = SuggestAsync(viewer, lang, suggestions, logger, cancellationToken);
        // Każda część to osobne zapytanie, więc razem czekamy tylko na najwolniejszą.
        var found = await Task.WhenAll(sections.Select(async section => (section.Id, Items: await section.FindAsync(viewer, cancellationToken))));

        Guid[] ids = [.. found.SelectMany(section => section.Items).Select(item => item.MediaId).Distinct()];
        var movies = ids.Length == 0 ? [] : (await search.FindAsync(viewer, new MovieFilter(lang), ids, cancellationToken, ids.Length)).Movies
            .Where(movie => !movie.IsHidden).ToDictionary(movie => movie.MediaId);
        var mine = await marks.ReadAsync(viewer, ids, [], cancellationToken);

        // Wyróżniamy najświeższy tytuł z okładką i opisem, a gdy takiego nie ma, najnowszy w katalogu, najlepiej z serwera tej osoby.
        Guid[] fresh = [.. found.Take(2).SelectMany(section => section.Items).OrderByDescending(item => item.AddedAt).Select(item => item.MediaId)];
        const string Presentable = """
            SELECT m.media_id FROM catalog.media m JOIN catalog.covers c ON c.sha256 = m.cover_sha256 AND c.picture IS NOT NULL
            WHERE m.hidden_at IS NULL AND NOT m.from_tmdb AND EXISTS (SELECT FROM catalog.media_details d WHERE d.media_id = m.media_id AND d.overview <> '')
            """;
        // Cały katalog przeglądamy dopiero wtedy, gdy żadna z nowości się nie nadaje.
        var featured = await FeaturedAsync($"{Presentable} AND m.media_id = ANY ($1) ORDER BY array_position($1, m.media_id) LIMIT 1", fresh)
            ?? await FeaturedAsync($"{Presentable} ORDER BY m.media_id IN (SELECT media_id FROM availability.visible_copies($1)) DESC, m.created_at DESC, m.media_id LIMIT 1", viewer);
        async Task<Guid?> FeaturedAsync(string sql, object parameter) =>
            (await database.QueryAsync(sql, row => (Guid?)row.GetGuid(0), cancellationToken, [parameter])).FirstOrDefault();
        var (hasTitles, hasServer) = (await database.QueryAsync(
            """
            SELECT EXISTS (SELECT FROM catalog.media WHERE hidden_at IS NULL),
                EXISTS (SELECT FROM availability.user_assignments JOIN availability.instances USING (instance_id) WHERE user_id = $1 AND is_active)
            """, row => (row.GetBoolean(0), row.GetBoolean(1)), cancellationToken, viewer)).Single();
        var featuredRow = featured is not { } chosen ? null
            : movies.GetValueOrDefault(chosen) ?? (await search.FindAsync(viewer, new MovieFilter(lang), [chosen], cancellationToken, 1)).Movies.SingleOrDefault();
        return new
        {
            hasTitles,
            hasServer,
            // Osobno, bo każdy tytuł ma powód.
            suggestions = await suggesting,
            featured = featured is { } mediaId ? await MovieEndpoints.DetailsAsync(mediaId, viewer, lang, list, subscriptions, instances, database, cancellationToken) : null,
            // Ten sam znaczek jakości co na kafelku.
            featuredBest = featuredRow is null ? null : MovieEndpoints.Best(featuredRow),
            sections = found.Select(section => new
            {
                id = section.Id,
                items = section.Items.Where(item => movies.ContainsKey(item.MediaId)).Select(item => new
                {
                    movie = MovieEndpoints.Tile(movies[item.MediaId], mine),
                    addedAt = item.AddedAt,
                    episodes = item.Episodes,
                    premiere = item.Premiere,
                }).ToList(),
            }).Where(section => section.items.Count > 0),
        };
    }

    /// <summary>Podpowiedzi to dodatek: ich błąd zabiera tylko tę część, a reszta strony działa.</summary>
    private static async Task<object> SuggestAsync(Guid viewer, string? lang, Suggestions.Suggestions suggestions, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            var (state, picks, best) = await suggestions.HomeAsync(viewer, Size, cancellationToken);
            var shown = await suggestions.DescribeAsync(viewer, lang, [.. picks], best, cancellationToken);
            return new { state, items = shown.Picks(picks).ToList(), best = shown.Tiles(best).ToList() };
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception, "Nie udało się ułożyć podpowiedzi na stronę główną");
            return new { state = "error", items = Array.Empty<object>(), best = Array.Empty<object>() };
        }
    }
}
