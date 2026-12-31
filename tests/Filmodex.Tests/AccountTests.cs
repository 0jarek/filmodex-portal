using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Każdy test ma własną bazę, bo pierwszy administrator może powstać tylko raz.</summary>
public class SetupTests
{
    private static object Request(string code = "kod-startowy", string email = "jan@example.test", string password = "bardzo dlugie haslo") =>
        new { code, email, password };

    [Fact]
    public async Task Pierwszy_administrator_wymaga_kodu_i_powstaje_tylko_raz()
    {
        await using var database = new DatabaseFixture();
        await database.InitializeAsync();
        using var first = new TestApi(database);
        using var second = new TestApi(database);

        Assert.True((await first.NewBrowser().GetAsync("/api/setup")).Body.GetProperty("required").GetBoolean());
        Assert.Equal("invalid_setup_code", (await first.NewBrowser().PostAsync("/api/setup", Request(code: "zly"))).ErrorCode);
        Assert.Equal("invalid_setup_code", (await first.NewBrowser().PostAsync("/api/setup", new { email = "a@b.c" })).ErrorCode);
        Assert.Equal("invalid_email", (await first.NewBrowser().PostAsync("/api/setup", Request(email: "admin"))).ErrorCode);
        Assert.Equal("invalid_password", (await first.NewBrowser().PostAsync("/api/setup", Request(password: "krotkie"))).ErrorCode);

        // Równoczesne żądania do dwóch replik: powstaje dokładnie jedno konto.
        var replies = await Task.WhenAll(Enumerable.Range(0, 6).Select(number =>
            (number % 2 == 0 ? first : second).NewBrowser().PostAsync("/api/setup", Request(email: $"a{number}@example.test"))));
        Assert.Single(replies, reply => reply.Status == 200);
        Assert.Equal(5, replies.Count(reply => reply.ErrorCode == "setup_done"));
        Assert.Equal(1L, await database.RunAsync(DbRole.Identity, "SELECT count(*) FROM identity.users"));
        Assert.False((await second.NewBrowser().GetAsync("/api/setup")).Body.GetProperty("required").GetBoolean());
        Assert.StartsWith("$argon2id$", (string)(await database.RunAsync(DbRole.Identity, "SELECT password_hash FROM identity.users"))!);
    }

    [Fact]
    public async Task Testowy_administrator_dziala_tylko_po_wlaczeniu()
    {
        await using var database = new DatabaseFixture();
        await database.InitializeAsync();
        database.Settings["test_admin"] = "Probny\nabc\n";
        var enabled = ("TestAdmin:Enabled", "1");

        using (var api = new TestApi(database))
            Assert.Equal("invalid_credentials", (await api.NewBrowser().LoginAsync("probny", "abc")).ErrorCode);
        Assert.Equal(0L, await database.RunAsync(DbRole.Identity, "SELECT count(*) FROM identity.users"));

        Browser session;
        using (var api = new TestApi(database, enabled))
        {
            session = api.NewBrowser();
            var reply = await session.LoginAsync("probny", "abc");
            Assert.Equal(200, reply.Status);
            Assert.True((await session.GetAsync("/api/session")).Body.GetProperty("user").GetProperty("testAdminEnabled").GetBoolean());
            Assert.Equal(200, (await session.GetAsync("/api/admin/instances")).Status);
            // Konto testowe nie zastępuje pierwszego administratora ani nie osłabia jego hasła.
            Assert.True((await session.GetAsync("/api/setup")).Body.GetProperty("required").GetBoolean());
            Assert.Equal("invalid_password", (await api.NewBrowser().PostAsync("/api/setup", Request(password: "abc"))).ErrorCode);
        }

        Assert.StartsWith("$argon2id$", (string)(await database.RunAsync(DbRole.Identity, "SELECT password_hash FROM identity.users"))!);
        using (var api = new TestApi(database, enabled))
            Assert.True(await session.At(api).IsSignedInAsync());

        using (var api = new TestApi(database))
        {
            Assert.False(await session.At(api).IsSignedInAsync());
            Assert.Equal(401, (await session.At(api).GetAsync("/api/admin/instances")).Status);
            Assert.Equal("invalid_credentials", (await api.NewBrowser().LoginAsync("probny", "abc")).ErrorCode);
        }

        using (var api = new TestApi(database, enabled))
        {
            Assert.False(await session.At(api).IsSignedInAsync());
            Assert.Equal(200, (await api.NewBrowser().LoginAsync("probny", "abc")).Status);
        }

        var exception = Assert.ThrowsAny<Exception>(
            () => new TestApi(database, enabled, ("App:PublicUrl", "https://filmy.example.org")));
        Assert.Contains("App:PublicUrl", exception.ToString());
        Assert.DoesNotContain("abc", exception.Message);
    }
}

public class SessionTests(DatabaseFixture database)
{
    [Fact]
    public async Task Sesja_dziala_na_dwoch_replikach_i_po_restarcie_a_wylogowanie_ja_konczy()
    {
        Browser admin;
        using (var first = new TestApi(database))
        {
            admin = await first.AdminAsync();
            Assert.True(await admin.IsSignedInAsync());
        }

        using var second = new TestApi(database);
        using var third = new TestApi(database);
        Assert.Equal(200, (await admin.At(second).GetAsync("/api/admin/instances")).Status);
        var signedOut = await admin.At(second).SendAsync(HttpMethod.Delete, "/api/session", null);
        Assert.Equal(204, signedOut.Status);
        // Okładki nie zostają na dysku dla następnej osoby przy tym urządzeniu.
        Assert.Equal("\"cache\"", signedOut.Response.Headers.GetValues("Clear-Site-Data").Single());
        Assert.False(await admin.At(third).IsSignedInAsync());
        Assert.Equal(401, (await admin.At(third).GetAsync("/api/admin/instances")).Status);
    }

    [Fact]
    public async Task Cookie_jest_bezpieczne_a_baza_nie_zna_tokenu()
    {
        using var api = new TestApi(database);
        await api.AdminAsync();
        var browser = api.NewBrowser();
        var reply = await browser.LoginAsync(TestApi.AdminEmail.ToUpperInvariant(), TestApi.AdminPassword);
        var cookie = reply.Response.Headers.GetValues("Set-Cookie").Single().ToLowerInvariant();
        foreach (var part in new[] { "__host-session=", "secure", "httponly", "samesite=lax", "path=/" })
            Assert.Contains(part, cookie);
        Assert.Equal("no-store", reply.Response.Headers.CacheControl?.ToString());
        Assert.Equal(0L, await database.RunAsync(DbRole.Identity,
            $"SELECT count(*) FROM identity.sessions WHERE token_hash IN ('\\x{browser.Cookie}', convert_to('{browser.Cookie}', 'UTF8'))"));
    }

    [Fact]
    public async Task Zmiany_wymagaja_tokenu_csrf_i_tej_samej_strony()
    {
        using var api = new TestApi(database);
        var admin = await api.AdminAsync();
        var csrf = admin.Csrf;
        foreach (var wrong in new[] { null, "zly", new string('0', 64) })
        {
            admin.Csrf = wrong;
            Assert.Equal("csrf", (await admin.PostAsync("/api/admin/registration-codes", new { })).ErrorCode);
        }

        admin.Csrf = csrf;
        foreach (var site in new[] { "cross-site", "same-site", "none" })
            Assert.Equal("csrf", (await admin.SendAsync(HttpMethod.Post, "/api/admin/registration-codes", new { }, site)).ErrorCode);
        Assert.Equal("csrf", (await api.NewBrowser().SendAsync(
            HttpMethod.Post, "/api/session", new { email = "a", password = "b" }, "cross-site")).ErrorCode);
        Assert.Equal(200, (await admin.SendAsync(HttpMethod.Post, "/api/admin/registration-codes", new { }, "same-origin")).Status);
    }

    [Fact]
    public async Task Wygasla_sesja_nie_dziala()
    {
        using var api = new TestApi(database);
        var admin = await api.AdminAsync();
        await database.RunAsync(DbRole.Identity,
            $"UPDATE identity.sessions SET expires_at = now() WHERE token_hash = sha256('{admin.Cookie}')");
        Assert.False(await admin.IsSignedInAsync());
    }

    [Fact]
    public async Task Zwykly_uzytkownik_i_anonim_nie_wejda_do_panelu()
    {
        using var api = new TestApi(database);
        await api.AdminAsync();
        await database.RunAsync(DbRole.Identity, $"""
            INSERT INTO identity.users (user_id, email, email_normalized, password_hash)
            SELECT gen_random_uuid(), 'zwykly@example.test', 'zwykly@example.test', password_hash
            FROM identity.users WHERE email = '{TestApi.AdminEmail}' ON CONFLICT DO NOTHING
            """);
        var user = api.NewBrowser();
        Assert.Equal(200, (await user.LoginAsync("zwykly@example.test", TestApi.AdminPassword)).Status);
        foreach (var (browser, status) in new[] { (user, 403), (api.NewBrowser(), 401) })
        {
            Assert.Equal(status, (await browser.GetAsync("/api/admin/instances")).Status);
            Assert.Equal(status, (await browser.PostAsync("/api/admin/registration-codes", new { })).Status);
            Assert.Equal(status, (await browser.SetStatusAsync(Guid.NewGuid(), "active")).Status);
        }
    }

    [Fact]
    public async Task Limit_logowania_jest_wspolny_dla_replik_i_osobny_dla_adresow()
    {
        using var first = new TestApi(database);
        using var second = new TestApi(database);
        await first.AdminAsync();
        var attacker = first.NewBrowser();

        var replies = await Task.WhenAll(Enumerable.Range(0, 8).Select(number =>
            attacker.At(number % 2 == 0 ? first : second).LoginAsync(TestApi.AdminEmail, "zle haslo")));
        Assert.Equal(5, replies.Count(reply => reply.ErrorCode == "invalid_credentials"));
        Assert.Equal(3, replies.Count(reply => reply.Status == 429 && reply.Response.Headers.RetryAfter is not null));

        // Zablokowany adres nie wejdzie nawet z dobrym hasłem, a inny adres może się zalogować.
        Assert.Equal(429, (await attacker.LoginAsync(TestApi.AdminEmail, TestApi.AdminPassword)).Status);
        Assert.Equal(200, (await first.NewBrowser().LoginAsync(TestApi.AdminEmail, TestApi.AdminPassword)).Status);
    }

    [Fact]
    public async Task Naglowek_z_adresem_od_nieznanego_posrednika_jest_pomijany()
    {
        using var api = new TestApi(database, ("Proxy:TrustedAddresses", "192.0.2.1"));
        List<int> statuses = [];
        for (var number = 0; number < 6; number++)
            statuses.Add((await api.NewBrowser().LoginAsync("nikt-taki", "zle")).Status);
        Assert.Equal([401, 401, 401, 401, 401, 429], statuses);
    }
}
