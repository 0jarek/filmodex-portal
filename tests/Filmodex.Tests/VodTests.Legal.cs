using System.Text.Json;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Polityka prywatności, ciasteczka i regulamin.</summary>
public sealed partial class VodTests
{
    private const string Legal = "/api/admin/legal";

    private static async Task<string> PageAsync(Browser browser, string page, string language = "pl") =>
        (await browser.GetAsync($"/api/legal/{page}?lang={language}")).Body.GetProperty("html").GetString()!;

    [Fact]
    public async Task Teksty_sa_publiczne_a_zmienia_je_tylko_glowny_administrator()
    {
        var stranger = _api.NewBrowser();
        foreach (var page in new[] { "privacy", "cookies", "terms" })
            foreach (var language in new[] { "pl", "en" })
            {
                var text = await PageAsync(stranger, page, language);
                Assert.True(text.Length > 500);
                // Każdy znacznik jest zastąpiony, a tekst domyślny przechodzi przez czyszczenie bez zmian.
                Assert.DoesNotContain("{{", text);
                Assert.Contains(language == "pl" ? "[jeszcze nie podano]" : "[not provided yet]", text);
                var original = Items((await _admin.GetAsync(Legal)).Body, "texts").Single(item => item.GetProperty("page").GetString() == page && item.GetProperty("language").GetString() == language);
                var check = (await _admin.PostAsync($"{Legal}/preview/{language}", new { html = original.GetProperty("html").GetString() })).Body;
                Assert.Empty(Items(check, "removed"));
                Assert.Equal(text.ReplaceLineEndings(""), check.GetProperty("html").GetString()!.ReplaceLineEndings(""));
            }

        Assert.Equal(404, (await stranger.GetAsync("/api/legal/other")).Status);
        var (moderator, _) = await PersonAsync(true, _syncer.InstanceId);
        foreach (var (browser, status) in new[] { (stranger, 401), (moderator, 403) })
        {
            Assert.Equal(status, (await browser.GetAsync(Legal)).Status);
            Assert.Equal(status, (await browser.GetAsync($"{Legal}/alert")).Status);
            Assert.Equal(status, (await browser.SendAsync(HttpMethod.Put, $"{Legal}/operator", new { name = "Obcy" })).Status);
            Assert.Equal(status, (await browser.SendAsync(HttpMethod.Put, $"{Legal}/texts/terms/pl", new { html = "<p>Obcy</p>" })).Status);
            Assert.Equal(status, (await browser.SendAsync(HttpMethod.Delete, $"{Legal}/texts/terms/pl", null)).Status);
            Assert.Equal(status, (await browser.PostAsync($"{Legal}/ask-again", new { version = 1 })).Status);
        }

        // Dane prowadzącego trafiają do tekstu zakodowane, a przypomnienie znika dopiero po wszystkich trzech.
        async Task<bool> IncompleteAsync() => (await _admin.GetAsync($"{Legal}/alert")).Body.GetProperty("incomplete").GetBoolean();
        Assert.True(await IncompleteAsync());
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, $"{Legal}/operator", new { name = "<b>Jan</b> & {{contact}}", address = " ", contact = "jan@example.test" })).Status);
        Assert.True(await IncompleteAsync());
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, $"{Legal}/operator", new { name = "<b>Jan</b> & s-ka", address = "ul. Zmyślona 1", contact = "jan@example.test" })).Status);
        Assert.False(await IncompleteAsync());
        var privacy = await PageAsync(stranger, "privacy");
        Assert.Contains("&lt;b&gt;Jan&lt;/b&gt; &amp; s-ka", privacy);
        Assert.DoesNotContain("<b>Jan</b>", privacy);
        Assert.Equal(422, (await _admin.SendAsync(HttpMethod.Put, $"{Legal}/operator", new { name = new string('a', 301) })).Status);

        // Własny tekst traci skrypty i style, dotyczy jednego języka i można z niego wrócić.
        const string own = "<h2>Moje {{portal}}</h2><p style=\"color:red\" onclick=\"x()\">Pytania: {{kontakt}}</p><script>alert(1)</script><img src=x>";
        var preview = (await _admin.PostAsync($"{Legal}/preview/pl", new { html = own })).Body;
        Assert.Equal(["attribute", "attribute", "image", "tag"], Items(preview, "removed").Select(item => item.GetProperty("kind").GetString()).Order());
        Assert.Contains("Pytania: jan@example.test</p>", preview.GetProperty("html").GetString());
        var (terms, english) = (await PageAsync(stranger, "terms"), await PageAsync(stranger, "terms", "en"));
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, $"{Legal}/texts/terms/pl", new { html = own })).Status);
        Assert.Equal(preview.GetProperty("html").GetString(), await PageAsync(stranger, "terms"));
        Assert.DoesNotContain("style", await PageAsync(stranger, "terms"));
        Assert.Equal(english, await PageAsync(stranger, "terms", "en"));
        Assert.Equal("legal_empty", (await _admin.SendAsync(HttpMethod.Put, $"{Legal}/texts/terms/pl", new { html = "<script>x</script>" })).ErrorCode);
        Assert.Equal(404, (await _admin.SendAsync(HttpMethod.Put, $"{Legal}/texts/terms/de", new { html = "<p>a</p>" })).Status);
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Delete, $"{Legal}/texts/terms/pl", null)).Status);
        Assert.Equal(terms, await PageAsync(stranger, "terms"));

        var audit = (await _admin.GetAsync("/api/admin/audit")).Body.GetRawText();
        foreach (var action in new[] { "legal_operator_changed", "legal_text_changed", "legal_text_reset" }) Assert.Contains(action, audit);
        Assert.DoesNotContain("jan@example.test", audit);
    }

    [Fact]
    public async Task Konto_powstaje_po_akceptacji_a_po_istotnej_zmianie_portal_pyta_ponownie()
    {
        static async Task<int?> AskedAsync(Browser browser) =>
            (await browser.GetAsync("/api/session")).Body.GetProperty("termsToAccept") is { ValueKind: JsonValueKind.Number } version ? version.GetInt32() : null;
        var link = (await _admin.PostAsync("/api/admin/invitations", new { email = "nowa@example.test", send = false })).Body.GetProperty("link").GetString()!;
        var token = link[(link.IndexOf('#') + 1)..];
        var person = _api.NewBrowser();
        Assert.Equal(1, Int((await person.PostAsync("/api/join/check", new { token })).Body, "termsVersion"));
        Task<Reply> JoinAsync(int? terms) => person.PostAsync("/api/join", new { token, displayName = "Nowa", password = "dobre haslo testowe", terms });
        Assert.Equal((422, "terms_required"), (await JoinAsync(null) is var missing ? (missing.Status, missing.ErrorCode) : default));
        Assert.Equal((409, "terms_changed"), (await JoinAsync(7) is var wrong ? (wrong.Status, wrong.ErrorCode) : default));
        Assert.Equal(200, (await JoinAsync(1)).Status); // Odmowa nie zużywa zaproszenia.
        Assert.Null(await AskedAsync(person));
        Assert.Equal(1L, await _database.RunAsync(DbRole.Identity, "SELECT count(*) FROM identity.users WHERE terms_version = 1 AND terms_accepted_at > now() - interval '1 minute'"));

        // Konto sprzed regulaminu portal pyta przy następnym wejściu.
        await _database.RunAsync(DbRole.Identity, "UPDATE identity.users SET terms_version = NULL, terms_accepted_at = NULL");
        Assert.Equal(1, await AskedAsync(person));
        Assert.Equal(204, (await person.PostAsync("/api/account/terms", new { version = 1 })).Status);
        Assert.Null(await AskedAsync(person));

        // Zmiana samego tekstu nikogo nie pyta. Pyta dopiero istotna, i to raz, nawet po dwóch kliknięciach.
        await _admin.SendAsync(HttpMethod.Put, $"{Legal}/texts/terms/pl", new { html = "<p>Nowe zasady</p>" });
        Assert.Null(await AskedAsync(person));
        Assert.Equal([204, 409], (await Task.WhenAll(_admin.PostAsync($"{Legal}/ask-again", new { version = 1 }), _admin.PostAsync($"{Legal}/ask-again", new { version = 1 }))).Select(reply => reply.Status).Order());
        Assert.Equal(2, await AskedAsync(person));
        Assert.Equal("terms_changed", (await person.PostAsync("/api/account/terms", new { version = 1 })).ErrorCode);
        Assert.Equal(2, await AskedAsync(person));
        var state = (await _admin.GetAsync(Legal)).Body;
        Assert.Equal((2, 1, 0), (Int(state, "termsVersion"), Int(state, "people"), Int(state, "accepted")));
        Assert.Equal(204, (await person.PostAsync("/api/account/terms", new { version = 2 })).Status);
        Assert.Equal((1, null), (Int((await _admin.GetAsync(Legal)).Body, "accepted"), await AskedAsync(person)));

        // Główny administrator nie może się przez regulamin odciąć, więc portal go nie pyta.
        Assert.Null(await AskedAsync(_admin));
        Assert.Equal(401, (await _api.NewBrowser().PostAsync("/api/account/terms", new { version = 2 })).Status);
    }
}
