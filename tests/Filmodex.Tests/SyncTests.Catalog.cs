using System.Text.Json;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Wyszukiwanie, filtry i lista „Chcę obejrzeć”.</summary>
public partial class SyncTests
{
    /// <summary>Słowo z losowych liter, którego nie ma w innych testach na tej bazie.</summary>
    private static string Word() => string.Concat(Enumerable.Range(0, 9).Select(_ => (char)('a' + Random.Shared.Next(26))));

    private static object Film(Syncer syncer, string copy, string title, string imdb, int width = 1920, string? range = "SDR", string[]? audio = null,
        string[]? subtitles = null, string? original = null, string language = "pl", int? year = 2000, string[]? genres = null,
        string[]? countries = null, double? rating = null, int? runtime = null, string? director = null, params string[] actors) => new
        {
            copyId = Syncer.CopyId(copy), libraryId = syncer.Library, type = "movie", title, originalTitle = original, metadataLanguage = language, year,
            providerIds = new { imdb },
            extended = new
            {
                genres = genres ?? [], countries = countries ?? [], communityRating = rating, runtimeMinutes = runtime,
                people = new[] { director }.OfType<string>().Select(name => new { name, role = "director" }).Concat(actors.Select(name => new { name, role = "actor" })),
            },
            technical = new
            {
                width, height = width * 9 / 16, videoRange = range, videoCodec = "hevc",
                audio = (audio ?? ["pol"]).Select(code => new { language = code, codec = "aac", channels = 2 }),
                subtitles = (subtitles ?? []).Select(code => new { language = code, codec = "subrip" }),
            },
        };

    private async Task<(Browser Browser, Guid UserId)> ViewerAsync(TestApi api, params Syncer[] servers)
    {
        var (userId, email) = (Guid.NewGuid(), $"{Word()}@example.test");
        await database.RunAsync(DbRole.Identity, $"""
            INSERT INTO identity.users (user_id, email, email_normalized, password_hash)
            SELECT '{userId}', '{email}', '{email}', password_hash FROM identity.users WHERE email = '{TestApi.AdminEmail}'
            """);
        foreach (var server in servers)
            await database.RunAsync(DbRole.Availability, $"INSERT INTO availability.user_assignments (user_id, instance_id, granted_by) VALUES ('{userId}', '{server.InstanceId}', '{userId}')");
        var browser = api.NewBrowser();
        await browser.LoginAsync(email, TestApi.AdminPassword);
        return (browser, userId);
    }

    private static async Task<string[]> TitlesAsync(Browser browser, string query, string path = "/api/movies")
    {
        var reply = await browser.GetAsync($"{path}?lang=pl&{query}");
        Assert.Equal(200, reply.Status);
        string[] titles = [.. reply.Body.GetProperty("movies").EnumerateArray().Select(movie => movie.GetProperty("title").GetString()!)];
        Assert.Equal(reply.Body.GetProperty("total").GetInt32(), titles.Length); // Licznik zgadza się z listą.
        return titles;
    }

    private static string[] Strings(JsonElement list) => [.. list.EnumerateArray().Select(item => item.GetString()!)];

    [Fact]
    public async Task Wyszukiwanie_pomija_znaki_i_drobne_literowki()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        // Losowe słowo w każdym tytule oddziela te filmy od innych w bazie.
        var (tag, id) = (Word(), Imdb());
        await syncer.FullAsync(
            Film(syncer, "1", $"Śnięty Żółw {tag}", id, original: $"The Dead Turtle {tag}"),
            Film(syncer, "2", $"Spider-Man {tag}", Imdb()),
            Film(syncer, "3", $"100% {tag}", Imdb()),
            Film(syncer, "4", $"Zażółć_gęślą {tag}", Imdb()),
            Film(syncer, "5", $"Schindler's List {tag}", Imdb()),
            Film(syncer, "6", $"{tag}", Imdb()));
        await syncer.ChangesAsync(syncer.NextRevision(), [Film(syncer, "1en", $"Sleepy Tortoise {tag}", id, language: "en")]);
        await DrainAsync();
        Task<string[]> FindAsync(string text) => TitlesAsync(admin, "q=" + Uri.EscapeDataString(text));
        string turtle = $"Śnięty Żółw {tag}", spider = $"Spider-Man {tag}", hundred = $"100% {tag}", jazn = $"Zażółć_gęślą {tag}", list = $"Schindler's List {tag}";

        foreach (var text in new[] { "sniety", "ŚNIĘTY", "zolw snie", "dead turtle", "snięty zolw", "snitey", "tortoize" })
            Assert.Equal((text, turtle), (text, string.Join('|', await FindAsync($"{text} {tag}"))));
        Assert.Empty(await FindAsync($"sniteyy {tag}")); // Dwie pomyłki w krótkim słowie to już inne słowo.
        Assert.Equal([spider], await FindAsync($"spiderman {tag}"));
        Assert.Equal([spider], await FindAsync($"spider man {tag}"));
        Assert.Equal([hundred], await FindAsync($"100% {tag}"));
        Assert.Equal([list], await FindAsync($"schindlers {tag}"));
        Assert.Equal([list], await FindAsync($"schindler's {tag}"));
        Assert.Equal([jazn], await FindAsync($"zazolc gesla {tag}"));
        Assert.Equal([jazn], await FindAsync($"zazolc_gesla {tag}"));

        // Znaki specjalne są zwykłym tekstem, a nie wzorcem.
        Assert.Equal([hundred], (await FindAsync("%")).Where(title => title.Contains(tag)));
        Assert.Equal([jazn], (await FindAsync("_")).Where(title => title.Contains(tag)));
        Assert.Equal([list], (await FindAsync("'")).Where(title => title.Contains(tag)));
        foreach (var text in new[] { "' OR 1=1 --", "\\", "%%%", "\0", new string('ą', 300), "😀" }) Assert.Equal(200, (await admin.GetAsync("/api/movies?q=" + Uri.EscapeDataString(text))).Status);

        // Hasło bez trafień nie zwraca niczego, także filmów bez tytułu oryginalnego.
        Assert.Empty(await FindAsync(Word()));

        // Najpierw dokładny tytuł.
        Assert.Equal(tag, (await FindAsync(tag))[0]);
        Assert.Equal(6, (await FindAsync(tag)).Length);
        // Gdy jest dokładne trafienie, literówek nie zgadujemy, nawet jeśli odrzuci je filtr.
        Assert.Empty(await TitlesAsync(admin, $"q=sniety%20{tag}&from=2001"));
        // Zmiana tytułu od razu działa w wyszukiwaniu.
        await ChangeAsync(admin, await MediaAsync(syncer, "6"), null, new { field = "title", language = "pl", value = $"Łabędź {tag}" });
        Assert.Equal([$"Łabędź {tag}"], await FindAsync($"labedz {tag}"));
    }

    [Fact]
    public async Task Kraj_ocena_i_czas_filtruja_osobno_i_razem()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        await admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { fields = AllFields });
        var (tag, unknown) = (Word(), "Kraina " + Word());
        object[] films =
        [
            Film(syncer, "1", $"A {tag}", Imdb(), year: 1999, genres: ["Dramat"], countries: ["United States of America", "Poland"], rating: 8, runtime: 90),
            Film(syncer, "2", $"B {tag}", Imdb(), year: 2000, genres: ["Dramat"], countries: ["USA", "United States"], rating: 7.9, runtime: 91),
            Film(syncer, "3", $"C {tag}", Imdb(), year: 2000, countries: ["Soviet Union", unknown], rating: 5, runtime: 200),
            Film(syncer, "4", $"D {tag}", Imdb(), year: 2001),
        ];
        await syncer.FullAsync(films);
        await DrainAsync();
        async Task<string> FindAsync(string query) => string.Concat((await TitlesAsync(admin, $"q={tag}&sort=title&{query}")).Select(title => title[0]));
        async Task<Dictionary<string, int>> CountriesAsync() => (await admin.GetAsync("/api/movies/filters")).Body.GetProperty("countries").EnumerateArray()
            .ToDictionary(item => item.GetProperty("code").GetString()!, item => item.GetProperty("count").GetInt32());

        foreach (var (query, expected) in new[]
        {
            ("", "ABCD"), ("country=US", "AB"), ("country=PL", "A"), ("country=SUHH", "C"), ("country=" + Uri.EscapeDataString(unknown), "C"), ("country=XX", ""),
            ("rating=8", "A"), ("rating=7.9", "AB"), ("runtime=90", "A"), ("runtime=91", "AB"), ("from=2000&to=2000", "BC"),
            ("country=US&rating=7&runtime=120&from=2000&to=2000", "B"), ("country=US&genre=drama&runtime=90", "A"), ("country=PL&rating=9", ""),
        }) Assert.Equal((query, expected), (query, await FindAsync(query)));

        var options = (await admin.GetAsync("/api/movies/filters")).Body;
        Assert.True(options.GetProperty("rating").GetBoolean() && options.GetProperty("runtime").GetBoolean());
        int[] years = [.. options.GetProperty("years").EnumerateArray().Select(year => year.GetInt32())];
        Assert.Equal(years.OrderDescending().Distinct(), years);
        Assert.Equal(1, (await CountriesAsync())[unknown]);

        // Szczegóły podają kody, a ręczna zmiana przyjmuje nazwy w obu językach i nie ginie przy imporcie.
        var media = await MediaAsync(syncer, "1");
        async Task<string> CodesAsync(string path) => string.Join(',', Strings((await admin.GetAsync(path)).Body.GetProperty("countries")));
        Assert.Equal("US,PL", await CodesAsync($"/api/movies/{media}?lang=pl"));
        await ChangeAsync(admin, media, null, new { field = "countries", value = new[] { "Francja", "Germany" } });
        await syncer.FullAsync(films);
        await DrainAsync();
        Assert.Equal("FR,DE", await CodesAsync($"/api/movies/{media}?lang=pl"));
        Assert.Equal("FR,DE", string.Join(',', Strings((await EditedAsync(admin, media)).GetProperty("countries"))));
        Assert.Equal(("B", "A"), (await FindAsync("country=US"), await FindAsync("country=FR")));
        await UndoAsync(admin, media, "countries");
        Assert.Equal("AB", await FindAsync("country=US"));

        // Ukryty film nie liczy się w liście krajów.
        await database.RunAsync(DbRole.Catalog, $"UPDATE catalog.media SET hidden_at = now() WHERE media_id = '{await MediaAsync(syncer, "3")}'");
        Assert.DoesNotContain(unknown, (await CountriesAsync()).Keys);
        await admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { fields = Array.Empty<string>() });
    }

    [Theory]
    [InlineData("[]", null)]
    [InlineData("null", null)]
    [InlineData("{}", null)]
    [InlineData("""["USA","United States","us","U.S.A.","Stany Zjednoczone"]""", "US")]
    [InlineData("""["UK","Great Britain","United Kingdom of Great Britain and Northern Ireland","Wielka Brytania"]""", "GB")]
    [InlineData("""["Czech Republic","Czechia","Czechosłowacja","Türkiye","Turkey"]""", "CZ,CSHH,TR")]
    [InlineData("""["Korea, Republic of","South Korea","West Germany","East Germany"]""", "KR,DE,DDDE")]
    [InlineData("""["Atlantyda","日本","Japan"]""", "Atlantyda,日本,JP")]
    public async Task Rozne_nazwy_kraju_daja_jeden_kod(string names, string? codes) =>
        Assert.Equal(codes, (await database.RunAsync(DbRole.Catalog, $"SELECT array_to_string(catalog.country_codes('{names}'), ',')")) as string);

    [Fact]
    public async Task Szukanie_osob_i_podpowiedzi_pomijaja_ukryte_filmy_i_dane_serwerow()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        await admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { fields = AllFields });
        var (tag, first, last) = (Word(), Word(), Word());
        await syncer.FullAsync([
            Film(syncer, "1", $"Obsada {tag}", Imdb(), director: $"Łucja {last}", actors: [$"{first} Di Caprio", "Jan Nowak"]),
            Film(syncer, "2", $"Biografia: {first} di caprio", Imdb(), actors: [$"Jan {last}", "Łucja Inna"]),
            Film(syncer, "3", $"Ukryty {tag}", Imdb(), actors: [$"{first} Di Caprio"]),
            .. Enumerable.Range(1, 7).Select(number => Film(syncer, $"s{number}", $"Seria {number} {last}{tag}", Imdb()))]);
        await DrainAsync();
        await admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { fields = Array.Empty<string>() });
        await database.RunAsync(DbRole.Catalog, $"UPDATE catalog.media SET hidden_at = now() WHERE media_id = '{await MediaAsync(syncer, "3")}'");
        string cast = $"Obsada {tag}", biography = $"Biografia: {first} di caprio";
        var (viewer, _) = await ViewerAsync(api);
        async Task<JsonElement> SuggestAsync(string text)
        {
            var reply = await viewer.GetAsync("/api/movies/suggest?lang=pl&q=" + Uri.EscapeDataString(text));
            Assert.Equal(200, reply.Status);
            return reply.Body;
        }
        static string[] Names(JsonElement body) => [.. body.GetProperty("movies").EnumerateArray().Select(movie => movie.GetProperty("title").GetString()!)];

        // Tytuł przed osobą, bez znaczenia wielkie litery, polskie znaki i odstępy w nazwisku. Podpowiedzi zgadzają się z katalogiem.
        foreach (var (text, expected) in new (string, string[])[]
        {
            ($"{first} di caprio", [biography, cast]), ($"DICAPRIO {first}", [cast]), ($"{first} dicaprio", [cast]),
            ($"lucja {last}", [cast]), ($"{last} ŁUCJA", [cast]), ($"jan {last}", [biography]),
        })
        {
            Assert.Equal((text, string.Join('|', expected)), (text, string.Join('|', await TitlesAsync(viewer, "sort=&q=" + Uri.EscapeDataString(text)))));
            Assert.Equal((text, string.Join('|', expected)), (text, string.Join('|', Names(await SuggestAsync(text)))));
        }
        // Dwie osoby z tego samego filmu: znajduje je pełne szukanie, a podpowiedzi zostają przy jednej.
        Assert.Equal([cast], await TitlesAsync(viewer, "q=" + Uri.EscapeDataString($"{first} nowak")));
        Assert.Empty(Names(await SuggestAsync($"{first} nowak")));
        var movies = (await SuggestAsync($"{first} di caprio")).GetProperty("movies");
        Assert.Equal(JsonValueKind.Null, movies[0].GetProperty("person").ValueKind);
        Assert.Equal($"{first} Di Caprio", movies[1].GetProperty("person").GetString());
        Assert.Equal(["mediaId", "type", "title", "year", "coverUrl", "person"], movies[0].EnumerateObject().Select(field => field.Name)); // Nic o serwerach.

        var many = await SuggestAsync($"seria {last}{tag}");
        Assert.Equal((7, 6), (many.GetProperty("total").GetInt32(), Names(many).Length));
        foreach (var text in new[] { "", " ", "%", "_", "'", "\\", "\0", "a", new string('ą', 500) }) await SuggestAsync(text);
        Assert.DoesNotContain($"Ukryty {tag}", Names(await SuggestAsync($"Ukryty {tag}")));
        Assert.Equal(401, (await api.NewBrowser().GetAsync("/api/movies/suggest?q=a")).Status);
    }

    [Fact]
    public async Task Filtry_kopii_i_ich_wartosci_zaleza_od_przypisanych_serwerow()
    {
        var (api, admin, first) = await StartAsync();
        using var _ = api;
        var second = await Syncer.CreateAsync(api, admin);
        string tag = Word(), shared = Imdb();
        await first.FullAsync(Film(first, "a", $"Wspólny {tag}", shared, 1920, "SDR", ["pol"], ["pol"]), Film(first, "b", $"Pierwszy {tag}", Imdb(), 1280, "SDR", ["ger"]));
        await second.FullAsync(
            Film(second, "a", $"Wspólny {tag}", shared, 3840, "DOVIWithHDR10", ["jpn"], ["cze"]),
            Film(second, "a2", $"Wspólny {tag}", shared, 1280, "SDR", ["deu"]),
            Film(second, "b", $"Drugi {tag}", Imdb(), 720, null, ["jpn"]));
        await DrainAsync();
        var (one, _) = await ViewerAsync(api, first);
        var (both, _) = await ViewerAsync(api, first, second);
        var (nobody, _) = await ViewerAsync(api);
        async Task<string> CountAsync(string filter)
        {
            List<int> counts = [];
            foreach (var browser in new[] { nobody, one, both }) counts.Add((await TitlesAsync(browser, $"q={tag}&{filter}")).Length);
            return string.Join(' ', counts);
        }

        Assert.Equal("3 3 3", await CountAsync(""));
        Assert.Equal("0 2 3", await CountAsync("available=true"));
        Assert.Equal("0 0 1", await CountAsync("resolution=4K"));
        Assert.Equal("0 1 1", await CountAsync("resolution=1080p"));
        Assert.Equal("0 1 2", await CountAsync("resolution=720p"));
        Assert.Equal("0 0 1", await CountAsync("resolution=SD"));
        Assert.Equal("0 0 1", await CountAsync("hdr=true"));
        Assert.Equal("0 0 2", await CountAsync("audio=jpn"));
        Assert.Equal("0 1 2", await CountAsync("audio=deu")); // "ger" i "deu" to ten sam język.
        Assert.Equal("0 0 1", await CountAsync("subtitles=ces"));
        // Oba warunki musi spełnić ta sama kopia.
        Assert.Equal("0 0 1", await CountAsync("resolution=4K&audio=jpn"));
        Assert.Equal("0 0 0", await CountAsync("resolution=4K&audio=pol"));

        // Kafelek też: najlepsza kopia i liczba serwerów tylko spośród widocznych dla tej osoby.
        async Task<string> TileAsync(Browser browser, string path = "/api/movies")
        {
            var tile = (await browser.GetAsync($"{path}?lang=pl&q=wspolny%20{tag}")).Body.GetProperty("movies").EnumerateArray().Single();
            var best = tile.GetProperty("best");
            return best.ValueKind == JsonValueKind.Null ? $"brak {tile.GetProperty("serverCount")}"
                : $"{best.GetProperty("server").GetString()} {best.GetProperty("width")}x{best.GetProperty("height")} {tile.GetProperty("serverCount")}";
        }
        foreach (var (server, name) in new[] { (first, "Mój"), (second, "Cudzy") })
            await database.RunAsync(DbRole.Availability, $"UPDATE availability.instances SET name = '{name} {tag}' WHERE instance_id = '{server.InstanceId}'");
        Assert.Equal("brak 0", await TileAsync(nobody));
        Assert.Equal($"Mój {tag} 1920x1080 1", await TileAsync(one));
        Assert.Equal($"Cudzy {tag} 3840x2160 2", await TileAsync(both));
        Assert.DoesNotContain("Cudzy", (await one.GetAsync($"/api/movies?lang=pl&q={tag}")).Body.ToString());
        var media = await MediaAsync(first, "a");
        foreach (var browser in new[] { nobody, one }) await browser.SendAsync(HttpMethod.Put, "/api/watchlist", new { mediaId = media, saved = true });
        Assert.Equal("brak 0", await TileAsync(nobody, "/api/watchlist"));
        Assert.Equal($"Mój {tag} 1920x1080 1", await TileAsync(one, "/api/watchlist"));
        // Zablokowany serwer znika z kafelka od razu.
        await admin.SetStatusAsync(second.InstanceId, "blocked");
        Assert.Equal($"Mój {tag} 1920x1080 1", await TileAsync(both));
        await admin.SetStatusAsync(second.InstanceId, "active");

        // Listy wartości też nie zdradzają cudzych serwerów.
        async Task<JsonElement> OptionsAsync(Browser browser) => (await browser.GetAsync("/api/movies/filters")).Body;
        static string[] Values(JsonElement list) => [.. list.EnumerateArray().Select(item => item.GetProperty("value").GetString()!)];
        var (none, small, full) = (await OptionsAsync(nobody), await OptionsAsync(one), await OptionsAsync(both));
        Assert.Equal(([], false, []), (Values(none.GetProperty("resolutions")), none.GetProperty("hdr").GetBoolean(), Values(none.GetProperty("audio"))));
        Assert.Equal(["1080p", "720p"], Values(small.GetProperty("resolutions")));
        Assert.Equal((false, "deu pol", "pol"), (small.GetProperty("hdr").GetBoolean(), string.Join(' ', Values(small.GetProperty("audio"))), string.Join(' ', Values(small.GetProperty("subtitles")))));
        Assert.Equal(["4K", "1080p", "720p", "SD"], Values(full.GetProperty("resolutions")));
        Assert.Equal((true, "deu jpn pol", "ces pol"), (full.GetProperty("hdr").GetBoolean(), string.Join(' ', Values(full.GetProperty("audio"))), string.Join(' ', Values(full.GetProperty("subtitles")))));
        Assert.Equal(none.GetProperty("genres").ToString(), full.GetProperty("genres").ToString()); // Gatunki to katalog, wspólny dla wszystkich.

        await admin.SetStatusAsync(second.InstanceId, "blocked");
        Assert.Equal("0 0 0", await CountAsync("hdr=true"));
        Assert.Equal(small.ToString(), (await OptionsAsync(both)).ToString());
        Assert.Equal(401, (await api.NewBrowser().GetAsync("/api/movies/filters")).Status);
    }

    [Fact]
    public async Task Filtry_katalogu_i_sortowanie()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        await admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { fields = AllFields });
        string tag = Word(), odd = "Kino " + Word();
        string polish = $"Ą film {tag}", english = $"B film {tag}", unknown = $"C film {tag}";
        await syncer.FullAsync(
            Film(syncer, "1", polish, Imdb(), year: 1990, genres: ["Fantastyka naukowa", "Dramat"]),
            Film(syncer, "2", english, Imdb(), year: 2010, language: "en", genres: ["Science Fiction"]),
            Film(syncer, "3", unknown, Imdb(), year: null, genres: [odd]));
        await DrainAsync();
        await admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { fields = Array.Empty<string>() }); // Inne testy zakładają wyłączone pola.
        var soon = await admin.PostAsync("/api/admin/movies", new { title = $"D film {tag}", language = "pl", year = 2030, announcement = true });
        Assert.Equal(200, soon.Status);
        Task<string[]> FindAsync(string filter) => TitlesAsync(admin, $"q={tag}&{filter}");

        Assert.Equal([polish, english], await FindAsync("genre=science_fiction"));
        Assert.Equal([polish], await FindAsync("genre=drama"));
        var genre = (await admin.GetAsync("/api/movies/filters")).Body.GetProperty("genres").EnumerateArray().Single(item => item.GetProperty("name").GetString() == odd);
        Assert.Equal([unknown], await FindAsync("genre=" + Uri.EscapeDataString(genre.GetProperty("key").GetString()!)));

        Assert.Equal([polish], await FindAsync("to=1990"));
        Assert.Equal([english], await FindAsync("from=1991&to=2010"));
        Assert.Equal([$"D film {tag}"], await FindAsync("announcements=true"));
        Assert.Equal([$"D film {tag}", english, polish, unknown], await FindAsync("sort=newest"));
        Assert.Equal([polish, english, $"D film {tag}", unknown], await FindAsync("sort=oldest"));
        Assert.Equal([polish, english, unknown, $"D film {tag}"], await FindAsync("sort=title"));
        Assert.Equal($"D film {tag}", (await FindAsync("sort=added"))[0]);
        Assert.Equal(4, (await FindAsync("sort=rating")).Length);
    }

    [Fact]
    public async Task Lista_jest_prywatna()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        var tag = Word();
        await syncer.FullAsync(Film(syncer, "1", $"Jeden {tag}", Imdb(), year: 2001), Film(syncer, "2", $"Dwa {tag}", Imdb(), year: 2002));
        await DrainAsync();
        var (one, two) = ((await MediaAsync(syncer, "1"))!.Value, (await MediaAsync(syncer, "2"))!.Value);
        var (owner, ownerId) = await ViewerAsync(api, syncer);
        var (other, _) = await ViewerAsync(api, syncer);
        static Task<Reply> SaveAsync(Browser browser, Guid media, bool saved = true) =>
            browser.SendAsync(HttpMethod.Put, "/api/watchlist", new { mediaId = media, saved });
        static Task<string[]> ListAsync(Browser browser, string query = "") => TitlesAsync(browser, query, "/api/watchlist");
        async Task<string> TracesAsync() => (await admin.GetAsync("/api/admin/audit")).Body + "" + (await admin.GetAsync("/api/admin/history")).Body
            + (await admin.GetAsync("/api/admin/users")).Body + (await admin.GetAsync($"/api/admin/movies/{one}")).Body;
        static async Task<bool> SavedAsync(Browser browser, Guid media) => (await browser.GetAsync($"/api/movies/{media}")).Body.GetProperty("saved").GetBoolean();

        var before = await TracesAsync();
        foreach (var media in new[] { one, two, two }) Assert.Equal(204, (await SaveAsync(owner, media)).Status);
        Assert.Equal([$"Dwa {tag}", $"Jeden {tag}"], await ListAsync(owner)); // Ostatnio dodany na górze.
        Assert.Equal([$"Jeden {tag}", $"Dwa {tag}"], await ListAsync(owner, "sort=oldest"));

        // Ani inny użytkownik, ani główny administrator nie zobaczy śladu listy.
        foreach (var browser in new[] { other, admin })
        {
            Assert.DoesNotContain(await ListAsync(browser), title => title.Contains(tag));
            Assert.False(await SavedAsync(browser, one));
            Assert.All((await browser.GetAsync($"/api/movies?q={tag}")).Body.GetProperty("movies").EnumerateArray(), movie => Assert.False(movie.GetProperty("saved").GetBoolean()));
            // Próba zmiany cudzej listy działa tylko na własnej, nawet z cudzym identyfikatorem w treści.
            Assert.Equal(204, (await browser.SendAsync(HttpMethod.Put, "/api/watchlist", new { mediaId = one, saved = false, userId = ownerId })).Status);
            Assert.DoesNotContain(await ListAsync(browser, $"userId={ownerId}"), title => title.Contains(tag));
        }

        Assert.Equal(2, (await ListAsync(owner)).Length);
        Assert.True(await SavedAsync(owner, one));
        Assert.Equal(before, await TracesAsync());
        await database.AssertDeniedAsync(DbRole.Search, "SELECT * FROM user_data.watchlist");
        await database.AssertDeniedAsync(DbRole.Identity, "SELECT * FROM user_data.watchlist");

        Assert.Equal(204, (await SaveAsync(owner, two, false)).Status);
        Assert.Equal([$"Jeden {tag}"], await ListAsync(owner));
        Assert.Equal(404, (await SaveAsync(owner, Guid.NewGuid())).Status);
        Assert.Equal(401, (await api.NewBrowser().GetAsync("/api/watchlist")).Status);
        var csrf = owner.Csrf;
        owner.Csrf = null;
        Assert.Equal(403, (await SaveAsync(owner, two)).Status);
        owner.Csrf = csrf;
    }

    [Fact]
    public async Task Lista_przezywa_ukrycie_przywrocenie_i_rozdzielenie()
    {
        var (api, admin, first) = await StartAsync();
        using var _ = api;
        var second = await Syncer.CreateAsync(api, admin);
        var (owner, _) = await ViewerAsync(api, first, second);
        string tag = Word(), soonId = Imdb(), imdb = Imdb(), foreign = Number();
        Task<Reply> SaveAsync(Guid? media) => owner.SendAsync(HttpMethod.Put, "/api/watchlist", new { mediaId = media, saved = true });
        async Task<JsonElement> EntryAsync(Guid? media, string query = "") => (await owner.GetAsync("/api/watchlist?lang=pl&" + query)).Body.GetProperty("movies").EnumerateArray()
            .SingleOrDefault(movie => movie.GetProperty("mediaId").GetGuid() == media);

        // Zapowiedź na liście, potem ukryta.
        var soon = (await admin.PostAsync("/api/admin/movies", new { title = $"Zapowiedź {tag}", language = "pl", announcement = true, ids = new { imdb = soonId } }))
            .Body.GetProperty("mediaId").GetGuid();
        Assert.Equal(204, (await SaveAsync(soon)).Status);
        await ChangeAsync(admin, soon, null, new { field = "hidden", value = true });
        var entry = await EntryAsync(soon);
        Assert.Equal((true, $"Zapowiedź {tag}", 0), (entry.GetProperty("isHidden").GetBoolean(), entry.GetProperty("title").GetString(), entry.GetProperty("serverCount").GetInt32()));
        Assert.Empty(await TitlesAsync(owner, $"q={tag}"));
        Assert.Equal(404, (await owner.GetAsync($"/api/movies/{soon}")).Status);
        Assert.Equal(404, (await SaveAsync(soon)).Status);

        // Pojawia się na serwerze: ten sam wpis znów działa i jest dostępny.
        await first.FullAsync(Film(first, "s", $"Z importu {tag}", soonId), Film(first, "a", $"Pierwszy {tag}", imdb));
        await DrainAsync();
        entry = await EntryAsync(soon, "available=true");
        Assert.Equal((false, 1), (entry.GetProperty("isHidden").GetBoolean(), entry.GetProperty("serverCount").GetInt32()));

        // Rozdzielenie: wpis zostaje przy pierwotnym filmie, a nowy film nie trafia na listę sam.
        await second.FullAsync(second.Movie("b", $"Drugi {tag}", imdb, foreign));
        await DrainAsync();
        var original = await MediaAsync(second, "b");
        await SaveAsync(original);
        Assert.Equal(2, (await EntryAsync(original)).GetProperty("serverCount").GetInt32());
        var source = (await admin.GetAsync($"/api/admin/movies/{original}")).Body.GetProperty("sources").EnumerateArray()
            .Single(source => source.GetProperty("instanceId").GetGuid() == second.InstanceId).GetProperty("key").GetString()!;
        var separated = await DecideAsync(admin, second, source, "create", new { title = $"Drugi film {tag}", language = "pl", ids = new { tmdb = foreign } });
        Assert.Equal(1, (await EntryAsync(original)).GetProperty("serverCount").GetInt32());
        Assert.Equal(JsonValueKind.Undefined, (await EntryAsync(separated)).ValueKind);

        // Nowy film zapisany osobno, po cofnięciu rozdzielenia jest ukryty, ale nadal na liście.
        await SaveAsync(separated);
        await UndoAsync(admin, separated, "decision");
        Assert.True((await EntryAsync(separated)).GetProperty("isHidden").GetBoolean());
        Assert.Equal(2, (await EntryAsync(original)).GetProperty("serverCount").GetInt32());
    }
}
