using System.Text;
using System.Text.Json;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Data;
using SkiaSharp;

namespace Filmodex.Tests;

/// <summary>Ikony serwerów: stałe domyślne, kto zmienia, kto widzi i złe pliki.</summary>
public sealed partial class VodTests
{
    private static async Task<JsonElement[]> IconsAsync(Browser browser) => Items((await browser.GetAsync("/api/servers/icons")).Body, "servers");

    private static async Task<JsonElement> IconAsync(Browser browser, Guid server) => (await IconsAsync(browser)).Single(item => item.GetProperty("instanceId").GetGuid() == server);

    private static string Look(JsonElement icon) => $"{icon.GetProperty("icon").GetString()} {icon.GetProperty("color").GetString()}";

    private static string IconPath(Guid server) => $"/api/admin/instances/{server}/icon";

    private static Task<Reply> ChooseIconAsync(Browser browser, Guid server, string? icon = "owl", string? color = "teal") => browser.SendAsync(HttpMethod.Put, IconPath(server), new { icon, color });

    private static async Task<Reply> SendIconAsync(Browser browser, Guid server, byte[] file, string query = "")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(browser.Api.Address, IconPath(server) + "/file" + query)) { Content = new ByteArrayContent(file) };
        request.Headers.Add("Cookie", $"{SessionStore.CookieName}={browser.Cookie}");
        request.Headers.Add(CsrfProtection.Header, browser.Csrf);
        request.Headers.ExpectContinue = true;
        return await browser.Api.SendAsync(request);
    }

    private Task<object?> AddServerAsync(string name) => _database.RunAsync(DbRole.Availability, $"INSERT INTO availability.instances (instance_id, name) VALUES (gen_random_uuid(), '{name}') RETURNING instance_id");

    [Fact]
    public async Task Kazdy_serwer_ma_od_poczatku_inna_ikone_i_nic_jej_nie_zmienia()
    {
        var first = Look(await IconAsync(_admin, _syncer.InstanceId));
        // Równocześnie, bo dwa serwery dodane w tej samej chwili też muszą się różnić.
        await Task.WhenAll(Enumerable.Range(0, 8).Select(number => AddServerAsync($"Serwer {number}")));
        var before = (await IconsAsync(_admin)).ToDictionary(item => item.GetProperty("instanceId").GetGuid(), Look);
        Assert.Equal(first, before[_syncer.InstanceId]);
        // Dopóki starcza, różnią się i rysunkiem, i kolorem.
        Assert.Equal(9, before.Values.Select(look => look.Split(' ')[0]).Distinct().Count());
        Assert.Equal(9, before.Values.Select(look => look.Split(' ')[1]).Distinct().Count());

        // Nowa nazwa, cofnięcie, ponowne podłączenie i usunięcie innego serwera.
        await _database.RunAsync(DbRole.Availability, $"UPDATE availability.instances SET name = 'Nowa nazwa' WHERE instance_id = '{_syncer.InstanceId}'");
        var gone = before.Keys.First(id => id != _syncer.InstanceId);
        await _database.RunAsync(DbRole.Availability, $"DELETE FROM availability.instances WHERE instance_id = '{gone}'");
        Assert.Equal(0L, await _database.RunAsync(DbRole.Availability, $"SELECT count(*) FROM availability.server_icons WHERE instance_id = '{gone}'"));
        Assert.Equal(204, (await _admin.SetStatusAsync(_syncer.InstanceId, "revoked")).Status);
        Plugin.From(await Plugin.RegisterAsync(_api, await _admin.CreateCodeAsync(_syncer.InstanceId)));
        await AddServerAsync("Jeszcze jeden");
        var after = (await IconsAsync(_admin)).ToDictionary(item => item.GetProperty("instanceId").GetGuid(), Look);
        foreach (var (id, look) in before.Where(item => item.Key != gone)) Assert.Equal(look, after[id]);

        // Nawet przy wielu serwerach nie ma dwóch takich samych.
        await _database.RunAsync(DbRole.Availability, "INSERT INTO availability.instances (instance_id, name) SELECT gen_random_uuid(), 'S' || n FROM generate_series(1, 60) n");
        var all = await IconsAsync(_admin);
        Assert.Equal(all.Length, all.Select(Look).Distinct().Count());
        Assert.All(all, item => Assert.False(item.GetProperty("own").GetBoolean()));
    }

    [Fact]
    public async Task Ikony_z_migracji_dostaja_serwery_sprzed_aktualizacji()
    {
        await UpgradeAsync(39, "INSERT INTO availability.instances (instance_id, name) SELECT gen_random_uuid(), 'Stary ' || n FROM generate_series(1, 5) n");
        var icons = (await _database.RunAsync(DbRole.Availability, "SELECT count(*) || ' ' || count(DISTINCT default_icon) || ' ' || count(DISTINCT default_color) FROM availability.server_icons"));
        Assert.Equal("5 5 5", icons);
    }

    [Fact]
    public async Task Ikone_zmienia_tylko_administrator_tego_serwera_i_glowny()
    {
        var other = await Syncer.CreateAsync(_api, _admin);
        var (keeper, viewer, moderator) = (await HumanAsync("Opiekun", _syncer), await HumanAsync("Widz", _syncer), await HumanAsync("Moderator", _syncer));
        Task<Reply> RolesAsync(Human person, bool isModerator, params Guid[] instances) =>
            _admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{person.Id}/roles", new { isMainAdmin = false, isModerator, instances });
        Assert.Equal(204, (await RolesAsync(keeper, false, _syncer.InstanceId)).Status);
        Assert.Equal(204, (await RolesAsync(moderator, true)).Status);
        var theirs = Look(await IconAsync(_admin, other.InstanceId));

        // Cudzy serwer wygląda tak samo jak nieistniejący.
        var picture = TwoColors(SKEncodedImageFormat.Png);
        foreach (var id in new[] { other.InstanceId, Guid.NewGuid() })
        {
            foreach (var reply in new[] { await ChooseIconAsync(keeper.Browser, id), await SendIconAsync(keeper.Browser, id, picture), await keeper.Browser.SendAsync(HttpMethod.Delete, IconPath(id), null) })
                Assert.Equal((404, "not_found"), (reply.Status, reply.ErrorCode));
        }

        foreach (var person in new[] { viewer, moderator })
        {
            foreach (var reply in new[]
            {
                await ChooseIconAsync(person.Browser, _syncer.InstanceId), await SendIconAsync(person.Browser, _syncer.InstanceId, picture),
                await person.Browser.SendAsync(HttpMethod.Delete, IconPath(_syncer.InstanceId), null),
            }) Assert.Equal(403, reply.Status);
        }

        Assert.Equal(401, (await _api.NewBrowser().GetAsync("/api/servers/icons")).Status);
        Assert.Equal(404, (await ChooseIconAsync(_admin, Guid.NewGuid())).Status);
        Assert.Equal(theirs, Look(await IconAsync(_admin, other.InstanceId)));

        Assert.Equal(204, (await ChooseIconAsync(keeper.Browser, _syncer.InstanceId)).Status);
        Assert.Equal("owl teal", Look(await IconAsync(viewer.Browser, _syncer.InstanceId)));
        Assert.Equal(204, (await ChooseIconAsync(_admin, other.InstanceId, "fish", "red")).Status);
        Assert.Equal("fish red", Look(await IconAsync(_admin, other.InstanceId)));
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Delete, IconPath(other.InstanceId), null)).Status);
        Assert.Equal(theirs, Look(await IconAsync(_admin, other.InstanceId)));

        foreach (var bad in new[] { null, "", "Owl", "sowa\n", "a b", "../x", new string('a', 31) })
        {
            Assert.Equal("invalid_data", (await ChooseIconAsync(_admin, _syncer.InstanceId, bad)).ErrorCode);
            Assert.Equal("invalid_data", (await ChooseIconAsync(_admin, _syncer.InstanceId, color: bad)).ErrorCode);
        }

        // Dziennik mówi, kto i którego serwera, a nie co wybrał.
        var log = (await _admin.GetAsync("/api/admin/audit")).Body.GetProperty("entries").EnumerateArray().Where(entry => entry.GetProperty("action").GetString() == "server_icon_changed").ToList();
        Assert.Equal(3, log.Count);
        Assert.All(log, entry => Assert.Equal(JsonValueKind.Null, entry.GetProperty("details").ValueKind));
        Assert.Equal("Opiekun", log[^1].GetProperty("actor").GetString());
    }

    [Fact]
    public async Task Ikony_widac_tylko_serwerow_do_ktorych_ma_sie_dostep()
    {
        var hidden = await Syncer.CreateAsync(_api, _admin);
        var viewer = await HumanAsync("Widz", _syncer);
        var nobody = await HumanAsync("Bez serwera");
        Assert.Equal([_syncer.InstanceId], (await IconsAsync(viewer.Browser)).Select(item => item.GetProperty("instanceId").GetGuid()));
        Assert.Empty(await IconsAsync(nobody.Browser));
        // W całej odpowiedzi nie ma śladu po innym serwerze.
        var before = (await viewer.Browser.GetAsync("/api/servers/icons")).Body.ToString();
        Assert.DoesNotContain(hidden.InstanceId.ToString(), before);
        Assert.Equal(204, (await SendIconAsync(_admin, hidden.InstanceId, TwoColors(SKEncodedImageFormat.Png))).Status);
        await AddServerAsync("Trzeci");
        Assert.Equal(before, (await viewer.Browser.GetAsync("/api/servers/icons")).Body.ToString());

        // Zablokowany serwer znika osobie, a administrator nadal go widzi.
        Assert.Equal(204, (await _admin.SetStatusAsync(_syncer.InstanceId, "blocked")).Status);
        Assert.Empty(await IconsAsync(viewer.Browser));
        Assert.Equal(3, (await IconsAsync(_admin)).Length);
        Assert.Equal(204, (await _admin.SetStatusAsync(_syncer.InstanceId, "active")).Status);
        Assert.Single(await IconsAsync(viewer.Browser));
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Delete, $"/api/admin/instances/{_syncer.InstanceId}/users/{viewer.Id}", null)).Status);
        Assert.Empty(await IconsAsync(viewer.Browser));
    }

    [Fact]
    public async Task Kafelek_podaje_numery_tylko_moich_serwerow()
    {
        var (second, hidden) = (await Syncer.CreateAsync(_api, _admin), await Syncer.CreateAsync(_api, _admin));
        foreach (var syncer in new[] { _syncer, second, hidden }) await syncer.FullAsync(syncer.Movie("a", "Wspólny", tmdb: "603"));
        await ProcessAsync();
        var viewer = await HumanAsync("Widz", _syncer, second);
        var tile = Assert.Single(Items((await viewer.Browser.GetAsync("/api/movies")).Body, "movies"));
        var best = tile.GetProperty("best");
        Guid[] seen = [best.GetProperty("serverId").GetGuid(), .. best.GetProperty("others").EnumerateArray().Select(id => id.GetGuid())];
        Assert.Equal(new[] { _syncer.InstanceId, second.InstanceId }.Order(), seen.Order());
        Assert.Equal(2, tile.GetProperty("serverCount").GetInt32());
        Assert.DoesNotContain(hidden.InstanceId.ToString(), tile.ToString());
    }

    [Fact]
    public async Task Obrazek_serwera_jest_zapisany_od_nowa_a_zly_plik_niczego_nie_zmienia()
    {
        var server = _syncer.InstanceId;
        var photo = WithExif(TwoColors(SKEncodedImageFormat.Jpeg));
        Assert.Equal(204, (await SendIconAsync(_admin, server, photo, "?x=0.5&y=0&size=1")).Status);
        async Task<byte[]> ImageAsync() => Convert.FromBase64String((await IconAsync(_admin, server)).GetProperty("image").GetString()!.Split(',')[1]);
        var stored = await ImageAsync();
        Assert.Equal("red", ColorOf(stored));
        foreach (var trace in new[] { "GPS", "EXIF", "Exif", "XMP" }) Assert.DoesNotContain(trace, Encoding.Latin1.GetString(stored));

        var good = TwoColors(SKEncodedImageFormat.Png);
        foreach (var file in new byte[][] { Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"), Encoding.UTF8.GetBytes("tekst"), good[..(good.Length / 2)], Image(10_001, 40), Image(31, 200), Bomb(good, 9_000, 9_000), [] })
            Assert.Equal((422, "invalid_image"), await SendIconAsync(_admin, server, file) is var reply ? (reply.Status, reply.ErrorCode) : default);
        Assert.Equal("avatar_too_large", (await SendIconAsync(_admin, server, new byte[Avatars.MaxBytes + 1])).ErrorCode);
        foreach (var query in new[] { "?size=0", "?size=1.1", "?x=-0.1", "?y=2" }) Assert.Equal("invalid_data", (await SendIconAsync(_admin, server, good, query)).ErrorCode);
        Assert.Equal(stored, await ImageAsync());

        // Wybór z listy kasuje obrazek także z bazy.
        Assert.Equal(204, (await ChooseIconAsync(_admin, server)).Status);
        Assert.Equal(0L, await _database.RunAsync(DbRole.Availability, "SELECT count(*) FROM availability.server_icons WHERE image IS NOT NULL"));
    }
}
