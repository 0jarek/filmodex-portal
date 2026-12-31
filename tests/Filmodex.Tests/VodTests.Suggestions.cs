using System.Text.Json;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Podpowiedzi „co obejrzeć” od zapisu sygnału do odpowiedzi API. Samo układanie sprawdza TasteTests.</summary>
public sealed partial class VodTests
{
    private object Film(string copy, string title, string genre, string country, string director, int year = 1995, Syncer? server = null) => (server ?? _syncer).Movie(copy, title, tmdb: $"{Math.Abs(copy.GetHashCode()) % 900_000 + 1000}", year: year,
        extended: new { genres = new[] { genre }, countries = new[] { country }, people = new[] { new { name = director, role = "director" } } });

    private async Task<Syncer> SuggestionCatalogAsync()
    {
        await _admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { fields = new[] { "people", "genres", "countries" } });
        await ImportSeenAsync([
            .. Enumerable.Range(1, 5).Select(number => Film($"kf{number}", $"Komedia francuska {number}", "Komedia", "Francja", $"Reżyser {number}")),
            .. Enumerable.Range(1, 5).Select(number => Film($"hu{number}", $"Horror {number}", "Horror", "Stany Zjednoczone", $"Mistrz {number}", 1985)),
            .. Enumerable.Range(1, 5).Select(number => Film($"wp{number}", $"Western {number}", "Western", "Polska", $"Kowboj {number}", 1975)),
            Film("n1", "Nowak pierwszy", "Dramat", "Włochy", "Nowak", 2005), Film("n2", "Nowak drugi", "Komedia", "Polska", "Nowak", 2015),
        ]);
        var foreign = await Syncer.CreateAsync(_api, _admin);
        await foreign.FullAsync(Film("obcy", "Komedia z cudzego serwera", "Komedia", "Francja", "Reżyser 9", server: foreign));
        await ProcessAsync();
        return foreign;
    }

    private static async Task<JsonElement> SuggestedAsync(Browser browser, string query = "type=movie")
    {
        var reply = await browser.GetAsync($"/api/suggestions?lang=pl&{query}");
        Assert.Equal(200, reply.Status);
        return reply.Body;
    }

    private static string StateOf(JsonElement body) => body.GetProperty("state").GetString()!;
    private static string[] TitlesIn(JsonElement body, string group) => body.TryGetProperty(group, out var items) ? [.. items.EnumerateArray().Select(item => (item.TryGetProperty("movie", out var movie) ? movie : item).GetProperty("title").GetString()!)] : [];
    private static Task<Reply> TasteAsync(Browser browser, Guid media, string? kind) => browser.SendAsync(HttpMethod.Put, "/api/suggestions/marks", new { mediaId = media, kind });
    private static Task<Reply> SwitchAsync(Browser browser, bool enabled) => browser.SendAsync(HttpMethod.Put, "/api/suggestions/settings", new { enabled });
    private static async Task RateAsync(Browser browser, Guid media, int? value) => Assert.Equal(204, (await browser.SendAsync(HttpMethod.Put, "/api/ratings", new { mediaId = media, value })).Status);
    private static async Task WatchAsync(Browser browser, Guid media) => Assert.Equal(204, (await browser.SendAsync(HttpMethod.Put, "/api/history", new { mediaId = media, watched = true })).Status);
    private static async Task<JsonElement> HomeAsync(Browser browser) => (await browser.GetAsync("/api/home?lang=pl")).Body.GetProperty("suggestions");

    [Fact]
    public async Task Podpowiedzi_kazdego_sa_tylko_jego()
    {
        await SuggestionCatalogAsync();
        var (ola, olaId) = await ViewerAsync(_syncer);
        var (jan, _) = await ViewerAsync(_syncer);
        var (keeper, _) = await PersonAsync(false, _syncer.InstanceId);
        foreach (var browser in new[] { jan, _admin, keeper }) Assert.Equal("new", StateOf(await SuggestedAsync(browser)));
        var others = new Dictionary<Browser, string>();
        foreach (var browser in new[] { jan, _admin, keeper }) others[browser] = (await SuggestedAsync(browser)).GetRawText() + (await HomeAsync(browser)).GetRawText() + (await browser.GetAsync("/api/suggestions/settings")).Body.GetRawText();
        var audit = await _database.RunAsync(DbRole.Identity, "SELECT count(*) FROM identity.audit");

        await RateAsync(ola, await MediaAsync("n1"), 9);
        await WatchAsync(ola, await MediaAsync("kf1"));
        await WatchAsync(ola, await MediaAsync("kf2"));
        Assert.Equal(204, (await TasteAsync(ola, await MediaAsync("kf3"), "no")).Status);
        // Trzy lubiane tytuły to jeszcze za mało, więc obok wyraźnie podobnych są najlepiej oceniane, pod własną nazwą.
        var body = await SuggestedAsync(ola);
        Assert.Equal("few", StateOf(body));
        Assert.NotEmpty(TitlesIn(body, "best"));
        Assert.Empty(TitlesIn(body, "best").Intersect(TitlesIn(body, "here").Concat(TitlesIn(body, "outside"))));
        var here = TitlesIn(body, "here");
        Assert.Contains("Nowak drugi", here);
        Assert.Contains("Komedia francuska 4", here);
        // Obejrzanych, ocenionych i ukrytych nie ma, a tytuł z cudzego serwera jest tylko w grupie do prośby i nie mówi, czyj jest.
        Assert.DoesNotContain(here, title => title is "Nowak pierwszy" or "Komedia francuska 1" or "Komedia francuska 2" or "Komedia francuska 3" or "Komedia z cudzego serwera");
        Assert.Equal(["Komedia z cudzego serwera"], TitlesIn(body, "outside"));
        var outside = body.GetProperty("outside")[0].GetProperty("movie");
        Assert.Equal((0, "can", JsonValueKind.Null), (Int(outside, "serverCount"), AskOf(outside), outside.GetProperty("best").ValueKind));
        var nowak = body.GetProperty("here").EnumerateArray().Single(item => item.GetProperty("movie").GetProperty("title").GetString() == "Nowak drugi").GetProperty("reason");
        Assert.Equal(("because", "Nowak pierwszy", "rated", 9), (nowak.GetProperty("kind").GetString(), nowak.GetProperty("titles")[0].GetProperty("title").GetString(), nowak.GetProperty("titles")[0].GetProperty("signal").GetString(), Int(nowak.GetProperty("titles")[0], "rating")));
        Assert.Equal("Nowak", nowak.GetProperty("links")[0].GetProperty("person").GetProperty("name").GetString());
        // To samo przez cały dzień i na stronie głównej.
        Assert.Equal(body.GetRawText(), (await SuggestedAsync(ola)).GetRawText());
        var home = await HomeAsync(ola);
        Assert.Equal(("few", here[0]), (StateOf(home), TitlesIn(home, "items")[0]));
        Assert.DoesNotContain("Komedia z cudzego serwera", home.GetRawText());

        // Dla pozostałych, także administratorów, nic się nie zmieniło. Numeru osoby nie da się podać.
        foreach (var browser in new[] { jan, _admin, keeper })
        {
            Assert.Equal(others[browser], (await SuggestedAsync(browser)).GetRawText() + (await HomeAsync(browser)).GetRawText() + (await browser.GetAsync("/api/suggestions/settings")).Body.GetRawText());
            foreach (var name in new[] { "userId", "user", "viewer", "id" }) Assert.Equal("new", StateOf(await SuggestedAsync(browser, $"type=movie&{name}={olaId}")));
        }

        // Cudzego oznaczenia nie da się cofnąć.
        Assert.Equal(204, (await TasteAsync(_admin, await MediaAsync("kf3"), null)).Status);
        Assert.Equal(["Komedia francuska 3"], TitlesIn((await ola.GetAsync("/api/suggestions/settings?lang=pl")).Body, "hidden"));
        // Dziennik nic o tym nie wie, a bez logowania nie ma niczego.
        Assert.Equal(audit, await _database.RunAsync(DbRole.Identity, "SELECT count(*) FROM identity.audit"));
        foreach (var path in new[] { "", "/start", "/settings" }) Assert.Equal(401, (int)(await _api.Http.GetAsync(new Uri(_api.Address, "/api/suggestions" + path), Cancel)).StatusCode);

        // Utrata serwera zabiera jego tytuły od razu.
        Assert.Equal(204, (await UnassignAsync(olaId, _syncer)).Status);
        body = await SuggestedAsync(ola);
        Assert.Empty(TitlesIn(body, "here"));
        Assert.Contains("Nowak drugi", TitlesIn(body, "outside"));
        Assert.Empty(TitlesIn(await SuggestedAsync(ola, "type=movie&available=true"), "outside"));
    }

    [Fact]
    public async Task Usuniecie_historii_rozlaczenie_i_wylacznik_dzialaja_od_razu()
    {
        await SuggestionCatalogAsync();
        var (ola, olaId) = await ViewerAsync(_syncer);
        var link = await SyncTests.LinkAsync(ola, _syncer);
        Assert.Equal("1/0/0", await SyncTests.TellAsync(_syncer, link, 1, SyncTests.Seen("kf1", "2026-12-20T20:00:00Z")));
        Assert.Contains("Komedia francuska 1", (await SuggestedAsync(ola)).GetRawText());
        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Delete, "/api/history", null)).Status);
        var body = await SuggestedAsync(ola);
        Assert.Equal("new", StateOf(body));
        // Znów jest zwykłym tytułem, a nie powodem.
        Assert.DoesNotContain("because", body.GetRawText());

        // Ulubione znikają razem z powiązaniem.
        Assert.Equal(200, (await _syncer.SendAsync(Syncer.Post, $"/links/{link}/favorites", new { revision = 1, items = new[] { new { copyId = Syncer.CopyId("n1"), favorite = true } } })).Status);
        Assert.Contains("\"favorite\"", (await SuggestedAsync(ola)).GetRawText());
        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Delete, $"/api/account/links/{link}", null)).Status);
        Assert.Equal("new", StateOf(await SuggestedAsync(ola)));

        // „Nie interesuje mnie” i cofnięcie.
        await RateAsync(ola, await MediaAsync("n1"), 9);
        var media = await MediaAsync("n2");
        Assert.Contains("Nowak drugi", TitlesIn(await SuggestedAsync(ola), "here"));
        await TasteAsync(ola, media, "no");
        Assert.DoesNotContain("Nowak drugi", TitlesIn(await SuggestedAsync(ola), "here"));
        await TasteAsync(ola, media, null);
        Assert.Contains("Nowak drugi", TitlesIn(await SuggestedAsync(ola), "here"));
        Assert.Equal((422, 404), ((await TasteAsync(ola, media, "inne")).Status, (await TasteAsync(ola, Guid.NewGuid(), "no")).Status));

        // Po wyłączeniu nic nie jest liczone, a zaznaczenia znikają z bazy i nie da się dodać nowych.
        await TasteAsync(ola, media, "no");
        Assert.Equal(204, (await SwitchAsync(ola, false)).Status);
        Assert.Equal(0L, await UserSqlAsync($"SELECT count(*) FROM user_data.taste WHERE user_id = '{olaId}'"));
        Assert.Equal("""{"state":"off"}""", (await SuggestedAsync(ola)).GetRawText());
        Assert.Equal("""{"state":"off"}""", (await ola.GetAsync("/api/suggestions/start")).Body.GetRawText());
        Assert.Equal("""{"state":"off","items":[],"best":[]}""", (await HomeAsync(ola)).GetRawText());
        Assert.Equal((409, "suggestions_off"), (await TasteAsync(ola, media, "no")) is var refused ? (refused.Status, refused.ErrorCode) : default);
        Assert.Equal("""{"enabled":false,"hidden":[],"liked":[]}""", (await ola.GetAsync("/api/suggestions/settings")).Body.GetRawText());
        // Wyłącznik nie zmienia tego, kto widzi historię, i odwrotnie.
        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Put, "/api/history/visibility", new { visibility = "everyone" })).Status);
        Assert.Equal("off", StateOf(await SuggestedAsync(ola)));
        await SwitchAsync(ola, true);
        Assert.Contains("Nowak drugi", TitlesIn(await SuggestedAsync(ola), "here"));
        Assert.Equal("everyone", (await ola.GetAsync("/api/history/visibility")).Body.GetProperty("visibility").GetString());
    }

    [Fact]
    public async Task Blad_podpowiedzi_nie_psuje_strony_glownej()
    {
        await SuggestionCatalogAsync();
        var (ola, _) = await ViewerAsync(_syncer);
        await RateAsync(ola, await MediaAsync("kf1"), 9);
        await _database.RunAsync(DbRole.Migrator, "ALTER TABLE user_data.taste RENAME TO taste_away", false);
        try
        {
            var reply = await ola.GetAsync("/api/home?lang=pl");
            Assert.Equal(200, reply.Status);
            Assert.Equal("""{"state":"error","items":[],"best":[]}""", reply.Body.GetProperty("suggestions").GetRawText());
            Assert.True(reply.Body.GetProperty("hasTitles").GetBoolean());
        }
        finally
        {
            await _database.RunAsync(DbRole.Migrator, "ALTER TABLE user_data.taste_away RENAME TO taste", false);
        }

        Assert.Equal("few", StateOf(await HomeAsync(ola)));
    }

    [Fact]
    public async Task Nowa_osoba_dostaje_ranking_i_nowosci_a_wybor_na_start_to_nie_ocena()
    {
        await SuggestionCatalogAsync();
        var (ola, olaId) = await ViewerAsync(_syncer);
        var body = await SuggestedAsync(ola);
        Assert.Equal(("new", 0, 0), (StateOf(body), body.GetProperty("here").GetArrayLength(), body.GetProperty("outside").GetArrayLength()));
        Assert.Equal(17, body.GetProperty("best").GetArrayLength()); // Dwa tytuły Nowaka to jeden wpis.
        Assert.Equal("new", StateOf(await HomeAsync(ola)));

        var start = (await ola.GetAsync("/api/suggestions/start?lang=pl")).Body;
        Assert.Contains("Komedia francuska 1", TitlesIn(start, "movies"));
        await TasteAsync(ola, await MediaAsync("kf1"), "like");
        body = await SuggestedAsync(ola);
        Assert.Equal("few", StateOf(body));
        Assert.Contains("Komedia francuska 2", TitlesIn(body, "here"));
        Assert.DoesNotContain("Komedia francuska 1", TitlesIn(body, "here"));
        Assert.Contains("\"liked\"", body.GetProperty("here")[0].GetRawText());
        start = (await ola.GetAsync("/api/suggestions/start?lang=pl")).Body;
        Assert.Equal(["Komedia francuska 1"], TitlesIn(start, "liked"));
        Assert.DoesNotContain("Komedia francuska 1", TitlesIn(start, "movies"));
        // Ani obejrzany, ani oceniony.
        var mine = (await ola.GetAsync($"/api/movies/{await MediaAsync("kf1")}/mine")).Body;
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null, JsonValueKind.Null, 0), (mine.GetProperty("history").ValueKind, mine.GetProperty("rating").ValueKind, mine.GetProperty("community").ValueKind, Int(mine.GetProperty("people"), "count")));

        // Filtry katalogu zawężają, ale nie zmieniają kolejności.
        Assert.All(TitlesIn(await SuggestedAsync(ola, "type=movie&country=FR"), "here"), title => Assert.StartsWith("Komedia francuska", title));
        Assert.Equal(400, (await ola.GetAsync("/api/suggestions?from=x")).Status);

        // Połączenie dwóch wpisów przenosi zaznaczenie, a usunięty wpis go nie zostawia.
        var (spare, kept) = (Guid.NewGuid(), await MediaAsync("hu1"));
        await SqlAsync($"INSERT INTO catalog.media (media_id, type, from_tmdb, added_by) VALUES ('{spare}', 'movie', true, 'request')");
        await UserSqlAsync($"INSERT INTO user_data.taste (user_id, media_id, kind) VALUES ('{olaId}', '{spare}', 'no')");
        await SqlAsync($"SELECT catalog.absorb('{spare}', '{kept}')");
        Assert.Equal(["Horror 1"], TitlesIn((await ola.GetAsync("/api/suggestions/settings?lang=pl")).Body, "hidden"));
        Assert.Equal(2L, await UserSqlAsync("SELECT count(*) FROM user_data.taste"));
    }

    [Fact]
    public async Task Nastepna_czesc_nowy_sezon_i_dane_z_tmdb_maja_prawdziwe_powody()
    {
        for (var part = 1; part <= 3; part++) _answers[$"/3/movie/{part}"] = (200, Full(part, $"Seria {part}", $"Series {part}", $"199{part}-01-01", collection: 7));
        AnswerCollection(7, (1, "Series 1", "1991-01-01"), (2, "Series 2", "1992-01-01"), (3, "Series 3", "1993-01-01"));
        _answers["/3/tv/9"] = (200, """
            {"id":9,"original_language":"da","created_by":[{"id":501,"name":"Twórca Serialu","profile_path":null}],"watch/providers":{"results":{}},
             "aggregate_credits":{"cast":[],"crew":[{"id":501,"name":"Twórca Serialu","known_for_department":"Writing","jobs":[{"job":"Writer"}],"total_episode_count":3}]}}
            """);
        await ImportSeenAsync([_syncer.Movie("c1", "Seria 1", tmdb: "1", year: 1991), _syncer.Movie("c3", "Seria 3", tmdb: "3", year: 1993), Series("s", tmdb: "9"), Series("t", tmdb: "10"),
            Episode("s11", "s", 1, 1), Episode("s12", "s", 1, 2), Episode("s21", "s", 2, 1), Episode("t11", "t", 1, 1), Episode("t12", "t", 1, 2), Episode("t21", "t", 2, 1), .. Enumerable.Range(20, 10).Select(number => _syncer.Movie($"x{number}", $"Inny {number}", tmdb: $"{number}"))]);
        await EnableAsync();
        await DrainAsync();
        await DrainDetailsAsync();
        await TidyAsync();
        await DrainAsync();
        Assert.Equal(("da", "en"), (await SqlAsync($"SELECT language FROM catalog.original_languages WHERE media_id = '{await MediaAsync("s")}'"), await SqlAsync($"SELECT language FROM catalog.original_languages WHERE media_id = '{await MediaAsync("c1")}'")));
        Assert.Equal("Writer / Creator", await SqlAsync($"SELECT character FROM catalog.credits WHERE media_id = '{await MediaAsync("s")}'"));

        var (ola, _) = await ViewerAsync(_syncer);
        await WatchAsync(ola, await MediaAsync("c1"));
        async Task PartsAsync(string series, params string[] parts) => Assert.Equal(204, (await ola.SendAsync(HttpMethod.Put, "/api/history", new { mediaId = await MediaAsync(series), watched = true, parts })).Status);
        await PartsAsync("s", "1x1", "1x2");
        await PartsAsync("t", "1x1");
        var body = await SuggestedAsync(ola, "type=all");
        // Drugiej części nie ma na serwerach, więc trzecia czeka, a druga jest do poproszenia.
        Assert.DoesNotContain("Seria 3", TitlesIn(body, "here"));
        Assert.Equal("Seria 2", TitlesIn(body, "outside")[0]);
        var next = body.GetProperty("outside")[0].GetProperty("reason");
        Assert.Equal(("next", "Seria 1", "watched"), (next.GetProperty("kind").GetString(), next.GetProperty("titles")[0].GetProperty("title").GetString(), next.GetProperty("titles")[0].GetProperty("signal").GetString()));
        // Serial z niedokończonym sezonem nie ma „nowego sezonu”.
        var season = Assert.Single(body.GetProperty("here").EnumerateArray(), item => item.GetProperty("movie").GetProperty("type").GetString() == "series");
        Assert.Equal(("Serial s", "season", 2, 1), (season.GetProperty("movie").GetProperty("title").GetString(), season.GetProperty("reason").GetProperty("kind").GetString(), Int(season.GetProperty("reason"), "season"), Int(season.GetProperty("reason"), "seenSeason")));
        await PartsAsync("s", "2x1");
        Assert.DoesNotContain("Serial s", TitlesIn(await SuggestedAsync(ola, "type=all"), "here"));
        // Jest już na liście albo ktoś o niego poprosił: nie trzeba go podpowiadać.
        var second = next.GetProperty("titles").GetArrayLength() > 0 ? body.GetProperty("outside")[0].GetProperty("movie").GetProperty("mediaId").GetGuid() : default;
        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Put, "/api/watchlist", new { mediaId = second, saved = true })).Status);
        Assert.DoesNotContain("Seria 2", TitlesIn(await SuggestedAsync(ola, "type=all"), "outside"));
    }
}
