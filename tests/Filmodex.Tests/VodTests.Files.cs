using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Lista plików z filtrem administratora i podejrzane pliki.</summary>
public sealed partial class VodTests
{
    private const string Files = "/api/admin/files";
    private const string Everything = """{"match":"all","items":[]}""";

    private static string One(string field, string op, params string[] values) => $$"""{"match":"all","items":[{{JsonSerializer.Serialize(new { field, op, values })}}]}""";
    private static string Listed(Reply reply) => reply.Status != 200 ? $"{reply.Status}" : string.Join(", ", Items(reply.Body, "rows").Select(row => row.GetProperty("title").GetString() + (row.GetProperty("series") is { ValueKind: JsonValueKind.Object } series ? $" {Int(series, "files")}" : "")));

    /// <summary>Wynik gotowego filtra, razem ze sprawdzeniem, że liczba przy nim mówi to samo.</summary>
    private async Task<string> FilesOfAsync(string preset, string? filter = null, Browser? by = null)
    {
        var known = Items((await (by ?? _admin).GetAsync($"{Files}/overview")).Body, "presets").Single(one => one.GetProperty("key").GetString() == preset);
        var view = known.GetProperty("view");
        var reply = await FindAsync(filter ?? view.GetProperty("filter").GetRawText(), $"area={view.GetProperty("area").GetString()}", by);
        if (filter is null) Assert.Equal(Int(known, "count"), Int(reply.Body, "files"));
        return Listed(reply);
    }

    private Task<Reply> FindAsync(string filter, string more = "", Browser? by = null) => (by ?? _admin).GetAsync($"{Files}?lang=pl&filter={Uri.EscapeDataString(filter)}&{more}");

    /// <param name="minutes">Null: plugin nie przysłał danych o pliku.</param>
    private object FilmFile(string copy, string title, string tmdb, double? minutes, double mega = 6, int width = 1920, string audio = "pol", double? videoMega = null, long? size = null)
    {
        var item = JsonSerializer.SerializeToNode(Film(copy, title, tmdb, Technical(width, [audio], [])))!;
        if (minutes is { } length)
            item["technical"]!["file"] = JsonSerializer.SerializeToNode(new
            {
                sizeBytes = size ?? (long)(length * 60 * mega * 1e6 / 8), durationSeconds = (int)(length * 60), bitrate = (long)(mega * 1e6), container = "mkv", videoBitrate = videoMega is { } video ? (long?)(video * 1e6) : null, frameRate = 23.976, bitDepth = 8, hasVideo = true,
            });
        return item;
    }

    [Fact]
    public async Task Podejrzane_pliki_licza_sie_z_danych_ktore_i_tak_przychodza()
    {
        _answers["/3/movie/1"] = (200, """{"id":1,"runtime":118,"watch/providers":{"results":{}}}""");
        _answers["/3/movie/2"] = (200, """{"id":2,"runtime":118,"watch/providers":{"results":{}}}""");
        await ImportSeenAsync(FilmFile("krotki", "Krótki", "1", 12), FilmFile("uciety", "Ucięty", "2", 118, 1, videoMega: 5), FilmFile("dobry", "Dobry", "3", 100), FilmFile("stary", "Stary plugin", "4", null), FilmFile("pusty", "Pusty", "5", 90, size: 0));
        // Pytania bez kluczy nie mogą dojść. Po włączeniu TMDB każdy film to nadal jedno zapytanie.
        await EnableAsync();
        var before = _requests.Count;
        await DrainAsync();
        Assert.Equal(5, _requests.Skip(before).Count(request => request.Contains("/3/movie/", StringComparison.Ordinal)));
        Assert.Equal(118, await _database.RunAsync(DbRole.Search, $"SELECT runtime_minutes FROM catalog.vod WHERE media_id = '{await MediaAsync("krotki")}'"));

        Assert.Equal("Krótki, Pusty, Ucięty", await FilesOfAsync("broken"));
        var found = await FindAsync(One("doubt", "is", "sure", "check"), "sort=doubt&desc=true&area=doubt");
        var first = Items(found.Body, "rows").Single(row => row.GetProperty("title").GetString() == "Krótki").GetProperty("file");
        var doubt = Items(first, "doubts").First();
        Assert.Equal(("short", true, 12.0, 118.0, "tmdb"), (doubt.GetProperty("reason").GetString(), doubt.GetProperty("sure").GetBoolean(), doubt.GetProperty("value").GetDouble(), doubt.GetProperty("other").GetDouble(), doubt.GetProperty("basis").GetString()));
        Assert.Equal((23.976, "mkv", 540_000_000L), (first.GetProperty("frameRate").GetDouble(), first.GetProperty("container").GetString(), first.GetProperty("size").GetInt64()));
        Assert.Equal(3, Int((await _admin.GetAsync(Tidy)).Body.GetProperty("counts").GetProperty("files"), "sure"));
        Assert.Equal("Stary plugin", await FilesOfAsync("noData"));
        Assert.True(Assert.Single(Items((await _admin.GetAsync($"{Files}/overview")).Body, "servers")).GetProperty("fileData").GetBoolean());

        // Bez TMDB nie ma z czym porównać długości, ale bardzo krótki film nadal zwraca uwagę.
        await SqlAsync("UPDATE catalog.vod_settings SET enabled = false");
        Assert.Equal("Krótki", Listed(await FindAsync(One("reason", "is", "tiny"), "area=doubt")));

        // Progi serwera i powrót do domyślnych.
        Task<Reply> LimitsAsync(object limits, Browser? by = null) => (by ?? _admin).SendAsync(HttpMethod.Put, $"{Files}/limits/{_syncer.InstanceId}", limits);
        Assert.Equal(204, (await LimitsAsync(new { shortMovie = 5 })).Status);
        Assert.Equal("", Listed(await FindAsync(One("reason", "is", "tiny"), "area=doubt")));
        Assert.Equal(204, (await LimitsAsync(new { })).Status);
        Assert.Equal("Krótki", Listed(await FindAsync(One("reason", "is", "tiny"), "area=doubt")));
        Assert.Equal((400, 400), ((await LimitsAsync(new { shortPercent = 0 })).Status, (await LimitsAsync(new { longPercent = 100 })).Status));
        // Próg jakości zapisuje się osobno i progi podejrzeń go nie ruszają.
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, $"{Tidy}/settings/{_syncer.InstanceId}", new { lowBelow = 2160 })).Status);
        Assert.Equal(204, (await LimitsAsync(new { })).Status);
        Assert.Equal(2160, Int(Items((await _admin.GetAsync(Tidy)).Body, "servers").Single(), "lowBelow"));
    }

    [Fact]
    public async Task Pominiecie_pliku_znika_gdy_plik_sie_zmieni()
    {
        await ImportSeenAsync(FilmFile("a", "Film A", "1", 5), FilmFile("b", "Film B", "2", 6), Series("s", tmdb: "9"), Part("s1", "s", 1, 1, Technical(640, ["eng"], [])), Part("s2", "s", 2, 1, Technical(640, ["eng"], [])));
        var tiny = One("reason", "is", "tiny");
        var row = Items((await FindAsync(tiny, "area=doubt")).Body, "rows").First();
        Task<Reply> SkipAsync(bool skipped, string area = "doubt", Browser? by = null) => (by ?? _admin).SendAsync(HttpMethod.Put, $"{Files}/skips",
            new { instanceId = _syncer.InstanceId, mediaId = row.GetProperty("mediaId").GetGuid(), file = row.GetProperty("file").GetProperty("mark").GetString(), area, skipped });
        Assert.Equal(204, (await SkipAsync(true)).Status);
        Assert.Equal(("Film B", "Film A"), (Listed(await FindAsync(tiny, "area=doubt")), Listed(await FindAsync(tiny, "area=doubt&skipped=true"))));
        // Pominięcie dotyczy tylko swojej grupy filtrów.
        Assert.Equal("Film A, Film B", Listed(await FindAsync(tiny, "area=other")));
        Assert.Equal((400, 403), ((await SkipAsync(true, "gaps")).Status, (await SkipAsync(true, by: (await MailPersonAsync()).Item1)).Status));

        // Ten sam plik w kolejnym imporcie zostaje pominięty, a podmieniony wraca na listę.
        await ChangeAsync(_syncer, FilmFile("a", "Film A", "1", 5));
        Assert.Equal("Film B", Listed(await FindAsync(tiny, "area=doubt")));
        await ChangeAsync(_syncer, FilmFile("a", "Film A", "1", 5, 7));
        Assert.Equal("Film A, Film B", Listed(await FindAsync(tiny, "area=doubt")));
        Assert.Equal((204, 204), ((await SkipAsync(true)).Status, (await SkipAsync(false)).Status));
        Assert.Equal("Film A, Film B", Listed(await FindAsync(tiny, "area=doubt")));

        // Sezon i cały serial pomija się w tej samej grupie filtrów.
        var media = await MediaAsync("s");
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, $"{Tidy}/skips", new { instanceId = _syncer.InstanceId, mediaId = media, area = "quality", season = 1, skipped = true })).Status);
        Assert.Equal("Serial s 1", await FilesOfAsync("low"));
        var hidden = Items((await FindAsync(One("quality", "belowLimit"), "area=quality&skipped=true")).Body, "rows").Single().GetProperty("series");
        Assert.True(Items(hidden, "seasons").Single().GetProperty("skipped").GetBoolean());
    }

    [Fact]
    public async Task Lista_sortuje_sie_po_kazdej_kolumnie_i_zbiera_odcinki()
    {
        await ImportSeenAsync(FilmFile("m", "Mały", "1", 100, 1), FilmFile("d", "Duży", "2", 100, 20), FilmFile("n", "=Nieznany", "3", null, width: 0),
            Series("s", tmdb: "9"), Part("s1", "s", 1, 1, Technical(1920, ["pol"], [])), Part("s2", "s", 1, 2, Technical(1280, ["eng"], ["pol"])), Part("s0", "s", 0, 1, Technical(640, [""], [])));
        Assert.Equal("=Nieznany, Duży, Mały, Serial s 3", Listed(await FindAsync(Everything)));
        // Nieznany rozmiar jest zawsze na końcu.
        Assert.StartsWith("Mały, Duży, ", Listed(await FindAsync(Everything, "sort=size")));
        Assert.StartsWith("Duży, Mały, ", Listed(await FindAsync(Everything, "sort=size&desc=true")));
        foreach (var column in Filmodex.Api.Tidy.FileList.Columns.Keys)
            Assert.Equal((200, 200, 4), ((await FindAsync(Everything, $"sort={column}")).Status, (await FindAsync(Everything, $"sort={column}&desc=true")).Status, Int((await FindAsync(Everything, $"sort={column}")).Body, "total")));

        var series = Items((await FindAsync(One("type", "is", "series"))).Body, "rows").Single();
        Assert.Equal("1:2 0:1", string.Join(" ", Items(series.GetProperty("series"), "seasons").Select(season => $"{Int(season, "season")}:{Int(season, "files")}")));
        async Task<string> SeasonAsync(string filter, string query) => string.Join(",", (await _admin.GetAsync($"{Files}/season/{_syncer.InstanceId}/{series.GetProperty("mediaId").GetGuid()}?{query}&filter={Uri.EscapeDataString(filter)}")).Body.EnumerateArray().Select(file => $"{file.GetProperty("number")}"));
        Assert.Equal(("1,2", "2", "1"), (await SeasonAsync(Everything, "season=1"), await SeasonAsync(One("audio", "has", "eng"), "season=1"), await SeasonAsync(Everything, "season=0")));
        // Ścieżka bez języka to „nie wiadomo”, a nie „bez polskiego”.
        Assert.Equal("Serial s 1", Listed(await FindAsync(One("audio", "lacks", "pol"))));
        Assert.Equal("=Nieznany, Serial s 1", Listed(await FindAsync(One("quality", "unknown"))) + ", " + Listed(await FindAsync(One("audioUnnamed", "yes"))));

        var values = (await _admin.GetAsync($"{Files}/values")).Body;
        Assert.Equal("pol 4, eng 1", string.Join(", ", Items(values, "audio").Select(value => $"{value.GetProperty("value").GetString()} {Int(value, "count")}")));

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_api.Address, $"{Files}/export?lang=pl&column=size&column=audio&filter={Uri.EscapeDataString(Everything)}"));
        request.Headers.Add("Cookie", $"{Filmodex.Api.Accounts.SessionStore.CookieName}={_admin.Cookie}");
        var csv = Encoding.UTF8.GetString(await (await _api.Http.SendAsync(request, Cancel)).Content.ReadAsByteArrayAsync(Cancel));
        Assert.Contains("\"Tytuł\";\"Rodzaj\";\"Sezon\";\"Odcinek\";\"Dźwięk\";\"Rozmiar (MB)\"", csv);
        Assert.Contains("\"'=Nieznany\";\"film\"", csv);
        Assert.Contains("\"Serial s\";\"serial\";\"odcinki specjalne\";\"1\";\"?\"", csv);
        Assert.Equal(7, csv.Trim().Split("\r\n").Length);
        Assert.DoesNotContain(Syncer.CopyId("m"), csv + (await FindAsync(Everything)).Body.GetRawText());
        Assert.Equal((400, 400, 400), ((await FindAsync("{}")).Status, (await FindAsync(Everything, "sort=copy_id")).Status, (await _admin.GetAsync($"{Files}/export?column=x")).Status));
    }

    [Fact]
    public async Task Duplikaty_mowia_ile_miejsca_zajmuja()
    {
        await ImportSeenAsync(FilmFile("a", "Dwa pliki", "1", 100), FilmFile("b", "Dwa pliki", "1", 100, 4, 1280), FilmFile("c", "Wersja", "2", 100), FilmFile("d", "Wersja", "2", 140));
        var reply = (await _admin.GetAsync($"{Tidy}?area=duplicates&sort=size")).Body;
        Assert.Equal((3_000_000_000L, 3_000_000_000L), (reply.GetProperty("extraBytes").GetInt64(), Items(reply, "rows").Single().GetProperty("bytes").GetInt64()));
        // Długość z odczytu pliku wystarcza, żeby poznać inną wersję, także bez czasu trwania w zakresie importu.
        Assert.Equal("Wersja 0", Titles(await _admin.GetAsync($"{Tidy}?area=duplicates&kind=versions")));
        Assert.Equal("Dwa pliki, Dwa pliki, Wersja, Wersja", Listed(await FindAsync(One("copies", "atLeast", "2"))));
        Assert.Equal("Dwa pliki", Listed(await FindAsync(One("best", "no"))));
        Assert.Contains("\"3000\"", await CsvAsync(_admin, "area=duplicates&lang=pl"));
    }

    [Fact]
    public async Task Wlasne_filtry_sa_prywatne_a_udostepniony_pokazuje_tylko_swoje_serwery()
    {
        await ImportSeenAsync(FilmFile("a", "Tajny film", "1", 100));
        var other = await Syncer.CreateAsync(_api, _admin);
        var (person, personId, _) = await MailPersonAsync();
        Assert.Equal((403, 403, 403), ((await person.GetAsync(Files)).Status, (await person.GetAsync($"{Files}/overview")).Status, (await person.GetAsync($"{Files}/values")).Status));
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{personId}/roles", new { isMainAdmin = false, isModerator = false, instances = new[] { other.InstanceId } })).Status);
        static object View(string filter) => new { filter = JsonNode.Parse(filter), area = "other", sort = "size", desc = true, columns = new[] { "size", "audio" } };
        async Task<(int Status, string? Id)> SaveAsync(Browser by, string name, string filter, bool shared = false, string? id = null)
        {
            var reply = await by.SendAsync(id is null ? HttpMethod.Post : HttpMethod.Put, $"{Files}/filters{(id is null ? "" : $"/{id}")}", new { name, view = View(filter), shared });
            return (reply.Status, reply.Status == 200 ? reply.Body.GetProperty("id").GetString() : reply.Body.GetProperty("error").GetProperty("code").GetString());
        }

        async Task<string> NamesAsync(Browser by, string list) => string.Join(", ", Items((await by.GetAsync($"{Files}/overview")).Body, list).Select(one => $"{one.GetProperty("name").GetString()} {one.GetProperty("count")}"));
        var movies = One("type", "is", "movie");
        var here = One("server", "is", $"{_syncer.InstanceId}");
        // Cudzy serwer w filtrze daje odmowę: na liście, przy zapisie i w bibliotece.
        Assert.Equal(("403", "403"), (Listed(await FindAsync(here, by: person)), Listed(await FindAsync(One("library", "is", $"{_syncer.InstanceId}.{_syncer.Library}"), by: person))));
        Assert.Equal((403, 403), ((await SaveAsync(person, "Obcy", here)).Status, (await SaveAsync(person, "Wspólny", movies, true)).Status));
        Assert.Equal((0, 404), (Int((await FindAsync(movies, by: person)).Body, "total"), (await person.GetAsync($"{Files}/season/{_syncer.InstanceId}/{await MediaAsync("a")}?season=1")).Status));

        var (_, mine) = await SaveAsync(_admin, "Moje filmy", movies);
        var (_, second) = await SaveAsync(_admin, "Tylko tu", here);
        Assert.Equal(("Moje filmy 1, Tylko tu 1", ""), (await NamesAsync(_admin, "own"), await NamesAsync(person, "shared")));
        Assert.Equal((409, 400), ((await SaveAsync(_admin, "Moje filmy", movies)).Status, (await SaveAsync(_admin, "Tylko tu", here, true, second)).Status));
        Assert.Equal(200, (await SaveAsync(_admin, "Wszystkie filmy", movies, true, mine)).Status);
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, $"{Files}/filters/order", new[] { second, mine })).Status);
        Assert.Equal("Tylko tu 1, Wszystkie filmy 1", await NamesAsync(_admin, "own"));
        // Administrator serwera widzi udostępniony filtr, ale liczy się tylko jego serwer. Zmienić ani usunąć go nie może.
        Assert.Equal(("Wszystkie filmy 0", ""), (await NamesAsync(person, "shared"), await NamesAsync(person, "own")));
        Assert.Equal(404, (await SaveAsync(person, "Przejęty", movies, id: mine)).Status);
        await person.SendAsync(HttpMethod.Delete, $"{Files}/filters/{mine}", null);
        Assert.Equal("Wszystkie filmy 0", await NamesAsync(person, "shared"));

        // Ukryty gotowy filtr znika tylko tej osobie.
        Assert.Equal((204, 400), ((await person.SendAsync(HttpMethod.Put, $"{Files}/presets", new { preset = "large", hidden = true })).Status, (await person.SendAsync(HttpMethod.Put, $"{Files}/presets", new { preset = "x", hidden = true })).Status));
        async Task<int> HiddenAsync(Browser by) => Items((await by.GetAsync($"{Files}/overview")).Body, "presets").Count(preset => preset.GetProperty("hidden").GetBoolean());
        Assert.Equal((1, 0), (await HiddenAsync(person), await HiddenAsync(_admin)));

        // Kto traci serwer, traci też wyniki filtra, a cudzych filtrów nie przeczyta żadna inna rola bazy.
        Assert.Equal(200, (await SaveAsync(person, "Mój serwer", One("server", "is", $"{other.InstanceId}"))).Status);
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{personId}/roles", new { isMainAdmin = false, isModerator = false, instances = new[] { _syncer.InstanceId } })).Status);
        Assert.Equal("Mój serwer ", await NamesAsync(person, "own"));
        await _database.AssertDeniedAsync(DbRole.Search, "SELECT count(*) FROM user_data.file_filters");
        await _database.AssertDeniedAsync(DbRole.Search, "BEGIN READ WRITE; DELETE FROM availability.file_skips");

        // Limit 50 filtrów.
        await UserSqlAsync($"INSERT INTO user_data.file_filters (user_id, name, body) SELECT '{personId}', 'x' || n, '{{\"filter\": {{\"match\": \"all\", \"items\": []}}, \"desc\": false}}' FROM generate_series(1, 49) n");
        Assert.Equal((409, "filters_full"), await SaveAsync(person, "Za dużo", movies));
    }

    [Fact]
    public async Task Tytul_nie_wraca_gdy_tmdb_wylaczono_w_trakcie_pytania()
    {
        await EnableAsync();
        await SqlAsync("""SELECT catalog.add_title('movie', 77, NULL, 'Spóźniony', NULL, 2020, NULL, false, 'request', NULL, now())""");
        _answers["/3/movie/77"] = (200, """{"id":77,"title":"Late","runtime":90,"translations":{"translations":[]},"watch/providers":{"results":{}}}""");
        async Task<string> StateAsync() => (string)(await _database.RunAsync(DbRole.Catalog, "SELECT away || ' ' || (hidden_at IS NOT NULL) FROM catalog.media WHERE from_tmdb"))!;
        // Odpowiedź przychodzi, gdy ktoś właśnie przełączył. Bez sprawdzenia pod blokadą tytuł znowu byłby widoczny.
        _onRequest = path => path.StartsWith("/3/movie/77", StringComparison.Ordinal) ? SqlAsync("UPDATE catalog.vod_settings SET enabled = false") : Task.CompletedTask;
        await DrainAsync();
        _onRequest = null;
        Assert.Equal("true true", await StateAsync());

        // Prośba i kolekcja też czytają przełącznik dopiero pod blokadą, a porządki chowają to, co mimo wszystko zostało.
        await SqlAsync("UPDATE catalog.media SET away = false, hidden_at = NULL WHERE from_tmdb");
        await SqlAsync("SELECT catalog.tidy_titles()");
        Assert.Equal("true true", await StateAsync());
        await SqlAsync("UPDATE catalog.vod_settings SET enabled = true");
        Assert.Equal("false false", await StateAsync());
    }

    [Fact]
    public async Task Serial_z_tmdb_i_z_jellyfina_ma_te_same_gatunki()
    {
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { fields = new[] { "genres" } })).Status);
        var item = JsonSerializer.SerializeToNode(Series("s", tmdb: "9"))!;
        item["extended"] = JsonNode.Parse("""{"genres":["Sci-Fi & Fantasy","Dramat"]}""");
        await ImportSeenAsync(item, Part("s1", "s", 1, 1, Technical(1920, ["pol"], [])));
        await EnableAsync();
        await SqlAsync("""SELECT catalog.add_title('series', 77, NULL, 'Z TMDB', NULL, 2020, NULL, false, 'request', NULL, now())""");
        _answers["/3/tv/77"] = (200, """{"id":77,"name":"X","genres":[{"id":1,"name":"Sci-Fi & Fantasy"},{"id":2,"name":"Drama"}],"translations":{"translations":[]},"watch/providers":{"results":{}}}""");
        await DrainAsync();
        async Task<int> TotalAsync(string genre) => Int((await _admin.GetAsync($"/api/movies?type=series&genre={genre}")).Body, "total");
        Assert.Equal((2, 2, 2), (await TotalAsync("science_fiction"), await TotalAsync("fantasy"), await TotalAsync("drama")));
        var genres = Items((await _admin.GetAsync("/api/movies/filters?type=series&lang=pl")).Body, "genres").Select(genre => genre.GetProperty("key").GetString());
        Assert.Equal(["drama", "fantasy", "science_fiction"], genres.Order());
    }
}
