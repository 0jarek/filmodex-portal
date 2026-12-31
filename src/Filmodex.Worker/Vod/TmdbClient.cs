using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Filmodex.Data;

namespace Filmodex.Worker.Vod;

/// <param name="Logo">Nazwa pliku z logo, na przykład "/abc.jpg", albo null, gdy TMDB jej nie podało lub jest nietypowa.</param>
public sealed record VodOffer(string Kind, string Name, string? Logo);

/// <param name="Found">False, gdy TMDB nie zna tytułu.</param>
/// <param name="Rating">Null, gdy nikt nie głosował.</param>
/// <param name="TmdbId">Numer tytułu w TMDB.</param>
/// <param name="Trailers">Najwyżej jeden oficjalny i jeden pozostały dla każdego języka.</param>
/// <param name="Countries">Kraje produkcji: nazwy angielskie albo kody ISO.</param>
/// <param name="TvdbId">ID serialu w TVDB.</param>
/// <param name="Seasons">Liczba sezonów serialu, bez odcinków specjalnych.</param>
/// <param name="Runtime">Długość filmu w minutach.</param>
/// <param name="Language">Język oryginału, np. „fr”.</param>
public sealed record VodResult(
    bool Found, string? Link, IReadOnlyList<VodOffer> Offers, decimal? Rating = null, int? Votes = null, int? TmdbId = null,
    int? CollectionId = null, string? Collection = null, IReadOnlyList<string>? Countries = null, int? Seasons = null, int? Episodes = null, string? TvdbId = null, IReadOnlyList<AskedSeason>? SeasonList = null,
    IReadOnlyList<Trailer>? Trailers = null, IReadOnlyList<Credit>? Credits = null, TitleTexts? Texts = null, int? Runtime = null, string? Language = null,
    IReadOnlyList<Premiere>? Premieres = null, IReadOnlyList<Release>? Releases = null, IReadOnlyList<string>? Networks = null, TitleNames? Names = null);

/// <summary>Prawdziwe wersje tytułu. TMDB bez tłumaczenia podaje tytuł oryginalny, a wtedy tej wersji tu nie ma. Nazwy pól zna funkcja catalog.save_names.</summary>
/// <param name="Language">Język oryginału, np. „fr”.</param>
public sealed record TitleNames(string? Pl, string? En, string? Original, string? Language);

/// <summary>Emisja odcinka. Dzień jest pusty, gdy TMDB podaje tylko rok albo miesiąc. Nazwy pól zna VodProcessor.</summary>
public sealed record Premiere(int Season, int Episode, DateOnly? Day, int? Month, int Year);

/// <summary>Wydanie filmu w jednym kraju. Nazwy pól zna funkcja catalog.place_releases.</summary>
/// <param name="Kind">cinema, digital, tv, physical albo primary: data ze strony filmu, bez kraju.</param>
/// <param name="Service">Platforma z uwagi przy dacie albo z listy wytwórni. Null, gdy TMDB jej nie podaje.</param>
/// <param name="Again">Uwaga przy dacie mówi, że to wznowienie.</param>
public sealed record Release(string Country, string Kind, DateOnly? Day, int? Month, int Year, string? Service, bool Again);

/// <summary>Tytuł z listy zapowiedzi. Szczegóły zna dopiero jego własna strona.</summary>
public sealed record Found(int TmdbId, DateOnly? Day, double Popularity);

/// <summary>Treść tytułu, którego nie ma na żadnym serwerze. Nazwy pól zna funkcja catalog.fill_title.</summary>
/// <param name="Status">Stan serialu: continuing, ended albo unreleased.</param>
public sealed record TitleTexts(
    string? TitlePl, string? TitleEn, string? OverviewPl, string? OverviewEn, string? Original, IReadOnlyList<string> Genres, int? Runtime,
    DateOnly? Released, int? EndYear, string? Status, string? Poster, string? ImdbId);

public sealed record Trailer(string Language, bool Official, string Service, string Key);

/// <param name="Role">actor albo director.</param>
/// <param name="Department">Zawód według TMDB, np. "Acting".</param>
/// <param name="Photo">Nazwa pliku ze zdjęciem.</param>
/// <param name="Gender">1 kobieta, 2 mężczyzna. Null, gdy TMDB nie podaje. Nigdy nie zgadujemy z imienia.</param>
public sealed record Credit(int PersonId, string Name, string Role, string? Character, string? Department, string? Photo, int? Gender = null);

/// <summary>Opis osoby. Polski jest osobno, bo nie każda go ma.</summary>
public sealed record PersonResult(string Name, string? Department, DateOnly? Birthday, DateOnly? Deathday, string? Birthplace, string? BiographyPl, string? BiographyEn, string? Photo, int? Gender = null);

/// <param name="Aired">Ile odcinków już wyemitowano. Null, gdy TMDB nie podaje ostatniego odcinka.</param>
public sealed record AskedSeason(int Number, int Episodes, int? Aired);

/// <summary>Tytuł, o który ktoś chce poprosić.</summary>
/// <param name="Type">movie albo series.</param>
public sealed record AskedResult(string Type, int TmdbId, string? ImdbId, string? TitlePl, string? TitleEn, string? Original, int? Year, string? Poster, IReadOnlyList<AskedSeason> Seasons);

public sealed record CollectionPart(int TmdbId, string? TitlePl, string? TitleEn, string? Original, DateOnly? Released);
public sealed record CollectionResult(string? NamePl, string? NameEn, IReadOnlyList<CollectionPart> Parts);

/// <summary>
/// Pyta TMDB o serwisy, ocenę, kraje i pozostałe dane filmu albo serialu, jeśli się da jednym zapytaniem. Wysyła tylko ID tytułu i klucz.
/// Klient HTTP powstaje bez IHttpClientFactory, bo ta zapisuje w logach pełne adresy, a w adresie może być klucz.
/// </summary>
public sealed partial class TmdbClient : IDisposable
{
    private const string Providers = "watch/providers";
    private static readonly string[] Kinds = ["flatrate", "free", "ads", "rent", "buy"];
    private readonly HttpClient _http;

    public TmdbClient(IConfiguration configuration)
    {
        // Bez przekierowań, żeby klucz nie poszedł pod inny adres.
        _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri(configuration["Tmdb:BaseUrl"] ?? "https://api.themoviedb.org/3/"),
            Timeout = TimeSpan.FromSeconds(15),
            // Obsada długiego serialu ma kilka megabajtów.
            MaxResponseContentBufferSize = 16 * 1024 * 1024,
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Filmodex");
    }

    /// <param name="lookup">Na przykład "tmdb:550" albo "imdb:tt0137523", a dla serialu "tv:tmdb:1396", "tv:imdb:tt0903747" lub "tv:tvdb:81189".</param>
    /// <param name="texts">Czy odczytać też opisy i plakat. Same tytuły czytamy zawsze. Nie wymaga to dodatkowego zapytania.</param>
    public async Task<VodResult> FindAsync(string lookup, string country, string key, SourceTurn turn, CancellationToken cancellationToken, bool texts = false)
    {
        var unknown = new VodResult(false, null, []);
        var names = lookup.Split(':');
        var (type, provider, id) = (names.Length == 3 ? names[0] : "movie", names[^2], names[^1]);
        if (provider != "tmdb")
        {
            if (await turn(() => GetAsync($"find/{id}?external_source={provider}_id", key, cancellationToken)) is not { } match) return unknown;
            var titles = Property(match, $"{type}_results", JsonValueKind.Array) ?? throw Unexpected();
            if (titles.GetArrayLength() == 0) return unknown;
            id = (Property(titles[0], "id", JsonValueKind.Number) ?? throw Unexpected()).GetRawText();
        }

        // Wszystko w jednym zapytaniu. aggregate_credits to obsada całego serialu, a credits tylko ostatniego sezonu.
        var parts = $"{Providers},videos{(type == "tv" ? ",external_ids" : ",release_dates")},translations";
        const string languages = "&include_video_language=pl,en";
        JsonElement? reply;
        try
        {
            reply = await turn(() => GetAsync($"{type}/{id}?append_to_response={parts},{(type == "tv" ? "aggregate_credits" : "credits")}{languages}", key, cancellationToken, reportTooLarge: true));
        }
        catch (TooLargeException)
        {
            // Lepszy tytuł bez obsady niż żaden.
            reply = await turn(() => GetAsync($"{type}/{id}?append_to_response={parts}{languages}", key, cancellationToken));
        }

        if (reply is not { } title) return unknown;
        if (Property(title, "id", JsonValueKind.Number) is null) throw Unexpected();
        // Dokumentacja TMDB nie wymienia serwisów wśród części, które można dołączyć. Gdy ich zabraknie, pytamy osobno.
        if ((Property(title, Providers, JsonValueKind.Object) ?? await turn(() => GetAsync($"{type}/{id}/{Providers}", key, cancellationToken))) is not { } services) return unknown;
        var results = Property(services, "results", JsonValueKind.Object) ?? throw Unexpected();
        var (found, votes) = (type == "tv" ? Details(title) with { Premieres = EpisodesOf(title), Networks = NetworksOf(title) } : Details(title) with { Releases = ReleasesOf(title, DateOnly.FromDateTime(DateTime.UtcNow)) }, Number(title, "vote_count"));
        found = found with { Names = NamesOf(title, type == "tv" ? "name" : "title") };
        if (texts) found = found with { Texts = TextsOf(title, type == "tv") };
        if (votes > 0 && Property(title, "vote_average", JsonValueKind.Number) is { } average && average.TryGetDecimal(out var rating) && rating is > 0 and <= 10)
            found = found with { Rating = Math.Round(rating, 1, MidpointRounding.AwayFromZero), Votes = votes };
        if (Property(results, country, JsonValueKind.Object) is not { } here) return found;

        List<VodOffer> offers = [];
        foreach (var kind in Kinds)
        {
            if (Property(here, kind, JsonValueKind.Array) is not { } list) continue;
            offers.AddRange(list.EnumerateArray()
                .OrderBy(item => Property(item, "display_priority", JsonValueKind.Number) is { } order && order.TryGetInt32(out var value) ? value : int.MaxValue)
                .Select(item => (Name: Clean(Property(item, "provider_name", JsonValueKind.String)?.GetString()),
                    Logo: ImagePath(Text(item, "logo_path"))))
                .Where(service => service.Name != "").GroupBy(service => service.Name).Take(50)
                .Select(same => new VodOffer(kind, same.Key, same.Select(service => service.Logo).FirstOrDefault(logo => logo is not null))));
        }

        var link = Property(here, "link", JsonValueKind.String)?.GetString();
        var trusted = Uri.TryCreate(link, UriKind.Absolute, out var uri) && uri is { Scheme: "https", Host: "www.themoviedb.org", UserInfo: "" };
        return found with { Link = trusted ? uri!.AbsoluteUri : null, Offers = offers };
    }

    /// <summary>Sprawdza sam klucz, bez pytania o film.</summary>
    public Task TestAsync(string key, SourceTurn turn, CancellationToken cancellationToken) => turn(async () =>
        await GetAsync("authentication", key, cancellationToken) is { } reply && Property(reply, "success", JsonValueKind.True) is not null ? reply : throw Unexpected());

    private static VodResult Details(JsonElement title)
    {
        // Nieujemne, bo te liczby widać na stronie.
        int? Count(string name) => Number(title, name) is >= 0 and var count ? count : null;
        var result = new VodResult(true, null, [], TmdbId: Number(title, "id"), Trailers: TrailersOf(title), Credits: CreditsOf(title), Countries: CountriesOf(title), Seasons: Count("number_of_seasons"), Episodes: Count("number_of_episodes"), Runtime: Number(title, "runtime") is > 0 and <= 10_000 and var minutes ? minutes : null,
            Language: Language(title),
            SeasonList: Property(title, "seasons", JsonValueKind.Array) is null ? null : SeasonsOf(title),
            TvdbId: Property(title, "external_ids", JsonValueKind.Object) is { } ids && Number(ids, "tvdb_id") is > 0 and var tvdb ? $"{tvdb}" : null);
        if (Property(title, "belongs_to_collection", JsonValueKind.Object) is { } collection && Number(collection, "id") is > 0 and var id)
            result = result with { CollectionId = id, Collection = Clean(Property(collection, "name", JsonValueKind.String)?.GetString()) };
        return result;
    }

    /// <summary>
    /// Główny tytuł jest angielski albo, gdy TMDB nie ma angielskiego, oryginalny. Dlatego taki sam jak oryginalny liczy się jako angielski tylko wtedy,
    /// gdy to film po angielsku albo tłumaczenie jest podane wprost. Puste tłumaczenie to brak tłumaczenia.
    /// </summary>
    private static TitleNames NamesOf(JsonElement title, string name)
    {
        static string? Known(string value) => Clean(value) is { Length: > 0 } text ? text : null;
        var (original, main) = (Known(Text(title, "original_" + name)), Known(Text(title, name)));
        var language = Language(title);
        // Tytułu w języku filmu TMDB nie powtarza w tłumaczeniach.
        return new TitleNames(Translated(title, name, "pl") ?? (language == "pl" ? original : null), language == "en" ? main ?? original : main != original && main is not null ? main : Translated(title, name, "en"), original, language);
    }

    private static string? Translated(JsonElement title, string name, string code) => List(Property(title, "translations", JsonValueKind.Object), "translations").Where(item => Text(item, "iso_639_1") == code)
        .Select(item => Property(item, "data", JsonValueKind.Object) is { } data && Clean(Text(data, name)) is { Length: > 0 } text ? text : null).FirstOrDefault(text => text is not null);

    private static string? Language(JsonElement title) => Text(title, "original_language") is { Length: 2 or 3 } language && language.All(char.IsAsciiLetterLower) ? language : null;

    /// <summary>Bez podanego języka odpowiedź jest po angielsku, a polska wersja jest w tłumaczeniach.</summary>
    private static TitleTexts TextsOf(JsonElement title, bool isSeries)
    {
        var names = NamesOf(title, isSeries ? "name" : "title");
        var polish = List(Property(title, "translations", JsonValueKind.Object), "translations").Where(item => Text(item, "iso_639_1") == "pl")
            .Select(item => Property(item, "data", JsonValueKind.Object)).FirstOrDefault(data => data is not null);
        string Polish(string field) => polish is { } data ? Text(data, field) : "";
        var status = Text(title, "status") switch { "Returning Series" => "continuing", "Ended" or "Canceled" => "ended", "Planned" or "In Production" or "Pilot" => "unreleased", _ => null };
        var runtime = isSeries ? List(title, "episode_run_time").Select(value => value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var minutes) ? minutes : 0).FirstOrDefault() : Number(title, "runtime");
        var imdb = Text(title, "imdb_id") is { Length: > 0 } own ? own : Property(title, "external_ids", JsonValueKind.Object) is { } ids ? Text(ids, "imdb_id") : "";
        return new TitleTexts(
            names.Pl, names.En, Story(Polish("overview")), Story(Text(title, "overview")), names.Original,
            [.. CatalogRules.Genres(List(title, "genres").Select(genre => Clean(Text(genre, "name")))).Take(20)],
            runtime is > 0 ? runtime : null, Date(title, isSeries ? "first_air_date" : "release_date"),
            status == "ended" ? Date(title, "last_air_date")?.Year : null, isSeries ? status : null, ImagePath(Text(title, "poster_path")), ImdbPattern().IsMatch(imdb) ? imdb : null);
    }

    private static IEnumerable<JsonElement> List(JsonElement? parent, string name) =>
        parent is { } element && Property(element, name, JsonValueKind.Array) is { } list ? list.EnumerateArray() : [];

    /// <summary>Zwiastuny ze znanych serwisów. Z każdego rodzaju pierwszy według TMDB.</summary>
    private static Trailer[] TrailersOf(JsonElement title) =>
    [
        .. List(Property(title, "videos", JsonValueKind.Object), "results")
            .Where(video => Text(video, "type") == "Trailer" && Text(video, "iso_639_1") is "pl" or "en")
            .Select(video => new Trailer(Text(video, "iso_639_1"), Property(video, "official", JsonValueKind.True) is not null, Text(video, "site").ToLowerInvariant(), Text(video, "key")))
            .Where(video => video.Service switch { "youtube" => YouTubePattern().IsMatch(video.Key), "vimeo" => VimeoPattern().IsMatch(video.Key), _ => false })
            .DistinctBy(video => (video.Language, video.Official)),
    ];

    /// <summary>Prace, które pokazujemy na stronie tytułu, w tej kolejności. Pozostałej ekipy nie zapisujemy, bo bywa jej kilkaset osób.</summary>
    private static readonly string[] KeyJobs = ["Screenplay", "Writer", "Teleplay", "Story", "Director of Photography", "Original Music Composer", "Music", "Editor", "Producer", "Executive Producer", "Creator"];

    /// <summary>Reżyserzy, najważniejsza ekipa i obsada w kolejności TMDB.</summary>
    private static Credit[] CreditsOf(JsonElement title)
    {
        const int maxCast = 100, maxDirectors = 10, maxPerJob = 10;
        var credits = Property(title, "aggregate_credits", JsonValueKind.Object) ?? Property(title, "credits", JsonValueKind.Object);
        Credit? Read(JsonElement person, string role, string? character) =>
            Number(person, "id") is > 0 and var id && Clean(Text(person, "name")) is { Length: > 0 } name
                ? new Credit(id, name, role, Clean(character) is { Length: > 0 } played ? played : null, Clean(Text(person, "known_for_department")) is { Length: > 0 } department ? department : null, ImagePath(Text(person, "profile_path")), Gender(person))
                : null;
        // W serialu jedna osoba bywa kilkoma postaciami.
        string Character(JsonElement person) => Text(person, "character") is { Length: > 0 } one ? one
            : string.Join(" / ", List(person, "roles").Select(role => Text(role, "character")).Where(name => name != "").Distinct().Take(3));
        var directors = List(credits, "crew").Where(person => Text(person, "job") == "Director" || List(person, "jobs").Any(job => Text(job, "job") == "Director"))
            .OrderByDescending(person => Number(person, "total_episode_count") ?? 0).Select(person => Read(person, "director", null)).OfType<Credit>().DistinctBy(person => person.PersonId).Take(maxDirectors);
        // W filmie każda praca to osobny wpis, a w serialu jedna osoba ma listę prac.
        var jobs = List(credits, "crew").SelectMany(person => List(person, "jobs").Select(job => Text(job, "job")).Append(Text(person, "job")), (person, job) => (Person: person, Job: job))
            // Twórcy serialu są poza listą ekipy.
            .Concat(List(title, "created_by").Select(person => (Person: person, Job: "Creator"))).ToList();
        var crew = KeyJobs.SelectMany(key => jobs.Where(entry => entry.Job == key).OrderByDescending(entry => Number(entry.Person, "total_episode_count") ?? 0).Take(maxPerJob))
            .GroupBy(entry => Number(entry.Person, "id")).Select(same => Read(same.First().Person, "crew", string.Join(" / ", same.Select(entry => entry.Job).Distinct()))).OfType<Credit>();
        // Najważniejsza rola osoby jest pierwsza, więc powtórzenia pomijamy.
        var cast = List(credits, "cast").OrderBy(person => Number(person, "order") ?? int.MaxValue).Select(person => Read(person, "actor", Character(person))).OfType<Credit>().DistinctBy(person => person.PersonId).Take(maxCast);
        return [.. directors, .. crew, .. cast];
    }

    /// <summary>Opis i daty osoby jednym zapytaniem. Null, gdy TMDB już jej nie zna.</summary>
    public async Task<PersonResult?> PersonAsync(int id, string key, SourceTurn turn, CancellationToken cancellationToken)
    {
        if (await turn(() => GetAsync($"person/{id}?append_to_response=translations", key, cancellationToken)) is not { } person) return null;
        if (Property(person, "id", JsonValueKind.Number) is null || Clean(Text(person, "name")) is not { Length: > 0 } name) throw Unexpected();
        var polish = List(Property(person, "translations", JsonValueKind.Object), "translations").Where(item => Text(item, "iso_639_1") == "pl")
            .Select(item => Property(item, "data", JsonValueKind.Object) is { } data ? Story(Text(data, "biography")) : null).FirstOrDefault(text => text is not null);
        return new PersonResult(name, Clean(Text(person, "known_for_department")) is { Length: > 0 } department ? department : null, Date(person, "birthday"), Date(person, "deathday"),
            Clean(Text(person, "place_of_birth")) is { Length: > 0 } place ? place : null, polish, Story(Text(person, "biography")), ImagePath(Text(person, "profile_path")), Gender(person));
    }

    /// <summary>0 znaczy „nie podano”, a 3 „niebinarna”. W obu przypadkach portal pokazuje neutralny rysunek.</summary>
    private static int? Gender(JsonElement person) => Number(person, "gender") is 1 or 2 ? Number(person, "gender") : null;

    /// <summary>Części kolekcji z nazwami po polsku i po angielsku. To dwa zapytania, bo kolekcji nie da się o oba języki zapytać naraz.</summary>
    public async Task<CollectionResult?> CollectionAsync(int id, string key, SourceTurn turn, CancellationToken cancellationToken)
    {
        if (await turn(() => GetAsync($"collection/{id}?language=pl-PL", key, cancellationToken)) is not { } polish) return null;
        if (await turn(() => GetAsync($"collection/{id}?language=en-US", key, cancellationToken)) is not { } english) return null;
        if (Property(polish, "parts", JsonValueKind.Array) is null || Property(english, "parts", JsonValueKind.Array) is null) throw Unexpected();
        // Seriali w kolekcjach nie ma, ale gdyby się pojawiły, mają osobne numery.
        // Bez tłumaczenia TMDB podaje tytuł oryginalny, więc taki sam jak oryginalny jest tłumaczeniem tylko dla filmu w tym języku.
        static IEnumerable<(int Id, string? Title, string? Original, DateOnly? Released)> Parts(JsonElement collection, string language) => List(collection, "parts")
            .Where(part => Text(part, "media_type") is "" or "movie" && Number(part, "id") is > 0)
            .Select(part => (Id: Number(part, "id")!.Value, Title: Named(part), Original: Clean(Text(part, "original_title")) is { Length: > 0 } first ? first : null, Language: Language(part), Released: Date(part, "release_date")))
            .Select(part => (part.Id, part.Title == part.Original && part.Language != language ? null : part.Title, part.Original, part.Released)).DistinctBy(part => part.Item1).Take(200);
        static string? Named(JsonElement item) => Clean(Text(item, "title") is { Length: > 0 } title ? title : Text(item, "name")) is { Length: > 0 } name ? name : null;
        var names = Parts(polish, "pl").ToDictionary(part => part.Id, part => part.Title);
        return new CollectionResult(Named(polish), Named(english), [.. Parts(english, "en").Select(part => new CollectionPart(part.Id, names.GetValueOrDefault(part.Id), part.Title, part.Original, part.Released))]);
    }

    /// <summary>Nazwa, rok, plakat i sezony. Null, gdy TMDB nie zna tytułu. Link do odcinka albo osoby też nie jest tytułem.</summary>
    /// <param name="type">Null, gdy znamy tylko numer z IMDb.</param>
    public async Task<AskedResult?> AskedAsync(string? type, int? tmdbId, string? imdbId, string key, SourceTurn turn, CancellationToken cancellationToken)
    {
        if (tmdbId is null)
        {
            if (await turn(() => GetAsync($"find/{imdbId}?external_source=imdb_id", key, cancellationToken)) is not { } match) return null;
            var movie = List(match, "movie_results").FirstOrDefault();
            var series = List(match, "tv_results").FirstOrDefault();
            (type, tmdbId) = Number(movie, "id") is { } film ? ("movie", film) : ("series", Number(series, "id"));
            if (tmdbId is null) return null;
        }

        var isSeries = type == "series";
        if (await turn(() => GetAsync($"{(isSeries ? "tv" : "movie")}/{tmdbId}?language=pl-PL&append_to_response=external_ids,translations", key, cancellationToken)) is not { } title) return null;
        if (Number(title, "id") is not { } id) throw Unexpected();
        var name = isSeries ? "name" : "title";
        // Ta odpowiedź jest po polsku, więc główny tytuł jest polski albo, gdy TMDB go nie ma, oryginalny. Angielski jest tylko w tłumaczeniach.
        var names = NamesOf(title, name);
        var local = Clean(Text(title, name)) is { Length: > 0 } text ? text : null;
        var original = names.Original ?? local;
        var english = names.Language == "en" ? original : Translated(title, name, "en");
        var imdb = Text(title, "imdb_id") is { Length: > 0 } own ? own : Property(title, "external_ids", JsonValueKind.Object) is { } ids ? Text(ids, "imdb_id") : "";
        return new AskedResult(type!, id, ImdbPattern().IsMatch(imdb) ? imdb : null, names.Pl ?? (local != original ? local : null), english, original, Date(title, isSeries ? "first_air_date" : "release_date")?.Year,
            ImagePath(Text(title, "poster_path")), isSeries ? SeasonsOf(title) : []);
    }

    /// <summary>Sezony bez odcinków specjalnych. Wcześniejsze niż ostatnio nadany odcinek są wyemitowane w całości.</summary>
    private static AskedSeason[] SeasonsOf(JsonElement title)
    {
        var last = Property(title, "last_episode_to_air", JsonValueKind.Object);
        var (season, episode) = last is { } aired ? (Number(aired, "season_number"), Number(aired, "episode_number")) : (null, null);
        return [.. List(title, "seasons").Select(item => (Number: Number(item, "season_number"), Episodes: Number(item, "episode_count"))).Where(item => item.Number is > 0 && item.Episodes is >= 0)
            .Select(item => new AskedSeason(item.Number!.Value, item.Episodes!.Value, season is null || episode is null ? null : item.Number < season ? item.Episodes : item.Number == season ? Math.Min(episode.Value, item.Episodes.Value) : 0))
            .DistinctBy(item => item.Number).OrderBy(item => item.Number).Take(200)];
    }

    private static DateOnly? Date(JsonElement parent, string name) => DateOnly.TryParseExact(Text(parent, name), "yyyy-MM-dd", out var date) ? date : null;

    /// <summary>
    /// Najwcześniejsze wydanie każdego rodzaju w każdym kraju oraz najbliższe wznowienie, czyli takie samo wydanie co najmniej rok później. Pokazy festiwalowe pomijamy.
    /// Data ze strony filmu jest osobno, bo TMDB nie mówi, czego dotyczy. Co jest premierą, ustala baza (catalog.place_releases).
    /// </summary>
    private static List<Release> ReleasesOf(JsonElement title, DateOnly today)
    {
        var company = List(title, "production_companies").Select(item => Platforms.Known(Text(item, "name"))).FirstOrDefault(name => name is not null);
        var all = List(Property(title, "release_dates", JsonValueKind.Object), "results").SelectMany(place => List(place, "release_dates"), (place, item) => (
            Country: Text(place, "iso_3166_1"), Kind: Number(item, "type") switch { 2 or 3 => "cinema", 4 => "digital", 5 => "physical", 6 => "tv", _ => null }, Note: Text(item, "note"),
            // To dzień w tym kraju, zapisany jako północ. Przeliczenie na strefę mogłoby go zmienić.
            Date: Part(Text(item, "release_date").Split('T')[0])))
            .Where(item => item.Kind is not null && item.Date is not null && item.Country is { Length: 2 } country && country.All(char.IsAsciiLetterUpper))
            .Select(item => new Release(item.Country, item.Kind!, item.Date!.Value.Day, item.Date.Value.Month, item.Date.Value.Year,
                Platforms.Known(item.Note) ?? (item.Kind == "digital" ? company : null), AgainPattern().IsMatch(item.Note)))
            .OrderBy(item => item.Year).ThenBy(item => item.Month ?? 13).ThenBy(item => item.Day ?? DateOnly.MaxValue);
        List<Release> found = [];
        foreach (var kind in all.GroupBy(item => (item.Country, item.Kind)))
        {
            var first = kind.First();
            found.Add(first);
            var since = first.Day?.AddYears(1) ?? new DateOnly(first.Year + 1, 12, 31);
            if (first.Kind != "physical" && kind.FirstOrDefault(item => item.Day > since && item.Day > today.AddMonths(-2)) is { } back) found.Add(back);
        }

        if (Part(Text(title, "release_date")) is { } own) found.Add(new Release("", "primary", own.Day, own.Month, own.Year, null, false));
        return found;
    }

    /// <summary>
    /// Zapowiedzi z jednego miesiąca, najpopularniejsze pierwsze. Każda strona to osobne zapytanie, więc dalszych stron niż trzeba nie pobieramy.
    /// </summary>
    /// <param name="query">Warunki bez strony i sortowania, na przykład "discover/movie?region=PL".</param>
    /// <returns>Null, gdy TMDB odpowiada, ale nie listą. To kłopot tylko tej listy, więc nie wstrzymuje innych pytań.</returns>
    public async Task<IReadOnlyList<Found>?> DiscoverAsync(string query, int pages, string key, SourceTurn turn, CancellationToken cancellationToken)
    {
        var isSeries = query.StartsWith("discover/tv");
        List<Found> found = [];
        for (var page = 1; page <= pages; page++)
        {
            var number = page;
            if (await turn(() => GetAsync($"{query}&include_adult=false&sort_by=popularity.desc&page={number}", key, cancellationToken)) is not { } reply || Property(reply, "results", JsonValueKind.Array) is not { } results) return null;
            found.AddRange(results.EnumerateArray().Where(item => Number(item, "id") is > 0 && Property(item, "adult", JsonValueKind.True) is null)
                .Select(item => new Found(Number(item, "id")!.Value, Date(item, isSeries ? "first_air_date" : "release_date"),
                    Property(item, "popularity", JsonValueKind.Number) is { } value && value.TryGetDouble(out var popularity) && double.IsFinite(popularity) ? popularity : 0)));
            if (results.GetArrayLength() == 0 || page >= (Number(reply, "total_pages") ?? 0)) break;
        }

        // Między stronami lista mogła się przesunąć i coś powtórzyć.
        return [.. found.DistinctBy(item => item.TmdbId)];
    }

    private static string[] NetworksOf(JsonElement title) => [.. List(title, "networks").Select(item => Clean(Text(item, "name"))).Where(name => name != "").Distinct().Take(5)];

    /// <summary>Początki sezonów oraz ostatni i następny odcinek. Pełną listę dat ma tylko TVDB.</summary>
    private static List<Premiere> EpisodesOf(JsonElement title) =>
    [
        .. new[] { "next_episode_to_air", "last_episode_to_air" }.Select(name => Property(title, name, JsonValueKind.Object)).OfType<JsonElement>()
            .Select(item => (Season: Number(item, "season_number"), Episode: Number(item, "episode_number"), Date: Part(Text(item, "air_date"))))
            .Concat(List(title, "seasons").Select(item => (Season: Number(item, "season_number"), Episode: (int?)1, Date: Part(Text(item, "air_date")))))
            .Where(item => item is { Season: > 0, Episode: > 0, Date: not null }).DistinctBy(item => (item.Season, item.Episode)).Take(200)
            .Select(item => new Premiere(item.Season!.Value, item.Episode!.Value, item.Date!.Value.Day, item.Date.Value.Month, item.Date.Value.Year)),
    ];

    /// <summary>Pełny dzień, sam rok albo rok z miesiącem. Brakującej części nie zgadujemy.</summary>
    private static (DateOnly? Day, int? Month, int Year)? Part(string text)
    {
        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", out var day)) return day.Year is >= 1800 and <= 2200 ? (day, day.Month, day.Year) : null;
        var parts = text.Split('-');
        return parts.Length is 1 or 2 && parts[0].Length == 4 && int.TryParse(parts[0], System.Globalization.NumberStyles.None, null, out var year) && year is >= 1800 and <= 2200
            ? parts.Length == 1 ? (null, null, year) : int.TryParse(parts[1], System.Globalization.NumberStyles.None, null, out var month) && month is >= 1 and <= 12 ? (null, month, year) : null : null;
    }

    /// <summary>Dłuższy tekst z zachowanymi akapitami.</summary>
    private static string? Story(string value)
    {
        const int maxLength = 6000;
        var text = string.Concat(value.Where(character => character == '\n' || !char.IsControl(character) && !char.IsSurrogate(character)).Take(maxLength)).Trim();
        return text == "" ? null : text;
    }

    /// <summary>Kraje produkcji. Seriale często mają tylko kraj pochodzenia.</summary>
    private static string[] CountriesOf(JsonElement title)
    {
        string[] Names(IEnumerable<string?> names) => [.. names.Select(Clean).Where(name => name != "").Distinct().Take(20)];
        // Nazwa, a nie kod: dla dawnych państw TMDB ma własne kody, a nazwy zna już słownik krajów.
        var produced = Names(List(title, "production_countries").Select(country => Text(country, "name") is { Length: > 0 } name ? name : Text(country, "iso_3166_1")));
        return produced.Length > 0 ? produced : Names(List(title, "origin_country").Where(code => code.ValueKind == JsonValueKind.String).Select(code => code.GetString()));
    }

    /// <summary>Null oznacza, że TMDB nie zna tytułu.</summary>
    private async Task<JsonElement?> GetAsync(string path, string key, CancellationToken cancellationToken, bool reportTooLarge = false)
    {
        // TMDB ma dwa rodzaje kluczy: długi token do nagłówka i krótki klucz, który musi być w adresie.
        var isToken = key.Contains('.');
        if (!isToken) path += (path.Contains('?') ? '&' : '?') + "api_key=" + Uri.EscapeDataString(key);
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (isToken) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);

        try
        {
            using var response = await _http.SendAsync(request, cancellationToken);
            switch (response.StatusCode)
            {
                case HttpStatusCode.OK:
                    using (var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken)))
                        return document.RootElement.Clone();
                case HttpStatusCode.NotFound:
                    return null;
                case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                    throw new SourceException(await IsBlockedAsync(response, cancellationToken) ? SourceException.AccountBlocked : SourceException.InvalidKey);
                case HttpStatusCode.TooManyRequests:
                    var wait = response.Headers.RetryAfter?.Delta ?? response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow ?? TimeSpan.FromMinutes(1);
                    throw new SourceException(SourceException.RateLimited, TimeSpan.FromSeconds(Math.Clamp(wait.TotalSeconds, 10, 3600)));
                default:
                    throw Unexpected();
            }
        }
        catch (HttpRequestException exception) when (reportTooLarge && exception.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            throw new TooLargeException();
        }
        // Oryginalnego wyjątku nie przekazujemy dalej, żeby adres z kluczem nie mógł trafić do logów.
        catch (Exception exception) when (exception is HttpRequestException or JsonException or IOException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            throw Unexpected();
        }
    }

    public void Dispose() => _http.Dispose();

    /// <summary>Kody TMDB: zawieszony klucz (10), wyłączone konto (31), zawieszony użytkownik (45).</summary>
    private static async Task<bool> IsBlockedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            using var body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken));
            return Number(body.RootElement, "status_code") is 10 or 31 or 45;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static SourceException Unexpected() => new(SourceException.Unavailable);

    private static int? Number(JsonElement parent, string name) => Property(parent, name, JsonValueKind.Number) is { } value && value.TryGetInt32(out var number) ? number : null;

    private static string Text(JsonElement parent, string name) => Property(parent, name, JsonValueKind.String)?.GetString() ?? "";

    private static JsonElement? Property(JsonElement parent, string name, JsonValueKind kind) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && value.ValueKind == kind ? value : null;

    private static string? ImagePath(string value) => ImagePattern().IsMatch(value) ? value : null;

    // Ten sam wzór pilnuje tabel catalog.vod_logos i catalog.persons. Innych formatów, na przykład SVG, nie przyjmujemy.
    [GeneratedRegex(@"^/[A-Za-z0-9]{1,64}\.(jpg|png)\z")]
    private static partial Regex ImagePattern();

    [GeneratedRegex(@"\b(re-?(release|issue)|anniversary|restor|remaster)", RegexOptions.IgnoreCase)]
    private static partial Regex AgainPattern();

    [GeneratedRegex(@"^tt[0-9]{7,10}\z")]
    private static partial Regex ImdbPattern();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{6,20}\z")]
    private static partial Regex YouTubePattern();

    [GeneratedRegex(@"^[0-9]{5,12}\z")]
    private static partial Regex VimeoPattern();

    private static string Clean(string? value) =>
        string.Concat((value ?? "").Where(character => !char.IsControl(character) && !char.IsSurrogate(character)).Take(100)).Trim();

    /// <summary>Odpowiedź przekracza rozmiar, na jaki się godzimy.</summary>
    private sealed class TooLargeException : Exception;
}
