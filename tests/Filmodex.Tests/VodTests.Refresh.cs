using System.Text.Json;
using Filmodex.Data;
using Filmodex.Worker.Import;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Filmodex.Tests;

/// <summary>Biblioteki przy serwerach, ręczne odświeżanie i wersje z nagłówków.</summary>
public sealed partial class VodTests
{
    /// <summary>Konto z zaproszenia z podanymi rolami.</summary>
    private async Task<(Browser Browser, Guid Id)> PersonAsync(bool isModerator = false, params Guid[] instances)
    {
        var email = $"u{Guid.NewGuid():N}@example.test";
        var link = (await _admin.PostAsync("/api/admin/invitations", new { email, send = false })).Body.GetProperty("link").GetString()!;
        var browser = _api.NewBrowser();
        Assert.Equal(200, (await browser.PostAsync("/api/join", new { token = link[(link.IndexOf('#') + 1)..], displayName = "Osoba testowa", password = "dobre haslo testowe", terms = 1 })).Status);
        var id = (await _admin.GetAsync("/api/admin/users")).Body.EnumerateArray().Single(user => user.GetProperty("email").GetString() == email).GetProperty("userId").GetGuid();
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{id}/roles", new { isMainAdmin = false, isModerator, instances })).Status);
        return (browser, id);
    }

    private Task<object?> CopiesSqlAsync(string sql) => _database.RunAsync(DbRole.Availability, sql);
    private Task<Reply> RefreshAsync(Browser browser, params Guid[] mediaIds) => browser.PostAsync("/api/admin/refresh", new { mediaIds });
    private static JsonElement[] Items(JsonElement parent, string name) => [.. parent.GetProperty(name).EnumerateArray()];
    private static async Task<JsonElement> ServerAsync(Browser browser, Guid mediaId) => Assert.Single(Items((await browser.GetAsync($"/api/admin/refresh/{mediaId}")).Body, "servers"));
    private static async Task<string?> ServerStateAsync(Browser browser, Guid mediaId) => (await ServerAsync(browser, mediaId)).GetProperty("state").GetString();
    private async Task<string?[]> AskedAsync(Syncer syncer) => [.. Items((await syncer.Plugin.StatusAsync(_api)).Body, "refreshCopies").Select(id => id.GetString())];
    private Task<JsonElement> LibrariesAsync(Guid instanceId) => LibrariesAsync(_admin, instanceId);
    private static async Task<JsonElement> LibrariesAsync(Browser browser, Guid instanceId) => (await browser.GetAsync($"/api/admin/instances/{instanceId}/libraries")).Body;

    [Fact]
    public async Task Biblioteki_maja_wlasne_liczby_a_suma_liczy_tytul_raz()
    {
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { fields = new[] { "descriptions" }, autoAdd = true })).Status);
        Guid kids = Guid.NewGuid(), empty = Guid.NewGuid();
        await _syncer.LibrariesAsync(_syncer.Library, kids, empty);
        await ImportAsync(
            _syncer.Movie("a", "A", tmdb: "1", extended: new { overview = "Opis" }, cover: new string('a', 64)), _syncer.Movie("a2", "A", tmdb: "1", library: kids),
            _syncer.Movie("b", "B", tmdb: "2", library: kids), _syncer.Movie("bez", "Plik", library: kids), _syncer.Movie("zla", "Z", tmdb: "3", library: Guid.NewGuid()));

        var body = await LibrariesAsync(_syncer.InstanceId);
        (int, int, int, int, int) Numbers(JsonElement numbers)
        {
            var movie = Assert.Single(Items(numbers, "types"));
            return (Int(movie, "titles"), Int(movie, "files"), Int(numbers, "pending"), Int(movie, "withoutOverview"), Int(movie, "withoutCover"));
        }
        JsonElement Library(Guid id) => Items(body, "libraries").Single(library => library.GetProperty("libraryId").GetGuid() == id).GetProperty("numbers");
        Assert.Equal((1, 1, 0, 0, 1), Numbers(Library(_syncer.Library)));
        Assert.Equal((2, 2, 1, 1, 2), Numbers(Library(kids)));
        Assert.Equal((0, 0, 0, 0, 0), Numbers(Library(empty)));
        Assert.Equal(JsonValueKind.Null, Library(empty).GetProperty("changedAt").ValueKind);
        Assert.Equal((2, 3, 1, 1, 2), Numbers(body.GetProperty("total")));
        Assert.Equal((1, 0, 0), (Int(body.GetProperty("covers"), "total"), Int(body.GetProperty("covers"), "ready"), Int(body.GetProperty("covers"), "rejected")));

        var sync = body.GetProperty("lastSync");
        Assert.Equal((true, 5, 3, 1), (sync.GetProperty("isComplete").GetBoolean(), Int(sync, "received"), Int(sync, "accepted"), Int(sync, "pending")));
        Assert.Equal(1, Int(sync.GetProperty("skipped"), "unknown_library"));

        // Pełna synchronizacja bez zmian nie zmienia daty ostatniej zmiany.
        var changed = Library(kids).GetProperty("changedAt").GetDateTime();
        await ImportAsync(
            _syncer.Movie("a", "A", tmdb: "1", extended: new { overview = "Opis" }, cover: new string('a', 64)), _syncer.Movie("a2", "A", tmdb: "1", library: kids),
            _syncer.Movie("b", "B", tmdb: "2", library: kids), _syncer.Movie("bez", "Plik", library: kids));
        body = await LibrariesAsync(_syncer.InstanceId);
        Assert.Equal(changed, Library(kids).GetProperty("changedAt").GetDateTime());
        await _syncer.ChangesAsync(_syncer.NextRevision(), [], "b");
        await ImportJobsAsync();
        body = await LibrariesAsync(_syncer.InstanceId);
        Assert.True(Library(kids).GetProperty("changedAt").GetDateTime() > changed);

        // Moderacja i lista do odczytu przy jednej bibliotece.
        Assert.Equal(1, Int((await _admin.GetAsync($"/api/admin/moderation?instance={_syncer.InstanceId}&library={kids}")).Body, "total"));
        Assert.Equal(0, Int((await _admin.GetAsync($"/api/admin/moderation?instance={_syncer.InstanceId}&library={empty}")).Body, "total"));
        Assert.Single(Items((await _admin.GetAsync($"/api/admin/instances/{_syncer.InstanceId}/pending?library={kids}")).Body, "groups"));
        Assert.Empty(Items((await _admin.GetAsync($"/api/admin/instances/{_syncer.InstanceId}/pending?library={empty}")).Body, "groups"));
    }

    [Fact]
    public async Task Biblioteki_widzi_glowny_administrator_i_administrator_tego_serwera()
    {
        await ImportAsync(_syncer.Movie("a", "A", tmdb: "1"));
        var other = await Syncer.CreateAsync(_api, _admin);
        var (owner, _) = await PersonAsync(false, _syncer.InstanceId);
        var (moderator, _) = await PersonAsync(true);
        var (viewer, _) = await PersonAsync();
        async Task<int> StatusOf(Browser browser, Syncer syncer) => (await browser.GetAsync($"/api/admin/instances/{syncer.InstanceId}/libraries")).Status;
        Assert.Equal((200, 200), (await StatusOf(_admin, _syncer), await StatusOf(_admin, other)));
        Assert.Equal((200, 404), (await StatusOf(owner, _syncer), await StatusOf(owner, other)));
        Assert.Equal((403, 403), (await StatusOf(moderator, _syncer), await StatusOf(viewer, _syncer)));
        Assert.Equal(401, await StatusOf(_api.NewBrowser(), _syncer));
    }

    [Fact]
    public async Task Filtr_biblioteki_nie_omija_polityki_dostepu()
    {
        await ImportAsync(_syncer.Movie("a", "A", tmdb: "1"));
        var (viewer, id) = await PersonAsync();
        var query = $"/api/movies?library={_syncer.InstanceId}.{_syncer.Library}";
        async Task<int> TotalAsync(string address) => Int((await viewer.GetAsync(address)).Body, "total");
        Assert.Equal(0, await TotalAsync(query));
        Assert.Empty((await viewer.GetAsync("/api/movies/filters")).Body.GetProperty("libraries").EnumerateArray());
        await CopiesSqlAsync($"INSERT INTO availability.user_assignments (user_id, instance_id, granted_by) VALUES ('{id}', '{_syncer.InstanceId}', '{id}')");
        Assert.Equal(1, await TotalAsync(query));
        Assert.Equal("Filmy", (await viewer.GetAsync("/api/movies/filters")).Body.GetProperty("libraries").EnumerateArray().Single().GetProperty("name").GetString());
        Assert.Equal(0, await TotalAsync($"/api/movies?library={_syncer.InstanceId}.{Guid.NewGuid()}"));
        Assert.Equal(0, await TotalAsync($"/api/movies?library={Guid.NewGuid()}.{_syncer.Library}"));
        Assert.Equal((400, "invalid_filter"), await viewer.GetAsync("/api/movies?library=bzdura") is var wrong ? (wrong.Status, wrong.ErrorCode) : default);
    }

    [Fact]
    public async Task Reczne_odswiezenie_pyta_tmdb_i_serwer_a_drugie_klikniecie_niczego_nie_dodaje()
    {
        var movie = _syncer.Movie("a", "A", tmdb: "1");
        await ImportAsync(movie, _syncer.Movie("bez", "Plik bez ID", imdb: null));
        _answers["/3/movie/1/watch/providers"] = (200, Nothing);
        await EnableAsync();
        await DrainAsync();
        await YesterdayAsync();
        var media = await MediaAsync("a");
        var asked = _requests.Count;
        Assert.Equal("idle", await ServerStateAsync(_admin, media));
        Assert.Empty(await AskedAsync(_syncer));

        for (var click = 0; click < 2; click++)
        {
            var reply = await RefreshAsync(_admin, media, media, Guid.NewGuid());
            Assert.Equal(200, reply.Status);
            Assert.Equal((2, 1, 1), (Int(reply.Body, "titles"), Int(reply.Body, "tmdbTitles"), Int(reply.Body, "nowhere")));
            Assert.Equal(1, Int(Assert.Single(Items(reply.Body, "servers")), "files"));
        }
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM catalog.tmdb_queue WHERE priority = 1"));
        Assert.Equal(1L, await CopiesSqlAsync("SELECT count(*) FROM availability.refresh_requests"));
        Assert.Contains("refresh_requested", (await _admin.GetAsync("/api/admin/audit")).Body.GetRawText());
        var queue = (await _admin.GetAsync($"/api/admin/refresh?mediaIds={media}&mediaIds={Guid.NewGuid()}")).Body;
        Assert.Equal(media, Assert.Single(Items(queue, "waiting")).GetGuid());

        // Serwer dostaje prośbę, dopóki nie przyśle nowszych danych.
        Assert.Equal("waiting", await ServerStateAsync(_admin, media));
        Assert.Equal([Syncer.CopyId("a")], await AskedAsync(_syncer));
        Assert.Equal([Syncer.CopyId("a")], await AskedAsync(_syncer));
        Assert.Equal("asked", await ServerStateAsync(_admin, media));
        await _syncer.ChangesAsync(_syncer.NextRevision() + 5, [movie]);
        await ImportJobsAsync();
        Assert.Empty(await AskedAsync(_syncer));
        Assert.Equal("done", await ServerStateAsync(_admin, media));

        await DrainAsync();
        Assert.Equal(asked + 1, _requests.Count);
        var tmdb = (await _admin.GetAsync($"/api/admin/refresh/{media}")).Body.GetProperty("tmdb");
        Assert.Equal((false, false), (tmdb.GetProperty("waiting").GetBoolean(), tmdb.GetProperty("failed").GetBoolean()));
        Assert.Empty(Items((await _admin.GetAsync($"/api/admin/refresh?mediaIds={media}")).Body, "waiting"));
    }

    [Fact]
    public async Task Czesciowe_odswiezenie_mowi_ile_plikow_przyszlo()
    {
        object[] files = [.. "abc".Select(copy => _syncer.Movie($"{copy}", "Film", tmdb: "1"))];
        await ImportAsync(files);
        var media = await MediaAsync("a");
        async Task<string> StateAsync()
        {
            var server = Assert.Single(Items((await _admin.GetAsync($"/api/admin/refresh/{media}")).Body, "servers"));
            return $"{server.GetProperty("state").GetString()} {Int(server, "came")} {Int(server, "missed")} {Int(server, "gone")}";
        }

        Assert.Equal("idle 0 0 0", await StateAsync());
        await RefreshAsync(_admin, media);
        await AskedAsync(_syncer);
        await _syncer.ChangesAsync(_syncer.NextRevision() + 5, [files[0]]);
        await ImportJobsAsync();
        Assert.StartsWith("asked", await StateAsync());
        await CopiesSqlAsync("UPDATE availability.refresh_requests SET first_asked_at = now() - interval '25 hours'");
        Assert.Equal("partly 1 2 0", await StateAsync());
        await _syncer.ChangesAsync(_syncer.NextRevision(), [], "b");
        await ImportJobsAsync();
        Assert.Equal("partly 1 1 1", await StateAsync());

        // Nowa prośba nie liczy pliku, którego nie było już przed nią.
        await RefreshAsync(_admin, media);
        await CopiesSqlAsync("UPDATE availability.refresh_requests SET first_asked_at = now() - interval '25 hours'");
        Assert.Equal("expired 0 2 0", await StateAsync());
        await _syncer.ChangesAsync(_syncer.NextRevision() + 5, [files[0], files[2]]);
        await ImportJobsAsync();
        Assert.Equal("done 2 0 0", await StateAsync());
        await _syncer.ChangesAsync(_syncer.NextRevision() + 20, [], "a", "c");
        await ImportJobsAsync();
        Assert.Equal("removed 0 0 2", await StateAsync());
    }

    [Fact]
    public async Task Prosba_wygasa_a_milczenie_serwera_widac()
    {
        await ImportAsync(_syncer.Movie("a", "A", tmdb: "1"));
        var media = await MediaAsync("a");
        // Bez klucza TMDB zostaje samo Jellyfin.
        var reply = (await RefreshAsync(_admin, media)).Body;
        Assert.Equal(("disabled", 0, 0), (reply.GetProperty("tmdb").GetString(), Int(reply, "tmdbTitles"), Int(reply, "nowhere")));
        await _database.RunAsync(DbRole.SecretsApi, "UPDATE integration.instances SET last_seen_at = now() - interval '2 hours'");
        Assert.Equal("silent", await ServerStateAsync(_admin, media));
        await AskedAsync(_syncer);
        await CopiesSqlAsync("UPDATE availability.refresh_requests SET first_asked_at = now() - interval '3 hours'");
        Assert.Equal("noReply", await ServerStateAsync(_admin, media));
        await CopiesSqlAsync("UPDATE availability.refresh_requests SET first_asked_at = now() - interval '25 hours'");
        Assert.Equal("expired", await ServerStateAsync(_admin, media));
        Assert.Empty(await AskedAsync(_syncer));
        // Nowe kliknięcie po wygaśnięciu to nowa prośba.
        await RefreshAsync(_admin, media);
        Assert.Equal([Syncer.CopyId("a")], await AskedAsync(_syncer));
        await _syncer.ChangesAsync(_syncer.NextRevision(), [], "a");
        await ImportJobsAsync();
        Assert.Equal("removed", await ServerStateAsync(_admin, media));
        await _admin.SetStatusAsync(_syncer.InstanceId, "blocked");
        Assert.Equal(1, Int((await RefreshAsync(_admin, media)).Body, "nowhere"));
    }

    [Fact]
    public async Task Prosb_jest_najwyzej_sto_a_dluzsza_kolejka_sie_przewija()
    {
        await ImportAsync([.. Enumerable.Range(1, 150).Select(number => _syncer.Movie($"k{number}", $"T{number}", tmdb: number.ToString()))]);
        await CopiesSqlAsync($"INSERT INTO availability.refresh_requests (instance_id, copy_id, revision, requested_by) SELECT instance_id, copy_id, revision, instance_id FROM availability.copies");
        string?[] first = await AskedAsync(_syncer), second = await AskedAsync(_syncer);
        Assert.Equal((100, 100), (first.Length, second.Length));
        Assert.Equal(150, first.Union(second).Count());
    }

    [Fact]
    public async Task Administrator_serwera_odswieza_tylko_swoj_serwer_i_bez_tmdb()
    {
        var other = await Syncer.CreateAsync(_api, _admin);
        await other.FullAsync(other.Movie("a-inny", "A", tmdb: "1"), other.Movie("b", "B", tmdb: "2"));
        await ImportAsync(_syncer.Movie("a", "A", tmdb: "1"));
        await EnableAsync();
        await SqlAsync("DELETE FROM catalog.tmdb_queue");
        var (owner, ownerId) = await PersonAsync(false, _syncer.InstanceId);
        var (viewer, _) = await PersonAsync();
        Guid a = await MediaAsync("a"), b = await MediaAsync("b");

        var reply = (await RefreshAsync(owner, a, b)).Body;
        Assert.Equal((JsonValueKind.Null, 0, 1), (reply.GetProperty("tmdb").ValueKind, Int(reply, "tmdbTitles"), Int(reply, "nowhere")));
        Assert.Single(Items(reply, "servers"));
        Assert.Empty(await AskedAsync(other));
        Assert.Equal([Syncer.CopyId("a")], await AskedAsync(_syncer));
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM catalog.tmdb_queue"));
        Assert.Single(Items((await owner.GetAsync($"/api/admin/refresh/{a}")).Body, "servers"));
        Assert.Empty(Items((await owner.GetAsync($"/api/admin/refresh/{b}")).Body, "servers"));

        Assert.Equal(403, (await RefreshAsync(viewer, a)).Status);
        Assert.Equal(403, (await viewer.PostAsync("/api/admin/refresh/matching?q=A", new { })).Status);
        Assert.Equal(403, (await viewer.GetAsync($"/api/admin/refresh/{a}")).Status);
        Assert.Equal(422, (await RefreshAsync(owner)).Status);
        Assert.Equal(422, (await RefreshAsync(owner, [.. Enumerable.Range(0, 501).Select(_ => Guid.NewGuid())])).Status);

        // Moderator może wszystko. Wszystkie pasujące to te same filmy, które pokazuje lista.
        var (moderator, _) = await PersonAsync(true);
        var all = (await moderator.PostAsync("/api/admin/refresh/matching?lang=pl&q=B", new { })).Body;
        Assert.Equal((1, 1), (Int(all, "titles"), Int(all, "tmdbTitles")));
        Assert.Equal([Syncer.CopyId("b")], await AskedAsync(other));
        Assert.Equal(2, Int((await moderator.PostAsync("/api/admin/refresh/matching?lang=pl", new { })).Body, "titles"));
        Assert.NotEqual(Guid.Empty, ownerId);
    }

    [Fact]
    public async Task Wersje_z_naglowkow_sa_tylko_do_wyswietlania()
    {
        async Task<(string?, string?)> SendAsync(string? jellyfin, string? plugin)
        {
            var reply = await _syncer.Plugin.SendAsync(_api, HttpMethod.Get, "/api/plugin/v1/status", change: request =>
            {
                if (jellyfin is not null) request.Headers.TryAddWithoutValidation("X-Jellyfin-Version", jellyfin);
                if (plugin is not null) request.Headers.TryAddWithoutValidation("X-Plugin-Version", plugin);
            });
            Assert.Equal(200, reply.Status);
            var row = (await _admin.GetAsync("/api/admin/instances")).Body.EnumerateArray().Single(instance => instance.GetProperty("instanceId").GetGuid() == _syncer.InstanceId);
            return (row.GetProperty("jellyfinVersion").GetString(), row.GetProperty("pluginVersion").GetString());
        }
        Assert.Equal(("12.4.0", "0.1.0"), await SendAsync(null, null));
        Assert.Equal(("12.5.1", "0.2.0-rc.1+abc"), await SendAsync("12.5.1", "0.2.0-rc.1+abc"));
        Assert.Equal(("12.5.1", "0.3.0"), await SendAsync(new string('1', 33), "0.3.0"));
        Assert.Equal(("12.5.1", "0.3.0"), await SendAsync("<b>12</b>", "0.4.0 beta"));
        Assert.Equal(("12.5.1", "0.3.0"), await SendAsync("", null));
    }
}
