using System.Diagnostics;
using System.Text.Json;
using Filmodex.Api.Integrations;
using Filmodex.Data;
using Filmodex.Worker.Import;
using Filmodex.Worker.Vod;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Filmodex.Tests;

/// <summary>Tempo, skany, zatrzymania, test klucza i ocena. Zapytania liczymy po stronie atrapy.</summary>
public sealed partial class VodTests
{
    private const string Nothing = """{"results":{}}""";

    private static int Int(JsonElement parent, string name) => parent.GetProperty(name).GetInt32();
    private async Task<JsonElement> StateAsync() => (await _admin.GetAsync("/api/admin/tmdb")).Body;
    /// <summary>Bez pustych skanów po pustej synchronizacji.</summary>
    private async Task<JsonElement[]> ScansAsync() => [.. (await StateAsync()).GetProperty("scans").EnumerateArray()
        .Where(scan => Int(scan, "total") > 0 || scan.GetProperty("state").GetString() == "waiting")];
    private async Task<JsonElement> ScanAsync() => Assert.Single(await ScansAsync(), scan => scan.GetProperty("state").GetString() != "done");
    private Task<Reply> ScanAsync(JsonElement scan, string action, object? options = null) =>
        _admin.PostAsync($"/api/admin/tmdb/scans/{scan.GetProperty("scanId").GetGuid()}", new { action, options });
    private async Task<string?> AlertAsync() => (await _admin.GetAsync("/api/admin/tmdb/alert")).Body.GetProperty("alert").GetString();
    private Task<object?> SqlAsync(string sql) => _database.RunAsync(DbRole.Catalog, sql);

    /// <summary>Tytuły prosto do katalogu, bo tysiące przez import trwałyby długo. Kolejka układa je według numerów.</summary>
    private async Task TitlesAsync(int from, int to, string provider = "tmdb")
    {
        for (var number = from; number <= to; number++) _answers[$"/3/movie/{number}/watch/providers"] = (200, Nothing);
        await SqlAsync($"""
            WITH ids AS (SELECT n, ('00000000-0000-7000-8000-' || lpad(n::text, 12, '0'))::uuid AS id FROM generate_series({from}, {to}) n),
                media AS (INSERT INTO catalog.media (media_id, type) SELECT id, 'movie' FROM ids),
                titles AS (INSERT INTO catalog.media_titles (media_id, language, title, source) SELECT id, 'pl', 'Tytuł ' || n, 'import' FROM ids)
            INSERT INTO catalog.external_ids (type, provider, value, media_id) SELECT 'movie', '{provider}', CASE '{provider}' WHEN 'imdb' THEN 'tt' ELSE '' END || n, id FROM ids
            """);
    }

    private async Task ImportJobsAsync()
    {
        var processor = new SyncProcessor(NpgsqlDataSource.Create(_database.ConnectionString(DbRole.Availability)),
            new CatalogMatcher(NpgsqlDataSource.Create(_database.ConnectionString(DbRole.Catalog))), NullLogger<SyncProcessor>.Instance);
        while (await processor.ProcessNextAsync(Cancel))
        {
        }
    }

    /// <summary>Pętla workera: do 4 zapytań naraz. Kończy, gdy nie ma o co pytać.</summary>
    private static async Task RunAsync(VodProcessor worker, CancellationToken stop)
    {
        List<Task> running = [];
        try
        {
            while (true)
            {
                if (running.Count >= 4) running.Remove(await Task.WhenAny(running));
                if (await worker.TakeAsync(stop) is { } work) running.Add(worker.AskAsync(work, stop));
                else if (running.Count > 0) running.Remove(await Task.WhenAny(running));
                else return;
            }
        }
        catch (OperationCanceledException)
        {
            await Task.WhenAll(running.Select(task => task.ContinueWith(_ => { }, TaskScheduler.Default)));
        }
    }

    [Fact]
    public async Task Tempo_jest_rowne_i_wspolne_dla_dwoch_workerow_takze_po_restarcie()
    {
        await ImportAsync(); // Pusta pierwsza synchronizacja.
        await EnableAsync();
        await TitlesAsync(1, 22);
        await TitlesAsync(101, 104, "imdb"); // Dwa zapytania na tytuł.
        for (var number = 101; number <= 104; number++) _answers[$"/3/find/tt{number}"] = (200, $$"""{"movie_results":[{"id":{{number}}}]}""");
        // Najpierw szybko, potem 800 ms, potem 3 s, a na końcu znowu szybko.
        _delay = count => TimeSpan.FromMilliseconds(count switch { <= 8 => 50, <= 16 => 800, <= 22 => 3000, _ => 50 });

        using (var restart = CancellationTokenSource.CreateLinkedTokenSource(Cancel))
        {
            restart.CancelAfter(TimeSpan.FromSeconds(4));
            await Task.WhenAll(RunAsync(NewWorker().Vod, restart.Token), RunAsync(NewWorker().Vod, restart.Token));
        }
        Assert.InRange(_requests.Count, 4, 10);
        Assert.Equal(0, await InFlightAsync()); // Bez tego pobieranie po restarcie stałoby 30 sekund.
        await SqlAsync("UPDATE catalog.tmdb_queue SET claimed_until = NULL"); // Zajęcia przerwanych wygasłyby po 2 minutach.
        await Task.WhenAll(RunAsync(NewWorker().Vod, Cancel), RunAsync(NewWorker().Vod, Cancel));

        var starts = _arrivals.Select(start => Stopwatch.GetElapsedTime(_arrivals.First(), start).TotalMilliseconds).ToArray();
        Assert.InRange(starts.Length, 30, 36);
        Assert.All(starts, start => Assert.InRange(starts.Count(other => other >= start && other < start + 5000), 1, 10));
        // Także po powolnych odpowiedziach zaległe zapytania nie idą razem.
        Assert.All(starts.Zip(starts.Skip(1), (first, second) => second - first), gap => Assert.True(gap > 400, $"odstęp {gap:0} ms"));
        // Także restart nie zatrzymuje pobierania. Zgubione miejsca w limicie blokowałyby je przez 30 sekund.
        Assert.All(starts.Zip(starts.Skip(1), (first, second) => second - first), gap => Assert.True(gap < 15_000, $"przerwa {gap:0} ms"));
        Assert.InRange(_peak, 2, 4);
        // Przy szybkich odpowiedziach czas odpowiedzi nie wydłuża odstępu.
        Assert.InRange(starts[4] - starts[0], 2000, 2600);
        Assert.Equal(26, Int((await StateAsync()).GetProperty("titles"), "done"));
    }

    private async Task<int> InFlightAsync() => (int)(await SqlAsync("SELECT sum(cardinality(in_flight))::int FROM catalog.tmdb_limiter"))!;

    [Fact]
    public async Task Zatrzymany_worker_oddaje_miejsca_w_limicie()
    {
        await ImportAsync();
        await EnableAsync();
        await TitlesAsync(1, 2);
        _delay = _ => TimeSpan.FromSeconds(3);
        // Tylko dwa zapytania, bo przy komplecie czterech worker i tak czeka na któreś z nich.
        using (var worker = new TitleWorker(NewWorker().Vod, NullLogger<TitleWorker>.Instance))
        {
            await worker.StartAsync(Cancel);
            while (_requests.Count < 2) await Task.Delay(20, Cancel);
            Assert.Equal(2, await InFlightAsync());
            // Zajęta tabela opóźnia oddanie miejsc. Worker musi na nie zaczekać, bo zaraz potem kończy się proces.
            await using var connection = new NpgsqlConnection(_database.ConnectionString(DbRole.Catalog));
            await connection.OpenAsync(Cancel);
            await using var transaction = await connection.BeginTransactionAsync(Cancel);
            await using (var command = new NpgsqlCommand("SELECT FROM catalog.tmdb_limiter FOR UPDATE", connection, transaction)) await command.ExecuteNonQueryAsync(Cancel);
            var stopping = worker.StopAsync(Cancel);
            await Task.Delay(1000, Cancel);
            Assert.False(stopping.IsCompleted);
            await transaction.CommitAsync(Cancel);
            await stopping;
        }
        Assert.Equal(0, await InFlightAsync());

        // Przerwane czekanie na termin albo na wolne miejsce, także przy logotypach, też niczego nie zostawiają.
        _delay = null;
        await SqlAsync("UPDATE catalog.tmdb_limiter SET next_at = now() + interval '5 seconds'");
        var limiter = new TmdbLimiter(NpgsqlDataSource.Create(_database.ConnectionString(DbRole.Catalog)));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var waiting = new[] { TmdbLimiter.Api, TmdbLimiter.Images }.SelectMany(name => Enumerable.Range(0, 6).Select(_ => limiter.EnterAsync(name, stop.Token))).ToArray();
        while (await InFlightAsync() < 8) await Task.Delay(20, Cancel);
        await stop.CancelAsync();
        foreach (var task in waiting) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(0, await InFlightAsync());
    }

    [Fact]
    public async Task Skan_5000_tytulow_staje_po_odmowie_i_konczy_sie_po_wznowieniu()
    {
        await ImportAsync(); // Pusta pierwsza synchronizacja.
        await EnableAsync();
        await TitlesAsync(1, 5000);
        await DrainAsync();
        Assert.Empty(_requests); // Duża paczka czeka na wybór.
        var scan = await ScanAsync();
        Assert.Equal(("choice", 5000, 5000, 5000 * 520 / 1000), (scan.GetProperty("state").GetString(), Int(scan, "total"), Int(scan, "left"), Int(scan.GetProperty("estimates"), "normal")));
        Assert.Equal("choice", await AlertAsync());
        Assert.Equal(204, (await ScanAsync(scan, "start", new { mode = "normal" })).Status);
        Assert.Null(await AlertAsync());

        // Planowanie co sekundę, a nie przy każdym tytule, bo przy 5000 trwałoby minuty.
        Task RunBothAsync() => Task.WhenAll(RunAsync(NewWorker(TimeSpan.Zero, TimeSpan.FromSeconds(1)).Vod, Cancel), RunAsync(NewWorker(TimeSpan.Zero, TimeSpan.FromSeconds(1)).Vod, Cancel));
        async Task RunUntilAsync(int number, (int, string) answer)
        {
            var path = $"/3/movie/{number}/watch/providers";
            _answers[path] = answer;
            await RunBothAsync();
            _answers[path] = (200, Nothing);
        }

        // 429 w środku: najwyżej 3 inne zapytania były już w drodze, a potem cisza.
        await RunUntilAsync(1500, (429, "{}"));
        scan = await ScanAsync();
        Assert.Equal(("stopped", "rate_limited", "stopped"), (scan.GetProperty("state").GetString(), scan.GetProperty("reason").GetString(), await AlertAsync()));
        var before = _requests.Count;
        Assert.InRange(before, 1500, 1503);
        Assert.InRange(5000 - Int(scan, "left"), before - 4, before - 1);
        Assert.Equal("too_early", (await ScanAsync(scan, "start", new { mode = "slow" })).ErrorCode);
        await DrainAsync();
        await SaveKeyAsync(); // Nowy klucz nie skraca przerwy, o którą poprosiło TMDB.
        await DrainAsync();
        Assert.Equal(before, _requests.Count);
        await SqlAsync("UPDATE catalog.tmdb_scans SET resume_at = now()");
        await SqlAsync("UPDATE catalog.vod_settings SET paused_until = now()");
        await DrainAsync();
        Assert.Equal(before, _requests.Count); // Skan sam nie rusza.

        // Zły klucz w środku.
        Assert.Equal(204, (await ScanAsync(scan, "start", new { mode = "normal" })).Status);
        await RunUntilAsync(3500, (401, """{"status_code":7}"""));
        scan = await ScanAsync();
        Assert.Equal(("stopped", "invalid_key", "invalid_key"), (scan.GetProperty("state").GetString(), scan.GetProperty("reason").GetString(), await AlertAsync()));
        Assert.Equal("key_rejected", (await ScanAsync(scan, "start", new { mode = "normal" })).ErrorCode);
        before = _requests.Count;
        Assert.InRange(before, 3501, 3508);
        await SaveKeyAsync();
        await DrainAsync();
        Assert.Equal(before, _requests.Count);
        Assert.Equal("stopped", await AlertAsync());

        Assert.Equal(204, (await ScanAsync(scan, "start", new { mode = "normal" })).Status);
        await RunBothAsync();
        await DrainAsync();
        Assert.Equal(5000, Int((await StateAsync()).GetProperty("titles"), "done"));
        Assert.Equal("done", (await ScansAsync()).Single().GetProperty("state").GetString());
        // Każdy tytuł raz, poza zapytaniami z odmową i tymi, które szły razem z nimi.
        Assert.Equal(5000, _requests.Distinct().Count());
        Assert.InRange(_requests.Count, 5002, 5008);

        // Odświeżanie jest rozłożone na dziesięć dni po miesiącu, a nie wraca jako taka sama fala.
        for (var day = 30; day < 40; day++)
            Assert.InRange((long)(await SqlAsync($"SELECT count(*) FROM catalog.vod_checks WHERE next_check_at - checked_at BETWEEN interval '{day} days' AND interval '{day + 1} days'"))!, 380, 620);
        // Odświeżony tytuł znów czeka co najmniej miesiąc.
        await SqlAsync("UPDATE catalog.vod_checks SET next_check_at = now() - interval '3 days' WHERE media_id = (SELECT min(media_id::text)::uuid FROM catalog.vod_checks)");
        await DrainAsync();
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM catalog.vod_checks WHERE checked_at > now() - interval '1 minute' AND next_check_at BETWEEN now() + interval '29 days 23 hours' AND now() + interval '40 days' AND media_id = (SELECT min(media_id::text)::uuid FROM catalog.vod_checks)"));
    }

    [Fact]
    public async Task Piecdziesiat_nowych_idzie_samo_a_sto_piecdziesiat_czeka_na_wybor()
    {
        await ImportAsync(); // Pusta pierwsza synchronizacja.
        await EnableAsync();
        await TitlesAsync(1, 50);
        await DrainAsync();
        Assert.Equal((50, 0), (_requests.Count, (await ScansAsync()).Length));

        await TitlesAsync(51, 200);
        await DrainAsync();
        Assert.Equal(50, _requests.Count);
        var scan = await ScanAsync();
        Assert.Equal(("choice", 150), (scan.GetProperty("state").GetString(), Int(scan, "left")));

        // Odłożony skan nie ostrzega i nie blokuje kilku następnych tytułów ani tych wskazanych ręcznie.
        Assert.Equal(204, (await ScanAsync(scan, "start", new { mode = "later" })).Status);
        Assert.Null(await AlertAsync());
        await TitlesAsync(201, 210);
        await SqlAsync("UPDATE catalog.tmdb_queue SET priority = 1 WHERE media_id = (SELECT media_id FROM catalog.external_ids WHERE value = '60')");
        await DrainAsync();
        Assert.Equal(61, _requests.Count);
        Assert.Contains("/3/movie/60?", _requests.ElementAt(50)); // Ręczne przed bieżącymi.

        // Wstrzymanie zatrzymuje wszystko, a próg można zmienić.
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, "/api/admin/tmdb", new { paused = true, batchLimit = 5 })).Status);
        await TitlesAsync(301, 303);
        await DrainAsync();
        Assert.Equal(61, _requests.Count);
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, "/api/admin/tmdb", new { paused = false, batchLimit = 5 })).Status);
        await DrainAsync();
        Assert.Equal(64, _requests.Count);
        Assert.Equal(422, (await _admin.SendAsync(HttpMethod.Put, "/api/admin/tmdb", new { paused = false, batchLimit = -1 })).Status);
        await TitlesAsync(311, 316);
        await DrainAsync();
        Assert.Equal((64, "choice"), (_requests.Count, await AlertAsync()));
    }

    [Fact]
    public async Task Nowy_serwer_czeka_na_synchronizacje_i_nie_pyta_o_znane_tytuly()
    {
        await EnableAsync();
        for (var number = 1; number <= 4; number++) _answers[$"/3/movie/{number}/watch/providers"] = (200, Nothing);
        await ImportAsync(_syncer.Movie("a", "Pierwszy", tmdb: "1"), _syncer.Movie("b", "Drugi", tmdb: "2"));
        await DrainAsync();
        Assert.Equal(2, _requests.Count);

        // Zły wybór nie zatwierdza serwera.
        var plugin = Plugin.From(await Plugin.RegisterAsync(_api, await _admin.CreateCodeAsync()));
        Task<Reply> ApproveAsync(object scan) => _admin.PostAsync($"/api/admin/instances/{plugin.InstanceId}/status", new { status = "active", scan });
        foreach (var bad in new object[] { new { mode = "szybko" }, new { mode = "slow", dailyLimit = 0 }, new { mode = "slow", hourFrom = 5 }, new { mode = "slow", hourFrom = 5, hourTo = 5 },
            new { mode = "slow", timeZone = "Nie/Ma" } }) Assert.Equal(422, (await ApproveAsync(bad)).Status);
        Assert.Equal(204, (await ApproveAsync(new { mode = "very_slow", dailyLimit = 1, timeZone = "Europe/Warsaw" })).Status);
        var second = new Syncer(_api, plugin);
        await second.LibrariesAsync(second.Library);
        var run = await second.StartAsync();
        await second.BatchAsync(run, 0, second.Movie("a", "Pierwszy", tmdb: "1"), second.Movie("c", "Trzeci", tmdb: "3"), second.Movie("d", "Czwarty", tmdb: "4"));
        await ImportJobsAsync();
        await DrainAsync();
        // Filmy są w katalogu od razu, a TMDB czeka na koniec synchronizacji.
        Assert.Equal(("unchecked", 2), (await StatusAsync("c"), _requests.Count));
        Assert.Equal("waiting", (await ScanAsync()).GetProperty("state").GetString());

        await second.CompleteAsync(run, 1, 3);
        await ImportJobsAsync();
        await DrainAsync();
        var scan = await ScanAsync();
        Assert.Equal(("running", 2, 1, 3), (scan.GetProperty("state").GetString(), Int(scan, "total"), Int(scan, "left"), _requests.Count)); // Dzienny limit to jeden tytuł.
        Assert.Equal("very_slow", scan.GetProperty("mode").GetString());

        // Zmiana sposobu w trakcie. Bardzo wolno: następny tytuł najwcześniej za 10 sekund.
        Assert.Equal(204, (await ScanAsync(scan, "start", new { mode = "very_slow" })).Status);
        await DrainAsync();
        Assert.Equal(("done", 4), ((await ScansAsync())[0].GetProperty("state").GetString(), _requests.Count));
        Assert.InRange((double)(await SqlAsync("SELECT extract(epoch FROM next_at - now())::float8 FROM catalog.tmdb_scans WHERE mode = 'very_slow'"))!, 8, 10);
        // Ponowne zatwierdzenie po blokadzie nie zaczyna drugiego skanu.
        await _admin.PostAsync($"/api/admin/instances/{plugin.InstanceId}/status", new { status = "blocked" });
        await ApproveAsync(new { mode = "normal" });
        Assert.All(await ScansAsync(), item => Assert.Equal("done", item.GetProperty("state").GetString()));
    }

    [Fact]
    public async Task Pauza_przerwanie_i_godziny_dzialaja()
    {
        await ImportAsync(); // Pusta pierwsza synchronizacja.
        await EnableAsync();
        await TitlesAsync(1, 101);
        await DrainAsync();
        var scan = await ScanAsync();
        var hour = DateTime.UtcNow.Hour;
        Assert.Equal(204, (await ScanAsync(scan, "start", new { mode = "normal", hourFrom = (hour + 2) % 24, hourTo = (hour + 4) % 24 })).Status);
        await DrainAsync();
        Assert.Empty(_requests);
        Assert.Equal(204, (await ScanAsync(scan, "start", new { mode = "normal", hourFrom = (hour + 23) % 24, hourTo = (hour + 2) % 24 })).Status);
        for (var number = 0; number < 10; number++) Assert.True(await _worker.ProcessNextAsync(Cancel));
        scan = await ScanAsync();
        Assert.Equal((91, true), (Int(scan, "left"), scan.GetProperty("isMeasured").GetBoolean()));
        foreach (var (action, state) in new[] { ("pause", "paused"), ("cancel", "idle") })
        {
            Assert.Equal(204, (await ScanAsync(scan, action)).Status);
            await DrainAsync();
            Assert.Equal((state, 10), ((await ScanAsync()).GetProperty("state").GetString(), _requests.Count));
        }
        Assert.Equal("invalid_transition", (await ScanAsync(scan, "pause")).ErrorCode);
        Assert.Equal(422, (await ScanAsync(scan, "nieznane")).Status);
        Assert.Equal(204, (await ScanAsync(scan, "start", new { mode = "normal" })).Status);
        await DrainAsync();
        Assert.Equal(101, _requests.Count);
        Assert.Equal(101, _requests.Distinct().Count());
    }

    [Fact]
    public async Task Awaria_zostawia_dane_i_po_trzech_probach_zatrzymuje_skan()
    {
        const string path = "/3/movie/1/watch/providers";
        _answers[path] = (200, Offers);
        await ImportAsync(_syncer.Movie("a", "Film", tmdb: "1"));
        await EnableAsync();
        await DrainAsync();
        async Task<string?> ErrorAsync() => (await StateAsync()).GetProperty("error").GetString();
        async Task<double> PauseAsync() => (double)(await SqlAsync("SELECT extract(epoch FROM paused_until - now())::float8 FROM catalog.vod_settings"))!;

        foreach (var (answer, error, pause) in new[]
        {
            ((500, "x"), "unavailable", 10), ((200, "to nie json"), "unavailable", 10), ((200, """{"status_code":21}"""), "unavailable", 10), ((302, ""), "unavailable", 10),
            ((429, "{}"), "rate_limited", 120), ((401, """{"status_code":7}"""), "invalid_key", double.PositiveInfinity),
            ((401, """{"status_code":10}"""), "account_blocked", double.PositiveInfinity), ((403, """{"status_code":45}"""), "account_blocked", double.PositiveInfinity),
        })
        {
            _answers[path] = answer;
            await AgeAsync("next_check_at = now()");
            await SqlAsync("UPDATE catalog.vod_settings SET paused_until = NULL, error = NULL, failures = 0");
            var before = _requests.Count;
            Assert.False(await _worker.ProcessNextAsync(Cancel));
            Assert.Equal((error, before + 1), (await ErrorAsync(), _requests.Count)); // Także po przekierowaniu tylko jedno zapytanie.
            Assert.InRange(await PauseAsync(), pause - 5, pause);
            Assert.Equal("available", await StatusAsync("a"));
            // W czasie przerwy cisza.
            await AgeAsync("next_check_at = now()");
            await DrainAsync();
            Assert.Equal(before + 1, _requests.Count);
        }

        // Dobry klucz kończy blokadę, a udane sprawdzenie kasuje błąd.
        _answers[path] = (200, Offers);
        await SaveKeyAsync(Token);
        await DrainAsync();
        Assert.Null(await ErrorAsync());
        Assert.EndsWith(Token, _requests.Last());

        // Brak sieci w trakcie skanu: trzy próby z rosnącą przerwą, potem stop.
        await TitlesAsync(11, 130);
        await DrainAsync();
        await ScanAsync(await ScanAsync(), "start", new { mode = "normal" });
        await _tmdb.StopAsync(Cancel);
        foreach (var (pause, state) in new[] { (10, "running"), (30, "running"), (300, "stopped") })
        {
            Assert.False(await _worker.ProcessNextAsync(Cancel));
            Assert.InRange(await PauseAsync(), pause - 5, pause);
            Assert.Equal(state, (await ScanAsync()).GetProperty("state").GetString());
            await SqlAsync("UPDATE catalog.vod_settings SET paused_until = now()");
        }
        Assert.Equal(("unavailable", 120), ((await ScanAsync()).GetProperty("reason").GetString(), Int(await ScanAsync(), "left")));
        Assert.Equal("stopped", await AlertAsync());

        Assert.NotEmpty(_logs);
        var traces = string.Join('\n', _logs) + await StateAsync() + (await _admin.GetAsync("/api/admin/audit")).Body;
        Assert.DoesNotContain(Key[..12], traces);
        Assert.DoesNotContain("tresc-tokenu", traces);
        Assert.DoesNotContain("api_key", string.Join('\n', _logs));
        await _database.AssertDeniedAsync(DbRole.Search, "SELECT * FROM catalog.vod_checks");
        await _database.AssertDeniedAsync(DbRole.Search, "SELECT error FROM catalog.vod_settings");
        await _database.AssertDeniedAsync(DbRole.Search, "SELECT * FROM catalog.tmdb_scans");
    }

    [Fact]
    public async Task Jeden_klopotliwy_tytul_nie_zatrzymuje_pozostalych()
    {
        await ImportAsync(); // Pusta pierwsza synchronizacja.
        await EnableAsync();
        await TitlesAsync(1, 5);
        _answers["/3/movie/3/watch/providers"] = (500, "x");
        for (var round = 0; round < 3; round++)
        {
            await DrainAsync();
            await SqlAsync("UPDATE catalog.vod_settings SET paused_until = NULL");
            await DrainAsync();
            await SqlAsync("UPDATE catalog.vod_settings SET paused_until = NULL");
        }
        var titles = (await StateAsync()).GetProperty("titles");
        Assert.Equal((4, 1, 0), (Int(titles, "done"), Int(titles, "failed"), Int(titles, "waiting")));
        Assert.Equal(7, _requests.Count); // Trzy próby i dopiero następnego dnia kolejna.
        _answers["/3/movie/3/watch/providers"] = (200, Nothing);
        await AgeAsync("next_check_at = now() WHERE error IS NOT NULL");
        await DrainAsync();
        Assert.Equal(5, Int((await StateAsync()).GetProperty("titles"), "done"));
    }

    [Fact]
    public async Task Test_klucza_sprawdza_wpisany_i_zapisany_a_klucza_nie_zdradza()
    {
        const string path = "/3/authentication", tests = "/api/admin/integrations/tmdb/tests", Typed = "wpisany-klucz-0123456789";
        async Task<string?> TestAsync(string? value)
        {
            var started = await _admin.PostAsync(tests, new { value });
            Assert.Equal(200, started.Status);
            var url = $"{tests}/{started.Body.GetProperty("testId").GetGuid()}";
            Assert.Equal(JsonValueKind.Null, (await _admin.GetAsync(url)).Body.GetProperty("result").ValueKind);
            Assert.True(await _tester.ProcessNextAsync(Cancel));
            var reply = await _admin.GetAsync(url);
            Assert.DoesNotContain("klucz", reply.Body.ToString());
            return reply.Body.GetProperty("result").GetString();
        }

        Assert.Equal("no_tmdb_key", (await _admin.PostAsync(tests, new { })).ErrorCode);
        Assert.Equal("invalid_key", (await _admin.PostAsync(tests, new { value = "krótki" })).ErrorCode);
        _answers[path] = (200, """{"success":true,"status_code":1}""");
        Assert.Equal("works", await TestAsync(Typed));
        Assert.Equal($"GET {path}?api_key={Typed}", Assert.Single(_requests));
        await EnableAsync();
        Assert.Equal("works", await TestAsync(null));
        Assert.EndsWith(Key, _requests.Last());

        foreach (var (answer, result) in new[] { ((401, """{"status_code":7}"""), "invalid_key"), ((401, """{"status_code":10}"""), "account_blocked"), ((500, ""), "unavailable"),
            ((200, "{}"), "unavailable") })
        {
            _answers[path] = answer;
            Assert.Equal(result, await TestAsync(Typed));
        }
        Assert.Null(await AlertAsync()); // Zły wpisany klucz nie blokuje zapisanego.

        // Po odblokowaniu konta test zapisanego klucza przywraca pracę.
        await SqlAsync("UPDATE catalog.vod_settings SET error = 'account_blocked', paused_until = 'infinity'");
        _answers[path] = (200, """{"success":true}""");
        Assert.Equal("works", await TestAsync(null));
        Assert.Null(await AlertAsync());

        // Po 429 test nie pyta TMDB, dopóki trwa przerwa.
        _answers[path] = (429, "{}");
        Assert.Equal("rate_limited", await TestAsync(null));
        var count = _requests.Count;
        Assert.Equal("rate_limited", await TestAsync(null));
        Assert.Equal(count, _requests.Count);
        await _tmdb.StopAsync(Cancel);
        await SqlAsync("UPDATE catalog.vod_settings SET error = NULL, paused_until = NULL");
        Assert.Equal("unavailable", await TestAsync(null));

        Assert.Equal(0L, await _database.RunAsync(DbRole.SecretsWorker, "SELECT count(*) FROM integration.key_tests WHERE ciphertext IS NOT NULL"));
        await _database.AssertDeniedAsync(DbRole.SecretsApi, "SELECT ciphertext FROM integration.key_tests");
        // Tylko główny administrator.
        await _database.RunAsync(DbRole.Identity, "INSERT INTO identity.users (user_id, email, email_normalized, password_hash) SELECT gen_random_uuid(), 'widz@example.test', 'widz@example.test', password_hash FROM identity.users LIMIT 1");
        var viewer = _api.NewBrowser();
        await viewer.LoginAsync("widz@example.test", TestApi.AdminPassword);
        foreach (var url in new[] { "/api/admin/tmdb", "/api/admin/tmdb/alert", "/api/admin/tmdb/no-id", $"{tests}/{Guid.NewGuid()}" }) Assert.Equal(403, (await viewer.GetAsync(url)).Status);
        foreach (var url in new[] { tests, $"/api/admin/tmdb/scans/{Guid.NewGuid()}" }) Assert.Equal(403, (await viewer.PostAsync(url, new { })).Status);
        Assert.Equal(403, (await viewer.SendAsync(HttpMethod.Put, "/api/admin/tmdb", new { paused = true, batchLimit = 1 })).Status);
    }

    [Fact]
    public async Task Ocena_tmdb_ma_pierwszenstwo_w_widoku_filtrze_i_sortowaniu()
    {
        const string settings = "/api/admin/import-settings";
        await _admin.SendAsync(HttpMethod.Put, settings, new { fields = new[] { "ratings" } });
        object Item(string copy, string id, double rating) => _syncer.Movie(copy, "Film " + copy, tmdb: id, extended: new { communityRating = rating });
        await ImportAsync(Item("a", "1", 9.5), Item("b", "2", 6), Item("c", "3", 7), _syncer.Movie("d", "Film d", tmdb: "4"));
        static string Movie(double average, int votes, string rest = "") =>
            "{\"id\":1,\"vote_average\":" + average.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"vote_count\":" + votes + rest + ",\"watch/providers\":{\"results\":{}}}";
        _answers["/3/movie/1"] = (200, Movie(5.449, 1200, """
            ,"belongs_to_collection":{"id":7,"name":"Kolekcja"},"videos":{"results":[{"site":"Vimeo","type":"Trailer","key":"abcdefghijk"},{"site":"YouTube","type":"Trailer","iso_639_1":"en","key":"nieoficjalny"},
            {"site":"YouTube","type":"Trailer","key":"zly klucz"},{"site":"YouTube","type":"Trailer","iso_639_1":"en","official":true,"key":"oficjalny_1"}]}
            """));
        _answers["/3/movie/2"] = (200, Movie(8.25, 3));
        _answers["/3/movie/3"] = (200, Movie(0, 0)); // Zero głosów to brak oceny, a nie 0.
        _answers["/3/movie/4"] = (200, """{"id":4}"""); // Bez dołączonych serwisów pytamy o nie osobno.
        _answers["/3/movie/4/watch/providers"] = (200, Offers);

        async Task<string> RatingsAsync(string query) => string.Join(' ', (await _admin.GetAsync("/api/movies?" + query)).Body.GetProperty("movies").EnumerateArray().Select(movie =>
            movie.GetProperty("title").GetString()![5..] + (movie.GetProperty("rating") is { ValueKind: JsonValueKind.Object } rating
                ? $"{rating.GetProperty("value").GetDecimal():0.0}{rating.GetProperty("source").GetString()![0]}{rating.GetProperty("votes")}" : "-").Replace(',', '.')));
        Assert.Equal("a9.5j c7.0j b6.0j d-", await RatingsAsync("sort=rating"));
        await EnableAsync();
        await DrainAsync();
        Assert.Equal("b8.3t3 c7.0j a5.4t1200 d-", await RatingsAsync("sort=rating"));
        Assert.Equal("b8.3t3 c7.0j", await RatingsAsync("rating=7"));
        var details = (await _admin.GetAsync($"/api/movies/{await MediaAsync("a")}?lang=pl")).Body.GetProperty("rating");
        Assert.Equal((5.4, "tmdb", 1200), (details.GetProperty("value").GetDouble(), details.GetProperty("source").GetString(), Int(details, "votes")));
        Assert.Equal("available", await StatusAsync("d"));
        Assert.Equal(5, _requests.Count);
        Assert.Equal("7 Kolekcja oficjalny_1", await SqlAsync("SELECT collection_id || ' ' || collection_name || ' ' || key FROM catalog.vod_checks JOIN catalog.trailers USING (media_id) WHERE collection_id IS NOT NULL AND official"));
        // Po 6 miesiącach (z limitem) i po wyłączeniu wraca ocena z Jellyfina.
        await LimitAsync();
        await AgeAsync("checked_at = now() - interval '181 days' WHERE lookup = 'tmdb:1'");
        Assert.Equal("a9.5j b8.3t3 c7.0j d-", await RatingsAsync("sort=rating"));
        await SaveAsync(enabled: false);
        Assert.Equal("a9.5j c7.0j b6.0j d-", await RatingsAsync("sort=rating"));
    }

    [Fact]
    public async Task Po_aktualizacji_ze_starszej_wersji_nic_nie_jest_skanowane_od_nowa()
    {
        await UpgradeAsync(15, """
            INSERT INTO catalog.media (media_id, type) SELECT gen_random_uuid(), 'movie' FROM generate_series(1, 80);
            INSERT INTO catalog.external_ids (type, provider, value, media_id) SELECT 'movie', 'tmdb', row_number() OVER ()::text, media_id FROM catalog.media;
            UPDATE catalog.vod_settings SET enabled = true;
            INSERT INTO catalog.vod_checks (media_id, lookup, country, next_check_at, checked_at, found) SELECT media_id, 'tmdb:' || value, country, now() + interval '7 days', now(), true FROM catalog.external_ids, catalog.vod_settings;
            """);
        await DrainAsync();
        Assert.Equal((0, 0), (_requests.Count, (await ScansAsync()).Length));
        // Wersje tytułów (0052) przychodzą średnio co 20 sekund: 80 tytułów w niecałe pół godziny, ale wszystkie nie ruszają naraz.
        Assert.InRange((double)(await SqlAsync("SELECT extract(epoch FROM max(next_check_at) - min(next_check_at))::float8 / 60 FROM catalog.vod_checks"))!, 15, 27);
        Assert.Equal(true, await SqlAsync("SELECT bool_and(next_check_at BETWEEN now() + interval '10 seconds' AND now() + interval '1 day 3 minutes') FROM catalog.vod_checks"));
    }

    [Theory]
    [InlineData("normal", 1000, 1000, null, null, null, 0, 520)]
    [InlineData("slow", 100, 200, null, null, null, 0, 200)]
    [InlineData("very_slow", 10, 10, null, null, null, 0, 100)]
    // Od 12:00 pracuje do 14:00, a resztę robi nazajutrz od 10:00: 7200 s, 20 godzin przerwy i 2800 s.
    [InlineData("slow", 10000, 10000, null, 10, 14, 0, 7200 + 72000 + 2800)]
    // Przez północ: czeka do 22:00.
    [InlineData("slow", 60, 60, null, 22, 2, 0, 36060)]
    // 100 na dobę, 40 już dziś było: 60 dziś, 100 jutro i 10 pojutrze.
    [InlineData("slow", 170, 170, 100, null, null, 40, 43200 + 86400 + 10)]
    [InlineData("normal", 0, 0, 5, null, null, 0, 0)]
    public void Czas_do_konca_uwzglednia_zapytania_godziny_i_limit(string mode, int titles, int requests, int? daily, int? from, int? to, int today, int seconds) =>
        Assert.Equal(seconds, ScanEstimate.Left(new DateTime(2026, 1, 5, 12, 0, 0), titles, requests, ScanEstimate.Interval(mode), new ScanWindow(daily, from, to), today).TotalSeconds, 1.0);
}
