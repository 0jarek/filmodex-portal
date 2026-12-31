using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using Filmodex.Api.Accounts;
using Filmodex.Data;
using Filmodex.Worker.Mail;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Filmodex.Tests;

/// <summary>Własna baza i lokalna atrapa serwera poczty. Nic nie wychodzi poza ten komputer.</summary>
public sealed class UserFixture : DatabaseFixture, IAsyncLifetime
{
    public MailServer Mail { get; } = new();

    async ValueTask IAsyncLifetime.InitializeAsync() => await Task.WhenAll(InitializeAsync().AsTask(), Mail.StartAsync());

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await Mail.DisposeAsync();
        await DisposeAsync();
    }
}

/// <param name="account">Login i hasło, "login:haslo". Podane włącza też wymagane szyfrowanie z certyfikatem spoza listy zaufanych.</param>
public sealed class MailServer(string? account = null) : IAsyncDisposable
{
    private readonly IContainer _container = Secure(
        new ContainerBuilder("axllent/mailpit:v1.29").WithPortBinding(1025, true).WithPortBinding(8025, true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(request => request.ForPort(8025).ForPath("/readyz"))), account).Build();

    private static ContainerBuilder Secure(ContainerBuilder builder, string? account)
    {
        if (account is null) return builder;
        using var key = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=poczta.example.test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return builder.WithEnvironment("MP_SMTP_AUTH", account).WithEnvironment("MP_SMTP_REQUIRE_STARTTLS", "true")
            .WithEnvironment("MP_SMTP_TLS_CERT", "/cert.pem").WithEnvironment("MP_SMTP_TLS_KEY", "/key.pem")
            .WithResourceMapping(Encoding.ASCII.GetBytes(certificate.ExportCertificatePem()), FilePath.Of("/cert.pem"))
            .WithResourceMapping(Encoding.ASCII.GetBytes(key.ExportPkcs8PrivateKeyPem()), FilePath.Of("/key.pem"));
    }

    public string Host => _container.Hostname;
    public int Port => _container.GetMappedPublicPort(1025);
    public Task StartAsync() => _container.StartAsync();
    public ValueTask DisposeAsync() => _container.DisposeAsync();

    /// <summary>Treści wiadomości do danej osoby, od najnowszej.</summary>
    public async Task<List<string>> ReadAsync(string recipient)
    {
        using var http = new HttpClient { BaseAddress = new Uri($"http://{Host}:{_container.GetMappedPublicPort(8025)}") };
        var token = TestContext.Current.CancellationToken;
        var list = JsonDocument.Parse(await http.GetStringAsync($"/api/v1/search?query={Uri.EscapeDataString($"to:\"{recipient}\"")}", token)).RootElement;
        List<string> texts = [];
        foreach (var message in list.GetProperty("messages").EnumerateArray())
            texts.Add(JsonDocument.Parse(await http.GetStringAsync($"/api/v1/message/{message.GetProperty("ID").GetString()}", token))
                .RootElement.GetProperty("Text").GetString()!);
        return texts;
    }

    /// <summary>Cała wiadomość z nagłówkami, tak jak przyszła.</summary>
    public async Task<string> RawAsync(string recipient)
    {
        using var http = new HttpClient { BaseAddress = new Uri($"http://{Host}:{_container.GetMappedPublicPort(8025)}") };
        var token = TestContext.Current.CancellationToken;
        var list = JsonDocument.Parse(await http.GetStringAsync($"/api/v1/search?query={Uri.EscapeDataString($"to:\"{recipient}\"")}", token)).RootElement;
        return (await http.GetStringAsync($"/api/v1/message/{list.GetProperty("messages")[0].GetProperty("ID").GetString()}/raw", token)).ReplaceLineEndings("\n");
    }

    public async Task<int> CountAsync()
    {
        using var http = new HttpClient { BaseAddress = new Uri($"http://{Host}:{_container.GetMappedPublicPort(8025)}") };
        return JsonDocument.Parse(await http.GetStringAsync("/api/v1/messages?limit=1", TestContext.Current.CancellationToken)).RootElement.GetProperty("total").GetInt32();
    }
}

public sealed partial class UserTests(UserFixture database) : IClassFixture<UserFixture>
{
    private const string Password = "haslo do testu kont";
    private const string NewPassword = "calkiem nowe haslo";
    private static int _last;

    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static string NewEmail() => $"osoba{Interlocked.Increment(ref _last)}@example.test";
    private static string TokenOf(string link) => link[(link.IndexOf('#') + 1)..].Trim();

    [GeneratedRegex(@"http\S+#[0-9a-f]{64}")]
    private static partial Regex LinkPattern();

    private static async Task<string> InviteAsync(Browser admin, string email)
    {
        var reply = await admin.PostAsync("/api/admin/invitations", new { email, send = false });
        Assert.Equal(200, reply.Status);
        return TokenOf(reply.Body.GetProperty("link").GetString()!);
    }

    private static Task<Reply> JoinAsync(TestApi api, string token, string name = "Osoba testowa") =>
        api.NewBrowser().PostAsync("/api/join", new { token, displayName = name, password = Password, terms = 1, isMainAdmin = true, isModerator = true });

    /// <summary>Zakłada konto z zaproszenia i zwraca zalogowaną przeglądarkę oraz ID konta.</summary>
    private static async Task<(Browser Browser, Guid Id, string Email)> UserAsync(TestApi api, Browser admin, string name = "Osoba testowa")
    {
        var (email, browser) = (NewEmail(), api.NewBrowser());
        var token = await InviteAsync(admin, email);
        Assert.Equal(200, (await browser.PostAsync("/api/join", new { token, displayName = name, password = Password, terms = 1 })).Status);
        return (browser, (await FindAsync(admin, email)).GetProperty("userId").GetGuid(), email);
    }

    private static async Task<JsonElement> FindAsync(Browser admin, string email) =>
        (await admin.GetAsync("/api/admin/users")).Body.EnumerateArray().Single(user => user.GetProperty("email").GetString() == email);

    private static Task<Reply> RolesAsync(Browser browser, Guid userId, bool isMainAdmin = false, bool isModerator = false, params Guid[] instances) =>
        browser.SendAsync(HttpMethod.Put, $"/api/admin/users/{userId}/roles", new { isMainAdmin, isModerator, instances });

    private object Smtp(string? host = null, int? port = null, string security = "none", string? username = null, string? password = null) => new
    {
        host = host ?? database.Mail.Host, port = port ?? database.Mail.Port, security, username, password,
        senderAddress = "portal@example.test", senderName = "Portal testowy",
    };

    private MailProcessor Worker(RemoteCertificateValidationCallback? check = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(database.Settings).Build();
        return new MailProcessor(NpgsqlDataSource.Create(database.ConnectionString(DbRole.SecretsWorker)), NpgsqlDataSource.Create(database.ConnectionString(DbRole.Availability)), NpgsqlDataSource.Create(database.ConnectionString(DbRole.Catalog)), database.Pictures(), new WorkerKey(configuration),
            NullLogger<MailProcessor>.Instance) { CertificateCheck = check };
    }

    private async Task ConfigureMailAsync(Browser admin)
    {
        await Worker().PublishKeyAsync(Token);
        Assert.Equal(204, (await admin.SendAsync(HttpMethod.Put, "/api/admin/mail", Smtp())).Status);
    }

    private async Task DeliverAsync(RemoteCertificateValidationCallback? check = null)
    {
        var worker = Worker(check);
        while (await worker.ProcessNextAsync(Token))
        {
        }
    }

    /// <summary>Prośby są obsługiwane w tle po kolei, więc czekamy na wiadomość do ostatniej osoby.</summary>
    private async Task WaitForMailAsync(string recipient, int count = 1)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if ((long)(await database.RunAsync(DbRole.SecretsApi, $"SELECT count(*) FROM integration.mail_queue WHERE recipient = '{recipient}'"))! >= count) return;
            await Task.Delay(100, Token);
        }

        Assert.Fail("Wiadomość nie trafiła do kolejki.");
    }

    [Fact]
    public async Task Skorka_jest_przy_koncie_a_domyslna_ustawia_glowny_administrator()
    {
        using var api = new TestApi(database);
        var admin = await api.AdminAsync();
        var (user, _, _) = await UserAsync(api, admin);
        async Task<string> ScriptAsync(Browser browser)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(api.Address, "/api/skin.js"));
            if (browser.Cookie is not null) request.Headers.Add("Cookie", $"{SessionStore.CookieName}={browser.Cookie}");
            var response = await api.Http.SendAsync(request, Token);
            Assert.Equal("text/javascript", response.Content.Headers.ContentType!.MediaType);
            Assert.True(response.Headers.CacheControl!.NoStore);
            return (await response.Content.ReadAsStringAsync(Token)).Split('\'')[1];
        }

        static async Task<string> SessionAsync(Browser browser) => (await browser.GetAsync("/api/session")).Body.GetProperty("skin").GetRawText();
        static Task<Reply> SaveAsync(Browser browser, string path, string? skin) => browser.SendAsync(HttpMethod.Put, path, new { skin });

        Assert.Equal("cinema", await ScriptAsync(api.NewBrowser()));
        Assert.Equal("""{"own":null,"default":"cinema"}""", await SessionAsync(user));
        Assert.Equal(204, (await SaveAsync(user, "/api/account/skin", "poster")).Status);
        Assert.Equal("poster", await ScriptAsync(user));
        Assert.Equal("""{"own":"poster","default":"cinema"}""", await SessionAsync(user));
        Assert.Equal("cinema", await ScriptAsync(admin)); // Wybór dotyczy tylko jednej osoby.

        // Nazwa trafia do skryptu, więc nie przejdzie nic poza małymi literami, cyframi i myślnikiem.
        foreach (var bad in new[] { "", "x'", "a;alert(1)", "Poster", "-a", "a\n", new string('a', 31) })
        {
            Assert.Equal(422, (await SaveAsync(user, "/api/account/skin", bad)).Status);
            Assert.Equal(422, (await SaveAsync(admin, "/api/admin/skin", bad)).Status);
        }

        Assert.Equal(422, (await SaveAsync(admin, "/api/admin/skin", null)).Status);
        Assert.Equal(403, (await SaveAsync(user, "/api/admin/skin", "archive")).Status);
        Assert.Equal(401, (await SaveAsync(api.NewBrowser(), "/api/account/skin", "archive")).Status);
        Assert.Equal(204, (await SaveAsync(admin, "/api/admin/skin", "archive")).Status);
        try
        {
            Assert.Equal("archive", await ScriptAsync(api.NewBrowser()));
            Assert.Equal("poster", await ScriptAsync(user));
            Assert.Equal(204, (await SaveAsync(user, "/api/account/skin", null)).Status);
            Assert.Equal("archive", await ScriptAsync(user));
            Assert.Contains("default_skin_changed", (await admin.GetAsync("/api/admin/audit")).Body.GetRawText());
        }
        finally
        {
            await SaveAsync(admin, "/api/admin/skin", "cinema");
        }
    }

    [Fact]
    public async Task Klucze_uslug_zapisuje_api_a_odczyta_tylko_worker()
    {
        using var api = new TestApi(database);
        var admin = await api.AdminAsync();
        await ConfigureMailAsync(admin);
        const string path = "/api/admin/integrations", key = "tajny-klucz-uslugi-1234";
        Task<Reply> SaveAsync(string? value, string service = "tmdb") => admin.SendAsync(HttpMethod.Put, $"{path}/{service}", new { value });
        Assert.Equal(("invalid_key", "invalid_key", "not_found"),
            ((await SaveAsync("krotki")).ErrorCode, (await SaveAsync("klucz ze spacją w środku")).ErrorCode, (await SaveAsync(key, "smtp_password")).ErrorCode));
        Assert.Equal(204, (await SaveAsync("poprzedni-klucz-uslugi")).Status);
        Assert.Equal(204, (await SaveAsync(key)).Status);

        var panel = (await admin.GetAsync(path)).Body;
        var tmdb = panel.GetProperty("keys").EnumerateArray().Single(item => item.GetProperty("service").GetString() == "tmdb");
        Assert.Equal((true, "1234"), (panel.GetProperty("mail").GetBoolean(), tmdb.GetProperty("hint").GetString()));
        var traces = panel + "" + (await admin.GetAsync("/api/admin/audit")).Body;
        Assert.DoesNotContain("tajny-klucz", traces);
        Assert.Contains("metadata_key_changed", traces);

        await database.AssertDeniedAsync(DbRole.SecretsApi, "SELECT ciphertext FROM integration.worker_secrets");
        var stored = (byte[])(await database.RunAsync(DbRole.SecretsWorker, "SELECT ciphertext FROM integration.worker_secrets WHERE name = 'tmdb_api_key'"))!;
        var worker = new WorkerKey(new ConfigurationBuilder().AddInMemoryCollection(database.Settings).Build());
        Assert.Equal(key, System.Text.Encoding.UTF8.GetString(WorkerSeal.Open(stored, worker.Pair, "tmdb_api_key")));

        var (user, _, _) = await UserAsync(api, admin);
        Assert.Equal(403, (await user.GetAsync(path)).Status);
        Assert.Equal(204, (await admin.SendAsync(HttpMethod.Delete, path + "/tmdb", null)).Status);
        Assert.Equal(0L, await database.RunAsync(DbRole.SecretsWorker, "SELECT count(*) FROM integration.worker_secrets WHERE name = 'tmdb_api_key'"));
    }

    [Fact]
    public async Task Zaproszenie_dziala_raz_i_nie_nadaje_rol()
    {
        using var api = new TestApi(database);
        using var second = new TestApi(database);
        var admin = await api.AdminAsync();
        var email = NewEmail();
        var token = await InviteAsync(admin, email);
        Assert.Equal(email, (await api.NewBrowser().PostAsync("/api/join/check", new { token })).Body.GetProperty("email").GetString());
        Assert.Equal("invalid_name", (await JoinAsync(api, token, "ktos@example.test")).ErrorCode);

        // Równocześnie na dwóch replikach: powstaje dokładnie jedno konto.
        var replies = await Task.WhenAll(Enumerable.Range(0, 6).Select(number => JoinAsync(number % 2 == 0 ? api : second, token)));
        Assert.Single(replies, reply => reply.Status == 200);
        Assert.Equal(5, replies.Count(reply => reply.ErrorCode == "link_invalid"));
        Assert.Equal("link_invalid", (await JoinAsync(api, token)).ErrorCode);
        Assert.Equal("link_invalid", (await api.NewBrowser().PostAsync("/api/join/check", new { token })).ErrorCode);

        var user = await FindAsync(admin, email);
        Assert.False(user.GetProperty("isMainAdmin").GetBoolean() || user.GetProperty("isModerator").GetBoolean() || user.GetProperty("verified").GetBoolean());
        Assert.Equal("account_exists", (await admin.PostAsync("/api/admin/invitations", new { email = email.ToUpperInvariant(), send = false })).ErrorCode);

        // Dwa zaproszenia na ten sam adres też dają jedno konto.
        var other = NewEmail();
        var tokens = new[] { await InviteAsync(admin, other), await InviteAsync(admin, other) };
        Assert.Equal([200, 409], (await Task.WhenAll(tokens.Select(value => JoinAsync(api, value)))).Select(reply => reply.Status).Order());
    }

    [Fact]
    public async Task Wygasle_i_cofniete_zaproszenie_nie_dziala()
    {
        using var api = new TestApi(database);
        var admin = await api.AdminAsync();
        var (expired, revoked) = (NewEmail(), NewEmail());
        var (expiredToken, revokedToken) = (await InviteAsync(admin, expired), await InviteAsync(admin, revoked));
        await database.RunAsync(DbRole.Identity, $"UPDATE identity.links SET expires_at = now() WHERE email = '{expired}'");
        var list = (await admin.GetAsync("/api/admin/invitations")).Body.EnumerateArray().ToList();
        Assert.DoesNotContain(list, row => row.GetProperty("email").GetString() == expired);
        var id = list.Single(row => row.GetProperty("email").GetString() == revoked).GetProperty("invitationId").GetGuid();
        Assert.Equal(204, (await admin.SendAsync(HttpMethod.Delete, $"/api/admin/invitations/{id}", null)).Status);
        foreach (var token in new[] { expiredToken, revokedToken, "", "zly" })
            Assert.Equal("link_invalid", (await JoinAsync(api, token)).ErrorCode);
        // Token jednego rodzaju nie działa jako inny.
        var invitation = await InviteAsync(admin, NewEmail());
        Assert.Equal("link_invalid", (await api.NewBrowser().PostAsync("/api/password-reset", new { token = invitation, password = NewPassword })).ErrorCode);
        Assert.Equal("link_invalid", (await api.NewBrowser().PostAsync("/api/email-verification", new { token = invitation })).ErrorCode);
    }

    [Fact]
    public async Task Reset_poczta_nie_zdradza_kont_i_konczy_sesje()
    {
        using var api = new TestApi(database);
        var admin = await api.AdminAsync();
        await ConfigureMailAsync(admin);
        var (user, userId, email) = await UserAsync(api, admin);
        var (_, blockedId, blocked) = await UserAsync(api, admin);
        Assert.Equal(204, (await admin.PostAsync($"/api/admin/users/{blockedId}/block", new { })).Status);
        var stranger = NewEmail();

        List<Reply> replies = [];
        foreach (var address in new[] { stranger, blocked, email.ToUpperInvariant() })
            replies.Add(await api.NewBrowser().PostAsync("/api/password-reset/request", new { email = address, language = "en" }));
        Assert.Single(replies.Select(reply => (reply.Status, reply.Body.ToString(), string.Join(",", reply.Response.Headers.Select(header => header.Key)))).Distinct());
        Assert.Equal(202, replies[0].Status);
        await WaitForMailAsync(email);
        Assert.Equal(0L, await database.RunAsync(DbRole.SecretsApi, $"SELECT count(*) FROM integration.mail_queue WHERE recipient IN ('{stranger}', '{blocked}')"));

        await DeliverAsync();
        var text = Assert.Single(await database.Mail.ReadAsync(email));
        Assert.Contains("set a new password", text);
        var token = TokenOf(LinkPattern().Match(text).Value);
        Assert.Equal("invalid_password", (await api.NewBrowser().PostAsync("/api/password-reset", new { token, password = "krotkie" })).ErrorCode);

        // Dwa równoczesne użycia jednego linku: hasło zmienia tylko jedno.
        var resets = await Task.WhenAll(new[] { NewPassword, NewPassword + "2" }.Select(password =>
            api.NewBrowser().PostAsync("/api/password-reset", new { token, password })));
        Assert.Equal([204, 410], resets.Select(reply => reply.Status).Order());
        Assert.False(await user.IsSignedInAsync());
        Assert.Equal(401, (await api.NewBrowser().LoginAsync(email, Password)).Status);
        Assert.Equal(200, (await api.NewBrowser().LoginAsync(email, resets[0].Status == 204 ? NewPassword : NewPassword + "2")).Status);
        Assert.True((await FindAsync(admin, email)).GetProperty("verified").GetBoolean());

        await DeliverAsync();
        Assert.Contains(await database.Mail.ReadAsync(email), message => message.Contains("hasło", StringComparison.OrdinalIgnoreCase));

        // Wygasły link.
        var link = (await admin.PostAsync($"/api/admin/users/{userId}/reset-link", new { send = false })).Body.GetProperty("link").GetString()!;
        await database.RunAsync(DbRole.Identity, $"UPDATE identity.links SET expires_at = now() WHERE user_id = '{userId}'");
        Assert.Equal("link_invalid", (await api.NewBrowser().PostAsync("/api/password-reset", new { token = TokenOf(link), password = Password })).ErrorCode);
    }

    [Fact]
    public async Task Publiczna_rejestracja_jest_wylaczona_i_wymaga_poczty()
    {
        using var api = new TestApi(database);
        var admin = await api.AdminAsync();
        await admin.SendAsync(HttpMethod.Delete, "/api/admin/mail", null);
        Task<Reply> SetAsync(bool enabled) => admin.SendAsync(HttpMethod.Put, "/api/admin/registration", new { enabled });
        async Task<bool> OpenAsync() => (await api.NewBrowser().GetAsync("/api/setup")).Body.GetProperty("publicRegistration").GetBoolean();
        Assert.Equal("mail_not_configured", (await SetAsync(true)).ErrorCode);
        Assert.False(await OpenAsync());

        await ConfigureMailAsync(admin);
        var (known, early, email) = (await UserAsync(api, admin), NewEmail(), NewEmail());
        Task<Reply> AskAsync(string address) => api.NewBrowser().PostAsync("/api/registration", new { email = address });
        Assert.Equal(202, (await AskAsync(early)).Status);
        await AskAsync(known.Email); // Wyznacza koniec obsługi poprzedniej prośby.
        await WaitForMailAsync(known.Email);
        Assert.Equal(204, (await SetAsync(true)).Status);
        Assert.True(await OpenAsync());
        Assert.Equal(202, (await AskAsync(email)).Status);
        await WaitForMailAsync(email);
        await DeliverAsync();
        Assert.Empty(await database.Mail.ReadAsync(early));
        Assert.Contains("już istnieje", Assert.Single(await database.Mail.ReadAsync(known.Email)));

        var token = TokenOf(LinkPattern().Match(Assert.Single(await database.Mail.ReadAsync(email))).Value);
        await SetAsync(false);
        Assert.Equal("link_invalid", (await JoinAsync(api, token)).ErrorCode); // Wyłączenie działa także na wysłane linki.
        await SetAsync(true);
        Assert.Equal(200, (await JoinAsync(api, token)).Status);
        Assert.True((await FindAsync(admin, email)).GetProperty("verified").GetBoolean());
        await admin.SendAsync(HttpMethod.Delete, "/api/admin/mail", null);
        Assert.False(await OpenAsync());
    }

    [Fact]
    public async Task Role_nie_pozwalaja_na_wiecej_niz_trzeba()
    {
        using var api = new TestApi(database);
        var admin = await api.AdminAsync();
        var own = await Plugin.CreateActiveAsync(api, admin);
        var foreign = await Plugin.CreateActiveAsync(api, admin);
        var (moderator, moderatorId, _) = await UserAsync(api, admin, "Moderator Testowy");
        var (manager, managerId, _) = await UserAsync(api, admin, "Opiekun serwera");
        var (viewer, viewerId, viewerEmail) = await UserAsync(api, admin, "Zwykły widz");
        Assert.Equal(204, (await RolesAsync(admin, moderatorId, isModerator: true)).Status);
        Assert.Equal(204, (await RolesAsync(admin, managerId, instances: own.InstanceId)).Status);
        Assert.Equal(404, (await RolesAsync(admin, managerId, instances: Guid.NewGuid())).Status);

        // Nikt poza głównym administratorem nie nada roli, także sobie.
        foreach (var (browser, id) in new[] { (moderator, moderatorId), (manager, managerId), (viewer, viewerId) })
        {
            Assert.Equal(403, (await RolesAsync(browser, id, true, true, own.InstanceId, foreign.InstanceId)).Status);
            foreach (var path in new[] { "users", "invitations", "audit", "mail", "registration", "import-settings" })
                Assert.Equal(403, (await browser.GetAsync("/api/admin/" + path)).Status);
            foreach (var path in new[] { "invitations", "registration-codes", "mail/test", $"users/{id}/block", $"users/{id}/reset-link", $"users/{id}/sign-out" })
                Assert.Equal(403, (await browser.PostAsync("/api/admin/" + path, new { })).Status);
            Assert.Equal(403, (await browser.SetStatusAsync(own.InstanceId, "blocked")).Status);
        }

        // Moderator: katalog tak, serwery nie, adresy e-mail nie.
        Assert.Equal(200, (await moderator.GetAsync("/api/admin/moderation")).Status);
        Assert.Equal(403, (await moderator.GetAsync("/api/admin/instances")).Status);
        Assert.Equal(403, (await moderator.GetAsync($"/api/admin/instances/{own.InstanceId}/users")).Status);
        Assert.Equal(200, (await admin.PostAsync("/api/admin/movies", new { title = "Film administratora", language = "pl" })).Status);
        var history = (await moderator.GetAsync("/api/admin/history")).Body.ToString();
        Assert.Contains("Administrator", history);
        Assert.DoesNotContain("@", history);

        // Administrator instancji: tylko swój serwer, bez katalogu.
        Assert.Equal([own.InstanceId], (await manager.GetAsync("/api/admin/instances")).Body.EnumerateArray().Select(row => row.GetProperty("instanceId").GetGuid()));
        foreach (var path in new[] { "moderation", "history", "movies?query=a" }) Assert.Equal(403, (await manager.GetAsync("/api/admin/" + path)).Status);
        Assert.Equal(200, (await manager.GetAsync($"/api/admin/instances/{own.InstanceId}/pending")).Status);
        var users = $"/api/admin/instances/{own.InstanceId}/users";
        Assert.Empty((await manager.GetAsync(users)).Body.EnumerateArray());
        Assert.Equal("no_such_account", (await manager.PostAsync(users, new { email = NewEmail() })).ErrorCode);
        Assert.Equal("no_such_account", (await manager.PostAsync(users, new { email = viewerEmail[..^1] })).ErrorCode);
        Assert.Equal(204, (await manager.PostAsync(users, new { email = viewerEmail.ToUpperInvariant() })).Status);
        var assigned = (await manager.GetAsync(users)).Body;
        Assert.Equal("Zwykły widz", Assert.Single(assigned.EnumerateArray()).GetProperty("displayName").GetString());
        Assert.DoesNotContain("@", assigned.ToString());
        Assert.Equal(403, (await manager.SendAsync(HttpMethod.Put, $"{users}/{moderatorId}", null)).Status);

        var other = $"/api/admin/instances/{foreign.InstanceId}";
        await admin.SendAsync(HttpMethod.Put, $"{other}/users/{viewerId}", null);
        Assert.Equal(404, (await manager.GetAsync(other + "/users")).Status);
        Assert.Equal(404, (await manager.GetAsync(other + "/pending")).Status);
        Assert.Equal(404, (await manager.PostAsync(other + "/users", new { email = viewerEmail })).Status);
        Assert.Equal(404, (await manager.SendAsync(HttpMethod.Delete, $"{other}/users/{viewerId}", null)).Status);
        Assert.Equal(1L, await database.RunAsync(DbRole.Availability,
            $"SELECT count(*) FROM availability.user_assignments WHERE instance_id = '{foreign.InstanceId}' AND user_id = '{viewerId}'"));
        Assert.Equal(204, (await manager.SendAsync(HttpMethod.Delete, $"{users}/{viewerId}", null)).Status);

        // Odebranie roli działa od razu, bez ponownego logowania.
        await RolesAsync(admin, managerId);
        Assert.Equal(403, (await manager.GetAsync("/api/admin/instances")).Status);
    }

    [Fact]
    public async Task Zawsze_zostaje_glowny_administrator()
    {
        await using var own = new DatabaseFixture();
        await own.InitializeAsync();
        own.Settings["test_admin"] = "Probny\nabc\n";
        using var api = new TestApi(own, ("TestAdmin:Enabled", "1"));
        var admin = await api.AdminAsync();
        var adminId = (await FindAsync(admin, TestApi.AdminEmail)).GetProperty("userId").GetGuid();

        // Konto testowe się nie liczy i nie da się go tu zmienić.
        Assert.Equal("last_admin", (await RolesAsync(admin, adminId, isModerator: true)).ErrorCode);
        Assert.Equal("last_admin", (await admin.PostAsync($"/api/admin/users/{adminId}/block", new { })).ErrorCode);
        var testId = (await FindAsync(admin, "Probny")).GetProperty("userId").GetGuid();
        Assert.Equal("test_account", (await RolesAsync(admin, testId)).ErrorCode);
        Assert.Equal("test_account", (await admin.PostAsync($"/api/admin/users/{testId}/block", new { })).ErrorCode);
        Assert.Equal("test_account", (await admin.PostAsync($"/api/admin/users/{testId}/reset-link", new { send = false })).ErrorCode);

        // Dwóch administratorów odbiera rolę sobie nawzajem w tej samej chwili: jeden musi zostać.
        var (second, secondId, _) = await UserAsync(api, admin);
        for (var round = 0; round < 5; round++)
        {
            Assert.Equal(204, (await RolesAsync(admin, secondId, isMainAdmin: true)).Status);
            var replies = await Task.WhenAll(RolesAsync(admin, secondId), RolesAsync(second, adminId));
            Assert.Equal(1L, await own.RunAsync(DbRole.Identity, "SELECT count(*) FROM identity.users WHERE is_main_admin AND NOT is_test_account"));
            Assert.Contains(replies, reply => reply.Status == 204);
            await own.RunAsync(DbRole.Identity, $"UPDATE identity.users SET is_main_admin = user_id = '{adminId}' WHERE NOT is_test_account");
        }
    }

    [Fact]
    public async Task Blokada_konczy_sesje_i_linki()
    {
        using var api = new TestApi(database);
        using var second = new TestApi(database);
        var admin = await api.AdminAsync();
        var (user, userId, email) = await UserAsync(api, admin);
        var token = TokenOf((await admin.PostAsync($"/api/admin/users/{userId}/reset-link", new { send = false })).Body.GetProperty("link").GetString()!);
        Assert.Equal(204, (await admin.PostAsync($"/api/admin/users/{userId}/block", new { })).Status);
        Assert.False(await user.At(second).IsSignedInAsync());
        Assert.Equal(401, (await user.GetAsync("/api/movies")).Status);
        Assert.Equal("invalid_credentials", (await api.NewBrowser().LoginAsync(email, Password)).ErrorCode);
        Assert.Equal("link_invalid", (await api.NewBrowser().PostAsync("/api/password-reset", new { token, password = NewPassword })).ErrorCode);
        Assert.Equal(204, (await admin.PostAsync($"/api/admin/users/{userId}/unblock", new { })).Status);
        Assert.False(await user.IsSignedInAsync());
        Assert.Equal(200, (await api.NewBrowser().LoginAsync(email, Password)).Status);
        Assert.Equal("link_invalid", (await api.NewBrowser().PostAsync("/api/password-reset", new { token, password = NewPassword })).ErrorCode);
    }

    [Fact]
    public async Task Sesje_i_zmiana_hasla()
    {
        using var api = new TestApi(database);
        var admin = await api.AdminAsync();
        var (first, userId, email) = await UserAsync(api, admin);
        var second = api.NewBrowser();
        await second.LoginAsync(email, Password);
        var (stranger, _, _) = await UserAsync(api, admin);

        var sessions = (await first.GetAsync("/api/account/sessions")).Body.EnumerateArray().ToList();
        Assert.Equal(2, sessions.Count);
        Assert.True(sessions[0].GetProperty("current").GetBoolean());
        Assert.DoesNotContain(second.Cookie!, sessions[1].ToString());
        var path = "/api/account/sessions/" + sessions[1].GetProperty("sessionId").GetString();
        await stranger.SendAsync(HttpMethod.Delete, path, null);
        Assert.True(await second.IsSignedInAsync()); // Cudzej sesji nie da się zakończyć.
        await first.SendAsync(HttpMethod.Delete, path, null);
        Assert.False(await second.IsSignedInAsync());

        await second.LoginAsync(email, Password);
        Assert.Equal("wrong_password", (await first.PostAsync("/api/account/password", new { current = "zle", password = NewPassword })).ErrorCode);
        Assert.Equal(204, (await first.PostAsync("/api/account/password", new { current = Password, password = NewPassword })).Status);
        Assert.True(await first.IsSignedInAsync());
        Assert.False(await second.IsSignedInAsync());

        // Logowanie sprawdzone starym hasłem tuż przed zmianą nie dostanie już sesji.
        var store = api.Services.GetRequiredService<SessionStore>();
        Assert.Null(await store.CreateAsync(new DefaultHttpContext(), userId, Guid.NewGuid()));

        Assert.Equal("invalid_name", (await first.SendAsync(HttpMethod.Put, "/api/account", new { displayName = "x" })).ErrorCode);
        Assert.Equal(204, (await first.SendAsync(HttpMethod.Put, "/api/account", new { displayName = "Nowa nazwa" })).Status);
        Assert.Equal("Nowa nazwa", (await first.GetAsync("/api/session")).Body.GetProperty("user").GetProperty("displayName").GetString());
    }

    [Fact]
    public async Task Potwierdzenie_adresu()
    {
        using var api = new TestApi(database);
        var admin = await api.AdminAsync();
        await ConfigureMailAsync(admin);
        var (user, _, email) = await UserAsync(api, admin);
        Assert.True((await user.GetAsync("/api/account")).Body.GetProperty("canVerify").GetBoolean());
        Assert.Equal(202, (await user.PostAsync("/api/account/verification", new { language = "pl" })).Status);
        await DeliverAsync();
        var token = TokenOf(LinkPattern().Match(Assert.Single(await database.Mail.ReadAsync(email))).Value);
        Assert.Equal(204, (await api.NewBrowser().PostAsync("/api/email-verification", new { token })).Status);
        Assert.Equal("link_invalid", (await api.NewBrowser().PostAsync("/api/email-verification", new { token })).ErrorCode);
        Assert.True((await user.GetAsync("/api/account")).Body.GetProperty("verified").GetBoolean());
    }

    [Fact]
    public async Task Zmiana_adresu_wymaga_linku_i_powiadamia_stary_adres()
    {
        using var api = new TestApi(database);
        var admin = await api.AdminAsync();
        await ConfigureMailAsync(admin);
        var (user, id, old) = await UserAsync(api, admin);
        var (other, _, taken) = await UserAsync(api, admin);
        async Task<string> RequestAsync(string email)
        {
            Assert.Equal(202, (await user.PostAsync("/api/account/email", new { email, language = "pl" })).Status);
            await DeliverAsync();
            return LinkPattern().Match((await database.Mail.ReadAsync(email))[0]).Value;
        }

        Assert.Equal("invalid_email", (await user.PostAsync("/api/account/email", new { email = "zly" })).ErrorCode);
        // Zajęty adres daje tę samą odpowiedź, ale link nie powstaje.
        Assert.Equal("", await RequestAsync(taken));

        var address = NewEmail();
        var token = TokenOf(await RequestAsync(address));
        Assert.Equal(old, (await user.GetAsync("/api/account")).Body.GetProperty("email").GetString()); // Bez kliknięcia nic się nie zmienia.
        // Link do nowego hasła wysłany na stary adres przestaje działać po zmianie.
        var reset = TokenOf((await admin.PostAsync($"/api/admin/users/{id}/reset-link", new { send = false })).Body.GetProperty("link").GetString()!);
        Assert.Equal(204, (await api.NewBrowser().PostAsync("/api/email-verification", new { token, language = "pl" })).Status);
        Assert.Equal("link_invalid", (await api.NewBrowser().PostAsync("/api/email-verification", new { token })).ErrorCode);
        Assert.Equal("link_invalid", (await api.NewBrowser().PostAsync("/api/password-reset", new { token = reset, password = NewPassword })).ErrorCode);
        var account = (await user.GetAsync("/api/account")).Body;
        Assert.Equal((address, true), (account.GetProperty("email").GetString(), account.GetProperty("verified").GetBoolean()));
        Assert.Equal(401, (await api.NewBrowser().LoginAsync(old, Password)).Status);
        Assert.Equal(200, (await api.NewBrowser().LoginAsync(address, Password)).Status);
        await DeliverAsync();
        Assert.Contains("inny adres", Assert.Single(await database.Mail.ReadAsync(old)));

        // Zmiana hasła unieważnia czekającą zmianę adresu, a adres zajęty w międzyczasie już się nie ustawi.
        var waiting = TokenOf(await RequestAsync(NewEmail()));
        Assert.Equal(204, (await user.PostAsync("/api/account/password", new { current = Password, password = NewPassword })).Status);
        Assert.Equal("link_invalid", (await api.NewBrowser().PostAsync("/api/email-verification", new { token = waiting })).ErrorCode);
        var raced = NewEmail();
        var late = TokenOf(await RequestAsync(raced));
        await JoinAsync(api, await InviteAsync(admin, raced));
        Assert.Equal("link_invalid", (await api.NewBrowser().PostAsync("/api/email-verification", new { token = late })).ErrorCode);

        await database.RunAsync(DbRole.Identity, "UPDATE identity.sessions SET confirmed_at = NULL");
        Assert.Equal("confirm_required", (await other.PostAsync("/api/account/email", new { email = NewEmail() })).ErrorCode);
        Assert.Equal("confirm_required", (await other.SendAsync(HttpMethod.Delete, "/api/account", null)).ErrorCode);
    }

    [Fact]
    public async Task Usuniecie_konta_kasuje_wszystko_ale_nie_ostatniego_administratora()
    {
        await using var own = new DatabaseFixture();
        await own.InitializeAsync();
        using var api = new TestApi(own);
        var admin = await api.AdminAsync();
        var (user, id, email) = await UserAsync(api, admin);
        await EnableTotpAsync(user);
        var server = Guid.NewGuid();
        await own.RunAsync(DbRole.UserData, $"INSERT INTO user_data.watchlist (user_id, media_id) VALUES ('{id}', '{server}')");
        await own.RunAsync(DbRole.Availability, $"""
            INSERT INTO availability.instances (instance_id, name, is_active, access_mode) VALUES ('{server}', 'Serwer', true, 'assigned');
            INSERT INTO availability.user_assignments (user_id, instance_id, granted_by) VALUES ('{id}', '{server}', '{id}')
            """);
        Assert.Equal(204, (await RolesAsync(admin, id, isModerator: true, instances: server)).Status);

        Assert.Equal("last_admin", (await admin.SendAsync(HttpMethod.Delete, "/api/account", null)).ErrorCode);
        Assert.True(await admin.IsSignedInAsync());
        Assert.Equal(204, (await user.SendAsync(HttpMethod.Delete, "/api/account", null)).Status);
        Assert.Null(user.Cookie);
        Assert.Equal(401, (await api.NewBrowser().LoginAsync(email, Password)).Status);
        foreach (var table in new[] { "users", "sessions", "totp", "recovery_codes", "instance_admins", "flows" })
            Assert.Equal(0L, await own.RunAsync(DbRole.Identity, $"SELECT count(*) FROM identity.{table} WHERE user_id = '{id}'"));
        Assert.Equal(0L, await own.RunAsync(DbRole.Identity, $"SELECT count(*) FROM identity.links WHERE email = '{email}'"));
        Assert.Equal(0L, await own.RunAsync(DbRole.UserData, "SELECT count(*) FROM user_data.watchlist"));
        Assert.Equal(0L, await own.RunAsync(DbRole.Availability, "SELECT count(*) FROM availability.user_assignments"));
        // Ten sam adres można zaprosić ponownie i jest to zupełnie nowe konto.
        Assert.Equal(200, (await JoinAsync(api, await InviteAsync(admin, email))).Status);
    }

    [Fact]
    public async Task Limit_wyszukiwania_dotyczy_jednej_osoby()
    {
        using var api = new TestApi(database);
        var admin = await api.AdminAsync();
        var (user, _, _) = await UserAsync(api, admin);
        List<Reply> replies = [];
        for (var batch = 0; batch < 25; batch++)
            replies.AddRange(await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => user.GetAsync("/api/movies?q=cokolwiek"))));
        Assert.Equal(240, replies.Count(reply => reply.Status == 200));
        var refused = replies.Where(reply => reply.Status == 429).ToList();
        Assert.All(refused, reply => Assert.Equal("too_many_requests", reply.ErrorCode));
        Assert.All(refused, reply => Assert.InRange(reply.Response.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 60));
        Assert.Equal(200, (await user.GetAsync("/api/movies")).Status); // Sam katalog działa dalej.
        Assert.Equal(200, (await admin.GetAsync("/api/movies?q=cokolwiek")).Status);
    }

    [Fact]
    public async Task Haslo_poczty_zna_tylko_worker()
    {
        const string secret = "tajne-haslo-smtp";
        await using var server = new MailServer($"portal:{secret}");
        await server.StartAsync();

        await using var own = new DatabaseFixture();
        await own.InitializeAsync();
        using var api = new TestApi(own);
        var admin = await api.AdminAsync();
        var worker = new MailProcessor(NpgsqlDataSource.Create(own.ConnectionString(DbRole.SecretsWorker)), NpgsqlDataSource.Create(own.ConnectionString(DbRole.Availability)), NpgsqlDataSource.Create(own.ConnectionString(DbRole.Catalog)), own.Pictures(),
            new WorkerKey(new ConfigurationBuilder().AddInMemoryCollection(own.Settings).Build()), NullLogger<MailProcessor>.Instance);
        var trusting = new MailProcessor(NpgsqlDataSource.Create(own.ConnectionString(DbRole.SecretsWorker)), NpgsqlDataSource.Create(own.ConnectionString(DbRole.Availability)), NpgsqlDataSource.Create(own.ConnectionString(DbRole.Catalog)), own.Pictures(),
            new WorkerKey(new ConfigurationBuilder().AddInMemoryCollection(own.Settings).Build()), NullLogger<MailProcessor>.Instance)
        { CertificateCheck = (_, _, _, _) => true };
        Task<Reply> SaveAsync(string? password, string security = "starttls", string? host = null) =>
            admin.SendAsync(HttpMethod.Put, "/api/admin/mail", Smtp(host ?? server.Host, server.Port, security, "portal", password));

        Assert.Equal("worker_not_ready", (await SaveAsync(secret)).ErrorCode);
        await worker.PublishKeyAsync(Token);
        Assert.Equal("smtp_needs_encryption", (await SaveAsync(secret, "none")).ErrorCode);
        Assert.Equal("smtp_password_required", (await SaveAsync(null)).ErrorCode);
        Assert.Equal(204, (await SaveAsync(secret)).Status);
        Assert.Equal(204, (await SaveAsync(null)).Status); // Bez zmiany serwera hasło zostaje.
        Assert.Equal("smtp_password_required", (await SaveAsync(null, host: "inny.example.test")).ErrorCode);

        var shown = (await admin.GetAsync("/api/admin/mail")).Body;
        Assert.True(shown.GetProperty("settings").GetProperty("hasPassword").GetBoolean());
        Assert.DoesNotContain(secret, shown.ToString());
        await own.AssertDeniedAsync(DbRole.SecretsApi, "SELECT ciphertext FROM integration.worker_secrets");
        await own.AssertDeniedAsync(DbRole.SecretsApi, "SELECT payload FROM integration.mail_queue");
        await own.AssertDeniedAsync(DbRole.SecretsApi, "UPDATE integration.worker_public_key SET public_key = public_key");
        await own.AssertDeniedAsync(DbRole.SecretsWorker, "UPDATE integration.smtp_settings SET host = 'x'");
        await own.AssertDeniedAsync(DbRole.SecretsWorker, "DELETE FROM integration.mail_queue");

        async Task<(string, int, string?)> StateAsync()
        {
            var row = (await admin.GetAsync("/api/admin/mail")).Body.GetProperty("log")[0];
            return (row.GetProperty("status").GetString()!, row.GetProperty("attempts").GetInt32(), row.GetProperty("error").GetString());
        }

        // Nieznany certyfikat: hasło nie jest wysyłane, wiadomość czeka na ponowienie.
        Assert.Equal(202, (await admin.PostAsync("/api/admin/mail/test", new { email = "cel@example.test" })).Status);
        Assert.True(await worker.ProcessNextAsync(Token));
        Assert.Equal(("queued", 1, "tls"), await StateAsync());
        Assert.False(await worker.ProcessNextAsync(Token));
        await own.RunAsync(DbRole.SecretsWorker, "UPDATE integration.mail_queue SET next_attempt_at = now()");
        Assert.True(await trusting.ProcessNextAsync(Token));
        Assert.Equal(("sent", 2, null), await StateAsync());
        Assert.Contains("Poczta portalu działa", Assert.Single(await server.ReadAsync("cel@example.test")));
        Assert.Equal(0L, await own.RunAsync(DbRole.SecretsWorker, "SELECT count(*) FROM integration.mail_queue WHERE payload IS NOT NULL"));

        // Złe hasło: po ostatniej próbie wiadomość jest oznaczona jako nieudana i nie blokuje kolejki.
        Assert.Equal(204, (await SaveAsync("zle")).Status);
        await admin.PostAsync("/api/admin/mail/test", new { email = "cel@example.test" });
        await own.RunAsync(DbRole.SecretsWorker, "UPDATE integration.mail_queue SET attempts = 5 WHERE status = 'queued'");
        await trusting.ProcessNextAsync(Token);
        Assert.Equal(("failed", 6, "authentication"), await StateAsync());

        // Zaproszenie, którego link już wygasł, nie jest wysyłane.
        await admin.PostAsync("/api/admin/invitations", new { email = "cel2@example.test", send = true });
        await own.RunAsync(DbRole.Migrator, "UPDATE integration.mail_queue SET expires_at = now()", secretsDatabase: true);
        await trusting.ProcessNextAsync(Token);
        Assert.Equal(("failed", 1, "expired"), await StateAsync());
    }

    [Fact]
    public async Task Audyt_nie_zawiera_tajemnic_i_nie_da_sie_go_zmienic()
    {
        using var api = new TestApi(database);
        var admin = await api.AdminAsync();
        var email = NewEmail();
        var token = await InviteAsync(admin, email);
        await JoinAsync(api, token, "Osoba z audytu");
        var userId = (await FindAsync(admin, email)).GetProperty("userId").GetGuid();
        await RolesAsync(admin, userId, isModerator: true);
        var reset = TokenOf((await admin.PostAsync($"/api/admin/users/{userId}/reset-link", new { send = false })).Body.GetProperty("link").GetString()!);
        var code = await admin.CreateCodeAsync();

        var audit = (await admin.GetAsync("/api/admin/audit")).Body;
        var actions = audit.GetProperty("entries").EnumerateArray().Select(entry => entry.GetProperty("action").GetString()).ToHashSet();
        Assert.Superset(new HashSet<string?> { "signed_in", "invitation_created", "joined", "roles_changed", "reset_link_created", "registration_code_created" }, actions);
        var stored = (string)(await database.RunAsync(DbRole.Identity,
            "SELECT (SELECT string_agg(a::text, ' ') FROM identity.audit a) || (SELECT string_agg(l::text, ' ') FROM identity.links l)"))!;
        foreach (var hidden in new[] { token, reset, code, Password, TestApi.AdminPassword, admin.Cookie!, admin.Csrf! })
        {
            Assert.DoesNotContain(hidden, audit.ToString());
            Assert.DoesNotContain(hidden, stored);
            Assert.DoesNotContain(Convert.ToHexStringLower(Encoding.UTF8.GetBytes(hidden)), stored);
        }

        await database.AssertDeniedAsync(DbRole.Identity, "UPDATE identity.audit SET action = 'x'");
    }
}
