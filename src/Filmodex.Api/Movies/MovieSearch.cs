using System.Data.Common;
using Filmodex.Api.Personal;
using Filmodex.Api.Ratings;
using Filmodex.Api.Search;
using Filmodex.Api.Requests;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Movies;

public sealed record MovieRow(
    Guid MediaId, string Type, string Title, string? OriginalTitle, int? Year, Guid[] Servers, string? CoverUrl, bool IsAnnouncement, bool IsHidden,
    string? BestServer, int? Width, int? Height, int? PartWidth, int? PartHeight, bool OnVod, string[] Genres, string[] GenreKeys, Rating? Rating, Reason? Reason, Community? Community)
{
    /// <summary>Serwery tej osoby, na których jest tytuł.</summary>
    public int ServerCount => Servers.Length;

    public Guid? BestServerId { get; init; }

    /// <summary>Wynik w rankingu, w skali 0-10. Null poza rankingiem.</summary>
    public decimal? Score { get; init; }
}

/// <summary>Średnia ocen osób z portalu. Bez głosów jej nie ma.</summary>
public sealed record Community(decimal Value, int Votes);

/// <summary>Dlaczego tytuł pasuje, gdy wpisanych słów nie ma w tytule.</summary>
/// <param name="Kind">person, character, collection, episode, overview albo id.</param>
/// <param name="Season">Sezon do otwarcia, gdy pasuje tytuł odcinka.</param>
/// <param name="Person">Osoba, do której strony prowadzi powód.</param>
/// <param name="CollectionId">Kolekcja, do której strony prowadzi powód.</param>
public sealed record Reason(string Kind, string? Text, int? Season, PersonLink? Person = null, int? CollectionId = null);

/// <summary>Ocena i jej źródło. Portal nie wie, skąd ma ją Jellyfin, więc podpisuje ją jego nazwą.</summary>
/// <param name="Source">tmdb albo jellyfin.</param>
public sealed record Rating(decimal Value, string Source, int? Votes)
{
    /// <summary>Czyta trzy kolumny z widoku catalog.ratings.</summary>
    public static Rating? Read(DbDataReader row, int column) =>
        row.IsDBNull(column) ? null : new Rating(row.GetDecimal(column), row.GetString(column + 1), row.Nullable<int?>(column + 2));
}

/// <param name="Person">Reżyser albo aktor, dzięki któremu film pasuje, albo wpisany numer. Null, gdy pasuje tytuł.</param>
public sealed record Suggestion(Guid MediaId, string Type, string Title, int? Year, string? CoverUrl, string? Person);

/// <summary>
/// Jedno zapytanie dla katalogu i listy „Chcę obejrzeć”. Działa rolą wyszukiwarki, która nie ma prawa do list,
/// dlatego identyfikatory z listy, historii i ulubionych dostaje jako parametr.
/// </summary>
public sealed partial class MovieSearch([FromKeyedServices(DbRole.Search)] NpgsqlDataSource database, IConfiguration configuration, WatchHistory history, Favorites favorites, TitleRequests requests, Subscriptions subscriptions)
{
    private readonly TimeSpan _optionsLifetime = TimeSpan.FromSeconds(configuration.GetValue("Catalog:OptionsCacheSeconds", 15));
    public const int PageSize = 48;

    /// <summary>Tytuł według kolejności, którą ułożyła ta osoba, a domyślnie w języku strony. Regułę zna baza: catalog.best_title i catalog.title_in. Obok jest prawdziwy tytuł oryginalny.</summary>
    /// <param name="viewer">Parametr z użytkownikiem.</param>
    /// <param name="language">Parametr z językiem strony. Pusty: ostatni język strony tej osoby.</param>
    public static string BestTitle(string viewer, string language) => $"""
        JOIN LATERAL (
            SELECT catalog.title_in((SELECT catalog.titles_for({viewer}, {language})), s.pl, s.en, s.own_pl, s.own_en, s.original_title) AS title, s.original_title
            FROM catalog.shown_titles s WHERE s.media_id = m.media_id
        ) t ON true
        """;

    /// <summary>Adres okładki albo null, gdy plugin jeszcze jej nie przysłał.</summary>
    public const string Cover =
        "(SELECT '/api/covers/' || c.sha256 FROM catalog.covers c WHERE c.sha256 = m.cover_sha256 AND c.picture IS NOT NULL)";

    private const string VisibleCopies =
        "availability.visible_copies($1) v JOIN availability.copies c ON c.instance_id = v.instance_id AND c.copy_id = v.copy_id";

    private const string Lines = "greatest(coalesce(c.height, 0), coalesce(c.width, 0) * 9 / 16.0)";

    /// <param name="saved">Filmy do pokazania w tej kolejności (na przykład z listy użytkownika) albo null dla całego katalogu.</param>
    public async Task<(int Total, List<MovieRow> Movies)> FindAsync(
        Guid viewer, MovieFilter filter, Guid[]? saved, CancellationToken cancellationToken, int pageSize = PageSize)
    {
        var conditions = await ConditionsAsync(viewer, filter, saved, cancellationToken);
        var (with, rank) = (conditions.With, conditions.Rank);
        const string language = "$2";
        var searching = rank != "";
        var isRanked = filter.Ranking || filter.Sort == "source";
        var order = filter.Sort switch
        {
            _ when isRanked => "scores.score DESC NULLS LAST, scores.votes DESC NULLS LAST,",
            "newest" => "m.year DESC NULLS LAST,",
            "oldest" => "m.year NULLS LAST,",
            // Ta sama data co w „Nowo dodanych”. Tytuły spoza serwerów tej osoby i te z nieznaną datą są na końcu.
            "added" => "nullif(added.at, '-infinity') DESC NULLS LAST, m.created_at DESC,",
            "rating" => "rated.value DESC NULLS LAST,",
            "community" => "(SELECT value FROM catalog.community_ratings r WHERE r.media_id = m.media_id) DESC NULLS LAST, (SELECT votes FROM catalog.community_ratings r WHERE r.media_id = m.media_id) DESC NULLS LAST,",
            "title" => "",
            _ when saved is not null => "l.position,",
            _ when searching => rank + ",",
            _ => "",
        };
        var sorted = filter.Sort switch
        {
            "added" => "LEFT JOIN (SELECT media_id, max(arrived_at) AS at FROM availability.arrivals($1) GROUP BY media_id) added ON added.media_id = m.media_id",
            // OFFSET 0: oceny liczone raz dla wszystkich, a nie osobno dla każdego tytułu.
            "rating" => "LEFT JOIN (SELECT media_id, value FROM catalog.ratings OFFSET 0) rated ON rated.media_id = m.media_id",
            _ => "",
        };
        var collation = filter.Lang == "pl" ? "pl-x-icu" : "en-x-icu";
        var offset = (Math.Clamp(filter.Page, 1, 100_000) - 1) * pageSize;
        var rows = await database.QueryAsync(
            $"""
            WITH {(with != "" ? with + "," : "")} movies AS (
                SELECT m.media_id, t.title, t.original_title, {(isRanked ? "round(scores.score, 2)" : "NULL::numeric")} AS score, count(*) OVER ()::int AS total,
                    row_number() OVER (ORDER BY {order} t.title COLLATE "{collation}", m.year, m.media_id) AS position
                FROM catalog.media m {BestTitle("$1", language)} {conditions.Join} {sorted}
                WHERE {conditions.Everything}
                ORDER BY position LIMIT {pageSize} OFFSET {offset}
            )
            -- Serwery i najlepszą kopię sprawdzamy dopiero dla filmów z tej strony.
            SELECT m.media_id, movies.title, movies.original_title, m.year,
                ARRAY(SELECT DISTINCT v.instance_id FROM availability.visible_copies($1) v WHERE v.media_id = m.media_id),
                total, {Cover}, m.is_announcement, m.hidden_at IS NOT NULL,
                best.name, best.width, best.height, best.part_width, best.part_height, coalesce((SELECT status = 'available' FROM catalog.vod WHERE vod.media_id = m.media_id), false),
                ARRAY(SELECT jsonb_array_elements_text(details.genres) LIMIT 3),
                rating.value, rating.source, rating.votes, m.type, {(searching ? "reason.kind, reason.text, reason.season" : "NULL::text, NULL::text, NULL::int")}, community.value, community.votes, details.keys, movies.score, best.instance_id
            FROM movies JOIN catalog.media m USING (media_id)
            LEFT JOIN LATERAL (
                SELECT genres, genre_keys[1:3] AS keys FROM catalog.media_details WHERE media_id = m.media_id
                ORDER BY language = {language} DESC, language = 'en' DESC, language LIMIT 1
            ) details ON true
            LEFT JOIN LATERAL (
                (SELECT i.name, c.width, c.height, NULL::int AS part_width, NULL::int AS part_height, i.instance_id FROM {VisibleCopies} JOIN availability.instances i ON i.instance_id = v.instance_id
                WHERE m.type = 'movie' AND v.media_id = m.media_id ORDER BY {Lines} DESC, {IsHdr("c")} DESC, i.name, i.instance_id LIMIT 1)
                UNION ALL
                (WITH episodes AS (
                    SELECT DISTINCT ON (i.instance_id, c.season_number, c.episode_number, coalesce(c.episode_number::text, c.air_date::text, c.copy_id))
                        i.instance_id, i.name, c.width, c.height, c.quality, {Lines} AS lines
                    FROM {VisibleCopies} JOIN availability.instances i ON i.instance_id = v.instance_id
                    WHERE m.type = 'series' AND v.media_id = m.media_id
                    ORDER BY i.instance_id, c.season_number, c.episode_number, coalesce(c.episode_number::text, c.air_date::text, c.copy_id), {Lines} DESC
                ), ranked AS (
                    SELECT *, row_number() OVER (PARTITION BY instance_id ORDER BY lines DESC) AS place, count(*) OVER (PARTITION BY instance_id) AS size FROM episodes
                )
                -- W serialu liczy się jakość, którą ma ponad połowa odcinków. Lepszą, jeśli jest, podajemy osobno.
                SELECT r.name, r.width, r.height, CASE WHEN top.quality IS DISTINCT FROM r.quality THEN top.width END, CASE WHEN top.quality IS DISTINCT FROM r.quality THEN top.height END, r.instance_id
                FROM ranked r CROSS JOIN (SELECT width, height, quality FROM episodes ORDER BY lines DESC LIMIT 1) top
                WHERE r.place = r.size / 2 + 1 ORDER BY r.lines DESC, r.name, r.instance_id LIMIT 1)
            ) best ON true
            -- OFFSET 0 każe liczyć ocenę tylko tytułom z tej strony. Bez tego baza liczy ją dla całego katalogu.
            JOIN LATERAL (SELECT r.value, r.source, r.votes FROM catalog.ratings r WHERE r.media_id = m.media_id OFFSET 0) rating ON true
            LEFT JOIN LATERAL (SELECT value, votes FROM catalog.community_ratings r WHERE r.media_id = m.media_id) community ON true
            {(searching ? conditions.Reason : "")}
            ORDER BY position
            """,
            row => (Total: row.GetInt32(5), Movie: new MovieRow(row.GetGuid(0), row.GetString(19), row.GetString(1), row.Nullable<string>(2), row.Nullable<int?>(3),
                row.GetFieldValue<Guid[]>(4), row.Nullable<string>(6), row.GetBoolean(7), row.GetBoolean(8),
                row.Nullable<string>(9), row.Nullable<int?>(10), row.Nullable<int?>(11), row.Nullable<int?>(12), row.Nullable<int?>(13), row.GetBoolean(14), row.GetFieldValue<string[]>(15), row.Nullable<string[]>(25) ?? [], Rating.Read(row, 16),
                row.IsDBNull(20) ? null : new Reason(row.GetString(20), Excerpt(row.Nullable<string>(21), filter.Q!), row.Nullable<int?>(22)),
                row.IsDBNull(23) ? null : new Community(row.GetDecimal(23), row.GetInt32(24))) { Score = row.Nullable<decimal?>(26), BestServerId = row.Nullable<Guid?>(27) }),
            cancellationToken, [.. conditions.Parameters]);
        var movies = rows.ConvertAll(row => row.Movie);
        if (searching) await LinkReasonsAsync(movies, cancellationToken);
        return (rows.Count > 0 ? rows[0].Total : 0, movies);
    }

    /// <summary>Dopisuje do powodów trafienia, dokąd prowadzą. Osobno, bo dotyczy tylko tytułów z jednej strony wyników.</summary>
    private async Task LinkReasonsAsync(List<MovieRow> movies, CancellationToken cancellationToken)
    {
        // Przy postaci nazwisko jest w nawiasie na końcu: „Neo (Keanu Reeves)”.
        static string? NameOf(Reason? reason) => reason switch
        {
            { Kind: "person", Text: { } text } => text,
            { Kind: "character", Text: { } text } when text.LastIndexOf(" (", StringComparison.Ordinal) is > 0 and var start && text.EndsWith(')') => text[(start + 2)..^1],
            _ => null,
        };
        var people = await People.LinksAsync(database, [.. movies.Where(movie => NameOf(movie.Reason) is not null).Select(movie => (movie.MediaId, NameOf(movie.Reason)!))], cancellationToken);
        var fromCollections = movies.Where(movie => movie.Reason?.Kind == "collection").Select(movie => movie.MediaId).ToArray();
        var collections = fromCollections.Length == 0 ? [] : (await database.QueryAsync($"SELECT media_id, collection_id FROM catalog.collections c WHERE media_id = ANY ($1) AND {Collections.HasMore}",
            row => (Id: row.GetGuid(0), Collection: row.GetInt32(1)), cancellationToken, [fromCollections])).ToDictionary(row => row.Id, row => row.Collection);
        for (var index = 0; index < movies.Count; index++)
        {
            var movie = movies[index];
            if (NameOf(movie.Reason) is { } name) movies[index] = movie with { Reason = movie.Reason! with { Person = people[(movie.MediaId, name)] } };
            else if (collections.TryGetValue(movie.MediaId, out var collection)) movies[index] = movie with { Reason = movie.Reason! with { CollectionId = collection } };
        }
    }

    /// <summary>Wszystkie filmy pasujące do filtrów, bez stron.</summary>
    public async Task<Guid[]> MatchingAsync(Guid viewer, MovieFilter filter, CancellationToken cancellationToken)
    {
        var conditions = await ConditionsAsync(viewer, filter, null, cancellationToken);
        return [.. await database.QueryAsync($"{(conditions.With == "" ? "" : "WITH " + conditions.With)} SELECT m.media_id FROM catalog.media m WHERE {conditions.Everything}",
            row => row.GetGuid(0), cancellationToken, [.. conditions.Parameters])];
    }

    /// <summary>Rodzaj tytułów albo null, gdy oba. Stan dotyczy tylko seriali.</summary>
    private static string? TypeOf(MovieFilter filter, bool isList) => filter.Type switch { "all" => null, null when isList => null, null => "movie", var type => type };

    /// <summary>
    /// Warunki wspólne dla listy, liczników i działań na wszystkich pasujących. $1 to użytkownik, a $2 język.
    /// Filtry z licznikami są osobno, bo licznik pomija własny filtr. Resolution, Hdr, Audio, Subtitles, Library i Language dotyczą pliku.
    /// </summary>
    private sealed class Conditions(Guid viewer, string language)
    {
        public List<object?> Parameters { get; } = [viewer, language];
        public string With = "", Join = "", Rank = "", Reason = "";
        public List<string> Where { get; } = [];
        public string? Type, State, Absent, Origin, Requested, Genre, Country, Resolution, Hdr, Audio, Subtitles, Library, Server;

        /// <summary>Dźwięk albo napisy w danym języku. Bez własnych liczników, bo mają je oba języki osobno.</summary>
        public string? Language;
        public bool Available;

        public string Add(object value)
        {
            Parameters.Add(value);
            return "$" + Parameters.Count;
        }

        /// <summary>Plików odcinków jest dużo więcej niż filmów, więc przy filmach baza ma ich w ogóle nie czytać.</summary>
        public string? FileType => Type switch { "movie" => "c.type = 'movie'", "series" => "c.type = 'episode'", _ => null };
        private IEnumerable<string> File => new[] { Resolution, Hdr, Audio, Subtitles, Library, Language }.OfType<string>();
        public bool NeedsFile => Available || File.Any();

        /// <summary>Wybrany serwer zawęża pliki, ale sam ich nie wymaga: „na serwerze A lub w subskrypcji” obejmuje też tytuły bez pliku.</summary>
        private IEnumerable<string> FileWhere => new[] { FileType ?? "true", Server }.OfType<string>().Concat(File);

        /// <summary>Wszystkie warunki pliku musi spełnić ten sam plik: „4K z polskim dźwiękiem” to jeden plik, a nie dwa różne. W serialu wystarczy jeden odcinek.</summary>
        public string Everything => string.Join(" AND ", new[] { "true" }.Concat([
            .. Where, .. new[] { Type is null ? null : $"m.type = '{Type}'", State, Absent, Origin, Requested, Genre, Country }.OfType<string>(),
            .. !NeedsFile ? [] : new[] { In($"SELECT v.media_id FROM {VisibleCopies} WHERE {string.Join(" AND ", FileWhere)}") },
        ]));
    }

    private async Task<Conditions> ConditionsAsync(Guid viewer, MovieFilter filter, Guid[]? saved, CancellationToken cancellationToken)
    {
        if (filter.Error is not null) throw new InvalidOperationException("Filtr z błędem nie może trafić do zapytania.");
        var result = new Conditions(viewer, filter.Lang ?? "") { Type = TypeOf(filter, saved is not null), Available = filter.Available && !filter.Either };
        var (where, add) = (result.Where, (Func<object, string>)result.Add);
        // Ukryty tytuł zostaje na liście, ale nie w katalogu.
        if (saved is null) where.Add("m.hidden_at IS NULL");
        else result.Join = $"JOIN unnest({add(saved)}) WITH ORDINALITY l(media_id, position) ON l.media_id = m.media_id";

        if (!string.IsNullOrWhiteSpace(filter.Q))
        {
            (result.With, result.Rank, result.Reason) = await MatchAsync(filter.Q!, true, add, cancellationToken);
            where.Add(In("SELECT media_id FROM matched"));
        }

        if (filter.Ranking || filter.ByFrom is not null || filter.Sort == "source")
        {
            result.With += (result.With == "" ? "" : ",") + Scores(filter, add);
            // Nieużytego wyniku pośredniego baza nie liczy, więc liczniki nie płacą za samo sortowanie.
            result.Join += " LEFT JOIN scores ON scores.media_id = m.media_id";
            if (filter.Ranking) where.Add(In("SELECT media_id FROM scores"));
            if (filter.ByFrom is { } best) where.Add(In($"SELECT media_id FROM scores WHERE plain >= {add(best)}"));
        }

        if (filter.Announcements) where.Add("m.is_announcement");
        if (filter.Released) where.Add("NOT m.is_announcement");
        if (filter.BasedOn is { } based)
        {
            // Każde słowo, bez końcówki, na początku jakiegoś słowa z tytułu dzieła albo nazwiska autora: „Dickensa”, „Opowieści wigilijnej”.
            var words = Words.Default.Roots(based).Select(word => $"' ' || w.search_name LIKE {add($"% {word}%")}").DefaultIfEmpty("false");
            where.Add(In($"SELECT t.media_id FROM catalog.all_work_titles t WHERE t.work_id = ANY (ARRAY(SELECT w.work_id FROM catalog.known_works w WHERE {string.Join(" AND ", words)})) AND NOT t.original AND t.media_id IS NOT NULL"));
        }

        if (filter.From is { } from) where.Add($"m.year >= {add(from)}");
        if (filter.To is { } to) where.Add($"m.year <= {add(to)}");
        if (filter.Rating is { } rating) where.Add(In($"SELECT media_id FROM catalog.ratings WHERE value >= {add(rating)}"));
        if (filter.Community is { } community) where.Add(In($"SELECT media_id FROM catalog.community_ratings WHERE value >= {add(community)}"));
        if (filter.History is { } seen)
        {
            var titles = await history.TitlesAsync(viewer, null, cancellationToken);
            var ids = titles.Where(title => seen == "progress" ? title.InProgress : title.IsWatched).Select(title => title.MediaId).ToArray();
            where.Add((seen == "unwatched" ? "NOT " : "") + In($"SELECT unnest({add(ids)}::uuid[])"));
        }

        if (filter.Favorites) where.Add(In($"SELECT unnest({add(await favorites.TitlesAsync(viewer, cancellationToken))}::uuid[])"));
        if (filter.Runtime is { } runtime) where.Add($"m.runtime_minutes <= {add(runtime)}");
        if (filter.RuntimeFrom is { } longer) where.Add($"m.runtime_minutes >= {add(longer)}");
        if (filter.Service.Values.Length > 0)
            where.Add(In($"SELECT o.media_id FROM catalog.vod_offers o JOIN catalog.vod USING (media_id) WHERE vod.status = 'available' AND o.name = ANY ({add(filter.Service.Values)})"));
        if (filter.Servers.Length > 0) result.Server = $"c.instance_id = ANY ({add(filter.Servers)})";
        if (filter.Subscribed || filter.Watchable)
        {
            var own = await subscriptions.OwnAsync(viewer, cancellationToken);
            var there = own.Any ? $"SELECT o.media_id FROM catalog.vod_offers o JOIN catalog.vod USING (media_id) WHERE vod.status = 'available' AND {own.Fits(add(own.Services) + "::text[]")}" : "SELECT NULL::uuid";
            // Dwa miejsca naraz się sumują, bo ktoś pyta, co może obejrzeć, a nie co ma podwójnie.
            if (filter.Subscribed && !filter.Either) where.Add(In(there));
            if (filter.Either) where.Add(In($"{there} UNION SELECT c.media_id FROM availability.visible_copies($1) c WHERE {result.Server ?? "true"}"));
        }

        if (filter.Vod) where.Add(In("SELECT media_id FROM catalog.vod WHERE status = 'available'"));

        if (filter.State is { } state) result.State = $"m.series_status = {add(state)}";
        if (filter.Absent is { } absent)
            result.Absent = "NOT " + In(absent switch { "any" => Present, "mine" => $"{Present} AND c.instance_id = ANY ({add(filter.Managed!)})", _ => $"{Present} AND c.instance_id = {add(Guid.Parse(absent))}" });
        result.Origin = filter.Origin is { } origin ? OriginOf(origin) : null;
        if (filter.Requested)
            result.Requested = In($"SELECT unnest({add((await requests.WantedAsync(filter.Managed, null, cancellationToken)).Keys.ToArray())}::uuid[])");
        result.Genre = Titles(filter.Genre,
            values => $"EXISTS (SELECT FROM catalog.media_details d WHERE d.media_id = m.media_id AND d.genre_keys && {values})",
            // Gatunki mogą być zapisane w kilku językach, więc zbieramy je ze wszystkich.
            values => $"{values} <@ ARRAY(SELECT unnest(d.genre_keys) FROM catalog.media_details d WHERE d.media_id = m.media_id)");
        result.Country = Titles(filter.Country, values => $"coalesce(m.country_codes && {values}, false)", values => $"m.country_codes @> {values}");

        if (filter.Resolutions.Length > 0) result.Resolution = $"c.quality = ANY ({add(filter.Resolutions)})";
        if (filter.Hdr) result.Hdr = IsHdr("c");
        result.Audio = Languages("c.audio_languages", filter.Audio);
        result.Subtitles = Languages("c.subtitle_languages", filter.Subtitles);
        if (Languages("c.audio_languages", filter.Language) is { } heard) result.Language = $"({heard} OR {Languages("c.subtitle_languages", filter.Language)})";
        if (filter.Libraries.Length > 0)
            result.Library = $"(c.instance_id, c.library_id) IN (SELECT * FROM unnest({add(filter.Libraries.Select(library => library.Instance).ToArray())}, {add(filter.Libraries.Select(library => library.Library).ToArray())}))";
        return result;

        string? Titles(Choice choice, Func<string, string> any, Func<string, string> all)
        {
            List<string> parts = [];
            if (choice.Values.Length > 0) parts.Add((choice.All ? all : any)(add(choice.Values)));
            if (choice.Without.Length > 0) parts.Add($"NOT {any(add(choice.Without))}");
            return parts.Count == 0 ? null : string.Join(" AND ", parts);
        }

        string? Languages(string column, Choice choice) => choice.Values.Length == 0 ? null
            : $"{column} {(choice.All ? "@>" : "&&")} ARRAY(SELECT availability.language_code(code) FROM unnest({add(choice.Values)}) code)";
    }

    /// <summary>Kilka filmów do listy pod polem wyszukiwania, osoby, dzięki którym pasują, i liczba wszystkich pasujących.</summary>
    public async Task<(int Total, List<Suggestion> Movies, IEnumerable<PersonLink> People)> SuggestAsync(Guid viewer, string? typed, string? lang, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(typed) || typed.Length > Phrase.MaxLength) return (0, [], []);
        List<object?> parameters = [viewer, lang ?? ""];
        var (with, rank, reason) = await MatchAsync(typed, false, value =>
        {
            parameters.Add(value);
            return "$" + parameters.Count;
        }, cancellationToken);
        var rows = await database.QueryAsync(
            $"""
            WITH {with}, best AS (
                SELECT m.media_id, t.title, m.year, count(*) OVER ()::int AS total,
                    row_number() OVER (ORDER BY {rank}, t.title COLLATE "{(lang == "pl" ? "pl-x-icu" : "en-x-icu")}", m.year, m.media_id) AS position
                FROM catalog.media m {BestTitle("$1", "$2")}
                WHERE m.hidden_at IS NULL AND {In("SELECT media_id FROM matched")}
                ORDER BY position LIMIT 6
            )
            SELECT best.media_id, best.title, best.year, {Cover}, CASE WHEN reason.kind IN ('person', 'id') THEN reason.text END, total, m.type, coalesce(reason.kind = 'person', false)
            FROM best JOIN catalog.media m USING (media_id) {reason} ORDER BY position
            """,
            row => (Total: row.GetInt32(5), IsPerson: row.GetBoolean(7), Movie: new Suggestion(row.GetGuid(0), row.GetString(6), row.GetString(1), row.Nullable<int?>(2), row.Nullable<string>(3), row.Nullable<string>(4))),
            cancellationToken, [.. parameters]);
        var people = await People.LinksAsync(database, [.. rows.Where(row => row.IsPerson && row.Movie.Person is not null).Select(row => (row.Movie.MediaId, row.Movie.Person!))], cancellationToken);
        // Kolejność taka jak tytułów. Samo nazwisko pomijamy, gdy jest osoba z numerem, bo dwie takie same pozycje tylko mylą.
        var named = rows.Where(row => row.IsPerson && row.Movie.Person is not null).Select(row => people[(row.Movie.MediaId, row.Movie.Person!)]).Distinct().ToArray();
        return (rows.Count > 0 ? rows[0].Total : 0, [.. rows.Select(row => row.Movie)],
            named.Where(person => person.PersonId is not null || !named.Any(other => other.PersonId is not null && string.Equals(other.Name, person.Name, StringComparison.OrdinalIgnoreCase))).Take(3));
    }

    /// <summary>
    /// Wynik tytułu w rankingu. Mała liczba głosów przyciąga ocenę do średniej źródła: przy liczbie głosów równej wadze źródła liczą się po połowie.
    /// Ocena bez podanej liczby głosów liczy się właśnie po połowie. W średniej z kilku źródeł brakująca ocena to średnia tego źródła,
    /// a tytuł musi mieć oceny co najmniej z połowy wybranych. Źródło bez żadnej oceny dla tego rodzaju się nie liczy.
    /// </summary>
    private static string Scores(MovieFilter filter, Func<object, string> add)
    {
        var sources = filter.By.Select(RatingSource.Of).ToArray();
        var (names, votes) = (add(filter.By), "coalesce(r.votes, r.weight)");
        var least = filter.MinVotes ?? (filter.Ranking && filter.By is ["community"] ? RatingSource.CommunityVotes : 0);
        return $"""
            rated AS MATERIALIZED (
                SELECT r.media_id, r.type, r.value, r.votes, w.weight::numeric AS weight, w.counted, r.source, avg(r.value) OVER (PARTITION BY r.type, r.source) AS mean
                -- OFFSET 0 trzyma kolejność złączeń. W innej baza szuka każdego tytułu osobno, a ocen są dziesiątki tysięcy.
                FROM (SELECT r.*, m.type FROM catalog.ratings_of({names}::text[]) r JOIN catalog.media m ON m.media_id = r.media_id AND m.hidden_at IS NULL OFFSET 0) r
                JOIN unnest({names}::text[], {add(sources.Select(source => source.Weight).ToArray())}::int[], {add(sources.Select(source => source.HasVotes).ToArray())}::boolean[]) AS w (source, weight, counted) ON w.source = r.source
            ), means AS (
                -- Złączenie tylko po rodzaju. Przy złączeniu także po źródle baza spodziewa się jednego wyniku i cała lista trwa kilkanaście razy dłużej.
                SELECT type, count(*) AS size, sum(mean) AS total FROM (SELECT DISTINCT type, source, mean FROM rated) x GROUP BY type
            ), scores AS MATERIALIZED (
                SELECT r.media_id, (sum(({votes} * r.value + r.weight * r.mean) / ({votes} + r.weight)) + min(s.total) - sum(r.mean)) / min(s.size) AS score, avg(r.value) AS plain, sum(r.votes) AS votes
                FROM rated r JOIN means s ON s.type = r.type GROUP BY r.media_id
                HAVING count(*) * 2 >= min(s.size) AND (coalesce(sum(r.votes), 0) >= {add(least)}::int OR bool_and(NOT r.counted))
            )
            """;
    }

    /// <summary>Oceny z wybranych źródeł, z których powstał wynik, we własnych skalach.</summary>
    public async Task<ILookup<Guid, object>> UsedAsync(Guid[] titles, string[] by, CancellationToken cancellationToken) => (await database.QueryAsync(
        "SELECT media_id, source, value, votes, origin FROM catalog.source_ratings WHERE media_id = ANY ($1) AND source = ANY ($2)",
        row => (Id: row.GetGuid(0), Source: RatingSource.Of(row.GetString(1)), Value: row.GetDecimal(2), Votes: row.Nullable<int?>(3), Origin: row.GetString(4)), cancellationToken, titles, by))
        .OrderBy(row => Array.IndexOf(RatingSource.All, row.Source)).ToLookup(row => row.Id, object (row) => new { source = row.Source.Name, value = row.Source.Native(row.Value), scale = row.Source.Scale, votes = row.Votes, origin = row.Origin });

    public async Task<bool> ExistsAsync(Guid mediaId, CancellationToken cancellationToken) => (await database.QueryAsync(
        "SELECT 1 FROM catalog.media WHERE media_id = $1 AND hidden_at IS NULL", row => true, cancellationToken, mediaId)).Count > 0;

    public async Task<Community?> CommunityAsync(Guid mediaId, CancellationToken cancellationToken) => (await database.QueryAsync(
        "SELECT value, votes FROM catalog.community_ratings WHERE media_id = $1", row => new Community(row.GetDecimal(0), row.GetInt32(1)), cancellationToken, mediaId)).FirstOrDefault();

    // "IS TRUE" każe bazie zebrać listę raz i sprawdzać ją jak słownik. Zwykłe IN baza zamienia na złączenie,
    // a przy tylu warunkach źle szacuje liczbę filmów i liczy je kilkadziesiąt razy dłużej.
    private static string In(string query) => $"((m.media_id IN ({query})) IS TRUE)";

    /// <summary>Tytuły, które ktokolwiek ma. Serial bez ani jednego odcinka się nie liczy.</summary>
    private const string Present = "SELECT c.media_id FROM availability.copies c WHERE c.removed_at IS NULL AND c.media_id IS NOT NULL AND c.type <> 'series'";

    private static string OriginOf(string origin) => origin == "gone" ? $"(NOT m.from_tmdb AND m.source_instance_id IS NOT NULL AND NOT {In(Present)})" : $"(m.added_by = '{origin}') IS TRUE";

    private static string IsHdr(string table) => $"coalesce({table}.video_range, 'SDR') NOT IN ('SDR', 'DOVIInvalid')";

}
