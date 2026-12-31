using System.Security.Claims;
using System.Text.Json;
using Filmodex.Api.Accounts;
using Filmodex.Api.Covers;
using Filmodex.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SkiaSharp;

namespace Filmodex.Tests;

/// <summary>Moderacja, ręczne zmiany, historia i rozdzielanie filmów.</summary>
public partial class SyncTests
{
    private static async Task<JsonElement?> GroupAsync(Browser admin, Syncer syncer, string title, bool ignored = false)
    {
        for (var page = 1; ; page++)
        {
            var groups = (await admin.GetAsync($"/api/admin/moderation?ignored={ignored}&page={page}")).Body.GetProperty("groups");
            if (groups.GetArrayLength() == 0) return null;
            foreach (var group in groups.EnumerateArray())
            {
                var item = group.GetProperty("item");
                if (item.GetProperty("title").GetString() == title && item.GetProperty("instanceId").GetGuid() == syncer.InstanceId) return group;
            }
        }
    }

    private static string Key(JsonElement? group) => group!.Value.GetProperty("item").GetProperty("key").GetString()!;

    private static async Task<Guid?> DecideAsync(Browser admin, Syncer syncer, string key, string action, object? more = null, string? error = null)
    {
        var body = JsonSerializer.SerializeToNode(more ?? new { })!.AsObject();
        body["instanceId"] = syncer.InstanceId;
        body["key"] = key;
        body["action"] = action;
        var reply = await admin.PostAsync("/api/admin/moderation/decisions", body);
        Assert.Equal(error, reply.Status == 200 ? null : reply.ErrorCode);
        return error is null && reply.Body.GetProperty("mediaId").ValueKind == JsonValueKind.String ? reply.Body.GetProperty("mediaId").GetGuid() : null;
    }

    private static async Task ChangeAsync(Browser admin, Guid? media, string? error, params object[] changes)
    {
        var reply = await admin.PostAsync($"/api/admin/movies/{media}/changes", new { changes });
        Assert.Equal(error, reply.Status == 204 ? null : reply.ErrorCode ?? reply.Status.ToString());
    }

    private static async Task<JsonElement[]> HistoryAsync(Browser admin, Guid? media) =>
        [.. (await admin.GetAsync($"/api/admin/history?mediaId={media}")).Body.GetProperty("entries").EnumerateArray()];

    /// <summary>Cofa najnowszą zmianę, którą da się cofnąć, o podanym polu albo rodzaju.</summary>
    private static async Task UndoAsync(Browser admin, Guid? media, string what, string? error = null)
    {
        var entry = (await HistoryAsync(admin, media)).First(entry => entry.GetProperty("canUndo").GetBoolean()
            && (entry.GetProperty("field").GetString() ?? entry.GetProperty("action").GetString()) == what);
        var reply = await admin.PostAsync($"/api/admin/history/{entry.GetProperty("historyId").GetGuid()}/undo", new { });
        Assert.Equal(error, reply.Status == 204 ? null : reply.ErrorCode ?? reply.Status.ToString());
    }

    private static async Task<JsonElement> EditedAsync(Browser admin, Guid? media) =>
        (await admin.GetAsync($"/api/admin/movies/{media}")).Body.GetProperty("movie");

    [Fact]
    public async Task Jedna_decyzja_obejmuje_wszystkie_wersje_i_nie_wraca()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        var file = "Plik.1080p." + Number();
        object[] Items(string title) => [syncer.Movie("a", title), syncer.Movie("a2", title), syncer.Movie("inny", "Inny." + title)];
        await syncer.FullAsync(Items(file));
        await DrainAsync();
        var group = await GroupAsync(admin, syncer, file);
        Assert.Equal((2, "missing_id"), (group!.Value.GetProperty("item").GetProperty("copies").GetInt32(), group.Value.GetProperty("item").GetProperty("reason").GetString()));

        await DecideAsync(admin, syncer, Key(group), "create", error: "invalid_data");
        var media = await DecideAsync(admin, syncer, Key(group), "create", new { title = "Prawdziwy tytuł", language = "pl", year = 2001 });
        Assert.Equal((media, media), (await MediaAsync(syncer, "a"), await MediaAsync(syncer, "a2")));

        // Ta sama pozycja i pozycja ze zmienionym tytułem nie wracają do kolejki, a nazwa pliku nie trafia do filmu.
        await syncer.FullAsync(Items(file));
        await syncer.FullAsync(Items(file + ".v2"));
        await DrainAsync();
        Assert.Equal((media, media), (await MediaAsync(syncer, "a"), await MediaAsync(syncer, "a2")));
        Assert.Equal("inny:missing_id", await CopiesAsync(syncer, "inny"));
        Assert.DoesNotContain("Plik", (await EditedAsync(admin, media)).ToString());

        // Zmiana ID to nowa sytuacja, więc decyzja już nie obowiązuje.
        var id = Imdb();
        await syncer.ChangesAsync(syncer.NextRevision(), [syncer.Movie("a", file, id)]);
        await DrainAsync();
        Assert.NotEqual(media, await MediaAsync(syncer, "a"));
        Assert.Equal(1, await CountMediaAsync(id));
    }

    [Fact]
    public async Task Konflikt_mozna_dopasowac_albo_ignorowac_i_cofnac()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        string imdb = Imdb(), tmdb = Number(), wrong = Number(), title = "Sprzeczny " + Number();
        object[] items = [syncer.Movie("a", "Dobry", imdb, tmdb), syncer.Movie("zly", title, imdb, wrong)];
        await syncer.FullAsync(items);
        await DrainAsync();
        var media = await MediaAsync(syncer, "a");
        var group = await GroupAsync(admin, syncer, title);
        Assert.Equal(media, group!.Value.GetProperty("candidates")[0].GetProperty("mediaId").GetGuid());

        await DecideAsync(admin, syncer, Key(group), "ignore");
        await syncer.FullAsync(items);
        await DrainAsync();
        Assert.Equal("zly:ignored", await CopiesAsync(syncer, "zly"));
        Assert.Null(await GroupAsync(admin, syncer, title));
        Assert.NotNull(await GroupAsync(admin, syncer, title, ignored: true));

        // Ignorowanie nie należy do żadnego filmu, więc cofamy je z ogólnej historii.
        var entry = (await admin.GetAsync("/api/admin/history")).Body.GetProperty("entries").EnumerateArray()
            .First(entry => entry.GetProperty("action").GetString() == "decision").GetProperty("historyId").GetGuid();
        Assert.Equal(204, (await admin.PostAsync($"/api/admin/history/{entry}/undo", new { })).Status);
        Assert.Equal("changed_later", (await admin.PostAsync($"/api/admin/history/{entry}/undo", new { })).ErrorCode);
        Assert.Equal("zly:conflict", await CopiesAsync(syncer, "zly"));

        await DecideAsync(admin, syncer, Key(group), "match", new { mediaId = Guid.NewGuid() }, "not_found");
        await DecideAsync(admin, syncer, Key(group), "match", new { mediaId = media });
        await syncer.FullAsync(items);
        await DrainAsync();
        Assert.Equal(media, await MediaAsync(syncer, "zly"));
        // Złe ID nie weszło do filmu.
        Assert.Equal(tmdb, (await EditedAsync(admin, media)).GetProperty("ids").GetProperty("tmdb").GetString());
        await UndoAsync(admin, media, "decision");
        await syncer.FullAsync(items);
        await DrainAsync();
        Assert.Equal("a:ok zly:conflict", await CopiesAsync(syncer, "a", "zly"));
    }

    [Fact]
    public async Task Uzupelnione_id_laczy_z_istniejacym_filmem()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        string a = Imdb(), b = Imdb(), title = "Bez.Id." + Number(), tmdb = Number();
        await syncer.FullAsync(syncer.Movie("a", "A", a), syncer.Movie("b", "B", b), syncer.Movie("bez", title));
        await DrainAsync();
        var key = Key(await GroupAsync(admin, syncer, title));
        await DecideAsync(admin, syncer, key, "create", new { ids = new { imdb = "zle" } }, "invalid_data");
        Assert.Equal(await MediaAsync(syncer, "a"), await DecideAsync(admin, syncer, key, "create", new { ids = new { imdb = a, tmdb } }));
        Assert.Equal(await MediaAsync(syncer, "a"), await MediaAsync(syncer, "bez"));
        Assert.Equal(tmdb, (await EditedAsync(admin, await MediaAsync(syncer, "a"))).GetProperty("ids").GetProperty("tmdb").GetString());
        await DecideAsync(admin, syncer, key, "create", new { ids = new { imdb = b, tmdb = Number() } });
        await DecideAsync(admin, syncer, key, "create", new { ids = new { imdb = a, tmdb = Number() } }, "ids_conflict");
    }

    [Fact]
    public async Task Decyzja_w_trakcie_importu_nie_ginie()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        var title = "Rownoczesny." + Number();
        await syncer.FullAsync(syncer.Movie("a", title));
        await DrainAsync();
        var key = Key(await GroupAsync(admin, syncer, title));

        // Worker przeczytał już, że decyzji nie ma, i właśnie ma zapisać kopię jako oczekującą.
        await syncer.FullAsync(syncer.Movie("a", title));
        Task<Guid?>? decision = null;
        var processor = Processor(() =>
        {
            decision ??= Task.Run(() => DecideAsync(admin, syncer, key, "create", new { title = "Ręczny" }));
            Thread.Sleep(500);
            Assert.False(decision.IsCompleted);
        });
        while (decision is null) await processor.ProcessNextAsync(Token);
        var media = await decision;
        Assert.Equal(media, await MediaAsync(syncer, "a"));
        await DrainAsync();
        Assert.Equal(media, await MediaAsync(syncer, "a"));
    }

    [Fact]
    public async Task Import_nie_nadpisuje_recznych_zmian_a_cofniecie_dotyczy_jednego_pola()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        const string settings = "/api/admin/import-settings";
        await admin.SendAsync(HttpMethod.Put, settings, new { fields = AllFields });
        var id = Imdb();
        byte[] first = Image(SKEncodedImageFormat.Png, 100, 150), second = Image(SKEncodedImageFormat.Png, 101, 150), own = Image(SKEncodedImageFormat.Png, 102, 150);
        object Item(string text, byte[] cover, int year) => syncer.Movie("a", "Tytuł " + text, id, year: year, cover: Hash(cover),
            extended: new { overview = "Opis " + text, genres = new[] { text }, runtimeMinutes = 100 + year - 2000 });
        await syncer.FullAsync(Item("import", first, 2001));
        await DrainAsync();
        var media = await MediaAsync(syncer, "a");

        await ChangeAsync(admin, media, null,
            new { field = "title", language = "pl", value = "Tytuł ręczny" }, new { field = "overview", language = "pl", value = "Opis\nręczny" },
            new { field = "genres", language = "pl", value = new[] { "Ręczny" } }, new { field = "year", value = 1999 });
        Assert.Equal(204, (await PutCoverAsync(own)).Status);
        Assert.Equal("invalid_cover", (await PutCoverAsync([1, 2, 3])).ErrorCode);
        await syncer.FullAsync(Item("drugi", second, 2002));
        await DrainAsync();
        var movie = (await admin.GetAsync($"/api/movies/{media}?lang=pl")).Body;
        Assert.Equal(("Tytuł ręczny", "Opis\nręczny", "Ręczny", 1999, 102, "/api/covers/" + Hash(own)),
            (movie.GetProperty("title").GetString(), movie.GetProperty("overview").GetString(), movie.GetProperty("genres")[0].GetString(),
                movie.GetProperty("year").GetInt32(), movie.GetProperty("runtimeMinutes").GetInt32(), movie.GetProperty("coverUrl").GetString()));
        Assert.Empty(await MissingAsync(api, syncer));

        // Cofnięcie roku zostawia późniejszą zmianę tytułu, a po cofnięciu rok znowu prowadzi import.
        await ChangeAsync(admin, media, null, new { field = "title", language = "pl", value = "Nowszy" });
        await UndoAsync(admin, media, "year");
        var edited = await EditedAsync(admin, media);
        Assert.Equal((2001, "Nowszy"), (edited.GetProperty("year").GetInt32(), edited.GetProperty("languages")[0].GetProperty("title").GetString()));
        // Starszej zmiany tytułu nie da się cofnąć, bo tytuł zmienił się później.
        var older = (await HistoryAsync(admin, media)).Last(entry => entry.GetProperty("field").GetString() == "title").GetProperty("historyId").GetGuid();
        Assert.Equal("changed_later", (await admin.PostAsync($"/api/admin/history/{older}/undo", new { })).ErrorCode);
        await UndoAsync(admin, media, "cover");
        await ChangeAsync(admin, media, null, new { field = "overview", language = "pl", useImport = true });
        await syncer.FullAsync(Item("trzeci", second, 2003));
        await DrainAsync();
        movie = (await admin.GetAsync($"/api/movies/{media}?lang=pl")).Body;
        Assert.Equal(("Nowszy", "Opis trzeci", "Ręczny", 2003), (movie.GetProperty("title").GetString(), movie.GetProperty("overview").GetString(),
            movie.GetProperty("genres")[0].GetString(), movie.GetProperty("year").GetInt32()));
        Assert.Equal([Hash(second)], await MissingAsync(api, syncer));
        // Zmiany z importu też są w historii, ale z nazwą serwera zamiast osoby.
        Assert.Contains(await HistoryAsync(admin, media), entry => entry.GetProperty("field").GetString() == "year"
            && entry.GetProperty("instance").GetString() == "Serwer domowy" && !entry.GetProperty("canUndo").GetBoolean());

        await ChangeAsync(admin, media, "last_title", new { field = "title", language = "pl", value = (string?)null });
        await ChangeAsync(admin, media, "invalid_data", new { field = "haslo", value = "x" });
        await ChangeAsync(admin, media, "invalid_data", new { field = "year", value = "2001" });
        await admin.SendAsync(HttpMethod.Put, settings, new { fields = Array.Empty<string>() });

        async Task<Reply> PutCoverAsync(byte[] data)
        {
            var request = new HttpRequestMessage(HttpMethod.Put, new Uri(api.Address, $"/api/admin/movies/{media}/cover")) { Content = new ByteArrayContent(data) };
            request.Headers.Add("Cookie", $"{SessionStore.CookieName}={admin.Cookie}");
            request.Headers.Add(CsrfProtection.Header, admin.Csrf);
            return await api.SendAsync(request);
        }
    }

    [Fact]
    public async Task Rozdzielenie_przenosi_kopie_i_id_a_cofniecie_je_zwraca()
    {
        var (api, admin, first) = await StartAsync();
        using var _ = api;
        var second = await Syncer.CreateAsync(api, admin);
        // Drugi serwer ma zły imdb, więc jego tmdb dopisał się do cudzego filmu.
        string imdb = Imdb(), foreign = Number();
        await first.FullAsync(first.Movie("a", "Pierwszy", imdb));
        await DrainAsync();
        await second.FullAsync(second.Movie("b", "Drugi", imdb, foreign));
        await DrainAsync();
        var original = await MediaAsync(first, "a");
        Assert.Equal(original, await MediaAsync(second, "b"));
        var source = (await admin.GetAsync($"/api/admin/movies/{original}")).Body.GetProperty("sources").EnumerateArray()
            .Single(source => source.GetProperty("instanceId").GetGuid() == second.InstanceId).GetProperty("key").GetString()!;

        var separated = await DecideAsync(admin, second, source, "create", new { title = "Drugi film", language = "pl", ids = new { tmdb = foreign } });
        Assert.NotEqual(original, separated);
        async Task ReimportAsync()
        {
            await first.FullAsync(first.Movie("a", "Pierwszy", imdb));
            await second.FullAsync(second.Movie("b", "Drugi", imdb, foreign));
            await DrainAsync();
        }

        await ReimportAsync();
        Assert.Equal((original, separated), (await MediaAsync(first, "a"), await MediaAsync(second, "b")));
        Assert.Equal(200, (await admin.GetAsync($"/api/movies/{original}")).Status);
        Assert.Equal((false, foreign), ((await EditedAsync(admin, original)).GetProperty("ids").TryGetProperty("tmdb", out var none),
            (await EditedAsync(admin, separated)).GetProperty("ids").GetProperty("tmdb").GetString()));

        // Decyzję widać przy obu filmach. Cofnięcie zwraca kopie i ID, a nowy film znika z katalogu.
        Assert.Contains(await HistoryAsync(admin, original), entry => entry.GetProperty("action").GetString() == "decision");
        await UndoAsync(admin, separated, "decision");
        await ReimportAsync();
        Assert.Equal(original, await MediaAsync(second, "b"));
        Assert.Equal(foreign, (await EditedAsync(admin, original)).GetProperty("ids").GetProperty("tmdb").GetString());
        Assert.Equal(404, (await admin.GetAsync($"/api/movies/{separated}")).Status);
        Assert.True((await EditedAsync(admin, separated)).GetProperty("hidden").GetBoolean());
    }

    [Fact]
    public async Task Usuniete_recznie_id_nie_wraca_z_importu()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        string imdb = Imdb(), tmdb = Number();
        await syncer.FullAsync(syncer.Movie("a", "A", imdb, tmdb));
        await DrainAsync();
        var media = await MediaAsync(syncer, "a");
        await ChangeAsync(admin, media, null, new { field = "tmdb", value = (string?)null });
        await syncer.FullAsync(syncer.Movie("a", "A", imdb, tmdb));
        await DrainAsync();
        Assert.Equal(media, await MediaAsync(syncer, "a"));
        Assert.False((await EditedAsync(admin, media)).GetProperty("ids").TryGetProperty("tmdb", out var none));

        await syncer.FullAsync(syncer.Movie("a", "A", imdb, tmdb), syncer.Movie("b", "B", Imdb()));
        await DrainAsync();
        await ChangeAsync(admin, await MediaAsync(syncer, "b"), "id_taken", new { field = "imdb", value = imdb });
    }

    [Fact]
    public async Task Zapowiedz_dodana_recznie_laczy_sie_z_importem()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        var id = Imdb();
        var created = await admin.PostAsync("/api/admin/movies", new { title = "Zapowiedź", language = "pl", year = 2027, announcement = true, ids = new { imdb = id } });
        var media = created.Body.GetProperty("mediaId").GetGuid();
        Assert.Equal("id_taken", (await admin.PostAsync("/api/admin/movies", new { title = "Druga", ids = new { imdb = id } })).ErrorCode);
        Assert.True((await admin.GetAsync($"/api/movies/{media}")).Body.GetProperty("isAnnouncement").GetBoolean());
        Assert.Contains(media.ToString(), (await admin.GetAsync("/api/admin/movies?query=" + id)).Body.ToString());

        // Ukryty film wraca, gdy pojawi się na serwerze. Filmu z kopiami nie da się ukryć.
        await ChangeAsync(admin, media, null, new { field = "hidden", value = true });
        Assert.Equal(404, (await admin.GetAsync($"/api/movies/{media}")).Status);
        await syncer.FullAsync(syncer.Movie("a", "Z importu", id));
        await DrainAsync();
        Assert.Equal(media, await MediaAsync(syncer, "a"));
        var movie = (await admin.GetAsync($"/api/movies/{media}?lang=pl")).Body;
        Assert.Equal((false, "Zapowiedź"), (movie.GetProperty("isAnnouncement").GetBoolean(), movie.GetProperty("title").GetString()));
        await ChangeAsync(admin, media, "has_copies", new { field = "hidden", value = true });
        await UndoAsync(admin, media, "create", "has_copies");
    }

    [Fact]
    public async Task Wylaczone_dodawanie_kieruje_nowe_filmy_do_moderacji()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        string known = Imdb(), fresh = Imdb(), title = "Nowy " + Number();
        await syncer.FullAsync(syncer.Movie("a", "Znany", known));
        await DrainAsync();
        Assert.Equal(204, (await admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { autoAdd = false })).Status);
        await syncer.FullAsync(syncer.Movie("a", "Znany", known), syncer.Movie("b", title, fresh));
        await DrainAsync();
        Assert.Equal("a:ok b:new_film", await CopiesAsync(syncer, "a", "b"));
        Assert.Equal(0, await CountMediaAsync(fresh));
        await DecideAsync(admin, syncer, Key(await GroupAsync(admin, syncer, title)), "create", new { title, language = "pl", ids = new { imdb = fresh } });
        await admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { autoAdd = true });
        await syncer.FullAsync(syncer.Movie("a", "Znany", known), syncer.Movie("b", title, fresh));
        await DrainAsync();
        Assert.Equal("a:ok b:ok", await CopiesAsync(syncer, "a", "b"));
        Assert.Equal(1, await CountMediaAsync(fresh));
    }

    [Fact]
    public async Task Moderowanie_to_osobne_uprawnienie()
    {
        using var api = new TestApi(database);
        var admin = await api.AdminAsync();
        Assert.True((await admin.GetAsync("/api/session")).Body.GetProperty("user").GetProperty("canModerate").GetBoolean());
        await database.RunAsync(DbRole.Identity, $"""
            INSERT INTO identity.users (user_id, email, email_normalized, password_hash)
            SELECT gen_random_uuid(), 'zwykly@example.test', 'zwykly@example.test', password_hash
            FROM identity.users WHERE email = '{TestApi.AdminEmail}' ON CONFLICT DO NOTHING
            """);
        var viewer = api.NewBrowser();
        await viewer.LoginAsync("zwykly@example.test", TestApi.AdminPassword);
        Assert.False((await viewer.GetAsync("/api/session")).Body.GetProperty("user").GetProperty("canModerate").GetBoolean());
        foreach (var path in new[] { "moderation", "history", "movies?query=a", $"movies/{Guid.NewGuid()}" })
        {
            Assert.Equal(403, (await viewer.GetAsync("/api/admin/" + path)).Status);
            Assert.Equal(401, (await api.NewBrowser().GetAsync("/api/admin/" + path)).Status);
        }

        foreach (var path in new[] { "moderation/decisions", "movies", $"movies/{Guid.NewGuid()}/changes", $"history/{Guid.NewGuid()}/undo" })
            Assert.Equal(403, (await viewer.PostAsync("/api/admin/" + path, new { })).Status);

        // Moderator może moderować, ale nie dostaje praw głównego administratora.
        var authorization = api.Services.GetRequiredService<IAuthorizationService>();
        async Task<(bool, bool)> RightsAsync(params string[] roles)
        {
            var user = new ClaimsPrincipal(new ClaimsIdentity(roles.Select(role => new Claim(ClaimTypes.Role, role)), "test"));
            return ((await authorization.AuthorizeAsync(user, SessionAuthentication.ModerateCatalog)).Succeeded,
                (await authorization.AuthorizeAsync(user, SessionAuthentication.MainAdmin)).Succeeded);
        }

        Assert.Equal((true, false), await RightsAsync(SessionAuthentication.Moderator));
        Assert.Equal((true, true), await RightsAsync(SessionAuthentication.MainAdmin));
        Assert.Equal((false, false), await RightsAsync());
        await database.AssertDeniedAsync(DbRole.Search, "SELECT count(*) FROM catalog.history");
        await database.AssertDeniedAsync(DbRole.Search, "SELECT count(*) FROM availability.decisions");
    }

    [Fact]
    public async Task Sprzatanie_usuwa_tylko_niepotrzebne_stare_okladki()
    {
        string used = "u" + Number(), old = "o" + Number(), fresh = "f" + Number(), previous = "p" + Number();
        await database.RunAsync(DbRole.Catalog, $$"""
            INSERT INTO catalog.covers (sha256, data, created_at) VALUES ('{{used}}', 'x', now() - interval '8 days'), ('{{old}}', 'x', now() - interval '8 days'),
                ('{{previous}}', 'x', now() - interval '8 days'), ('{{fresh}}', 'x', now() - interval '6 days');
            INSERT INTO catalog.media (media_id, type, cover_sha256, hidden_at) VALUES (gen_random_uuid(), 'movie', '{{used}}', now());
            INSERT INTO catalog.history (batch_id, action, field, old) VALUES (gen_random_uuid(), 'edit', 'cover', jsonb_build_object('value', jsonb_build_object('sha256', '{{previous}}')));
            """);
        await using var source = NpgsqlDataSource.Create(database.ConnectionString(DbRole.Catalog));
        await new CoverStore(source).DeleteUnusedAsync(Token);
        async Task<object?> ExistsAsync(string sha) => await database.RunAsync(DbRole.Catalog, $"SELECT EXISTS (SELECT FROM catalog.covers WHERE sha256 = '{sha}')");
        Assert.Equal((true, false, true, true), (await ExistsAsync(used), await ExistsAsync(old), await ExistsAsync(fresh), await ExistsAsync(previous)));
    }
}
