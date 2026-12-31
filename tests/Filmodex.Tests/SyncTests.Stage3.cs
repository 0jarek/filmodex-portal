using System.Security.Cryptography;
using System.Text.Json;
using Filmodex.Data;
using SkiaSharp;

namespace Filmodex.Tests;

/// <summary>Zmiany przyrostowe, okładki i zakres importu.</summary>
public partial class SyncTests
{
    private static readonly string[] AllFields = ["descriptions", "genres", "countries", "people", "runtime", "ageRating", "ratings"];

    private static byte[] Image(SKEncodedImageFormat format, int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(new SKColor((uint)RandomNumberGenerator.GetInt32(int.MaxValue) | 0xFF000000));
        using var data = bitmap.Encode(format, 90);
        return data.ToArray();
    }

    private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private static Task<Reply> UploadAsync(TestApi api, Syncer syncer, byte[] data, string? hash = null) =>
        syncer.Plugin.SendAsync(api, HttpMethod.Put, $"/api/plugin/v1/covers/{hash ?? Hash(data)}", data);

    private static async Task<string[]> MissingAsync(TestApi api, Syncer syncer) =>
        [.. (await syncer.Plugin.StatusAsync(api)).Body.GetProperty("missingCovers").EnumerateArray().Select(sha => sha.GetString()!)];

    [Fact]
    public async Task Zmiany_dodaja_usuwaja_i_przywracaja_kopie()
    {
        var (api, _, syncer) = await StartAsync();
        using var __ = api;
        string a = Imdb(), b = Imdb();
        await syncer.ChangesAsync(5, [syncer.Movie("a", "A", a), syncer.Movie("b", "B", b)]);
        await syncer.ChangesAsync(6, [], "a");
        await DrainAsync();
        Assert.Equal("a:removed b:ok", await CopiesAsync(syncer, "a", "b"));
        Assert.Equal(6, (await syncer.Plugin.StatusAsync(api)).Body.GetProperty("lastRevision").GetInt64());

        // Starsze zmiany nie cofają nowszych, a wyższa rewizja przywraca kopię.
        var old = await syncer.ChangesAsync(4, [syncer.Movie("a", "A", a)], "b");
        await DrainAsync();
        Assert.Equal("a:removed b:ok", await CopiesAsync(syncer, "a", "b"));
        Assert.Equal(2, (await syncer.JobAsync(old)).GetProperty("counts").GetProperty("outdated").GetInt32());
        await syncer.ChangesAsync(7, [syncer.Movie("a", "A", a)]);
        await DrainAsync();
        Assert.Equal("a:ok b:ok", await CopiesAsync(syncer, "a", "b"));

        // Ponowienie po późniejszym usunięciu niczego nie przywraca.
        var body = new { changeId = Guid.NewGuid(), revision = 8, upserts = new[] { syncer.Movie("a", "A", a) }, removedCopyIds = new[] { "zle" } };
        var job = await syncer.SendOkAsync(Syncer.Post, "/sync/changes", body);
        await syncer.ChangesAsync(9, [], "a");
        await DrainAsync();
        Assert.Equal(job, await syncer.SendOkAsync(Syncer.Post, "/sync/changes", body));
        await DrainAsync();
        Assert.Equal("a:removed b:ok", await CopiesAsync(syncer, "a", "b"));
        Assert.Equal(1, (await syncer.JobAsync(job)).GetProperty("counts").GetProperty("skipped").GetProperty("invalid_copy_id").GetInt32());

        Assert.Equal("content_mismatch", (await syncer.SendAsync(Syncer.Post, "/sync/changes",
            new { body.changeId, revision = 8, upserts = Array.Empty<object>(), removedCopyIds = Array.Empty<string>() })).ErrorCode);
        Assert.Equal(422, (await syncer.SendAsync(Syncer.Post, "/sync/changes", new { body.changeId, revision = 8, upserts = Array.Empty<object>() })).Status);
        Assert.Equal("too_many_items", (await syncer.SendAsync(Syncer.Post, "/sync/changes",
            new { changeId = Guid.NewGuid(), revision = 9, upserts = new int[150], removedCopyIds = new string[51] })).ErrorCode);
    }

    [Fact]
    public async Task Zadanie_zabijajace_workera_nie_blokuje_kolejki()
    {
        var (api, _, syncer) = await StartAsync();
        using var __ = api;
        await DrainAsync();
        var poison = await syncer.ChangesAsync(5, [syncer.Movie("a", "A", Imdb())]);
        await syncer.ChangesAsync(6, [syncer.Movie("b", "B", Imdb())]);

        // Przerwanie, po którym worker niczego nie zapisuje, jak przy zabitym procesie.
        var killed = 0;
        var crashing = Processor(() => { killed++; throw new OperationCanceledException(); });
        for (var round = 0; round < 8; round++)
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() => crashing.ProcessNextAsync(Token));
            await database.RunAsync(DbRole.Availability, "UPDATE availability.sync_jobs SET next_attempt_at = now()");
        }

        await DrainAsync();
        Assert.Equal(8, killed);
        var job = await syncer.JobAsync(poison);
        Assert.Equal(("failed", "internal_error"), (job.GetProperty("status").GetString(), job.GetProperty("error").GetString()));
        Assert.Equal("a:none b:ok", await CopiesAsync(syncer, "a", "b"));
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg)]
    [InlineData(SKEncodedImageFormat.Png)]
    [InlineData(SKEncodedImageFormat.Webp)]
    public async Task Okladka_przechodzi_od_pluginu_do_zalogowanego(SKEncodedImageFormat format)
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        var image = Image(format, 1000, 1500);
        await syncer.ChangesAsync(5, [syncer.Movie("a", "A", Imdb(), cover: Hash(image)), syncer.Movie("bez", "Bez ID", cover: Hash([1]))]);
        await DrainAsync();
        // O okładkę pozycji czekającej na moderację portal nie prosi.
        Assert.Equal([Hash(image)], await MissingAsync(api, syncer));
        var path = $"/api/movies/{await MediaAsync(syncer, "a")}";
        Assert.Equal(JsonValueKind.Null, (await admin.GetAsync(path)).Body.GetProperty("coverUrl").ValueKind);

        Assert.Equal(204, (await UploadAsync(api, syncer, image)).Status);
        Assert.Equal(204, (await UploadAsync(api, syncer, image)).Status);
        Assert.Empty(await MissingAsync(api, syncer));
        var url = (await admin.GetAsync(path)).Body.GetProperty("coverUrl").GetString()!;
        List<string> listed = [];
        for (var page = 1; (await admin.GetAsync($"/api/movies?page={page}")).Body.GetProperty("movies") is var movies && movies.GetArrayLength() > 0; page++)
            listed.AddRange(movies.EnumerateArray().Select(movie => movie.GetProperty("coverUrl").GetString()).OfType<string>());
        Assert.Contains(url, listed);

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(api.Address, url));
        request.Headers.Add("Cookie", $"{Api.Accounts.SessionStore.CookieName}={admin.Cookie}");
        using var response = await api.Http.SendAsync(request, Token);
        Assert.Equal("image/webp", response.Content.Headers.ContentType!.MediaType);
        using var stored = SKBitmap.Decode(await response.Content.ReadAsByteArrayAsync(Token));
        Assert.Equal((600, 900), (stored.Width, stored.Height));

        using var again = new HttpRequestMessage(HttpMethod.Get, new Uri(api.Address, url));
        again.Headers.Add("Cookie", $"{Api.Accounts.SessionStore.CookieName}={admin.Cookie}");
        again.Headers.IfNoneMatch.Add(response.Headers.ETag!);
        Assert.Equal(304, (int)(await api.Http.SendAsync(again, Token)).StatusCode);
        Assert.Equal(401, (await api.NewBrowser().GetAsync(url)).Status);
        Assert.Equal(404, (await admin.GetAsync("/api/covers/" + Hash([2]))).Status);
    }

    [Fact]
    public async Task Portal_odrzuca_zle_i_niezamowione_okladki()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        var good = Image(SKEncodedImageFormat.Jpeg, 300, 450);
        byte[][] invalid = ["<svg xmlns='http://www.w3.org/2000/svg'/>"u8.ToArray(), good[..(good.Length / 2)],
            Image(SKEncodedImageFormat.Png, 20, 30), Image(SKEncodedImageFormat.Png, 10_001, 60)];
        await syncer.ChangesAsync(5, [.. invalid.Select((data, index) => syncer.Movie($"{index}", "X", Imdb(), cover: Hash(data)))]);
        await DrainAsync();
        Assert.Equal(invalid.Length, (await MissingAsync(api, syncer)).Length);

        foreach (var data in invalid)
        {
            Assert.Equal((422, "invalid_cover"), Code(await UploadAsync(api, syncer, data)));
            Assert.Equal((422, "invalid_cover"), Code(await UploadAsync(api, syncer, data)));
        }

        Assert.Empty(await MissingAsync(api, syncer)); // O odrzucony plik nie prosimy ponownie.
        Assert.Equal((422, "cover_not_requested"), Code(await UploadAsync(api, syncer, good)));
        Assert.Equal((422, "cover_hash_mismatch"), Code(await UploadAsync(api, syncer, good, Hash(invalid[0]))));
        Assert.Equal((413, "payload_too_large"), Code(await UploadAsync(api, syncer, new byte[5 * 1024 * 1024 + 1])));

        // Inny serwer nie może wysłać okładki, o którą prosimy pierwszy, dopóki sam jej nie zgłosi.
        await syncer.ChangesAsync(6, [syncer.Movie("dobra", "Dobra", "tt7654321", cover: Hash(good))]);
        var other = await Syncer.CreateAsync(api, admin);
        await DrainAsync();
        Assert.Equal((422, "cover_not_requested"), Code(await UploadAsync(api, other, good)));
        await other.ChangesAsync(6, [other.Movie("dobra", "Dobra", "tt7654321", cover: Hash(good))]);
        await DrainAsync();
        Assert.Equal(204, (await UploadAsync(api, other, good)).Status);

        // Gdy portal ma już plik, inny serwer go nie podmieni.
        await syncer.ChangesAsync(7, [syncer.Movie("dobra", "Dobra", "tt7654321", cover: Hash(invalid[0]))]);
        await DrainAsync();
        Assert.EndsWith(Hash(good), (await admin.GetAsync($"/api/movies/{await MediaAsync(syncer, "dobra")}")).Body.GetProperty("coverUrl").GetString());

        static (int, string?) Code(Reply reply) => (reply.Status, reply.ErrorCode);
    }

    [Fact]
    public async Task Zakres_importu_wlacza_i_zatrzymuje_pola_ale_nie_kasuje_danych()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        const string settings = "/api/admin/import-settings";
        static object Extended(string overview, params string[] genres) => new
        {
            overview, genres, countries = new[] { "Poland" }, runtimeMinutes = 120, ageRating = "PL-12", communityRating = 7.5,
            people = new[] { new { name = "Anna Nowak", role = "director", character = (string?)null } },
        };
        async Task<JsonElement> MovieAsync(string language) =>
            (await admin.GetAsync($"/api/movies/{await MediaAsync(syncer, "a")}?lang={language}")).Body;

        var id = Imdb();
        Assert.Equal(0, (await syncer.Plugin.StatusAsync(api)).Body.GetProperty("fields").GetArrayLength());
        await syncer.ChangesAsync(5, [syncer.Movie("a", "A", id, extended: Extended("Opis", "Dramat"))]);
        await DrainAsync();
        Assert.Equal(JsonValueKind.Null, (await MovieAsync("pl")).GetProperty("overview").ValueKind);

        Assert.Equal(422, (await admin.SendAsync(HttpMethod.Put, settings, new { fields = new[] { "haslo" } })).Status);
        Assert.Equal(401, (await api.NewBrowser().GetAsync(settings)).Status);
        Assert.Equal(204, (await admin.SendAsync(HttpMethod.Put, settings, new { fields = AllFields.Reverse() })).Status);
        Assert.Equal(AllFields, (await syncer.Plugin.StatusAsync(api)).Body.GetProperty("fields").EnumerateArray().Select(field => field.GetString()));
        await syncer.ChangesAsync(6, [syncer.Movie("a", "A", id, extended: Extended("Opis", "Dramat")),
            syncer.Movie("en", "A", id, language: "en", extended: Extended("Overview", "Drama"))]);
        await DrainAsync();
        var movie = await MovieAsync("pl");
        Assert.Equal(("Opis", "Dramat", 120, 7.5, "PL-12"), (movie.GetProperty("overview").GetString(), movie.GetProperty("genres")[0].GetString(),
            movie.GetProperty("runtimeMinutes").GetInt32(), movie.GetProperty("rating").GetProperty("value").GetDouble(), movie.GetProperty("ageRating").GetString()));
        Assert.Equal("Anna Nowak", movie.GetProperty("people")[0].GetProperty("name").GetString());
        Assert.Equal(("Overview", "en"), ((await MovieAsync("en")).GetProperty("overview").GetString(), (await MovieAsync("de")).GetProperty("detailsLanguage").GetString()));

        // Obcy serwer niczego nie nadpisuje, a po wyłączeniu pola zebrane dane zostają.
        var other = await Syncer.CreateAsync(api, admin);
        await other.ChangesAsync(5, [other.Movie("a", "A", id, extended: Extended("Obcy", "Komedia"))]);
        await admin.SendAsync(HttpMethod.Put, settings, new { fields = new[] { "genres" } });
        await syncer.ChangesAsync(7, [syncer.Movie("a", "A", id, extended: Extended("Nowy opis", "Thriller"))]);
        await DrainAsync();
        movie = await MovieAsync("pl");
        Assert.Equal(("Opis", "Thriller"), (movie.GetProperty("overview").GetString(), movie.GetProperty("genres")[0].GetString()));
        await admin.SendAsync(HttpMethod.Put, settings, new { fields = Array.Empty<string>() });
    }
}
