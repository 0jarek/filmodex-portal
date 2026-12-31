using System.Text;
using System.Text.Json;
using Filmodex.Api.Accounts;
using Filmodex.Data;
using Filmodex.Worker.Avatars;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using SkiaSharp;

namespace Filmodex.Tests;

/// <summary>Avatary: kto czyj widzi, czego nie da się domyślić, złe pliki i zdjęcia z Google.</summary>
public sealed partial class VodTests
{
    private const string PictureHost = "https://lh3.googleusercontent.com";

    private static async Task<Reply> SendFileAsync(Browser browser, byte[] file, string query = "")
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(browser.Api.Address, "/api/account/avatar/file" + query)) { Content = new ByteArrayContent(file) };
        request.Headers.Add("Cookie", $"{SessionStore.CookieName}={browser.Cookie}");
        request.Headers.Add(CsrfProtection.Header, browser.Csrf);
        request.Headers.ExpectContinue = true; // Za duży plik serwer odrzuca, zanim go przeczyta.
        return await browser.Api.SendAsync(request);
    }

    /// <summary>Tak pyta strona. Zwraca całą odpowiedź, bo liczy się też to, czym się różni.</summary>
    private static Task<Reply> AvatarsAsync(Browser viewer, params Guid[] people) => viewer.PostAsync("/api/avatars", new { people });

    private static async Task<bool> SeesAsync(Human viewer, Human person) => (await AvatarsAsync(viewer.Browser, person.Id)).Body.GetProperty("avatars").GetArrayLength() == 1;

    private static async Task<JsonElement> OwnAvatarAsync(Browser browser) => (await browser.GetAsync("/api/session")).Body.GetProperty("user").GetProperty("avatar");

    private static async Task<byte[]?> OwnImageAsync(Browser browser) =>
        await OwnAvatarAsync(browser) is { ValueKind: JsonValueKind.Object } avatar && avatar.GetProperty("image").GetString() is { } image ? Convert.FromBase64String(image.Split(',')[1]) : null;

    private static Task SeenByAsync(Human person, string visibility) => OkAsync(PutAsync(person, "/api/account/avatar/visibility", new { visibility }));

    /// <summary>Lewa połowa czerwona, prawa niebieska.</summary>
    private static byte[] TwoColors(SKEncodedImageFormat format, int width = 200, int height = 100)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Red);
            using var blue = new SKPaint { Color = SKColors.Blue };
            canvas.DrawRect(width / 2f, 0, width / 2f, height, blue);
        }

        using var data = bitmap.Encode(format, 95);
        return data.ToArray();
    }

    private static string ColorOf(byte[] image, int x = 96, int y = 96)
    {
        using var bitmap = SKBitmap.Decode(image);
        Assert.Equal((192, 192), (bitmap.Width, bitmap.Height));
        var color = bitmap.GetPixel(x, y);
        return color.Red > 180 && color.Blue < 90 ? "red" : color.Blue > 180 && color.Red < 90 ? "blue" : color.ToString();
    }

    // ---------- kto widzi ----------

    [Fact]
    public async Task Avatar_widzi_tylko_ten_komu_wolno_a_reszta_dostaje_to_samo_co_o_nikim()
    {
        var people = new List<Human>();
        foreach (var name in new[] { "Ola", "Znajomy", "Z grupy", "Obcy", "Zablokowany", "Bez avatara" }) people.Add(await HumanAsync(name));
        var (ola, friend, member, stranger, enemy, plain) = (people[0], people[1], people[2], people[3], people[4], people[5]);
        var admin = new Human(_admin, Guid.Empty, "admin");
        await BefriendAsync(ola, friend);
        var groupId = await GroupAsync(friend, ola);
        await JoinAsync(friend, groupId, member);
        await BefriendAsync(ola, enemy);
        await OkAsync(PostAsync(ola, "/api/friends/block", new { personId = enemy.Id }));
        Human[] others = [friend, member, stranger, enemy, admin];

        async Task CheckAsync(params Human[] allowed)
        {
            // Ola swój widzi zawsze, także pytając jak o każdą inną osobę.
            Assert.True(await SeesAsync(ola, ola));
            foreach (var viewer in others)
            {
                Assert.True(await SeesAsync(viewer, ola) == allowed.Contains(viewer), viewer.Name);
                if (allowed.Contains(viewer)) continue;
                var (hidden, none, nobody) = (await AvatarsAsync(viewer.Browser, ola.Id), await AvatarsAsync(viewer.Browser, plain.Id), await AvatarsAsync(viewer.Browser, Guid.NewGuid()));
                foreach (var reply in new[] { none, nobody })
                {
                    Assert.Equal((hidden.Status, hidden.Body.GetRawText()), (reply.Status, reply.Body.GetRawText()));
                    static string Headers(Reply reply) => string.Join('\n', reply.Response.Headers.Concat(reply.Response.Content.Headers).Where(header => header.Key != "Date").Select(header => $"{header.Key}: {string.Join(',', header.Value)}").Order());
                    Assert.Equal(Headers(hidden), Headers(reply));
                }
            }
        }

        Assert.Equal(JsonValueKind.Null, (await OwnAvatarAsync(ola.Browser)).ValueKind);
        await OkAsync(PutAsync(ola, "/api/account/avatar", new { ready = "rocket" }));
        Assert.Equal("rocket", (await OwnAvatarAsync(ola.Browser)).GetProperty("ready").GetString());
        await CheckAsync();
        await SeenByAsync(ola, "friends");
        await CheckAsync(friend, member);
        await SeenByAsync(ola, "everyone");
        await CheckAsync(friend, member, stranger, admin);

        // Blokada działa w obie strony i od razu.
        await OkAsync(PostAsync(friend, "/api/friends/block", new { personId = ola.Id }));
        await CheckAsync(member, stranger, admin);
        await SeenByAsync(ola, "me");
        await CheckAsync();

        var reply = await AvatarsAsync(ola.Browser, ola.Id);
        Assert.Equal("no-store, private", reply.Response.Headers.CacheControl!.ToString());
        Assert.Null(reply.Response.Headers.ETag);
        Assert.Equal(401, (await AvatarsAsync(_api.NewBrowser(), ola.Id)).Status);
        Assert.Equal(422, (await AvatarsAsync(ola.Browser)).Status);
        Assert.Equal(422, (await AvatarsAsync(ola.Browser, [.. Enumerable.Range(0, 201).Select(_ => Guid.NewGuid())])).Status);
        Assert.Equal(422, (await PutAsync(ola, "/api/account/avatar/visibility", new { visibility = "admins" })).Status);
        foreach (var ready in new[] { null, "", "../x", "Rocket", "a\n", new string('a', 31) }) Assert.Equal(422, (await PutAsync(ola, "/api/account/avatar", new { ready })).Status);
        // Numery osób są tylko w treści, więc nie ma ich w logach.
        Assert.DoesNotContain(_api.Logs, line => line.Contains("avatar") && line.Contains(ola.Id.ToString()));

        // Numery do obrazków dostają tylko te miejsca, w których i tak widać nazwę.
        var group = (await ReadGroupAsync(member, groupId)).GetProperty("members").EnumerateArray().Select(one => one.GetProperty("personId").GetGuid());
        Assert.Contains(ola.Id, group);
    }

    [Fact]
    public async Task Administrator_usuwa_avatar_ale_nie_dowiaduje_sie_czy_byl()
    {
        var (ola, jan) = (await HumanAsync("Ola"), await HumanAsync("Jan"));
        await OkAsync(PutAsync(ola, "/api/account/avatar", new { ready = "ghost" }));
        Assert.Equal(403, (await jan.Browser.SendAsync(HttpMethod.Delete, $"/api/admin/users/{ola.Id}/avatar", null)).Status);
        var replies = new List<Reply>();
        foreach (var person in new[] { ola.Id, jan.Id }) replies.Add(await _admin.SendAsync(HttpMethod.Delete, $"/api/admin/users/{person}/avatar", null));
        Assert.All(replies, reply => Assert.Equal(204, reply.Status));
        Assert.Equal(404, (await _admin.SendAsync(HttpMethod.Delete, $"/api/admin/users/{Guid.NewGuid()}/avatar", null)).Status);
        Assert.Equal(JsonValueKind.Null, (await OwnAvatarAsync(ola.Browser)).ValueKind);
        var entries = (await _admin.GetAsync("/api/admin/audit")).Body.GetProperty("entries").EnumerateArray().Where(entry => entry.GetProperty("action").GetString() == "avatar_removed").ToArray();
        Assert.Equal(["Jan", "Ola"], entries.Select(entry => entry.GetProperty("subject").GetString()));
        Assert.All(entries, entry => Assert.Equal(JsonValueKind.Null, entry.GetProperty("details").ValueKind));
        // Lista kont też nic o avatarach nie mówi.
        Assert.DoesNotContain("avatar", (await _admin.GetAsync("/api/admin/users")).Body.GetRawText());
    }

    [Fact]
    public async Task Usuniecie_konta_i_odtworzenie_kopii_nie_zostawia_ani_nie_odslania_avatara()
    {
        var (ola, jan) = (await HumanAsync("Ola"), await HumanAsync("Jan"));
        foreach (var person in new[] { ola, jan })
        {
            Assert.Equal(204, (await SendFileAsync(person.Browser, Image())).Status);
            await SeenByAsync(person, "everyone");
            await _database.RunAsync(DbRole.UserData, $"INSERT INTO user_data.avatar_downloads (user_id, path, refresh) VALUES ('{person.Id}', '/a/b=s256-c', true)");
        }

        var line = System.IO.File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "../../../../../scripts/restore.sh")).Single(text => text.Contains("user_data.avatars"));
        await _database.RunAsync(DbRole.Migrator, (string)(await _database.RunAsync(DbRole.Migrator, line.Replace("\\gexec", "")))!);
        Assert.False(await SeesAsync(jan, ola));
        Assert.True(await SeesAsync(ola, ola));
        Assert.Equal(0L, await _database.RunAsync(DbRole.UserData, "SELECT count(*) FROM user_data.avatar_downloads"));

        await _database.RunAsync(DbRole.UserData, $"INSERT INTO user_data.avatar_downloads (user_id, path, refresh) VALUES ('{ola.Id}', '/a/b=s256-c', true)");
        Assert.Equal(204, (await ola.Browser.SendAsync(HttpMethod.Delete, "/api/account", null)).Status);
        foreach (var table in new[] { "avatars", "avatar_downloads" })
            Assert.Equal(0L, await _database.RunAsync(DbRole.UserData, $"SELECT count(*) FROM user_data.{table} WHERE user_id = '{ola.Id}'"));
        Assert.NotNull(await OwnImageAsync(jan.Browser));
    }

    // ---------- pliki ----------

    [Fact]
    public async Task Avatar_z_pliku_jest_wyciety_zapisany_od_nowa_i_bez_danych_o_miejscu()
    {
        var ola = (await HumanAsync("Ola")).Browser;
        async Task<string> CutAsync(byte[] file, string query)
        {
            var reply = await SendFileAsync(ola, file, query);
            Assert.True(reply.Status == 204, $"{reply.Status} {reply.Body}");
            return ColorOf((await OwnImageAsync(ola))!);
        }

        foreach (var format in new[] { SKEncodedImageFormat.Jpeg, SKEncodedImageFormat.Png, SKEncodedImageFormat.Webp })
        {
            Assert.Equal("red", await CutAsync(TwoColors(format), "?x=0&y=0.5&size=1"));
            Assert.Equal("blue", await CutAsync(TwoColors(format), "?x=1&y=0.5&size=0.5"));
        }

        // Zdjęcie z telefonu: leży bokiem, a w EXIF ma obrót i miejsce. Po obrocie lewa strona jest u góry.
        var photo = WithExif(TwoColors(SKEncodedImageFormat.Jpeg));
        Assert.Contains("GPS-SEKRET", Encoding.Latin1.GetString(photo));
        Assert.Equal("red", await CutAsync(photo, "?x=0.5&y=0&size=1"));
        Assert.Equal("blue", await CutAsync(photo, "?x=0.5&y=1&size=1"));
        var stored = Encoding.Latin1.GetString((await OwnImageAsync(ola))!);
        foreach (var trace in new[] { "GPS", "EXIF", "Exif", "XMP" }) Assert.DoesNotContain(trace, stored);

        // Z animacji zostaje pierwsza klatka.
        Assert.Equal("red", await CutAsync(Animated(SKColors.Red, SKColors.Blue), ""));
        Assert.DoesNotContain("ANIM", Encoding.Latin1.GetString((await OwnImageAsync(ola))!));

        // Bez podanego wycinka środek. Kolejny wybór zastępuje zdjęcie, a w bazie nic po nim nie zostaje.
        Assert.Equal(204, (await SendFileAsync(ola, TwoColors(SKEncodedImageFormat.Png))).Status);
        Assert.Equal(("red", "blue"), (ColorOf((await OwnImageAsync(ola))!, 40), ColorOf((await OwnImageAsync(ola))!, 150)));
        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Put, "/api/account/avatar", new { ready = "star" })).Status);
        Assert.Equal(0L, await _database.RunAsync(DbRole.UserData, "SELECT count(*) FROM user_data.avatars WHERE image IS NOT NULL"));
    }

    [Fact]
    public async Task Zly_plik_nie_zmienia_avatara()
    {
        var ola = (await HumanAsync("Ola")).Browser;
        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Put, "/api/account/avatar", new { ready = "star" })).Status);
        var good = TwoColors(SKEncodedImageFormat.Png);
        var files = new Dictionary<string, byte[]>
        {
            ["svg"] = Encoding.UTF8.GetBytes("""<svg xmlns="http://www.w3.org/2000/svg" width="100" height="100"><script>alert(1)</script></svg>"""),
            ["tekst"] = Encoding.UTF8.GetBytes("to nie jest obraz"),
            ["gif"] = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7"),
            ["uszkodzony"] = good[..(good.Length / 2)],
            ["sam nagłówek"] = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A],
            ["za długi bok"] = Image(10_001, 40),
            ["za mały"] = Image(31, 200),
            ["bomba"] = Bomb(good, 9_000, 9_000),
            ["pusty"] = [],
        };
        foreach (var (name, file) in files)
        {
            var reply = await SendFileAsync(ola, file);
            Assert.True((reply.Status, reply.ErrorCode) == (422, "invalid_image"), $"{name}: {reply.Status} {reply.Body}");
        }

        Assert.Equal("avatar_too_large", (await SendFileAsync(ola, new byte[Avatars.MaxBytes + 1])).ErrorCode);
        foreach (var query in new[] { "?size=0", "?size=1.1", "?size=NaN", "?x=-0.1", "?y=2", "?x=1e3" }) Assert.Equal("invalid_data", (await SendFileAsync(ola, good, query)).ErrorCode);
        Assert.Equal("star", (await OwnAvatarAsync(ola)).GetProperty("ready").GetString());
        Assert.Equal(401, (await SendFileAsync(_api.NewBrowser(), good)).Status);
    }

    /// <summary>Prawdziwy PNG, który w nagłówku podaje ogromne wymiary.</summary>
    private static byte[] Bomb(byte[] png, int width, int height)
    {
        var copy = png.ToArray();
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(copy.AsSpan(16), width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(copy.AsSpan(20), height);
        // Suma kontrolna nagłówka musi się zgadzać, bo inaczej plik odpadłby jako uszkodzony.
        var sum = uint.MaxValue;
        foreach (var value in copy.AsSpan(12, 17))
        {
            sum ^= value;
            for (var bit = 0; bit < 8; bit++) sum = (sum & 1) == 1 ? (sum >> 1) ^ 0xEDB88320 : sum >> 1;
        }

        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(29), ~sum);
        return copy;
    }

    /// <summary>Dokłada do JPEG obrót o 90 stopni i opis z miejscem.</summary>
    private static byte[] WithExif(byte[] jpeg)
    {
        // TIFF, dwa wpisy: Orientation = 6 i ImageDescription.
        var text = Encoding.ASCII.GetBytes("GPS-SEKRET 52.2297N 21.0122E\0");
        using var tiff = new MemoryStream();
        using (var writer = new BinaryWriter(tiff, Encoding.ASCII, true))
        {
            writer.Write("II*\0"u8);
            writer.Write(8);
            writer.Write((ushort)2);
            writer.Write((ushort)0x010E); writer.Write((ushort)2); writer.Write(text.Length); writer.Write(38);
            writer.Write((ushort)0x0112); writer.Write((ushort)3); writer.Write(1); writer.Write(6);
            writer.Write(0);
            writer.Write(text);
        }

        byte[] body = [.. "Exif\0\0"u8, .. tiff.ToArray()];
        var length = body.Length + 2;
        return [.. jpeg[..2], 0xFF, 0xE1, (byte)(length >> 8), (byte)length, .. body, .. jpeg[2..]];
    }

    /// <summary>Animowany WebP złożony z gotowych klatek.</summary>
    private static byte[] Animated(params SKColor[] colors)
    {
        const int side = 64;
        static byte[] Chunk(string name, byte[] body) => [.. Encoding.ASCII.GetBytes(name), .. BitConverter.GetBytes(body.Length), .. body, .. new byte[body.Length % 2]];
        static byte[] Three(int value) => BitConverter.GetBytes(value)[..3];
        var frames = colors.SelectMany(color =>
        {
            using var bitmap = new SKBitmap(side, side);
            bitmap.Erase(color);
            using var data = bitmap.Encode(SKEncodedImageFormat.Webp, 80);
            return Chunk("ANMF", [.. Three(0), .. Three(0), .. Three(side - 1), .. Three(side - 1), .. Three(100), 0, .. data.ToArray()[12..]]);
        });
        byte[] content = [.. "WEBP"u8, .. Chunk("VP8X", [0b10, 0, 0, 0, .. Three(side - 1), .. Three(side - 1)]), .. Chunk("ANIM", new byte[6]), .. frames];
        return [.. "RIFF"u8, .. BitConverter.GetBytes(content.Length), .. content];
    }

    // ---------- Google ----------

    [Theory]
    [InlineData("https://lh3.googleusercontent.com/a/ABC-def_1=s96-c", "/a/ABC-def_1=s256-c")]
    [InlineData("https://lh3.googleusercontent.com/a-/ABC", "/a-/ABC")]
    [InlineData("http://lh3.googleusercontent.com/a/ABC", null)]
    [InlineData("https://lh4.googleusercontent.com/a/ABC", null)]
    [InlineData("https://lh3.googleusercontent.com.zly.test/a/ABC", null)]
    [InlineData("https://lh3.googleusercontent.com:8443/a/ABC", null)]
    [InlineData("https://ja@lh3.googleusercontent.com/a/ABC", null)]
    [InlineData("https://lh3.googleusercontent.com/a/ABC?x=1", null)]
    [InlineData("https://lh3.googleusercontent.com/a/%2e%2e%2fABC", null)]
    [InlineData("/a/ABC", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Zdjecie_Google_tylko_z_jednego_serwera(string? address, string? path) => Assert.Equal(path, Avatars.PathOf(address));

    [Fact]
    public async Task Avatar_z_Google_pobiera_worker_po_wyborze_osoby_i_najwyzej_raz_na_dobe()
    {
        await using var google = new FakeGoogle();
        await google.StartAsync();
        var requests = new List<string>();
        var answers = new Dictionary<string, (int Status, byte[] Body, string? Location)>();
        await using var pictures = WebApplication.CreateSlimBuilder().Build();
        pictures.Urls.Add("http://127.0.0.1:0");
        pictures.Run(async context =>
        {
            // Nic, co mówi o portalu albo osobie.
            Assert.Equal(["Host", "User-Agent"], context.Request.Headers.Keys.Order());
            requests.Add(context.Request.Path.Value!);
            var (status, body, location) = answers.GetValueOrDefault(context.Request.Path.Value!, (404, [], null));
            context.Response.StatusCode = status;
            if (location is not null) context.Response.Headers.Location = location;
            await context.Response.Body.WriteAsync(body, Cancel);
        });
        await pictures.StartAsync(Cancel);
        using var api = new TestApi(_database, ("Google:Authority", google.Address));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("Google:PictureUrl", pictures.Urls.Single())]).Build();
        using var worker = new AvatarProcessor(NpgsqlDataSource.Create(_database.ConnectionString(DbRole.Catalog)), _database.Pictures(), configuration, NullLogger<AvatarProcessor>.Instance);

        var human = await HumanAsync("Ola");
        var ola = human.Browser.At(api);
        var admin = _admin.At(api);
        async Task<JsonElement> StateAsync() => (await ola.GetAsync("/api/account/avatar")).Body;
        async Task<string> GoogleAsync(Browser browser, string purpose, string? picture = null, string subject = "s-ola", string? scope = null)
        {
            var url = (await browser.PostAsync("/api/google/start", new { purpose })).Body.GetProperty("url").GetString()!;
            Assert.Equal(scope ?? (purpose == "avatar" ? "openid email profile" : "openid email"), QueryHelpers.ParseQuery(new Uri(url).Query)["scope"].ToString());
            var reply = await browser.GetAsync(google.Approve(url, subject, "ola@example.test", picture: picture));
            await browser.GetAsync("/api/session");
            return reply.Response.Headers.Location!.ToString();
        }

        // Wyłączone, potem niepołączone. W obu przypadkach nic nie wychodzi.
        Assert.Equal("off", (await StateAsync()).GetProperty("google").GetString());
        Assert.Equal("google_not_linked", (await ola.PostAsync("/api/google/start", new { purpose = "avatar" })).ErrorCode);
        Assert.Equal(204, (await admin.SendAsync(HttpMethod.Put, "/api/admin/google", new { clientId = FakeGoogle.ClientId, clientSecret = FakeGoogle.ClientSecret })).Status);
        Assert.True((await admin.GetAsync("/api/admin/integrations")).Body.GetProperty("traffic").GetProperty("googlePicture").GetBoolean());
        Assert.Equal("unlinked", (await StateAsync()).GetProperty("google").GetString());
        Assert.Equal("google_not_linked", (await ola.PostAsync("/api/google/start", new { purpose = "avatar" })).ErrorCode);
        Assert.Equal(401, (await api.NewBrowser().PostAsync("/api/google/start", new { purpose = "avatar" })).Status);
        // Samo połączenie i logowanie nie prosi o profil i niczego nie pobiera.
        Assert.Equal("/account", await GoogleAsync(ola, "link", PictureHost + "/a/ok"));
        Assert.Equal("/", await GoogleAsync(ola, "login", PictureHost + "/a/ok"));
        Assert.False(await worker.ProcessNextAsync(Cancel));

        // Inne konto Google, brak zdjęcia i obcy serwer.
        Assert.Equal("/google#google_other_account", await GoogleAsync(ola, "avatar", PictureHost + "/a/ok", "s-ktos"));
        Assert.Equal("/google#google_no_picture", await GoogleAsync(ola, "avatar"));
        Assert.Equal("/google#google_no_picture", await GoogleAsync(ola, "avatar", "https://zly.example.test/a/ok"));
        Assert.False(await worker.ProcessNextAsync(Cancel));
        Assert.Empty(requests);

        answers["/a/ok"] = (200, TwoColors(SKEncodedImageFormat.Jpeg, 256, 256), null);
        Assert.Equal("/account#avatar", await GoogleAsync(ola, "avatar", PictureHost + "/a/ok"));
        Assert.Equal("waiting", (await StateAsync()).GetProperty("download").GetString());
        Assert.True(await worker.ProcessNextAsync(Cancel));
        Assert.False(await worker.ProcessNextAsync(Cancel));
        Assert.Equal(["/a/ok"], requests);
        Assert.Equal("google", (await StateAsync()).GetProperty("kind").GetString());
        Assert.Equal("red", ColorOf((await OwnImageAsync(ola))!, 30));

        // Odświeżenie przy logowaniu dopiero po dobie. Nieudane zostawia zdjęcie i nic nie mówi.
        const string wide = "openid email profile";
        Assert.Equal("/", await GoogleAsync(ola, "login", PictureHost + "/a/nowe", scope: wide));
        Assert.False(await worker.ProcessNextAsync(Cancel));
        await _database.RunAsync(DbRole.UserData, "UPDATE user_data.avatars SET google_at = now() - interval '25 hours'");
        Assert.Equal("/", await GoogleAsync(ola, "login", PictureHost + "/a/nowe", scope: wide));
        Assert.True(await worker.ProcessNextAsync(Cancel));
        Assert.Equal(JsonValueKind.Null, (await StateAsync()).GetProperty("download").ValueKind);
        Assert.Equal("red", ColorOf((await OwnImageAsync(ola))!, 30));
        Assert.Equal("/", await GoogleAsync(ola, "login", PictureHost + "/a/nowe", scope: wide));
        Assert.False(await worker.ProcessNextAsync(Cancel));
        Assert.Equal(2, requests.Count);

        // Złe odpowiedzi. Przekierowania nie wolno wykonać, a awaria serwera jest ponawiana.
        answers["/a/dalej"] = (302, [], pictures.Urls.Single() + "/a/ok");
        answers["/a/duze"] = (200, new byte[2 * 1024 * 1024 + 1], null);
        answers["/a/strona"] = (200, "<html></html>"u8.ToArray(), null);
        answers["/a/awaria"] = (503, [], null);
        foreach (var name in new[] { "dalej", "duze", "strona", "nie-ma" })
        {
            requests.Clear();
            Assert.Equal("/account#avatar", await GoogleAsync(ola, "avatar", $"{PictureHost}/a/{name}"));
            Assert.True(await worker.ProcessNextAsync(Cancel));
            Assert.Equal([$"/a/{name}"], requests);
            Assert.Equal("failed", (await StateAsync()).GetProperty("download").GetString());
            Assert.Equal("red", ColorOf((await OwnImageAsync(ola))!, 30));
        }

        Assert.Equal("/account#avatar", await GoogleAsync(ola, "avatar", PictureHost + "/a/awaria"));
        for (var attempt = 1; attempt <= 5; attempt++)
        {
            Assert.Equal("waiting", (await StateAsync()).GetProperty("download").GetString());
            await _database.RunAsync(DbRole.UserData, "UPDATE user_data.avatar_downloads SET next_at = now()");
            Assert.True(await worker.ProcessNextAsync(Cancel));
        }

        Assert.Equal("failed", (await StateAsync()).GetProperty("download").GetString());

        // Inny wybór w trakcie pobierania wygrywa, a następne logowanie nie prosi już o profil.
        Assert.Equal("/account#avatar", await GoogleAsync(ola, "avatar", PictureHost + "/a/ok"));
        answers.Remove("/a/ok");
        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Put, "/api/account/avatar", new { ready = "moon" })).Status);
        Assert.False(await worker.ProcessNextAsync(Cancel));
        Assert.Equal("moon", (await OwnAvatarAsync(ola)).GetProperty("ready").GetString());
        Assert.Equal("/", await GoogleAsync(ola, "login", PictureHost + "/a/ok"));

        // Po wyłączeniu logowania przez Google worker nie pobiera nawet tego, co czekało.
        Assert.Equal("/account#avatar", await GoogleAsync(ola, "avatar", PictureHost + "/a/ok"));
        await admin.SendAsync(HttpMethod.Delete, "/api/admin/google", null);
        requests.Clear();
        Assert.False(await worker.ProcessNextAsync(Cancel));
        Assert.Empty(requests);
        Assert.Equal("google_unavailable", (await ola.PostAsync("/api/google/start", new { purpose = "avatar" })).ErrorCode);
        Assert.Equal("off", (await StateAsync()).GetProperty("google").GetString());
        // Ścieżka zdjęcia i numer osoby nie trafiają do logów.
        Assert.DoesNotContain(api.Logs, line => line.Contains("/a/ok"));
    }
}
