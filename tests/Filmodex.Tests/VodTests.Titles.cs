using System.Text.Json;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Tytuły w języku portalu, wybór użytkownika i wersje z TMDB.</summary>
public sealed partial class VodTests
{
    /// <summary>Odpowiedź o tytule tak, jak podaje ją TMDB: bez angielskiego główny tytuł jest oryginalny, a brak tłumaczenia to pusty tekst.</summary>
    private static string Named(int id, string original, string language, string? pl, string? en, bool isSeries = false)
    {
        var name = isSeries ? "name" : "title";
        object Entry(string code, string? title) => new { iso_639_1 = code, data = new Dictionary<string, string> { [name] = title ?? "", ["overview"] = "Opis" } };
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["id"] = id, [name] = language == "en" ? original : en ?? original, ["original_" + name] = original, ["original_language"] = language,
            ["translations"] = new { translations = new[] { Entry("pl", pl), Entry("en", en), Entry("de", "Deutsch") } }, ["watch/providers"] = new { results = new { } },
        });
    }

    /// <summary>Film z serwera z dowolnym tytułem oryginalnym albo bez niego.</summary>
    private object Sent(string copy, int tmdb, string title, string? original, string? language = "pl", string type = "movie") => new
    {
        copyId = Syncer.CopyId(copy), libraryId = _syncer.Library, type, title, originalTitle = original, metadataLanguage = language, year = 2000, providerIds = new { tmdb = $"{tmdb}" },
    };

    /// <summary>Tytuł na stronie po polsku i po angielsku, a potem prawdziwe wersje: polska, angielska i oryginalna.</summary>
    private async Task<string> ShownAsync(string copy) => (string)(await SqlAsync($"SELECT concat_ws(' | ', pl, en, coalesce(own_pl, '-'), coalesce(own_en, '-'), coalesce(original_title, '-')) FROM catalog.shown_titles WHERE media_id = '{await MediaAsync(copy)}'"))!;
    private static Task<Reply> ChooseAsync(Browser browser, params string[]? order) => browser.SendAsync(HttpMethod.Put, "/api/account/titles", new { order, language = "pl" });
    private static async Task<string> ListAsync(Browser browser, string lang, string query = "sort=title") =>
        string.Join(", ", Items((await browser.GetAsync($"/api/movies?lang={lang}&type=all&{query}")).Body, "movies").Select(movie => movie.GetProperty("title").GetString()));

    [Theory]
    [InlineData("pl", "Polski", "English", "Français", "Polski")]
    [InlineData("en", "Polski", "English", "Français", "English")]
    // Sześć kolejności użytkownika: pierwsza wersja, która istnieje, a oryginalna w każdym alfabecie.
    [InlineData("pl,en,original", "Polski", "English", "千と千尋の神隠し", "Polski")]
    [InlineData("pl,original,en", "Polski", "English", "千と千尋の神隠し", "Polski")]
    [InlineData("en,pl,original", "Polski", "English", "千と千尋の神隠し", "English")]
    [InlineData("en,original,pl", "Polski", "English", "千と千尋の神隠し", "English")]
    [InlineData("original,pl,en", "Polski", "English", "千と千尋の神隠し", "千と千尋の神隠し")]
    [InlineData("original,en,pl", "Polski", "English", "千と千尋の神隠し", "千と千尋の神隠し")]
    [InlineData("pl,en,original", null, "English", "Français", "English")]
    [InlineData("pl,original,en", null, "English", "Сталкер", "Сталкер")]
    [InlineData("en,pl,original", "Polski", null, "Français", "Polski")]
    [InlineData("en,original,pl", "Polski", null, "Français", "Français")]
    [InlineData("original,pl,en", "Polski", "English", null, "Polski")]
    [InlineData("original,en,pl", "Polski", "English", null, "English")]
    [InlineData("pl,en,original", null, null, "Сталкер", "Сталкер")]
    [InlineData("en,original,pl", null, null, null, "Inny")]
    // Bez wybranej wersji: oryginał alfabetem łacińskim, a z innego alfabetu angielski.
    [InlineData("pl", null, "English", "Ça ira – 1917 …", "Ça ira – 1917 …")]
    [InlineData("pl", null, "English", "千と千尋の神隠し", "English")]
    [InlineData("pl", null, "English", "Сталкер", "English")]
    [InlineData("pl", null, "English", "기생충", "English")]
    [InlineData("pl", null, "English", "π", "English")]
    [InlineData("en", "Polski", null, "Français", "Français")]
    [InlineData("en", "Polski", null, "Сталкер", "Polski")]
    // Inny alfabet jest na samym końcu, ale zawsze coś jest.
    [InlineData("en", null, null, "Сталкер", "Inny")]
    [InlineData("pl", null, null, null, "Inny")]
    [InlineData("pl", null, "English", "1917", "1917")]
    public async Task Wybor_wersji_tytulu(string wanted, string? pl, string? en, string? original, string expected)
    {
        static string Quote(string? value) => value is null ? "NULL" : $"'{value}'";
        var versions = $"{Quote(pl)}, {Quote(en)}, {Quote(original)}";
        Assert.Equal(expected, await SqlAsync($"SELECT catalog.best_title('{wanted}', {versions}, 'Inny')"));
        // Długie listy biorą gotowe odpowiedzi, a wynik jest ten sam.
        Assert.Equal(expected, await SqlAsync($"SELECT catalog.title_in('{wanted}', catalog.best_title('pl', {versions}, 'Inny'), catalog.best_title('en', {versions}, 'Inny'), {versions})"));
    }

    [Fact]
    public async Task Tytuly_z_TMDB_przychodza_w_tym_samym_zapytaniu_a_brak_tlumaczenia_nim_nie_jest()
    {
        _answers["/3/movie/1"] = (200, Named(1, "The Example", "en", "Przykład", null));
        _answers["/3/movie/2"] = (200, Named(2, "The Lonely One", "en", null, null));
        _answers["/3/movie/3"] = (200, Named(3, "Polski film", "pl", null, "Polish Film"));
        _answers["/3/movie/4"] = (200, Named(4, "見本", "ja", null, "Sample"));
        _answers["/3/movie/5"] = (200, Named(5, "L'exemple", "fr", null, null));
        _answers["/3/tv/6"] = (200, Named(6, "Ejemplo", "es", "Serial przykładowy", "The Series", true));
        // Jellyfin po polsku: tam, gdzie nie ma polskiego tytułu, podał oryginalny.
        await ImportSeenAsync(Sent("a", 1, "Przykład", "The Example"), Sent("b", 2, "The Lonely One", "The Lonely One"), Sent("c", 3, "Polski film", "Polski film"), Sent("d", 4, "見本", "見本"),
            Sent("e", 5, "L'exemple", "L'exemple"), Sent("f", 6, "Serial przykładowy", "Ejemplo", type: "series"));
        // Zanim portal zapyta TMDB, zna tylko tytuł z serwera i oryginalny.
        Assert.Equal("Przykład | The Example | Przykład | - | The Example", await ShownAsync("a"));
        await EnableAsync();
        await DrainAsync();
        Assert.Equal(["/3/movie/1", "/3/movie/2", "/3/movie/3", "/3/movie/4", "/3/movie/5", "/3/tv/6"], _requests.Select(request => request.Split(' ', '?')[1]).Order());
        Assert.All(_requests, request => Assert.Contains(",translations,", request));

        Assert.Equal("Przykład | The Example | Przykład | The Example | The Example", await ShownAsync("a"));
        Assert.Equal("The Lonely One | The Lonely One | - | The Lonely One | The Lonely One", await ShownAsync("b"));
        Assert.Equal("Polski film | Polish Film | Polski film | Polish Film | Polski film", await ShownAsync("c"));
        Assert.Equal("Sample | Sample | - | Sample | 見本", await ShownAsync("d"));
        Assert.Equal("L'exemple | L'exemple | - | - | L'exemple", await ShownAsync("e"));
        Assert.Equal("Serial przykładowy | The Series | Serial przykładowy | The Series | Ejemplo", await ShownAsync("f"));
        // Zapisane są tylko prawdziwe wersje.
        Assert.Equal("1 en The Example,1 original The Example,1 pl Przykład,2 en The Lonely One,2 original The Lonely One,3 en Polish Film,3 original Polski film,3 pl Polski film,4 en Sample,4 original 見本,5 original L'exemple",
            await SqlAsync("SELECT string_agg(e.value || ' ' || n.kind || ' ' || n.title, ',' ORDER BY e.value, n.kind) FROM catalog.tmdb_names n JOIN catalog.external_ids e USING (media_id) WHERE e.type = 'movie'"));
    }

    [Fact]
    public async Task Tytul_jest_z_TMDB_a_z_serwera_tylko_bez_niego_i_moderator_ma_pierwszenstwo()
    {
        foreach (var id in Enumerable.Range(1, 5)) _answers[$"/3/movie/{id}"] = (200, Named(id, "Le Exemple", "fr", "Przykład", "The Example"));
        _answers["/3/movie/7"] = (200, Named(7, "Сталкер", "ru", null, null));
        await ImportSeenAsync(Sent("a", 1, "the example!", "Le Exemple"), Sent("b", 2, "Mój przykład", "Inny oryginał"), Sent("c", 3, "Exemple.1080p", null), Sent("d", 4, "Mein Beispiel", "Le Exemple", "de"),
            Sent("e", 5, "Przykład", "Le Exemple"), Sent("f", 404, "Nieznany w TMDB", "Unknown"), Sent("g", 7, "Stalker", "Stalker"), _syncer.Movie("h", "Bez numeru", "tt7654321"));
        await EnableAsync();
        await DrainAsync();
        foreach (var copy in new[] { "a", "b", "c", "d" }) Assert.Equal("Przykład | The Example | Przykład | The Example | Le Exemple", await ShownAsync(copy));
        // TMDB zna tylko oryginał, więc on jest tytułem, a nie nazwa z serwera.
        Assert.Equal("Сталкер | Сталкер | - | - | Сталкер", await ShownAsync("g"));
        // Tego TMDB nie zna, więc zostaje nazwa z serwera.
        Assert.Equal("Nieznany w TMDB | Unknown | Nieznany w TMDB | - | Unknown", await ShownAsync("f"));
        Assert.StartsWith("Bez numeru | ", await ShownAsync("h"));

        // Moderator zmienia tylko tę wersję, którą wpisał, a po cofnięciu wraca poprzednia.
        var media = await MediaAsync("e");
        async Task EditAsync(object change) => Assert.Equal(204, (await _admin.PostAsync($"/api/admin/movies/{media}/changes", new { changes = new[] { change } })).Status);
        await EditAsync(new { field = "title", language = "en", value = "Moderator's" });
        await EditAsync(new { field = "title", language = "pl", value = "Moderatora" });
        await EditAsync(new { field = "originalTitle", value = "Du modérateur" });
        Assert.Equal("Moderatora | Moderator's | Moderatora | Moderator's | Du modérateur", await ShownAsync("e"));
        // Następna synchronizacja i odświeżenie TMDB tego nie ruszają.
        await ChangeAsync(_syncer, Sent("e", 5, "Przykład z serwera", "Le Exemple"));
        await AgeAsync("next_check_at = now() - interval '1 second'");
        await DrainAsync();
        Assert.Equal("Moderatora | Moderator's | Moderatora | Moderator's | Du modérateur", await ShownAsync("e"));
        await EditAsync(new { field = "title", language = "en", value = (string?)null });
        Assert.StartsWith("Moderatora | The Example | ", await ShownAsync("e"));
    }

    [Fact]
    public async Task Wersje_znikaja_z_TMDB_z_innym_numerem_i_ze_starymi_danymi()
    {
        _answers["/3/movie/1"] = (200, Named(1, "The Example", "en", "Przykład", null));
        _answers["/3/movie/2"] = (200, Named(2, "Another", "en", "Inny", null));
        await ImportSeenAsync(Sent("a", 1, "The Example", "The Example"));
        await EnableAsync();
        await DrainAsync();
        const string all = "Przykład | The Example | Przykład | The Example | The Example", server = "The Example | The Example | The Example | - | The Example";
        Assert.Equal(all, await ShownAsync("a"));
        // Wyłączone TMDB: jego tytułu nie widać i nie da się po nim znaleźć, a po włączeniu wraca bez pytania.
        Assert.Equal(204, (await SaveAsync(false)).Status);
        Assert.Equal((server, 0), (await ShownAsync("a"), await CountAsync("q=przyklad&lang=pl")));
        _requests.Clear();
        Assert.Equal(204, (await SaveAsync()).Status);
        Assert.Equal((all, 1, 0), (await ShownAsync("a"), await CountAsync("q=przyklad&lang=pl"), _requests.Count));
        // Inny numer to inny film.
        Assert.Equal(204, (await _admin.PostAsync($"/api/admin/movies/{await MediaAsync("a")}/changes", new { changes = new[] { new { field = "tmdb", value = "2" } } })).Status);
        Assert.Equal(server, await ShownAsync("a"));
        await SqlAsync("UPDATE catalog.vod_checks SET next_check_at = now()");
        await SqlAsync("INSERT INTO catalog.tmdb_queue (media_id, priority) SELECT media_id, 1 FROM catalog.media ON CONFLICT DO NOTHING");
        await DrainAsync();
        Assert.StartsWith("Inny | ", await ShownAsync("a"));
        // Sprzątanie usunęło stare dane.
        await SqlAsync("DELETE FROM catalog.vod_checks");
        await SqlAsync("SELECT catalog.tidy_names(NULL)");
        Assert.Equal((server, 0L), (await ShownAsync("a"), await SqlAsync("SELECT count(*) FROM catalog.tmdb_names")));
    }

    [Fact]
    public async Task Wybor_dziala_wszedzie_tak_samo_a_szukanie_zna_kazda_wersje()
    {
        _answers["/3/movie/1"] = (200, Named(1, "Zorro original", "es", "Alfa", "Middle"));
        _answers["/3/movie/2"] = (200, Named(2, "Barco original", "es", "Omega", "Beta"));
        await ImportSeenAsync(Sent("a", 1, "Alfa", "Zorro original"), Sent("b", 2, "Omega", "Barco original"));
        await EnableAsync();
        await DrainAsync();
        var (ola, id) = await ViewerAsync(_syncer);
        var (jan, _) = await ViewerAsync(_syncer);
        Assert.Equal(JsonValueKind.Null, (await ola.GetAsync("/api/account/titles")).Body.GetProperty("order").ValueKind);
        // Kolejność idzie za tytułem, który widać.
        Assert.Equal(("Alfa, Omega", "Beta, Middle"), (await ListAsync(ola, "pl"), await ListAsync(ola, "en")));
        foreach (var bad in new[] { Array.Empty<string>(), ["de"], ["pl", "en"], ["pl", "pl", "en"], ["pl", "en", "original", "pl"], ["pl", "en", "Original"] }) Assert.Equal(422, (await ChooseAsync(ola, bad)).Status);
        // Inny język strony niż polski to angielski.
        Assert.Equal("Beta, Middle", await ListAsync(ola, "de"));
        Assert.Equal(204, (await ChooseAsync(ola, "original", "pl", "en")).Status);
        Assert.Equal(("Barco original, Zorro original", "Barco original, Zorro original"), (await ListAsync(ola, "pl"), await ListAsync(ola, "en")));
        Assert.Equal("original,pl,en", string.Join(',', Items((await ola.GetAsync("/api/account/titles")).Body, "order").Select(version => version.GetString())));
        // Ustawienie jest przy koncie, więc nie dotyczy nikogo innego.
        Assert.Equal("Alfa, Omega", await ListAsync(jan, "pl"));

        var (media, link) = (await MediaAsync("a"), "");
        await CopiesSqlAsync("UPDATE availability.copies SET arrived_at = now()");
        var letter = await UserSqlAsync($$"""
            WITH n AS (INSERT INTO user_data.newsletters (titles, since, until) VALUES ('{{{media}}}', now() - interval '1 hour', now() + interval '1 hour') RETURNING newsletter_id)
            INSERT INTO user_data.newsletter_mails (newsletter_id, user_id) SELECT newsletter_id, '{{id}}' FROM n RETURNING mail_id
            """);
        async Task SeesAsync(string title, string? original)
        {
            var details = (await ola.GetAsync($"/api/movies/{media}?lang=pl")).Body;
            Assert.Equal((title, original), (details.GetProperty("title").GetString(), details.GetProperty("originalTitle").GetString()));
            foreach (var typed in new[] { "alfa", "middle", "zorro" })
            {
                Assert.Equal(title, await ListAsync(ola, "pl", $"q={typed}"));
                Assert.Equal(title, (await ola.GetAsync($"/api/movies/suggest?lang=pl&q={typed}")).Body.GetProperty("movies")[0].GetProperty("title").GetString());
            }

            Assert.Contains($"\"{title}\"", (await ola.GetAsync("/api/home?lang=pl")).Body.GetRawText());
            Assert.Contains($"\"{title}\"", (await ola.GetAsync("/api/watchlist?lang=pl")).Body.GetRawText());
            Assert.Contains($"\"{title}\"", (await ola.GetAsync("/api/tracking?lang=pl")).Body.GetRawText());
            Assert.Contains($"\"{title}\"", (await ola.GetAsync($"/api/calendar?from={Day(0)}&to={Day(20)}&lang=pl")).Body.GetRawText());
            Assert.Equal(title, (await ola.GetAsync("/api/stats?lang=pl")).Body.GetProperty("longest").GetProperty("title").GetString());
            Assert.Contains($"SUMMARY:{title}", await _api.Http.GetStringAsync(new Uri(_api.Address, new Uri(link).PathAndQuery), Cancel));
            // Obie kolumny są już według wyboru, więc mail w każdym języku ma ten sam tytuł.
            await UserSqlAsync("DELETE FROM user_data.notices");
            await UserSqlAsync($"INSERT INTO user_data.notices (user_id, kind, media_id, batch) VALUES ('{id}', 'premiere', '{media}', gen_random_uuid())");
            Assert.Equal(title, await UserSqlAsync($"SELECT title_pl FROM user_data.notice_rows('{id}')"));
            Assert.Equal(title, await CopiesSqlAsync($"SELECT title_pl FROM availability.newsletter_titles('{letter}')"));
            Assert.Contains($"\"{title}\"", (await ola.GetAsync("/api/notices?lang=pl")).Body.GetRawText());
        }

        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Put, "/api/watchlist", new { mediaId = media, saved = true })).Status);
        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Put, "/api/ratings", new { mediaId = media, value = 9 })).Status);
        await SqlAsync($"INSERT INTO catalog.premieres (media_id, kind, country, season, episode, day, year) VALUES ('{media}', 'digital', 'PL', 0, 0, '{Day(5)}', {Day(5)[..4]})");
        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Put, "/api/tracking", new { mediaId = media, kinds = new[] { "digital", "cinema" }, server = true })).Status);
        await SqlAsync("UPDATE catalog.media SET runtime_minutes = 100");
        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Put, "/api/history", new { mediaId = media, watched = true })).Status);
        link = (await ola.PostAsync("/api/tracking/link", new { })).Body.GetProperty("url").GetString()!;
        await SeesAsync("Zorro original", "Zorro original");
        Assert.Equal(204, (await ChooseAsync(ola, "en", "pl", "original")).Status);
        await SeesAsync("Middle", "Zorro original");
        Assert.Equal(204, (await ChooseAsync(ola, null)).Status);
        await SeesAsync("Alfa", "Zorro original");

        // Moderator widzi tytuły tak jak w reszcie portalu, a szukać może po każdej wersji.
        Assert.Equal(204, (await ChooseAsync(_admin, "en", "original", "pl")).Status);
        Assert.Equal("Middle", (await _admin.GetAsync("/api/admin/movies?query=alfa")).Body[0].GetProperty("title").GetString());
        Assert.Equal("Middle", (await _admin.GetAsync("/api/admin/movies?query=middle")).Body[0].GetProperty("title").GetString());
    }

    [Fact]
    public async Task Nazwe_z_serwera_widzi_tylko_kto_ma_do_niego_dostep_a_szukac_moze_kazdy()
    {
        _answers["/3/movie/1"] = (200, Named(1, "The Example", "en", "Przykład", null));
        _answers["/3/movie/2"] = (200, Named(2, "The Same", "en", "Taki sam", null));
        _answers["/3/tv/3"] = (200, Named(3, "The Series", "en", "Serial z TMDB", null, true));
        await ImportSeenAsync(Sent("a", 1, "Prywatna nazwa", "The Example"), Sent("a2", 1, "Druga nazwa", "The Example"), Sent("a3", 1, "PRZYKŁAD!", "The Example"), Sent("b", 2, "taki SAM", "The Same"),
            Series("s", tmdb: "3"), Episode("s1", "s", 1, 1), Episode("s2", "s", 1, 2));
        await EnableAsync();
        await DrainAsync();
        var (ola, _) = await ViewerAsync(_syncer);
        var (obcy, _) = await ViewerAsync();
        async Task<string> OnServersAsync(Browser browser, string copy) => string.Join(" / ", Items(await DetailsAsync(browser, await MediaAsync(copy)), "servers").Select(server => string.Join(", ", Items(server, "titles").Select(title => title.GetString()))));
        Assert.Equal(("Druga nazwa, Prywatna nazwa", "", "Serial s"), (await OnServersAsync(ola, "a"), await OnServersAsync(ola, "b"), await OnServersAsync(ola, "s")));
        // Kto woli tytuł oryginalny, widzi też polską nazwę z serwera, bo jest inna niż na górze strony.
        Assert.Equal(204, (await ChooseAsync(ola, "original", "en", "pl")).Status);
        Assert.Equal(("Druga nazwa, Prywatna nazwa, PRZYKŁAD!", "taki SAM"), (await OnServersAsync(ola, "a"), await OnServersAsync(ola, "b")));

        // Bez dostępu: film da się znaleźć po każdej nazwie, ale odpowiedź żadnej z nich nie zawiera.
        Assert.Equal("Przykład", await ListAsync(obcy, "pl", "q=prywatna nazwa"));
        foreach (var path in new[] { $"/api/movies/{await MediaAsync("a")}?lang=pl", "/api/movies?lang=pl&type=all", "/api/movies?lang=pl&q=prywatn", "/api/movies/suggest?lang=pl&q=prywatn", "/api/movies/rescue?lang=pl&q=prywatma", $"/api/movies/{await MediaAsync("s")}?lang=pl", $"/api/movies/{await MediaAsync("a")}/mine?lang=pl" })
        {
            var reply = await obcy.GetAsync(path);
            Assert.True(reply.Status == 200, path);
            foreach (var secret in new[] { "rywatna nazwa", "Druga nazwa", "PRZYKŁAD", "Serial s\"" }) Assert.DoesNotContain(secret, reply.Body.GetRawText());
        }
    }

    [Fact]
    public async Task Prosba_i_kolekcja_nie_zapisuja_tytulu_zastepczego_jako_polskiego()
    {
        // Po polsku TMDB podaje tytuł oryginalny, bo tłumaczenia nie ma.
        _answers["/3/movie/700?pl-PL"] = (200, """{"id":700,"title":"見本","original_title":"見本","original_language":"ja","release_date":"2001-01-01","translations":{"translations":[{"iso_639_1":"pl","data":{"title":""}},{"iso_639_1":"en","data":{"title":"Sample"}}]}}""");
        await ImportSeenAsync(_syncer.Movie("mam", "Mam", tmdb: "1"));
        await EnableAsync();
        var (ola, _) = await ViewerAsync(_syncer);
        var card = await CardAsync(ola, Link(700));
        Assert.Equal("Sample", card.GetProperty("title").GetProperty("title").GetString());
        Assert.Equal("- Sample 見本", await SqlAsync("SELECT coalesce(title_pl, '-') || ' ' || title_en || ' ' || original_title FROM catalog.asked_titles WHERE tmdb_id = 700"));
        Assert.Equal(204, (await ChooseAsync(ola, "original", "pl", "en")).Status);
        await AskForAsync(ola, 700);
        Assert.Equal("見本", await NamesAsync(ola, "q=sample"));
        Assert.Contains("見本", (await ola.GetAsync("/api/requests?lang=pl")).Body.GetRawText());
    }
}
