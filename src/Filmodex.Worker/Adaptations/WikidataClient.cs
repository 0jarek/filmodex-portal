using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Filmodex.Worker.Vod;

namespace Filmodex.Worker.Adaptations;

/// <summary>Numer tytułu z katalogu, o który pytamy.</summary>
/// <param name="Kind">tmdb, tv (serial w TMDB) albo imdb.</param>
public sealed record TitleNumber(string Kind, string Value);

/// <summary>Film albo serial z Wikidaty.</summary>
public sealed record WorkItem(string Wikidata, string Type, string? TitlePl, string? TitleEn, int? Year, int? Tmdb, string? Imdb, bool Original, bool Direct);

/// <param name="Kind">book, play, comic, film albo series. Null, gdy z tego nie robimy kolekcji.</param>
/// <param name="Own">Dzieło jako film albo serial. Null, gdy nim nie jest albo nie ma numeru.</param>
public sealed record Work(string Wikidata, string? Kind, string? TitlePl, string? TitleEn, string? AuthorPl, string? AuthorEn, int? Year, WorkItem? Own);

/// <summary>
/// Pyta Wikidatę o powiązania „na podstawie” (P144). Wysyła tylko numery tytułów i numery dzieł. Nie potrzebuje klucza.
/// Usługa prosi, żeby program się przedstawił, więc nazwa zawiera słowo „bot”. Nie ma w niej adresu ani danych właściciela.
/// </summary>
public sealed partial class WikidataClient : IDisposable
{
    /// <summary>Dłuższa odpowiedź jest ucięta i nie wolno jej uznać za pełną.</summary>
    public const int MaxRows = 5000;

    private readonly HttpClient _http;

    public WikidataClient(IConfiguration configuration)
    {
        _http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All })
        {
            BaseAddress = new Uri(configuration["Wikidata:QueryUrl"] ?? "https://query.wikidata.org/sparql"),
            // Usługa sama przerywa pytanie po 60 sekundach.
            Timeout = TimeSpan.FromSeconds(70),
            MaxResponseContentBufferSize = 16 * 1024 * 1024,
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Filmodex-bot/1.0");
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/sparql-results+json"));
    }

    /// <summary>
    /// Na podstawie czego są te tytuły, także przez inny film. Tytuł, na podstawie którego sam coś powstało, też jest dziełem.
    /// Null, gdy odpowiedź jest ucięta.
    /// </summary>
    public async Task<List<(TitleNumber Title, string Item, string Work)>?> BasesAsync(IReadOnlyCollection<TitleNumber> titles, SourceTurn turn, CancellationToken cancellationToken)
    {
        var numbers = string.Join(' ', titles.Where(IsSafe).Select(title => $"(wdt:{title.Kind switch { "tmdb" => "P4947", "tv" => "P4983", _ => "P345" }} \"{title.Kind}\" \"{title.Value}\")"));
        var rows = await AskAsync(
            $$"""
            SELECT DISTINCT ?kind ?number ?item ?work WHERE {
              VALUES (?p ?kind ?number) { {{numbers}} }
              ?item ?p ?number .
              { ?item wdt:P144+ ?work } UNION { ?made wdt:P144 ?item . BIND(?item AS ?work) }
            } LIMIT {{MaxRows + 1}}
            """, turn, cancellationToken);
        return rows.Count > MaxRows ? null
            : [.. rows.Select(row => (new TitleNumber(row("kind") ?? "", row("number") ?? ""), Entity(row("item")), Entity(row("work")))).Where(row => row is { Item3: not null, Item2: not null }).Select(row => (row.Item1, row.Item2!, row.Item3!))];
    }

    /// <summary>Co to za dzieła. Usuniętego albo połączonego z innym nie ma w wyniku.</summary>
    public async Task<List<Work>> DescribeAsync(IReadOnlyCollection<string> works, SourceTurn turn, CancellationToken cancellationToken)
    {
        // Fikcyjne światy, scenerie gier, gry, marki i franczyzy łączyłyby niezwiązane ze sobą tytuły. Wykluczenie wygrywa, także gdy to samo jest zapisane jako książka.
        // Żadna z tych klas nie jest w Wikidacie nadrzędna wobec książki, komiksu, sztuki, filmu ani serialu (sprawdzone 30.12.2026).
        // Mitologia i teksty religijne są za szerokie: kolekcja „na podstawie Biblii” nic by nie mówiła. Wydarzeń, osób i postaci nie ma na tej liście, więc też odpadają.
        var rows = await AskAsync(
            $$"""
            SELECT ?work {{Named}} {{Numbers}} (GROUP_CONCAT(DISTINCT ?kind; separator=" ") AS ?kinds)
              (GROUP_CONCAT(DISTINCT ?name1; separator="|") AS ?authorsPl) (GROUP_CONCAT(DISTINCT ?name2; separator="|") AS ?authorsEn) WHERE {
              VALUES ?work { {{Values(works)}} }
              {{Facts("?work")}}
              OPTIONAL {
                ?work wdt:P50 ?author .
                OPTIONAL { ?author rdfs:label ?a1 FILTER(LANG(?a1) = "pl") } OPTIONAL { ?author rdfs:label ?a2 FILTER(LANG(?a2) = "en") } OPTIONAL { ?author rdfs:label ?a3 FILTER(LANG(?a3) = "mul") }
                BIND(STR(COALESCE(?a1, ?a3, ?a2)) AS ?name1) BIND(STR(COALESCE(?a2, ?a3, ?a1)) AS ?name2)
              }
              OPTIONAL {
                VALUES (?class ?kind) { (wd:Q11424 "film") (wd:Q5398426 "series") (wd:Q1004 "comic") (wd:Q14406742 "comic") (wd:Q21198342 "comic") (wd:Q25379 "play") (wd:Q2743 "play")
                  (wd:Q7725634 "book") (wd:Q571 "book") (wd:Q277759 "book") (wd:Q9134 "wide") (wd:Q179461 "wide")
                  (wd:Q559618 "wide") (wd:Q4418079 "wide") (wd:Q71631512 "wide") (wd:Q196600 "wide") (wd:Q11410 "wide") (wd:Q7889 "wide") (wd:Q431289 "wide") }
                ?work wdt:P31/wdt:P279* ?class
              }
            } GROUP BY ?work
            """, turn, cancellationToken);
        List<Work> found = [];
        foreach (var row in rows)
        {
            // Samo istnienie wiersza nic nie znaczy: usunięte dzieło wraca bez żadnych danych.
            if (Entity(row("work")) is not { } id || Clean(row("pl")) is null && Clean(row("en")) is null && Clean(row("other")) is null) continue;
            var kinds = (row("kinds") ?? "").Split(' ');
            var kind = kinds.Contains("wide") ? null : new[] { "film", "series", "comic", "play", "book" }.FirstOrDefault(kinds.Contains);
            var own = kind is "film" or "series" ? Item(row, id, true, false, kind) : null;
            // Bez polskiej nazwy lepsza jest angielska niż oryginalna, na przykład chińska.
            found.Add(new Work(id, kind, Clean(row("pl")) ?? Clean(row("mul")) ?? Clean(row("en")) ?? Clean(row("title")), Clean(row("en")) ?? Clean(row("other")), Authors(row("authorsPl")), Authors(row("authorsEn")), Year(row("year")), own));
        }

        return found;
    }

    /// <summary>Wszystkie filmy i seriale na podstawie tych dzieł, także przez inny film. Null, gdy odpowiedź jest ucięta.</summary>
    public async Task<List<(string Work, WorkItem Item)>?> MadeFromAsync(IReadOnlyCollection<string> works, SourceTurn turn, CancellationToken cancellationToken)
    {
        var rows = await AskAsync(
            $$"""
            SELECT ?work ?item {{Named}} {{Numbers}} (GROUP_CONCAT(DISTINCT ?kind; separator=" ") AS ?kinds) (MAX(?near) AS ?direct) WHERE {
              { SELECT DISTINCT ?work ?item WHERE { VALUES ?work { {{Values(works)}} } ?item wdt:P144+ ?work . FILTER(?item != ?work) } }
              BIND(IF(EXISTS { ?item wdt:P144 ?work }, 1, 0) AS ?near)
              {{Facts("?item")}}
              FILTER(BOUND(?t1) || BOUND(?t2) || BOUND(?t3))
              OPTIONAL { VALUES (?class ?kind) { (wd:Q11424 "film") (wd:Q5398426 "series") (wd:Q21191270 "episode") (wd:Q185529 "adult") } ?item wdt:P31/wdt:P279* ?class }
            } GROUP BY ?work ?item LIMIT {{MaxRows + 1}}
            """, turn, cancellationToken);
        if (rows.Count > MaxRows) return null;
        List<(string, WorkItem)> found = [];
        foreach (var row in rows)
            if (Entity(row("work")) is { } work && Entity(row("item")) is { } id && Item(row, id, false, row("direct") == "1", null) is { } item) found.Add((work, item));
        return found;
    }

    private const string Named = "(SAMPLE(?l1) AS ?pl) (SAMPLE(?l2) AS ?en) (SAMPLE(?l3) AS ?mul) (SAMPLE(?l4) AS ?title) (MIN(YEAR(?date)) AS ?year)";
    private const string Numbers = """(GROUP_CONCAT(DISTINCT ?t1; separator=" ") AS ?tmdb) (GROUP_CONCAT(DISTINCT ?t2; separator=" ") AS ?tv) (GROUP_CONCAT(DISTINCT ?t3; separator=" ") AS ?imdb)""";

    private static string Facts(string of) => $$"""
        OPTIONAL { {{of}} rdfs:label ?l1 FILTER(LANG(?l1) = "pl") } OPTIONAL { {{of}} rdfs:label ?l2 FILTER(LANG(?l2) = "en") }
        OPTIONAL { {{of}} rdfs:label ?l3 FILTER(LANG(?l3) = "mul") } OPTIONAL { {{of}} wdt:P1476 ?l4 }
        OPTIONAL { {{of}} wdt:P577|wdt:P580 ?date }
        OPTIONAL { {{of}} wdt:P4947 ?t1 } OPTIONAL { {{of}} wdt:P4983 ?t2 } OPTIONAL { {{of}} wdt:P345 ?t3 }
        """;

    /// <summary>Null, gdy pozycja nie ma dobrego numeru, jest odcinkiem, filmem dla dorosłych albo ani filmem, ani serialem.</summary>
    private static WorkItem? Item(Func<string, string?> row, string id, bool original, bool direct, string? kind)
    {
        var kinds = (row("kinds") ?? "").Split(' ');
        if (kinds.Contains("adult")) return null;
        int? Tmdb(string name) => (row(name) ?? "").Split(' ').Where(value => TmdbPattern().IsMatch(value)).Select(value => (int?)int.Parse(value, CultureInfo.InvariantCulture)).FirstOrDefault();
        var (movie, series) = (Tmdb("tmdb"), Tmdb("tv"));
        var imdb = (row("imdb") ?? "").Split(' ').FirstOrDefault(value => ImdbPattern().IsMatch(value));
        var type = (movie, series) switch
        {
            (not null, null) => "movie",
            (null, not null) => "series",
            _ => (kind ?? "") == "series" || kinds.Contains("series") ? "series" : kinds.Contains("film") || movie is not null ? "movie" : null,
        };
        if (type is null || movie is null && series is null && (imdb is null || kinds.Contains("episode"))) return null;
        return new WorkItem(id, type, Clean(row("pl")), Clean(row("en")) ?? Clean(row("other")), Year(row("year")), type == "series" ? series : movie, imdb, original, direct);
    }

    private static bool IsSafe(TitleNumber title) => title.Kind == "imdb" ? ImdbPattern().IsMatch(title.Value) : title.Kind is "tmdb" or "tv" && TmdbPattern().IsMatch(title.Value);

    private static string Values(IEnumerable<string> works) => string.Join(' ', works.Where(work => EntityPattern().IsMatch(work)).Select(work => "wd:" + work));

    private static string? Entity(string? url) => url?.Split('/')[^1] is { } id && EntityPattern().IsMatch(id) ? id : null;

    private static int? Year(string? text) => int.TryParse(text, CultureInfo.InvariantCulture, out var year) && year is > -3000 and < 2200 ? year : null;

    private static string? Clean(string? text)
    {
        var clean = string.Concat((text ?? "").Where(character => !char.IsControl(character))).Trim();
        return clean.Length == 0 ? null : clean.Length <= 300 ? clean : clean[..(char.IsHighSurrogate(clean[299]) ? 299 : 300)];
    }

    private static string? Authors(string? text) => Clean(string.Join(", ", (text ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries).Take(3)));

    private async Task<List<Func<string, string?>>> AskAsync(string query, SourceTurn turn, CancellationToken cancellationToken)
    {
        var reply = await turn(async () =>
        {
            try
            {
                using var content = new FormUrlEncodedContent([new("query", query)]);
                using var response = await _http.PostAsync((Uri?)null, content, cancellationToken);
                switch (response.StatusCode)
                {
                    case HttpStatusCode.OK:
                        // Pytanie przerwane w połowie też wraca z kodem 200, ale z niepełnym JSON-em. Taka odpowiedź jest błędem, a nie krótszą listą.
                        using (var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken))) return document.RootElement.Clone();
                    case HttpStatusCode.Forbidden:
                        throw new SourceException(SourceException.AccountBlocked);
                    case HttpStatusCode.TooManyRequests:
                        var wait = response.Headers.RetryAfter?.Delta ?? response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow ?? TimeSpan.FromMinutes(5);
                        throw new SourceException(SourceException.RateLimited, TimeSpan.FromSeconds(Math.Clamp(wait.TotalSeconds, 60, 25 * 3600)));
                    default:
                        throw new SourceException(SourceException.Unavailable);
                }
            }
            catch (Exception exception) when (exception is HttpRequestException or JsonException or IOException || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                throw new SourceException(SourceException.Unavailable);
            }
        });
        if (reply is not { ValueKind: JsonValueKind.Object } root || !root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Object
            || !results.TryGetProperty("bindings", out var rows) || rows.ValueKind != JsonValueKind.Array) throw new SourceException(SourceException.Unavailable);
        return [.. rows.EnumerateArray().Select(Func<string, string?> (row) => name => name == "other" ? Text(row, "mul") ?? Text(row, "title") : Text(row, name))];
    }

    private static string? Text(JsonElement row, string name) => row.ValueKind == JsonValueKind.Object && row.TryGetProperty(name, out var cell) && cell.ValueKind == JsonValueKind.Object
        && cell.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;

    public void Dispose() => _http.Dispose();

    [GeneratedRegex(@"^Q[1-9][0-9]{0,11}\z")]
    private static partial Regex EntityPattern();

    [GeneratedRegex(@"^[1-9][0-9]{0,8}\z")]
    private static partial Regex TmdbPattern();

    [GeneratedRegex(@"^tt[0-9]{7,10}\z")]
    private static partial Regex ImdbPattern();
}
