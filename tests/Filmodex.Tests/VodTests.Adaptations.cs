using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Filmodex.Data;
using Filmodex.Worker.Adaptations;
using Microsoft.AspNetCore.Http;

namespace Filmodex.Tests;

/// <summary>Kolekcje „na podstawie tego samego” na atrapie Wikidaty.</summary>
public sealed partial class VodTests
{
    /// <summary>Element w atrapie. Tmdb, Tv i Imdb mogą mieć kilka wartości po spacji. Z Original nie ma polskiej nazwy, tylko angielską i oryginalną.</summary>
    private sealed record Thing(string Name, string Kinds = "film", string[]? BasedOn = null, string? Tmdb = null, string? Tv = null, string? Imdb = null, int? Year = null, string? Author = null, string? Original = null);

    private readonly ConcurrentDictionary<string, Thing> _things = [];
    private readonly ConcurrentQueue<string> _questions = new();
    private Func<string, (int Status, string Body)?>? _wikidataFails;
    private WikidataProcessor _wikidata = null!;

    private async Task WikidataAsync(HttpContext context)
    {
        Assert.Equal("POST", context.Request.Method);
        // Nic poza pytaniem: bez klucza, ciasteczek i danych właściciela.
        Assert.Equal(["Accept", "Accept-Encoding", "Content-Length", "Content-Type", "Host", "User-Agent"], context.Request.Headers.Keys.Order());
        Assert.Equal("Filmodex-bot/1.0", context.Request.Headers.UserAgent);
        var query = (await context.Request.ReadFormAsync(Cancel))["query"].Single()!;
        _questions.Enqueue(query);
        var (status, body) = _wikidataFails?.Invoke(query) ?? (200, Reply(query));
        context.Response.StatusCode = status;
        if (status == 429) context.Response.Headers.RetryAfter = "600";
        await context.Response.WriteAsync(body, Cancel);
    }

    private IEnumerable<string> Bases(string id)
    {
        HashSet<string> found = [];
        Queue<string> next = new([id]);
        while (next.TryDequeue(out var one))
            foreach (var work in _things.GetValueOrDefault(one)?.BasedOn ?? [])
                if (found.Add(work)) next.Enqueue(work);
        return found;
    }

    private string Reply(string query)
    {
        static object Row(params (string Name, string? Value)[] cells) => cells.Where(cell => cell.Value is not null).ToDictionary(cell => cell.Name, cell => (object)new { type = "literal", value = cell.Value });
        static string Url(string id) => "http://www.wikidata.org/entity/" + id;
        static bool Has(string? list, string value) => (list ?? "").Split(' ').Contains(value);
        string[] works = [.. Regex.Match(query, @"VALUES \?work \{(.*?)\}").Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(work => work[3..])];
        IEnumerable<object> rows;
        if (query.Contains("?number", StringComparison.Ordinal))
            rows = from match in Regex.Matches(query, "\\(wdt:P[0-9]+ \"([a-z]+)\" \"([a-z0-9]+)\"\\)")
                   let kind = match.Groups[1].Value let number = match.Groups[2].Value
                   from thing in _things
                   where Has(kind switch { "tmdb" => thing.Value.Tmdb, "tv" => thing.Value.Tv, _ => thing.Value.Imdb }, number)
                   from work in Bases(thing.Key).Concat(_things.Values.Any(other => other.BasedOn?.Contains(thing.Key) == true) ? [thing.Key] : []).Distinct()
                   select Row(("kind", kind), ("number", number), ("item", Url(thing.Key)), ("work", Url(work)));
        else if (query.Contains("?authorsPl", StringComparison.Ordinal))
            // Usunięty element też wraca, tylko bez danych.
            rows = works.Select(id => _things.GetValueOrDefault(id) is { } thing ? Described(id, thing, ("authorsPl", thing.Author), ("authorsEn", thing.Author)) : Row(("work", Url(id)), ("kinds", "")));
        else
            rows = from work in works
                   from thing in _things
                   where thing.Key != work && Bases(thing.Key).Contains(work) && (thing.Value.Tmdb ?? thing.Value.Tv ?? thing.Value.Imdb) is not null
                   select Described(work, thing.Value, ("item", Url(thing.Key)), ("direct", thing.Value.BasedOn!.Contains(work) ? "1" : "0"));
        return JsonSerializer.Serialize(new { head = new { }, results = new { bindings = rows } });

        static object Described(string work, Thing thing, params (string, string?)[] more) => Row([("work", Url(work)), ("pl", thing.Original is null ? thing.Name : null), ("title", thing.Original), ("en", thing.Name + " (en)"), ("year", thing.Year?.ToString()),
            ("tmdb", thing.Tmdb ?? ""), ("tv", thing.Tv ?? ""), ("imdb", thing.Imdb ?? ""), ("kinds", thing.Kinds), .. more]);
    }

    private Task<Reply> SaveWikidataAsync(bool enabled = true) => _admin.SendAsync(HttpMethod.Put, "/api/admin/wikidata", new { enabled });

    private async Task DrainWikidataAsync()
    {
        while (await _wikidata.ProcessNextAsync(Cancel))
        {
        }
    }

    private async Task AskWikidataAsync()
    {
        Assert.Equal(204, (await SaveWikidataAsync()).Status);
        await DrainWikidataAsync();
    }

    private Task AgainAsync() => _database.RunAsync(DbRole.Catalog, "UPDATE catalog.works SET next_check_at = now() WHERE wikidata IS NOT NULL; UPDATE catalog.wikidata_checks SET next_check_at = now()");
    private static async Task<JsonElement[]> WorksAsync(Browser browser) => Items((await browser.GetAsync("/api/works?lang=pl")).Body, "works");
    private static async Task<JsonElement> WorkAsync(Browser browser, string title) => (await browser.GetAsync($"/api/works/{(await WorksAsync(browser)).Single(work => work.GetProperty("title").GetString() == title).GetProperty("workId")}?lang=pl")).Body;
    private static string[] Parts(JsonElement work) => [.. Items(work, "parts").Select(part => $"{part.GetProperty("title")} {part.GetProperty("year")} {part.GetProperty("state")}{(part.GetProperty("original").GetBoolean() ? " oryginał" : "")}")];

    [Fact]
    public async Task Wikidata_jest_wylaczona_a_po_wlaczeniu_kolekcja_ma_filmy_seriale_i_brakujace()
    {
        _things["Q10"] = new("Opowieść wigilijna", "book", Year: 1843, Author: "Charles Dickens");
        _things["Q11"] = new("Scrooge", BasedOn: ["Q10"], Tmdb: "1", Year: 1951);
        _things["Q12"] = new("Wigilijny serial", "series", ["Q10"], Tv: "7", Year: 2019);
        _things["Q13"] = new("Duchy na wesoło", BasedOn: ["Q10"], Tmdb: "3", Year: 1988);
        _things["Q14"] = new("Tylko z IMDb", BasedOn: ["Q10"], Imdb: "tt0000014", Year: 1935);
        _things["Q15"] = new("Odcinek", "episode", ["Q10"], Imdb: "tt0000015");
        _things["Q16"] = new("Dla dorosłych", "film adult", ["Q10"], Tmdb: "16");
        _things["Q17"] = new("Zły numer", BasedOn: ["Q10"], Tmdb: "tt5", Imdb: "nm0000017");
        _things["Q18"] = new("Bez numeru", BasedOn: ["Q10"]);
        // Dwa różne tytuły z katalogu pod jednym elementem: któryś numer jest zły, więc nie wierzymy żadnemu.
        _things["Q19"] = new("Pomyłka", BasedOn: ["Q10"], Tmdb: "50", Imdb: "tt0000051", Year: 2000);
        _things["Q20"] = new("Nieznany autor ma jedną adaptację", "book");
        _things["Q21"] = new("Jedyna", BasedOn: ["Q20"], Tmdb: "50");
        _things["Q30"] = new("Biblia", "book wide");
        _things["Q31"] = new("Z Biblii", BasedOn: ["Q30"], Tmdb: "1");
        _things["Q32"] = new("Z Biblii 2", BasedOn: ["Q30"], Tmdb: "3");
        await ImportAsync(_syncer.Movie("a", "Scrooge z serwera", tmdb: "1", year: 1951), _syncer.Movie("b", "Wesołe duchy", tmdb: "3", year: 1988), _syncer.Movie("c", "Pięćdziesiąt", tmdb: "50"), _syncer.Movie("d", "Inny", "tt0000051"), _syncer.Movie("e", "Bez numeru"));

        await DrainWikidataAsync();
        Assert.Empty(_questions);
        Assert.False((await _admin.GetAsync("/api/admin/integrations")).Body.GetProperty("traffic").GetProperty("wikidata").GetBoolean());
        var (viewer, _) = await ViewerAsync(_syncer);
        Assert.Equal(403, (await viewer.SendAsync(HttpMethod.Put, "/api/admin/wikidata", new { enabled = true })).Status);
        Assert.Equal(403, (await viewer.GetAsync("/api/admin/wikidata")).Status);

        await AskWikidataAsync();
        Assert.True((await _admin.GetAsync("/api/admin/integrations")).Body.GetProperty("traffic").GetProperty("wikidata").GetBoolean());
        // Jedno pytanie o wszystkie tytuły, jedno o opis dzieł i jedno o ich listy.
        Assert.Equal(3, _questions.Count);
        var work = Assert.Single(await WorksAsync(viewer));
        Assert.Equal("Opowieść wigilijna Charles Dickens book 4 2", $"{work.GetProperty("title")} {work.GetProperty("author")} {work.GetProperty("kind")} {work.GetProperty("total")} {work.GetProperty("owned")}");
        var whole = await WorkAsync(viewer, "Opowieść wigilijna");
        // Od najnowszego, filmy i seriale razem.
        Assert.Equal(["Wigilijny serial 2019 missing", "Wesołe duchy 1988 here", "Scrooge z serwera 1951 here", "Tylko z IMDb 1935 missing"], Parts(whole));
        Assert.Equal(["https://www.themoviedb.org/tv/7", null, null, "https://www.imdb.com/title/tt0000014/"], Items(whole, "parts").Select(part => part.GetProperty("link").GetString()));
        // Kto nie ma dostępu do serwera, nie dowie się, że film na nim jest.
        var (stranger, _) = await ViewerAsync();
        Assert.All(Items(await WorkAsync(stranger, "Opowieść wigilijna"), "parts"), part => Assert.NotEqual("here", part.GetProperty("state").GetString()));

        // Strona tytułu: pozostałe, bez niego samego.
        var row = Assert.Single(Items((await viewer.GetAsync($"/api/movies/{await MediaAsync("a")}/adaptations?lang=pl")).Body, "works"));
        Assert.Equal(["Wesołe duchy 1988 here", "Wigilijny serial 2019 missing", "Tylko z IMDb 1935 missing"], Parts(row));
        Assert.Empty(Items((await viewer.GetAsync($"/api/movies/{await MediaAsync("c")}/adaptations")).Body, "works"));

        // Wyszukiwanie: autor i tytuł w odmianie.
        foreach (var (phrase, count) in new[] { ("adaptacje Dickensa", 2), ("na podstawie Opowieści wigilijnej", 2), ("adaptacje Tolkiena", 0) })
        {
            var filters = (await viewer.GetAsync("/api/movies/phrase?q=" + Uri.EscapeDataString(phrase))).Body.GetProperty("filters");
            Assert.Equal(count, (await viewer.GetAsync($"/api/movies?type=all&basedOn={Uri.EscapeDataString(filters.GetProperty("basedOn")[0].GetString()!)}")).Body.GetProperty("total").GetInt32());
        }

        // Ukryty w katalogu znika także tutaj, a nie wraca jako „brak”.
        await _database.RunAsync(DbRole.Catalog, "UPDATE catalog.media SET hidden_at = now() WHERE media_id = (SELECT media_id FROM catalog.external_ids WHERE value = '1' AND provider = 'tmdb')");
        Assert.DoesNotContain(Parts(await WorkAsync(viewer, "Opowieść wigilijna")), part => part.Contains("Scrooge", StringComparison.Ordinal));
        await _database.RunAsync(DbRole.Catalog, "UPDATE catalog.media SET hidden_at = NULL");

        // Wyłączenie zatrzymuje pytania, a to, co już jest, zostaje.
        Assert.Equal(204, (await SaveWikidataAsync(false)).Status);
        await AgainAsync();
        _questions.Clear();
        await DrainWikidataAsync();
        Assert.Empty(_questions);
        Assert.Single(await WorksAsync(viewer));
        var audit = (await _admin.GetAsync("/api/admin/audit")).Body.ToString();
        Assert.Contains("wikidata_settings_changed", audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dzielo_bez_polskiej_nazwy_ma_angielska_a_nie_oryginalna()
    {
        _things["Q70"] = new("Remembrance", "book", Original: "地球往事");
        _things["Q71"] = new("Jeden", BasedOn: ["Q70"], Tmdb: "71", Year: 2023);
        _things["Q72"] = new("Drugi", BasedOn: ["Q70"], Tmdb: "72", Year: 2024);
        await ImportAsync(_syncer.Movie("a", "Jeden", tmdb: "71", year: 2023));
        await AskWikidataAsync();
        Assert.Equal("Remembrance (en)", Assert.Single(await WorksAsync(_admin)).GetProperty("title").GetString());
    }

    [Fact]
    public async Task Wersje_filmu_dzialaja_w_obie_strony_a_petla_i_dwa_zrodla_nie_robia_powtorek()
    {
        // W katalogu jest tylko nowa wersja, tylko pierwowzór albo obie.
        _things["Q40"] = new("Funny Games", Tmdb: "10234", Year: 1997);
        _things["Q41"] = new("Funny Games U.S.", BasedOn: ["Q40"], Tmdb: "8461", Year: 2007);
        _things["Q42"] = new("Pierwowzór", Tmdb: "42", Year: 1960);
        _things["Q43"] = new("Nowa wersja", BasedOn: ["Q42"], Tmdb: "43", Year: 2010);
        // Książka, film na jej podstawie i film na podstawie tamtego filmu: wszystko w jednej kolekcji książki.
        _things["Q50"] = new("Drakula", "book", Author: "Bram Stoker", Year: 1897);
        _things["Q51"] = new("Nosferatu", BasedOn: ["Q50"], Tmdb: "51", Year: 1922);
        _things["Q52"] = new("Nosferatu wampir", BasedOn: ["Q51"], Tmdb: "52", Year: 1979);
        // Film z dwóch źródeł należy do obu.
        _things["Q53"] = new("Drakula i Carmilla", BasedOn: ["Q50", "Q54"], Tmdb: "53", Year: 1970);
        _things["Q54"] = new("Carmilla", "book", Author: "Sheridan Le Fanu", Year: 1872);
        _things["Q55"] = new("Wampirze kochanki", BasedOn: ["Q54"], Tmdb: "55", Year: 1971);
        // Pętla: dwa filmy, każdy „na podstawie” drugiego.
        _things["Q60"] = new("Pętla A", BasedOn: ["Q61"], Tmdb: "60", Year: 2001);
        _things["Q61"] = new("Pętla B", BasedOn: ["Q60"], Tmdb: "61", Year: 2002);
        await ImportAsync(_syncer.Movie("us", "Funny Games U.S.", tmdb: "8461", year: 2007), _syncer.Movie("old", "Pierwowzór", tmdb: "42", year: 1960), _syncer.Movie("n", "Nosferatu", tmdb: "51", year: 1922),
            _syncer.Movie("dc", "Drakula i Carmilla", tmdb: "53", year: 1970), _syncer.Movie("p", "Pętla A", tmdb: "60", year: 2001));
        await AskWikidataAsync();
        var (viewer, _) = await ViewerAsync(_syncer);

        Assert.Equal(["Carmilla book", "Drakula book", "Funny Games film", "Pierwowzór film", "Pętla A film"], (await WorksAsync(_admin)).Select(work => $"{work.GetProperty("title")} {work.GetProperty("kind")}").Order(StringComparer.Ordinal));
        Assert.Equal(["Funny Games U.S. 2007 here", "Funny Games 1997 missing oryginał"], Parts(await WorkAsync(viewer, "Funny Games")));
        Assert.Equal(["Nowa wersja 2010 missing", "Pierwowzór 1960 here oryginał"], Parts(await WorkAsync(viewer, "Pierwowzór")));
        Assert.Equal(["Nosferatu wampir 1979 missing", "Drakula i Carmilla 1970 here", "Nosferatu 1922 here"], Parts(await WorkAsync(viewer, "Drakula")));
        Assert.Equal(["Pętla B 2002 missing", "Pętla A 2001 here oryginał"], Parts(await WorkAsync(viewer, "Pętla A")));
        Assert.Equal(["Carmilla", "Drakula"], Items((await _admin.GetAsync($"/api/movies/{await MediaAsync("dc")}/adaptations?lang=pl")).Body, "works").Select(work => work.GetProperty("title").GetString()!));
        var original = Assert.Single(Items((await _admin.GetAsync($"/api/movies/{await MediaAsync("old")}/adaptations?lang=pl")).Body, "works"));
        Assert.True(original.GetProperty("isOriginal").GetBoolean());

        // Usunięte w Wikidacie znika po następnym sprawdzeniu, a tytuł usuniętego dzieła jest pytany od nowa.
        _things.Remove("Q55", out _);
        _things.Remove("Q40", out _);
        _things["Q41"] = _things["Q41"] with { BasedOn = null };
        await AgainAsync();
        await DrainWikidataAsync();
        Assert.Equal(["Drakula", "Pierwowzór", "Pętla A"], (await WorksAsync(_admin)).Select(work => work.GetProperty("title").GetString()!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Dlugie_listy_przerwy_i_bledy_wikidaty_nie_daja_niepelnej_kolekcji()
    {
        _things["Q70"] = new("Dzieło z wieloma wersjami", "book");
        foreach (var number in Enumerable.Range(1, 89)) _things[$"Q{7000 + number}"] = new($"Wersja {number}", BasedOn: ["Q70"], Tmdb: $"{7000 + number}", Year: 1900 + number);
        _things["Q80"] = new("Dzieło bez końca", "book");
        foreach (var number in Enumerable.Range(1, WikidataProcessor.MaxTitles + 1)) _things[$"Q{80000 + number}"] = new($"Część {number}", BasedOn: ["Q80"], Tmdb: $"{80000 + number}");
        await ImportAsync(_syncer.Movie("a", "Wersja 1", tmdb: "7001"), _syncer.Movie("b", "Część 1", tmdb: "80001"));

        // 429: nie pytamy, dopóki usługa na to nie pozwoli, także po restarcie i po wyłączeniu i włączeniu.
        _wikidataFails = _ => (429, "");
        await AskWikidataAsync();
        Assert.Single(_questions);
        _wikidataFails = null;
        NewWorker(TimeSpan.Zero);
        await SaveWikidataAsync(false);
        await AskWikidataAsync();
        Assert.Single(_questions);
        var state = (await _admin.GetAsync("/api/admin/wikidata")).Body;
        Assert.Equal("rate_limited", state.GetProperty("error").GetString());
        Assert.InRange(state.GetProperty("pausedUntil").GetDateTime(), DateTime.UtcNow.AddMinutes(8), DateTime.UtcNow.AddMinutes(11));
        Task ResumeAsync() => _database.RunAsync(DbRole.Catalog, "UPDATE catalog.wikidata_settings SET paused_until = NULL");
        await ResumeAsync();

        // Odpowiedź przerwana w połowie to błąd, a nie krótka lista.
        _wikidataFails = query => query.Contains("?near", StringComparison.Ordinal) ? (200, Reply(query)[..^40]) : null;
        await DrainWikidataAsync();
        Assert.Empty(await WorksAsync(_admin));
        Assert.Equal("unavailable", (await _admin.GetAsync("/api/admin/wikidata")).Body.GetProperty("error").GetString());

        // Potem dzieła idą pojedynczo.
        _wikidataFails = null;
        await ResumeAsync();
        _questions.Clear();
        await DrainWikidataAsync();
        Assert.All(_questions.Where(query => query.Contains("?near", StringComparison.Ordinal)), query => Assert.Single(Regex.Matches(query, "wd:Q[78]0 ")));
        var work = Assert.Single(await WorksAsync(_admin));
        Assert.Equal(89, work.GetProperty("total").GetInt32());
        Assert.Equal(89, Items(await WorkAsync(_admin, "Dzieło z wieloma wersjami"), "parts").Length);
        // Za długa lista jest odnotowana, ale jej nie pokazujemy.
        Assert.Equal(1L, await _database.RunAsync(DbRole.Catalog, "SELECT count(*) FROM catalog.works WHERE cut AND NOT shown"));

        // Następne sprawdzenie po około 60 dniach.
        _questions.Clear();
        await DrainWikidataAsync();
        Assert.Empty(_questions);
        Assert.Equal(true, await _database.RunAsync(DbRole.Catalog, "SELECT bool_and(next_check_at BETWEEN now() + interval '54 days' AND now() + interval '66 days') FROM catalog.works"));

        // Odmowa dostępu zatrzymuje wszystko, aż administrator włączy źródło od nowa.
        await AgainAsync();
        _wikidataFails = _ => (403, "");
        await DrainWikidataAsync();
        await DrainWikidataAsync();
        Assert.Single(_questions);
        Assert.Equal("account_blocked", (await _admin.GetAsync("/api/admin/wikidata")).Body.GetProperty("error").GetString());
        Assert.Single(await WorksAsync(_admin));
        _wikidataFails = null;
        await AskWikidataAsync();
        Assert.True(_questions.Count > 1);
        Assert.DoesNotContain(_logs, line => line.Contains("7001", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Zmiany_moderatora_wygrywaja_ze_zrodlem_i_da_sie_je_cofnac()
    {
        _things["Q10"] = new("Opowieść wigilijna", "book", Author: "Charles Dickens");
        _things["Q11"] = new("Pierwsza", BasedOn: ["Q10"], Tmdb: "1", Year: 2001);
        _things["Q12"] = new("Druga", BasedOn: ["Q10"], Tmdb: "2", Year: 2002);
        _things["Q13"] = new("Trzecia", BasedOn: ["Q10"], Tmdb: "3", Year: 2003);
        _things["Q20"] = new("Kolęda prozą", "book", Author: "Dickens");
        _things["Q24"] = new("Czwarta", BasedOn: ["Q20"], Tmdb: "4", Year: 2004);
        _things["Q25"] = new("Piąta", BasedOn: ["Q20"], Tmdb: "5", Year: 2005);
        await ImportAsync([.. Enumerable.Range(1, 7).Select(number => _syncer.Movie($"f{number}", $"Film {number}", tmdb: $"{number}", year: 2000 + number))]);
        await AskWikidataAsync();
        var (viewer, moderatorId) = await ViewerAsync(_syncer);
        Assert.Equal(403, (await viewer.GetAsync("/api/admin/works")).Status);
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{moderatorId}/roles", new { isMainAdmin = false, isModerator = true, instances = Array.Empty<Guid>() })).Status);
        var ids = (await WorksAsync(_admin)).ToDictionary(work => work.GetProperty("title").GetString()!, work => work.GetProperty("workId").GetInt32());
        var (carol, prose) = (ids["Opowieść wigilijna"], ids["Kolęda prozą"]);
        string Path(int work, string rest = "") => $"/api/admin/works/{work}{rest}";
        async Task<string> YearsAsync(int work) => (await viewer.GetAsync($"/api/works/{work}")) is { Status: 200 } reply ? string.Join(' ', Items(reply.Body, "parts").Select(part => part.GetProperty("year").GetInt32() - 2000)) : "";
        async Task<string> LastAsync() => Items((await viewer.GetAsync("/api/admin/history")).Body, "entries").First(entry => entry.GetProperty("canUndo").GetBoolean()).GetProperty("historyId").GetString()!;
        async Task<int> UndoAsync(string entry) => (await viewer.PostAsync($"/api/admin/history/{entry}/undo", new { })).Status;

        // Dodanie, ukrycie i własna nazwa.
        Assert.Equal(204, (await viewer.PostAsync(Path(carol, "/titles"), new { mediaId = await MediaAsync("f6"), shown = true })).Status);
        var item = Items((await viewer.GetAsync(Path(carol))).Body, "titles").Single(title => title.GetProperty("title").GetString() == "Film 2").GetProperty("itemId").GetInt32();
        Assert.Equal(204, (await viewer.PostAsync(Path(carol, "/titles"), new { itemId = item, shown = false })).Status);
        Assert.Equal("6 3 1", await YearsAsync(carol));
        Assert.Equal(204, (await viewer.SendAsync(HttpMethod.Put, Path(carol), new { titlePl = "Kolęda", author = "Karol Dickens" })).Status);
        // Źródło niczego z tego nie rusza, a nowy tytuł z niego dochodzi.
        _things["Q17"] = new("Siódma", BasedOn: ["Q10"], Tmdb: "7", Year: 2007);
        await AgainAsync();
        await DrainWikidataAsync();
        Assert.Equal("7 6 3 1", await YearsAsync(carol));
        var named = (await viewer.GetAsync($"/api/works/{carol}?lang=pl")).Body;
        Assert.Equal("Kolęda Karol Dickens", $"{named.GetProperty("title")} {named.GetProperty("author")}");

        // Połączenie i rozłączenie. Ukryte zostaje ukryte.
        var renamed = await LastAsync();
        Assert.Equal(204, (await viewer.PostAsync(Path(carol, "/join"), new { workId = prose })).Status);
        Assert.Equal("7 6 5 4 3 1", await YearsAsync(carol));
        Assert.Equal("", await YearsAsync(prose));
        Assert.Equal(404, (await viewer.PostAsync(Path(prose, "/join"), new { workId = carol })).Status);
        Assert.Equal(404, (await viewer.PostAsync(Path(carol, "/join"), new { workId = carol })).Status);
        await AgainAsync();
        await DrainWikidataAsync();
        Assert.Equal("7 6 5 4 3 1", await YearsAsync(carol));
        var joined = await LastAsync();
        Assert.Equal(204, await UndoAsync(joined));
        Assert.Equal(409, await UndoAsync(joined));
        Assert.Equal(("7 6 3 1", "5 4"), (await YearsAsync(carol), await YearsAsync(prose)));
        Assert.Equal(204, await UndoAsync(renamed));
        Assert.Equal("Opowieść wigilijna", (await viewer.GetAsync($"/api/works/{carol}?lang=pl")).Body.GetProperty("title").GetString());

        // Wydzielenie części do nowej kolekcji i jego cofnięcie.
        int[] some = [.. Items((await viewer.GetAsync(Path(carol))).Body, "titles").Where(title => title.GetProperty("title").GetString() is "Film 1" or "Film 6").Select(title => title.GetProperty("itemId").GetInt32())];
        var split = (await viewer.PostAsync("/api/admin/works", new { titlePl = "Osobna", kind = "comic", from = carol, items = some })).Body.GetProperty("workId").GetInt32();
        Assert.Equal(("7 3", "6 1"), (await YearsAsync(carol), await YearsAsync(split)));
        Assert.Equal(204, await UndoAsync(await LastAsync()));
        Assert.Equal(("7 6 3 1", ""), (await YearsAsync(carol), await YearsAsync(split)));

        // Ukrycie całej kolekcji i cofnięcie.
        Assert.Equal(204, (await viewer.SendAsync(HttpMethod.Put, Path(prose), new { hidden = true })).Status);
        Assert.Equal("", await YearsAsync(prose));
        Assert.Equal(204, await UndoAsync(await LastAsync()));
        Assert.Equal("5 4", await YearsAsync(prose));
        // Własna kolekcja bez Wikidaty.
        Guid[] own = [await MediaAsync("f6"), await MediaAsync("f7")];
        var made = (await viewer.PostAsync("/api/admin/works", new { titlePl = "Własna", author = "Ktoś", titles = own })).Body.GetProperty("workId").GetInt32();
        Assert.Equal("7 6", await YearsAsync(made));
        foreach (var wrong in new object[] { new { titlePl = " " }, new { titlePl = "X", kind = "gra" }, new { titlePl = new string('x', 301) }, new { titlePl = "X", items = some } })
            Assert.Equal(422, (await viewer.PostAsync("/api/admin/works", wrong)).Status);
        Assert.Equal(404, (await viewer.PostAsync(Path(999999, "/titles"), new { itemId = item, shown = false })).Status);
    }

    [Fact]
    public async Task Sledzenie_tytulu_spoza_katalogu_dodaje_go_dopiero_wtedy()
    {
        _things["Q10"] = new("Opowieść wigilijna", "book");
        _things["Q11"] = new("Mam", BasedOn: ["Q10"], Tmdb: "1", Year: 2001);
        _things["Q12"] = new("Brakuje", BasedOn: ["Q10"], Tmdb: "2", Imdb: "tt0000002", Year: 2002);
        _things["Q13"] = new("Sam IMDb", BasedOn: ["Q10"], Imdb: "tt0000003", Year: 2003);
        await ImportAsync(_syncer.Movie("a", "Mam", tmdb: "1", year: 2001));
        // Po wyłączeniu Wikidaty kolekcja zostaje, ale brakujących tytułów portal już sam nie dodaje.
        await AskWikidataAsync();
        await SaveWikidataAsync(false);
        await EnableAsync();
        await DrainAsync();
        _requests.Clear();
        var (viewer, _) = await ViewerAsync(_syncer);
        var parts = Items(await WorkAsync(viewer, "Opowieść wigilijna"), "parts");
        await DrainAsync();
        // Samo pokazanie brakujących niczego nie dodaje i nie pyta TMDB.
        Assert.Empty(_requests);
        Assert.Equal(1L, await _database.RunAsync(DbRole.Catalog, "SELECT count(*) FROM catalog.media"));
        Assert.Equal(["False", "True", "False"], parts.Select(part => part.GetProperty("canTrack").GetBoolean().ToString()));

        int Item(int place) => parts[place].GetProperty("itemId").GetInt32();
        Assert.Equal(404, (await viewer.SendAsync(HttpMethod.Put, "/api/tracking", new { workItem = Item(0) })).Status);
        Assert.Equal(422, (await viewer.SendAsync(HttpMethod.Put, "/api/tracking", new { workItem = Item(1), kinds = new[] { "zle" } })).Status);
        Assert.Equal(1L, await _database.RunAsync(DbRole.Catalog, "SELECT count(*) FROM catalog.media"));
        Assert.Equal(204, (await viewer.SendAsync(HttpMethod.Put, "/api/tracking", new { workItem = Item(1) })).Status);
        Assert.Equal("request 2", await _database.RunAsync(DbRole.Catalog, "SELECT added_by || ' ' || (SELECT value FROM catalog.external_ids e WHERE e.media_id = m.media_id AND provider = 'tmdb') FROM catalog.media m WHERE from_tmdb"));
        Assert.Single(Items((await viewer.GetAsync("/api/tracking?lang=pl")).Body, "tracks"));
        // Drugi raz to ten sam tytuł.
        Assert.Equal(204, (await viewer.SendAsync(HttpMethod.Put, "/api/tracking", new { workItem = Item(1) })).Status);
        Assert.Equal(2L, await _database.RunAsync(DbRole.Catalog, "SELECT count(*) FROM catalog.media"));
        Assert.Equal("catalog", Items(await WorkAsync(viewer, "Opowieść wigilijna"), "parts")[1].GetProperty("state").GetString());
    }

    [Fact]
    public async Task Dzielo_wciaga_wszystkie_tytuly_a_dodane_nie_otwieraja_nastepnych()
    {
        _things["Q10"] = new("Książka", "book");
        _things["Q11"] = new("Pierwszy", BasedOn: ["Q10"], Tmdb: "1", Year: 2001);
        _things["Q12"] = new("Drugi", BasedOn: ["Q10", "Q20"], Tmdb: "2", Year: 2002);
        _things["Q13"] = new("Serial", "series", ["Q10"], Tv: "3", Year: 2003);
        _things["Q14"] = new("Tylko z IMDb", BasedOn: ["Q10"], Imdb: "tt0000014", Year: 2004);
        _things["Q15"] = new("Nieznany w TMDB", BasedOn: ["Q10"], Tmdb: "404", Year: 2005);
        // Drugie dzieło otworzyłby dopiero tytuł dodany jako powiązany.
        _things["Q20"] = new("Inna książka", "book");
        _things["Q21"] = new("Z innej książki", BasedOn: ["Q20"], Tmdb: "21", Year: 2006);
        _answers["/3/movie/1"] = (200, Full(1, "Pierwszy", "First", "2001-01-01"));
        _answers["/3/movie/2"] = (200, Full(2, "Drugi", "Second", "2002-01-01", poster: "/dwa.jpg", collection: 7));
        _answers["/3/tv/3"] = (200, """{"id":3,"name":"Serial","original_name":"Series","first_air_date":"2003-01-01","watch/providers":{"results":{}}}""");
        _images["dwa.jpg"] = (200, Image(342, 513));
        AnswerCollection(7, (2, "Drugi", "2002-01-01"), (70, "Część siódma", "2007-01-01"));
        await ImportSeenAsync(_syncer.Movie("a", "Pierwszy", tmdb: "1", year: 2001));
        await EnableAsync();
        await DrainAsync();
        await AskWikidataAsync();
        // Na stronie dzieła nazwy są od razu, w katalogu dopiero po odpowiedzi TMDB.
        Assert.Equal("Pierwszy", await NamesAsync(_admin));
        Assert.Equal(["Nieznany w TMDB 2005 missing", "Tylko z IMDb 2004 missing", "Serial 2003 missing", "Drugi 2002 missing", "Pierwszy 2001 here"], Parts(await WorkAsync(_admin, "Książka")));
        Assert.Equal(3L, await SqlAsync("SELECT count(*) FROM catalog.media WHERE incomplete"));
        await DrainAsync();
        await DrainDetailsAsync();
        await DrainWikidataAsync();
        await TidyAsync();
        // Polskiego tytułu serialu TMDB nie zna, więc widać oryginalny.
        Assert.Equal("Drugi, Pierwszy, Series", await NamesAsync(_admin));
        Assert.Equal("/t/p/w342/dwa.jpg", Assert.Single(_imageRequests));
        Assert.Equal(["Nieznany w TMDB 2005 missing", "Tylko z IMDb 2004 missing", "Series 2003 catalog", "Drugi 2002 catalog", "Pierwszy 2001 here"], Parts(await WorkAsync(_admin, "Książka")));
        Assert.Equal("Książka", Assert.Single(await WorksAsync(_admin)).GetProperty("title").GetString());
        Assert.Equal((0L, 1L), (await SqlAsync("SELECT count(*) FROM catalog.film_collections"), await SqlAsync("SELECT count(*) FROM catalog.wikidata_checks")));
        // Ukryty tytuł też byłby błędem, a na liście by go nie było widać.
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM catalog.external_ids WHERE provider = 'tmdb' AND value IN ('21', '70')"));
        // Nieznany numer nie wraca, dopóki się nie zmieni.
        await TidyAsync();
        Assert.Equal("Drugi, Pierwszy, Series", await NamesAsync(_admin));
        Assert.Equal("Drugi, Series", await NamesAsync(_admin, "origin=work"));
        var progress = (await _admin.GetAsync("/api/admin/wikidata")).Body.GetProperty("titles");
        Assert.Equal((1, 1), (Int(progress, "checked"), Int(progress, "total")));
        // Nie są nowością ani powodem do powiadomienia.
        Assert.Equal(0L, await UserSqlAsync("SELECT count(*) FROM user_data.notices"));
        Assert.DoesNotContain("Drugi", (await _admin.GetAsync("/api/home?lang=pl")).Body.GetRawText(), StringComparison.Ordinal);

        // Moderator usuwa tytuł z kolekcji, a potem ją ukrywa. Cofnięcie przywraca jedno i drugie.
        var work = (int)(await SqlAsync("SELECT work_id FROM catalog.works WHERE wikidata = 'Q10'"))!;
        async Task UndoAsync() => Assert.Equal(204, (await _admin.PostAsync($"/api/admin/history/{Items((await _admin.GetAsync("/api/admin/history")).Body, "entries").First(entry => entry.GetProperty("canUndo").GetBoolean()).GetProperty("historyId").GetString()}/undo", new { })).Status);
        var second = await SqlAsync("SELECT media_id FROM catalog.external_ids WHERE type = 'movie' AND provider = 'tmdb' AND value = '2'");
        Assert.Equal(204, (await _admin.PostAsync($"/api/admin/works/{work}/titles", new { mediaId = second, shown = false })).Status);
        await TidyAsync();
        Assert.Equal("Pierwszy, Series", await NamesAsync(_admin));
        await UndoAsync();
        await TidyAsync();
        // Tytuł jest dodany od nowa, więc znowu czeka na odpowiedź TMDB i plakat.
        await DrainAsync();
        await DrainDetailsAsync();
        Assert.Equal("Drugi, Pierwszy, Series", await NamesAsync(_admin));
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, $"/api/admin/works/{work}", new { hidden = true })).Status);
        await TidyAsync();
        Assert.Equal("Pierwszy", await NamesAsync(_admin));
        await UndoAsync();
        await TidyAsync();
        await DrainAsync();
        await DrainDetailsAsync();

        // Tytuł, którego ktoś używa, zostaje po wyłączeniu Wikidaty. Reszta wypada i wraca po włączeniu.
        var series = await SqlAsync("SELECT media_id FROM catalog.media WHERE type = 'series'");
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, "/api/ratings", new { mediaId = series, value = 8 })).Status);
        await SaveWikidataAsync(false);
        await TidyAsync();
        Assert.Equal("Pierwszy, Series", await NamesAsync(_admin));
        await SaveWikidataAsync();
        await TidyAsync();
        await DrainAsync();
        await DrainDetailsAsync();
        Assert.Equal("Drugi, Pierwszy, Series", await NamesAsync(_admin));

        // Nic już nie otwiera dzieła, choć oceniony serial został.
        await SqlAsync("UPDATE catalog.media SET hidden_at = now() WHERE added_by IS NULL");
        await TidyAsync();
        Assert.Equal("Series", await NamesAsync(_admin));
        await SqlAsync("UPDATE catalog.works SET checked_at = now() - interval '2 days'");
        await SqlAsync("SELECT catalog.tidy_works()");
        Assert.Empty(await WorksAsync(_admin));
    }

    [Fact]
    public async Task Tytul_powiazany_zostaje_dopoki_trzyma_go_kolekcja_albo_dzielo_a_z_prosby_na_stale()
    {
        _things["Q10"] = new("Książka", "book");
        _things["Q11"] = new("Raz", BasedOn: ["Q10"], Tmdb: "1", Year: 2001);
        _things["Q12"] = new("Dwa", BasedOn: ["Q10"], Tmdb: "2", Year: 2002);
        _things["Q13"] = new("Trzy", BasedOn: ["Q10"], Tmdb: "3", Year: 2003);
        foreach (var (id, name) in new[] { (1, "Raz"), (2, "Dwa"), (3, "Trzy") }) _answers[$"/3/movie/{id}"] = (200, Full(id, name, name, $"200{id}-01-01", collection: id < 3 ? 7 : null));
        AnswerCollection(7, (1, "Raz", "2001-01-01"), (2, "Dwa", "2002-01-01"));
        await ImportSeenAsync(_syncer.Movie("a", "Raz", tmdb: "1", year: 2001));
        await EnableAsync();
        // Najpierw dzieło, potem kolekcja, do której należy jeden z jego tytułów.
        await AskWikidataAsync();
        await DrainAsync();
        await DrainDetailsAsync();
        await DrainAsync();
        Assert.Equal("Dwa, Trzy", await NamesAsync(_admin, "origin=work"));
        await SaveWikidataAsync(false);
        await TidyAsync();
        Assert.Equal("Dwa, Raz", await NamesAsync(_admin));

        // O ten ktoś poprosił, więc ma już własny powód i sam otwiera dzieło.
        await SaveWikidataAsync();
        await TidyAsync();
        var (ola, _) = await ViewerAsync(_syncer);
        await AskForAsync(ola, 3);
        await DrainAsync();
        await TidyAsync();
        Assert.Equal("request", await SqlAsync("SELECT added_by FROM catalog.media JOIN catalog.external_ids USING (media_id) WHERE provider = 'tmdb' AND value = '3'"));
        await SqlAsync("UPDATE catalog.media SET hidden_at = now() WHERE added_by IS NULL");
        await TidyAsync();
        Assert.Equal("Dwa, Trzy", await NamesAsync(_admin));
    }

    [Fact]
    public async Task Czesc_serii_pokazuje_swoje_powiazania_ale_niczego_nie_dodaje()
    {
        _things["Q20"] = new("Książka", "book");
        _things["Q21"] = new("Dwa", BasedOn: ["Q20"], Tmdb: "2", Year: 2002);
        _things["Q22"] = new("Inna wersja", BasedOn: ["Q20"], Tmdb: "22", Year: 1980);
        foreach (var (id, name) in new[] { (1, "Raz"), (2, "Dwa") }) _answers[$"/3/movie/{id}"] = (200, Full(id, name, name, $"200{id}-01-01", collection: 7));
        AnswerCollection(7, (1, "Raz", "2001-01-01"), (2, "Dwa", "2002-01-01"));
        await ImportSeenAsync(_syncer.Movie("a", "Raz", tmdb: "1", year: 2001));
        await EnableAsync();
        await DrainAsync();
        await DrainDetailsAsync();
        await DrainAsync();
        await AskWikidataAsync();
        await DrainWikidataAsync();
        await SqlAsync("UPDATE catalog.works SET checked_at = now() - interval '2 days'");
        await TidyAsync();
        await SqlAsync("SELECT catalog.tidy_works()");
        Assert.Equal("Dwa, Raz", await NamesAsync(_admin));
        Assert.Equal(["Dwa 2002 catalog", "Inna wersja 1980 missing"], Parts(await WorkAsync(_admin, "Książka")));
        var second = await SqlAsync("SELECT media_id FROM catalog.external_ids WHERE provider = 'tmdb' AND value = '2'");
        Assert.Single(Items((await _admin.GetAsync($"/api/movies/{second}/adaptations?lang=pl")).Body, "works"));
    }

    [Fact]
    public async Task Powtorka_kolekcji_i_dzielo_sprzed_nowych_zasad_niczego_nie_dodaja()
    {
        // Zielone: cztery z kolekcji i jeden inny, więc dzieło zostaje. Czerwone są w całości jedną kolekcją.
        _things["Q10"] = new("Książka o zielonym", "book");
        foreach (var number in Enumerable.Range(1, 5)) _things[$"Q1{number}"] = new($"Zielony {number}", BasedOn: ["Q10"], Tmdb: $"{number}", Year: 2000 + number);
        _things["Q20"] = new("Książka o czerwonym", "book");
        foreach (var number in Enumerable.Range(6, 3)) _things[$"Q2{number}"] = new($"Czerwony {number}", BasedOn: ["Q20"], Tmdb: $"{number}", Year: 2000 + number);
        // Bez roku i numeru TMDB: na końcu i poza licznikiem.
        _things["Q99"] = new("Zielony film studencki", BasedOn: ["Q10"], Imdb: "tt0000029");
        foreach (var id in Enumerable.Range(1, 8)) _answers[$"/3/movie/{id}"] = (200, Full(id, $"{(id < 6 ? "Zielony" : "Czerwony")} {id}", $"Film {id}", $"200{id}-01-01", collection: id < 5 ? 7 : id > 5 ? 8 : null));
        AnswerCollection(7, [.. Enumerable.Range(1, 4).Select(id => (id, $"Zielony {id}", $"200{id}-01-01"))]);
        AnswerCollection(8, [.. Enumerable.Range(6, 3).Select(id => (id, $"Czerwony {id}", $"200{id}-01-01"))]);
        await ImportSeenAsync(_syncer.Movie("a", "Zielony 1", tmdb: "1", year: 2001), _syncer.Movie("b", "Czerwony 6", tmdb: "6", year: 2006));
        await EnableAsync();
        await DrainAsync();
        // Wikidata odpowiada, zanim portal zna kolekcje. Nic jeszcze nie dodaje, bo nie wie, czy to nie powtórka.
        await AskWikidataAsync();
        Assert.Equal(2L, await SqlAsync("SELECT count(*) FROM catalog.media"));
        await DrainDetailsAsync();
        // Dzieło zapisane przed aktualizacją też czeka na nowe sprawdzenie, choćby porządki były pierwsze.
        await SqlAsync("UPDATE catalog.works SET complete = false");
        await TidyAsync();
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM catalog.external_ids WHERE provider = 'tmdb' AND value = '5'"));
        await AgainAsync();
        await DrainWikidataAsync();
        await DrainAsync();
        Assert.Equal("Czerwony 6, Czerwony 7, Czerwony 8, Zielony 1, Zielony 2, Zielony 3, Zielony 4, Zielony 5", await NamesAsync(_admin));
        Assert.Equal("Zielony 5", await NamesAsync(_admin, "origin=work"));
        var work = Assert.Single(await WorksAsync(_admin));
        Assert.Equal(("Książka o zielonym", 5), (work.GetProperty("title").GetString(), Int(work, "total")));
        var parts = await WorkAsync(_admin, "Książka o zielonym");
        Assert.Equal((5, 6, "Zielony film studencki"), (Int(parts, "total"), Items(parts, "parts").Length, Items(parts, "parts")[^1].GetProperty("title").GetString()));
        Assert.Empty(Items((await _admin.GetAsync($"/api/movies/{await MediaAsync("b")}/adaptations?lang=pl")).Body, "works"));

        // Wystarczy jeden dodatkowy tytuł, nawet taki, o którym prawie nic nie wiadomo. Gdy odejdzie, dzieło znowu tylko powtarza kolekcję.
        _things["Q98"] = new("Czerwony film studencki", BasedOn: ["Q20"], Imdb: "tt0000028");
        await AgainAsync();
        await DrainWikidataAsync();
        Assert.Equal(2, (await WorksAsync(_admin)).Length);
        _things.TryRemove("Q98", out _);
        await AgainAsync();
        await DrainWikidataAsync();
        Assert.Single(await WorksAsync(_admin));

        // Moderator może taką kolekcję jednak pokazać: wystarczy, że coś w niej poprawi.
        var red = await SqlAsync("SELECT work_id FROM catalog.works WHERE wikidata = 'Q20'");
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, $"/api/admin/works/{red}", new { author = "Autor" })).Status);
        await TidyAsync();
        Assert.Equal(2, (await WorksAsync(_admin)).Length);
        Assert.Equal("Zielony 5", await NamesAsync(_admin, "origin=work"));
    }

    [Fact]
    public async Task Duze_dzielo_nie_czeka_na_wybor_tylko_pobiera_sto_tytulow_na_godzine()
    {
        _things["Q10"] = new("Książka", "book");
        foreach (var number in Enumerable.Range(1, 131))
        {
            _things[$"Q{1000 + number}"] = new($"Wersja {number}", BasedOn: ["Q10"], Tmdb: $"{number}", Year: 1900);
            _answers[$"/3/movie/{number}"] = (200, Full(number, $"Wersja {number}", $"Version {number}"));
        }

        await ImportSeenAsync(_syncer.Movie("a", "Wersja 1", tmdb: "1"));
        await EnableAsync();
        await DrainAsync();
        // Skan, który czeka na wybór administratora, niczego tu nie wstrzymuje.
        await SqlAsync("INSERT INTO catalog.tmdb_scans (state) VALUES ('choice')");
        await AskWikidataAsync();
        Assert.Equal(131L, await SqlAsync("SELECT count(*) FROM catalog.media"));
        _requests.Clear();
        await DrainAsync();
        Assert.Equal(100, _requests.Count);
        await SqlAsync("UPDATE catalog.vod_checks SET checked_at = checked_at - interval '61 minutes'");
        await DrainAsync();
        Assert.Equal(130, _requests.Count);
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM catalog.tmdb_queue"));
    }

    [Fact]
    public async Task Dzielo_z_200_tytulami_otwiera_sie_ponizej_300_ms()
    {
        await _database.RunAsync(DbRole.Catalog,
            """
            INSERT INTO catalog.media (media_id, type, year) SELECT gen_random_uuid(), 'movie', 1900 + n % 120 FROM generate_series(1, 10000) n;
            INSERT INTO catalog.external_ids (type, provider, value, media_id) SELECT 'movie', 'tmdb', row_number() OVER (ORDER BY media_id)::text, media_id FROM catalog.media;
            INSERT INTO catalog.media_titles (media_id, language, title, source) SELECT media_id, 'pl', 'Tytuł ' || left(media_id::text, 8), 'import' FROM catalog.media;
            INSERT INTO catalog.works (wikidata, kind, title_pl, next_check_at) SELECT 'Q' || n, 'book', 'Dzieło ' || n, NULL FROM generate_series(1, 1500) n;
            INSERT INTO catalog.work_items (wikidata, type, title_pl, year, tmdb_id) SELECT 'Q' || 100000 + n, 'movie', 'Adaptacja ' || n, 1950, CASE WHEN n % 2 = 0 THEN n ELSE 100000 + n END FROM generate_series(1, 9200) n;
            INSERT INTO catalog.work_sources (work_id, item_id) SELECT CASE WHEN r <= 200 THEN 1 ELSE 2 + (r - 201) / 6 END, item_id FROM (SELECT item_id, row_number() OVER (ORDER BY item_id) AS r FROM catalog.work_items) i WHERE (r - 201) / 6 < 1499;
            SELECT catalog.build_works(NULL);
            """);
        async Task<long> TimeAsync(string path)
        {
            List<long> times = [];
            for (var turn = 0; turn < 7; turn++)
            {
                var watch = Stopwatch.StartNew();
                Assert.Equal(200, (await _admin.GetAsync(path)).Status);
                times.Add(watch.ElapsedMilliseconds);
            }

            return times.Order().ElementAt(3);
        }

        // Szybki widok do list daje to samo co zwykły.
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM (SELECT work_id, item_id, media_id, vague FROM catalog.work_titles EXCEPT SELECT work_id, item_id, media_id, vague FROM catalog.all_work_titles) x"));
        Assert.Equal(await SqlAsync("SELECT count(*) FROM catalog.work_titles"), await SqlAsync("SELECT count(*) FROM catalog.all_work_titles"));
        Assert.Equal(200, (await _admin.GetAsync("/api/works/1")).Body.GetProperty("total").GetInt32());
        var media = await _database.RunAsync(DbRole.Catalog, "SELECT media_id FROM catalog.external_ids WHERE provider = 'tmdb' AND value = '2'");
        var (one, list, title, search) = (await TimeAsync("/api/works/1"), await TimeAsync("/api/works"), await TimeAsync($"/api/movies/{media}/adaptations"), await TimeAsync("/api/movies?basedOn=" + Uri.EscapeDataString("Dzieło 1")));
        TestContext.Current.SendDiagnosticMessage($"dzieło {one} ms, lista {list} ms, tytuł {title} ms, szukanie {search} ms");
        Assert.True(one < 300 && list < 300 && title < 300 && search < 300, $"dzieło {one} ms, lista {list} ms, tytuł {title} ms, szukanie {search} ms");
    }
}
