using System.Text.Json;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Tytuł dodany przez portal jest niewidoczny, dopóki nie ma odpowiedzi TMDB i plakatu.</summary>
public sealed partial class VodTests
{
    private async Task<string> HiddenAsync() => (await StateAsync()).GetProperty("hidden") is { ValueKind: JsonValueKind.Object } hidden
        ? string.Join(' ', hidden.EnumerateObject().Where(reason => reason.Value.GetInt32() > 0).Select(reason => $"{reason.Name}:{reason.Value.GetInt32()}")) : "-";

    /// <summary>Wszystkie miejsca, w których widać tytuły z katalogu.</summary>
    private static async Task<string> EverywhereAsync(Browser browser) => string.Join('\n', await Task.WhenAll(new[]
    {
        "/api/movies?lang=pl&type=all", "/api/movies?lang=pl&type=all&q=drugi", "/api/movies/suggest?lang=pl&q=drugi", "/api/movies/suggest?lang=pl&q=dru", "/api/home?lang=pl", $"/api/calendar?from={Day(0)}&to={Day(60)}&lang=pl",
        "/api/notices?lang=pl", "/api/people/6384?lang=pl", "/api/suggestions?lang=pl", "/api/tracking?lang=pl",
    }.Select(async path => (await browser.GetAsync(path)).Body.GetRawText())));

    [Fact]
    public async Task Czesc_kolekcji_czeka_na_TMDB_i_plakat_a_na_stronie_kolekcji_jest_od_razu()
    {
        _answers["/3/movie/1"] = (200, Full(1, "Pierwszy", "First", collection: 7));
        _answers["/3/movie/2"] = (200, Full(2, "Drugi", "Second", Day(20), poster: "/dwa.jpg", collection: 7));
        AnswerCollection(7, (1, "Pierwszy", "1999-03-30"), (2, "Drugi", Day(20)));
        await ImportSeenAsync(_syncer.Movie("a", "Pierwszy", tmdb: "1"));
        await EnableAsync();
        await DrainAsync();
        while (await _details.ProcessNextAsync(Cancel))
        {
        }

        var (ola, id) = await ViewerAsync(_syncer);
        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Put, "/api/tracking", new { collectionId = 7 })).Status);
        await UserSqlAsync("UPDATE user_data.tracks SET created_at = now() - interval '9 days'");
        async Task WaitsAsync(string why)
        {
            Assert.Equal(why, await HiddenAsync());
            Assert.Equal("Pierwszy", await NamesAsync(ola));
            // Administrator w filtrze „nie ma na serwerach” też go jeszcze nie widzi.
            Assert.Equal("", await NamesAsync(_admin, "absent=any"));
            Assert.Equal(1, Int((await ola.GetAsync("/api/movies/filters?type=movie&types=true")).Body.GetProperty("types"), "movie"));
            await UserSqlAsync($"DELETE FROM user_data.notices; INSERT INTO user_data.notices (user_id, kind, media_id, batch) SELECT '{id}', 'premiere', '{await SqlAsync("SELECT media_id FROM catalog.media WHERE from_tmdb")}', gen_random_uuid()");
            Assert.DoesNotContain("Drugi", await EverywhereAsync(ola));
            Assert.Equal(404, (await ola.GetAsync($"/api/movies/{await SqlAsync("SELECT media_id FROM catalog.media WHERE from_tmdb")}?lang=pl")).Status);
            var part = Items((await ola.GetAsync("/api/collections/7?lang=pl")).Body, "parts").Single(part => part.GetProperty("title").GetString() == "Drugi");
            Assert.Equal(JsonValueKind.Null, part.GetProperty("movie").ValueKind);
        }

        await WaitsAsync("total:1 answer:1");
        await DrainAsync();
        await WaitsAsync("total:1 poster:1");
        // Plakatu nie da się pobrać. To nie znaczy, że go nie ma, więc tytuł czeka, a portal próbuje dalej.
        _images["dwa.jpg"] = (503, []);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            await SqlAsync("UPDATE catalog.media SET poster_next_at = now() WHERE from_tmdb");
            await _missingPosters.ProcessNextAsync(Cancel);
        }

        await WaitsAsync("total:1 noPoster:1");
        Assert.InRange((double)(await SqlAsync("SELECT extract(epoch FROM poster_next_at - now())::float8 / 3600 FROM catalog.media WHERE from_tmdb"))!, 23, 24);
        // Wyłączenie i włączenie TMDB nie jest sposobem na wyjście z kwarantanny.
        Assert.Equal(204, (await SaveAsync(false)).Status);
        Assert.Equal("-", await HiddenAsync());
        Assert.Equal(204, (await SaveAsync()).Status);
        await WaitsAsync("total:1 noPoster:1");

        _images["dwa.jpg"] = (200, Image(342, 513));
        await SqlAsync("UPDATE catalog.media SET poster_next_at = now() WHERE from_tmdb");
        await DrainDetailsAsync();
        Assert.Equal("", await HiddenAsync());
        Assert.Equal("Drugi, Pierwszy", await NamesAsync(ola));
        Assert.StartsWith("/api/covers/", (await TilesAsync(ola, "q=drugi")).Single().GetProperty("coverUrl").GetString());
        // Tytuł, który już było widać, nie wraca do kwarantanny, także bez plakatu.
        await SqlAsync("UPDATE catalog.media SET cover_sha256 = NULL, poster_at = NULL WHERE from_tmdb");
        await AgeAsync("next_check_at = now() - interval '1 second'");
        await DrainAsync();
        Assert.Equal("Drugi, Pierwszy", await NamesAsync(ola));
        Assert.Equal(204, (await SaveAsync(false)).Status);
        Assert.Equal("Pierwszy", await NamesAsync(ola));
        Assert.Equal(204, (await SaveAsync()).Status);
        Assert.Equal("Drugi, Pierwszy", await NamesAsync(ola));
    }

    [Theory]
    // TMDB nie ma plakatu, plakat zniknął z serwera obrazów albo nie jest obrazem: na pewno go nie będzie.
    [InlineData(null, 0)]
    [InlineData("/dwa.jpg", 404)]
    [InlineData("/dwa.jpg", 200)]
    public async Task Pewny_brak_plakatu_to_tez_komplet(string? poster, int status)
    {
        _answers["/3/movie/1"] = (200, Full(1, "Pierwszy", "First", collection: 7));
        _answers["/3/movie/2"] = (200, Full(2, "Drugi", "Second", poster: poster, collection: 7));
        if (status > 0) _images["dwa.jpg"] = (status, "nic"u8.ToArray());
        AnswerCollection(7, (1, "Pierwszy", "1999-03-30"), (2, "Drugi", "1999-03-30"));
        await ImportSeenAsync(_syncer.Movie("a", "Pierwszy", tmdb: "1"));
        await EnableAsync();
        await DrainAsync();
        await DrainDetailsAsync();
        Assert.Equal("Pierwszy", await NamesAsync(_admin));
        await DrainAsync();
        await DrainDetailsAsync();
        Assert.Equal("Drugi, Pierwszy", await NamesAsync(_admin));
    }

    [Fact]
    public async Task Tytul_z_dziela_czeka_a_prosba_sledzenie_i_serwer_pokazuja_go_od_razu()
    {
        _things["Q10"] = new("Książka", "book");
        _things["Q11"] = new("Pierwszy", BasedOn: ["Q10"], Tmdb: "1", Year: 2001);
        for (var id = 2; id <= 5; id++)
        {
            _things[$"Q1{id}"] = new($"Drugi {id}", BasedOn: ["Q10"], Tmdb: $"{id}", Year: 2000 + id);
            _answers[$"/3/movie/{id}"] = (200, Full(id, $"Drugi {id}", $"Second {id}", poster: $"/p{id}.jpg"));
        }

        _answers["/3/movie/2?pl-PL"] = (200, """{"id":2,"title":"Drugi 2","original_title":"Second 2","release_date":"2002-01-01"}""");
        await ImportSeenAsync(_syncer.Movie("a", "Pierwszy", tmdb: "1", year: 2001));
        await EnableAsync();
        await DrainAsync();
        await AskWikidataAsync();
        var (ola, _) = await ViewerAsync(_syncer);
        Assert.Equal(("Pierwszy", "total:4 answer:4"), (await NamesAsync(ola), await HiddenAsync()));
        var parts = Items(await WorkAsync(ola, "Książka"), "parts");
        Assert.Equal(["Drugi 5 missing True", "Drugi 4 missing True", "Drugi 3 missing True", "Drugi 2 missing True", "Pierwszy here False"],
            parts.Select(part => $"{part.GetProperty("title")} {part.GetProperty("state")} {part.GetProperty("movie").ValueKind == JsonValueKind.Null}"));

        await AskForAsync(ola, 2);
        Assert.Equal("Drugi 2, Pierwszy", await NamesAsync(ola));
        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Put, "/api/tracking", new { workItem = parts[2].GetProperty("itemId").GetInt32() })).Status);
        Assert.Equal("Drugi 2, Drugi 3, Pierwszy", await NamesAsync(ola));
        await ChangeAsync(_syncer, _syncer.Movie("b", "Nazwa z serwera", tmdb: "4"));
        Assert.Equal("Drugi 2, Drugi 3, Nazwa z serwera, Pierwszy", await NamesAsync(ola));
        Assert.Equal("total:1 answer:1", await HiddenAsync());
        // Moderator może go pokazać sam.
        var last = await SqlAsync("SELECT media_id FROM catalog.media WHERE incomplete");
        Assert.Equal(204, (await _admin.PostAsync($"/api/admin/movies/{last}/changes", new { changes = new[] { new { field = "hidden", value = true } } })).Status);
        await DrainAsync();
        Assert.DoesNotContain("Drugi 5", await NamesAsync(ola));
        Assert.Equal("", await HiddenAsync());
    }

    [Fact]
    public async Task Znaleziona_premiera_nie_trafia_do_kalendarza_bez_plakatu()
    {
        Upcoming(10, "Drugi", 50, Day(20), ("PL", 3, Day(20)));
        var answer = System.Text.Json.Nodes.JsonNode.Parse(_answers["/3/movie/10"].Body)!;
        answer["poster_path"] = "/dwa.jpg";
        _answers["/3/movie/10"] = (200, answer.ToJsonString());
        _images["dwa.jpg"] = (200, Image(342, 513));
        await StartAsync();
        await SearchPremieresAsync();
        Assert.Equal(("Mam to", "total:1 poster:1"), (await NamesAsync(_admin), await HiddenAsync()));
        Assert.DoesNotContain("Drugi", await EverywhereAsync(_admin));
        await DrainDetailsAsync();
        Assert.Equal("Drugi, Mam to", await NamesAsync(_admin));
        Assert.Contains("Drugi", (await _admin.GetAsync($"/api/calendar?from={Day(0)}&to={Day(60)}&lang=pl")).Body.GetRawText());
    }

    [Theory]
    [InlineData(false)]
    // Część instalacji miała 0053 przed 0052, więc kolejność nie może mieć znaczenia.
    [InlineData(true)]
    public async Task Po_aktualizacji_z_0051_nic_nie_znika(bool hasNext)
    {
        const string next = "Filmodex.Migrations.Scripts.Main.0053_szybsze_nowosci.sql";
        using var script = new StreamReader(typeof(Filmodex.Migrations.MigrationRunner).Assembly.GetManifestResourceStream(next)!);
        var applied = hasNext ? $"{await script.ReadToEndAsync(Cancel)}; INSERT INTO migrations.applied (scriptname, applied) VALUES ('{next}', now());" : "";
        // Pełna baza: tytuły z serwerów i dodane przez portal, także takie, które nie mają jeszcze odpowiedzi TMDB ani plakatu.
        await UpgradeAsync(51, applied + """
            INSERT INTO catalog.media (media_id, type, year, original_title, from_tmdb, added_by, tmdb_at, poster_path, poster_next_at)
            SELECT md5('t' || n)::uuid, 'movie', 2000, CASE WHEN n % 3 = 0 THEN 'Original ' || n END, n % 5 > 1, CASE n % 5 WHEN 2 THEN 'collection' WHEN 3 THEN 'work' WHEN 4 THEN 'premiere' END,
                CASE WHEN n % 5 > 1 THEN now() END, CASE WHEN n % 5 > 2 THEN '/x.jpg' END, CASE WHEN n % 5 = 4 THEN now() END FROM generate_series(1, 5000) n;
            INSERT INTO catalog.media_titles (media_id, language, title, source) SELECT md5('t' || n)::uuid, CASE WHEN n % 7 = 0 THEN 'und' ELSE 'pl' END, 'Tytuł ' || n, CASE WHEN n % 5 > 1 THEN 'tmdb' ELSE 'import' END FROM generate_series(1, 5000) n;
            INSERT INTO catalog.external_ids (type, provider, value, media_id) SELECT 'movie', 'tmdb', n::text, md5('t' || n)::uuid FROM generate_series(1, 5000) n;
            UPDATE catalog.vod_settings SET enabled = true;
            UPDATE catalog.media SET hidden_at = now() WHERE media_id = md5('t10')::uuid;
            """);
        Assert.Equal((4999, "Tytuł 1"), (await CountAsync("type=all&lang=pl"), (await TilesAsync(_admin, "q=tytuł 1")).First().GetProperty("title").GetString()));
        Assert.Equal((0L, 5000L), (await SqlAsync("SELECT count(*) FROM catalog.media WHERE incomplete"), await SqlAsync("SELECT count(*) FROM catalog.shown_titles")));
        await TidyAsync();
        await SqlAsync("SELECT catalog.complete_titles(NULL)");
        // Porządki usuwają tylko powiązane tytuły bez żadnej kolekcji, tak jak przed aktualizacją. Żaden nie trafia do ukrytych.
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM catalog.media WHERE hidden_at IS NOT NULL"));
    }
}
