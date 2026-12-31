using System.Text.Json;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Wiek danych i limit 6 miesięcy jako wybór administratora.</summary>
public sealed partial class VodTests
{
    /// <summary>Włącza limit 6 miesięcy tak, jakby działał od dawna.</summary>
    private async Task LimitAsync()
    {
        await SqlAsync("UPDATE catalog.vod_settings SET six_months = true");
        await SqlAsync("UPDATE catalog.vod_settings SET six_months_at = now() - interval '31 days'");
    }

    /// <summary>Dane sprzed ponad doby, więc wolno je pobrać ponownie.</summary>
    private Task YesterdayAsync() => SqlAsync("UPDATE catalog.vod_checks SET checked_at = now() - interval '25 hours'; UPDATE catalog.tvdb_checks SET checked_at = now() - interval '25 hours'");

    private Task<Reply> SaveLimitAsync(bool sixMonths) => _admin.SendAsync(HttpMethod.Put, "/api/admin/vod", new { enabled = true, country = "PL", sixMonths });
    private Task<Reply> SaveAgeAsync(int newHours, int openDays, int oldDays) => _admin.SendAsync(HttpMethod.Put, "/api/admin/data-age", new { newHours, openDays, oldDays });
    private Task<object?> QueueAsync(string service) => SqlAsync($"SELECT coalesce(string_agg(priority::text, ','), '') FROM catalog.{service}_queue");

    [Fact]
    public async Task Nowych_danych_nikt_nie_pobiera_drugi_raz()
    {
        _answers["/3/movie/1"] = (200, Film(1, "Pierwszy", ""));
        _answers["/3/movie/2"] = (200, Film(2, "Drugi", ""));
        await ImportAsync(_syncer.Movie("a", "Pierwszy", tmdb: "1"), _syncer.Movie("b", "Drugi", tmdb: "2"));
        await EnableAsync();
        await DrainAsync();
        var (a, b) = (await MediaAsync("a"), await MediaAsync("b"));
        async Task<(int Tmdb, int Fresh, int Nowhere)> AskAsync(params Guid[] titles)
        {
            var reply = (await RefreshAsync(_admin, titles)).Body;
            return (Int(reply, "tmdbTitles"), Int(reply, "fresh"), Int(reply, "nowhere"));
        }
        async Task<bool> IsNewAsync() => (await _admin.GetAsync($"/api/admin/refresh/{a}")).Body.GetProperty("tmdb").GetProperty("isNew").GetBoolean();

        // Tuż przed granicą doby i tuż po niej. Zbiorcze odświeżenie mówi, ile tytułów pominęło.
        await AgeAsync("checked_at = now() - interval '23 hours 59 minutes'");
        Assert.True(await IsNewAsync());
        Assert.Equal((0, 2, 0), await AskAsync(a, b));
        await AgeAsync($"checked_at = now() - interval '24 hours 1 minute' WHERE media_id = '{a}'");
        Assert.False(await IsNewAsync());
        Assert.Equal((1, 1, 0), await AskAsync(a, b));
        _requests.Clear();
        await DrainAsync();
        Assert.Contains("/3/movie/1?", Assert.Single(_requests));
        Assert.True(await IsNewAsync());

        // Wyjątki: nieudana próba, niepełne dane po aktualizacji portalu i inny numer.
        foreach (var change in new[] { "attempts = 1", "complete = false", "error = 'unavailable'" })
        {
            await SqlAsync("DELETE FROM catalog.tmdb_queue");
            await AgeAsync("checked_at = now(), attempts = 0, complete = true, error = NULL");
            Assert.True(await IsNewAsync());
            await AgeAsync(change);
            Assert.False(await IsNewAsync());
            Assert.Equal((1, 0, 0), await AskAsync(a));
        }
        await AgeAsync("checked_at = now(), attempts = 0, complete = true, error = NULL");
        await _database.RunAsync(DbRole.Catalog, "UPDATE catalog.external_ids SET value = '9' WHERE provider = 'tmdb' AND value = '1'");
        Assert.False(await IsNewAsync());
    }

    [Fact]
    public async Task Otwarcie_strony_odswieza_dopiero_dane_starsze_niz_tydzien_i_raz()
    {
        _answers["/3/movie/1"] = (200, Film(1, "Pierwszy", ""));
        await ImportAsync(_syncer.Movie("a", "Pierwszy", tmdb: "1"));
        await EnableAsync();
        await DrainAsync();
        var (a, other) = (await MediaAsync("a"), (await PersonAsync(false, _syncer.InstanceId)).Browser);

        await AgeAsync("checked_at = now() - interval '6 days 23 hours'");
        await _admin.GetAsync($"/api/movies/{a}");
        Assert.Equal("", await QueueAsync("tmdb"));
        await AgeAsync("checked_at = now() - interval '7 days 1 minute'");
        // Dwie osoby otwierają tę samą stronę. Prośba jest jedna i czeka za ręcznymi.
        Assert.Equal([200, 200], (await Task.WhenAll(_admin.GetAsync($"/api/movies/{a}"), other.GetAsync($"/api/movies/{a}"))).Select(reply => reply.Status));
        Assert.Equal("2", await QueueAsync("tmdb"));
        _requests.Clear();
        await DrainAsync();
        Assert.Single(_requests);
        await _admin.GetAsync($"/api/movies/{a}");
        Assert.Equal("", await QueueAsync("tmdb"));

        // Wstrzymane pobieranie i niedawna nieudana próba też niczego nie dodają.
        await AgeAsync("checked_at = now() - interval '8 days', attempts = 2, next_check_at = now() + interval '1 hour'");
        await _admin.GetAsync($"/api/movies/{a}");
        Assert.Equal("", await QueueAsync("tmdb"));
        await AgeAsync("attempts = 0");
        await _admin.SendAsync(HttpMethod.Put, "/api/admin/tmdb", new { paused = true, batchLimit = 100 });
        await _admin.GetAsync($"/api/movies/{a}");
        Assert.Equal("", await QueueAsync("tmdb"));
    }

    [Fact]
    public async Task Wiek_danych_ustawia_glowny_administrator_i_widzi_koszt()
    {
        for (var id = 1; id <= 3; id++) _answers[$"/3/movie/{id}"] = (200, Film(id, $"Film {id}", ""));
        await ImportAsync(_syncer.Movie("a", "Film 1", tmdb: "1"), _syncer.Movie("b", "Film 2", tmdb: "2"), _syncer.Movie("c", "Film 3", tmdb: "3"));
        await EnableAsync();
        await DrainAsync();
        Assert.Equal(true, await SqlAsync("SELECT bool_and(next_check_at BETWEEN now() + interval '29 days 23 hours' AND now() + interval '40 days') FROM catalog.vod_checks"));

        var moderator = (await PersonAsync(true)).Browser;
        Assert.Equal((403, 403), ((await moderator.GetAsync("/api/admin/data-age")).Status, (await moderator.SendAsync(HttpMethod.Put, "/api/admin/data-age", new { newHours = 24, openDays = 7, oldDays = 30 })).Status));
        foreach (var (hours, open, old, field) in new[] { (0, 7, 30, "newHours"), (73, 7, 30, "newHours"), (24, 2, 30, "openDays"), (24, 31, 30, "openDays"), (24, 7, 13, "oldDays"), (24, 7, 91, "oldDays") })
        {
            var reply = await SaveAgeAsync(hours, open, old);
            Assert.Equal((422, field), (reply.Status, reply.Body.GetProperty("error").GetProperty("details")[0].GetString()));
        }
        await SqlAsync("INSERT INTO catalog.media (media_id, type) SELECT gen_random_uuid(), 'movie' FROM generate_series(1, 700)");
        await SqlAsync("INSERT INTO catalog.external_ids (type, provider, value, media_id) SELECT 'movie', 'tmdb', (1000 + row_number() OVER ())::text, media_id FROM catalog.media m WHERE NOT EXISTS (SELECT FROM catalog.external_ids e WHERE e.media_id = m.media_id)");
        await SqlAsync("INSERT INTO catalog.vod_checks (media_id, lookup, country, next_check_at, checked_at, found, complete) SELECT media_id, lookup, country, now() + interval '30 days', now(), true, true FROM catalog.vod WHERE lookup IS NOT NULL ON CONFLICT DO NOTHING");
        // 703 tytuły co średnio 35 dni to 21 zapytań na dobę, a co 70 dni o połowę mniej.
        async Task<int> CostAsync(int old) => Int((await _admin.PostAsync("/api/admin/data-age/cost", new { newHours = 24, openDays = 7, oldDays = old })).Body, "tmdb");
        Assert.Equal((21, 11), (await CostAsync(30), await CostAsync(60)));

        // Zapis bez zmiany okresu nie losuje terminów od nowa, a zmiana okresu przesuwa wszystkie, rozłożone w czasie.
        var before = await SqlAsync("SELECT max(next_check_at) FROM catalog.vod_checks");
        Assert.Equal(204, (await SaveAgeAsync(12, 10, 30)).Status);
        Assert.Equal(before, await SqlAsync("SELECT max(next_check_at) FROM catalog.vod_checks"));
        Assert.Equal(204, (await SaveAgeAsync(12, 10, 60)).Status);
        Assert.Equal(true, await SqlAsync("SELECT bool_and(next_check_at BETWEEN now() + interval '59 days 23 hours' AND now() + interval '80 days') AND max(next_check_at) - min(next_check_at) > interval '15 days' FROM catalog.vod_checks"));
        Assert.Contains("data_age_changed", (await _admin.GetAsync("/api/admin/audit")).Body.GetRawText());
        // Skrócenie okresu nie robi z całego katalogu zaległości na dziś.
        await AgeAsync("checked_at = now() - interval '50 days'");
        Assert.Equal(204, (await SaveAgeAsync(12, 10, 30)).Status);
        Assert.InRange((long)(await SqlAsync("SELECT count(*) FROM catalog.vod_checks WHERE next_check_at <= now() + interval '1 day'"))!, 30, 120);
    }

    [Fact]
    public async Task W_tle_najpierw_ida_tytuly_ktorych_ktos_uzywa()
    {
        for (var id = 1; id <= 2; id++) _answers[$"/3/movie/{id}"] = (200, Film(id, $"Film {id}", ""));
        await ImportAsync(_syncer.Movie("a", "Film 1", tmdb: "1"));
        await SqlAsync("INSERT INTO catalog.media (media_id, type) VALUES ('22222222-2222-4222-8222-222222222222', 'movie')");
        await SqlAsync("INSERT INTO catalog.external_ids (type, provider, value, media_id) VALUES ('movie', 'tmdb', '2', '22222222-2222-4222-8222-222222222222')");
        await EnableAsync();
        await DrainAsync();
        // Niczyj czeka dłużej, a i tak idzie na końcu.
        await AgeAsync("next_check_at = now() - CASE WHEN lookup = 'tmdb:2' THEN interval '5 days' ELSE interval '1 minute' END");
        _requests.Clear();
        await DrainAsync();
        Assert.Equal(["1", "2"], _requests.Select(line => line.Split('/', '?')[3]));
    }

    [Fact]
    public async Task Bez_limitu_nic_nie_znika_z_powodu_wieku_a_wlaczenie_niczego_nie_kasuje_od_razu()
    {
        _answers["/3/movie/1"] = (200, Credits(1, [Person(11, "Jan", photo: "/twarz.jpg")], []));
        _answers["/3/person/11"] = (200, """{"id":11,"name":"Jan","profile_path":"/twarz.jpg","biography":"Story","translations":{"translations":[]}}""");
        _images["twarz.jpg"] = (200, Image(400, 600));
        await ImportSeenAsync(_syncer.Movie("a", "Film", tmdb: "1"));
        await EnableAsync();
        await DrainAsync();
        await OpenAsync("/api/people/11");
        await DrainDetailsAsync();
        var settings = (await _admin.GetAsync("/api/admin/vod")).Body;
        Assert.False(settings.GetProperty("sixMonths").GetBoolean());
        Task OldAsync() => SqlAsync("UPDATE catalog.vod_checks SET checked_at = now() - interval '400 days'; UPDATE catalog.person_details SET checked_at = now() - interval '400 days', photo_at = now() - interval '400 days'; UPDATE catalog.person_biographies SET fetched_at = now() - interval '25 hours'");
        async Task CleanAsync()
        {
            _api.Dispose();
            _api = new TestApi(_database);
            _admin = await _api.AdminAsync();
            // Sprzątanie rusza razem z API. Biografia znika zawsze, więc po niej poznajemy, że już było.
            for (var i = 0; i < 100 && (long)(await SqlAsync("SELECT count(*) FROM catalog.person_biographies"))! > 0; i++) await Task.Delay(100, Cancel);
            await Task.Delay(1000, Cancel);
        }
        async Task<string> LeftAsync() => (string)(await SqlAsync("SELECT (SELECT count(*) FROM catalog.vod WHERE checked_at IS NOT NULL) || ' ' || (SELECT count(*) FROM catalog.people WHERE photo_at IS NOT NULL) || ' ' || (SELECT count(*) FROM catalog.vod_checks) || ' ' || (SELECT count(photo) FROM catalog.person_details)"))!;

        // Bez limitu zostaje wszystko poza biografią.
        await OldAsync();
        await CleanAsync();
        Assert.Equal("1 1 1 1", await LeftAsync());
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM catalog.person_biographies"));
        var old = (await _admin.GetAsync("/api/admin/vod")).Body.GetProperty("old");
        Assert.Equal((1, 1), (Int(old, "titles"), Int(old, "pictures")));

        // Włączenie: tytuł zostaje i dostaje termin w ciągu 20 dni, a zdjęcia znikają i wracają przy użyciu.
        await SqlAsync("INSERT INTO catalog.person_biographies (person_id, text_en, fetched_at) VALUES (11, 'x', now() - interval '25 hours') ON CONFLICT DO NOTHING");
        Assert.Equal(204, (await SaveLimitAsync(true)).Status);
        Assert.Equal(true, await SqlAsync("SELECT bool_and(next_check_at <= now() + interval '20 days') FROM catalog.vod_checks"));
        await CleanAsync();
        Assert.Equal("1 0 1 0", await LeftAsync());
        // Zapis bez tego pola nie zmienia wyboru.
        await SaveAsync();
        Assert.True((await _admin.GetAsync("/api/admin/vod")).Body.GetProperty("sixMonths").GetBoolean());

        // Po 30 dniach znika to, czego nie udało się odświeżyć, także z kopii przywróconej po latach. Wyłączenie przywraca widoczność.
        await SqlAsync("UPDATE catalog.vod_settings SET six_months_at = now() - interval '31 days'");
        Assert.StartsWith("0 0 1", await LeftAsync());
        Assert.Equal(204, (await SaveLimitAsync(false)).Status);
        Assert.StartsWith("1 0 1", await LeftAsync());
        Assert.Equal(204, (await SaveLimitAsync(true)).Status);
        await SqlAsync("UPDATE catalog.vod_settings SET six_months_at = now() - interval '31 days'");
        await SqlAsync("INSERT INTO catalog.person_biographies (person_id, text_en, fetched_at) VALUES (11, 'x', now() - interval '25 hours') ON CONFLICT DO NOTHING");
        await CleanAsync();
        Assert.Equal("0 0 0 0", await LeftAsync());
        Assert.Contains("\"sixMonths\":true", (await _admin.GetAsync("/api/admin/audit")).Body.GetRawText().Replace(" ", ""));

        // Pół roku po wyłączeniu TMDB znika wszystko, choćby limit był wyłączony.
        Assert.Equal(204, (await SaveLimitAsync(false)).Status);
        await SqlAsync("UPDATE catalog.vod_settings SET enabled = false");
        Assert.Equal(true, await SqlAsync("SELECT catalog.tmdb_since() = '-infinity'"));
        await SqlAsync("UPDATE catalog.vod_settings SET disabled_at = now() - interval '181 days'");
        Assert.Equal(true, await SqlAsync("SELECT catalog.tmdb_since() = now()"));
    }

    [Fact]
    public async Task Po_aktualizacji_do_0043_nic_nie_rusza_naraz()
    {
        await UpgradeAsync(42, """
            INSERT INTO catalog.media (media_id, type) SELECT gen_random_uuid(), 'movie' FROM generate_series(1, 300);
            INSERT INTO catalog.external_ids (type, provider, value, media_id) SELECT 'movie', 'tmdb', row_number() OVER ()::text, media_id FROM catalog.media;
            UPDATE catalog.vod_settings SET enabled = true;
            INSERT INTO catalog.vod_checks (media_id, lookup, country, next_check_at, checked_at, found, premieres_at) SELECT media_id, 'tmdb:' || value, country, now(), now() - interval '40 days', true, now() - interval '40 days' FROM catalog.external_ids, catalog.vod_settings;
            INSERT INTO catalog.releases (media_id, data) SELECT media_id, '[]' FROM catalog.media;
            """);
        // Migracja 0052 pyta jeszcze raz o wersje tytułów, średnio raz na 20 sekund: 300 filmów w 100 minut, a nie naraz.
        Assert.Equal((false, false), (await SqlAsync("SELECT bool_or(complete) FROM catalog.vod_checks"), await SqlAsync("SELECT six_months FROM catalog.vod_settings")));
        Assert.InRange((long)(await SqlAsync("SELECT count(*) FROM catalog.vod_checks WHERE next_check_at <= now() + interval '12 minutes'"))!, 8, 65);
        Assert.Equal(true, await SqlAsync("SELECT max(next_check_at) <= now() + interval '10 days' FROM catalog.vod_checks"));
    }
}
