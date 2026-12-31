using System.Text.Json;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Filtry z kilkoma wartościami, ich liczniki i seriale w katalogu.</summary>
public partial class SyncTests
{
    private static object Show(Syncer syncer, string copy, string title, string imdb, string[] genres, string[] countries, string? status = "continuing", string? order = null, string language = "pl") => new
    {
        copyId = Syncer.CopyId(copy), libraryId = syncer.Library, type = "series", title, metadataLanguage = language, year = 2008, endYear = 2013, status, displayOrder = order,
        providerIds = new { imdb }, extended = new { genres, countries, overview = "Opis", people = new[] { new { name = "Aktorka " + title, role = "actor" } } },
    };

    private static object Part(Syncer syncer, string copy, string series, int season, int number, int width = 1920, string[]? audio = null, string[]? subtitles = null, string? title = null, int? height = null) => new
    {
        copyId = Syncer.CopyId(copy), libraryId = syncer.Library, type = "episode", seriesCopyId = Syncer.CopyId(series), seasonNumber = season, episodeNumber = number, title,
        technical = new
        {
            width, height = height ?? width * 9 / 16, videoRange = "SDR", videoCodec = "h264",
            audio = (audio ?? ["pol"]).Select(code => new { language = code, codec = "aac", channels = 2 }), subtitles = (subtitles ?? []).Select(code => new { language = code, codec = "subrip" }),
        },
    };

    /// <summary>Kilka filmów i seriali na dwóch serwerach, tak dobranych, żeby wartości różnie się nakładały.</summary>
    private async Task<(TestApi Api, Browser Admin, Syncer First, Syncer Second, string Tag)> MixedCatalogAsync()
    {
        var (api, admin, first) = await StartAsync();
        var second = await Syncer.CreateAsync(api, admin);
        await admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { fields = AllFields });
        string tag = Word(), shared = Imdb(), show = Imdb();
        await first.FullAsync(
            Film(first, "1", $"A {tag}", shared, 3840, "HDR10", ["pol", "eng"], ["pol"], genres: ["Komedia", "Kryminał"], countries: ["Poland", "France"], rating: 8, runtime: 90),
            Film(first, "2", $"B {tag}", Imdb(), 1920, "SDR", ["eng"], ["pol", "eng"], genres: ["Komedia"], countries: ["France"], rating: 6, runtime: 120),
            Film(first, "3", $"C {tag}", Imdb(), 1280, "SDR", ["fra"], genres: ["Horror", "Komedia"], countries: ["Poland"]),
            Film(first, "4", $"D {tag}", Imdb(), 1920, "SDR", ["pol"], genres: [], countries: []),
            Show(first, "s", $"E {tag}", show, ["Komedia", "Kryminał"], ["Poland"]),
            Part(first, "s1", "s", 1, 1, 1920, ["pol"]), Part(first, "s2", "s", 1, 2, 1280, ["eng"], ["pol"]));
        await second.FullAsync(
            Film(second, "1", $"A {tag}", shared, 1280, "SDR", ["ger"], ["cze"], genres: ["Komedia", "Kryminał"], countries: ["Poland", "France"]),
            Film(second, "5", $"F {tag}", Imdb(), 3840, "SDR", ["ger", "pol"], genres: ["Kryminał"], countries: ["Germany"]),
            Show(second, "s", $"E {tag}", show, ["Komedia"], ["Poland"], "ended"), Part(second, "s1", "s", 1, 1, 3840, ["ger", "pol"]),
            Show(second, "t", $"G {tag}", Imdb(), ["Horror"], ["Germany"], "ended"), Part(second, "t1", "t", 1, 1));
        await DrainAsync();
        await admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { fields = Array.Empty<string>() });
        return (api, admin, first, second, tag);
    }

    [Fact]
    public async Task Gatunek_ma_wspolny_klucz_na_liscie_i_na_stronie_tytulu()
    {
        var (api, admin, _, _, tag) = await MixedCatalogAsync();
        using var _ = api;
        static string Keys(JsonElement title) => string.Join(' ', title.GetProperty("genreKeys").EnumerateArray().Select(key => key.GetString()));

        var movies = (await admin.SendAsync(HttpMethod.Get, $"/api/movies?type=all&q={tag}&sort=title", null)).Body.GetProperty("movies").EnumerateArray().ToList();
        Assert.Equal(["comedy crime", "comedy", "horror comedy", ""], movies.Take(4).Select(Keys));
        Assert.Equal("comedy crime", Keys((await admin.SendAsync(HttpMethod.Get, $"/api/movies/{movies[0].GetProperty("mediaId").GetGuid()}", null)).Body));
    }

    [Fact]
    public async Task Kilka_wartosci_laczy_sie_dowolnie_albo_wszystkie_a_wykluczone_znikaja()
    {
        var (api, admin, first, second, tag) = await MixedCatalogAsync();
        using var _ = api;
        var (one, _) = await ViewerAsync(api, first);
        var (both, _) = await ViewerAsync(api, first, second);
        async Task<string> FindAsync(Browser browser, string query) => string.Concat((await TitlesAsync(browser, $"q={tag}&sort=title&{query}")).Select(title => title[0]));
        string Library(Syncer syncer) => $"library={syncer.InstanceId}.{syncer.Library}";

        foreach (var (query, expected) in new[]
        {
            ("", "ABCDF"), ("type=movie", "ABCDF"), ("type=series", "EG"), ("type=all", "ABCDEFG"), ("type=series&state=ended", "G"), ("type=all&state=continuing", "E"),
            ("country=PL", "AC"), ("country=PL&country=FR", "ABC"), ("country=PL&country=FR&countryMode=any", "ABC"), ("country=PL&country=FR&countryMode=all", "A"), ("country=PL&country=PL", "AC"),
            ("genre=comedy&genre=crime", "ABCF"), ("genre=comedy&genre=crime&genreMode=all", "A"), ("type=all&genre=comedy&genre=crime&genreMode=all", "AE"),
            // Bez gatunku i kraju film nie jest ani horrorem, ani filmem francuskim, więc zostaje.
            ("noGenre=horror", "ABDF"), ("noGenre=horror&noGenre=crime", "BD"), ("noCountry=FR", "CDF"), ("genre=comedy&noGenre=horror&noCountry=DE", "AB"), ("type=all&noGenre=horror&country=PL", "AE"),
            ("genre=&country=&resolution=&sort=&type=", "ABCDF"), // Puste wartości ze starych linków.
        }) Assert.Equal((query, expected), (query, await FindAsync(admin, query)));
        foreach (var (query, small, full) in new[]
        {
            ("resolution=4K&resolution=720p", "AC", "ACF"), ("audio=pol&audio=fra", "ACD", "ACDF"), ("audio=pol&audio=eng&audioMode=all", "A", "A"), ("audio=deu&audio=pol&audioMode=all", "", "F"),
            ("audio=ger&audio=pol&audioMode=all", "", "F"), ("subtitles=pol&subtitles=eng", "AB", "AB"), ("subtitles=pol&subtitles=eng&subtitlesMode=all", "B", "B"),
            // Dowolna jakość i język, ale w tym samym pliku.
            ("resolution=720p&resolution=1080p&audio=pol", "D", "D"),
            ("type=series&resolution=720p&audio=eng", "E", "E"), ("type=series&resolution=1080p&audio=eng", "", ""), ("type=series&resolution=4K", "", "E"),
            (Library(first) + "&" + Library(second), "ABCD", "ABCDF"), (Library(second), "", "AF"),
        })
        {
            Assert.Equal((query, small), (query, await FindAsync(one, query)));
            Assert.Equal((query, full), (query, await FindAsync(both, query)));
        }
    }

    [Fact]
    public async Task Licznik_mowi_ile_tytulow_da_wybranie_wartosci()
    {
        var (api, admin, first, second, tag) = await MixedCatalogAsync();
        using var _ = api;
        var (one, _) = await ViewerAsync(api, first);
        var (both, _) = await ViewerAsync(api, first, second);
        var (nobody, _) = await ViewerAsync(api);
        // Parametr, pole odpowiedzi, wykluczenie i czy da się wymagać wszystkich wartości.
        (string Name, string List, string? Without, bool CanAll)[] filters =
            [("genre", "genres", "noGenre", true), ("country", "countries", "noCountry", true), ("resolution", "resolutions", null, false), ("audio", "audio", null, true), ("subtitles", "subtitles", null, true), ("library", "libraries", null, false)];
        string[] active =
        [
            "", "type=all", "type=series", "genre=comedy", "genre=comedy&country=PL", "genre=comedy&genre=crime&genreMode=all&type=all", "noGenre=horror&type=all", "genre=comedy&noGenre=horror&noGenre=crime",
            "country=PL&country=FR&countryMode=all", "noCountry=FR&type=all", "audio=pol", "audio=pol&audioMode=all&type=all", "audio=pol&resolution=4K&type=all", "subtitles=pol&audio=eng&subtitlesMode=all", "available=true",
            "hdr=true&genre=crime", "type=all&state=ended", "type=series&state=continuing&audio=deu", "resolution=720p&resolution=4K&genre=comedy&country=PL&type=all", "rating=7&to=2000", "runtime=100&audio=pol&audio=eng&audioMode=all",
            $"library={first.InstanceId}.{first.Library}&type=all", $"library={second.InstanceId}.{second.Library}&genre=comedy&type=all", "resolution=SD",
        ];
        var greyed = 0;
        // Limit szukania liczy pamięć jednej repliki, a tu zapytań jest ponad tysiąc.
        TestApi? replica = null;
        var asked = 0;
        Task<Reply> AskAsync(Browser browser, string path)
        {
            if (asked++ % 100 == 0)
            {
                // Zapytania idą po kolei, więc poprzednia replika jest już wolna i oddaje połączenia z bazą.
                replica?.Dispose();
                replica = new TestApi(database);
            }

            return browser.At(replica!).GetAsync(path);
        }
        foreach (var browser in new[] { nobody, one, both })
            foreach (var query in active)
            {
                async Task<int> TotalAsync(IEnumerable<string> parts) => (await AskAsync(browser, $"/api/movies?q={tag}&{string.Join('&', parts)}")).Body.GetProperty("total").GetInt32();
                var options = (await AskAsync(browser, $"/api/movies/filters?types=true&q={tag}&{query}")).Body;
                var parts = query.Split('&');
                foreach (var type in new[] { "movie", "series" })
                    Assert.Equal((query, type, options.GetProperty("types").GetProperty(type).GetInt32()), (query, type, await TotalAsync(parts.Where(part => !part.StartsWith("type=")).Append("type=" + type))));
                foreach (var (name, list, without, canAll) in filters)
                {
                    var isAll = canAll && parts.Contains(name + "Mode=all");
                    foreach (var option in options.GetProperty(list).EnumerateArray())
                    {
                        var value = (option.TryGetProperty("value", out var found) || option.TryGetProperty("key", out found) ? found : option.GetProperty("code")).GetString()!;
                        // Gatunki i kraje innych testów i tak dają zero, a jest ich dużo.
                        if (Count(option, "count") == 0 && value is not ("comedy" or "crime" or "horror" or "PL" or "FR" or "DE") && list is "genres" or "countries") continue;
                        var next = parts.Where(part => (isAll || !part.StartsWith(name + "=")) && part != $"{without}={value}").Append($"{name}={Uri.EscapeDataString(value)}");
                        Assert.Equal((query, name, value, Count(option, "count")), (query, name, value, await TotalAsync(next)));
                        if (Count(option, "count") == 0) greyed++;
                    }
                }
            }

        replica?.Dispose();
        Assert.InRange(greyed, 1, int.MaxValue); // Wartości bez wyników zostają na liście.
        // Cudzych serwerów nie widać ani w wartościach, ani w liczbach.
        var hidden = (await nobody.GetAsync($"/api/movies/filters?type=all&q={tag}")).Body;
        foreach (var list in new[] { "resolutions", "audio", "subtitles", "libraries" }) Assert.Equal(0, hidden.GetProperty(list).GetArrayLength());
        Assert.False(hidden.GetProperty("hdr").GetBoolean());
        var small = (await one.GetAsync("/api/movies/filters?type=all")).Body;
        Assert.DoesNotContain("deu", small.GetProperty("audio").ToString());
        Assert.Equal(["Filmy"], small.GetProperty("libraries").EnumerateArray().Select(library => library.GetProperty("name").GetString()));
        // Lista wartości dotyczy wybranego rodzaju.
        Assert.DoesNotContain("fra", (await one.GetAsync("/api/movies/filters?type=series")).Body.GetProperty("audio").ToString());
    }

    [Fact]
    public async Task Odswiezenie_pasujacych_obejmuje_dokladnie_te_tytuly_co_lista()
    {
        var (api, admin, first, second, tag) = await MixedCatalogAsync();
        using var _ = api;
        var id = await database.RunAsync(DbRole.Identity, $"SELECT user_id FROM identity.users WHERE email = '{TestApi.AdminEmail}'");
        await database.RunAsync(DbRole.Availability, $"INSERT INTO availability.user_assignments (user_id, instance_id, granted_by) SELECT '{id}', i, i FROM unnest('{{{first.InstanceId},{second.InstanceId}}}'::uuid[]) i");
        foreach (var query in new[]
        {
            "type=all", "type=series", "", "type=all&genre=comedy&genre=crime&genreMode=all", "type=all&noGenre=horror&noCountry=FR", "country=PL&country=FR", "type=all&audio=deu&audio=pol&audioMode=all&resolution=4K",
            "type=all&state=ended", $"type=all&library={second.InstanceId}.{second.Library}",
        })
        {
            await database.RunAsync(DbRole.Availability, "DELETE FROM availability.refresh_requests");
            var listed = (await admin.GetAsync($"/api/movies?q={tag}&{query}")).Body.GetProperty("movies").EnumerateArray().Select(movie => movie.GetProperty("mediaId").GetString()!).Order().ToArray();
            Assert.NotEmpty(listed);
            var reply = await admin.PostAsync($"/api/admin/refresh/matching?q={tag}&{query}", new { });
            Assert.Equal((200, listed.Length), (reply.Status, Count(reply.Body, "titles")));
            var asked = (string)(await database.RunAsync(DbRole.Availability, "SELECT coalesce(string_agg(DISTINCT c.media_id::text, ',' ORDER BY c.media_id::text), '') FROM availability.refresh_requests JOIN availability.copies c USING (instance_id, copy_id)"))!;
            Assert.Equal((query, string.Join(',', listed)), (query, asked));
        }
        Assert.Equal(400, (await admin.PostAsync("/api/admin/refresh/matching?genre=a&noGenre=a", new { })).Status);
    }

    [Fact]
    public async Task Zla_wartosc_filtra_daje_blad_a_nie_inne_wyniki()
    {
        var (api, admin, _) = await StartAsync();
        using var _ = api;
        var many = string.Join('&', Enumerable.Range(0, 21).Select(number => $"country=X{number}"));
        foreach (var (query, name) in new[]
        {
            ("resolution=8K", "resolution"), ("resolution=4K&resolution=8K", "resolution"), ("library=bzdura", "library"), ("sort=;drop", "sort"), ("type=film", "type"), ("state=x", "state"), ("genreMode=x", "genreMode"),
            ("from=abc", "from"), ("runtime=1e9", "runtime"), ("rating=x", "rating"), ("rating=8,5", "rating"), ("hdr=tak", "hdr"), ("page=x", "page"), ("genre=a&noGenre=a", "noGenre"), ("country=PL&noCountry=PL", "noCountry"),
            (many, "country"), ("genre=" + new string('a', 101), "genre"), ("audio=a%00", "audio"),
        })
            foreach (var path in new[] { "/api/movies", "/api/movies/filters", "/api/watchlist" })
            {
                var reply = await admin.GetAsync($"{path}?{query}");
                Assert.Equal((path, query, 400, "invalid_filter", name), (path, query, reply.Status, reply.ErrorCode, reply.Body.GetProperty("error").GetProperty("details")[0].GetString()));
            }

        Assert.Equal(200, (await admin.GetAsync("/api/movies?" + many[(many.IndexOf('&') + 1)..])).Status); // Dwadzieścia jeszcze wolno.
        Assert.Equal(0, (await admin.GetAsync("/api/movies?genre=nie_ma_takiego&country=XX")).Body.GetProperty("total").GetInt32());
        Assert.Equal(401, (await api.NewBrowser().GetAsync("/api/movies/filters?resolution=8K")).Status);
    }

    [Fact]
    public async Task Strona_serialu_ma_sezony_tylko_z_przypisanych_serwerow()
    {
        var (api, admin, first) = await StartAsync();
        using var _ = api;
        var second = await Syncer.CreateAsync(api, admin);
        await admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { fields = AllFields });
        string tag = Word(), imdb = Imdb();
        // Obcięte pasy to dalej ta sama jakość, więc cały pierwszy sezon to jeden zestaw cech.
        await first.FullAsync(Show(first, "s", $"Serial {tag}", imdb, ["Dramat"], ["Poland"], "ended"),
            Part(first, "a", "s", 1, 1, title: "Początek"), Part(first, "b", "s", 1, 2, height: 800), Part(first, "c", "s", 0, 1));
        await second.FullAsync(Show(second, "s", $"Series {tag}", imdb, ["Drama"], ["Poland"], order: "dvd", language: "en"), Part(second, "a", "s", 1, 1, 3840, ["eng"], title: "Pilot"), Part(second, "d", "s", 2, 1));
        await DrainAsync();
        await admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { fields = Array.Empty<string>() });
        var media = await MediaAsync(first, "s");
        var (one, _) = await ViewerAsync(api, first);
        var (both, _) = await ViewerAsync(api, first, second);
        var (nobody, _) = await ViewerAsync(api);
        async Task<JsonElement> PageAsync(Browser browser, string lang = "pl") => (await browser.GetAsync($"/api/movies/{media}?lang={lang}")).Body;
        static string Seasons(JsonElement page) => string.Join(" | ", page.GetProperty("seasons").EnumerateArray().Select(season =>
            $"{season.GetProperty("number")}: " + string.Join(", ", season.GetProperty("episodes").EnumerateArray().Select(episode => $"{episode.GetProperty("number")} {episode.GetProperty("title")}[{episode.GetProperty("copies").GetArrayLength()}]"))));

        var page = await PageAsync(one);
        Assert.Equal(("series", 2013, "ended", $"Serial {tag}"), (page.GetProperty("type").GetString(), Count(page, "endYear"), page.GetProperty("seriesStatus").GetString(), page.GetProperty("title").GetString()));
        Assert.Equal("1: 1 Początek[1], 2 [1] | 0: 1 [1]", Seasons(page));
        Assert.Equal(1, page.GetProperty("servers").EnumerateArray().Single().GetProperty("copies").GetArrayLength());
        Assert.Equal("disabled", page.GetProperty("vod").GetProperty("status").GetString());
        Assert.Equal("1: 1 Początek[2], 2 [1] | 2: 1 [1] | 0: 1 [1]", Seasons(await PageAsync(both)));
        Assert.Equal("dvd", (await PageAsync(both)).GetProperty("servers").EnumerateArray().Single(server => server.GetProperty("displayOrder").ValueKind != JsonValueKind.Null).GetProperty("displayOrder").GetString());
        Assert.StartsWith("1: 1 Pilot[2]", Seasons(await PageAsync(both, "en")));
        Assert.Equal((0, 0), ((await PageAsync(nobody)).GetProperty("seasons").GetArrayLength(), (await PageAsync(nobody)).GetProperty("servers").GetArrayLength()));

        // Podpowiedzi i lista „Chcę obejrzeć” podają rodzaj.
        var hint = (await one.GetAsync($"/api/movies/suggest?lang=pl&q=serial%20{tag}")).Body.GetProperty("movies").EnumerateArray().Single();
        Assert.Equal("series", hint.GetProperty("type").GetString());
        Assert.Equal(204, (await one.SendAsync(HttpMethod.Put, "/api/watchlist", new { mediaId = media, saved = true })).Status);
        Assert.Equal("series", (await one.GetAsync("/api/watchlist?lang=pl")).Body.GetProperty("movies").EnumerateArray().Single().GetProperty("type").GetString());
        Assert.Equal(0, (await one.GetAsync("/api/watchlist?type=movie")).Body.GetProperty("total").GetInt32());
        // Cofnięcie dostępu działa od razu.
        await admin.SetStatusAsync(first.InstanceId, "blocked");
        Assert.Equal(0, (await PageAsync(one)).GetProperty("seasons").GetArrayLength());
    }
}
