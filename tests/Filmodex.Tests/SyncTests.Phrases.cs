using System.Text.Json;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Wyszukiwanie „po swojemu” na prawdziwej bazie: tytuły z katalogu, opisy, odcinki i prywatne wyszukiwania.</summary>
public partial class SyncTests
{
    private static object Described(Syncer syncer, string copy, string title, string overview, string? character = null, string? actor = null, int year = 2000, string? imdb = null, string? tmdb = null) => new
    {
        copyId = Syncer.CopyId(copy), libraryId = syncer.Library, type = "movie", title, metadataLanguage = "pl", year, providerIds = new { imdb = imdb ?? Imdb(), tmdb },
        extended = new { overview, genres = new[] { "Horror" }, people = actor is null ? [] : new[] { new { name = actor, role = "actor", character } } },
        technical = new { width = 1920, height = 1080 },
    };

    private static async Task<string[]> ReasonsAsync(Browser browser, string text, string query = "&type=all")
    {
        var reply = await browser.GetAsync($"/api/movies?lang=pl&q={Uri.EscapeDataString(text)}{query}");
        Assert.True(reply.Status == 200, $"{text}: {reply.Status}");
        return [.. reply.Body.GetProperty("movies").EnumerateArray().Select(movie => movie.GetProperty("title").GetString() + (movie.GetProperty("reason") is { ValueKind: JsonValueKind.Object } reason
            ? $" [{reason.GetProperty("kind").GetString()}: {reason.GetProperty("text").GetString()}]" : ""))];
    }

    private static async Task<JsonElement> PhraseAsync(Browser browser, string text)
    {
        var reply = await browser.GetAsync("/api/movies/phrase?q=" + Uri.EscapeDataString(text));
        Assert.True(reply.Status == 200, $"{text}: {reply.Status} {reply.Body}");
        return reply.Body;
    }

    [Fact]
    public async Task Slowa_pasuja_tez_do_opisu_postaci_i_numeru_ale_tytul_jest_pierwszy()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        await admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { fields = AllFields });
        var (tag, name, imdb, tmdb) = (Word(), Word(), Imdb(), Number());
        await syncer.FullAsync(
            Described(syncer, "1", $"Zwykły {Word()}", $"Opowieść o {tag}ach w kosmosie."),
            Described(syncer, "2", $"Drugi {tag}", "Bez związku.", imdb: imdb, tmdb: tmdb),
            Described(syncer, "3", $"Trzeci {Word()}", "Nic.", $"Kapitan {tag}", $"Jan {name}"));
        await DrainAsync();
        var movies = await ReasonsAsync(admin, tag);
        Assert.Equal(3, movies.Length);
        Assert.Equal($"Drugi {tag}", movies[0]);
        Assert.EndsWith($"[character: Kapitan {tag} (Jan {name})]", movies[1]);
        Assert.EndsWith($"[overview: Opowieść o {tag}ach w kosmosie.]", movies[2]);
        // Odmiana nazwiska i słowa rozrzucone po różnych polach.
        Assert.EndsWith($"[person: Jan {name}]", Assert.Single(await ReasonsAsync(admin, $"{name}em")));
        Assert.EndsWith($"[mixed: Jan {name}]", Assert.Single(await ReasonsAsync(admin, $"{name} kapitan nic")));
        foreach (var text in new[] { imdb, $"https://www.imdb.com/title/{imdb}/?ref_=x", $"tmdb {tmdb}", $"https://www.themoviedb.org/movie/{tmdb}-cos" })
            Assert.StartsWith($"Drugi {tag} [id: ", Assert.Single(await ReasonsAsync(admin, text)));
        Assert.StartsWith($"Drugi {tag} [id: ", (await ReasonsAsync(admin, tmdb))[^1]);
        // Podpowiedzi szukają tylko w tytułach, osobach i po numerze.
        Assert.Equal(1, Count((await admin.GetAsync($"/api/movies/suggest?lang=pl&q={tag}")).Body, "total"));
        Assert.Equal($"IMDB {imdb}", (await admin.GetAsync($"/api/movies/suggest?lang=pl&q={imdb}")).Body.GetProperty("movies")[0].GetProperty("person").GetString());
        Assert.Equal(400, (await admin.GetAsync("/api/movies?q=" + new string('a', 301))).Status);
    }

    [Fact]
    public async Task Tytul_odcinka_widzi_tylko_osoba_z_dostepem_i_prowadzi_do_sezonu()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        var tag = Word();
        await syncer.ChangesAsync(syncer.NextRevision(), [Series(syncer, "s", $"Serial {Word()}", tmdb: Number()), Episode(syncer, "o1", "s", number: 1, title: "Odcinek 1"), Episode(syncer, "o2", "s", number: 2, title: $"Powrót {tag}")]);
        await DrainAsync();
        var (viewer, _) = await ViewerAsync(api, syncer);
        var found = (await viewer.GetAsync($"/api/movies?lang=pl&type=all&q={tag}")).Body.GetProperty("movies").EnumerateArray().Single().GetProperty("reason");
        Assert.Equal(("episode", $"Powrót {tag}", 1), (found.GetProperty("kind").GetString(), found.GetProperty("text").GetString(), Count(found, "season")));
        var (stranger, _) = await ViewerAsync(api);
        Assert.Empty(await ReasonsAsync(stranger, tag));
    }

    [Fact]
    public async Task Fraza_zna_tytuly_z_katalogu_a_pusty_wynik_mowi_co_zdjac()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        await admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { fields = AllFields });
        var tag = Word();
        await syncer.FullAsync(Described(syncer, "1", $"Francuski {tag}", "Nic.", year: 1971), Described(syncer, "2", "Horrorek", "Nic."), Described(syncer, "3", "1899", "Nic."));
        await DrainAsync();
        var title = await PhraseAsync(admin, $"francuski {tag} 4k");
        Assert.Equal(($"francuski {tag}", "{\"resolution\":[\"4K\"]}"), (title.GetProperty("title").GetString(), title.GetProperty("filters").ToString()));
        Assert.Contains("\"country\":[\"FR\"]", title.GetProperty("other").GetProperty("filters").ToString());
        Assert.Equal("1899", (await PhraseAsync(admin, "1899")).GetProperty("title").GetString());
        Assert.Equal("{\"from\":[\"1897\"],\"to\":[\"1897\"]}", (await PhraseAsync(admin, "1897")).GetProperty("filters").ToString());
        // „horrorek” jest w tytule, więc nie jest literówką.
        Assert.Equal("[]", (await PhraseAsync(admin, "horrorek")).GetProperty("corrected").ToString());
        foreach (var strange in new[] { "%_\\'\"", "''';--", "ＦＵＬＬ ＨＤ", "\u0000a", new string('ą', 300), "((((" }) await PhraseAsync(admin, strange);
        Assert.Equal(400, (await admin.GetAsync("/api/movies/phrase?q=" + new string('a', 301))).Status);
        Assert.Equal(401, (await api.NewBrowser().GetAsync("/api/movies/phrase?q=a")).Status);

        // Film jest, ale nie w 4K i nie z tego roku.
        var rescue = (await admin.GetAsync($"/api/movies/rescue?lang=pl&type=all&q={tag}&resolution=4K")).Body;
        var remove = rescue.GetProperty("remove").EnumerateArray().Select(item => $"{item.GetProperty("names")[0].GetString()} {Count(item, "count")}").ToArray();
        Assert.Contains("resolution 1", remove);
        Assert.Contains(rescue.GetProperty("similar").EnumerateArray(), movie => movie.GetProperty("title").GetString() == $"Francuski {tag}");
        Assert.Equal(["Francuski " + tag], await TitlesAsync(admin, $"q={tag}&type=all"));
    }

    [Fact]
    public async Task Jezyk_dzwieku_albo_napisow_to_jeden_filtr_a_czas_ma_tez_dolna_granice()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        await admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { fields = AllFields });
        var tag = Word();
        await syncer.FullAsync(
            Film(syncer, "1", $"A {tag}", Imdb(), audio: ["swe"], runtime: 90), Film(syncer, "2", $"B {tag}", Imdb(), audio: ["eng"], subtitles: ["swe"], runtime: 130),
            Film(syncer, "3", $"C {tag}", Imdb(), audio: ["eng"], runtime: 150));
        await DrainAsync();
        var (viewer, _) = await ViewerAsync(api, syncer);
        Assert.Equal([$"A {tag}", $"B {tag}"], await TitlesAsync(viewer, $"q={tag}&language=swe&sort=title"));
        Assert.Equal([$"B {tag}"], await TitlesAsync(viewer, $"q={tag}&language=swe&runtimeFrom=120"));
        // Liczniki innych filtrów też to uwzględniają.
        var options = (await viewer.GetAsync($"/api/movies/filters?lang=pl&q={tag}&language=swe")).Body;
        Assert.Equal(2, Count(options.GetProperty("resolutions").EnumerateArray().Single(row => row.GetProperty("value").GetString() == "1080p"), "count"));
    }

    [Fact]
    public async Task Zapisane_i_ostatnie_wyszukiwania_widzi_tylko_wlasciciel()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        var (one, userId) = await ViewerAsync(api, syncer);
        Task<Reply> SaveAsync(string phrase, string? name = null) => one.SendAsync(HttpMethod.Post, "/api/searches", new { query = "genre=horror", phrase, name });
        for (var number = 0; number < 12; number++) Assert.Equal(204, (await SaveAsync($"fraza {number}")).Status);
        Assert.Equal(204, (await SaveAsync("fraza 5")).Status);
        Assert.Equal(204, (await SaveAsync("horror", "Na wieczór")).Status);
        Assert.Equal(204, (await SaveAsync("horror nowy", "Na wieczór")).Status);
        Assert.Equal(400, (await SaveAsync("x", new string('a', 61))).Status);
        var list = (await one.GetAsync("/api/searches")).Body;
        Assert.Equal((10, "fraza 5"), (list.GetProperty("recent").GetArrayLength(), list.GetProperty("recent")[0].GetProperty("phrase").GetString()));
        var saved = list.GetProperty("saved").EnumerateArray().Single();
        Assert.Equal("horror nowy", saved.GetProperty("phrase").GetString());

        // Administrator nie widzi cudzych i nie może ich usunąć, także znając numer. W dzienniku nic nie ma.
        Assert.DoesNotContain("fraza 5", (await admin.GetAsync("/api/searches")).Body.ToString());
        await admin.SendAsync(HttpMethod.Delete, $"/api/searches/{saved.GetProperty("id").GetString()}", new { });
        Assert.Single((await one.GetAsync("/api/searches")).Body.GetProperty("saved").EnumerateArray());
        Assert.Equal(0L, await database.RunAsync(DbRole.Identity, $"SELECT count(*) FROM identity.audit WHERE (actor_id = '{userId}' OR subject_id = '{userId}') AND (action LIKE '%search%' OR details::text LIKE '%fraza%')"));
        await database.AssertDeniedAsync(DbRole.Identity, "SELECT * FROM user_data.searches");
        await database.AssertDeniedAsync(DbRole.Search, "SELECT * FROM user_data.searches");

        Assert.Equal(204, (await one.SendAsync(HttpMethod.Delete, "/api/searches/recent", new { })).Status);
        list = (await one.GetAsync("/api/searches")).Body;
        Assert.Equal((0, 1), (list.GetProperty("recent").GetArrayLength(), list.GetProperty("saved").GetArrayLength()));
        Assert.Equal(204, (await one.SendAsync(HttpMethod.Delete, $"/api/searches/{saved.GetProperty("id").GetString()}", new { })).Status);
        Assert.Equal(0L, await database.RunAsync(DbRole.UserData, $"SELECT count(*) FROM user_data.searches WHERE user_id = '{userId}'"));
    }
}
