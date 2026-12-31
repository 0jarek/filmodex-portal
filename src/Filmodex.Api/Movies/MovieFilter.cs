using System.Globalization;
using Filmodex.Api.Http;
using Filmodex.Api.Ratings;
using Filmodex.Api.Requests;
using Filmodex.Api.Search;

namespace Filmodex.Api.Movies;

/// <summary>Wartości jednego filtra: wystarczy dowolna albo potrzebne są wszystkie, a wykluczonych nie może być żadnej.</summary>
public sealed record Choice(string[] Values, bool All, string[] Without)
{
    public static readonly Choice None = new([], false, []);
}

/// <summary>
/// Filtry z adresu strony. Lista, liczniki i działania na wszystkich pasujących czytają je tylko tutaj.
/// Kilka wartości to powtórzony parametr, więc link z jedną wartością działa tak samo jak dawniej.
/// Jakość, języki i biblioteka dotyczą plików, więc działają tylko na plikach widocznych dla użytkownika.
/// </summary>
public sealed record MovieFilter(string? Lang = null, int Page = 1, string? Sort = null)
{
    private const int MaxValues = 20;
    private const int MaxLength = 100;
    public static readonly string[] Qualities = ["4K", "1440p", "1080p", "720p", "SD"];

    /// <summary>movie, series albo all. Null to domyślny wybór: w katalogu filmy, a na liście „Chcę obejrzeć” wszystko.</summary>
    public string? Type { get; private init; }
    public string? State { get; private init; }
    public string? Q { get; private init; }
    public bool Available { get; private init; }

    /// <summary>Tylko te serwery Jellyfin. Wybranie serwera włącza <see cref="Available"/>, a pusta lista to wszystkie serwery tej osoby.</summary>
    public Guid[] Servers { get; private init; } = [];
    public bool Announcements { get; private init; }

    /// <summary>Bez zapowiedzi. Strona prosi o to przy przeglądaniu katalogu, a nie przy szukaniu.</summary>
    public bool Released { get; private init; }
    public bool Hdr { get; private init; }
    public bool Vod { get; private init; }

    /// <summary>Tytuł dzieła, na podstawie którego coś powstało, albo jego autor.</summary>
    public string? BasedOn { get; private init; }

    /// <summary>W serwisach, które ta osoba opłaca. Razem z <see cref="Available"/> znaczy „lub”: na jej serwerach albo w jej serwisach.</summary>
    public bool Subscribed { get; private init; }

    /// <summary>Na jej serwerach albo w jej serwisach, jednym słowem z frazy albo ze starego linku.</summary>
    public bool Watchable { get; private init; }

    public bool Either => Watchable || Available && Subscribed;

    /// <summary>watched, unwatched albo progress, według własnej historii.</summary>
    public string? History { get; private init; }

    /// <summary>Ulubione na dowolnym serwerze z połączonym kontem.</summary>
    public bool Favorites { get; private init; }

    /// <summary>Najniższa ocena społeczności portalu.</summary>
    public decimal? Community { get; private init; }

    /// <summary>Źródła ocen: jedno albo kilka, z których powstaje średnia.</summary>
    public string[] By { get; private init; } = [];

    /// <summary>Najniższa ocena według tych źródeł, w skali 0-10.</summary>
    public decimal? ByFrom { get; private init; }

    /// <summary>Tylko tytuły z miejscem w rankingu według tych źródeł, w tej kolejności.</summary>
    public bool Ranking { get; private init; }
    public int? MinVotes { get; private init; }
    public int? From { get; private init; }
    public int? To { get; private init; }
    public decimal? Rating { get; private init; }
    public int? Runtime { get; private init; }
    public int? RuntimeFrom { get; private init; }
    public Choice Genre { get; private init; } = Choice.None;
    public Choice Country { get; private init; } = Choice.None;
    public Choice Audio { get; private init; } = Choice.None;
    public Choice Subtitles { get; private init; } = Choice.None;

    /// <summary>Język dźwięku albo napisów, bez różnicy którego.</summary>
    public Choice Language { get; private init; } = Choice.None;
    public Choice Service { get; private init; } = Choice.None;
    public string[] Resolutions { get; private init; } = [];
    public (Guid Instance, Guid Library)[] Libraries { get; private init; } = [];

    /// <summary>Tylko dla administratorów. any: nie ma na żadnym serwerze, mine: na żadnym z moich, a identyfikator: na tym serwerze.</summary>
    public string? Absent { get; private init; }

    /// <summary>Tylko dla administratorów. Skąd wziął się tytuł bez plików: request, collection, premiere albo gone (pliki zniknęły).</summary>
    public string? Origin { get; private init; }

    /// <summary>Tylko dla administratorów. Z otwartą prośbą na ich serwerach.</summary>
    public bool Requested { get; private init; }

    /// <summary>Serwery, którymi zarządza pytający. Null: wszystkie. Puste: zwykły użytkownik.</summary>
    public Guid[]? Managed { get; private init; } = [];

    /// <summary>Zła wartość w adresie. Pominięcie jej po cichu pokazałoby inne tytuły, niż ktoś wybrał.</summary>
    public ApiError? Error { get; private init; }

    /// <summary>Filtry wspólnego wyboru. Przychodzą w treści żądania, bo obok nich są numery osób. Null, gdy któraś wartość jest zła.</summary>
    /// <param name="libraries">Biblioteki serwerów, które mają wszyscy. Jakość dotyczy pliku właśnie tam.</param>
    public static MovieFilter? ForGroup(string? lang, string? type, string[] genres, int? from, int? to, int? runtime, string[] resolutions, (Guid, Guid)[] libraries) =>
        type is not ("movie" or "series" or "all") || genres.Length > MaxValues || genres.Any(genre => genre is null || genre.Length > MaxLength || genre.Any(char.IsControl)) || resolutions.Except(Qualities).Any() ? null
            : new MovieFilter(lang) { Type = type, Genre = new Choice(genres, false, []), From = from, To = to, Runtime = runtime, Resolutions = resolutions, Libraries = libraries, Available = true };

    public static ValueTask<MovieFilter?> BindAsync(HttpContext context)
    {
        var query = context.Request.Query;
        string? wrong = null;
        var managed = RequestEndpoints.Managed(context.User);
        T Fail<T>(string name, T value)
        {
            wrong ??= name;
            return value;
        }

        string? One(string name, params string[] allowed)
        {
            var value = query[name].LastOrDefault(item => !string.IsNullOrEmpty(item));
            return value is null || allowed.Length == 0 || allowed.Contains(value) ? value : Fail<string?>(name, null);
        }

        bool Flag(string name) => One(name)?.ToLowerInvariant() switch { null or "false" => false, "true" => true, _ => Fail(name, false) };
        int? Whole(string name) => One(name) is not { } text ? null : int.TryParse(text, CultureInfo.InvariantCulture, out var number) ? number : Fail<int?>(name, null);
        string[] Many(string name)
        {
            string[] values = [.. query[name].OfType<string>().Where(value => value != "").Distinct()];
            return values.Length <= MaxValues && values.All(value => value.Length <= MaxLength && !value.Any(character => char.IsControl(character) || char.IsSurrogate(character)))
                ? values : Fail<string[]>(name, []);
        }

        Choice Pick(string name, string? without = null)
        {
            var choice = new Choice(Many(name), One(name + "Mode", "any", "all") == "all", without is null ? [] : Many(without));
            return choice.Values.Intersect(choice.Without).Any() ? Fail(without!, Choice.None) : choice;
        }

        List<(Guid, Guid)> libraries = [];
        foreach (var value in Many("library"))
            if (value.Split('.') is [var server, var library] && Guid.TryParse(server, out var instanceId) && Guid.TryParse(library, out var libraryId)) libraries.Add((instanceId, libraryId));
            else Fail("library", 0);
        var resolutions = Many("resolution");
        if (resolutions.Except(Qualities).Any()) Fail("resolution", 0);
        var servers = Many("server");
        var announcements = One("announcements", "true", "false", "show", "hide");
        var by = Many("by");
        if (by.Except(RatingSource.Names).Any()) Fail("by", 0);
        decimal? Decimal(string name) => One(name) is not { } text ? null
            : decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var least) ? least : Fail<decimal?>(name, null);

        var filter = new MovieFilter(One("lang"), Whole("page") ?? 1, One("sort", "title", "newest", "oldest", "added", "rating", "community", "source"))
        {
            Type = One("type", "movie", "series", "all"),
            State = One("state", "continuing", "ended", "unreleased"),
            Q = One("q") is not { } text ? null : text.Length <= Phrase.MaxLength ? text : Fail<string?>("q", null),
            BasedOn = Many("basedOn").LastOrDefault(),
            Available = Flag("available") || servers.Length > 0,
            Servers = [.. servers.Select(value => Guid.TryParse(value, out var server) ? server : Fail("server", Guid.Empty))],
            // show: razem z resztą, czyli tak samo jak bez tego parametru.
            Announcements = announcements == "true",
            Released = announcements == "hide",
            Hdr = Flag("hdr"),
            Vod = Flag("vod"),
            Subscribed = Flag("subscribed"),
            Watchable = Flag("watchable"),
            From = Whole("from"),
            To = Whole("to"),
            History = One("history", "watched", "unwatched", "progress"),
            Favorites = Flag("favorites"),
            Rating = Decimal("rating"),
            Community = Decimal("community"),
            By = by,
            ByFrom = Decimal("byFrom"),
            Ranking = Flag("ranking"),
            MinVotes = Whole("minVotes") is < 0 ? Fail<int?>("minVotes", null) : Whole("minVotes"),
            Runtime = Whole("runtime"),
            RuntimeFrom = Whole("runtimeFrom"),
            Genre = Pick("genre", "noGenre"),
            Country = Pick("country", "noCountry"),
            Audio = Pick("audio"),
            Subtitles = Pick("subtitles"),
            Language = Pick("language"),
            Service = Pick("service"),
            Resolutions = resolutions,
            Libraries = [.. libraries],
            Absent = One("absent") is not { } absent ? null : absent is "any" or "mine" ? absent : Guid.TryParse(absent, out var place) ? place.ToString() : Fail<string?>("absent", null),
            Origin = One("origin", "request", "collection", "work", "premiere", "gone"),
            Requested = Flag("requested"),
            Managed = managed,
        };
        // Bez źródła nie wiadomo, o którą ocenę chodzi.
        if (by.Length == 0 && (filter.ByFrom is not null || filter.Ranking || filter.Sort == "source")) Fail("by", 0);
        return ValueTask.FromResult<MovieFilter?>(filter with
        {
            // Cudzy serwer wygląda tak samo jak nieistniejący, żeby nie zdradzić nawet tego, że jest.
            Error = wrong is null ? filter.IsRefused ? new ApiError(403, "forbidden", "Tego filtra mogą używać tylko administratorzy, dla swoich serwerów.") : null : new ApiError(400, "invalid_filter", $"Nieprawidłowa wartość filtra „{wrong}”.", wrong),
        });
    }

    private bool IsRefused => (Absent is not null || Origin is not null || Requested) && Managed is []
        || Absent == "mine" && Managed is null || Guid.TryParse(Absent, out var server) && Managed is { } own && !own.Contains(server);

    /// <summary>Ten sam wybór, ale także poza serwerami tej osoby.</summary>
    public MovieFilter Anywhere() => this with { Available = false, Servers = [], Subscribed = Subscribed && !Available };

    /// <summary>Ten sam wybór, ale z miejsc tylko serwisy tej osoby.</summary>
    public MovieFilter InServices() => this with { Available = false, Servers = [] };

    /// <summary>Ten sam wybór, ale z miejsc tylko wybrane serwery tej osoby.</summary>
    public MovieFilter OnServers() => this with { Subscribed = Subscribed && !Available };

    /// <summary>Ten sam wybór bez jednego filtra, dla każdego włączonego. Nazwy są takie jak w adresie.</summary>
    public IEnumerable<(string[] Names, MovieFilter Without)> WithoutEach()
    {
        if (!string.IsNullOrWhiteSpace(Q)) yield return (["q"], this with { Q = null });
        if (BasedOn is not null) yield return (["basedOn"], this with { BasedOn = null });
        if (Genre.Values.Length > 0) yield return (["genre", "genreMode"], this with { Genre = Genre with { Values = [] } });
        if (Genre.Without.Length > 0) yield return (["noGenre"], this with { Genre = Genre with { Without = [] } });
        if (Country.Values.Length > 0) yield return (["country", "countryMode"], this with { Country = Country with { Values = [] } });
        if (Country.Without.Length > 0) yield return (["noCountry"], this with { Country = Country with { Without = [] } });
        if (State is not null) yield return (["state"], this with { State = null });
        if (From is not null || To is not null) yield return (["from", "to"], this with { From = null, To = null });
        if (Rating is not null) yield return (["rating"], this with { Rating = null });
        if (Community is not null) yield return (["community"], this with { Community = null });
        if (ByFrom is not null) yield return (["byFrom"], this with { ByFrom = null });
        if (Ranking && MinVotes is not 0) yield return (["minVotes"], this with { MinVotes = 0 });
        if (History is not null) yield return (["history"], this with { History = null });
        if (Favorites) yield return (["favorites"], this with { Favorites = false });
        if (Runtime is not null || RuntimeFrom is not null) yield return (["runtime", "runtimeFrom"], this with { Runtime = null, RuntimeFrom = null });
        if (Resolutions.Length > 0) yield return (["resolution"], this with { Resolutions = [] });
        if (Audio.Values.Length > 0) yield return (["audio", "audioMode"], this with { Audio = Choice.None });
        if (Subtitles.Values.Length > 0) yield return (["subtitles", "subtitlesMode"], this with { Subtitles = Choice.None });
        if (Language.Values.Length > 0) yield return (["language"], this with { Language = Choice.None });
        if (Service.Values.Length > 0) yield return (["service"], this with { Service = Choice.None });
        if (Libraries.Length > 0) yield return (["library"], this with { Libraries = [] });
        if (Hdr) yield return (["hdr"], this with { Hdr = false });
        if (Available) yield return (["available", "server"], this with { Available = false, Servers = [] });
        if (Servers.Length > 0) yield return (["server"], this with { Servers = [] });
        if (Subscribed) yield return (["subscribed"], this with { Subscribed = false });
        if (Watchable) yield return (["watchable"], this with { Watchable = false });
        if (Vod) yield return (["vod"], this with { Vod = false });
        if (Announcements || Released) yield return (["announcements"], this with { Announcements = false, Released = false });
        if (Absent is not null) yield return (["absent"], this with { Absent = null });
        if (Origin is not null) yield return (["origin"], this with { Origin = null });
        if (Requested) yield return (["requested"], this with { Requested = false });
        if (Type is "movie" or "series") yield return (["type"], this with { Type = "all" });
    }

    /// <summary>Odpowiada błędem, zanim zapytanie z niepełnym filtrem w ogóle ruszy.</summary>
    public static ValueTask<object?> RefuseWrong(EndpointFilterInvocationContext context, EndpointFilterDelegate next) =>
        context.Arguments.OfType<MovieFilter>().FirstOrDefault()?.Error is { } error ? ValueTask.FromResult<object?>(error) : next(context);
}
