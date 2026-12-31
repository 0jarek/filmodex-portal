using System.Text.Json;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Statystyki dla administratorów.</summary>
public sealed partial class VodTests
{
    private const string Statistics = "/api/admin/statistics?zone=Europe%2FWarsaw";

    [Fact]
    public async Task Statystyki_licza_katalog_a_administrator_serwera_nie_dowie_sie_niczego_o_cudzych()
    {
        var (keeper, _) = await PersonAsync(false, _syncer.InstanceId);
        await _syncer.FullAsync(_syncer.Movie("a", "Pierwszy", tmdb: "1"), _syncer.Movie("b", "Drugi", tmdb: "2"), Series("s", tmdb: "3"),
            Episode("s1", "s", 1, 1, end: 2), Episode("s2", "s", 1, 2), _syncer.Movie("bez", "Bez numeru"));
        await ProcessAsync();
        var before = (await keeper.GetAsync(Statistics)).Body.GetRawText();
        using (var own = JsonDocument.Parse(before))
        {
            var catalog = own.RootElement.GetProperty("catalog");
            // Plik z dwoma odcinkami to dwa odcinki, a drugi plik z tym samym odcinkiem go nie podwaja.
            Assert.Equal((2, 1, 2, 0, 1), (Int(catalog, "movies"), Int(catalog, "series"), Int(catalog, "episodes"), Int(catalog, "repeated"), Int(catalog, "moderation")));
            Assert.Equal((false, JsonValueKind.Null), (own.RootElement.GetProperty("everything").GetBoolean(), own.RootElement.GetProperty("added").ValueKind));
            var server = Assert.Single(Items(own.RootElement, "servers"));
            Assert.Equal((2, 1, 2, 4), (Int(server, "movies"), Int(server, "series"), Int(server, "episodes"), Int(server, "files")));
            Assert.Equal((2, 2), (Int(server, "polishAudio"), Int(server, "unknownAudio")));
            var months = Items(own.RootElement.GetProperty("growth"), "months");
            Assert.Equal((12, 12), (months.Length, Items(own.RootElement.GetProperty("growth"), "weeks").Length));
        }

        // Na cudzym serwerze pojawia się ten sam tytuł, inny i taki, który czeka w moderacji. Portal dodaje też własny.
        var other = await Syncer.CreateAsync(_api, _admin);
        await other.FullAsync(other.Movie("x1", "Pierwszy", tmdb: "1"), other.Movie("x2", "Tylko u innych", tmdb: "77"), other.Movie("x3", "Cudzy bez numeru"));
        await ProcessAsync();
        await _database.RunAsync(DbRole.Catalog, """
            INSERT INTO catalog.media (media_id, type, from_tmdb, added_by, incomplete, away, hidden_at) VALUES
                (gen_random_uuid(), 'movie', true, 'request', false, false, NULL), (gen_random_uuid(), 'movie', true, 'collection', true, true, now())
            """);
        Assert.Equal(before, (await keeper.GetAsync(Statistics)).Body.GetRawText());

        var all = (await _admin.GetAsync(Statistics)).Body;
        var numbers = all.GetProperty("catalog");
        Assert.Equal((3, 1, 1, 2), (Int(numbers, "movies"), Int(numbers, "series"), Int(numbers, "repeated"), Int(numbers, "moderation")));
        Assert.Equal(1, Int(all.GetProperty("added"), "quarantine"));
        var reason = Assert.Single(Items(all.GetProperty("added"), "reasons"));
        Assert.Equal(("request", 1), (reason.GetProperty("reason").GetString(), Int(reason, "movies")));
        Assert.Equal([1, 1], Items(all, "servers").Select(server => Int(server, "repeated")));

        // Zablokowany serwer jest na liście, ale jego tytuły nie liczą się do katalogu.
        Assert.Equal(204, (await _admin.SetStatusAsync(other.InstanceId, "blocked")).Status);
        all = (await _admin.GetAsync(Statistics)).Body;
        Assert.Equal((2, 0, 2), (Int(all.GetProperty("catalog"), "movies"), Int(all.GetProperty("catalog"), "repeated"), Items(all, "servers").Length));
    }

    [Fact]
    public async Task Statystyki_pokazuja_skad_sa_dane_i_ile_maja_lat()
    {
        _answers["/3/movie/1/watch/providers"] = (200, Offers);
        await ImportAsync(_syncer.Movie("a", "Pierwszy", tmdb: "1"), _syncer.Movie("b", "Drugi", tmdb: "2"), _syncer.Movie("c", "Trzeci", "tt0000001"));
        await EnableAsync();
        await DrainAsync();
        await _syncer.FullAsync(_syncer.Movie("a", "Pierwszy", tmdb: "1"), _syncer.Movie("b", "Drugi", tmdb: "2"), _syncer.Movie("c", "Trzeci", "tt0000001"), _syncer.Movie("d", "Czwarty", tmdb: "4"));
        await ProcessAsync();
        Assert.Equal(200, (await RefreshAsync(_admin, await MediaAsync("d"))).Status);
        var all = (await _admin.GetAsync(Statistics)).Body;
        var vod = Items(all.GetProperty("data"), "fields").Single(field => field.GetProperty("field").GetString() == "vod");
        Assert.Equal((4, 1), (Int(vod, "total"), Int(vod, "have")));
        var age = Items(all, "ages").Single(row => row.GetProperty("service").GetString() == "tmdb");
        Assert.Equal(4, new[] { "fresh", "current", "old", "none", "noId" }.Sum(name => Int(age, name)));
        Assert.Equal((3, 1), (Int(age, "fresh"), Int(age, "none"))); // Odpowiedź „nie ma takiego filmu” też jest świeża.
        var queue = all.GetProperty("queues").GetProperty("tmdb");
        Assert.Equal(("ready", 1, true), (queue.GetProperty("state").GetString(), Int(queue, "waiting"), queue.GetProperty("seconds").GetInt64() > 0));

        // Czas zależy od całej kolejki, więc administrator serwera zna tylko liczbę swoich tytułów.
        var (keeper, _) = await PersonAsync(false, _syncer.InstanceId);
        queue = (await keeper.GetAsync(Statistics)).Body.GetProperty("queues").GetProperty("tmdb");
        Assert.Equal((1, JsonValueKind.Null), (Int(queue, "waiting"), queue.GetProperty("seconds").ValueKind));
    }

    [Fact]
    public async Task Statystyki_ludzi_i_portalu_widzi_tylko_glowny_administrator()
    {
        var (keeper, keeperId) = await PersonAsync(false, _syncer.InstanceId);
        var (person, personId) = await PersonAsync();
        foreach (var path in new[] { "/api/admin/statistics", "/api/admin/statistics/people", "/api/admin/statistics/portal" })
        {
            Assert.Equal((401, 403, 200), ((await _api.NewBrowser().GetAsync(path)).Status, (await person.GetAsync(path)).Status, (await _admin.GetAsync(path)).Status));
            Assert.Equal(path.EndsWith("statistics", StringComparison.Ordinal) ? 200 : 403, (await keeper.GetAsync(path)).Status);
        }

        foreach (var zone in new[] { "Nie/Ma", "UTC'; DROP TABLE x", new string('a', 300) })
            Assert.Equal(422, (await _admin.GetAsync($"/api/admin/statistics/people?zone={Uri.EscapeDataString(zone)}")).Status);

        // Po wylogowaniu ostatnia aktywność zostaje, a kto dawno nie wchodził, nie jest aktywny.
        await person.SendAsync(HttpMethod.Delete, "/api/session", null);
        await _database.RunAsync(DbRole.Identity, $"""
            UPDATE identity.users SET last_seen_at = now() - interval '10 days' WHERE user_id = '{keeperId}';
            INSERT INTO identity.users (user_id, email, email_normalized, display_name, password_hash) SELECT gen_random_uuid(), 'nikt@example.test', 'nikt@example.test', 'Nikt', password_hash FROM identity.users LIMIT 1
            """);
        var people = (await _admin.GetAsync("/api/admin/statistics/people?zone=Europe%2FWarsaw")).Body;
        Assert.Equal((4, 2, 3, 1), (Int(people, "accounts"), Int(people, "active7"), Int(people, "active30"), Int(people, "never")));
        Assert.Equal(30, Items(people, "days").Length);
        Assert.Equal(Items(people, "days").Sum(day => Int(day, "count")), Items(people, "methods").Sum(method => Int(method, "count")));
        Assert.True(Items(people, "days")[^1].GetProperty("count").GetInt32() > 0);
        Assert.NotEqual(JsonValueKind.Null, Items(people, "people").Single(row => row.GetProperty("userId").GetGuid() == personId).GetProperty("lastSeenAt").ValueKind);
        // Nic o oglądaniu, a adresy e-mail są tylko na ekranie użytkowników.
        Assert.DoesNotContain("@", people.GetRawText());

        var portal = (await _admin.GetAsync("/api/admin/statistics/portal")).Body;
        Assert.True(portal.GetProperty("databaseBytes").GetInt64() > 1_000_000);
        Assert.Equal(JsonValueKind.Null, portal.GetProperty("backup").ValueKind);
    }
}
