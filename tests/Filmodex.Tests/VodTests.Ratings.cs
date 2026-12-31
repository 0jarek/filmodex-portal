using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Filmodex.Api.Ratings;
using Filmodex.Data;
using Filmodex.Worker.Ratings;
using Microsoft.AspNetCore.Http;
using Npgsql;

namespace Filmodex.Tests;

/// <summary>Oceny z zewnątrz na atrapach MDBList i pliku IMDb oraz ranking.</summary>
public sealed partial class VodTests
{
    private const string MdblistKey = "mdblistklucz0123456789abc";
    private MdblistProcessor _mdblist = null!;
    private ImdbFile _imdb = null!;
    private readonly ConcurrentQueue<string> _listRequests = new();
    /// <summary>Oceny pod ID. Tytułu spoza listy usługa nie zna.</summary>
    private readonly Dictionary<string, string> _listRatings = [];
    private int _listLimit = 1000, _listLeft = 1000, _listStatus = 200, _listOpen;
    private DateTimeOffset _listReset = DateTimeOffset.UtcNow.AddHours(5);
    private string? _listBody, _listRetry;

    private async Task MdblistAsync(HttpContext context)
    {
        var (request, response) = (context.Request, context.Response);
        Assert.Equal(1, Interlocked.Increment(ref _listOpen));
        try
        {
            var path = request.Path.Value!["/mdblist/".Length..];
            var ids = request.Method == "POST" ? (await JsonSerializer.DeserializeAsync<JsonElement>(request.Body)).GetProperty("ids").EnumerateArray().Select(id => id.ToString()).ToArray() : [];
            _listRequests.Enqueue(ids.Length > 0 ? $"{path} {string.Join(",", ids.Order(StringComparer.Ordinal))}" : path);
            Assert.True(ids.Length <= 200);
            if (request.Query["apikey"] != MdblistKey)
            {
                response.StatusCode = 401;
                return;
            }

            if (path != "user" && _listStatus is 200 or 429) _listLeft = Math.Max(0, _listLeft - 1);
            response.Headers["x-ratelimit-limit"] = $"{_listLimit}";
            response.Headers["x-ratelimit-remaining"] = $"{_listLeft}";
            response.Headers["x-ratelimit-reset"] = $"{_listReset.ToUnixTimeSeconds()}";
            if (path != "user" && _listStatus != 200)
            {
                response.StatusCode = _listStatus;
                if (_listRetry is not null) response.Headers.RetryAfter = _listRetry;
                return;
            }

            var provider = path.Split('/')[0];
            // Kolejność odpowiedzi nie ma nic wspólnego z kolejnością pytań.
            await response.WriteAsync(path == "user" ? """{"user_id":1}""" : _listBody ?? "[" + string.Join(",", ids.Where(_listRatings.ContainsKey).OrderDescending(StringComparer.Ordinal).Select(id =>
                $$"""{"id":9,"title":"x","ids":{"{{provider}}":{{(provider == "tmdb" ? id : $"\"{id}\"")}}},"ratings":{{_listRatings[id]}}}""")) + "]");
        }
        finally
        {
            Interlocked.Decrement(ref _listOpen);
        }
    }

    private byte[] _file = [];
    private int _fileStatus = 200;
    private string _tag = "\"a\"";
    private readonly ConcurrentQueue<string> _fileRequests = new();

    private async Task ImdbAsync(HttpContext context)
    {
        var (request, response) = (context.Request, context.Response);
        _fileRequests.Enqueue($"{request.Headers.IfNoneMatch} {request.Headers.IfModifiedSince}".Trim());
        response.StatusCode = _fileStatus == 200 && request.Headers.IfNoneMatch == _tag ? 304 : _fileStatus;
        if (response.StatusCode != 200) return;
        response.Headers.ETag = _tag;
        response.Headers.LastModified = "Sat, 26 Dec 2026 10:00:00 GMT";
        await response.Body.WriteAsync(_file);
    }

    private static byte[] File(params string[] rows)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal)) gzip.Write(Encoding.ASCII.GetBytes("tconst\taverageRating\tnumVotes\n" + string.Concat(rows.Select(row => row.Replace(' ', '\t') + "\n"))));
        return output.ToArray();
    }

    private Task<Reply> SaveListKeyAsync(string value = MdblistKey) => _admin.SendAsync(HttpMethod.Put, "/api/admin/integrations/mdblist", new { value });
    private Task<Reply> SaveListAsync(int queue = 0, int reserve = 200, int hours = 24, bool paused = false) =>
        _admin.SendAsync(HttpMethod.Put, "/api/admin/mdblist", new { paused, queueLimit = queue, reserveLimit = reserve, minHours = hours });

    private async Task<JsonElement> ListStateAsync() => (await _admin.GetAsync("/api/admin/mdblist")).Body;
    private async Task<JsonElement> RatingsAsync(string copy) => (await _admin.GetAsync($"/api/movies/{await MediaAsync(copy)}/ratings")).Body;
    private static string Marks(JsonElement ratings) => string.Join(", ", ratings.GetProperty("ratings").EnumerateArray().Select(rating => string.Create(CultureInfo.InvariantCulture,
        $"{rating.GetProperty("source")} {rating.GetProperty("value").GetDecimal():0.##}/{rating.GetProperty("scale")} {rating.GetProperty("votes")}").Trim()));

    private async Task<string[]> DrainListAsync()
    {
        _listRequests.Clear();
        while (await _mdblist.ProcessNextAsync(Cancel))
        {
        }

        return [.. _listRequests];
    }

    /// <summary>Tytuły sprzed dwóch dni, żeby nie były „właśnie dodane”.</summary>
    private Task OldAsync() => SqlAsync("UPDATE catalog.media SET created_at = now() - interval '2 days'");

    [Fact]
    public async Task Mdblist_pyta_na_zadanie_i_dopasowuje_po_id()
    {
        _listRatings["1"] = """
            [{"source":"imdb","value":8.7,"score":87,"votes":2000000},{"source":"tmdb","value":82,"score":82,"votes":900},{"source":"trakt","value":89,"score":89,"votes":70000},{"source":"letterboxd","value":4.2,"score":84,"votes":3000,"url":"https://zly.example/"},
             {"source":"tomatoes","value":83,"score":83,"votes":200},{"source":"metacritic","value":null,"score":null,"votes":null},{"source":"nowe","value":5,"score":50,"votes":5},{"source":"rogerebert","value":3.5,"score":88,"votes":null}]
            """;
        _listRatings["2"] = """[{"source":"trakt","value":61,"score":61,"votes":10}]""";
        _listRatings["tt0000003"] = """[{"source":"metacriticuser","value":7.4,"score":74,"votes":12}]""";
        _listRatings["9"] = """[{"source":"imdb","value":5,"score":50,"votes":1}]""";
        await ImportAsync(_syncer.Movie("a", "A", "tt0000001", "1"), _syncer.Movie("b", "B", tmdb: "2"), _syncer.Movie("c", "C", "tt0000003"), _syncer.Movie("d", "D", tmdb: "4"), Series("s", tmdb: "9"));

        // Bez klucza ani jednego zapytania, także po otwarciu strony.
        Assert.Equal("""{"ratings":[],"waiting":false}""", (await RatingsAsync("a")).GetRawText());
        Assert.Empty(await DrainListAsync());
        Assert.False((await ListStateAsync()).GetProperty("enabled").GetBoolean());

        // Właśnie dodane tytuły idą razem, jednym zapytaniem na rodzaj. O limit konta portal pyta raz, za darmo.
        Assert.Equal(204, (await SaveListKeyAsync()).Status);
        var requests = await DrainListAsync();
        Assert.Equal(["imdb/movie tt0000003", "tmdb/movie 1,2,4", "tmdb/show 9", "user"], requests.Order(StringComparer.Ordinal));
        Assert.Equal("imdb 8.7/10 2000000, tmdb 8.2/10 900, trakt 89/100 70000, letterboxd 4.2/5 3000, tomatoes 83/100 200, rogerebert 3.5/4", Marks(await RatingsAsync("a")));
        Assert.Equal(("trakt 61/100 10", "metacriticuser 7.4/10 12", "", "imdb 5/10 1"), (Marks(await RatingsAsync("b")), Marks(await RatingsAsync("c")), Marks(await RatingsAsync("d")), Marks(await RatingsAsync("s"))));
        // Adresy są tylko nasze.
        var links = (await RatingsAsync("a")).GetProperty("ratings").EnumerateArray().Select(rating => rating.GetProperty("url").GetString()).ToArray();
        Assert.Equal(["https://www.imdb.com/title/tt0000001/", "https://www.themoviedb.org/movie/1", "https://trakt.tv/search/imdb/tt0000001", "https://letterboxd.com/imdb/tt0000001/", null, null], links);

        var state = await ListStateAsync();
        Assert.Equal((0, 3, 1000, 997, 0, 200, 24), (state.GetProperty("queueUsed").GetInt32(), state.GetProperty("reserveUsed").GetInt32(), state.GetProperty("accountLimit").GetInt32(), state.GetProperty("accountLeft").GetInt32(),
            state.GetProperty("queueLimit").GetInt32(), state.GetProperty("reserveLimit").GetInt32(), state.GetProperty("minHours").GetInt32()));
        Assert.Equal("""{"total":5,"noId":0,"checked":5,"found":4,"waiting":0}""", state.GetProperty("titles").GetRawText());

        // Przez dobę o ten sam tytuł portal nie pyta, także wtedy, gdy usługa nic o nim nie miała i gdy worker wstał na nowo.
        await RatingsAsync("a");
        await RatingsAsync("d");
        NewWorker(TimeSpan.Zero);
        Assert.Empty(await DrainListAsync());
        await SqlAsync("UPDATE catalog.mdblist_checks SET checked_at = now() - interval '25 hours'");
        // Kolejka jest wyłączona, więc bez otwarcia strony nic się nie dzieje. Oceny sprzed doby są jeszcze świeże.
        Assert.Empty(await DrainListAsync());
        Assert.False((await RatingsAsync("a")).GetProperty("waiting").GetBoolean());
        Assert.True((await RatingsAsync("d")).GetProperty("waiting").GetBoolean());
        Assert.Equal(["tmdb/movie 4"], await DrainListAsync());

        // Po tygodniu ocen już nie ma, a otwarcie strony pobiera je ponownie.
        await SqlAsync("UPDATE catalog.outside_ratings SET updated_at = now() - interval '8 days'");
        await SqlAsync("UPDATE catalog.mdblist_checks SET checked_at = now() - interval '8 days'");
        Assert.Equal("", Marks(await RatingsAsync("a")));
        await using (var catalog = NpgsqlDataSource.Create(_database.ConnectionString(DbRole.Catalog))) await RatingSettings.CleanUpAsync(catalog, Cancel);
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM catalog.outside_ratings"));
        Assert.Equal(["tmdb/movie 1"], await DrainListAsync());
        Assert.StartsWith("imdb 8.7", Marks(await RatingsAsync("a")));

        // Usunięty klucz ukrywa oceny od razu. Klucz nie trafił do logów ani do odpowiedzi.
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Delete, "/api/admin/integrations/mdblist", null)).Status);
        Assert.Equal("", Marks(await RatingsAsync("a")));
        Assert.DoesNotContain(_logs, line => line.Contains(MdblistKey) || line.Contains("apikey"));
        Assert.DoesNotContain(MdblistKey, (await _admin.GetAsync("/api/admin/integrations")).Body.GetRawText() + (await _admin.GetAsync("/api/admin/audit")).Body.GetRawText() + state.GetRawText());
    }

    [Fact]
    public async Task Mdblist_poznaje_skale_po_punktacji()
    {
        // Prawdziwe odpowiedzi usługi: Letterboxd w skali 0-10, źródła bez oceny z samymi null, a url czasem jako liczba.
        _listRatings["1"] = """
            [{"source":"letterboxd","value":7.4,"score":74,"votes":1115261,"url":123},{"source":"imdb","value":8.1,"score":81,"votes":900,"url":null},{"source":"trakt","value":81,"score":81,"votes":700},
             {"source":"metacriticuser","value":7.4,"score":74,"votes":108},{"source":"rogerebert","value":3.5,"score":null,"votes":null},{"source":"myanimelist","value":null,"score":null,"votes":null}]
            """;
        _listRatings["2"] = """[{"source":"letterboxd","value":4.6,"score":46,"votes":20}]""";
        _listRatings["3"] = """[{"source":"letterboxd","value":4.2,"score":84,"votes":20}]""";
        _listRatings["4"] = """[{"source":"letterboxd","value":7.0,"score":null,"votes":20},{"source":"trakt","value":7.4,"score":74,"votes":5}]""";
        // Żadna znana skala nie pasuje do punktacji, więc oceny nie ma.
        _listRatings["5"] = """[{"source":"imdb","value":4.1,"score":82,"votes":20},{"source":"tomatoes","value":9,"score":90,"votes":20},{"source":"trakt","value":60,"score":61,"votes":5}]""";
        await ImportAsync([.. Enumerable.Range(1, 5).Select(id => _syncer.Movie($"f{id}", $"Film {id}", tmdb: $"{id}"))]);
        await SaveListKeyAsync();
        await DrainListAsync();
        List<string> marks = [];
        foreach (var id in Enumerable.Range(1, 5)) marks.Add(Marks(await RatingsAsync($"f{id}")));
        Assert.Equal(["imdb 8.1/10 900, trakt 81/100 700, letterboxd 3.7/5 1115261, metacriticuser 7.4/10 108, rogerebert 3.5/4", "letterboxd 2.3/5 20", "letterboxd 4.2/5 20", "trakt 74/100 5, letterboxd 3.5/5 20", "trakt 60/100 5"], marks);
    }

    [Fact]
    public async Task Po_poprawce_skali_otwarcie_strony_pobiera_oceny_od_razu()
    {
        _listRatings["1"] = """[{"source":"letterboxd","value":7.4,"score":74,"votes":9},{"source":"trakt","value":60,"score":60,"votes":9}]""";
        await ImportAsync(_syncer.Movie("a", "A", tmdb: "1"), _syncer.Movie("b", "B", tmdb: "2"));
        await SaveListKeyAsync();
        await DrainListAsync();
        Assert.False((await RatingsAsync("a")).GetProperty("waiting").GetBoolean());

        await _database.RunAsync(DbRole.Migrator, "DELETE FROM migrations.applied WHERE scriptname LIKE '%0036%'");
        Assert.Equal(1, await _database.MigrateAsync());
        // Migracja sama o nic nie pyta. Pozostałe oceny są widoczne, a tytuł nadal liczy się jako sprawdzony.
        Assert.Empty(await DrainListAsync());
        Assert.Equal("""{"total":2,"noId":0,"checked":2,"found":1,"waiting":0}""", (await ListStateAsync()).GetProperty("titles").GetRawText());
        var opened = await RatingsAsync("a");
        Assert.Equal(("trakt 60/100 9", true), (Marks(opened), opened.GetProperty("waiting").GetBoolean()));
        Assert.Equal(["tmdb/movie 1"], await DrainListAsync());
        Assert.Equal("trakt 60/100 9, letterboxd 3.7/5 9", Marks(await RatingsAsync("a")));
    }

    [Fact]
    public async Task Mdblist_dzieli_limit_na_kolejke_i_rezerwe()
    {
        await ImportAsync([.. Enumerable.Range(1, 450).Select(id => _syncer.Movie($"f{id}", $"Film {id}", tmdb: $"{id}"))]);
        foreach (var id in Enumerable.Range(1, 450).Where(id => id % 2 == 0)) _listRatings[$"{id}"] = """[{"source":"trakt","value":60,"score":60,"votes":10}]""";
        await SaveListKeyAsync();
        // Cały nowy serwer to nie „właśnie dodane”, więc nie zjada rezerwy, a kolejka na starcie jest wyłączona.
        Assert.Empty(await DrainListAsync());

        Assert.Equal(204, (await SaveListAsync(2, 1)).Status);
        await OldAsync();
        // Pełne paczki po 200 i ani jednego zapytania ponad limit.
        Assert.Equal([0, 200, 200], (await DrainListAsync()).Select(request => request.Contains(' ') ? request.Split(',').Length : 0));
        Assert.Equal((2, 0, 998), await UsedAsync());
        Assert.Equal(400L, await SqlAsync("SELECT count(*) FROM catalog.mdblist_checks WHERE checked_at IS NOT NULL"));

        // Kolejka skończyła swoją część, a otwarty tytuł idzie z rezerwy. Potem i ona się kończy.
        var left = await LeftAsync(3);
        Assert.True((await RatingsAsync(left[0])).GetProperty("waiting").GetBoolean());
        Assert.Single(await DrainListAsync());
        Assert.Equal((2, 1, 997), await UsedAsync());
        Assert.False((await RatingsAsync(left[1])).GetProperty("waiting").GetBoolean());
        Assert.Empty(await DrainListAsync());
        // Restart niczego nie zeruje.
        NewWorker(TimeSpan.Zero);
        Assert.Empty(await DrainListAsync());

        // Nowy dzień: czekający z rezerwy idzie pierwszy, a reszta w paczce z kolejki.
        await SqlAsync("UPDATE catalog.mdblist_settings SET resets_at = now() - interval '1 second'");
        (_listLeft, _listReset) = (1000, DateTimeOffset.UtcNow.AddHours(24));
        var next = await DrainListAsync();
        Assert.Equal($"tmdb/movie {left[1][1..]}", next[0]);
        Assert.Equal((2, 48), (next.Length, next[1].Split(',').Length));
        Assert.Equal((1, 1, 998), await UsedAsync());

        // Po dobie najpierw tytuły bez ocen, potem najdawniej sprawdzone.
        await SqlAsync("UPDATE catalog.mdblist_checks SET checked_at = now() - interval '40 hours' - make_interval(secs => split_part(lookup, ':', 2)::int)");
        Assert.Equal(204, (await SaveListAsync(3, 1)).Status);
        var again = (await DrainListAsync()).Select(request => request.Split(' ')[1].Split(',').Select(int.Parse).ToArray()).ToArray();
        Assert.Equal(2, again.Length);
        Assert.All(again[0], id => Assert.Equal(1, id % 2));
        Assert.Equal((25, 175), (again[1].Count(id => id % 2 == 1), again[1].Count(id => id % 2 == 0)));
        Assert.Equal(450, again[1].Where(id => id % 2 == 0).Max());

        // Ktoś używa klucza poza portalem: kolejka zostawia na koncie tyle, ile należy się rezerwie.
        await SqlAsync("UPDATE catalog.mdblist_checks SET checked_at = now() - interval '40 hours'");
        await SaveListAsync(500, 10);
        await SqlAsync("UPDATE catalog.mdblist_settings SET resets_at = now() - interval '1 second'");
        _listLeft = 11;
        _listReset = DateTimeOffset.UtcNow.AddHours(20);
        await SqlAsync("UPDATE catalog.mdblist_settings SET account_limit = NULL");
        Assert.Equal(2, (await DrainListAsync()).Length);
        Assert.Equal((1, 0, 10), await UsedAsync());
        Assert.Equal(989, (await ListStateAsync()).GetProperty("otherUsed").GetInt32());
        await RatingsAsync((await LeftAsync(1))[0]);
        Assert.Single(await DrainListAsync());

        // Suma ponad limit konta nie przechodzi.
        Assert.Equal((422, "over_account_limit"), await FailAsync(SaveListAsync(900, 101)));
        Assert.Equal((422, "invalid_data"), await FailAsync(SaveListAsync(-1)));
        Assert.Equal((422, "invalid_data"), await FailAsync(SaveListAsync(hours: 145)));
        Assert.Equal(204, (await SaveListAsync(800)).Status);

        async Task<(int, int, int)> UsedAsync()
        {
            var state = await ListStateAsync();
            return (state.GetProperty("queueUsed").GetInt32(), state.GetProperty("reserveUsed").GetInt32(), state.GetProperty("accountLeft").GetInt32());
        }

        async Task<string[]> LeftAsync(int count) => ((string)(await SqlAsync($"""
            SELECT string_agg('f' || value, ',') FROM (SELECT t.value FROM catalog.mdblist_titles t LEFT JOIN catalog.mdblist_checks c USING (media_id)
            WHERE c.checked_at IS NULL OR NOT c.found AND c.checked_at < now() - interval '30 hours' ORDER BY t.value LIMIT {count}) x
            """))!).Split(',');
        static async Task<(int, string?)> FailAsync(Task<Reply> reply) => ((await reply).Status, (await reply).ErrorCode);
    }

    [Fact]
    public async Task Dwa_workery_naraz_nie_przekraczaja_limitu_mdblist()
    {
        await ImportAsync([.. Enumerable.Range(1, 900).Select(id => _syncer.Movie($"f{id}", $"Film {id}", tmdb: $"{id}"))]);
        await SaveListKeyAsync();
        Assert.Empty(await DrainListAsync());
        await SaveListAsync(3, 1);
        await OldAsync();
        var first = _mdblist;
        NewWorker(TimeSpan.Zero);
        await RatingsAsync("f7");
        async Task RunAsync(MdblistProcessor worker)
        {
            for (var step = 0; step < 6; step++) await worker.ProcessNextAsync(Cancel);
        }

        await Task.WhenAll(RunAsync(first), RunAsync(_mdblist));
        var asked = _listRequests.Where(request => request.Contains(' ')).SelectMany(request => request.Split(' ')[1].Split(',')).ToArray();
        // Atrapa pilnuje, że nigdy nie ma dwóch zapytań naraz. Żaden tytuł nie poszedł dwa razy.
        Assert.Equal((4, asked.Length), (_listRequests.Count(request => request.Contains(' ')), asked.Distinct().Count()));
        var state = await ListStateAsync();
        Assert.Equal((3, 1, 996), (state.GetProperty("queueUsed").GetInt32(), state.GetProperty("reserveUsed").GetInt32(), state.GetProperty("accountLeft").GetInt32()));
    }

    [Fact]
    public async Task Bledy_mdblist_wstrzymuja_pytania_i_nie_sa_sprawdzeniem()
    {
        _listRatings["1"] = """[{"source":"trakt","value":60,"score":60,"votes":10}]""";
        await ImportAsync(_syncer.Movie("a", "A", tmdb: "1"));
        // Zły klucz zatrzymuje pytania i pokazuje ostrzeżenie. Dobry wznawia je od razu.
        await SaveListKeyAsync("zly-klucz-0123456789");
        Assert.Equal(["user"], await DrainListAsync());
        Assert.Empty(await DrainListAsync());
        Assert.Equal("invalid_key", (await _admin.GetAsync("/api/admin/mdblist/alert")).Body.GetProperty("alert").GetString());
        await SaveListKeyAsync();
        Assert.Equal(JsonValueKind.Null, (await _admin.GetAsync("/api/admin/mdblist/alert")).Body.GetProperty("alert").ValueKind);

        // Błąd serwera, zepsuta odpowiedź i odpowiedź o czymś innym: tytuł czeka dalej, a dawnych ocen nikt nie kasuje.
        foreach (var (status, body) in new[] { (500, null), (200, "{\"error\":1}"), (200, "[{\"ids\":{\"tmdb\":77},\"ratings\":[]}]"), (200, "<html>") })
        {
            (_listStatus, _listBody) = (status, body);
            await SqlAsync("UPDATE catalog.mdblist_settings SET paused_until = NULL, error = NULL, failures = 0");
            await SqlAsync("UPDATE catalog.mdblist_checks SET attempts = 0");
            Assert.NotEmpty(await DrainListAsync());
            Assert.Equal((0L, 1L), (await SqlAsync("SELECT count(*) FROM catalog.mdblist_checks WHERE checked_at IS NOT NULL"), await SqlAsync("SELECT count(*) FROM catalog.mdblist_checks WHERE wanted_at IS NOT NULL")));
        }

        // 429 z wyczerpanym dniem: przerwa do godziny odnowienia.
        (_listStatus, _listBody, _listLeft) = (429, null, 0);
        await SqlAsync("UPDATE catalog.mdblist_settings SET paused_until = NULL, error = NULL, failures = 0, account_left = 5");
        Assert.NotEmpty(await DrainListAsync());
        var state = await ListStateAsync();
        Assert.Equal("rate_limited", state.GetProperty("error").GetString());
        Assert.InRange(state.GetProperty("pausedUntil").GetDateTime(), DateTime.UtcNow.AddHours(4.9), DateTime.UtcNow.AddHours(5.1));
        Assert.Empty(await DrainListAsync());
        // 429 z podanym czasem.
        (_listLeft, _listRetry) = (900, "120");
        await SqlAsync("UPDATE catalog.mdblist_settings SET paused_until = NULL, error = NULL, failures = 0, account_left = 5");
        await DrainListAsync();
        Assert.InRange((await ListStateAsync()).GetProperty("pausedUntil").GetDateTime(), DateTime.UtcNow.AddSeconds(90), DateTime.UtcNow.AddSeconds(130));

        // Wstrzymane ręcznie też milczy, a po wznowieniu tytuł w końcu dostaje oceny.
        (_listStatus, _listRetry) = (200, null);
        await SqlAsync("UPDATE catalog.mdblist_settings SET paused_until = NULL, error = NULL, failures = 0");
        await SaveListAsync(paused: true);
        Assert.Empty(await DrainListAsync());
        await SaveListAsync();
        Assert.Equal(["tmdb/movie 1"], await DrainListAsync());
        Assert.Equal("trakt 60/100 10", Marks(await RatingsAsync("a")));

        // Test klucza nie zużywa limitu.
        _listLeft = 700;
        var test = $"/api/admin/integrations/mdblist/tests";
        foreach (var (key, result) in new[] { ((string?)null, "works"), ("inny-klucz-0123456789", "invalid_key") })
        {
            _listRequests.Clear();
            var id = (await _admin.SendAsync(HttpMethod.Post, test, new { value = key })).Body.GetProperty("testId").GetString();
            while (await _tester.ProcessNextAsync(Cancel))
            {
            }

            Assert.Equal(result, (await _admin.GetAsync($"{test}/{id}")).Body.GetProperty("result").GetString());
            Assert.Equal(("user", 700), (string.Join(" ", _listRequests), _listLeft));
        }

        Assert.DoesNotContain(_logs, line => line.Contains(MdblistKey) || line.Contains("inny-klucz") || line.Contains("zly-klucz"));
    }

    [Fact]
    public async Task Plik_imdb_raz_na_dobe_a_zepsuty_nie_kasuje_ocen()
    {
        await ImportAsync(_syncer.Movie("a", "A", "tt0000001", "1"), _syncer.Movie("b", "B", "tt0000002"), _syncer.Movie("c", "C", "tt0000003"));
        string[] rows = ["tt0000001 8.7 2000000", "tt0000002 6.1 15", "tt0000004 5.0 9", "tt0000005 5.5 7"];
        _file = File(rows);
        // Na starcie wyłączone.
        Assert.False(await _imdb.ProcessAsync(Cancel));
        Assert.Empty(_fileRequests);
        Assert.Equal(204, (await SwitchAsync(true)).Status);
        Assert.True(await _imdb.ProcessAsync(Cancel));
        Assert.Equal(("imdb 8.7/10 2000000", "imdb 6.1/10 15", ""), (Marks(await RatingsAsync("a")), Marks(await RatingsAsync("b")), Marks(await RatingsAsync("c"))));
        Assert.Equal("imdb", (await RatingsAsync("a")).GetProperty("ratings")[0].GetProperty("origin").GetString());
        var state = await StateAsync();
        Assert.Equal(("updated", 2, 3), (state.GetProperty("result").GetString(), state.GetProperty("titles").GetInt32(), state.GetProperty("withId").GetInt32()));

        // Wyłączenie ukrywa oceny, a ponowne włączenie ani restart nie skracają doby.
        await SwitchAsync(false);
        Assert.Equal("", Marks(await RatingsAsync("a")));
        await SwitchAsync(true);
        NewWorker();
        Assert.False(await _imdb.ProcessAsync(Cancel));
        Assert.Single(_fileRequests);

        // Następnego dnia pyta, czy plik się zmienił.
        await TomorrowAsync();
        Assert.Equal("unchanged", (await StateAsync()).GetProperty("result").GetString());
        Assert.Equal("\"a\" Sat, 26 Dec 2026 10:00:00 GMT", _fileRequests.Last());

        // Ucięty, za krótki, za duży, z innym nagłówkiem i nie gzip: oceny zostają, a następna próba jest za dobę.
        _tag = "\"b\"";
        var good = File(rows);
        var cut = File([.. Enumerable.Range(1, 5000).Select(id => $"tt{id:0000000} {id % 9 + 1}.{id * 7 % 10} {id * 7919 % 100003}")]);
        var wrong = File([.. rows, "to nie jest wiersz"]);
        foreach (var bad in new[] { cut[..5000], good[..^12], good[..^4], File(rows[..3]), File([.. Enumerable.Repeat(rows[0], 9000)]), wrong, Encoding.ASCII.GetBytes("<html>blad</html>"), [] })
        {
            _file = bad;
            await TomorrowAsync();
            Assert.Equal("damaged", (await StateAsync()).GetProperty("result").GetString());
            Assert.Equal("imdb 8.7/10 2000000", Marks(await RatingsAsync("a")));
            Assert.Equal(true, await SqlAsync("SELECT next_at > now() + interval '23 hours' FROM catalog.imdb_file"));
        }

        // Nieudane połączenie: ponowna próba za godzinę.
        _fileStatus = 503;
        await TomorrowAsync();
        Assert.Equal("unavailable", (await StateAsync()).GetProperty("result").GetString());
        Assert.Equal(true, await SqlAsync("SELECT next_at BETWEEN now() + interval '50 minutes' AND now() + interval '61 minutes' FROM catalog.imdb_file"));

        // Dobry nowy plik zmienia oceny i usuwa te, których już w nim nie ma. Nic nie wskazuje, by znacznik złego pliku został zapamiętany.
        (_fileStatus, _file) = (200, File("tt0000001 8.8 2000001", "tt0000003 7.0 5", "tt0000004 5.0 9", "tt0000005 5.5 7"));
        await TomorrowAsync();
        Assert.StartsWith("\"a\"", _fileRequests.Last());
        Assert.Equal(("imdb 8.8/10 2000001", "", "imdb 7/10 5"), (Marks(await RatingsAsync("a")), Marks(await RatingsAsync("b")), Marks(await RatingsAsync("c"))));

        // Ta sama ocena z MDBList nie pokazuje się drugi raz. Wygrywa plik.
        _listRatings["1"] = """[{"source":"imdb","value":8.1,"score":81,"votes":5},{"source":"trakt","value":60,"score":60,"votes":10}]""";
        await SaveListKeyAsync();
        await DrainListAsync();
        Assert.Equal("imdb 8.8/10 2000001, trakt 60/100 10", Marks(await RatingsAsync("a")));
        await SwitchAsync(false);
        Assert.Equal("imdb 8.1/10 5, trakt 60/100 10", Marks(await RatingsAsync("a")));

        Task<Reply> SwitchAsync(bool enabled) => _admin.SendAsync(HttpMethod.Put, "/api/admin/imdb", new { enabled });
        async Task<JsonElement> StateAsync() => (await _admin.GetAsync("/api/admin/imdb")).Body;
        async Task TomorrowAsync()
        {
            await SqlAsync("UPDATE catalog.imdb_file SET next_at = now()");
            Assert.True(await _imdb.ProcessAsync(Cancel));
        }
    }

    [Fact]
    public async Task Ranking_wazy_glosy_i_dziala_z_filtrami()
    {
        await ImportSeenAsync(_syncer.Movie("wielki", "Wielki", "tt0000001"), _syncer.Movie("maly", "Mały", "tt0000002"), _syncer.Movie("sredni", "Średni", "tt0000003"), _syncer.Movie("jeden", "Tylko Trakt", "tt0000004"),
            _syncer.Movie("bez", "Bez ocen", "tt0000005"), _syncer.Movie("krytyk", "Krytyk", "tt0000006"), Series("s", tmdb: "7"));
        await SqlAsync("UPDATE catalog.imdb_file SET enabled = true, checked_at = now()");
        await SqlAsync("UPDATE catalog.mdblist_settings SET enabled = true");
        async Task RateAsync(string copy, string source, string value, string votes, string origin = "mdblist") => await SqlAsync($"""
            INSERT INTO catalog.outside_ratings (media_id, source, origin, lookup, value, votes) SELECT media_id, '{source}', '{origin}', provider || ':' || value, {value}, {votes} FROM catalog.external_ids WHERE media_id = '{await MediaAsync(copy)}' LIMIT 1
            """);
        await RateAsync("wielki", "imdb", "9.2", "2000000", "imdb");
        await RateAsync("maly", "imdb", "9.8", "12", "imdb");
        await RateAsync("sredni", "imdb", "6.0", "50000", "imdb");
        await RateAsync("wielki", "trakt", "9.0", "50000");
        await RateAsync("sredni", "trakt", "6.0", "20000");
        await RateAsync("jeden", "trakt", "9.5", "90000");
        await RateAsync("krytyk", "rogerebert", "10", "NULL");
        await RateAsync("wielki", "rogerebert", "7.5", "NULL");
        await RateAsync("s", "trakt", "8.0", "100");

        async Task<JsonElement> RankAsync(string query) => (await _admin.GetAsync($"/api/movies?ranking=true&type=movie&{query}")).Body;
        async Task<string> TitlesAsync(string query) => string.Join(", ", (await RankAsync(query)).GetProperty("movies").EnumerateArray().Select(movie => movie.GetProperty("title").GetString()));
        // 9,8 z 12 głosów nie wygrywa z 9,2 z dwóch milionów.
        Assert.Equal("Wielki, Mały, Średni", await TitlesAsync("by=imdb"));
        Assert.Equal("Wielki, Średni", await TitlesAsync("by=imdb&minVotes=100"));
        var first = (await RankAsync("by=imdb")).GetProperty("scores")[0];
        Assert.Equal("""{"score":9.20,"ratings":[{"source":"imdb","value":9.20,"scale":10,"votes":2000000,"origin":"imdb"}]}""", first.GetRawText());
        // Średnia: wystarcza ocena z połowy źródeł, a brakująca liczy się jak średnia źródła, więc rekord z jednego nie wystarcza.
        Assert.Equal("Wielki, Tylko Trakt, Mały, Średni", await TitlesAsync("by=imdb&by=trakt"));
        // Z trzech źródeł potrzebne są dwa.
        Assert.Equal("Wielki, Średni", await TitlesAsync("by=imdb&by=trakt&by=rogerebert"));
        // Źródło bez liczby głosów nie wypada przez najmniejszą liczbę głosów.
        Assert.Equal("Krytyk, Wielki", await TitlesAsync("by=rogerebert&minVotes=1000"));
        Assert.Equal("S", (await _admin.GetAsync("/api/movies?ranking=true&type=series&by=trakt")).Body.GetProperty("movies")[0].GetProperty("title").GetString()![..1].ToUpperInvariant());

        // Filtry katalogu, strony i wspólny licznik.
        Assert.Equal("Wielki, Mały, Średni", await TitlesAsync("by=imdb&available=true"));
        Assert.Equal("", await TitlesAsync("by=imdb&from=2050"));
        Assert.Equal((3, 0), ((await RankAsync("by=imdb&page=2")).GetProperty("total").GetInt32() is var total && total == 0 ? 3 : total, (await RankAsync("by=imdb&page=2")).GetProperty("movies").GetArrayLength()));
        Assert.Contains("minVotes", (await _admin.GetAsync("/api/movies/rescue?ranking=true&type=movie&by=rogerebert&by=trakt&minVotes=90000000")).Body.GetRawText());

        // Zły wybór to błąd, a nie pusta lista.
        foreach (var bad in new[] { "ranking=true", "by=nieznane&ranking=true", "sort=source", "byFrom=7", "by=imdb&ranking=true&minVotes=-1" }) Assert.Equal(400, (await _admin.GetAsync($"/api/movies?{bad}")).Status);

        // W zwykłym katalogu to samo źródło sortuje i filtruje, a tytuły bez oceny są na końcu.
        Assert.StartsWith("Wielki, Mały, Średni, ", string.Join(", ", (await _admin.GetAsync("/api/movies?type=movie&by=imdb&sort=source")).Body.GetProperty("movies").EnumerateArray().Select(movie => movie.GetProperty("title").GetString())));
        Assert.Equal((2, 3), (await CountAsync("type=movie&by=imdb&byFrom=9"), await CountAsync("type=movie&by=trakt&byFrom=5")));

        var plain = (await _admin.GetAsync("/api/movies?type=movie&by=trakt&byFrom=9.2")).Body;
        Assert.Equal(("Tylko Trakt", 95.0, "mdblist"), (plain.GetProperty("movies")[0].GetProperty("title").GetString(), plain.GetProperty("scores")[0].GetProperty("ratings")[0].GetProperty("value").GetDouble(), plain.GetProperty("scores")[0].GetProperty("ratings")[0].GetProperty("origin").GetString()));
        Assert.False((await _admin.GetAsync("/api/movies?type=movie")).Body.TryGetProperty("scores", out _));

        // Domyślne źródło to IMDb, a wybór pamięta konto.
        var choice = (await _admin.GetAsync("/api/ranking")).Body;
        Assert.Equal(("""["imdb"]""", "null", """{"movie":6,"series":1}"""), (choice.GetProperty("by").GetRawText(), choice.GetProperty("minVotes").GetRawText(), choice.GetProperty("total").GetRawText()));
        Assert.Equal("""{"source":"imdb","movie":3,"series":0,"fromMdblist":{"movie":false,"series":false}}""", choice.GetProperty("sources")[0].GetRawText());
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, "/api/ranking", new { by = new[] { "trakt", "imdb" }, minVotes = 10 })).Status);
        choice = (await _admin.GetAsync("/api/ranking")).Body;
        Assert.Equal(("""["trakt","imdb"]""", 10), (choice.GetProperty("by").GetRawText(), choice.GetProperty("minVotes").GetInt32()));
        foreach (var bad in new object[] { new { by = Array.Empty<string>() }, new { by = new[] { "x" } }, new { by = new[] { "imdb", "imdb" } }, new { by = new[] { "imdb" }, minVotes = -1 } })
            Assert.Equal(422, (await _admin.SendAsync(HttpMethod.Put, "/api/ranking", bad)).Status);

        // Społeczność: domyślnie co najmniej trzy głosy.
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, "/api/ratings", new { mediaId = await MediaAsync("maly"), value = 10 })).Status);
        Assert.Equal(("", "Mały"), (await TitlesAsync("by=community"), await TitlesAsync("by=community&minVotes=1")));
    }
}
