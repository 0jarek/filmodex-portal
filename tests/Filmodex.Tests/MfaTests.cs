using System.Buffers.Binary;
using System.Formats.Cbor;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Filmodex.Api.Accounts;
using Filmodex.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Filmodex.Tests;

/// <summary>Programowy klucz passkey: podpisuje tak jak telefon lub klucz sprzętowy.</summary>
public sealed class FakeAuthenticator(string origin = "http://localhost:8090", string rpId = "localhost")
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] _id = RandomNumberGenerator.GetBytes(32);
    private byte[] _user = [];
    public uint Counter { get; set; }
    public byte Flags { get; set; } = 0x05; // Obecność i sprawdzenie użytkownika.

    private static string Text(byte[] value) => Base64UrlEncoder.Encode(value);

    private byte[] ClientData(string type, JsonElement options) => JsonSerializer.SerializeToUtf8Bytes(
        new { type, challenge = options.GetProperty("challenge").GetString(), origin, crossOrigin = false });

    private byte[] AuthenticatorData(byte flags)
    {
        var counter = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(counter, ++Counter);
        return [.. SHA256.HashData(Encoding.UTF8.GetBytes(rpId)), flags, .. counter];
    }

    public object Create(JsonElement options)
    {
        _user = Base64UrlEncoder.DecodeBytes(options.GetProperty("user").GetProperty("id").GetString());
        var point = _key.ExportParameters(false).Q;
        var cose = new CborWriter(CborConformanceMode.Ctap2Canonical);
        cose.WriteStartMap(5);
        foreach (var (key, value) in new[] { (1, 2), (3, -7), (-1, 1) }) { cose.WriteInt32(key); cose.WriteInt32(value); }
        cose.WriteInt32(-2); cose.WriteByteString(point.X!);
        cose.WriteInt32(-3); cose.WriteByteString(point.Y!);
        cose.WriteEndMap();
        byte[] data = [.. AuthenticatorData((byte)(Flags | 0x40)), .. new byte[16], 0, (byte)_id.Length, .. _id, .. cose.Encode()];

        var attestation = new CborWriter(CborConformanceMode.Ctap2Canonical);
        attestation.WriteStartMap(3);
        attestation.WriteTextString("fmt"); attestation.WriteTextString("none");
        attestation.WriteTextString("attStmt"); attestation.WriteStartMap(0); attestation.WriteEndMap();
        attestation.WriteTextString("authData"); attestation.WriteByteString(data);
        attestation.WriteEndMap();
        return new
        {
            id = Text(_id), rawId = Text(_id), type = "public-key", clientExtensionResults = new { },
            response = new { clientDataJSON = Text(ClientData("webauthn.create", options)), attestationObject = Text(attestation.Encode()), transports = new[] { "internal" } },
        };
    }

    public object Sign(JsonElement options)
    {
        var (client, data) = (ClientData("webauthn.get", options), AuthenticatorData(Flags));
        var signature = _key.SignData([.. data, .. SHA256.HashData(client)], HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        return new
        {
            id = Text(_id), rawId = Text(_id), type = "public-key", clientExtensionResults = new { },
            response = new { clientDataJSON = Text(client), authenticatorData = Text(data), signature = Text(signature), userHandle = Text(_user) },
        };
    }
}

/// <summary>Lokalna atrapa Google: opis, klucze i wymiana kodu na token. Działa w procesie testów.</summary>
public sealed class FakeGoogle : IAsyncDisposable
{
    public const string ClientId = "klient-testowy";
    public const string ClientSecret = "sekret-klienta-google";
    private readonly RsaSecurityKey _key = new(RSA.Create(2048)) { KeyId = "k1" };
    private readonly Dictionary<string, (string Challenge, Func<string> Token)> _codes = [];
    private readonly WebApplication _app;

    public FakeGoogle()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        _app.MapGet("/.well-known/openid-configuration", () => new
        {
            issuer = Address, authorization_endpoint = Address + "/auth", token_endpoint = Address + "/token", jwks_uri = Address + "/keys",
        });
        _app.MapGet("/keys", () =>
        {
            var key = _key.Rsa.ExportParameters(false);
            return new { keys = new[] { new { kty = "RSA", use = "sig", alg = "RS256", kid = "k1", n = Base64UrlEncoder.Encode(key.Modulus), e = Base64UrlEncoder.Encode(key.Exponent) } } };
        });
        _app.MapPost("/token", async (HttpRequest request) =>
        {
            var form = await request.ReadFormAsync();
            var challenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString())));
            return form["client_secret"] == ClientSecret && form["client_id"] == ClientId && _codes.Remove(form["code"].ToString(), out var issued) && issued.Challenge == challenge
                ? Results.Ok(new { id_token = issued.Token() }) : Results.BadRequest(new { error = "invalid_grant" });
        });
    }

    public string Address { get; private set; } = "";

    public async Task StartAsync()
    {
        await _app.StartAsync();
        Address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    /// <summary>Zgoda na stronie Google. Zwraca ścieżkę powrotu do portalu.</summary>
    public string Approve(string url, string subject, string email, bool verified = true, string? nonce = null, string? audience = null,
        string? issuer = null, bool expired = false, SecurityKey? key = null, string? picture = null)
    {
        var query = QueryHelpers.ParseQuery(new Uri(url).Query);
        Assert.Equal("S256", query["code_challenge_method"]);
        var code = Guid.NewGuid().ToString("N");
        Dictionary<string, object> claims = new() { ["sub"] = subject, ["email"] = email, ["email_verified"] = verified, ["nonce"] = nonce ?? query["nonce"].ToString() };
        // Tak jak Google: zdjęcie tylko wtedy, gdy portal poprosił o profil.
        if (picture is not null && query["scope"].ToString().Split(' ').Contains("profile")) claims["picture"] = picture;
        _codes[code] = (query["code_challenge"].ToString(), () => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer ?? Address, Audience = audience ?? ClientId, SigningCredentials = new SigningCredentials(key ?? _key, SecurityAlgorithms.RsaSha256),
            IssuedAt = DateTime.UtcNow.AddHours(-2), NotBefore = DateTime.UtcNow.AddHours(-2), Expires = DateTime.UtcNow.AddHours(expired ? -1 : 1),
            Claims = claims,
        }));
        return new Uri(query["redirect_uri"].ToString()).AbsolutePath + $"?state={query["state"]}&code={code}";
    }
}

public sealed partial class UserTests
{
    private static byte[] Decode(string base32)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bits = string.Concat(base32.Select(character => Convert.ToString(alphabet.IndexOf(character), 2).PadLeft(5, '0')));
        return [.. Enumerable.Range(0, bits.Length / 8).Select(index => Convert.ToByte(bits.Substring(index * 8, 8), 2))];
    }

    /// <summary>Kod z aplikacji. Zeruje pamięć ostatniego okna, żeby test nie musiał czekać 30 sekund.</summary>
    private async Task<string> CodeAsync(Guid userId, byte[] secret)
    {
        await database.RunAsync(DbRole.Identity, $"UPDATE identity.totp SET last_step = 0 WHERE user_id = '{userId}'");
        return Totp.Code(secret, Totp.Step(DateTimeOffset.UtcNow));
    }

    private static async Task<(byte[] Secret, string[] Codes)> EnableTotpAsync(Browser browser)
    {
        var started = await browser.PostAsync("/api/account/totp", new { });
        Assert.Equal(200, started.Status);
        var secret = Decode(started.Body.GetProperty("secret").GetString()!);
        Assert.Equal("wrong_code", (await browser.PostAsync("/api/account/totp/confirm", new { code = "000000x" })).ErrorCode);
        var confirmed = await browser.PostAsync("/api/account/totp/confirm", new { code = Totp.Code(secret, Totp.Step(DateTimeOffset.UtcNow)) });
        Assert.Equal(200, confirmed.Status);
        return (secret, [.. confirmed.Body.GetProperty("recoveryCodes").EnumerateArray().Select(code => code.GetString()!)]);
    }

    private static async Task<Browser> FirstStepAsync(TestApi api, string email, string password = Password)
    {
        var browser = api.NewBrowser();
        var reply = await browser.LoginAsync(email, password);
        Assert.True(reply.Status == 200 && reply.Body.GetProperty("secondStep").GetBoolean());
        Assert.Null(browser.Cookie);
        return browser;
    }

    private static Task<Reply> SecondStepAsync(Browser browser, string code) => browser.PostAsync("/api/session/second-step", new { code });

    private static async Task<Reply> PasskeyLoginAsync(Browser browser, FakeAuthenticator key, string path = "/api/passkeys/login") =>
        await browser.PostAsync(path, key.Sign((await browser.PostAsync("/api/passkeys/options", new { })).Body));

    private static async Task<Reply> AddPasskeyAsync(Browser browser, FakeAuthenticator key)
    {
        var options = await browser.PostAsync("/api/account/passkeys/options", new { });
        return options.Status != 200 ? options : await browser.PostAsync("/api/account/passkeys", new { name = "Telefon", credential = key.Create(options.Body) });
    }

    [Fact]
    public void Kod_z_aplikacji_zgadza_sie_z_RFC_6238()
    {
        var secret = Encoding.ASCII.GetBytes("12345678901234567890");
        foreach (var (time, code) in new[] { (59L, "287082"), (1111111109L, "081804"), (1234567890L, "005924"), (20000000000L, "353130") })
            Assert.Equal(code, Totp.Code(secret, Totp.Step(DateTimeOffset.FromUnixTimeSeconds(time))));
        Assert.Equal("GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ", Totp.Base32(secret));
        Assert.Null(Totp.Match(secret, "287082", DateTimeOffset.FromUnixTimeSeconds(59 + 90)));
    }

    [Fact]
    public async Task Drugi_krok_jest_wymagany_a_kazdy_kod_dziala_raz()
    {
        using var api = new TestApi(database);
        using var second = new TestApi(database);
        var admin = await api.AdminAsync();
        var (user, userId, email) = await UserAsync(api, admin);
        var other = api.NewBrowser();
        await other.LoginAsync(email, Password);
        var (secret, codes) = await EnableTotpAsync(user);
        Assert.Equal(10, codes.Distinct().Count());
        Assert.False(await other.IsSignedInAsync()); // Zmiana MFA kończy pozostałe sesje.
        Assert.True(await user.IsSignedInAsync());

        // Stan po haśle nie daje dostępu do niczego poza dokończeniem logowania.
        var pending = await FirstStepAsync(api, email);
        Assert.True((await pending.GetAsync("/api/session")).Body.GetProperty("secondStep").GetBoolean());
        foreach (var path in new[] { "/api/movies", "/api/account", "/api/account/security", "/api/account/sessions" })
            Assert.Equal(401, (await pending.GetAsync(path)).Status);
        Assert.Equal(401, (await pending.PostAsync("/api/account/totp", new { })).Status);
        pending.Cookie = pending.Others["__Host-login"];
        Assert.False(await pending.IsSignedInAsync()); // Token drugiego kroku nie udaje sesji.
        pending.Cookie = null;

        // Ten sam kod równocześnie w dwóch logowaniach i dwóch replikach: wchodzi tylko jedno.
        var rivals = new[] { await FirstStepAsync(api, email), (await FirstStepAsync(api, email)).At(second) };
        var code = await CodeAsync(userId, secret);
        Assert.Equal([200, 422], (await Task.WhenAll(rivals.Select(browser => SecondStepAsync(browser, code)))).Select(reply => reply.Status).Order());
        Assert.Equal("wrong_code", (await SecondStepAsync(pending, code)).ErrorCode);

        // Kod odzyskiwania też działa raz. Wielkość liter i myślniki nie mają znaczenia.
        rivals = [await FirstStepAsync(api, email), (await FirstStepAsync(api, email)).At(second)];
        var typed = codes[0].Replace("-", " ").ToLowerInvariant();
        Assert.Equal([200, 422], (await Task.WhenAll(rivals.Select(browser => SecondStepAsync(browser, typed)))).Select(reply => reply.Status).Order());
        Assert.Equal(9, (await user.GetAsync("/api/account/security")).Body.GetProperty("recoveryCodesLeft").GetInt32());

        // Stan drugiego kroku wygasa i działa raz.
        await database.RunAsync(DbRole.Identity, $"UPDATE identity.flows SET expires_at = now() WHERE user_id = '{userId}'");
        Assert.Equal("second_step_expired", (await SecondStepAsync(pending, codes[1])).ErrorCode);

        var stored = (string)(await database.RunAsync(DbRole.Identity,
            $"SELECT (SELECT string_agg(c::text, ' ') FROM identity.recovery_codes c) || (SELECT string_agg(t::text, ' ') FROM identity.totp t)"))!;
        Assert.DoesNotContain(Convert.ToHexStringLower(secret), stored);
        Assert.DoesNotContain(Convert.ToHexStringLower(Encoding.ASCII.GetBytes(codes[1].Replace("-", ""))), stored);
    }

    [Fact]
    public async Task Kody_maja_limit_na_konto()
    {
        using var api = new TestApi(database);
        var admin = await api.AdminAsync();
        var (user, userId, email) = await UserAsync(api, admin);
        var (secret, codes) = await EnableTotpAsync(user);
        List<int> statuses = [];
        for (var number = 0; number < 6; number++) statuses.Add((await SecondStepAsync(await FirstStepAsync(api, email), "123")).Status);
        Assert.Equal([422, 422, 422, 422, 422, 429], statuses);
        // Limit dotyczy konta, a nie adresu ani logowania, więc dobry kod z innego miejsca też czeka.
        Assert.Equal(429, (await SecondStepAsync(await FirstStepAsync(api, email), await CodeAsync(userId, secret))).Status);
        Assert.Equal(429, (await SecondStepAsync(await FirstStepAsync(api, email), codes[0])).Status);
    }

    [Fact]
    public async Task Reset_hasla_nie_omija_drugiego_kroku()
    {
        using var api = new TestApi(database);
        var admin = await api.AdminAsync();
        var (user, userId, email) = await UserAsync(api, admin);
        var (secret, codes) = await EnableTotpAsync(user);
        var early = await FirstStepAsync(api, email);
        var token = TokenOf((await admin.PostAsync($"/api/admin/users/{userId}/reset-link", new { send = false })).Body.GetProperty("link").GetString()!);
        Assert.Equal(204, (await api.NewBrowser().PostAsync("/api/password-reset", new { token, password = NewPassword })).Status);

        // Logowanie zaczęte starym hasłem już się nie dokończy.
        Assert.Equal("second_step_expired", (await SecondStepAsync(early, codes[0])).ErrorCode);
        var browser = await FirstStepAsync(api, email, NewPassword);
        Assert.Equal(200, (await SecondStepAsync(browser, await CodeAsync(userId, secret))).Status);
        Assert.True((await FindAsync(admin, email)).GetProperty("mfa").GetBoolean());
        // Blokada między krokami też działa.
        var blocked = await FirstStepAsync(api, email, NewPassword);
        await admin.PostAsync($"/api/admin/users/{userId}/block", new { });
        Assert.Equal(401, (await SecondStepAsync(blocked, codes[2])).Status);
        Assert.Null(blocked.Cookie);
    }

    [Fact]
    public async Task Zmiana_zabezpieczen_wymaga_potwierdzenia()
    {
        using var api = new TestApi(database);
        var admin = await api.AdminAsync();
        var (user, userId, email) = await UserAsync(api, admin);
        Task ForgetAsync(Guid id) => database.RunAsync(DbRole.Identity, $"UPDATE identity.sessions SET confirmed_at = now() - interval '11 minutes' WHERE user_id = '{id}'");
        await ForgetAsync(userId);
        Assert.Equal("confirm_required", (await user.PostAsync("/api/account/totp", new { })).ErrorCode);
        Assert.Equal("wrong_password", (await user.PostAsync("/api/account/confirm", new { password = "zle" })).ErrorCode);
        Assert.Equal(204, (await user.PostAsync("/api/account/confirm", new { password = Password })).Status);
        var (secret, codes) = await EnableTotpAsync(user);

        // Przy włączonym MFA samo hasło nie wystarcza.
        await ForgetAsync(userId);
        foreach (var path in new[] { "totp", "google", $"passkeys/{Guid.NewGuid()}" })
            Assert.Equal("confirm_required", (await user.SendAsync(HttpMethod.Delete, "/api/account/" + path, null)).ErrorCode);
        Assert.Equal("confirm_required", (await user.PostAsync("/api/account/recovery-codes", new { })).ErrorCode);
        Assert.Equal("wrong_code", (await user.PostAsync("/api/account/confirm", new { password = Password })).ErrorCode);
        Assert.Equal("confirm_required", (await user.SendAsync(HttpMethod.Delete, "/api/account/totp", null)).ErrorCode);
        Assert.Equal(204, (await user.PostAsync("/api/account/confirm", new { password = Password, code = await CodeAsync(userId, secret) })).Status);

        var fresh = (await user.PostAsync("/api/account/recovery-codes", new { })).Body.GetProperty("recoveryCodes")[0].GetString()!;
        Assert.Equal("wrong_code", (await SecondStepAsync(await FirstStepAsync(api, email), codes[0])).ErrorCode);
        Assert.Equal(200, (await SecondStepAsync(await FirstStepAsync(api, email), fresh)).Status);
        Assert.Equal(204, (await user.SendAsync(HttpMethod.Delete, "/api/account/totp", null)).Status);
        Assert.Equal(0L, await database.RunAsync(DbRole.Identity, $"SELECT count(*) FROM identity.recovery_codes WHERE user_id = '{userId}'"));
        var plain = api.NewBrowser();
        await plain.LoginAsync(email, Password);
        Assert.True(await plain.IsSignedInAsync());
    }

    [Fact]
    public async Task Administrator_wylacza_mfa_innej_osobie_a_serwer_ostatniemu_administratorowi()
    {
        await using var own = new DatabaseFixture();
        await own.InitializeAsync();
        own.Settings["test_admin"] = "Probny\nabc\n";
        using var api = new TestApi(own, ("TestAdmin:Enabled", "1"));
        var admin = await api.AdminAsync();
        var adminId = (await FindAsync(admin, TestApi.AdminEmail)).GetProperty("userId").GetGuid();
        var (user, userId, email) = await UserAsync(api, admin);
        await EnableTotpAsync(user);
        Assert.Equal(403, (await user.PostAsync($"/api/admin/users/{userId}/disable-mfa", new { })).Status);
        await own.RunAsync(DbRole.Identity, $"UPDATE identity.sessions SET confirmed_at = NULL WHERE user_id = '{adminId}'");
        Assert.Equal("confirm_required", (await admin.PostAsync($"/api/admin/users/{userId}/disable-mfa", new { })).ErrorCode);
        Assert.Equal(204, (await admin.PostAsync("/api/account/confirm", new { password = TestApi.AdminPassword })).Status);
        Assert.Equal(204, (await admin.PostAsync($"/api/admin/users/{userId}/disable-mfa", new { })).Status);
        Assert.False(await user.IsSignedInAsync());
        await user.LoginAsync(email, Password);
        Assert.True(await user.IsSignedInAsync());
        Assert.Contains("mfa_disabled", (await admin.GetAsync("/api/admin/audit")).Body.ToString());

        await EnableTotpAsync(admin);
        Assert.Equal("own_account", (await admin.PostAsync($"/api/admin/users/{adminId}/disable-mfa", new { })).ErrorCode);
        Assert.False(await ServerCommands.DisableMfaAsync(api.Services, "nikt@example.test"));
        Assert.True(await ServerCommands.DisableMfaAsync(api.Services, TestApi.AdminEmail));
        Assert.False(await admin.IsSignedInAsync());
        await admin.LoginAsync(TestApi.AdminEmail, TestApi.AdminPassword);
        Assert.True(await admin.IsSignedInAsync());

        // Konto testowe działa z samym hasłem i nie da się tego zmienić.
        var test = api.NewBrowser();
        await test.LoginAsync("probny", "abc");
        Assert.True(await test.IsSignedInAsync());
        Assert.Equal("test_account", (await test.PostAsync("/api/account/totp", new { })).ErrorCode);
        Assert.Equal("test_account", (await test.PostAsync("/api/account/passkeys/options", new { })).ErrorCode);
    }

    [Fact]
    public async Task Passkey_loguje_przez_dwie_repliki_i_nie_da_sie_go_podrobic()
    {
        using var api = new TestApi(database);
        using var second = new TestApi(database);
        var admin = await api.AdminAsync();
        var (user, userId, email) = await UserAsync(api, admin);
        var (stranger, _, _) = await UserAsync(api, admin);
        var key = new FakeAuthenticator();
        Assert.Equal("invalid_passkey", (await AddPasskeyAsync(user, new FakeAuthenticator("http://zly.example.test"))).ErrorCode);
        Assert.Equal("invalid_passkey", (await AddPasskeyAsync(user, new FakeAuthenticator { Flags = 0x01 })).ErrorCode); // Bez PIN-u lub odcisku.
        var added = await AddPasskeyAsync(user, key);
        Assert.Equal(200, added.Status);
        var recovery = added.Body.GetProperty("recoveryCodes")[0].GetString()!;

        // Sam passkey też włącza drugi krok dla hasła.
        Assert.Equal(200, (await SecondStepAsync(await FirstStepAsync(api, email), recovery)).Status);

        // Wyzwanie z jednej repliki, odpowiedź do drugiej.
        var browser = await FirstStepAsync(api, email);
        var options = (await browser.PostAsync("/api/passkeys/options", new { })).Body;
        Assert.Empty(options.GetProperty("allowCredentials").EnumerateArray());
        var signed = key.Sign(options);
        var thief = new Dictionary<string, string>(browser.Others);
        Assert.Equal(200, (await browser.At(second).PostAsync("/api/passkeys/login", signed)).Status);
        var replay = api.NewBrowser();
        foreach (var (name, value) in thief) replay.Others[name] = value;
        Assert.Equal("invalid_passkey", (await replay.PostAsync("/api/passkeys/login", signed)).ErrorCode); // Odpowiedź działa raz.

        Assert.Equal("invalid_passkey", (await PasskeyLoginAsync(api.NewBrowser(), new FakeAuthenticator())).ErrorCode);
        key.Flags = 0x01;
        Assert.Equal("invalid_passkey", (await PasskeyLoginAsync(api.NewBrowser(), key)).ErrorCode);
        key.Flags = 0x05;
        key.Counter = 0; // Licznik cofnięty jak w sklonowanym kluczu.
        Assert.Equal("invalid_passkey", (await PasskeyLoginAsync(api.NewBrowser(), key)).ErrorCode);
        key.Counter = 100;

        // Potwierdzenie tożsamości działa tylko własnym kluczem.
        Assert.Equal("invalid_passkey", (await PasskeyLoginAsync(stranger, key, "/api/account/confirm/passkey")).ErrorCode);
        await database.RunAsync(DbRole.Identity, $"UPDATE identity.sessions SET confirmed_at = NULL WHERE user_id = '{userId}'");
        Assert.Equal(204, (await PasskeyLoginAsync(user, key, "/api/account/confirm/passkey")).Status);
        var id = (await user.GetAsync("/api/account/security")).Body.GetProperty("passkeys")[0].GetProperty("passkeyId").GetString();
        Assert.Equal(404, (await stranger.SendAsync(HttpMethod.Delete, "/api/account/passkeys/" + id, null)).Status);
        Assert.Equal(204, (await user.SendAsync(HttpMethod.Delete, "/api/account/passkeys/" + id, null)).Status);
        Assert.Equal("invalid_passkey", (await PasskeyLoginAsync(api.NewBrowser(), key)).ErrorCode);

        using var numeric = new TestApi(database, ("App:PublicUrl", "http://127.0.0.1:8090"));
        Assert.False((await numeric.NewBrowser().GetAsync("/api/setup")).Body.GetProperty("passkeys").GetBoolean());
        Assert.Equal("passkeys_unavailable", (await user.At(numeric).PostAsync("/api/account/passkeys/options", new { })).ErrorCode);
    }

    [Fact]
    public async Task Google_nie_laczy_kont_po_adresie_i_nie_omija_mfa_ani_zaproszen()
    {
        await using var google = new FakeGoogle();
        await google.StartAsync();
        var authority = ("Google:Authority", google.Address);
        using var api = new TestApi(database, authority);
        using var second = new TestApi(database, authority);
        var admin = await api.AdminAsync();
        await ConfigureMailAsync(admin);
        Assert.Equal("google_unavailable", (await api.NewBrowser().PostAsync("/api/google/start", new { purpose = "login" })).ErrorCode);
        Assert.Equal("google_secret_required", (await admin.SendAsync(HttpMethod.Put, "/api/admin/google", new { clientId = FakeGoogle.ClientId })).ErrorCode);
        Assert.Equal(204, (await admin.SendAsync(HttpMethod.Put, "/api/admin/google", new { clientId = FakeGoogle.ClientId, clientSecret = FakeGoogle.ClientSecret })).Status);
        Assert.DoesNotContain(FakeGoogle.ClientSecret, (await admin.GetAsync("/api/admin/google")).Body.ToString());

        async Task<string> StartAsync(Browser browser, string purpose = "login", string? token = null, string? displayName = null)
        {
            var reply = await browser.PostAsync("/api/google/start", new { purpose, token, displayName });
            Assert.Equal(200, reply.Status);
            return reply.Body.GetProperty("url").GetString()!;
        }

        // Start na jednej replice, powrót na drugiej.
        async Task<string> ReturnAsync(Browser browser, string path)
        {
            var other = browser.At(second);
            var reply = await other.GetAsync(path);
            Assert.Equal(302, reply.Status);
            browser.Cookie = other.Cookie;
            await browser.GetAsync("/api/session"); // Tak jak strona po powrocie, odbiera token CSRF.
            return reply.Response.Headers.Location!.ToString();
        }

        var (user, userId, email) = await UserAsync(api, admin);
        var subject = Guid.NewGuid().ToString("N");

        // Ten sam, potwierdzony adres nie wystarcza do wejścia na istniejące konto.
        var browser = api.NewBrowser();
        Assert.Equal("/google#google_link_first", await ReturnAsync(browser, google.Approve(await StartAsync(browser), subject, email)));
        // Nieznana osoba bez zaproszenia nie dostanie konta.
        var stranger = NewEmail();
        Assert.Equal("/google#google_no_account", await ReturnAsync(browser, google.Approve(await StartAsync(browser), "obcy", stranger)));
        Assert.Equal(0L, await database.RunAsync(DbRole.Identity, $"SELECT count(*) FROM identity.users WHERE email = '{stranger}'"));

        // Połączenie wymaga potwierdzonej sesji i kończy się tylko w przeglądarce, która je zaczęła.
        Assert.Equal(401, (await api.NewBrowser().PostAsync("/api/google/start", new { purpose = "link" })).Status);
        var stolen = google.Approve(await StartAsync(user, "link"), subject, email);
        Assert.Equal("/google#google_failed", await ReturnAsync(api.NewBrowser(), stolen));
        Assert.Equal("/account", await ReturnAsync(user, stolen));
        Assert.Equal("/google#google_failed", await ReturnAsync(user, stolen)); // Drugie użycie.

        Assert.Equal("/", await ReturnAsync(browser, google.Approve(await StartAsync(browser), subject, "inny-adres@example.test")));
        Assert.Equal(email, (await browser.GetAsync("/api/session")).Body.GetProperty("user").GetProperty("email").GetString());

        // Podrobione tokeny.
        var bad = api.NewBrowser();
        Assert.Equal("/google#google_failed", await ReturnAsync(bad, google.Approve(await StartAsync(bad), subject, email, nonce: "zly")));
        Assert.Equal("/google#google_failed", await ReturnAsync(bad, google.Approve(await StartAsync(bad), subject, email, audience: "inny")));
        Assert.Equal("/google#google_failed", await ReturnAsync(bad, google.Approve(await StartAsync(bad), subject, email, issuer: "https://zly.example.test")));
        Assert.Equal("/google#google_failed", await ReturnAsync(bad, google.Approve(await StartAsync(bad), subject, email, expired: true)));
        Assert.Equal("/google#google_failed", await ReturnAsync(bad, google.Approve(await StartAsync(bad), subject, email,
            key: new RsaSecurityKey(RSA.Create(2048)) { KeyId = "k1" })));
        Assert.Null(bad.Cookie);

        // MFA obowiązuje także przy Google.
        var (secret, _) = await EnableTotpAsync(user);
        var guarded = api.NewBrowser();
        Assert.Equal("/", await ReturnAsync(guarded, google.Approve(await StartAsync(guarded), subject, email)));
        Assert.Null(guarded.Cookie);
        Assert.True((await guarded.GetAsync("/api/session")).Body.GetProperty("secondStep").GetBoolean());
        Assert.Equal(200, (await SecondStepAsync(guarded, await CodeAsync(userId, secret))).Status);

        // Zaproszenie plus Google: konto bez hasła, z adresem z zaproszenia.
        var (invited, invitation) = (NewEmail(), "");
        invitation = await InviteAsync(admin, invited);
        var joining = api.NewBrowser();
        Assert.Equal("link_invalid", (await joining.PostAsync("/api/google/start", new { purpose = "join", token = "zly", displayName = "Nowa osoba" })).ErrorCode);
        Assert.Equal("/google#google_taken", await ReturnAsync(joining, google.Approve(await StartAsync(joining, "join", invitation, "Nowa osoba"), subject, email)));
        var newSubject = Guid.NewGuid().ToString("N");
        // Stan logowania w bazie ma tylko skrót tokenu zaproszenia, więc jej odczyt nie pozwala użyć linku.
        await StartAsync(joining, "join", invitation, "Nowa osoba");
        Assert.DoesNotContain(invitation, (string)(await database.RunAsync(DbRole.Identity, "SELECT string_agg(f::text, ' ') FROM identity.flows f"))!);
        Assert.Equal("/", await ReturnAsync(joining, google.Approve(await StartAsync(joining, "join", invitation, "Nowa osoba"), newSubject, "prywatny@example.test")));
        Assert.Equal("Nowa osoba", (await FindAsync(admin, invited)).GetProperty("displayName").GetString());
        Assert.False((await FindAsync(admin, invited)).GetProperty("verified").GetBoolean());
        Assert.Equal("link_invalid", (await JoinAsync(api, invitation)).ErrorCode);
        Assert.Equal(401, (await api.NewBrowser().LoginAsync(invited, "")).Status);
        // Jedynego sposobu logowania nie da się usunąć. Po ustawieniu hasła już tak.
        Assert.Equal("last_login_method", (await joining.SendAsync(HttpMethod.Delete, "/api/account/google", null)).ErrorCode);
        Assert.Equal(204, (await joining.PostAsync("/api/account/password", new { password = NewPassword })).Status);
        Assert.Equal(204, (await joining.SendAsync(HttpMethod.Delete, "/api/account/google", null)).Status);

        // Osobie bez hasła pomaga link od administratora, na przykład po wyłączeniu Google.
        var (lost, lostSubject) = (NewEmail(), Guid.NewGuid().ToString("N"));
        invitation = await InviteAsync(admin, lost);
        Assert.Equal("/", await ReturnAsync(joining, google.Approve(await StartAsync(joining, "join", invitation, "Bez hasła"), lostSubject, lost)));
        var lostId = (await FindAsync(admin, lost)).GetProperty("userId").GetGuid();
        var token = TokenOf((await admin.PostAsync($"/api/admin/users/{lostId}/reset-link", new { send = false })).Body.GetProperty("link").GetString()!);
        Assert.Equal(204, (await api.NewBrowser().PostAsync("/api/password-reset", new { token, password = NewPassword })).Status);
        Assert.Equal(200, (await api.NewBrowser().LoginAsync(lost, NewPassword)).Status);

        // Publiczna rejestracja: konto powstaje tylko przy adresie potwierdzonym przez Google.
        await admin.SendAsync(HttpMethod.Put, "/api/admin/registration", new { enabled = true });
        var fresh = api.NewBrowser();
        Assert.Equal("/google#google_no_account", await ReturnAsync(fresh, google.Approve(await StartAsync(fresh), "s1", stranger, verified: false)));
        Assert.Equal("/", await ReturnAsync(fresh, google.Approve(await StartAsync(fresh), "s1", stranger)));
        Assert.True(await fresh.IsSignedInAsync());
        await admin.SendAsync(HttpMethod.Put, "/api/admin/registration", new { enabled = false });

        // Zablokowane konto nie wejdzie.
        await admin.PostAsync($"/api/admin/users/{userId}/block", new { });
        Assert.Equal("/google#google_no_account", await ReturnAsync(bad, google.Approve(await StartAsync(bad), subject, email)));
        await database.AssertDeniedAsync(DbRole.SecretsWorker, "SELECT ciphertext FROM integration.api_secrets");
        await admin.SendAsync(HttpMethod.Delete, "/api/admin/google", null);
        Assert.False((await api.NewBrowser().GetAsync("/api/setup")).Body.GetProperty("google").GetBoolean());
    }
}
