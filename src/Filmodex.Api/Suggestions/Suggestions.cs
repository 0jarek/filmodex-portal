using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Movies;
using Filmodex.Api.Personal;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Suggestions;

public sealed record SuggestionMark(Guid MediaId, string? Kind);
public sealed record SuggestionSwitch(bool Enabled);

/// <summary>
/// „Co obejrzeć”. Wynik powstaje w chwili otwarcia strony i nigdzie nie jest zapisywany, także w pamięci.
/// Nie ma tu wyjątku dla administratorów: każdy endpoint działa na danych zalogowanego, a cudzego numeru nie da się podać.
/// Zmieniany tytuł jest w treści żądania, a nie w adresie, żeby nie trafił do logów WWW.
/// </summary>
public sealed class Suggestions(
    [FromKeyedServices(DbRole.Search)] NpgsqlDataSource database, SuggestionChoices choices, TasteCatalogSource source, MovieSearch search, TileMarks marks, TimeProvider time)
{
    private const int HereCount = 48, OutsideCount = 24, StartCount = 24;

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/suggestions");
        group.MapGet("", async (MovieFilter filter, ClaimsPrincipal user, Suggestions suggestions, CancellationToken cancellationToken) =>
            await suggestions.PageAsync(user.Id(), filter, cancellationToken)).AddEndpointFilter(MovieFilter.RefuseWrong).WithMetadata(new LoadAttribute(Load.Search));
        group.MapGet("/start", async (ClaimsPrincipal user, Suggestions suggestions, CancellationToken cancellationToken, string? lang = null, int page = 1) =>
            await suggestions.StartAsync(user.Id(), lang, page, cancellationToken));
        group.MapGet("/settings", async (ClaimsPrincipal user, Suggestions suggestions, CancellationToken cancellationToken, string? lang = null) =>
            await suggestions.SettingsAsync(user.Id(), lang, cancellationToken));
        group.MapPut("/settings", async (SuggestionSwitch request, ClaimsPrincipal user, SuggestionChoices choices, CancellationToken cancellationToken) =>
        {
            await choices.SwitchAsync(user.Id(), request.Enabled, cancellationToken);
            return Results.NoContent();
        });
        group.MapPut("/marks", async Task<IResult> (SuggestionMark request, ClaimsPrincipal user, SuggestionChoices choices, MovieSearch search, CancellationToken cancellationToken) =>
        {
            if (request.Kind is not (null or "no" or "like")) return new ApiError(422, "invalid_data", "Nieznane oznaczenie.", "kind");
            // Cofnąć można także wtedy, gdy tytuł zniknął z katalogu.
            if (request.Kind is not null && !await search.ExistsAsync(request.MediaId, cancellationToken)) return new ApiError(404, "not_found", "Nie ma takiego tytułu.");
            return await choices.MarkAsync(user.Id(), request.MediaId, request.Kind, cancellationToken)
                ? Results.NoContent() : new ApiError(409, "suggestions_off", "Podpowiedzi są wyłączone albo lista jest pełna.");
        });
    }

    /// <summary>
    /// Podpowiedzi na stronę główną. State: off (wyłączone), new (portal nic jeszcze nie wie), few (wie za mało) albo ready.
    /// Przy few są tylko tytuły wyraźnie podobne, a obok, pod własną nazwą, najlepiej oceniane.
    /// </summary>
    public async Task<(string State, List<Pick> Picks, Guid[] Best)> HomeAsync(Guid viewer, int count, CancellationToken cancellationToken)
    {
        if (await RankAsync(viewer, cancellationToken) is not { } known) return ("off", [], []);
        var state = StateOf(known.Ranking);
        if (state == "new") return (state, [], []);
        var picks = known.Ranking.Choose(true, null, null, count);
        return (state, picks, state == "few" ? [.. Best(known.Catalog, known.Person, null, 1, known.Person.Here).Except(picks.Select(pick => pick.Title)).Take(count)] : []);
    }

    private static string StateOf(TasteRanking ranking) => !ranking.HasTaste ? "new" : ranking.KnowsLittle ? "few" : "ready";

    /// <summary>Null, gdy podpowiedzi są wyłączone. Wtedy nie czytamy nawet historii.</summary>
    private async Task<(TasteCatalog Catalog, Person Person, TasteRanking Ranking)?> RankAsync(Guid viewer, CancellationToken cancellationToken)
    {
        if (!await choices.EnabledAsync(viewer, cancellationToken)) return null;
        var catalog = source.GetAsync(cancellationToken);
        var here = (await database.QueryAsync("SELECT DISTINCT media_id FROM availability.visible_copies($1)", row => row.GetGuid(0), cancellationToken, viewer)).ToHashSet();
        var person = await choices.ReadAsync(viewer, here, cancellationToken);
        return (await catalog, person, new TasteRanking(await catalog, person, time.GetUtcNow().UtcDateTime));
    }

    private async Task<object> PageAsync(Guid viewer, MovieFilter filter, CancellationToken cancellationToken)
    {
        if (await RankAsync(viewer, cancellationToken) is not { } known) return new { state = "off" };
        bool? series = filter.Type switch { "series" => true, "all" => null, _ => false };
        var (here, outside, best, fresh) = (new List<Pick>(), new List<Pick>(), Array.Empty<Guid>(), Array.Empty<Guid>());
        if (known.Ranking.HasTaste)
        {
            // „Tylko dostępne” to po prostu brak drugiej grupy, a rodzaj wybiera samo układanie.
            var narrowed = filter.Servers.Length > 0 ? filter.OnServers() : filter.Anywhere();
            var allowed = await AllowedAsync(narrowed);
            var both = filter is { Available: true, Subscribed: true };
            here = known.Ranking.Choose(true, series, allowed, HereCount);
            // Przy obu polach druga grupa to tytuły z subskrypcji, których nie ma na serwerach.
            outside = both ? known.Ranking.Choose(false, series, await AllowedAsync(filter.InServices()), OutsideCount) : filter.Available ? [] : known.Ranking.Choose(false, series, allowed, OutsideCount);
            if (known.Ranking.KnowsLittle) best = [.. Best(known.Catalog, known.Person, series, 1, allowed).Except(here.Concat(outside).Select(pick => pick.Title))];
        }
        else
        {
            best = Best(known.Catalog, known.Person, series, 1);
            fresh = [.. (await database.QueryAsync(
                """
                SELECT media_id FROM availability.arrivals($1) JOIN catalog.media m USING (media_id) WHERE arrived_at > '-infinity' AND m.hidden_at IS NULL AND ($2::text IS NULL OR m.type = $2)
                GROUP BY media_id ORDER BY max(arrived_at) DESC, media_id LIMIT 24
                """, row => row.GetGuid(0), cancellationToken, viewer, series switch { true => "series", false => "movie", null => null })).Where(id => !known.Person.Known.Contains(id))];
        }

        var shown = await DescribeAsync(viewer, filter.Lang, [.. here, .. outside], [.. best, .. fresh], cancellationToken);
        return new { state = StateOf(known.Ranking), here = shown.Picks(here), outside = shown.Picks(outside), best = shown.Tiles(best), fresh = shown.Tiles(fresh) };

        // Null: nic nie zawęża wyboru.
        async Task<HashSet<Guid>?> AllowedAsync(MovieFilter chosen) =>
            chosen.WithoutEach().Any(part => part.Names is not ["type"]) ? (await search.MatchingAsync(viewer, chosen, cancellationToken)).ToHashSet() : null;
    }

    /// <summary>Znane i różne tytuły do wyboru na start oraz te, które ta osoba już wskazała.</summary>
    private async Task<object> StartAsync(Guid viewer, string? lang, int page, CancellationToken cancellationToken)
    {
        if (await RankAsync(viewer, cancellationToken) is not { } known) return new { state = "off" };
        page = Math.Clamp(page, 1, 1000);
        var titles = Best(known.Catalog, known.Person, null, page);
        Guid[] liked = [.. (await choices.MarksAsync(viewer, cancellationToken))["like"]];
        var shown = await DescribeAsync(viewer, lang, [], [.. titles, .. liked], cancellationToken);
        return new { state = "ready", page, more = Best(known.Catalog, known.Person, null, page + 1).Length > 0, movies = shown.Tiles(titles), liked = shown.Tiles(liked) };
    }

    private async Task<object> SettingsAsync(Guid viewer, string? lang, CancellationToken cancellationToken)
    {
        var enabled = await choices.EnabledAsync(viewer, cancellationToken);
        var marked = await choices.MarksAsync(viewer, cancellationToken);
        Guid[] hidden = [.. marked["no"]], liked = [.. marked["like"]];
        var shown = await DescribeAsync(viewer, lang, [], [.. hidden, .. liked], cancellationToken);
        return new { enabled, hidden = shown.Tiles(hidden, true), liked = shown.Tiles(liked, true) };
    }

    /// <summary>Najlepiej oceniane, z jednego reżysera i jednej kolekcji po jednym. Najpierw z serwerów tej osoby.</summary>
    private static Guid[] Best(TasteCatalog catalog, Person person, bool? series, int page, IReadOnlySet<Guid>? allowed = null)
    {
        HashSet<object> used = [];
        return [.. catalog.Titles.Where(title => !title.Upcoming && !person.Known.Contains(title.Id) && (series is null || title.IsSeries == series) && allowed?.Contains(title.Id) != false)
            .OrderByDescending(title => person.Here.Contains(title.Id)).ThenByDescending(title => title.Quality ?? 0).ThenByDescending(title => title.Year).ThenBy(title => title.Id)
            .Where(title => (title.Collection is not { } collection || used.Add(collection)) && (title.Stories is not { } stories || !stories.Any(story => used.Contains(("story", story))) && stories.All(story => used.Add(("story", story)))) && (title.Directors is not [var first, ..] || used.Add(first.Name)))
            .Skip((page - 1) * StartCount).Take(StartCount).Select(title => title.Id)];
    }

    // ---------- opis ----------

    /// <summary>Zamienia wynik na odpowiedź API: kafelki, nazwy tytułów i osób z powodów.</summary>
    public sealed class Described(Dictionary<Guid, MovieRow> movies, Marks mine, Dictionary<Guid, string> names)
    {
        public IEnumerable<object> Tiles(IEnumerable<Guid> titles, bool hidden = false) =>
            titles.Where(id => movies.TryGetValue(id, out var movie) && (hidden || !movie.IsHidden)).Select(id => MovieEndpoints.Tile(movies[id], mine));

        public IEnumerable<object> Picks(IEnumerable<Pick> picks) => picks.Where(pick => movies.TryGetValue(pick.Title, out var movie) && !movie.IsHidden)
            .Select(pick => new { movie = MovieEndpoints.Tile(movies[pick.Title], mine), reason = Of(pick.Reason), parts = pick.Parts.Select(Of) });

        public object Of(Part part) => new
        {
            kind = part.Kind,
            // Czy ten składnik pomógł. Samych liczb nie pokazujemy, bo nic nikomu nie mówią.
            up = part.Effect > 0,
            feature = part.Feature is { } feature ? Of(feature) : null,
            titles = (part.Titles ?? []).Where(signal => names.ContainsKey(signal.Title))
                .Select(signal => new { mediaId = signal.Title, title = names[signal.Title], signal = Camel(signal.Kind.ToString()), rating = signal.Rating }),
            count = part.Count,
            watched = part.Watched,
            season = part.Season?.Season,
            seenSeason = part.Season?.SeenSeason,
            links = (part.Links ?? []).Select(Of),
        };

        private static object Of(Feature feature) => Describe(feature);
    }

    public static object Describe(Feature feature) => new
    {
        kind = Camel(feature.Trait.ToString()), key = feature.Key, second = feature.Second,
        person = feature.Name is { } name ? new { personId = int.TryParse(feature.Key, out var id) ? id : (int?)null, name } : null,
    };

    private static string Camel(string name) => char.ToLowerInvariant(name[0]) + name[1..];

    public async Task<Described> DescribeAsync(Guid viewer, string? lang, Pick[] picks, Guid[] others, CancellationToken cancellationToken)
    {
        Guid[] ids = [.. picks.Select(pick => pick.Title).Concat(others).Distinct()];
        Guid[] named = [.. picks.SelectMany(pick => pick.Parts.Prepend(pick.Reason)).SelectMany(part => part.Titles ?? []).Select(signal => signal.Title).Distinct()];
        var movies = ids.Length == 0 ? [] : (await search.FindAsync(viewer, new MovieFilter(lang), ids, cancellationToken, ids.Length)).Movies;
        var names = named.Length == 0 ? [] : await database.QueryAsync($"SELECT m.media_id, t.title FROM catalog.media m {MovieSearch.BestTitle("$3", "$2")} WHERE m.media_id = ANY ($1) AND m.hidden_at IS NULL",
            row => (row.GetGuid(0), row.GetString(1)), cancellationToken, named, lang ?? "", viewer);
        return new Described(movies.ToDictionary(movie => movie.MediaId), await marks.ReadAsync(viewer, ids, [], cancellationToken), names.ToDictionary());
    }
}
