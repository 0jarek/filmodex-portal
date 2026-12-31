using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Porównanie sumami kontrolnymi i wymuszona pełna lista.</summary>
public partial class SyncTests
{
    private const string Empty = "";

    /// <summary>Suma treści bez pola check, tak jak liczy ją plugin.</summary>
    private static string Check(object item) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(item)))[..32];

    private static JsonObject Checked(object item, string? check = null)
    {
        var json = JsonSerializer.SerializeToNode(item)!.AsObject();
        json["check"] = check ?? Check(item);
        return json;
    }

    private static string Sum(IEnumerable<(string Id, string Check)> rows) => Convert.ToHexStringLower(SHA256.HashData(
        Encoding.UTF8.GetBytes(string.Concat(rows.OrderBy(row => row.Id, StringComparer.Ordinal).Select(row => $"{row.Id}:{row.Check}\n")))));

    private static Task<Reply> CompareAsync(Syncer syncer, long revision, IReadOnlyCollection<(string Id, string Check)> rows, bool? partial = null) =>
        syncer.SendAsync(HttpMethod.Post, "/sync/compare", partial is null
            ? new { revision, count = rows.Count, total = Sum(rows) } : new { revision, count = rows.Count, total = Sum(rows), partial });

    private static async Task<bool> SameAsync(Syncer syncer, long revision, IReadOnlyCollection<(string Id, string Check)> rows, bool? partial = null)
    {
        var reply = await CompareAsync(syncer, revision, rows, partial);
        Assert.True(reply.Status == 200, $"{reply.Status} {reply.Body}");
        var same = reply.Body.GetProperty("same").GetBoolean();
        Assert.Equal(!same, reply.Body.TryGetProperty("groups", out var groups));
        if (!same) Assert.Equal(256, groups.GetArrayLength());
        return same;
    }

    /// <summary>Suma, którą portal podaje przy kopii. Pusty tekst: kopia bez sumy. Null: kopii nie ma.</summary>
    private static async Task<string?> StoredAsync(Syncer syncer, long revision, string copy)
    {
        var id = Syncer.CopyId(copy);
        var reply = await syncer.SendAsync(HttpMethod.Post, "/sync/compare/items", new { revision, groups = new[] { id[..2] } });
        Assert.True(reply.Status == 200, $"{reply.Status} {reply.Body}");
        return reply.Body.GetProperty("items").EnumerateArray().Where(item => item.GetProperty("copyId").GetString() == id).Select(item => item.GetProperty("check").GetString() ?? Empty).FirstOrDefault();
    }

    private async Task<string?> InstanceAsync(Syncer syncer, string expression) =>
        (await database.RunAsync(DbRole.Availability, $"SELECT ({expression})::text FROM availability.instances i WHERE i.instance_id = '{syncer.InstanceId}'")) as string;

    private Task AgeSyncAsync(Syncer syncer) => database.RunAsync(DbRole.Availability,
        $"UPDATE availability.instances SET last_sync_at = now() - interval '3 days' WHERE instance_id = '{syncer.InstanceId}'");

    private const string IsConfirmed = "last_sync_at > now() - interval '1 hour'", IsPartial = "partial_at IS NOT NULL";
    private const string Settled = "SELECT bool_and(settled) FROM availability.libraries l WHERE l.instance_id = i.instance_id";

    [Fact]
    public async Task Porownanie_znajduje_roznice_a_zgodne_potwierdza_cala_liste()
    {
        var (api, _, syncer) = await StartAsync();
        using var __ = api;
        object a = syncer.Movie("a", "A", Imdb()), bez = syncer.Movie("bez", "Plik.Bez.Id"), odcinek = Episode(syncer, "odc", "serial-ktorego-nie-ma");
        // Podczas pierwszego importu plugin ma już dodawać sumy, ale porównania jeszcze nie ma.
        Assert.True((await syncer.Plugin.StatusAsync(api)).Body.GetProperty("compare").GetBoolean());
        Assert.Equal("busy", (await CompareAsync(syncer, 99, [])).ErrorCode);
        await syncer.FullAsync(Checked(a), Checked(bez), Checked(odcinek), Checked(syncer.Movie("d", "D", Imdb())));
        await DrainAsync();
        Assert.Equal("complete", await InitializationAsync(api, syncer));
        await syncer.ChangesAsync(syncer.NextRevision(), [], "d");
        await DrainAsync();

        // Czekające na moderację i na serial zachowują sumę, a usuniętej kopii w sumie nie ma.
        var revision = syncer.NextRevision();
        List<(string, string)> rows = [(Syncer.CopyId("a"), Check(a)), (Syncer.CopyId("bez"), Check(bez)), (Syncer.CopyId("odc"), Check(odcinek))];
        await AgeSyncAsync(syncer);
        var library = Guid.NewGuid();
        await syncer.LibrariesAsync(syncer.Library, library);
        await DrainAsync();
        Assert.Equal("false", await InstanceAsync(syncer, Settled));
        revision = syncer.NextRevision();

        var different = await CompareAsync(syncer, revision, [(Syncer.CopyId("a"), new string('0', 32)), rows[1], rows[2]]);
        var groups = different.Body.GetProperty("groups").EnumerateArray().Select(group => group.GetString()).ToArray();
        Assert.Equal([.. Enumerable.Range(0, 256).Select(group => Sum(rows.Where(row => row.Item1.StartsWith(group.ToString("x2"), StringComparison.Ordinal))))], groups);
        Assert.Equal((Check(a), null), (await StoredAsync(syncer, revision, "a"), await StoredAsync(syncer, revision, "d")));
        Assert.Equal(("false", "false"), (await InstanceAsync(syncer, IsConfirmed), await InstanceAsync(syncer, Settled)));

        // Zgodność znaczy tyle co udane complete: data całej listy i nowe biblioteki uznane za wczytane.
        Assert.True(await SameAsync(syncer, revision, rows));
        Assert.Equal(("true", "true", "true"), (await InstanceAsync(syncer, IsConfirmed), await InstanceAsync(syncer, Settled), await InstanceAsync(syncer, "compared_at = last_sync_at")));
        // Sama suma niczego nie usuwa, także gdy plugin podaje pustą listę.
        Assert.False(await SameAsync(syncer, revision, []));
        Assert.Equal("a:ok bez:missing_id odc:no_series d:removed", await CopiesAsync(syncer, "a", "bez", "odc", "d"));
    }

    [Fact]
    public async Task Pominieta_nowsza_tresc_zostawia_dane_i_czysci_sume()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        await syncer.LibrariesAsync(syncer.Library, Guid.NewGuid());
        object serial = new { copyId = Syncer.CopyId("s"), libraryId = syncer.Library, type = "series", title = "Serial", providerIds = new { imdb = Imdb() } };
        object odcinek = Episode(syncer, "o", "s"), a = syncer.Movie("a", "Dobry", Imdb()), b = syncer.Movie("b", "B", Imdb());
        await syncer.FullAsync(Checked(serial), Checked(odcinek), Checked(a), Checked(b));
        await DrainAsync();
        Assert.Equal("complete", await InitializationAsync(api, syncer));
        var media = await MediaAsync(syncer, "a");

        // Bez tytułu, nieznana biblioteka i odcinek, którego „serial” jest filmem.
        var changed = new { copyId = Syncer.CopyId("a"), libraryId = syncer.Library, type = "movie", providerIds = new { imdb = Imdb() } };
        await syncer.ChangesAsync(syncer.NextRevision(), [Checked(changed), Checked(syncer.Movie("b", "B2", Imdb(), library: Guid.NewGuid())), Checked(Episode(syncer, "o", "a"))]);
        await DrainAsync();
        var revision = syncer.NextRevision();
        Assert.Equal((Empty, Empty, Empty, Check(serial)), (await StoredAsync(syncer, revision, "a"), await StoredAsync(syncer, revision, "b"), await StoredAsync(syncer, revision, "o"), await StoredAsync(syncer, revision, "s")));
        Assert.Equal((media, "a:ok b:ok o:ok"), (await MediaAsync(syncer, "a"), await CopiesAsync(syncer, "a", "b", "o")));
        // Pusty wiersz też jest w sumie, więc plugin, który zna odrzucenie, dostaje zgodność.
        Assert.True(await SameAsync(syncer, revision, [(Syncer.CopyId("s"), Check(serial)), (Syncer.CopyId("a"), Empty), (Syncer.CopyId("b"), Empty), (Syncer.CopyId("o"), Empty)]));

        // Dobra treść ustawia sumę z powrotem, a starsza zła już jej nie rusza.
        await syncer.ChangesAsync(revision, [Checked(a)]);
        await syncer.ChangesAsync(revision - 1, [Checked(changed)]);
        await DrainAsync();
        Assert.Equal(Check(a), await StoredAsync(syncer, revision, "a"));

        // Pozycja bez sumy albo ze złą sumą też jest zapisana, tylko plugin przyśle ją jeszcze raz.
        await syncer.ChangesAsync(syncer.NextRevision(), [a, Checked(b, "TO NIE JEST SUMA")]);
        await DrainAsync();
        Assert.Equal((Empty, Empty), (await StoredAsync(syncer, revision + 1, "a"), await StoredAsync(syncer, revision + 1, "b")));

        // Wyłączonego pola portal nie zapisał, więc po włączeniu musi je dostać.
        object z = syncer.Movie("b", "B", Imdb(), extended: new { overview = "Opis", ageRating = (string?)null });
        await admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { fields = new[] { "genres" } });
        await syncer.ChangesAsync(syncer.NextRevision(), [Checked(z)]);
        await DrainAsync();
        Assert.Equal(Empty, await StoredAsync(syncer, revision + 2, "b"));
        await admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { fields = new[] { "genres", "descriptions" } });
        await syncer.ChangesAsync(syncer.NextRevision(), [Checked(z)]);
        await DrainAsync();
        Assert.Equal(Check(z), await StoredAsync(syncer, revision + 3, "b"));
    }

    [Fact]
    public async Task Prosba_o_odswiezenie_oproznia_sume_do_przyjscia_nowych_danych()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        object a = syncer.Movie("a", "A", Imdb());
        await syncer.FullAsync(Checked(a));
        await DrainAsync();
        Assert.Equal("complete", await InitializationAsync(api, syncer));
        Assert.Equal(200, (await admin.PostAsync("/api/admin/refresh", new { mediaIds = new[] { await MediaAsync(syncer, "a") } })).Status);
        var revision = syncer.NextRevision();
        Assert.Equal(Empty, await StoredAsync(syncer, revision, "a"));
        Assert.False(await SameAsync(syncer, revision, [(Syncer.CopyId("a"), Check(a))]));
        await syncer.ChangesAsync(revision, [Checked(a)]);
        await DrainAsync();
        Assert.True(await SameAsync(syncer, revision, [(Syncer.CopyId("a"), Check(a))]));
    }

    [Fact]
    public async Task Porownanie_odmawia_przy_nowszych_danych_zlej_tresci_i_zablokowanym_serwerze()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        object a = syncer.Movie("a", "A", Imdb());
        await syncer.FullAsync(Checked(a));
        await DrainAsync();
        Assert.Equal("complete", await InitializationAsync(api, syncer));
        List<(string, string)> rows = [(Syncer.CopyId("a"), Check(a))];
        var revision = syncer.NextRevision();
        await syncer.ChangesAsync(revision, [Checked(a)]);
        object items = new { revision, groups = new[] { "00" } };

        // Zadanie w kolejce, a po nim starsza rewizja.
        Assert.Equal((409, "busy"), (await CompareAsync(syncer, revision, rows)) is var queued ? (queued.Status, queued.ErrorCode) : default);
        Assert.Equal("busy", (await syncer.SendAsync(HttpMethod.Post, "/sync/compare/items", items)).ErrorCode);
        await DrainAsync();
        Assert.Equal("busy", (await CompareAsync(syncer, revision - 1, rows)).ErrorCode);
        Assert.True(await SameAsync(syncer, revision, rows));

        // Po odtworzeniu z kopii portal podnosi rewizję (scripts/restore.sh). Plugin podnosi swój licznik i od razu porównuje.
        await database.RunAsync(DbRole.Availability, $"UPDATE availability.instances SET last_revision = last_revision + 1000000 WHERE instance_id = '{syncer.InstanceId}'");
        Assert.Equal("busy", (await CompareAsync(syncer, revision, rows)).ErrorCode);
        var raised = (await syncer.Plugin.StatusAsync(api)).Body.GetProperty("lastRevision").GetInt64();
        Assert.False(await SameAsync(syncer, raised, [.. rows, (Syncer.CopyId("nowy"), Check(a))]));
        Assert.True(await SameAsync(syncer, raised, rows));

        var total = new string('0', 64);
        foreach (var (path, body, field) in new (string, object, string)[]
        {
            ("", new { count = 1, total }, "revision"), ("", new { revision, count = -1, total }, "count"), ("", new { revision, count = 1, total = total[1..] }, "total"),
            ("", new { revision, count = 1, total = new string('A', 64) }, "total"), ("", new { revision, count = 1, total, partial = "tak" }, "partial"),
            ("/items", new { groups = new[] { "00" } }, "revision"), ("/items", new { revision }, "groups"), ("/items", new { revision, groups = Array.Empty<string>() }, "groups"),
            ("/items", new { revision, groups = new[] { "0G" } }, "groups"), ("/items", new { revision, groups = new object[] { 7 } }, "groups"),
            ("/items", new { revision, groups = Enumerable.Range(0, 33).Select(group => group.ToString("x2")) }, "groups"),
        })
        {
            var reply = await syncer.SendAsync(HttpMethod.Post, "/sync/compare" + path, body);
            Assert.Equal((422, "invalid_data", field), (reply.Status, reply.ErrorCode, reply.Body.GetProperty("error").GetProperty("details")[0].GetString()));
        }

        Assert.Equal(401, (await syncer.Plugin.SendAsync(api, HttpMethod.Post, "/api/plugin/v1/sync/compare", "{}"u8.ToArray(), signedBody: "[]"u8.ToArray())).Status);
        await admin.SetStatusAsync(syncer.InstanceId, "blocked");
        Assert.Equal(403, (await CompareAsync(syncer, raised, rows)).Status);
    }

    [Fact]
    public async Task Niepelne_dane_niczego_nie_potwierdzaja_a_portal_mowi_dlaczego()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        object a = syncer.Movie("a", "A", Imdb()), b = syncer.Movie("b", "B", Imdb());
        await syncer.FullAsync(Checked(a), Checked(b));
        await DrainAsync();
        Assert.Equal("complete", await InitializationAsync(api, syncer));
        await syncer.LibrariesAsync(syncer.Library, Guid.NewGuid());
        await DrainAsync();
        await AgeSyncAsync(syncer);
        List<(string, string)> rows = [(Syncer.CopyId("a"), Check(a)), (Syncer.CopyId("b"), Check(b))];
        async Task<string> StateAsync() => $"{await InstanceAsync(syncer, IsConfirmed)} {await InstanceAsync(syncer, Settled)} {await InstanceAsync(syncer, IsPartial)}";

        Assert.True(await SameAsync(syncer, syncer.NextRevision(), rows, partial: true));
        Assert.Equal("false false true", await StateAsync());
        // Niepełny przebieg po pierwszym imporcie tak samo.
        var counts = await CountsAsync(syncer, await syncer.FullAsync(true, [Checked(a)]));
        Assert.Equal((0, true), (Count(counts, "removed"), counts.GetProperty("removalSkipped").GetBoolean()));
        Assert.Equal(("false false true", "a:ok b:ok"), (await StateAsync(), await CopiesAsync(syncer, "a", "b")));

        // Strona tytułu i ekran serwerów odróżniają odłączony dysk od milczącego serwera.
        var adminId = (await admin.GetAsync($"/api/admin/instances/{syncer.InstanceId}/users")).Body.EnumerateArray()
            .Single(user => user.GetProperty("email").GetString() == TestApi.AdminEmail).GetProperty("userId").GetGuid();
        await admin.SendAsync(HttpMethod.Put, $"/api/admin/instances/{syncer.InstanceId}/users/{adminId}", null);
        var media = await MediaAsync(syncer, "a");
        async Task<(string?, bool, bool)> ReasonAsync()
        {
            var server = (await admin.GetAsync($"/api/movies/{media}?lang=pl")).Body.GetProperty("servers")[0];
            var row = (await admin.GetAsync("/api/admin/instances")).Body.EnumerateArray().Single(row => row.GetProperty("instanceId").GetGuid() == syncer.InstanceId);
            return (server.GetProperty("staleReason").GetString(), row.GetProperty("isSilent").GetBoolean(), row.GetProperty("partialAt").ValueKind == JsonValueKind.String);
        }

        Assert.Equal(("partial", false, true), await ReasonAsync());
        await database.RunAsync(DbRole.SecretsApi, $"UPDATE integration.instances SET last_seen_at = now() - interval '2 hours' WHERE instance_id = '{syncer.InstanceId}'");
        Assert.Equal(("silent", true, true), await ReasonAsync());

        // Folder wrócił: pierwsze pełne porównanie kończy ostrzeżenie, a zgodne potwierdza listę.
        Assert.False(await SameAsync(syncer, syncer.NextRevision(), [rows[0]]));
        Assert.Equal("false false false", await StateAsync());
        Assert.Equal(("old", false, false), await ReasonAsync());
        Assert.True(await SameAsync(syncer, syncer.NextRevision(), rows));
        Assert.Equal("true true false", await StateAsync());
        Assert.Equal((null, false, false), await ReasonAsync());
    }

    [Fact]
    public async Task Odlaczony_dysk_nie_wycisza_powiadomien_na_zawsze()
    {
        var (api, _, syncer) = await StartAsync();
        using var __ = api;
        async Task<string?> QuietAsync(string partialAt)
        {
            await database.RunAsync(DbRole.Availability, $"UPDATE availability.instances SET partial_at = {partialAt} WHERE instance_id = '{syncer.InstanceId}'");
            await database.RunAsync(DbRole.UserData, "SELECT user_data.end_partial_quiet()");
            return (await database.RunAsync(DbRole.UserData, $"SELECT (until IS NULL)::text FROM user_data.quiet_servers WHERE instance_id = '{syncer.InstanceId}'")) as string;
        }

        await DrainAsync();
        await database.RunAsync(DbRole.UserData, $"SELECT user_data.quiet(ARRAY['{syncer.InstanceId}'::uuid])");
        await database.RunAsync(DbRole.UserData, $"UPDATE user_data.quiet_servers SET since = now() - interval '5 hours' WHERE instance_id = '{syncer.InstanceId}'");
        Assert.Equal(("true", "true", "true", "false"), (await QuietAsync("NULL"), await QuietAsync("now() - interval '6 hours'"), await QuietAsync("now() - interval '10 minutes'"), await QuietAsync("now() - interval '2 hours'")));
    }

    [Fact]
    public async Task Wymuszona_pelna_lista_zapisuje_wszystko_od_nowa_i_usuwa_reszte_na_koncu()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        object a = syncer.Movie("a", "A", Imdb()), b = syncer.Movie("b", "B", Imdb());
        var path = $"/api/admin/instances/{syncer.InstanceId}/full-sync";
        async Task<JsonElement> ReadAsync() => (await admin.GetAsync($"/api/admin/instances/{syncer.InstanceId}/libraries")).Body.GetProperty("fullSync");
        async Task<string> StateAsync() => await ReadAsync() is var now ? $"{now.GetProperty("state").GetString()}/{now.GetProperty("blocked").GetString()}" : "";
        async Task<string?> AskedAsync() => (await syncer.Plugin.StatusAsync(api)).Body.TryGetProperty("fullSync", out var id) ? id.GetString() : null;
        Task AgeAsync(string by) => database.RunAsync(DbRole.Availability, $"UPDATE availability.full_sync_requests SET requested_at = requested_at - interval '{by}' WHERE instance_id = '{syncer.InstanceId}'");

        Assert.Equal(("none/importing", "server_not_ready"), (await StateAsync(), (await admin.PostAsync(path, new { })).ErrorCode));
        await syncer.FullAsync(Checked(a), Checked(b));
        await DrainAsync();
        Assert.Null(await AskedAsync());

        // Przebieg, który już trwa, nie jest odpowiedzią na prośbę.
        var early = await syncer.StartAsync();
        Assert.Equal(200, (await admin.PostAsync(path, new { })).Status);
        Assert.Equal("full_sync_recent", (await admin.PostAsync(path, new { })).ErrorCode);
        Assert.Equal("waiting/waiting", await StateAsync());
        await syncer.BatchAsync(early, 0, Checked(a), Checked(b));
        await syncer.CompleteAsync(early, 1, 2);
        await DrainAsync();
        var number = await AskedAsync();
        Assert.True(Guid.TryParse(number, out var ___));
        Assert.Equal(("asked/waiting", number), (await StateAsync(), await AskedAsync()));

        // Niepełny i nieudany przebieg niczego nie usuwają, a prośba czeka dalej.
        await syncer.FullAsync(true, [Checked(a)]);
        await DrainAsync();
        Assert.Equal(("partial/waiting", number, "a:ok b:ok"), (await StateAsync(), await AskedAsync(), await CopiesAsync(syncer, "a", "b")));
        await syncer.CompleteAsync(await syncer.StartAsync(), 5, 5);
        await DrainAsync();
        Assert.Equal(("failed/waiting", number), (await StateAsync(), await AskedAsync()));

        // Dane i suma zepsute w portalu: pełny przebieg naprawia je, choć w pozycji nic się nie zmieniło. Reszta znika dopiero na końcu.
        await database.RunAsync(DbRole.Availability, $"UPDATE availability.copies SET width = 1, item_check = NULL WHERE instance_id = '{syncer.InstanceId}'");
        var run = await syncer.StartAsync();
        await syncer.BatchAsync(run, 0, Checked(a));
        await DrainAsync();
        Assert.Equal(("running/waiting", "a:ok b:ok"), (await StateAsync(), await CopiesAsync(syncer, "a", "b")));
        Assert.Equal(3840, await database.RunAsync(DbRole.Availability, $"SELECT width FROM availability.copies WHERE instance_id = '{syncer.InstanceId}' AND copy_id = '{Syncer.CopyId("a")}'"));
        var media = await MediaAsync(syncer, "b");
        await syncer.CompleteAsync(run, 1, 1);
        await DrainAsync();
        var done = await ReadAsync();
        Assert.Equal(("done/recent", 1, 1, false), (await StateAsync(), Count(done, "received"), Count(done, "removed"), done.GetProperty("removalSkipped").GetBoolean()));
        Assert.Equal(("a:ok b:removed", null), (await CopiesAsync(syncer, "a", "b"), await AskedAsync()));
        Assert.True(await SameAsync(syncer, syncer.NextRevision(), [(Syncer.CopyId("a"), Check(a))]));
        // Tytuł zostaje w katalogu, a w dzienniku jest jeden wpis. Baza jest wspólna dla całej klasy, więc liczą się tylko wpisy tego serwera.
        Assert.Equal(1L, await database.RunAsync(DbRole.Catalog, $"SELECT count(*) FROM catalog.media WHERE media_id = '{media}'"));
        Assert.Equal(1L, await database.RunAsync(DbRole.Identity, $"SELECT count(*) FROM identity.audit WHERE action = 'full_sync_requested' AND instance_id = '{syncer.InstanceId}'"));

        // Następna po godzinie. Nieodebrana znika po 7 dniach.
        Assert.Equal("full_sync_recent", (await admin.PostAsync(path, new { })).ErrorCode);
        await AgeAsync("61 minutes");
        Assert.Equal(200, (await admin.PostAsync(path, new { })).Status);
        Assert.NotEqual(number, await AskedAsync());
        await AgeAsync("7 days");
        Assert.Equal((null, "expired/"), (await AskedAsync(), await StateAsync()));
        Assert.Equal(200, (await admin.PostAsync(path, new { })).Status);
        await admin.SetStatusAsync(syncer.InstanceId, "blocked");
        Assert.Equal(("inactive", "server_not_ready"), ((await ReadAsync()).GetProperty("blocked").GetString(), (await admin.PostAsync(path, new { })).ErrorCode));
    }

    [Fact]
    public async Task Prosbe_o_pelna_liste_wysyla_tylko_administrator_tego_serwera()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        await syncer.FullAsync(Checked(syncer.Movie("a", "A", Imdb())));
        await DrainAsync();
        Assert.Equal("complete", await InitializationAsync(api, syncer));
        var other = await Syncer.CreateAsync(api, admin);
        var (browser, id) = await ViewerAsync(api);
        async Task<int> AskAsync(Guid instance) => (await browser.PostAsync($"/api/admin/instances/{instance}/full-sync", new { })).Status;
        Assert.Equal(403, await AskAsync(syncer.InstanceId));
        Assert.Equal(204, (await admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{id}/roles", new { isMainAdmin = false, isModerator = false, instances = new[] { syncer.InstanceId } })).Status);
        Assert.Equal((404, 200), (await AskAsync(other.InstanceId), await AskAsync(syncer.InstanceId)));
    }

    /// <summary>Codzienna pełna lista przy okazji uzupełniała to wszystko. Przy zgodnych sumach już by nie przyszła, więc portal prosi o te kopie sam.</summary>
    [Fact]
    public async Task Reczne_zmiany_prosza_serwer_o_kopie_ktorych_tresci_portal_potrzebuje()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        async Task<string> AskedAsync(params string[] names)
        {
            var asked = (await syncer.Plugin.StatusAsync(api)).Body.GetProperty("refreshCopies").EnumerateArray().Select(id => id.GetString()).ToArray();
            return string.Join(' ', names.Where(name => asked.Contains(Syncer.CopyId(name))));
        }

        await database.RunAsync(DbRole.Catalog, "UPDATE catalog.import_settings SET fields = '{descriptions}', auto_add = false");
        string oldId = Imdb(), newId = Imdb();
        object a = syncer.Movie("a", "Nazwa.Pliku", extended: new { overview = "Opis z serwera" }), nowy = syncer.Movie("nowy", "Nowy", Imdb()), b = syncer.Movie("b", "B", oldId), ign = syncer.Movie("ign", "Ignorowany");
        await syncer.FullAsync(Checked(a), Checked(nowy), Checked(b), Checked(ign));
        await DrainAsync();
        Assert.Equal("complete", await InitializationAsync(api, syncer));
        var revision = syncer.NextRevision();
        Assert.Equal(("", Check(a), Check(nowy)), (await AskedAsync("a", "nowy", "b", "ign"), await StoredAsync(syncer, revision, "a"), await StoredAsync(syncer, revision, "nowy")));

        // Ignorowanie niczego nie zmienia, a dopasowany film ma dostać opis z serwera.
        await DecideAsync(admin, syncer, Key(await GroupAsync(admin, syncer, "Ignorowany")), "ignore");
        var media = await DecideAsync(admin, syncer, Key(await GroupAsync(admin, syncer, "Nazwa.Pliku")), "create", new { ids = new { imdb = newId }, title = "Tytuł", language = "pl" });
        Assert.Equal(("a", Empty, Check(ign)), (await AskedAsync("a", "nowy", "b", "ign"), await StoredAsync(syncer, revision, "a"), await StoredAsync(syncer, revision, "ign")));
        await syncer.ChangesAsync(revision, [Checked(a)]);
        await DrainAsync();
        Assert.Equal("Opis z serwera", await database.RunAsync(DbRole.Catalog, $"SELECT overview FROM catalog.media_details WHERE media_id = '{media}'"));
        Assert.Equal(("", Check(a)), (await AskedAsync("a"), await StoredAsync(syncer, revision, "a")));

        // Własny tytuł niczego nie potrzebuje. Pole oddane importowi i nowe ID już tak, także dla kopii, która z tym ID czeka na moderację.
        await ChangeAsync(admin, media, null, new { field = "title", language = "pl", value = "Mój" });
        Assert.Equal("", await AskedAsync("a", "b"));
        await ChangeAsync(admin, media, null, new { field = "title", language = "pl", useImport = true });
        Assert.Equal("a", await AskedAsync("a", "b"));
        await ChangeAsync(admin, media, null, new { field = "imdb", value = oldId });
        Assert.Equal("a b", await AskedAsync("a", "b", "nowy"));

        // Włączone dodawanie woła filmy, które na nie czekały.
        await admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { autoAdd = true });
        Assert.Equal("nowy", await AskedAsync("nowy", "ign"));

        // Kopia, której serwer nie przysłał przez dwa tygodnie, zostaje bez sumy, więc znajdzie ją porównanie.
        await database.RunAsync(DbRole.Availability, $"UPDATE availability.refresh_requests SET requested_at = now() - interval '15 days' WHERE instance_id = '{syncer.InstanceId}'");
        await Processor().CleanUpAsync(Token);
        Assert.Equal(("", Empty, Check(ign)), (await AskedAsync("a", "b", "nowy"), await StoredAsync(syncer, revision, "nowy"), await StoredAsync(syncer, revision, "ign")));
    }
}
