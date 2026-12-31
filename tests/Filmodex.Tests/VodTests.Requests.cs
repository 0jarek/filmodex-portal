using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Filmodex.Api;
using Filmodex.Api.Notices;
using Filmodex.Data;
using Filmodex.Worker.Mail;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Filmodex.Tests;

/// <summary>Prośby o tytuł i powiadomienia, na atrapach TMDB i poczty.</summary>
public sealed partial class VodTests
{
    private const string Matrix = """
        {"id":603,"title":"Matriks","original_title":"The Matrix","original_language":"en","release_date":"1999-03-30","poster_path":"/matrix.jpg","imdb_id":"tt0133093","translations":{"translations":[{"iso_639_1":"en","data":{"title":""}}]}}
        """;
    private const string Pact = """
        {"id":70,"name":"Pakt","original_name":"Pakt","original_language":"pl","first_air_date":"2015-11-08","external_ids":{"imdb_id":"tt5024734"},
         "translations":{"translations":[{"iso_639_1":"en","data":{"name":"The Pact"}}]},"last_episode_to_air":{"season_number":2,"episode_number":1},
         "seasons":[{"season_number":0,"episode_count":4},{"season_number":1,"episode_count":2},{"season_number":2,"episode_count":3},{"season_number":3,"episode_count":2}]}
        """;

    private static Task<Reply> CheckAsync(Browser browser, object title, string lang = "pl") => browser.PostAsync($"/api/requests/check?lang={lang}", title);
    private static Task<Reply> AskAsync(Browser browser, JsonElement card, Guid server, params int[] seasons) =>
        browser.PostAsync("/api/requests", new { askedId = card.GetProperty("title").GetProperty("askedId").GetGuid(), instanceId = server, seasons });

    /// <summary>Sprawdza link do końca: razem z odpowiedzią TMDB.</summary>
    private async Task<JsonElement> CardAsync(Browser browser, object title, string lang = "pl")
    {
        await CheckAsync(browser, title, lang);
        await DrainDetailsAsync();
        var reply = await CheckAsync(browser, title, lang);
        Assert.Equal(200, reply.Status);
        return reply.Body;
    }

    private static object Link(int movie) => new { link = $"https://www.themoviedb.org/movie/{movie}" };
    private static async Task<JsonElement[]> MyRequestsAsync(Browser browser) => Items((await browser.GetAsync("/api/requests?lang=pl")).Body, "requests");
    private static async Task<string> StatesAsync(Browser browser) => string.Join(", ", (await MyRequestsAsync(browser)).Select(row =>
        $"{row.GetProperty("title").GetProperty("title").GetString()} {row.GetProperty("request").GetProperty("state").GetString()} {Int(row.GetProperty("request"), "people")}").Order());
    private static async Task<string> NoticesAsync(Browser browser) => string.Join(", ", Items((await browser.GetAsync("/api/notices?lang=pl")).Body is var body && body.ValueKind == JsonValueKind.Array
        ? JsonSerializer.SerializeToElement(new { all = body }) : default, "all").Select(notice => $"{notice.GetProperty("kind").GetString()} {Int(notice, "count")}{(notice.GetProperty("unread").GetBoolean() ? "" : " przeczytane")}").Order());
    private static async Task<int> UnreadAsync(Browser browser) => Int((await browser.GetAsync("/api/notices/summary")).Body, "unread");

    private NoticeService Notices => _api.Services.GetRequiredService<NoticeService>();
    private Task<object?> UserSqlAsync(string sql) => _database.RunAsync(DbRole.UserData, sql);
    private Task AssignAsync(Guid user, Syncer server) => CopiesSqlAsync($"INSERT INTO availability.user_assignments (user_id, instance_id, granted_by) VALUES ('{user}', '{server.InstanceId}', '{user}')");
    private Task<Reply> UnassignAsync(Guid user, Syncer server) => _admin.SendAsync(HttpMethod.Delete, $"/api/admin/instances/{server.InstanceId}/users/{user}", null);
    private Task<Reply> DecideAsync(Browser browser, Guid request, string state, string? reason = null) => browser.SendAsync(HttpMethod.Put, $"/api/admin/requests/{request}", new { state, reason });

    private async Task ProcessAsync()
    {
        var processor = new Filmodex.Worker.Import.SyncProcessor(NpgsqlDataSource.Create(_database.ConnectionString(DbRole.Availability)),
            new Filmodex.Worker.Import.CatalogMatcher(NpgsqlDataSource.Create(_database.ConnectionString(DbRole.Catalog))), Microsoft.Extensions.Logging.Abstractions.NullLogger<Filmodex.Worker.Import.SyncProcessor>.Instance);
        while (await processor.ProcessNextAsync(Cancel))
        {
        }
    }

    private async Task ChangeAsync(Syncer server, params object[] items)
    {
        await server.ChangesAsync(server.NextRevision(), items);
        await ProcessAsync();
    }

    [Fact]
    public async Task Prosba_przechodzi_od_linku_do_spelnienia()
    {
        _answers["/3/movie/603"] = (200, Matrix);
        _answers["/3/find/tt0133093"] = (200, """{"movie_results":[{"id":603}],"tv_results":[]}""");
        _images["matrix.jpg"] = (200, Image(342, 513));
        await ImportSeenAsync(_syncer.Movie("mam", "Mam to", tmdb: "1"));
        await _syncer.Plugin.StatusAsync(_api); // Tu portal uznaje pierwszy import za skończony.
        await EnableAsync();
        await DrainAsync();
        var (ola, olaId) = await PersonAsync();
        var (jan, janId) = await PersonAsync();
        var (keeper, _) = await PersonAsync(false, _syncer.InstanceId);
        var (stranger, _) = await PersonAsync();
        await AssignAsync(olaId, _syncer);
        await AssignAsync(janId, _syncer);
        _requests.Clear();
        _imageRequests.Clear();

        // Obcy adres nie wywołuje żadnego zapytania.
        Assert.Equal("invalid_title_link", (await CheckAsync(ola, new { link = "https://www.themoviedb.org.zly.example/movie/603" })).ErrorCode);
        Assert.Equal(401, (await CheckAsync(_api.NewBrowser(), Link(603))).Status);

        // Najpierw sam numer, a po odpowiedzi TMDB tytuł, rok i plakat. Drugie sprawdzenie i link z IMDb o nic już nie pytają o tytuł z TMDB.
        var first = (await CheckAsync(ola, Link(603))).Body.GetProperty("title");
        Assert.Equal(("waiting", true), (first.GetProperty("status").GetString(), first.GetProperty("waiting").GetBoolean()));
        Assert.Equal("title_unknown", (await AskAsync(ola, (await CheckAsync(ola, Link(603))).Body, _syncer.InstanceId)).ErrorCode);
        var card = await CardAsync(ola, Link(603));
        var title = card.GetProperty("title");
        Assert.Equal(("found", "Matriks", 1999, "movie", "https://www.themoviedb.org/movie/603"), (title.GetProperty("status").GetString(), title.GetProperty("title").GetString(), Int(title, "year"),
            title.GetProperty("type").GetString(), title.GetProperty("link").GetString()));
        Assert.Equal("The Matrix", (await CheckAsync(ola, Link(603), "en")).Body.GetProperty("title").GetProperty("title").GetString());
        Assert.Equal(title.GetProperty("askedId").GetGuid(), (await CheckAsync(ola, new { link = "imdb.com/title/tt0133093" })).Body.GetProperty("title").GetProperty("askedId").GetGuid());
        Assert.Equal($"GET /3/movie/603?language=pl-PL&append_to_response=external_ids,translations&api_key={Key}", Assert.Single(_requests));
        Assert.Equal("/t/p/w342/matrix.jpg", Assert.Single(_imageRequests));
        using (var poster = new HttpRequestMessage(HttpMethod.Get, new Uri(_api.Address, title.GetProperty("posterUrl").GetString())))
            Assert.Equal(401, (int)(await _api.Http.SendAsync(poster, Cancel)).StatusCode);

        // Prośba i „Też chcę”. Dla zwykłej osoby jest tylko liczba chętnych.
        Assert.Equal("not_found", (await AskAsync(stranger, card, _syncer.InstanceId)).ErrorCode);
        Assert.Equal(200, (await AskAsync(ola, card, _syncer.InstanceId)).Status);
        Assert.Equal("Matriks new 1", await StatesAsync(ola));
        var open = Assert.Single(Items((await CheckAsync(jan, Link(603))).Body, "open"));
        Assert.Equal((1, false), (Int(open, "people"), open.GetProperty("mine").GetBoolean()));
        var id = open.GetProperty("requestId").GetGuid();
        Assert.Equal(404, (await stranger.PostAsync($"/api/requests/{id}/people", new { })).Status);
        Assert.Empty(Items((await CheckAsync(stranger, Link(603))).Body, "open"));
        Assert.Empty(await MyRequestsAsync(jan));
        Assert.Equal(204, (await jan.PostAsync($"/api/requests/{id}/people", new { })).Status);
        Assert.Equal(204, (await jan.PostAsync($"/api/requests/{id}/people", new { })).Status);
        Assert.Equal("Matriks new 2", await StatesAsync(ola));
        Assert.DoesNotContain("Osoba testowa", (await ola.GetAsync("/api/requests?lang=pl")).Body.GetRawText());

        // Administrator serwera widzi nazwiska i liczbę nowych. Inni nie mają tu wstępu.
        Assert.Equal(403, (await ola.GetAsync("/api/admin/requests")).Status);
        Assert.Equal(403, (await DecideAsync(ola, id, "accepted")).Status);
        Assert.Equal(1, Int((await keeper.GetAsync("/api/notices/summary")).Body, "newRequests"));
        Assert.Equal(0, Int((await ola.GetAsync("/api/notices/summary")).Body, "newRequests"));
        Assert.Equal("new_request 1", await NoticesAsync(keeper));
        Assert.Contains("new_request 1", await NoticesAsync(_admin));
        var row = Assert.Single(Items((await keeper.GetAsync("/api/admin/requests?lang=pl")).Body, "requests"));
        Assert.Equal(2, row.GetProperty("people").GetArrayLength());
        var (otherKeeper, _) = await PersonAsync(false, (await Syncer.CreateAsync(_api, _admin)).InstanceId);
        Assert.Empty(Items((await otherKeeper.GetAsync($"/api/admin/requests?server={_syncer.InstanceId}")).Body, "requests"));
        Assert.Equal(404, (await DecideAsync(otherKeeper, id, "accepted")).Status);

        // Odrzucenie wymaga powodu, a powód jest zwykłym tekstem. Ta sama decyzja drugi raz nic nie wysyła.
        Assert.Equal(422, (await DecideAsync(keeper, id, "rejected", " \n ")).Status);
        Assert.Equal(422, (await DecideAsync(keeper, id, "done")).Status);
        Assert.Equal(204, (await DecideAsync(keeper, id, "accepted")).Status);
        Assert.Equal(204, (await DecideAsync(keeper, id, "accepted")).Status);
        Assert.Equal(204, (await DecideAsync(keeper, id, "rejected", "Brak\nmiejsca <b>")).Status);
        Assert.Equal("request_accepted 1, request_rejected 1", await NoticesAsync(ola));
        Assert.DoesNotContain("Brak miejsca", (await keeper.GetAsync("/api/notices")).Body.GetRawText()); // Tu jest tylko „nowa prośba”.
        Assert.Contains("Brak miejsca", (await ola.GetAsync("/api/notices")).Body.GetRawText());
        Assert.Equal("Brak miejsca <b>", Assert.Single(await MyRequestsAsync(ola)).GetProperty("request").GetProperty("reason").GetString());
        Assert.Equal(204, (await DecideAsync(keeper, id, "accepted")).Status);

        // Tytuł się pojawia: prośba spełnia się sama, a kolejnej nie da się złożyć.
        await ImportAsync(_syncer.Movie("mam", "Mam to", tmdb: "1"), _syncer.Movie("nowy", "Matrix z serwera", tmdb: "603"));
        await Notices.CollectAsync(Cancel);
        await Notices.CollectAsync(Cancel);
        Assert.Equal("Matrix z serwera done 2", await StatesAsync(ola));
        Assert.Equal("request_accepted 2, request_done 1, request_rejected 1", await NoticesAsync(jan));
        Assert.Equal("request_done", (await DecideAsync(keeper, id, "rejected", "Późno")).ErrorCode);
        card = (await CheckAsync(ola, Link(603))).Body;
        Assert.True(Assert.Single(Items(card.GetProperty("title"), "servers")).GetProperty("here").GetBoolean());
        Assert.Equal("already_here", (await AskAsync(ola, card, _syncer.InstanceId)).ErrorCode);

        // Przeczytane jest tylko to, co ktoś przeczytał.
        Assert.Equal(3, await UnreadAsync(ola));
        Assert.Equal(204, (await ola.PostAsync("/api/notices/read", new { })).Status);
        Assert.Equal((0, 3), (await UnreadAsync(ola), await UnreadAsync(jan)));
        // Tytułów próśb nie ma w logach ani w dzienniku.
        Assert.DoesNotContain(_logs, line => line.Contains("Matri", StringComparison.Ordinal));
        Assert.DoesNotContain("Matri", (await _admin.GetAsync("/api/admin/audit")).Body.GetRawText());
    }

    [Fact]
    public async Task Prosba_o_sezony_czeka_na_wyemitowane_odcinki()
    {
        _answers["/3/tv/70"] = (200, Pact);
        await ImportSeenAsync(Series("s", tmdb: "70"), Episode("1", "s", 1, 1));
        await EnableAsync();
        var card = await CardAsync(_admin, new { link = "https://www.themoviedb.org/tv/70-pakt/season/1" });
        Assert.Equal(1, Int(card, "season"));
        Assert.Equal(["1 2 2", "2 3 1", "3 2 0"], Items(card.GetProperty("title"), "seasons").Select(season => $"{season.GetProperty("number")} {season.GetProperty("episodes")} {season.GetProperty("aired")}"));
        Assert.Equal("already_here", (await AskAsync(_admin, card, _syncer.InstanceId)).ErrorCode);
        Assert.Equal(422, (await AskAsync(_admin, card, _syncer.InstanceId, 9)).Status);
        Assert.Equal(422, (await AskAsync(_admin, card, _syncer.InstanceId, 0)).Status);
        Assert.Equal(200, (await AskAsync(_admin, card, _syncer.InstanceId, 2, 1)).Status);
        Assert.Equal(200, (await AskAsync(_admin, card, _syncer.InstanceId, 3)).Status);

        async Task<string> DoneAsync()
        {
            await Notices.CollectAsync(Cancel);
            return string.Join(" ", (await MyRequestsAsync(_admin)).Select(row => row.GetProperty("request")).Select(row => $"{row.GetProperty("seasons")}{row.GetProperty("state").GetString()}").Order());
        }
        Assert.Equal("[1,2]new [3]new", await DoneAsync());
        // Plik z dwoma odcinkami ma oba. Drugiego sezonu jeszcze nie ma.
        await ChangeAsync(_syncer, Episode("12", "s", 1, 1, end: 2));
        Assert.Equal("[1,2]new [3]new", await DoneAsync());
        // Z drugiego sezonu wyszedł na razie jeden odcinek z trzech. Trzeci nie wyszedł wcale.
        await ChangeAsync(_syncer, Episode("21", "s", 2, 1));
        Assert.Equal("[1,2]done [3]new", await DoneAsync());
        Assert.Equal([1, 2], Items(Assert.Single(Items((await CheckAsync(_admin, new { mediaId = await MediaAsync("s") })).Body.GetProperty("title"), "servers")), "complete").Select(number => number.GetInt32()));

        // Lista z TVDB ma pierwszeństwo przed liczbą z TMDB.
        await _database.RunAsync(DbRole.Migrator, $"""
            UPDATE catalog.tvdb_settings SET enabled = true;
            INSERT INTO catalog.external_ids (type, provider, value, media_id) VALUES ('series', 'tvdb', '777', '{await MediaAsync("s")}');
            INSERT INTO catalog.tvdb_checks (media_id, lookup, found, checked_at, next_check_at) SELECT media_id, lookup, true, now(), now() + interval '1 day' FROM catalog.tvdb;
            INSERT INTO catalog.episodes (media_id, season_number, episode_number, air_date, source) SELECT media_id, 3, n, current_date - 10 * n, 'tvdb' FROM catalog.tvdb, generate_series(1, 2) n
            """);
        await ChangeAsync(_syncer, Episode("31", "s", 3, 1));
        Assert.Equal("[1,2]done [3]new", await DoneAsync());
        await ChangeAsync(_syncer, Episode("32", "s", 3, null, date: Day(-20)));
        Assert.Equal("[1,2]done [3]done", await DoneAsync());
    }

    [Fact]
    public async Task Bez_tmdb_portal_sprawdza_tylko_zapis_linku()
    {
        await ImportSeenAsync(_syncer.Movie("a", "Z IMDb", imdb: "tt0000123"));
        // Link do filmu z TMDB ma typ, a link z IMDb wymaga wyboru.
        var film = (await CheckAsync(_admin, Link(603))).Body;
        Assert.Equal("unverified", film.GetProperty("title").GetProperty("status").GetString());
        Assert.Equal(200, (await AskAsync(_admin, film, _syncer.InstanceId)).Status);
        var unknown = (await CheckAsync(_admin, new { link = "https://www.imdb.com/title/tt0133093/" })).Body;
        Assert.Equal(JsonValueKind.Null, unknown.GetProperty("title").GetProperty("type").ValueKind);
        Assert.Equal(422, (await AskAsync(_admin, unknown, _syncer.InstanceId)).Status);
        var asked = unknown.GetProperty("title").GetProperty("askedId").GetGuid();
        Assert.Equal(200, (await _admin.PostAsync("/api/requests", new { askedId = asked, instanceId = _syncer.InstanceId, type = "movie" })).Status);
        // Tytuł z katalogu portal rozpoznaje sam.
        var known = (await CheckAsync(_admin, new { link = "https://www.imdb.com/title/tt0000123/" })).Body.GetProperty("title");
        Assert.Equal(("found", "Z IMDb", "movie"), (known.GetProperty("status").GetString(), known.GetProperty("title").GetString(), known.GetProperty("type").GetString()));
        Assert.Empty(_requests);

        // Klucz dochodzi później. Oba wpisy okazują się tym samym tytułem, a spełnia je jeden plik.
        _answers["/3/movie/603"] = (200, Matrix);
        _answers["/3/find/tt0133093"] = (200, """{"movie_results":[{"id":603}],"tv_results":[]}""");
        await EnableAsync();
        await UserSqlAsync("SELECT user_data.tidy_requests()");
        await DrainDetailsAsync();
        Assert.Equal("Matriks new 1, Matriks new 1", await StatesAsync(_admin));
        await ChangeAsync(_syncer, _syncer.Movie("m", "Matrix", tmdb: "603"));
        await Notices.CollectAsync(Cancel);
        Assert.Equal("Matrix done 1, Matrix done 1", await StatesAsync(_admin));

        // Numer, którego TMDB nie zna, i tytuł bez numeru.
        await CheckAsync(_admin, Link(604));
        await DrainDetailsAsync();
        Assert.Equal("title_unknown", (await CheckAsync(_admin, Link(604))).ErrorCode);
        Assert.Equal("title_without_id", (await CheckAsync(_admin, new { mediaId = Guid.NewGuid() })).ErrorCode);
    }

    [Fact]
    public async Task Dwie_osoby_naraz_daja_jedna_prosbe_a_limit_obowiazuje()
    {
        await ImportSeenAsync(_syncer.Movie("a", "A", tmdb: "1"));
        var people = new List<Browser>();
        for (var index = 0; index < 4; index++)
        {
            var (browser, id) = await PersonAsync();
            await AssignAsync(id, _syncer);
            people.Add(browser);
        }

        using var second = new TestApi(_database);
        for (var round = 100; round < 105; round++)
        {
            var card = (await CheckAsync(people[0], Link(round))).Body;
            var replies = await Task.WhenAll(people.Select((person, index) => AskAsync(index % 2 == 0 ? person : person.At(second), card, _syncer.InstanceId)));
            Assert.All(replies, reply => Assert.Equal(200, reply.Status));
            Assert.Single(replies.Select(reply => reply.Body.GetProperty("requestId").GetGuid()).Distinct());
        }

        Assert.Equal((5L, 20L), (await UserSqlAsync("SELECT count(*) FROM user_data.requests"), await UserSqlAsync("SELECT count(*) FROM user_data.request_people")));
        Assert.Equal(5L, await UserSqlAsync("SELECT count(*) FROM user_data.notices WHERE kind = 'new_request'"));

        // Limit, także przy kliknięciach w tej samej chwili.
        Assert.Equal(403, (await people[0].SendAsync(HttpMethod.Put, "/api/admin/requests/settings", new { maxOpen = 50 })).Status);
        Assert.Equal(422, (await _admin.SendAsync(HttpMethod.Put, "/api/admin/requests/settings", new { maxOpen = 0 })).Status);
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, "/api/admin/requests/settings", new { maxOpen = 6 })).Status);
        var more = await Task.WhenAll(Enumerable.Range(200, 4).Select(async movie => await AskAsync(people[0], (await CheckAsync(people[0], Link(movie))).Body, _syncer.InstanceId)));
        Assert.Equal([200, 409, 409, 409], more.Select(reply => reply.Status).Order());
        Assert.Contains(more, reply => reply.ErrorCode == "too_many_requests_open");

        // Wycofanie: autor odchodzi, a prośba zostaje dla innych. Bez chętnych znika razem z powiadomieniem.
        var mine = await MyRequestsAsync(people[0]);
        foreach (var row in mine) Assert.Equal(204, (await people[0].SendAsync(HttpMethod.Delete, $"/api/requests/{row.GetProperty("request").GetProperty("requestId").GetGuid()}", null)).Status);
        Assert.Equal((5L, 5L), (await UserSqlAsync("SELECT count(*) FROM user_data.requests"), await UserSqlAsync("SELECT count(*) FROM user_data.notices WHERE kind = 'new_request'")));
        // Ostatni odchodzi w tej samej chwili, w której ktoś dołącza: albo prośba zostaje z nową osobą, albo znika i dołączyć się nie da.
        for (var round = 300; round < 306; round++)
        {
            var id = (await AskAsync(people[1], (await CheckAsync(people[1], Link(300))).Body, _syncer.InstanceId)).Body.GetProperty("requestId").GetGuid();
            var results = await Task.WhenAll(people[1].SendAsync(HttpMethod.Delete, $"/api/requests/{id}", null), people[2].PostAsync($"/api/requests/{id}/people", new { }));
            Assert.Equal(results[1].Status == 204 ? 1L : 0L, await UserSqlAsync($"SELECT count(*) FROM user_data.request_people WHERE request_id = '{id}'"));
            Assert.Contains(results[1].Status, new[] { 204, 404 });
            await people[2].SendAsync(HttpMethod.Delete, $"/api/requests/{id}", null);
        }
    }

    [Fact]
    public async Task Powiadomienia_zbieraja_zdarzenia_a_pierwszy_import_nic_nie_wysyla()
    {
        await ImportSeenAsync(_syncer.Movie("mam", "Mam", tmdb: "1"));
        var other = await Syncer.CreateAsync(_api, _admin);
        var (ola, olaId) = await PersonAsync();
        await AssignAsync(olaId, _syncer);
        await AssignAsync(olaId, other);
        // Tytuły są w katalogu, ale ich plików jeszcze nie ma.
        object[] films = [.. Enumerable.Range(100, 32).Select(id => other.Movie($"o{id}", $"Film {id}", tmdb: $"{id}"))];
        foreach (var id in Enumerable.Range(100, 32))
            Assert.Equal(200, (await _admin.PostAsync("/api/admin/movies", new { type = "movie", language = "pl", title = $"Film {id}", ids = new { tmdb = $"{id}" } })).Status);
        var ids = (await _admin.GetAsync("/api/movies?type=movie&lang=pl&q=Film")).Body;
        Assert.Equal(32, Int(ids, "total"));
        await UserSqlAsync($"INSERT INTO user_data.watchlist (user_id, media_id) SELECT '{olaId}', unnest(string_to_array('{await _database.RunAsync(DbRole.Catalog, "SELECT string_agg(media_id::text, ',') FROM catalog.media WHERE media_id NOT IN (SELECT media_id FROM catalog.external_ids WHERE value = '1')")}', ',')::uuid[])");
        Assert.Equal(200, (await AskAsync(ola, (await CheckAsync(ola, Link(100))).Body, other.InstanceId)).Status);

        // Pierwszy import drugiego serwera: 16 filmów i jeden bez numeru. Prośba jest spełniona, ale bez powiadomień.
        await other.FullAsync([.. films.Take(16), other.Movie("bez", "Bez numeru")]);
        await ProcessAsync();
        await other.Plugin.StatusAsync(_api);
        await Notices.CollectAsync(Cancel);
        Assert.Equal("Film 100 done 1", await StatesAsync(ola));
        Assert.Equal("", await NoticesAsync(ola));
        Assert.DoesNotContain("moderation", await NoticesAsync(_admin));

        // Następne 16 w dwóch porcjach to jedno powiadomienie.
        await ChangeAsync(other, [.. films.Skip(16).Take(8)]);
        await Notices.CollectAsync(Cancel);
        await ChangeAsync(other, [.. films.Skip(24), other.Movie("bez2", "Też bez numeru")]);
        await Notices.CollectAsync(Cancel);
        await Notices.CollectAsync(Cancel);
        Assert.Equal(("watchlist 16", 1), (await NoticesAsync(ola), await UnreadAsync(ola)));
        // Moderator dostaje jedno, z liczbą wszystkich czekających. Po decyzji znika.
        Assert.Contains("moderation 1", await NoticesAsync(_admin));
        var pending = (await _admin.GetAsync("/api/notices")).Body.EnumerateArray().Single(notice => notice.GetProperty("kind").GetString() == "moderation");
        Assert.Equal(2, Int(pending, "amount"));
        await _admin.PostAsync("/api/notices/read", new { });
        await Notices.CollectAsync(Cancel);
        Assert.Contains("moderation 1 przeczytane", await NoticesAsync(_admin));

        // Odebranie dostępu ukrywa wszystko, co mówi o tamtym serwerze.
        Assert.Equal(204, (await UnassignAsync(olaId, other)).Status);
        Assert.Equal(("", 0), (await NoticesAsync(ola), await UnreadAsync(ola)));
        Assert.Empty(await MyRequestsAsync(ola));

        // Serwer, który milczy od ponad doby: raz na przerwę, tylko dla jego administratorów.
        await _database.RunAsync(DbRole.SecretsApi, $"UPDATE integration.instances SET last_seen_at = now() - interval '25 hours' WHERE instance_id = '{other.InstanceId}'");
        await Notices.CollectAsync(Cancel);
        await Notices.CollectAsync(Cancel);
        Assert.Contains("server_silent 1", await NoticesAsync(_admin));
        Assert.Equal("", await NoticesAsync(ola));
        // Połączenie konta przez administratora serwera.
        await UserSqlAsync($"INSERT INTO user_data.links (link_id, instance_id, user_id, linked_at, by_server) VALUES (gen_random_uuid(), '{_syncer.InstanceId}', '{olaId}', now(), true)");
        Assert.Equal("linked 1", await NoticesAsync(ola));
    }

    private MailProcessor Post(MailServer? server = null) => new(NpgsqlDataSource.Create(_database.ConnectionString(DbRole.SecretsWorker)), NpgsqlDataSource.Create(_database.ConnectionString(DbRole.Availability)), NpgsqlDataSource.Create(_database.ConnectionString(DbRole.Catalog)), _database.Pictures(),
        new WorkerKey(_configuration), LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(new Recorder(_logs))).CreateLogger<MailProcessor>());

    private async Task SendMailAsync(MailProcessor? post = null)
    {
        while (await (post ?? Post()).ProcessNextAsync(Cancel))
        {
        }
    }

    private Task<Reply> SmtpAsync(string host, int port) => _admin.SendAsync(HttpMethod.Put, "/api/admin/mail", new { host, port, security = "none", senderAddress = "portal@example.test", senderName = "Portal" });

    /// <summary>Składa maile tak, jakby od zdarzeń minęło już dość czasu.</summary>
    private async Task ComposeAsync(int hours = 2) => await Notices.MailAsync(DateTimeOffset.UtcNow.AddHours(hours), Cancel);

    private Task<object?> MailLogAsync(string what = "status") =>
        _database.RunAsync(DbRole.SecretsApi, $"SELECT coalesce(string_agg({what}, ',' ORDER BY created_at, mail_id), '') FROM integration.mail_queue WHERE kind = 'notices'");

    private async Task<(Browser Browser, Guid Id, string Email)> MailPersonAsync()
    {
        var (browser, id) = await PersonAsync();
        await AssignAsync(id, _syncer);
        await _database.RunAsync(DbRole.Identity, $"UPDATE identity.users SET email_verified_at = now() WHERE user_id = '{id}'");
        return (browser, id, (string)(await _database.RunAsync(DbRole.Identity, $"SELECT email FROM identity.users WHERE user_id = '{id}'"))!);
    }

    private async Task<Guid> RequestAsync(Browser browser, int movie) => (await AskAsync(browser, (await CheckAsync(browser, Link(movie))).Body, _syncer.InstanceId)).Body.GetProperty("requestId").GetGuid();

    [Fact]
    public async Task Mail_sprawdza_dostep_przy_wysylaniu_i_daje_sie_wylaczyc()
    {
        _answers["/3/movie/603"] = (200, Matrix);
        _answers["/3/movie/604"] = (200, """{"id":604,"title":"Tajny tytuł","original_title":"Secret","original_language":"en","release_date":"2003-01-01"}""");
        await ImportSeenAsync(_syncer.Movie("mam", "Mam", tmdb: "1"));
        await EnableAsync();
        await using var server = new MailServer();
        await server.StartAsync();
        var (ola, olaId, email) = await MailPersonAsync();
        await CardAsync(ola, Link(603));
        await CardAsync(ola, Link(604));

        // Bez poczty nie ma wyboru, a zdarzenia nie czekają „na później”.
        Assert.False((await ola.GetAsync("/api/account/mail")).Body.GetProperty("canMail").GetBoolean());
        Assert.Equal("mail_not_configured", (await ola.SendAsync(HttpMethod.Put, "/api/account/mail", new { topics = new[] { "requests" } })).ErrorCode);
        var matrix = await RequestAsync(ola, 603);
        await DecideAsync(_admin, matrix, "accepted");
        await ComposeAsync();
        Assert.Equal(204, (await SmtpAsync(server.Host, server.Port)).Status);
        await ComposeAsync();
        Assert.Equal("", await MailLogAsync());

        // Domyślnie tylko odpowiedzi na własne prośby, od razu. Administrator nie dostaje maila o nowej prośbie.
        var choice = (await ola.GetAsync("/api/account/mail")).Body;
        Assert.Equal("""["requests","watchlist","tracking","linked","groups"] ["requests"] False""", $"{choice.GetProperty("available").GetRawText()} {choice.GetProperty("topics").GetRawText()} {choice.GetProperty("daily").GetBoolean()}");
        await DecideAsync(_admin, matrix, "rejected", "Brak miejsca");
        await Notices.MailAsync(DateTimeOffset.UtcNow, Cancel); // Zdarzenie jest zbyt świeże.
        Assert.Equal("", await MailLogAsync());
        await ComposeAsync();
        await ComposeAsync();
        // Kolejka zna tylko adres, a treść zaszyfrowana kluczem workera i tak nie zawiera tytułu.
        Assert.Equal("queued", await MailLogAsync());
        await SendMailAsync();
        var text = Assert.Single(await server.ReadAsync(email));
        Assert.Contains("- Matriks (1999). Powód: Brak miejsca", text);
        Assert.DoesNotContain("<img", text);
        var stop = System.Text.RegularExpressions.Regex.Match(text, "/unsubscribe#([0-9a-f]{32})").Groups[1].Value;
        Assert.Contains("/account#notices", text);

        // Język maila idzie za językiem strony. Wyłączenie działa bez logowania, także na maile z kolejki.
        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Put, "/api/account/language", new { language = "en" })).Status);
        await UserSqlAsync("UPDATE user_data.notice_mails SET created_at = now() - interval '2 hours'");
        await DecideAsync(_admin, matrix, "accepted");
        await ComposeAsync();
        await SendMailAsync();
        Assert.Contains("Accepted requests on Serwer domowy:\n- The Matrix (1999)", (await server.ReadAsync(email))[0].ReplaceLineEndings("\n"));
        await UserSqlAsync("UPDATE user_data.notice_mails SET created_at = now() - interval '2 hours'");
        await DecideAsync(_admin, matrix, "rejected", "Jednak nie");
        await ComposeAsync();
        Assert.Equal(204, (await _api.NewBrowser().SendAsync(HttpMethod.Post, $"/api/unsubscribe/{stop}", null)).Status);
        Assert.Equal(404, (await _api.NewBrowser().SendAsync(HttpMethod.Post, $"/api/unsubscribe/{Guid.NewGuid():N}", null)).Status);
        await SendMailAsync();
        Assert.Equal("sent,sent,skipped", await MailLogAsync());
        Assert.True((await ola.GetAsync("/api/account/mail")).Body.GetProperty("stopped").GetBoolean());
        await DecideAsync(_admin, matrix, "accepted");
        await ComposeAsync();
        Assert.Equal("sent,sent,skipped", await MailLogAsync());
        Assert.Equal(204, (await _api.NewBrowser().SendAsync(HttpMethod.Post, $"/api/unsubscribe/{stop}/undo", null)).Status);

        // Osoba traci serwer, gdy mail już czeka. Tytuł nie wychodzi.
        var secret = await RequestAsync(ola, 604);
        await UserSqlAsync("UPDATE user_data.notice_mails SET created_at = now() - interval '2 hours'");
        await DecideAsync(_admin, secret, "accepted");
        await ComposeAsync();
        Assert.Equal(204, (await UnassignAsync(olaId, _syncer)).Status);
        await SendMailAsync();
        Assert.Equal("sent,sent,skipped,skipped", await MailLogAsync());
        Assert.Equal(2, (await server.ReadAsync(email)).Count);
        Assert.DoesNotContain(_logs, line => line.Contains("Tajny", StringComparison.Ordinal) || line.Contains("Matri", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Przerwana_wysylka_nie_daje_drugiego_maila_a_awaria_serwera_go_nie_gubi()
    {
        await ImportSeenAsync(_syncer.Movie("mam", "Mam", tmdb: "1"));
        var (ola, _, email) = await MailPersonAsync();
        await Post().PublishKeyAsync(Cancel);
        async Task<Guid> EventAsync(int movie)
        {
            await UserSqlAsync("UPDATE user_data.notice_mails SET created_at = now() - interval '2 hours'");
            var request = await RequestAsync(ola, movie);
            Assert.Equal(204, (await DecideAsync(_admin, request, "accepted")).Status);
            await ComposeAsync();
            return request;
        }
        Task AgainAsync() => _database.RunAsync(DbRole.SecretsWorker, "UPDATE integration.mail_queue SET next_attempt_at = now() WHERE status = 'queued'");

        // Serwer nie działa: wiadomość czeka na następną próbę.
        Assert.Equal(204, (await SmtpAsync("127.0.0.1", 1)).Status);
        await EventAsync(100);
        await SendMailAsync();
        Assert.Equal("queued connection", await MailLogAsync("status || ' ' || coalesce(error, '')"));

        // Techniczna wiadomość, która przyszła później, idzie przed powiadomieniem.
        await using (var server = new MailServer())
        {
            await server.StartAsync();
            Assert.Equal(204, (await SmtpAsync(server.Host, server.Port)).Status);
            Assert.Equal(202, (await _admin.PostAsync("/api/admin/mail/test", new { email = "techniczna@example.test", language = "pl" })).Status);
            await AgainAsync();
            var post = Post();
            Assert.True(await post.ProcessNextAsync(Cancel));
            Assert.Single(await server.ReadAsync("techniczna@example.test"));
            Assert.Empty(await server.ReadAsync(email));
            await SendMailAsync(post);
            Assert.Single(await server.ReadAsync(email));
        }

        // Serwer odbiera treść i milczy, a worker w tej chwili pada. Nie wiadomo, czy mail doszedł, więc drugi raz nie wychodzi.
        using var silent = new SilentMail();
        Assert.Equal(204, (await SmtpAsync("127.0.0.1", silent.Port)).Status);
        await EventAsync(101);
        _ = Post().ProcessNextAsync(Cancel); // Porzucony, jak po zabiciu procesu.
        await silent.Received.Task.WaitAsync(TimeSpan.FromSeconds(20), Cancel);
        await AgainAsync();
        await SendMailAsync();
        Assert.Equal("sent,failed", await MailLogAsync());
        Assert.Equal(",interrupted", await MailLogAsync("coalesce(error, '')"));
        Assert.Equal(1, silent.Connections);

        // Zatrzymanie programu w tej samej chwili czeka na odpowiedź serwera i zapisuje wynik.
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        silent.Reset();
        await EventAsync(102);
        var sending = Post().ProcessNextAsync(stopping.Token);
        await silent.Received.Task.WaitAsync(TimeSpan.FromSeconds(20), Cancel);
        await stopping.CancelAsync();
        silent.Answer.SetResult();
        await sending;
        Assert.Equal("sent,failed,sent", await MailLogAsync());

        // Dwie repliki składają maile naraz: nadal po jednym.
        using var second = new TestApi(_database);
        await UserSqlAsync("UPDATE user_data.notice_mails SET created_at = now() - interval '2 hours'");
        await DecideAsync(_admin, await RequestAsync(ola, 103), "accepted");
        var later = DateTimeOffset.UtcNow.AddHours(2);
        await Task.WhenAll(Notices.MailAsync(later, Cancel), second.Services.GetRequiredService<NoticeService>().MailAsync(later, Cancel), Notices.MailAsync(later, Cancel));
        Assert.Equal("sent,failed,sent,queued", await MailLogAsync());
    }

    [Fact]
    public async Task Codzienny_mail_zbiera_wszystko_a_usuniete_konto_nic_nie_zostawia()
    {
        await ImportSeenAsync(_syncer.Movie("mam", "Mam", tmdb: "1"));
        await Post().PublishKeyAsync(Cancel);
        Assert.Equal(204, (await SmtpAsync("127.0.0.1", 1)).Status);
        var (ola, olaId, email) = await MailPersonAsync();
        Assert.Equal(422, (await ola.SendAsync(HttpMethod.Put, "/api/account/mail", new { topics = new[] { "backups" }, daily = true })).Status);
        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Put, "/api/account/mail", new { topics = new[] { "requests", "linked" }, daily = true, timeZone = "Asia/Tokyo", language = "pl" })).Status);
        await DecideAsync(_admin, await RequestAsync(ola, 100), "accepted");
        await DecideAsync(_admin, await RequestAsync(ola, 101), "accepted");

        // Najbliższa 18:00 w Tokio, czyli 9:00 UTC.
        var now = DateTimeOffset.UtcNow;
        var slot = new DateTimeOffset(now.UtcDateTime.Date.AddHours(9), TimeSpan.Zero);
        if (slot <= now) slot = slot.AddDays(1);
        await Notices.MailAsync(slot.AddMinutes(-1), Cancel);
        Assert.Equal("", await MailLogAsync());
        await Notices.MailAsync(slot.AddMinutes(1), Cancel);
        Assert.Equal("queued", await MailLogAsync());
        Assert.Equal(2L, await UserSqlAsync("SELECT count(*) FROM user_data.notices WHERE mail_id IS NOT NULL"));

        // Zmieniony adres: czekający mail nie idzie pod stary.
        Assert.Equal(2L, await _database.RunAsync(DbRole.Availability, $"SELECT count(*) FROM availability.mail_notices((SELECT mail_id FROM (SELECT '{await _database.RunAsync(DbRole.UserData, "SELECT mail_id FROM user_data.notice_mails")}'::uuid AS mail_id) m), '{email}')"));
        Assert.Equal(0L, await _database.RunAsync(DbRole.Availability, $"SELECT count(*) FROM availability.mail_notices('{await _database.RunAsync(DbRole.UserData, "SELECT mail_id FROM user_data.notice_mails")}', 'inny@example.test')"));

        // Usunięcie konta zabiera prośby, powiadomienia, wybór i czekający mail.
        await _database.RunAsync(DbRole.Identity, "UPDATE identity.sessions SET confirmed_at = now()");
        var deleted = await ola.SendAsync(HttpMethod.Delete, "/api/account", null);
        Assert.True(deleted.Status == 204, $"{deleted.Status} {deleted.Body}");
        foreach (var table in new[] { "requests", "request_people", "notices WHERE kind LIKE 'request%'", "notice_mails", $"mail_preferences WHERE user_id = '{olaId}'" })
            Assert.Equal(0L, await UserSqlAsync($"SELECT count(*) FROM user_data.{table}"));
        Assert.Equal("account_deleted", await _database.RunAsync(DbRole.SecretsApi, $"SELECT string_agg(kind, ',') FROM integration.mail_queue WHERE recipient = '{email}'"));
    }

    [Theory]
    [InlineData("user_data.requests")]
    [InlineData("user_data.request_people")]
    [InlineData("user_data.notices")]
    [InlineData("user_data.notice_mails")]
    [InlineData("user_data.mail_preferences")]
    [InlineData("identity.users")]
    public async Task Worker_i_wyszukiwarka_nie_czytaja_prosb_ani_powiadomien(string table)
    {
        foreach (var role in new[] { DbRole.Catalog, DbRole.Availability, DbRole.Search })
            await _database.AssertDeniedAsync(role, $"SELECT count(*) FROM {table}");
        await _database.AssertDeniedAsync(DbRole.Catalog, $"SELECT * FROM availability.mail_notices(gen_random_uuid(), '')");
        await _database.AssertDeniedAsync(DbRole.Availability, $"SELECT * FROM user_data.notice_rows(gen_random_uuid())");
    }

    /// <summary>Serwer poczty, który przyjmuje całą wiadomość, a odpowiada dopiero na polecenie testu.</summary>
    private sealed class SilentMail : IDisposable
    {
        private readonly TcpListener _listener = new(System.Net.IPAddress.Loopback, 0);

        public SilentMail()
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    var client = await _listener.AcceptTcpClientAsync();
                    Connections++;
                    _ = Task.Run(() => TalkAsync(client));
                }
            });
        }

        public int Port => ((System.Net.IPEndPoint)_listener.LocalEndpoint).Port;
        public int Connections { get; private set; }
        public TaskCompletionSource Received { get; private set; } = new();
        public TaskCompletionSource Answer { get; private set; } = new();
        public void Reset() => (Received, Answer) = (new(), new());

        private async Task TalkAsync(TcpClient client)
        {
            using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
            await using var writer = new StreamWriter(client.GetStream(), Encoding.ASCII) { AutoFlush = true, NewLine = "\r\n" };
            var (received, answer) = (Received, Answer);
            await writer.WriteLineAsync("220 atrapa");
            while (await reader.ReadLineAsync() is { } line)
            {
                if (line == "DATA")
                {
                    await writer.WriteLineAsync("354 dalej");
                    while (await reader.ReadLineAsync() is { } content && content != ".")
                    {
                    }

                    received.SetResult();
                    await answer.Task;
                }

                await writer.WriteLineAsync(line == "QUIT" ? "221 koniec" : "250 ok");
            }
        }

        public void Dispose() => _listener.Dispose();
    }
}
