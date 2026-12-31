using System.Collections.Concurrent;
using System.Text.Json;
using Filmodex.Data;
using Microsoft.AspNetCore.Http;

namespace Filmodex.Tests;

/// <summary>Listy odcinków na atrapie TVDB.</summary>
public sealed partial class VodTests
{
    private const string TvdbKey = "11111111-2222-3333-4444-555555555555";
    private readonly ConcurrentQueue<string> _tvdbRequests = new();
    private readonly Dictionary<string, (int Status, string Body)> _tvdbAnswers = [];
    private string? _pinNeeded;
    private int _logins, _revoked;
    private bool _unchanged;

    private async Task TvdbAsync(HttpContext context)
    {
        var (request, response) = (context.Request, context.Response);
        if (request.Path == "/v4/login")
        {
            var body = await JsonSerializer.DeserializeAsync<Dictionary<string, string>>(request.Body);
            _tvdbRequests.Enqueue("login");
            var works = body!["apikey"] == TvdbKey && body.GetValueOrDefault("pin") == _pinNeeded;
            response.StatusCode = works ? 200 : 401;
            await response.WriteAsync(works ? $"{{\"status\":\"success\",\"data\":{{\"token\":\"token-{++_logins}\"}}}}" : """{"status":"failure","message":"InvalidAPIKey"}""");
            return;
        }

        Assert.Equal("GET", request.Method);
        var since = request.Headers.IfModifiedSince.Count > 0;
        _tvdbRequests.Enqueue($"{request.Path.Value![4..]}{request.QueryString}{(since ? " zmiany" : "")}");
        if (request.Headers.Authorization != $"Bearer token-{_logins}" || _logins <= _revoked)
        {
            response.StatusCode = 401;
            return;
        }

        var (status, answer) = since && _unchanged ? (304, "") : _tvdbAnswers.GetValueOrDefault($"{request.Path.Value![4..]}{request.QueryString}", (404, "{}"));
        response.StatusCode = status;
        if (status == 429) response.Headers.RetryAfter = "120";
        if (status != 304) await response.WriteAsync(answer);
    }

    private static string Day(int days) => DateTime.UtcNow.AddDays(days).ToString("yyyy-MM-dd");

    private static string Episodes(string? status, string? next, params (int Season, int Number, string? Aired, string? Name)[] episodes) => JsonSerializer.Serialize(new
    {
        status = "success",
        data = new { series = new { id = 1, status = new { name = status } }, episodes = episodes.Select(row => new { seasonNumber = row.Season, number = row.Number, aired = row.Aired, name = row.Name }) },
        links = new { next, page_size = 500 },
    });

    private object Episode(string copy, string series, int? season, int? number, int? end = null, string? date = null, string? title = null) => new
    {
        copyId = Syncer.CopyId(copy), libraryId = _syncer.Library, type = "episode", seriesCopyId = Syncer.CopyId(series), title, seasonNumber = season, episodeNumber = number,
        episodeNumberEnd = end, airDate = date, width = 1920, height = 1080,
    };

    /// <summary>Import i dostęp administratora do serwera. Bez dostępu nikt nie widzi plików.</summary>
    private async Task ImportSeenAsync(params object[] items)
    {
        await ImportAsync(items);
        var users = $"/api/admin/instances/{_syncer.InstanceId}/users";
        foreach (var user in (await _admin.GetAsync(users)).Body.EnumerateArray())
            Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, $"{users}/{user.GetProperty("userId").GetString()}", null)).Status);
    }

    private Task<Reply> SaveTvdbAsync(string value = TvdbKey, string service = "tvdb") => _admin.SendAsync(HttpMethod.Put, $"/api/admin/integrations/{service}", new { value });

    private async Task DrainTvdbAsync()
    {
        while (await _tvdb.ProcessNextAsync(Cancel))
        {
        }
    }

    private static string Plan(JsonElement title) => string.Join(" | ", title.GetProperty("seasons").EnumerateArray().Select(season =>
        $"S{season.GetProperty("number")} {season.GetProperty("owned")}/{season.GetProperty("aired")}: " + string.Join(", ", season.GetProperty("episodes").EnumerateArray().Select(episode =>
            $"{episode.GetProperty("number")} {episode.GetProperty("title").GetString() ?? "-"} {episode.GetProperty("state").GetString()}"))));

    [Fact]
    public async Task Lista_z_tvdb_pokazuje_braki_i_uzupelnia_tytuly()
    {
        _tvdbAnswers["series/777/episodes/default/pol?page=0"] = (200, Episodes("Continuing", "https://zly.example/v4/x", (0, 1, Day(-900), "Specjalny"), (1, 1, Day(-800), "Pierwszy"), (1, 2, Day(-790), null), (1, 3, Day(-780), "Trzeci")));
        _tvdbAnswers["series/777/episodes/default/pol?page=1"] = (200, Episodes("Continuing", null, (2, 1, Day(-10), null), (2, 2, Day(0), "Dziś"), (2, 3, null, null)));
        _tvdbAnswers["series/777/episodes/default/eng?page=0"] = (200, Episodes("Continuing", null, (1, 1, Day(-800), "First"), (1, 2, Day(-790), "Second"), (2, 1, Day(-10), "New one")));
        await ImportSeenAsync(Series("s", tvdb: "777"), Episode("1", "s", 1, 1, title: "Z Jellyfina"), Episode("2", "s", 1, 2), Episode("sp", "s", 0, 9), _syncer.Movie("film", "Film", tmdb: "1", tvdb: "777"));

        // Bez klucza ani jednego zapytania, a strona wygląda jak dotąd.
        await DrainTvdbAsync();
        Assert.Empty(_tvdbRequests);
        var before = await TitleAsync("s");
        Assert.Equal((JsonValueKind.Null, "S1 /: 1 Z Jellyfina here, 2 - here | S0 /: 9 - here"), (before.GetProperty("comparison").ValueKind, Plan(before)));

        Assert.Equal(204, (await SaveTvdbAsync()).Status);
        await DrainTvdbAsync();
        Assert.Equal(["login", "series/777/episodes/default/pol?page=0", "series/777/episodes/default/pol?page=1", "series/777/episodes/default/eng?page=0"], _tvdbRequests);
        var title = await TitleAsync("s");
        Assert.Equal("same", title.GetProperty("comparison").GetString());
        // Odcinek z dzisiejszą datą jeszcze nie jest brakiem, a specjalnych nie liczymy.
        Assert.Equal("S1 2/3: 1 Z Jellyfina here, 2 Second here, 3 Trzeci missing | S2 0/1: 1 New one missing, 2 Dziś upcoming, 3 - unknown | S0 /: 9 - here", Plan(title));
        var english = (await _admin.GetAsync($"/api/movies/{await MediaAsync("s")}?lang=en")).Body;
        Assert.Contains("2 Second here", Plan(english));

        // Klucz i token nie trafiają do logów, a po usunięciu klucza dane znikają od razu i portal milczy.
        Assert.DoesNotContain(_logs, line => line.Contains(TvdbKey) || line.Contains("token-"));
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Delete, "/api/admin/integrations/tvdb", null)).Status);
        Assert.Equal(Plan(before), Plan(await TitleAsync("s")));
        _tvdbRequests.Clear();
        await SqlAsync("UPDATE catalog.tvdb_checks SET next_check_at = now()");
        await DrainTvdbAsync();
        Assert.Empty(_tvdbRequests);

        // Ten sam klucz przywraca dane bez pobierania.
        await SqlAsync("UPDATE catalog.tvdb_checks SET next_check_at = now() + interval '5 days'");
        await SaveTvdbAsync();
        await DrainTvdbAsync();
        Assert.Empty(_tvdbRequests);
        Assert.Equal(Plan(title), Plan(await TitleAsync("s")));
    }

    [Fact]
    public async Task Tvdb_odswieza_tylko_trwajace_i_pyta_o_zmiany()
    {
        _tvdbAnswers["series/1/episodes/default/pol?page=0"] = (200, Episodes("Continuing", null, (1, 1, Day(-9), "A")));
        _tvdbAnswers["series/2/episodes/default/pol?page=0"] = (200, Episodes("Ended", null, (1, 1, Day(-9), "B")));
        _tvdbAnswers["series/3/episodes/default/pol?page=0"] = (200, Episodes("Ended", null, (1, 1, Day(30), "C")));
        await ImportAsync(Series("trwa", tvdb: "1"), Series("koniec", tvdb: "2"), Series("zapowiedz", tvdb: "3"), Series("nieznany", tvdb: "4"), Series("bez", tmdb: "5"));
        await SaveTvdbAsync();
        await DrainTvdbAsync();
        // Komplet polskich tytułów, więc wystarczyło jedno zapytanie na serial.
        Assert.Equal(5, _tvdbRequests.Count);
        Assert.Equal((1L, 3L, 1L), (await SqlAsync("SELECT count(*) FROM catalog.tvdb_checks WHERE next_check_at = 'infinity'"),
            await SqlAsync("SELECT count(*) FROM catalog.tvdb_checks WHERE next_check_at BETWEEN now() + interval '29 days' AND now() + interval '40 days'"),
            await SqlAsync("SELECT count(*) FROM catalog.tvdb_checks WHERE NOT found AND next_check_at > now() + interval '29 days'")));
        var state = (await _admin.GetAsync("/api/admin/tvdb")).Body;
        Assert.Equal("""{"total":4,"done":4,"unknown":1,"failed":0,"noId":1,"waiting":0,"parts":0}""", state.GetProperty("titles").GetRawText());
        Assert.Equal(JsonValueKind.Null, state.GetProperty("logos").ValueKind);
        Assert.Single((await _admin.GetAsync("/api/admin/tvdb/no-id")).Body.EnumerateArray());

        _tvdbRequests.Clear();
        _unchanged = true;
        await SqlAsync("UPDATE catalog.tvdb_checks SET next_check_at = now() WHERE lookup = '1'");
        await DrainTvdbAsync();
        Assert.Equal(["series/1/episodes/default/pol?page=0 zmiany"], _tvdbRequests);
        Assert.Equal((1L, true), (await SqlAsync("SELECT count(*) FROM catalog.episodes WHERE title_pl = 'A'"), await SqlAsync("SELECT next_check_at > now() + interval '29 days' FROM catalog.tvdb_checks WHERE lookup = '1'")));

        // Ręczna prośba pobiera całość, także dla zakończonego serialu.
        _tvdbRequests.Clear();
        await YesterdayAsync();
        var asked = (await _admin.PostAsync("/api/admin/refresh", new { mediaIds = new[] { await MediaAsync("koniec"), await MediaAsync("bez") } })).Body;
        Assert.Equal(1, Int(asked, "tvdbTitles"));
        Assert.True((await _admin.GetAsync($"/api/admin/refresh/{await MediaAsync("koniec")}")).Body.GetProperty("tvdb").GetProperty("waiting").GetBoolean());
        await DrainTvdbAsync();
        Assert.Equal(["series/2/episodes/default/pol?page=0"], _tvdbRequests);

        // Po zmianie ID stare odcinki nie są ważne.
        await SqlAsync("UPDATE catalog.external_ids SET value = '3000' WHERE provider = 'tvdb' AND value = '3'");
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM catalog.known_episodes WHERE title_pl = 'C'"));
    }

    [Fact]
    public async Task Id_tvdb_przychodzi_z_tmdb_bez_dodatkowego_pytania()
    {
        _answers["/3/tv/1"] = (200, """{"id":1,"external_ids":{"tvdb_id":555},"watch/providers":{"results":{}}}""");
        _tvdbAnswers["series/555/episodes/default/pol?page=0"] = (200, Episodes("Ended", null, (1, 1, Day(-9), "A"), (1, 2, Day(-8), "B")));
        await ImportSeenAsync(Series("s", tmdb: "1"), Episode("1", "s", 1, 1));
        await SaveTvdbAsync();
        await DrainTvdbAsync();
        Assert.Empty(_tvdbRequests);
        await EnableAsync();
        await DrainAsync();
        await DrainTvdbAsync();
        Assert.Single(_requests);
        Assert.Equal("S1 1/2: 1 A here, 2 B missing", Plan(await TitleAsync("s")));
    }

    [Fact]
    public async Task Serial_z_premier_nie_zatrzymuje_kolejki_tvdb()
    {
        UpcomingSeries(20, "Nowy serial", 60, 213, "Netflix", (1, 1, Day(9)));
        var answer = _answers["/3/tv/20"].Item2;
        Assert.Contains("\"external_ids\":{}", answer);
        _answers["/3/tv/20"] = (200, answer.Replace("\"external_ids\":{}", "\"external_ids\":{\"tvdb_id\":778}"));
        foreach (var (id, name) in new[] { (777, "Z serwera"), (778, "Z premier") })
            foreach (var language in new[] { "pol", "eng" })
                _tvdbAnswers[$"series/{id}/episodes/default/{language}?page=0"] = (200, Episodes("Continuing", null, (1, 1, Day(-8), name)));

        await StartAsync();
        await SearchPremieresAsync();
        await DrainAsync();
        await SaveTvdbAsync();
        await ImportSeenAsync(Series("s", tvdb: "777"), Episode("1", "s", 1, 1));
        await DrainTvdbAsync();

        // Najpierw to, co jest na serwerze, a znaleziona premiera za nim.
        Assert.Equal(["777", "778"], _tvdbRequests.Where(request => request.StartsWith("series/")).Select(request => request.Split('/')[1]).Distinct());
    }

    [Fact]
    public async Task Prosba_otwarcie_strony_i_odswiezenie_dopisuja_serial_do_kolejki_tvdb()
    {
        string Show(int id, string ids) => Pact.Replace("\"id\":70", $"\"id\":{id},\"watch/providers\":{{\"results\":{{}}}}").Replace("\"imdb_id\":\"tt5024734\"", ids);
        _answers["/3/tv/70"] = (200, Show(70, "\"tvdb_id\":778"));
        _answers["/3/tv/5"] = (200, Show(5, "\"tvdb_id\":777"));
        foreach (var id in new[] { 777, 778 })
            foreach (var language in new[] { "pol", "eng" })
                _tvdbAnswers[$"series/{id}/episodes/default/{language}?page=0"] = (200, Episodes("Continuing", null, (1, 1, Day(-8), "Odcinek")));
        string[] Asked() => [.. _tvdbRequests.Where(request => request.StartsWith("series/")).Select(request => request.Split('/')[1]).Distinct().Order()];
        await StartAsync();
        Assert.Equal(204, (await SaveTvdbAsync()).Status);
        await ImportSeenAsync(Series("s", tmdb: "5", tvdb: "777"), Episode("1", "s", 1, 1));
        await DrainAsync();
        await DrainTvdbAsync();
        Assert.Equal(["777"], Asked());

        // Serial z prośby, którego nie ma na żadnym serwerze.
        _tvdbRequests.Clear();
        var card = await CardAsync(_admin, new { link = "https://www.themoviedb.org/tv/70" });
        Assert.Equal(200, (await AskAsync(_admin, card, _syncer.InstanceId, 1)).Status);
        await DrainAsync();
        await DrainTvdbAsync();
        Assert.Equal(["778"], Asked());

        // Otwarta strona ze starymi danymi czeka w obu kolejkach za ręcznymi prośbami.
        var media = await MediaAsync("s");
        await SqlAsync("UPDATE catalog.vod_checks SET checked_at = now() - interval '8 days'; UPDATE catalog.tvdb_checks SET checked_at = now() - interval '8 days'");
        Assert.Equal(200, (await _admin.GetAsync($"/api/movies/{media}")).Status);
        Assert.Equal(("2", "2"), (await QueueAsync("tmdb"), await QueueAsync("tvdb")));
        Assert.Equal(200, (await _admin.PostAsync("/api/admin/refresh", new { mediaIds = new[] { media } })).Status);
        Assert.Equal(("1", "1"), (await QueueAsync("tmdb"), await QueueAsync("tvdb")));
        _tvdbRequests.Clear();
        await DrainAsync();
        await DrainTvdbAsync();
        Assert.Equal(["777"], Asked());
        Assert.Equal("", await QueueAsync("tvdb"));
    }

    [Fact]
    public async Task Token_wygasa_klucz_z_pinem_i_test()
    {
        _tvdbAnswers["series/1/episodes/default/pol?page=0"] = (200, Episodes("Ended", null, (1, 1, Day(-9), "A")));
        await ImportAsync(Series("s", tvdb: "1"));
        await SaveTvdbAsync();
        await DrainTvdbAsync();

        // Unieważniony token: jedno nowe logowanie i powtórka.
        _tvdbRequests.Clear();
        _revoked = _logins;
        async Task AgainAsync()
        {
            await YesterdayAsync();
            await _admin.PostAsync("/api/admin/refresh", new { mediaIds = new[] { await MediaAsync("s") } });
            await DrainTvdbAsync();
        }
        await AgainAsync();
        Assert.Equal(["series/1/episodes/default/pol?page=0", "login", "series/1/episodes/default/pol?page=0"], _tvdbRequests);

        // Zły klucz zatrzymuje wszystko, także następne pytania.
        _pinNeeded = "abcd12";
        _revoked = _logins;
        await AgainAsync();
        _tvdbRequests.Clear();
        await DrainTvdbAsync();
        Assert.Empty(_tvdbRequests);
        Assert.Equal("invalid_key", (await _admin.GetAsync("/api/admin/tvdb/alert")).Body.GetProperty("alert").GetString());
        async Task<string?> TestKeyAsync(string? value)
        {
            var test = (await _admin.PostAsync("/api/admin/integrations/tvdb/tests", new { value })).Body.GetProperty("testId").GetString();
            Assert.True(await _tester.ProcessNextAsync(Cancel));
            Assert.Equal(404, (await _admin.GetAsync($"/api/admin/integrations/tmdb/tests/{test}")).Status);
            return (await _admin.GetAsync($"/api/admin/integrations/tvdb/tests/{test}")).Body.GetProperty("result").GetString();
        }
        Assert.Equal("invalid_key", await TestKeyAsync(null));

        // Z PIN-em działa, a PIN-u ani jego końcówki nikt nie zobaczy.
        Assert.Equal(204, (await SaveTvdbAsync("abcd12", "tvdb-pin")).Status);
        Assert.Equal("works", await TestKeyAsync(null));
        Assert.Equal("works", await TestKeyAsync(TvdbKey));
        Assert.Equal("invalid_key", await TestKeyAsync("inny-klucz-0123456789"));
        await DrainTvdbAsync();
        Assert.Null((await _admin.GetAsync("/api/admin/tvdb/alert")).Body.GetProperty("alert").GetString());
        var saved = (await _admin.GetAsync("/api/admin/integrations")).Body.GetProperty("keys").EnumerateArray().Single(key => key.GetProperty("service").GetString() == "tvdb-pin");
        Assert.Equal(JsonValueKind.Null, saved.GetProperty("hint").ValueKind);
        Assert.DoesNotContain(_logs, line => line.Contains("abcd12"));
    }

    [Fact]
    public async Task Tvdb_ma_wlasny_skan_i_zatrzymanie()
    {
        await SaveTvdbAsync();
        await ImportAsync(); // Pierwsza synchronizacja kończy skan wybrany przy zatwierdzaniu.
        await DrainTvdbAsync();
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, "/api/admin/tvdb", new { paused = false, batchLimit = 1 })).Status);
        await ImportAsync(Series("a", tvdb: "1"), Series("b", tvdb: "2"));
        await DrainTvdbAsync();
        Assert.Empty(_tvdbRequests);
        Assert.Equal("choice", (await _admin.GetAsync("/api/admin/tvdb/alert")).Body.GetProperty("alert").GetString());
        var scan = (await _admin.GetAsync("/api/admin/tvdb")).Body.GetProperty("scans")[0].GetProperty("scanId").GetString();
        Assert.Equal(204, (await _admin.PostAsync($"/api/admin/tvdb/scans/{scan}", new { action = "start", options = new { mode = "normal" } })).Status);

        _tvdbAnswers["series/1/episodes/default/pol?page=0"] = _tvdbAnswers["series/2/episodes/default/pol?page=0"] = (429, "");
        await DrainTvdbAsync();
        Assert.Equal(2, _tvdbRequests.Count); // Logowanie i jedna odmowa.
        var state = (await _admin.GetAsync("/api/admin/tvdb")).Body;
        Assert.Equal(("rate_limited", "stopped"), (state.GetProperty("error").GetString(), state.GetProperty("scans")[0].GetProperty("state").GetString()));
        // TMDB działa dalej.
        Assert.Equal(JsonValueKind.Null, (await _admin.GetAsync("/api/admin/tmdb")).Body.GetProperty("error").ValueKind);

        // Dziwna odpowiedź to nie pusta lista.
        await SqlAsync("UPDATE catalog.tvdb_settings SET error = NULL, paused_until = NULL");
        await SqlAsync("UPDATE catalog.tvdb_scans SET resume_at = NULL");
        foreach (var strange in new[] { "[]", "{}", """{"data":{"series":{}}}""", "nie json" })
        {
            _tvdbAnswers["series/1/episodes/default/pol?page=0"] = _tvdbAnswers["series/2/episodes/default/pol?page=0"] = (200, strange);
            await _admin.PostAsync($"/api/admin/tvdb/scans/{scan}", new { action = "start", options = new { mode = "normal" } });
            Assert.False(await _tvdb.ProcessNextAsync(Cancel));
            Assert.Equal("unavailable", (await _admin.GetAsync("/api/admin/tvdb")).Body.GetProperty("error").GetString());
            await SqlAsync("UPDATE catalog.tvdb_queue SET attempts = 0");
        }

        // Serial bez odcinków to poprawna odpowiedź.
        _tvdbAnswers["series/1/episodes/default/pol?page=0"] = _tvdbAnswers["series/2/episodes/default/pol?page=0"] = (200, """{"data":{"series":{"status":{"name":"Upcoming"}},"episodes":null}}""");
        await _admin.PostAsync($"/api/admin/tvdb/scans/{scan}", new { action = "start", options = new { mode = "normal" } });
        await DrainTvdbAsync();
        Assert.Equal(2L, await SqlAsync("SELECT count(*) FROM catalog.tvdb_checks WHERE found AND status = 'Upcoming'"));
    }

    [Fact]
    public async Task Postep_serialu_liczy_wyemitowane_odcinki_z_tvdb()
    {
        _tvdbAnswers["series/777/episodes/default/pol?page=0"] = (200, Episodes("Continuing", null,
            (0, 1, Day(-900), "Specjalny"), (1, 1, Day(-800), "A"), (1, 2, Day(-790), "B"), (1, 3, Day(-780), "C"), (2, 1, Day(9), "Przyszły")));
        await ImportSeenAsync(Series("s", tvdb: "777"), Episode("1", "s", 1, 1), Episode("2", "s", 1, 2));
        await SaveTvdbAsync();
        await DrainTvdbAsync();
        var id = await MediaAsync("s");
        async Task<string> MarkAsync(params string[] parts)
        {
            Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, "/api/history", new { mediaId = id, watched = true, parts })).Status);
            var history = (await _admin.GetAsync($"/api/movies/{id}/mine")).Body.GetProperty("history");
            return $"{history.GetProperty("episodes")}/{history.GetProperty("total")} {history.GetProperty("watched")} {history.GetProperty("listed")}";
        }

        // Oba pliki z serwera to jeszcze nie cały serial, bo brakuje wyemitowanego odcinka. Można go oznaczyć, choć nie ma go na serwerze.
        Assert.Equal("2/3 False True", await MarkAsync("1x1", "1x2"));
        Assert.Equal("3/3 True True", await MarkAsync("1x3"));
        // Odcinka, którego jeszcze nie było, oznaczyć się nie da.
        Assert.Equal(404, (await _admin.SendAsync(HttpMethod.Put, "/api/history", new { mediaId = id, watched = true, parts = new[] { "2x1" } })).Status);
        // Emisja kolejnego odcinka sprawia, że serial znów jest w trakcie.
        await SqlAsync("UPDATE catalog.episodes SET air_date = current_date - 2 WHERE season_number = 2");
        Assert.Equal("3/4 False True", await MarkAsync("1x3"));
    }
}
