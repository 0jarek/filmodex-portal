using System.Text;
using System.Text.Json;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Ratings;
using Filmodex.Data;
using SkiaSharp;

namespace Filmodex.Tests;

/// <summary>Obrazki źródeł ocen: kto je zmienia, złe pliki i powrót do znaku portalu.</summary>
public sealed partial class VodTests
{
    private const string SignsPath = "/api/ratings/signs";

    private static string SignPath(string source) => $"/api/admin/ratings/signs/{source}";

    private static async Task<Reply> SendSignAsync(Browser browser, string source, byte[] file)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(browser.Api.Address, SignPath(source) + "/file")) { Content = new ByteArrayContent(file) };
        request.Headers.Add("Cookie", $"{SessionStore.CookieName}={browser.Cookie}");
        request.Headers.Add(CsrfProtection.Header, browser.Csrf);
        request.Headers.ExpectContinue = true;
        return await browser.Api.SendAsync(request);
    }

    private static async Task<Dictionary<string, byte[]>> SignsAsync(Browser browser) => Items((await browser.GetAsync(SignsPath)).Body, "signs")
        .ToDictionary(sign => sign.GetProperty("source").GetString()!, sign => Convert.FromBase64String(sign.GetProperty("image").GetString()!.Split("data:image/webp;base64,")[1]));

    [Fact]
    public async Task Obrazek_zrodla_ocen_zmienia_tylko_glowny_administrator_a_widza_wszyscy()
    {
        var (viewer, keeper) = (await HumanAsync("Widz", _syncer), await HumanAsync("Opiekun", _syncer));
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, $"/api/admin/users/{keeper.Id}/roles", new { isMainAdmin = false, isModerator = true, instances = new[] { _syncer.InstanceId } })).Status);
        Assert.Empty(await SignsAsync(viewer.Browser));

        var wide = TwoColors(SKEncodedImageFormat.Png, 1200, 300);
        foreach (var person in new[] { viewer, keeper })
        {
            Assert.Equal(403, (await SendSignAsync(person.Browser, "imdb", wide)).Status);
            Assert.Equal(403, (await person.Browser.SendAsync(HttpMethod.Delete, SignPath("imdb"), null)).Status);
        }

        Assert.Equal(401, (await _api.NewBrowser().GetAsync(SignsPath)).Status);
        foreach (var source in new[] { "netflix", "IMDB", "imdb%0A" })
        {
            Assert.Equal(404, (await SendSignAsync(_admin, source, wide)).Status);
            Assert.Equal(404, (await _admin.SendAsync(HttpMethod.Delete, SignPath(source), null)).Status);
        }

        // Cały obraz, bez wycinania: proporcje zostają.
        foreach (var source in RatingSigns.Sources) Assert.Equal(204, (await SendSignAsync(_admin, source, wide)).Status);
        var seen = await SignsAsync(viewer.Browser);
        Assert.Equal(RatingSigns.Sources.Order(StringComparer.Ordinal), seen.Keys.Order(StringComparer.Ordinal));
        using var picture = SKBitmap.Decode(seen["imdb"]);
        Assert.Equal((384, 96), (picture.Width, picture.Height));

        // Powrót do znaku portalu. Drugi raz nic już nie zmienia, więc nie ma wpisu w dzienniku.
        for (var time = 0; time < 2; time++) Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Delete, SignPath("imdb"), null)).Status);
        Assert.DoesNotContain("imdb", (await SignsAsync(viewer.Browser)).Keys);
        var log = (await _admin.GetAsync("/api/admin/audit")).Body.GetProperty("entries").EnumerateArray().ToLookup(entry => entry.GetProperty("action").GetString());
        Assert.Equal(RatingSigns.Sources.Length, log["rating_sign_changed"].Count());
        Assert.Equal("imdb", Assert.Single(log["rating_sign_removed"]).GetProperty("details").GetProperty("ratingSource").GetString());
    }

    [Fact]
    public async Task Obrazek_zrodla_ocen_jest_zapisany_od_nowa_a_zly_plik_niczego_nie_zmienia()
    {
        Assert.Equal(204, (await SendSignAsync(_admin, "trakt", WithExif(TwoColors(SKEncodedImageFormat.Jpeg)))).Status);
        var stored = (await SignsAsync(_admin))["trakt"];
        foreach (var trace in new[] { "GPS", "EXIF", "Exif", "XMP" }) Assert.DoesNotContain(trace, Encoding.Latin1.GetString(stored));

        var good = TwoColors(SKEncodedImageFormat.Png);
        foreach (var file in new byte[][] { Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"/>"), Encoding.UTF8.GetBytes("tekst"), good[..(good.Length / 2)], Image(10_001, 40), Image(31, 200), Bomb(good, 9_000, 9_000), [] })
            Assert.Equal((422, "invalid_image"), await SendSignAsync(_admin, "trakt", file) is var reply ? (reply.Status, reply.ErrorCode) : default);
        Assert.Equal((413, "avatar_too_large"), await SendSignAsync(_admin, "trakt", new byte[Avatars.MaxBytes + 1]) is var large ? (large.Status, large.ErrorCode) : default);
        Assert.Equal(stored, (await SignsAsync(_admin))["trakt"]);

        // Przezroczystość zostaje, bo białe tło daje dopiero strona.
        using var clear = new SKBitmap(64, 64, SKColorType.Rgba8888, SKAlphaType.Premul);
        clear.Erase(SKColors.Transparent);
        using var png = clear.Encode(SKEncodedImageFormat.Png, 100);
        Assert.Equal(204, (await SendSignAsync(_admin, "trakt", png.ToArray())).Status);
        using var kept = SKBitmap.Decode((await SignsAsync(_admin))["trakt"]);
        Assert.Equal(0, kept.GetPixel(10, 10).Alpha);
    }
}
