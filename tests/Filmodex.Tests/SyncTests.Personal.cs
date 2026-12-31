using System.Diagnostics;
using System.Text.Json;
using Filmodex.Data;
using Microsoft.Extensions.DependencyInjection;

namespace Filmodex.Tests;

/// <summary>Łączenie kont, historia, ulubione i oceny.</summary>
public partial class SyncTests
{
    private static Task<Reply> GetAsync(TestApi api, Syncer syncer, string path) => syncer.Plugin.SendAsync(api, HttpMethod.Get, "/api/plugin/v1" + path);

    internal static object Seen(string copy, string? at = null, string kind = "played") => new { copyId = Syncer.CopyId(copy), watched = true, watchedAt = at, dateKind = kind };
    private static object Unseen(string copy) => new { copyId = Syncer.CopyId(copy), watched = false };
    private static object Started(string copy, int percent, string? at = null) => new { copyId = Syncer.CopyId(copy), progressPercent = percent, progressAt = at };
    private static string Ago(double hours) => DateTime.UtcNow.AddHours(-hours).ToString("O");

    /// <summary>Plugin wydaje kod, a osoba wpisuje go w portalu.</summary>
    internal static async Task<Guid> LinkAsync(Browser browser, Syncer syncer)
    {
        var made = await syncer.SendAsync(Syncer.Post, "/links/codes", new { });
        Assert.Equal(201, made.Status);
        var reply = await browser.PostAsync("/api/account/links", new { code = made.Body.GetProperty("code").GetString() });
        Assert.True(reply.Status == 204, $"{reply.Status} {reply.Body}");
        return made.Body.GetProperty("linkId").GetGuid();
    }

    /// <summary>Wysyła historię i zwraca „przyjęte/nieaktualne/nieznane”.</summary>
    internal static async Task<string> TellAsync(Syncer syncer, Guid link, long revision, params object[] items)
    {
        var reply = await syncer.SendAsync(Syncer.Post, $"/links/{link}/history", new { revision, items });
        return reply.Status != 200 ? $"{reply.Status} {reply.ErrorCode}"
            : $"{reply.Body.GetProperty("applied")}/{reply.Body.GetProperty("outdated")}/{reply.Body.GetProperty("unknownCopyIds").GetArrayLength()}";
    }

    private static async Task<JsonElement> MineAsync(Browser browser, Guid? media)
    {
        var reply = await browser.GetAsync($"/api/movies/{media}/mine");
        Assert.Equal(200, reply.Status);
        return reply.Body;
    }

    /// <summary>„portal serwery postęp”, np. „tak 1 40” albo „nie 0 -”.</summary>
    private static async Task<string> SeenAsync(Browser browser, Guid? media, string part = "")
    {
        var found = (await MineAsync(browser, media)).GetProperty("parts").EnumerateArray().Where(item => item.GetProperty("part").GetString() == part).ToList();
        return found.Count == 0 ? "nic" : $"{(found[0].GetProperty("watched").GetBoolean() ? "tak" : "nie")} {found[0].GetProperty("servers").GetArrayLength()} {(found[0].GetProperty("percent") is { ValueKind: JsonValueKind.Number } percent ? percent : "-")}";
    }

    private static async Task MarkAsync(Browser browser, Guid? media, bool watched, params string[] parts) =>
        Assert.Equal(204, (await browser.SendAsync(Syncer.Put, "/api/history", new { mediaId = media, watched, parts = parts.Length == 0 ? null : parts })).Status);

    private static async Task<string> PeopleAsync(Browser browser, Guid? media)
    {
        var people = (await MineAsync(browser, media)).GetProperty("people");
        return $"{people.GetProperty("count")} {string.Join(',', people.GetProperty("names").EnumerateArray())}".TrimEnd();
    }

    private async Task NameAsync(Guid userId, string name) => await database.RunAsync(DbRole.Identity, $"UPDATE identity.users SET display_name = '{name}' WHERE user_id = '{userId}'");

    [Fact]
    public async Task Kod_laczy_konto_raz_i_tylko_osobe_z_tego_serwera()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        await syncer.FullAsync(syncer.Movie("a", "A", Imdb()));
        await DrainAsync();
        var (browser, userId) = await ViewerAsync(api, syncer);
        await NameAsync(userId, "Ania");
        var (stranger, _) = await ViewerAsync(api);

        // Po zakończonym imporcie pola są, także gdy lista jest pusta.
        var status = (await syncer.Plugin.StatusAsync(api)).Body;
        Assert.Equal("complete", status.GetProperty("initialization").GetString());
        Assert.Equal((0, 0), (status.GetProperty("history").GetProperty("links").GetArrayLength(), status.GetProperty("favorites").GetProperty("links").GetArrayLength()));

        var made = (await syncer.SendAsync(Syncer.Post, "/links/codes", new { })).Body;
        var (link, code) = (made.GetProperty("linkId").GetGuid(), made.GetProperty("code").GetString()!);
        Assert.Matches("^[2-9A-HJKMNP-Z]{5}-[2-9A-HJKMNP-Z]{5}$", code);
        async Task<string> StateAsync(Syncer server) => (await GetAsync(api, server, $"/links/{link}")) is { Status: 200 } reply
            ? $"{reply.Body.GetProperty("state").GetString()} {reply.Body.GetProperty("accountName").GetString()}".Trim() : "404";
        Assert.Equal("waiting", await StateAsync(syncer));
        Assert.Equal("404 unknown_link", await TellAsync(syncer, link, 1, Seen("a")));

        // Serwer bez powiązania jest na liście jako niepołączony.
        var before = (await browser.GetAsync("/api/account/links")).Body.GetProperty("servers").EnumerateArray().Single();
        Assert.Equal((JsonValueKind.Null, 0), (before.GetProperty("link").ValueKind, before.GetProperty("past").GetArrayLength()));

        // Obca osoba dostaje to samo, co przy zmyślonym kodzie.
        Assert.Equal("invalid_link_code", (await stranger.PostAsync("/api/account/links/check", new { code })).ErrorCode);
        Assert.Equal("invalid_link_code", (await stranger.PostAsync("/api/account/links", new { code })).ErrorCode);
        Assert.Equal("invalid_link_code", (await browser.PostAsync("/api/account/links", new { code = "22222-22222" })).ErrorCode);

        // Małe litery i bez myślnika. Sprawdzenie pokazuje nazwę serwera i jeszcze nie łączy.
        var typed = " " + code.ToLowerInvariant().Replace("-", "");
        Assert.Equal("Serwer domowy", (await browser.PostAsync("/api/account/links/check", new { code = typed })).Body.GetProperty("name").GetString());
        Assert.Equal("waiting", await StateAsync(syncer));
        Assert.Equal(204, (await browser.PostAsync("/api/account/links", new { code = typed })).Status);
        Assert.Equal("active Ania", await StateAsync(syncer));
        Assert.Equal("invalid_link_code", (await browser.PostAsync("/api/account/links", new { code })).ErrorCode);
        Assert.Equal(link, (await syncer.Plugin.StatusAsync(api)).Body.GetProperty("history").GetProperty("links")[0].GetProperty("linkId").GetGuid());

        // Drugi raz na tym samym serwerze się nie da, a numeru powiązania nie zna żaden inny serwer.
        var second = (await syncer.SendAsync(Syncer.Post, "/links/codes", new { })).Body.GetProperty("code").GetString();
        Assert.Equal("already_linked", (await browser.PostAsync("/api/account/links", new { code = second })).ErrorCode);
        var other = await Syncer.CreateAsync(api, admin);
        Assert.Equal("404", await StateAsync(other));
        Assert.Equal("404 unknown_link", await TellAsync(other, link, 1, Seen("a")));
        await other.Plugin.SendAsync(api, HttpMethod.Delete, $"/api/plugin/v1/links/{link}");
        Assert.Equal("active Ania", await StateAsync(syncer));

        // Rozłączenie przez plugin można powtórzyć.
        for (var time = 0; time < 2; time++) Assert.Equal(204, (await syncer.Plugin.SendAsync(api, HttpMethod.Delete, $"/api/plugin/v1/links/{link}")).Status);
        Assert.Equal("ended", await StateAsync(syncer));
        Assert.Equal("410 link_ended", await TellAsync(syncer, link, 1, Seen("a")));
        var journal = await database.RunAsync(DbRole.Identity, $"SELECT string_agg(action || coalesce(details::text, ''), ',' ORDER BY created_at) FROM identity.audit WHERE subject_id = '{userId}' AND action LIKE 'account%'");
        Assert.Equal("account_linked,account_unlinked", journal);
    }

    [Fact]
    public async Task Kodow_nie_da_sie_zgadywac_ani_mnozyc()
    {
        var (api, _, syncer) = await StartAsync();
        using var _ = api;
        var (browser, _) = await ViewerAsync(api, syncer);
        List<string> codes = [];
        // Równocześnie, bo limit liczony osobno w każdym żądaniu dałby się ominąć.
        foreach (var reply in await Task.WhenAll(Enumerable.Range(0, 14).Select(_ => syncer.SendAsync(Syncer.Post, "/links/codes", new { }))))
            if (reply.Status == 201) codes.Add(reply.Body.GetProperty("code").GetString()!);
            else Assert.Equal((429, "too_many_codes"), (reply.Status, reply.ErrorCode));
        Assert.Equal(10, codes.Distinct().Count());
        var stored = (string)(await database.RunAsync(DbRole.UserData, "SELECT string_agg(l::text, ' ') FROM user_data.links l"))!;
        Assert.DoesNotContain(codes, code => stored.Contains(code) || stored.Contains(code.Replace("-", "")));

        // Udane sprawdzenia nie zużywają prób. Po pięciu błędach nie działa nawet dobry kod.
        for (var time = 0; time < 8; time++) Assert.Equal(200, (await browser.PostAsync("/api/account/links/check", new { code = codes[0] })).Status);
        var wrong = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => browser.PostAsync("/api/account/links", new { code = "AAAAA-AAAAA" })));
        Assert.Equal(5, wrong.Count(reply => reply.Status == 422));
        Assert.Equal(429, (await browser.PostAsync("/api/account/links", new { code = codes[0] })).Status);

        // Wygasły kod nie działa i zwalnia miejsce.
        await database.RunAsync(DbRole.UserData, $"UPDATE user_data.links SET expires_at = now() WHERE instance_id = '{syncer.InstanceId}'");
        var (next, _) = await ViewerAsync(api, syncer);
        Assert.Equal("invalid_link_code", (await next.PostAsync("/api/account/links", new { code = codes[1] })).ErrorCode);
        Assert.Equal(201, (await syncer.SendAsync(Syncer.Post, "/links/codes", new { })).Status);
    }

    [Fact]
    public async Task Administrator_jellyfina_laczy_konto_a_osoba_moze_to_cofnac()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        await syncer.FullAsync(syncer.Movie("wspolny", "Wspólny", Imdb()), syncer.Movie("tylko", "Tylko tutaj", Imdb()), syncer.Movie("reczny", "Ręczny", Imdb()));
        await DrainAsync();
        var (browser, userId) = await ViewerAsync(api, syncer);
        await NameAsync(userId, "Bartek");
        await ViewerAsync(api);
        var accounts = (await GetAsync(api, syncer, "/accounts")).Body.GetProperty("accounts");
        Assert.Equal((1, "Bartek", false), (accounts.GetArrayLength(), accounts[0].GetProperty("name").GetString(), accounts[0].GetProperty("linked").GetBoolean()));
        Assert.DoesNotContain("@", accounts.ToString());
        Assert.DoesNotContain(userId.ToString(), accounts.ToString());
        var accountRef = accounts[0].GetProperty("accountRef").GetGuid();

        // Ta sama osoba ma na innym serwerze inny numer, a numer z jednego nie działa na drugim.
        var other = await Syncer.CreateAsync(api, admin);
        Assert.Equal("unknown_account", (await other.SendAsync(Syncer.Put, $"/links/{Guid.NewGuid()}", new { accountRef })).ErrorCode);
        var link = Guid.NewGuid();
        for (var time = 0; time < 2; time++) Assert.Equal(200, (await syncer.SendAsync(Syncer.Put, $"/links/{link}", new { accountRef })).Status);
        Assert.Equal("already_linked", (await syncer.SendAsync(Syncer.Put, $"/links/{Guid.NewGuid()}", new { accountRef })).ErrorCode);
        Assert.Equal("invalid_data", (await syncer.SendAsync(Syncer.Put, $"/links/{link}", new { })).ErrorCode);

        var (common, only, manual) = (await MediaAsync(syncer, "wspolny"), await MediaAsync(syncer, "tylko"), await MediaAsync(syncer, "reczny"));
        await MarkAsync(browser, manual, true);
        // Wspólny film potwierdza też drugi serwer.
        await database.RunAsync(DbRole.Availability, $"INSERT INTO availability.user_assignments (user_id, instance_id, granted_by) VALUES ('{userId}', '{other.InstanceId}', '{userId}')");
        await other.FullAsync(other.Movie("inny plik", "Wspólny", (string?)await database.RunAsync(DbRole.Catalog, $"SELECT value FROM catalog.external_ids WHERE media_id = '{common}'")));
        await DrainAsync();
        Assert.Equal("1/0/0", await TellAsync(other, await LinkAsync(browser, other), 1, Seen("inny plik", Ago(30))));
        Assert.Equal("3/0/0", await TellAsync(syncer, link, 1, Seen("wspolny", Ago(5)), Seen("tylko", Ago(4)), Seen("reczny", Ago(3))));

        async Task<JsonElement> ServerAsync() => (await browser.GetAsync("/api/account/links")).Body.GetProperty("servers").EnumerateArray().Single(server => server.GetProperty("instanceId").GetGuid() == syncer.InstanceId);
        Assert.Equal((true, true), ((await ServerAsync()).GetProperty("link").GetProperty("byServer").GetBoolean(), (await ServerAsync()).GetProperty("link").GetProperty("notice").GetBoolean()));
        Assert.Equal(204, (await browser.PostAsync($"/api/account/links/{link}/notice", new { })).Status);
        Assert.False((await ServerAsync()).GetProperty("link").GetProperty("notice").GetBoolean());

        // Zniknie tylko to, czego nie potwierdza nic innego. Obca osoba nie może ani zapytać, ani skasować.
        var (stranger, _) = await ViewerAsync(api, syncer);
        Assert.Equal(404, (await stranger.GetAsync($"/api/account/links/{link}/titles")).Status);
        Assert.Equal(404, (await stranger.SendAsync(HttpMethod.Delete, $"/api/account/links/{link}/history", null)).Status);
        await stranger.SendAsync(HttpMethod.Delete, $"/api/account/links/{link}", null);
        Assert.Equal(1, (await browser.GetAsync($"/api/account/links/{link}/titles")).Body.GetProperty("titles").GetInt32());
        Assert.Equal("tak 1 -", await SeenAsync(browser, only));
        Assert.Equal(204, (await browser.SendAsync(HttpMethod.Delete, $"/api/account/links/{link}/history", null)).Status);
        Assert.Equal(("nic", "tak 1 -", "tak 0 -"), (await SeenAsync(browser, only), await SeenAsync(browser, common), await SeenAsync(browser, manual)));
        Assert.Equal("410 link_ended", await TellAsync(syncer, link, 2, Seen("tylko")));
        Assert.Equal("link_ended", (await syncer.SendAsync(Syncer.Put, $"/links/{link}", new { accountRef })).ErrorCode);
    }

    [Fact]
    public async Task Liczba_tytulow_obejmuje_film_odznaczony_i_obejrzany_ponownie()
    {
        var (api, _, syncer) = await StartAsync();
        using var _ = api;
        await syncer.FullAsync(syncer.Movie("raz", "Raz", Imdb()), syncer.Movie("znow", "Znowu", Imdb()), syncer.Movie("nie", "Odznaczony", Imdb()));
        await DrainAsync();
        var (browser, _) = await ViewerAsync(api, syncer);
        var (once, again, never) = (await MediaAsync(syncer, "raz"), await MediaAsync(syncer, "znow"), await MediaAsync(syncer, "nie"));
        var link = await LinkAsync(browser, syncer);
        Assert.Equal("3/0/0", await TellAsync(syncer, link, 1, Seen("raz", Ago(9)), Seen("znow", Ago(8)), Seen("nie", Ago(7))));
        await MarkAsync(browser, again, false);
        await MarkAsync(browser, never, false);
        Assert.Equal("1/0/0", await TellAsync(syncer, link, 2, Seen("znow", DateTime.UtcNow.AddSeconds(1).ToString("O"))));
        Assert.Equal(("tak 1 -", "tak 1 -"), (await SeenAsync(browser, once), await SeenAsync(browser, again)));

        // Odznaczony i nieobejrzany ponownie już zniknął, więc się nie liczy.
        Assert.Equal(2, (await browser.GetAsync($"/api/account/links/{link}/titles")).Body.GetProperty("titles").GetInt32());
        Assert.Equal(204, (await browser.SendAsync(HttpMethod.Delete, $"/api/account/links/{link}/history", null)).Status);
        Assert.DoesNotContain("tak", await SeenAsync(browser, once) + await SeenAsync(browser, again) + await SeenAsync(browser, never));
    }

    [Fact]
    public async Task Historia_ma_dwa_poziomy_i_nie_wraca_po_nie_ogladalem()
    {
        var (api, _, syncer) = await StartAsync();
        using var _ = api;
        await syncer.FullAsync(syncer.Movie("f", "Film", Imdb()), syncer.Movie("g", "Drugi", Imdb()));
        await DrainAsync();
        var (browser, _) = await ViewerAsync(api, syncer);
        var (film, second) = (await MediaAsync(syncer, "f"), await MediaAsync(syncer, "g"));
        var link = await LinkAsync(browser, syncer);

        Assert.Equal("1/0/1", await TellAsync(syncer, link, 1, Started("f", 40, Ago(50)), Seen("nieznana")));
        Assert.Equal("nie 0 40", await SeenAsync(browser, film));
        // Nieznana data albo z przyszłości nie odrzuca pozycji.
        var viewed = Ago(48);
        Assert.Equal("1/0/0", await TellAsync(syncer, link, 2, Seen("g", DateTime.UtcNow.AddHours(1).ToString("O"))));
        Assert.Equal(JsonValueKind.Null, (await MineAsync(browser, second)).GetProperty("history").GetProperty("playedAt").ValueKind);
        Assert.Equal("1/0/0", await TellAsync(syncer, link, 3, Seen("f", viewed)));
        Assert.Equal("tak 1 -", await SeenAsync(browser, film));

        // Ponowienie i starsza rewizja niczego nie zmieniają.
        Assert.Equal("0/1/0", await TellAsync(syncer, link, 3, Unseen("f")));
        Assert.Equal("0/1/0", await TellAsync(syncer, link, 2, Unseen("f")));
        Assert.Equal(3, (await syncer.Plugin.StatusAsync(api)).Body.GetProperty("history").GetProperty("links")[0].GetProperty("lastRevision").GetInt64());

        // Odznaczenie w Jellyfinie zdejmuje poziom serwera, a w portalu tytuł zostaje obejrzany.
        Assert.Equal("1/0/0", await TellAsync(syncer, link, 4, Unseen("f")));
        Assert.Equal("tak 0 -", await SeenAsync(browser, film));
        Assert.Equal("1/0/0", await TellAsync(syncer, link, 5, Seen("f", viewed, "unknown")));

        // „Nie oglądałem” przebija ten sam stan przysłany jeszcze raz, także z wyższą rewizją i bez daty.
        await MarkAsync(browser, film, false);
        Assert.Equal("nie 1 -", await SeenAsync(browser, film));
        Assert.Equal("1/0/0", await TellAsync(syncer, link, 6, Seen("f", viewed)));
        Assert.Equal("1/0/0", await TellAsync(syncer, link, 7, Seen("f", null, "unknown")));
        Assert.Equal("nie 1 -", await SeenAsync(browser, film));
        // Nowe obejrzenie działa.
        Assert.Equal("1/0/0", await TellAsync(syncer, link, 8, Seen("f", DateTime.UtcNow.ToString("O"))));
        Assert.Equal("tak 1 -", await SeenAsync(browser, film));

        // Tak samo ręczne oznaczenie w Jellyfinie po odznaczeniu, nawet ze starą datą.
        await MarkAsync(browser, film, false);
        await TellAsync(syncer, link, 9, Unseen("f"));
        Assert.Equal("nic", await SeenAsync(browser, film));
        await TellAsync(syncer, link, 10, Seen("f", viewed, "marked"));
        Assert.Equal("tak 1 -", await SeenAsync(browser, film));

        // Ręczne „obejrzane” w portalu działa bez serwera i nie zmienia jego stanu.
        await MarkAsync(browser, second, false);
        await MarkAsync(browser, second, true);
        Assert.Equal("tak 1 -", await SeenAsync(browser, second));
        Assert.Equal(404, (await browser.SendAsync(Syncer.Put, "/api/history", new { mediaId = Guid.NewGuid(), watched = true })).Status);
    }

    [Fact]
    public async Task Serwer_cofniety_do_starej_kopii_i_ponowne_polaczenie()
    {
        var (api, _, syncer) = await StartAsync();
        using var _ = api;
        await syncer.FullAsync(syncer.Movie("stary", "Stary", Imdb()), syncer.Movie("nowy", "Nowy", Imdb()));
        await DrainAsync();
        var (browser, _) = await ViewerAsync(api, syncer);
        var (old, fresh) = (await MediaAsync(syncer, "stary"), await MediaAsync(syncer, "nowy"));
        var link = await LinkAsync(browser, syncer);
        await TellAsync(syncer, link, 40, Seen("stary", Ago(100)));
        await TellAsync(syncer, link, 41, Seen("nowy", Ago(10)), Started("stary", 20, Ago(9)));

        // Plugin z przywróconej kopii liczy od 12. Status podaje 41, więc zaczyna wyżej i wysyła całość.
        Assert.Equal("0/1/0", await TellAsync(syncer, link, 12, Seen("stary", Ago(100))));
        Assert.Equal("1/0/0", await TellAsync(syncer, link, 42, Seen("stary", Ago(100))));
        Assert.Equal(("tak 1 -", "tak 1 -"), (await SeenAsync(browser, old), await SeenAsync(browser, fresh)));

        // Zwykłe rozłączenie zostawia historię, a nowe powiązanie liczy od nowa i zastępuje stan serwera.
        Assert.Equal(204, (await browser.SendAsync(HttpMethod.Delete, $"/api/account/links/{link}", null)).Status);
        Assert.Equal(0, (await syncer.Plugin.StatusAsync(api)).Body.GetProperty("history").GetProperty("links").GetArrayLength());
        Assert.Equal("tak 1 -", await SeenAsync(browser, fresh));
        var again = await LinkAsync(browser, syncer);
        Assert.Equal("tak 0 -", await SeenAsync(browser, fresh));
        Assert.Equal("1/0/0", await TellAsync(syncer, again, 1, Seen("stary", Ago(100), "unknown")));
        Assert.Equal(("tak 1 -", "tak 0 -"), (await SeenAsync(browser, old), await SeenAsync(browser, fresh)));
        // Data z odtwarzania zostaje, choć nowe powiązanie już jej nie zna.
        Assert.Equal(JsonValueKind.String, (await MineAsync(browser, old)).GetProperty("history").GetProperty("playedAt").ValueKind);

        // Po usunięciu całej historii ten sam stan nie wraca, a nowe obejrzenie tak.
        Assert.Equal(204, (await browser.SendAsync(HttpMethod.Delete, "/api/history", null)).Status);
        Assert.Equal(0, (await browser.GetAsync("/api/history")).Body.GetProperty("total").GetInt32());
        Assert.Equal("2/0/0", await TellAsync(syncer, again, 5, Seen("stary", Ago(100)), Started("nowy", 30, Ago(50))));
        Assert.Equal(("nic", "nic"), (await SeenAsync(browser, old), await SeenAsync(browser, fresh)));
        Assert.Equal(0L, await database.RunAsync(DbRole.UserData, $"SELECT count(*) FROM user_data.watch_states WHERE link_id = '{again}'"));
        await TellAsync(syncer, again, 6, Seen("nowy", DateTime.UtcNow.ToString("O")));
        Assert.Equal("tak 1 -", await SeenAsync(browser, fresh));
    }

    [Fact]
    public async Task Odebranie_dostepu_i_cofniecie_serwera_koncza_powiazanie_a_obejrzane_zostaje()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        await syncer.FullAsync(syncer.Movie("f", "Film", Imdb()));
        await DrainAsync();
        var (browser, userId) = await ViewerAsync(api, syncer);
        var film = await MediaAsync(syncer, "f");
        var link = await LinkAsync(browser, syncer);
        await TellAsync(syncer, link, 1, Seen("f", Ago(1)));
        await syncer.SendAsync(Syncer.Post, $"/links/{link}/favorites", new { revision = 1, items = new[] { new { copyId = Syncer.CopyId("f"), favorite = true } } });

        // W połowie wysyłania.
        var sending = Task.WhenAll(Enumerable.Range(2, 10).Select(revision => TellAsync(syncer, link, revision, Seen("f", Ago(1)))));
        Assert.Equal(204, (await admin.SendAsync(HttpMethod.Delete, $"/api/admin/instances/{syncer.InstanceId}/users/{userId}", null)).Status);
        Assert.All(await sending, result => Assert.Contains(result, new[] { "1/0/0", "0/1/0", "410 link_ended" }));
        Assert.Equal("410 link_ended", await TellAsync(syncer, link, 50, Seen("f")));
        Assert.Equal("ended", (await GetAsync(api, syncer, $"/links/{link}")).Body.GetProperty("state").GetString());
        // Tytuł zostaje obejrzany, ale strona nie mówi już nic o tym serwerze.
        Assert.Equal("tak 0 -", await SeenAsync(browser, film));
        Assert.Equal(0L, await database.RunAsync(DbRole.UserData, $"SELECT count(*) FROM user_data.favorite_states WHERE link_id = '{link}'"));
        var server = (await browser.GetAsync("/api/account/links")).Body.GetProperty("servers")[0];
        Assert.Equal((JsonValueKind.Null, 1), (server.GetProperty("name").ValueKind, server.GetProperty("past").GetArrayLength()));

        // Blokada tylko wstrzymuje, a cofnięcie serwera kończy.
        var (next, _) = await ViewerAsync(api, syncer);
        var kept = await LinkAsync(next, syncer);
        await admin.SetStatusAsync(syncer.InstanceId, "blocked");
        var status = (await syncer.Plugin.StatusAsync(api)).Body;
        Assert.False(status.TryGetProperty("history", out var _) || status.TryGetProperty("favorites", out var _));
        Assert.Equal("403 instance_blocked", await TellAsync(syncer, kept, 1, Seen("f")));
        await admin.SetStatusAsync(syncer.InstanceId, "active");
        Assert.Equal("1/0/0", await TellAsync(syncer, kept, 1, Seen("f")));
        await admin.SetStatusAsync(syncer.InstanceId, "revoked");
        Assert.Equal("tak 0 -", await SeenAsync(next, film));
        Assert.Equal(1L, await database.RunAsync(DbRole.UserData, $"SELECT count(*) FROM user_data.links WHERE link_id = '{kept}' AND ended_at IS NOT NULL"));
    }

    [Fact]
    public async Task Moderacja_zmiana_pliku_i_usuniecie_kopii_nie_gubia_historii()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        await syncer.FullAsync(syncer.Movie("bez id", "Bez numeru"), syncer.Movie("zly", "Zły", Imdb()), syncer.Movie("dobry", "Dobry", Imdb()),
            Series(syncer, "s", "Serial", Imdb()), Episode(syncer, "s1", "s", 1, 1));
        await DrainAsync();
        var (browser, _) = await ViewerAsync(api, syncer);
        var link = await LinkAsync(browser, syncer);
        // Kopia czeka w moderacji, a stan już jest.
        Assert.Equal("4/0/0", await TellAsync(syncer, link, 1, Seen("bez id", Ago(1)), Seen("zly", Ago(2)), Seen("dobry", Ago(2)), Seen("s1", Ago(3))));
        Assert.Equal(3, (await browser.GetAsync("/api/history")).Body.GetProperty("total").GetInt32());
        var media = await DecideAsync(admin, syncer, Key(await GroupAsync(admin, syncer, "Bez numeru")), "create", new { title = "Bez numeru", language = "pl" });
        Assert.Equal("tak 1 -", await SeenAsync(browser, media));

        // Odcinek okazał się innym odcinkiem: historia idzie za plikiem.
        var series = await MediaAsync(syncer, "s");
        Assert.Equal("tak 1 -", await SeenAsync(browser, series, "1x1"));
        await syncer.ChangesAsync(syncer.NextRevision(), [Episode(syncer, "s1", "s", 2, 5)]);
        await DrainAsync();
        Assert.Equal(("nic", "tak 1 -"), (await SeenAsync(browser, series, "1x1"), await SeenAsync(browser, series, "2x5")));

        // Plik znika razem ze śladem, a „obejrzane” zostaje. Po powrocie pliku nic się nie dubluje.
        var good = await MediaAsync(syncer, "dobry");
        var id = await database.RunAsync(DbRole.Catalog, $"SELECT value FROM catalog.external_ids WHERE media_id = '{good}'") as string;
        await syncer.ChangesAsync(syncer.NextRevision(), [], "dobry");
        await DrainAsync();
        Assert.Equal("0/0/1", await TellAsync(syncer, link, 2, Seen("dobry")));
        await database.RunAsync(DbRole.Availability, $"DELETE FROM availability.copies WHERE copy_id = '{Syncer.CopyId("dobry")}'");
        Assert.Equal("tak 1 -", await SeenAsync(browser, good));
        await syncer.ChangesAsync(syncer.NextRevision(), [syncer.Movie("dobry", "Dobry", id)]);
        await DrainAsync();
        Assert.Equal("1/0/0", await TellAsync(syncer, link, 3, Seen("dobry", Ago(2))));
        Assert.Equal(1L, await database.RunAsync(DbRole.UserData, $"SELECT count(*) FROM user_data.watched WHERE media_id = '{good}'"));
    }

    [Fact]
    public async Task Serial_liczy_odcinki_z_plikow_a_plik_z_kilkoma_oznacza_kazdy()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        object Range(string copy, int from, int to) => new
        {
            copyId = Syncer.CopyId(copy), libraryId = syncer.Library, type = "episode", seriesCopyId = Syncer.CopyId("s"), seasonNumber = 1, episodeNumber = from, episodeNumberEnd = to,
            providerIds = new { }, technical = new { width = 1920, height = 1080 },
        };
        await syncer.FullAsync(Series(syncer, "s", "Serial liczony", Imdb()), Range("s1-2", 1, 2), Episode(syncer, "s3", "s", 1, 3), Episode(syncer, "s4", "s", 2, 1), Episode(syncer, "spec", "s", 0, 1));
        await DrainAsync();
        var (browser, userId) = await ViewerAsync(api, syncer);
        await NameAsync(userId, "Celina");
        var series = await MediaAsync(syncer, "s");
        var link = await LinkAsync(browser, syncer);
        async Task<string> CountAsync()
        {
            var state = (await MineAsync(browser, series)).GetProperty("history");
            return $"{state.GetProperty("episodes")}/{state.GetProperty("total")} {state.GetProperty("watched")} {state.GetProperty("inProgress")} {state.GetProperty("listed")}";
        }

        await TellAsync(syncer, link, 1, Seen("s1-2", Ago(5)));
        Assert.Equal(("tak 1 -", "tak 1 -"), (await SeenAsync(browser, series, "1x1"), await SeenAsync(browser, series, "1x2")));
        Assert.Equal("2/4 False True False", await CountAsync());
        Assert.Equal("0", await PeopleAsync(browser, series));

        // Sezon i cały serial oznacza się w portalu. Odcinek specjalny nie jest potrzebny.
        await MarkAsync(browser, series, true, "1x3");
        Assert.Equal("3/4 False True False", await CountAsync());
        await MarkAsync(browser, series, true);
        Assert.Equal("4/4 True False False", await CountAsync());
        Assert.Equal("nic", await SeenAsync(browser, series, "0x1"));
        Assert.Equal("1", await PeopleAsync(browser, series));
        await browser.SendAsync(Syncer.Put, "/api/history/visibility", new { visibility = "everyone" });
        Assert.Equal("1 Celina", await PeopleAsync(browser, series));

        // Odcinka, którego na stronie nie ma, nie da się oznaczyć.
        Assert.Equal(404, (await browser.SendAsync(Syncer.Put, "/api/history", new { mediaId = series, watched = true, parts = new[] { "7x7" } })).Status);

        // Nowy odcinek sprawia, że serial znów jest w trakcie.
        await syncer.ChangesAsync(syncer.NextRevision(), [Episode(syncer, "s5", "s", 2, 2)]);
        await DrainAsync();
        Assert.Equal("4/5 False True False", await CountAsync());
        // Bez dostępu nie podajemy liczby odcinków, bo zdradziłaby, co jest na serwerze.
        await admin.SendAsync(HttpMethod.Delete, $"/api/admin/instances/{syncer.InstanceId}/users/{userId}", null);
        Assert.Equal("4/ False True False", await CountAsync());
        await MarkAsync(browser, series, false);
        Assert.Equal(0, (await browser.GetAsync("/api/history")).Body.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Cudza_historia_to_tylko_liczba_i_nazwy_za_zgoda_takze_dla_administratora()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        var tag = Word();
        await syncer.FullAsync(syncer.Movie("f", $"{tag} Film", Imdb()), syncer.Movie("ukryty", $"{tag} Ukryty", Imdb()));
        await DrainAsync();
        var (first, firstId) = await ViewerAsync(api, syncer);
        var (second, secondId) = await ViewerAsync(api, syncer);
        var (outside, _) = await ViewerAsync(api);
        await NameAsync(firstId, "Daria");
        await NameAsync(secondId, "Edek");
        var film = await MediaAsync(syncer, "f");
        await TellAsync(syncer, await LinkAsync(first, syncer), 1, Seen("f", Ago(3)));
        await MarkAsync(second, film, true);

        foreach (var viewer in new[] { admin, first, outside }) Assert.Equal("2", await PeopleAsync(viewer, film));
        // Zgoda działa od razu i wstecz, i tak samo można ją cofnąć.
        Assert.Equal("me", (await second.GetAsync("/api/history/visibility")).Body.GetProperty("visibility").GetString());
        await second.SendAsync(Syncer.Put, "/api/history/visibility", new { visibility = "everyone" });
        Assert.Equal(("2 Edek", "2 Edek"), (await PeopleAsync(admin, film), await PeopleAsync(outside, film)));
        Assert.Equal(422, (await second.SendAsync(Syncer.Put, "/api/history/visibility", new { visibility = "nobody" })).Status);
        await second.SendAsync(Syncer.Put, "/api/history/visibility", new { visibility = "me" });
        Assert.Equal("2", await PeopleAsync(admin, film));

        // Osoba bez serwera nie dowiaduje się, że ktoś oglądał coś ukrytego, a cudzy stan nie trafia na jej kafelki.
        var hidden = await MediaAsync(syncer, "ukryty");
        await MarkAsync(second, hidden, true);
        await database.RunAsync(DbRole.Catalog, $"UPDATE catalog.media SET hidden_at = now() WHERE media_id = '{hidden}'");
        Assert.Equal(404, (await outside.GetAsync($"/api/movies/{hidden}/mine")).Status);
        var tile = (await admin.GetAsync($"/api/movies?q={tag}")).Body.GetProperty("movies")[0];
        Assert.Equal(JsonValueKind.Null, tile.GetProperty("seen").ValueKind);
        // W dzienniku jest samo połączenie, bez tytułu.
        var journal = (string)(await database.RunAsync(DbRole.Identity, "SELECT string_agg(a::text, ' ') FROM identity.audit a"))!;
        Assert.DoesNotContain(film.ToString()!, journal);
        Assert.DoesNotContain(tag, journal);
    }

    [Fact]
    public async Task Filtry_historii_ulubionych_i_ocen_oraz_moja_historia()
    {
        var (api, _, syncer) = await StartAsync();
        using var _ = api;
        var tag = Word();
        await syncer.FullAsync([.. new[] { "Alfa", "Beta", "Gamma", "Delta" }.Select(name => syncer.Movie(name, $"{tag} {name}", Imdb()))]);
        await DrainAsync();
        var (browser, _) = await ViewerAsync(api, syncer);
        var (other, _) = await ViewerAsync(api);
        var link = await LinkAsync(browser, syncer);
        await TellAsync(syncer, link, 1, Seen("Alfa", Ago(30)), Started("Beta", 55, Ago(2)), Seen("Gamma", null, "unknown"));
        await syncer.SendAsync(Syncer.Post, $"/links/{link}/favorites", new { revision = 1, items = new[] { new { copyId = Syncer.CopyId("Delta"), favorite = true } } });
        async Task<string> FindAsync(string query, Browser? who = null) => string.Join(',', (await TitlesAsync(who ?? browser, $"q={tag}&{query}")).Select(title => title.Split(' ')[^1]).Order());

        Assert.Equal(("Alfa,Gamma", "Beta,Delta", "Beta", "Delta"),
            (await FindAsync("history=watched"), await FindAsync("history=unwatched"), await FindAsync("history=progress"), await FindAsync("favorites=true")));
        Assert.Equal(("", "Alfa,Beta,Delta,Gamma", ""), (await FindAsync("history=watched", other), await FindAsync("history=unwatched", other), await FindAsync("favorites=true", other)));
        Assert.Equal(400, (await browser.GetAsync("/api/movies?history=cudza")).Status);

        // Oceny: średnia i liczba głosów są dla wszystkich, a własny głos tylko dla siebie.
        var (alfa, beta) = (await MediaAsync(syncer, "Alfa"), await MediaAsync(syncer, "Beta"));
        Task<Reply> RateAsync(Browser who, Guid? media, int? value) => who.SendAsync(Syncer.Put, "/api/ratings", new { mediaId = media, value });
        Assert.Equal((422, 422, 404), ((await RateAsync(browser, alfa, 0)).Status, (await RateAsync(browser, alfa, 11)).Status, (await RateAsync(browser, Guid.NewGuid(), 5)).Status));
        await RateAsync(browser, alfa, 3);
        await RateAsync(browser, alfa, 8);
        await RateAsync(other, alfa, 9);
        await RateAsync(other, beta, 4);
        var mine = await MineAsync(browser, alfa);
        Assert.Equal((8.5m, 2, 8), (mine.GetProperty("community").GetProperty("value").GetDecimal(), mine.GetProperty("community").GetProperty("votes").GetInt32(), mine.GetProperty("rating").GetInt32()));
        // Na listach każdy widzi tylko swoją ocenę.
        async Task<string> OwnAsync(Browser who, string path) => string.Join(' ', (await who.GetAsync(path)).Body.GetProperty(path.Contains("history") ? "entries" : "movies").EnumerateArray()
            .Select(row => path.Contains("history") ? row.GetProperty("movie") : row).Where(row => row.GetProperty("myRating").ValueKind == JsonValueKind.Number)
            .Select(row => $"{row.GetProperty("title").GetString()!.Split(' ')[^1]}:{row.GetProperty("myRating")}").Order());
        Assert.Equal(("Alfa:8", "Alfa:9 Beta:4", "Alfa:8"), (await OwnAsync(browser, $"/api/movies?lang=pl&q={tag}"), await OwnAsync(other, $"/api/movies?lang=pl&q={tag}"), await OwnAsync(browser, "/api/history?lang=pl")));
        Assert.Equal(("Alfa", "Alfa,Beta"), (await FindAsync("community=8"), await FindAsync("community=4")));
        Assert.StartsWith($"{tag} Alfa,{tag} Beta,", string.Join(',', await TitlesAsync(browser, $"q={tag}&sort=community")));
        await RateAsync(browser, alfa, null);
        await RateAsync(other, alfa, null);
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), ((await MineAsync(browser, alfa)).GetProperty("community").ValueKind, (await MineAsync(browser, alfa)).GetProperty("rating").ValueKind));

        // Ostatnio oglądane są pierwsze, a bez daty na końcu.
        async Task<string> HistoryAsync(string query) => string.Join(' ', (await browser.GetAsync($"/api/history?lang=pl&{query}")).Body.GetProperty("entries").EnumerateArray()
            .Select(entry => entry.GetProperty("movie").GetProperty("title").GetString()!.Split(' ')[^1] + (entry.GetProperty("history").GetProperty("percent") is { ValueKind: JsonValueKind.Number } percent ? $":{percent}" : "")));
        Assert.Equal(("Beta:55 Alfa Gamma", "Beta:55", "Alfa"), (await HistoryAsync(""), await HistoryAsync("started=true"), await HistoryAsync("q=alfa")));
        await MarkAsync(browser, beta, false);
        Assert.Equal("Alfa Gamma", await HistoryAsync(""));
    }

    [Fact]
    public async Task Ulubione_ida_przez_prosbe_i_wracaja_z_wynikiem()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        await syncer.FullAsync(syncer.Movie("w1", "Ulubiony", "tt7654321"), syncer.Movie("w2", "Ulubiony", "tt7654321"));
        await DrainAsync();
        var film = await MediaAsync(syncer, "w1");
        var (browser, _) = await ViewerAsync(api, syncer);
        var (other, _) = await ViewerAsync(api, syncer);
        Task<Reply> AskAsync(Browser who, bool favorite) => who.SendAsync(Syncer.Put, "/api/favorites", new { mediaId = film, instanceId = syncer.InstanceId, favorite });
        async Task<string> HeartAsync()
        {
            var hearts = (await MineAsync(browser, film)).GetProperty("hearts");
            return hearts.GetArrayLength() == 0 ? "brak" : $"{hearts[0].GetProperty("favorite")} {hearts[0].GetProperty("request").GetString()}".Trim();
        }

        async Task<JsonElement> TakeAsync(int wait = 0) => (await GetAsync(api, syncer, $"/favorites/requests?wait={wait}")).Body.GetProperty("requests");
        async Task AnswerAsync(JsonElement request, string result, Syncer? from = null) =>
            Assert.Equal(204, (await (from ?? syncer).SendAsync(Syncer.Post, "/favorites/results", new { results = new[] { new { requestId = request.GetProperty("requestId").GetGuid(), result } } })).Status);

        Assert.Equal(("brak", 409), (await HeartAsync(), (await AskAsync(browser, true)).Status));
        var link = await LinkAsync(browser, syncer);
        Assert.Equal(("False", 409), (await HeartAsync(), (await AskAsync(other, true)).Status));

        // Czekające żądanie dostaje prośbę od razu, także z drugiej repliki.
        using var replica = new TestApi(database);
        var watch = Stopwatch.StartNew();
        var waiting = GetAsync(replica, syncer, "/favorites/requests?wait=45");
        await Task.Delay(300, Token);
        Assert.Equal(202, (await AskAsync(browser, true)).Status);
        var wish = (await waiting).Body.GetProperty("requests")[0];
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Equal((link, 2, true), (wish.GetProperty("linkId").GetGuid(), wish.GetProperty("copyIds").GetArrayLength(), wish.GetProperty("favorite").GetBoolean()));
        Assert.Equal("False waiting", await HeartAsync());

        // Wynik z innego serwera nic nie znaczy. „done” portal przyjmuje sam.
        await AnswerAsync(wish, "done", await Syncer.CreateAsync(api, admin));
        Assert.Equal("False waiting", await HeartAsync());
        await AnswerAsync(wish, "done");
        Assert.Equal("True", await HeartAsync());
        // Plugin pisze o jednej kopii. Odznaczenie jej w Jellyfinie zdejmuje serce, choć prośba dotyczyła dwóch.
        async Task<string> TellFavoriteAsync(long revision, bool favorite) => (await syncer.SendAsync(Syncer.Post, $"/links/{link}/favorites",
            new { revision, items = new[] { new { copyId = Syncer.CopyId("w1"), favorite } } })).Body.GetProperty("applied").ToString();
        Assert.Equal(("1", "0", "1"), (await TellFavoriteAsync(1, true), await TellFavoriteAsync(1, false), await TellFavoriteAsync(2, false)));
        Assert.Equal("False", await HeartAsync());

        // Nowa prośba zastępuje poprzednią. Prośba bez wyniku wraca, a nieudaną widać.
        await AskAsync(browser, true);
        await AskAsync(browser, false);
        await AskAsync(browser, true);
        var asked = await TakeAsync();
        Assert.Equal((1, true), (asked.GetArrayLength(), asked[0].GetProperty("favorite").GetBoolean()));
        Assert.Equal(0, (await TakeAsync()).GetArrayLength());
        Assert.Equal(asked[0].GetProperty("requestId").GetGuid(), (await TakeAsync(10))[0].GetProperty("requestId").GetGuid());
        await AnswerAsync(asked[0], "failed");
        Assert.Equal("False failed", await HeartAsync());
        await database.RunAsync(DbRole.SecretsApi, $"UPDATE integration.instances SET last_seen_at = now() - interval '10 minutes' WHERE instance_id = '{syncer.InstanceId}'");
        await AskAsync(browser, true);
        Assert.Equal("False unavailable", await HeartAsync());

        // Tytuł zniknął z serwera, więc nie ma o co prosić.
        await syncer.ChangesAsync(syncer.NextRevision(), [], "w1", "w2");
        await DrainAsync();
        Assert.Equal((0, "brak"), ((await TakeAsync()).GetArrayLength(), await HeartAsync()));
    }

    [Fact]
    public async Task Piecdziesiat_serwerow_czeka_bez_polaczen_z_baza_i_konczy_przy_zamykaniu()
    {
        var (api, admin, first) = await StartAsync();
        using var _ = api;
        List<Syncer> servers = [first];
        while (servers.Count < 50) servers.Add(new Syncer(api, await Plugin.CreateActiveAsync(api, admin)));
        var replica = new TestApi(database);
        try
        {
            var waiting = servers.Select(server => GetAsync(replica, server, "/favorites/requests?wait=45")).ToList();
            await Task.Delay(3000, Token);
            Assert.DoesNotContain(waiting, request => request.IsCompleted);
            // Żadne z czekających żądań nie ma otwartej transakcji, a pula ról nie rośnie z liczbą serwerów.
            var open = (long)(await database.RunAsync(DbRole.Migrator, "SELECT count(*) FROM pg_stat_activity WHERE usename = 'filmodex_user_data' AND (state <> 'idle' OR backend_type <> 'client backend')"))!;
            Assert.True(open <= 1, $"Zajęte połączenia: {open}");
            // Portal w tym czasie działa.
            Assert.Equal(200, (await admin.At(replica).GetAsync("/api/movies")).Status);

            var watch = Stopwatch.StartNew();
            replica.Services.GetService<Microsoft.Extensions.Hosting.IHostApplicationLifetime>()!.StopApplication();
            Assert.All(await Task.WhenAll(waiting), reply => Assert.Equal((200, 0), (reply.Status, reply.Body.GetProperty("requests").GetArrayLength())));
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
        }
        finally
        {
            replica.Dispose();
        }
    }

    [Fact]
    public async Task Rownoczesne_partie_i_zle_partie()
    {
        var (api, _, syncer) = await StartAsync();
        using var _ = api;
        string[] names = [.. Enumerable.Range(0, 150).Select(number => $"f{number}")];
        await syncer.FullAsync([.. names.Select(name => syncer.Movie(name, name, Imdb()))]);
        await DrainAsync();
        var (browser, _) = await ViewerAsync(api, syncer);
        var link = await LinkAsync(browser, syncer);
        using var second = new TestApi(database);
        // Te same kopie w wielu partiach naraz, w pomieszanej kolejności. Zostaje stan z najwyższej rewizji.
        var results = await Task.WhenAll(Enumerable.Range(1, 12).Reverse().Select(revision => syncer.Plugin.SendAsync(revision % 2 == 0 ? api : second, HttpMethod.Post, $"/api/plugin/v1/links/{link}/history",
            JsonSerializer.SerializeToUtf8Bytes(new { revision, items = (revision % 3 == 0 ? names : names.Reverse()).Select(name => revision == 12 ? Seen(name, Ago(1)) : Unseen(name)) }))));
        Assert.All(results, reply => Assert.Equal((200, 150), (reply.Status, reply.Body.GetProperty("applied").GetInt32() + reply.Body.GetProperty("outdated").GetInt32())));
        Assert.Equal(150L, await database.RunAsync(DbRole.UserData, $"SELECT count(*) FROM user_data.watch_states WHERE link_id = '{link}' AND watched AND revision = 12"));

        async Task CheckAsync(string expected, object body)
        {
            var reply = await syncer.SendAsync(Syncer.Post, $"/links/{link}/history", body);
            Assert.Equal(expected, $"{reply.Status} {reply.ErrorCode}");
        }

        await CheckAsync("413 too_many_items", new { revision = 20, items = Enumerable.Repeat(Unseen("f1"), 1001) });
        await CheckAsync("422 invalid_data", new { items = new[] { Unseen("f1") } });
        await CheckAsync("422 invalid_data", new { revision = 20, items = new object[] { Seen("f1"), new { copyId = "zle" } } });
        await CheckAsync("422 invalid_data", new { revision = 20, items = new[] { Started("f1", 100) } });
        Assert.Equal(12L, await database.RunAsync(DbRole.UserData, $"SELECT history_revision FROM user_data.links WHERE link_id = '{link}'"));
    }

    [Fact]
    public async Task Usuniecie_konta_kasuje_historie_glosy_i_powiazania()
    {
        var (api, _, syncer) = await StartAsync();
        using var _ = api;
        await syncer.FullAsync(syncer.Movie("f", "Film", Imdb()));
        await DrainAsync();
        var film = await MediaAsync(syncer, "f");
        var (browser, userId) = await ViewerAsync(api, syncer);
        var (other, _) = await ViewerAsync(api, syncer);
        var link = await LinkAsync(browser, syncer);
        await GetAsync(api, syncer, "/accounts");
        await TellAsync(syncer, link, 1, Seen("f", Ago(1)));
        await MarkAsync(browser, film, true);
        await browser.SendAsync(Syncer.Put, "/api/ratings", new { mediaId = film, value = 7 });
        await browser.SendAsync(Syncer.Put, "/api/history/visibility", new { visibility = "everyone" });
        await browser.SendAsync(Syncer.Put, "/api/favorites", new { mediaId = film, instanceId = syncer.InstanceId, favorite = true });
        await browser.PostAsync("/api/account/confirm", new { password = TestApi.AdminPassword });
        Assert.Equal(204, (await browser.SendAsync(HttpMethod.Delete, "/api/account", null)).Status);

        Assert.Equal("0", await PeopleAsync(other, film));
        Assert.Equal(JsonValueKind.Null, (await MineAsync(other, film)).GetProperty("community").ValueKind);
        foreach (var table in new[] { "links", "account_refs", "watch_states", "watch_marks", "ratings", "preferences" })
            Assert.Equal(0L, await database.RunAsync(DbRole.UserData, $"SELECT count(*) FROM user_data.{table} WHERE user_id = '{userId}'"));
        Assert.Equal(0L, await database.RunAsync(DbRole.UserData, $"SELECT count(*) FROM user_data.favorite_requests WHERE link_id = '{link}'"));
        Assert.Equal("404 unknown_link", await TellAsync(syncer, link, 2, Seen("f")));
        Assert.Equal(0, (await syncer.Plugin.StatusAsync(api)).Body.GetProperty("history").GetProperty("links").GetArrayLength());
    }
}
