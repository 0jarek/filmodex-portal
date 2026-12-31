using System.Text;
using System.Text.Json;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Braki w serialach i porządki w bibliotekach.</summary>
public sealed partial class VodTests
{
    private const string Tidy = "/api/admin/tidy";

    private static object Technical(int width, string[] audio, string[] subtitles, int channels = 6) => new
    {
        width, height = width * 9 / 16, videoRange = "SDR", videoCodec = "h264",
        audio = audio.Select(language => new { language = language == "" ? null : language, codec = "aac", channels }), subtitles = subtitles.Select(language => new { language = language == "" ? null : language, codec = "subrip" }),
    };

    private object Film(string copy, string title, string tmdb, object technical, int? runtime = null, Guid? library = null) => new
    {
        copyId = Syncer.CopyId(copy), libraryId = library ?? _syncer.Library, type = "movie", title, metadataLanguage = "pl", year = 2020, providerIds = new { tmdb }, technical, extended = new { runtimeMinutes = runtime },
    };

    private object Part(string copy, string series, int? season, int? number, object technical, int? end = null) => new
    {
        copyId = Syncer.CopyId(copy), libraryId = _syncer.Library, type = "episode", seriesCopyId = Syncer.CopyId(series), seasonNumber = season, episodeNumber = number, episodeNumberEnd = end, technical,
    };

    private static string Gap(JsonElement row) => $"{row.GetProperty("title").GetString()} {row.GetProperty("gaps").GetProperty("state").GetString()} {row.GetProperty("gaps").GetProperty("basis").GetString()}"
        + string.Concat(Items(row.GetProperty("gaps"), "seasons").Select(season => $" {Int(season, "season")}:{Int(season, "count")}{season.GetProperty("missing").GetRawText()}"));

    private static string Titles(Reply reply) => string.Join(", ", Items(reply.Body, "rows").Select(row => $"{row.GetProperty("title").GetString()} {Int(row, "count")}"));

    private async Task<string> CsvAsync(Browser browser, string query)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_api.Address, $"{Tidy}/export?{query}"));
        request.Headers.Add("Cookie", $"{Filmodex.Api.Accounts.SessionStore.CookieName}={browser.Cookie}");
        var response = await _api.Http.SendAsync(request, Cancel);
        Assert.Equal("text/csv", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        var bytes = await response.Content.ReadAsByteArrayAsync(Cancel);
        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes[..3]);
        return Encoding.UTF8.GetString(bytes[3..]);
    }

    [Fact]
    public async Task Braki_w_serialach_z_tvdb_tmdb_i_bez_danych()
    {
        _tvdbAnswers["series/777/episodes/default/pol?page=0"] = (200, Episodes("Continuing", null, (0, 1, Day(-900), "Specjalny"), (1, 1, Day(-800), "A"), (1, 2, Day(-790), "B"), (1, 3, Day(-780), "C"), (1, 4, Day(-770), "D"), (2, 1, Day(-10), "E"), (2, 2, Day(0), "F")));
        _tvdbAnswers["series/888/episodes/default/pol?page=0"] = (200, Episodes("Ended", null, [.. Enumerable.Range(1, 2).SelectMany(season => Enumerable.Range(1, 6).Select(number => (season, number, (string?)Day(-900 + (season * 60) + number), (string?)"X")))]));
        _answers["/3/tv/5"] = (200, """{"id":5,"number_of_seasons":2,"number_of_episodes":6,"seasons":[{"season_number":0,"episode_count":3},{"season_number":1,"episode_count":4},{"season_number":2,"episode_count":2}],"last_episode_to_air":{"season_number":2,"episode_number":1},"watch/providers":{"results":{}}}""");
        var tech = Technical(1920, ["pol"], []);
        await ImportSeenAsync([Series("lista", tvdb: "777"), Part("l1", "lista", 1, 1, tech, 2), Part("l4", "lista", 1, 4, tech), Series("inny", tvdb: "888"), .. Enumerable.Range(1, 12).Select(number => Part($"i{number}", "inny", 1, number, tech)),
            Series("liczby", tmdb: "5"), Part("t1", "liczby", 1, 1, tech), Part("t2", "liczby", 1, 2, tech), Series("nic", tmdb: "404"), Part("n1", "nic", 1, 1, tech)]);
        Assert.Equal(204, (await SaveTvdbAsync()).Status);
        await DrainTvdbAsync();
        await EnableAsync();
        await DrainAsync();

        var reply = await _admin.GetAsync($"{Tidy}?lang=pl");
        Assert.Equal(["Serial liczby missing tmdb 1:2[] 2:1[]", "Serial lista missing tvdb 1:1[[3,3]] 2:1[[1,1]]"], Items(reply.Body, "rows").Select(Gap));
        var counts = reply.Body.GetProperty("counts").GetProperty("gaps");
        Assert.Equal((2, 1, 1, 0, 5, 0), (Int(counts, "missing"), Int(counts, "different"), Int(counts, "unknown"), Int(counts, "complete"), Int(counts, "items"), Int(counts, "skipped")));
        Assert.Equal(["Serial inny different tvdb"], Items((await _admin.GetAsync($"{Tidy}?kind=different")).Body, "rows").Select(Gap));
        Assert.Equal(["Serial nic unknown "], Items((await _admin.GetAsync($"{Tidy}?kind=unknown")).Body, "rows").Select(Gap));
        Assert.Equal(["Serial liczby missing tmdb 1:2[] 2:1[]"], Items((await _admin.GetAsync($"{Tidy}?kind=gap&sort=count&specials=true")).Body, "rows").Select(Gap).Take(1));
        Assert.Contains("0:1[[1,1]]", Gap(Items((await _admin.GetAsync($"{Tidy}?specials=true&lang=pl")).Body, "rows")[1]));

        // Pominięty sezon znika z listy, a potem cały tytuł. Oba da się cofnąć.
        var media = await MediaAsync("lista");
        Task<Reply> SkipAsync(int? season, bool skipped, Browser? by = null, Guid? server = null) => (by ?? _admin).SendAsync(HttpMethod.Put, $"{Tidy}/skips", new { instanceId = server ?? _syncer.InstanceId, mediaId = media, area = "gaps", season, skipped });
        Assert.Equal(204, (await SkipAsync(1, true)).Status);
        Assert.Contains("Serial lista missing tvdb 2:1[[1,1]]", Items((await _admin.GetAsync(Tidy)).Body, "rows").Select(Gap));
        var hidden = Assert.Single(Items((await _admin.GetAsync($"{Tidy}?skipped=true")).Body, "rows"));
        Assert.Equal(("Serial lista missing tvdb 1:1[[3,3]]", "[1]"), (Gap(hidden), hidden.GetProperty("skippedSeasons").GetRawText()));
        Assert.Equal(204, (await SkipAsync(null, true)).Status);
        Assert.Equal("Serial liczby 3", Titles(await _admin.GetAsync(Tidy)));
        Assert.Equal((204, 204), ((await SkipAsync(null, false)).Status, (await SkipAsync(1, false)).Status));
        Assert.Equal("Serial liczby 3, Serial lista 2", Titles(await _admin.GetAsync(Tidy)));

        // Zwykła osoba, moderator i administrator innego serwera nie widzą niczego z tego serwera.
        var other = await Syncer.CreateAsync(_api, _admin);
        var (plain, plainId, _) = await MailPersonAsync();
        Assert.Equal((403, 403, 403), ((await plain.GetAsync(Tidy)).Status, (await SkipAsync(1, true, plain)).Status, (await plain.GetAsync($"{Tidy}/export")).Status));
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{plainId}/roles", new { isMainAdmin = false, isModerator = false, instances = new[] { other.InstanceId } })).Status);
        var mine = (await plain.GetAsync(Tidy)).Body;
        Assert.Equal((0, other.InstanceId), (Int(mine, "total"), Assert.Single(Items(mine, "servers")).GetProperty("instanceId").GetGuid()));
        Assert.Equal(0, Int((await plain.GetAsync($"{Tidy}?server={_syncer.InstanceId}")).Body, "total"));
        Assert.DoesNotContain("Serial", await CsvAsync(plain, $"server={_syncer.InstanceId}"));
        Assert.Equal((404, 404, 404), ((await SkipAsync(1, true, plain)).Status, (await plain.SendAsync(HttpMethod.Put, $"{Tidy}/settings/{_syncer.InstanceId}", new { lowBelow = 1080 })).Status, (await plain.GetAsync($"{Tidy}/duplicates/{_syncer.InstanceId}/{media}")).Status));
        // Własny serwer, ale nie ma na nim tego tytułu.
        Assert.Equal(404, (await SkipAsync(1, true, plain, other.InstanceId)).Status);
        Assert.Equal((400, 400, 400), ((await _admin.GetAsync($"{Tidy}?area=quality")).Status, (await _admin.GetAsync($"{Tidy}?kind=plain")).Status, (await _admin.GetAsync($"{Tidy}?server=x")).Status));

        // Bez kluczy znikają oba źródła, a „nie wiadomo” to nie „komplet”.
        await _admin.SendAsync(HttpMethod.Delete, "/api/admin/integrations/tvdb", null);
        await SqlAsync("UPDATE catalog.vod_settings SET enabled = false");
        counts = (await _admin.GetAsync(Tidy)).Body.GetProperty("counts").GetProperty("gaps");
        Assert.Equal((0, 0, 4, 0), (Int(counts, "missing"), Int(counts, "different"), Int(counts, "unknown"), Int(counts, "complete")));
    }

    [Fact]
    public async Task Duplikaty_slaba_jakosc_polski_i_eksport()
    {
        var second = Guid.NewGuid();
        await _syncer.LibrariesAsync(_syncer.Library, second);
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { fields = new[] { "runtime" } })).Status);
        object Tech(int width, string audio = "pol", string subtitles = "") => Technical(width, [audio], subtitles == "" ? [] : [subtitles]);
        await ImportSeenAsync(
            Film("a1", "=SUMA(1;2)", "1", Tech(1920), 120), Film("a2", "=SUMA(1;2)", "1", Tech(1280), 120),
            Film("b1", "Reżyserski", "2", Tech(1920), 120), Film("b2", "Reżyserski", "2", Tech(1920), 155),
            Film("c1", "Dwie biblioteki", "3", Tech(720)), Film("c2", "Dwie biblioteki", "3", Tech(720), library: second),
            Film("d", "Obcy", "4", Tech(1920, "eng")), Film("e", "Z napisami", "5", Tech(1920, "eng", "pol")), Film("f", "Bez języka", "6", Tech(1920, "")), Film("g", "Bez danych", "7", Technical(0, [], [])),
            Series("s", tmdb: "9"), Part("s1", "s", 1, 1, Tech(640, "eng")), Part("s2", "s", 1, 2, Tech(640)), Part("s2b", "s", 1, 2, Tech(1280)), Part("s3", "s", 0, 1, Tech(640)));

        var reply = await _admin.GetAsync($"{Tidy}?area=duplicates&lang=pl");
        Assert.Equal("=SUMA(1;2) 1, Serial s 1", Titles(reply));
        var group = Items(Items(reply.Body, "rows")[0].GetProperty("duplicates"), "groups").Single();
        Assert.Equal(("[\"resolution\"]", "best,extra"), (group.GetProperty("reasons").GetRawText(), string.Join(",", Items(group, "files").Select(file => file.GetProperty("role").GetString()))));
        Assert.Equal("aac", Items(group, "files")[0].GetProperty("audio")[0].GetProperty("codec").GetString());
        // Długość każdej wersji filmu przychodzi z pluginu razem z plikiem.
        var versions = Items((await _admin.GetAsync($"{Tidy}?area=duplicates&kind=versions&lang=pl")).Body, "rows");
        Assert.Equal(["Dwie biblioteki library", "Reżyserski runtime"], versions.Select(row => $"{row.GetProperty("title").GetString()} {Items(Items(row.GetProperty("duplicates"), "groups")[0], "files")[1].GetProperty("differences")[0].GetString()}"));
        var episodes = (await _admin.GetAsync($"{Tidy}/duplicates/{_syncer.InstanceId}/{await MediaAsync("s")}")).Body;
        Assert.Equal((1, 2), (Int(episodes[0], "season"), Int(episodes[0], "number")));

        // Dawne działy „jakość” i „polski” to teraz gotowe filtry. Liczą się tak samo: tytuł z choć jednym dobrym plikiem nie ma braku.
        Assert.Equal("Dwie biblioteki, Dwie biblioteki, Serial s 2", await FilesOfAsync("low"));
        Assert.Equal("Bez danych", await FilesOfAsync("noData", """{"match":"all","items":[{"field":"quality","op":"unknown"}]}"""));
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, $"{Tidy}/settings/{_syncer.InstanceId}", new { lowBelow = 1080 })).Status);
        Assert.Equal(400, (await _admin.SendAsync(HttpMethod.Put, $"{Tidy}/settings/{_syncer.InstanceId}", new { lowBelow = 500 })).Status);
        Assert.Equal("Dwie biblioteki, Dwie biblioteki, Serial s 3", await FilesOfAsync("low"));
        Assert.Equal("Obcy, Serial s 1", await FilesOfAsync("noPolish"));
        Assert.Equal("Obcy, Serial s 1, Z napisami", await FilesOfAsync("noPolishAudio"));
        // Pominięcia sprzed tej zmiany dotyczyły całego tytułu albo sezonu w dziale i nadal obowiązują.
        await CopiesSqlAsync($"INSERT INTO availability.tidy_skips (instance_id, media_id, area) VALUES ('{_syncer.InstanceId}', '{await MediaAsync("d")}', 'polish')");
        Assert.Equal("Serial s 1", await FilesOfAsync("noPolish"));
        Assert.Equal("Dwie biblioteki, Dwie biblioteki, Serial s 3", await FilesOfAsync("low"));

        // Arkusz nie policzy tytułu jako formuły, a ścieżek do plików i numerów kopii w nim nie ma.
        var csv = await CsvAsync(_admin, "area=duplicates&lang=pl");
        Assert.Contains("\"'=SUMA(1;2)\";\"2020\";\"film\"", csv);
        Assert.Contains("\"nadmiarowy\"", csv);
        Assert.DoesNotContain(Syncer.CopyId("a1"), csv + reply.Body.GetRawText());
        Assert.StartsWith("\"Server\",\"Title\"", await CsvAsync(_admin, "area=gaps&kind=unknown&lang=en"));

        // Pominięcia i próg są w schemacie, którego wyszukiwarka tylko czyta.
        await _database.AssertDeniedAsync(DbRole.Search, "BEGIN READ WRITE; DELETE FROM availability.tidy_skips");
        await _database.AssertDeniedAsync(DbRole.UserData, "SELECT count(*) FROM availability.tidy_skips");
    }

    [Fact]
    public async Task Znaczek_serialu_pokazuje_jakosc_wiekszosci_odcinkow()
    {
        object Tech(int width) => Technical(width, ["pol"], []);
        await ImportSeenAsync([Series("w", tmdb: "1"), .. Enumerable.Range(1, 9).Select(number => Part($"w{number}", "w", 1, number, Tech(1920))), Part("w10", "w", 1, 10, Tech(3840)), Part("w10b", "w", 1, 10, Tech(1920)),
            // Drugi plik tego samego odcinka nie robi większości, a przy remisie liczy się słabsza jakość.
            Series("r", tmdb: "2"), Part("r1", "r", 1, 1, Tech(3840)), Part("r2", "r", 1, 2, Tech(1280)), Series("j", tmdb: "3"), Part("j1", "j", 1, 1, Tech(3840)), Film("f", "Film", "4", Tech(3840))]);

        static string Best(JsonElement best) => $"{best.GetProperty("width")}" + (best.GetProperty("part") is { ValueKind: JsonValueKind.Object } part ? $", część {part.GetProperty("width")}" : "");
        async Task<string> TilesAsync(string query) => string.Join(" | ", Items((await _admin.GetAsync($"/api/movies?type=all&lang=pl&{query}")).Body, "movies").Select(tile => $"{tile.GetProperty("title").GetString()} {Best(tile.GetProperty("best"))}").Order());
        Assert.Equal("Film 3840 | Serial j 3840 | Serial r 1280, część 3840 | Serial w 1920, część 3840", await TilesAsync(""));
        // Filtr nadal znajduje serial, w którym 4K ma choć jeden odcinek.
        Assert.Equal("Film 3840 | Serial j 3840 | Serial r 1280, część 3840 | Serial w 1920, część 3840", await TilesAsync("resolution=4K"));
        Assert.Equal("Serial w 1920, część 3840", await TilesAsync("resolution=1080p"));
    }

    [Fact]
    public async Task Strona_serialu_i_porzadki_tak_samo_oceniaja_numeracje()
    {
        _tvdbAnswers["series/888/episodes/default/pol?page=0"] = (200, Episodes("Ended", null, [.. Enumerable.Range(1, 2).SelectMany(season => Enumerable.Range(1, 6).Select(number => (season, number, (string?)Day(-900 + (season * 60) + number), (string?)"X")))]));
        _tvdbAnswers["series/777/episodes/default/pol?page=0"] = (200, Episodes("Ended", null, (1, 1, Day(-800), "A"), (1, 2, Day(-790), "B")));
        var tech = Technical(1920, ["pol"], []);
        // 12 odcinków w jednym sezonie zamiast 2 po 6: połowa numerów pasuje, więc prosta reguła wymyśliłaby brak sezonu 2.
        await ImportSeenAsync([Series("inny", tvdb: "888"), .. Enumerable.Range(1, 12).Select(number => Part($"i{number}", "inny", 1, number, tech)), Series("zwykly", tvdb: "777"), Part("z1", "zwykly", 1, 1, tech)]);
        Assert.Equal(204, (await SaveTvdbAsync()).Status);
        await DrainTvdbAsync();
        var title = await TitleAsync("inny");
        Assert.Equal(("different", 1), (title.GetProperty("comparison").GetString(), Items(title, "seasons").Count()));
        Assert.Equal("same", (await TitleAsync("zwykly")).GetProperty("comparison").GetString());
        Assert.Equal(["Serial inny different tvdb"], Items((await _admin.GetAsync($"{Tidy}?kind=different")).Body, "rows").Select(Gap));
    }
}
