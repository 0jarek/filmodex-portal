using System.Security.Cryptography;
using System.Text;
using Filmodex.Api.Plugin;
using Filmodex.Data;
using Microsoft.Extensions.Configuration;

namespace Filmodex.Tests;

public class SignatureVectorTests
{
    [Fact]
    public void Wektor_z_opisu_API()
    {
        var signature = RequestSignature.Compute(
            Convert.FromBase64String("AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8="), "POST", "/api/plugin/v1/sync/runs",
            "aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee", "1798243200", "00112233445566778899aabbccddeeff",
            """{"runId":"11111111-2222-4333-8444-555555555555","revision":10}"""u8.ToArray());
        Assert.Equal("8612ac48f89eb8121d141daf6ecf9e2e70ea0cb2e31fe518fd07740923be0a46", Convert.ToHexStringLower(signature));
    }

    [Fact]
    public void Szyfrowanie_obsluguje_wersje_kluczy_i_wykrywa_zmiany()
    {
        static SecretCipher Cipher(string keys) => new(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["api_encryption_keys"] = keys }).Build());
        string Key(byte value) => Convert.ToBase64String(Enumerable.Repeat(value, 32).ToArray());

        var old = Cipher($"v1:{Key(1)}\n");
        var (ciphertext, version) = old.Encrypt([1, 2, 3], "a");
        var rotated = Cipher($"v1:{Key(1)}\nv2:{Key(2)}");
        Assert.Equal([1, 2, 3], rotated.Decrypt(ciphertext, version, "a"));
        Assert.Equal("v2", rotated.Encrypt([1], "a").KeyVersion);

        Assert.ThrowsAny<CryptographicException>(() => old.Decrypt(ciphertext, version, "b"));
        Assert.ThrowsAny<CryptographicException>(() => Cipher($"v2:{Key(2)}").Decrypt(ciphertext, version, "a"));
        ciphertext[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => old.Decrypt(ciphertext, version, "a"));
        foreach (var keys in new[] { "", "v1", "v1:abc", $"v1:{Key(1)}\nv1:{Key(2)}" })
            Assert.Throws<InvalidOperationException>(() => Cipher(keys));
    }
}

public class PluginApiTests(DatabaseFixture database)
{
    [Fact]
    public async Task Kod_dziala_raz_takze_przy_rownoczesnych_zadaniach()
    {
        using var first = new TestApi(database);
        using var second = new TestApi(database);
        var admin = await first.AdminAsync();
        var code = await admin.CreateCodeAsync();
        var before = (long)(await database.RunAsync(DbRole.SecretsApi, "SELECT count(*) FROM integration.instances"))!;

        var replies = await Task.WhenAll(Enumerable.Range(0, 8).Select(number =>
            Plugin.RegisterAsync(number % 2 == 0 ? first : second, code)));

        var winner = Assert.Single(replies, reply => reply.Status == 201);
        Assert.Equal("pending", winner.Body.GetProperty("status").GetString());
        Assert.Equal(32, Convert.FromBase64String(winner.Body.GetProperty("secret").GetString()!).Length);
        Assert.Equal(7, replies.Count(reply => reply.ErrorCode == "invalid_registration_code"));
        var id = winner.Body.GetProperty("instanceId").GetGuid();
        Assert.Equal(1L, await database.RunAsync(DbRole.SecretsApi,
            $"SELECT count(*) FROM integration.instance_secrets WHERE instance_id = '{id}'"));
    }

    [Fact]
    public async Task Rejestracja_odrzuca_zle_dane_i_nie_zuzywa_wtedy_kodu()
    {
        using var api = new TestApi(database);
        var admin = await api.AdminAsync();
        var code = await admin.CreateCodeAsync();

        Assert.Equal("unsupported_contract", (await Plugin.RegisterAsync(api, code, 2)).ErrorCode);
        Assert.Equal("invalid_json", (await Plugin.RegisterAsync(api, code, "tekst")).ErrorCode);
        var invalid = await api.NewBrowser().PostAsync("/api/plugin/v1/register", new { registrationCode = code, contractVersion = 1 });
        Assert.Equal((422, "invalid_data"), (invalid.Status, invalid.ErrorCode));
        Assert.Equal(413, (await api.NewBrowser().PostAsync("/api/plugin/v1/register", new { name = new string('x', 20_000) })).Status);

        Plugin.From(await Plugin.RegisterAsync(api, code));

        var expired = await admin.CreateCodeAsync();
        await database.RunAsync(DbRole.SecretsApi,
            $"UPDATE integration.registration_codes SET expires_at = now() WHERE code_hash = sha256('{expired}')");
        Assert.Equal("invalid_registration_code", (await Plugin.RegisterAsync(api, expired)).ErrorCode);
    }

    [Fact]
    public async Task Rejestracja_ma_limit_prob()
    {
        using var first = new TestApi(database);
        using var second = new TestApi(database);
        var address = TestApi.NewAddress();
        List<int> statuses = [];
        for (var number = 0; number < 11; number++)
            statuses.Add((await (number % 2 == 0 ? first : second).NewBrowser(address)
                .PostAsync("/api/plugin/v1/register", new { contractVersion = 1 })).Status);
        Assert.Equal([.. Enumerable.Repeat(422, 10), 429], statuses);
    }

    [Fact]
    public async Task Sekret_w_bazie_jest_zaszyfrowany()
    {
        using var api = new TestApi(database);
        var plugin = Plugin.From(await Plugin.RegisterAsync(api, await (await api.AdminAsync()).CreateCodeAsync()));
        var stored = (byte[])(await database.RunAsync(DbRole.SecretsApi,
            $"SELECT ciphertext FROM integration.instance_secrets WHERE instance_id = '{plugin.InstanceId}'"))!;
        Assert.DoesNotContain(Convert.ToHexString(Convert.FromBase64String(plugin.Secret)), Convert.ToHexString(stored));
    }

    [Fact]
    public async Task Stan_instancji_decyduje_o_dostepie()
    {
        using var api = new TestApi(database);
        var admin = await api.AdminAsync();
        var plugin = Plugin.From(await Plugin.RegisterAsync(api, await admin.CreateCodeAsync()));

        async Task CheckAsync(string status, bool active)
        {
            var reply = await plugin.StatusAsync(api);
            Assert.Equal((200, status), (reply.Status, reply.Body.GetProperty("status").GetString()));
            Assert.Equal(1, reply.Body.GetProperty("contractVersion").GetInt32());
            Assert.EndsWith("Z", reply.Body.GetProperty("serverTime").GetString());
            var rotate = await plugin.RotateAsync(api);
            Assert.Equal(active ? null : "instance_" + status, rotate.ErrorCode);
            Assert.Equal(active ? 200 : 403, rotate.Status);
        }

        await CheckAsync("pending", false);
        Assert.Equal(409, (await admin.SetStatusAsync(plugin.InstanceId, "blocked")).Status);
        await admin.SetStatusAsync(plugin.InstanceId, "active");
        await CheckAsync("active", true);
        await admin.SetStatusAsync(plugin.InstanceId, "blocked");
        await CheckAsync("blocked", false);
        await admin.SetStatusAsync(plugin.InstanceId, "active");
        await CheckAsync("active", true);
        await admin.SetStatusAsync(plugin.InstanceId, "revoked");
        await CheckAsync("revoked", false);
        Assert.Equal(409, (await admin.SetStatusAsync(plugin.InstanceId, "active")).Status);
    }

    [Fact]
    public async Task Zly_podpis_i_zly_czas_sa_odrzucane()
    {
        using var api = new TestApi(database);
        var plugin = await Plugin.CreateActiveAsync(api, await api.AdminAsync());
        const string rotate = "/api/plugin/v1/secret/rotate";
        var post = HttpMethod.Post;

        async Task DeniedAsync(string code, Task<Reply> sending)
        {
            var reply = await sending;
            Assert.Equal((401, code), (reply.Status, reply.ErrorCode));
        }

        await DeniedAsync("invalid_signature", plugin.SendAsync(api, post, rotate, "a"u8.ToArray(), signedBody: "b"u8.ToArray()));
        await DeniedAsync("invalid_signature", plugin.SendAsync(api, post, rotate + "?a=1", signedTarget: rotate));
        await DeniedAsync("invalid_signature", new Plugin(Guid.NewGuid(), plugin.Secret).StatusAsync(api));
        await DeniedAsync("invalid_signature",
            new Plugin(plugin.InstanceId, Convert.ToBase64String(new byte[32])).StatusAsync(api));
        await DeniedAsync("invalid_timestamp", plugin.SendAsync(api, post, rotate, offset: -310));
        await DeniedAsync("invalid_timestamp", plugin.SendAsync(api, post, rotate, offset: 310));
        await DeniedAsync("invalid_headers", plugin.SendAsync(api, post, rotate, nonce: "krotki"));
        foreach (var header in new[] { "X-Instance-Id", "X-Timestamp", "X-Nonce", "X-Signature" })
        {
            await DeniedAsync("invalid_headers", plugin.SendAsync(api, post, rotate, change: request => request.Headers.Remove(header)));
            await DeniedAsync("invalid_headers", plugin.SendAsync(api, post, rotate, change: request =>
                request.Headers.TryAddWithoutValidation(header, request.Headers.GetValues(header).First())));
        }

        Assert.Equal(200, (await plugin.SendAsync(api, HttpMethod.Get, "/api/plugin/v1/status", offset: -290)).Status);
        Assert.Equal(200, (await plugin.SendAsync(api, HttpMethod.Get, "/api/plugin/v1/status", offset: 290)).Status);
    }

    [Theory]
    [InlineData("/api/plugin/v1/status?b=%2F&a=%41+x")]
    [InlineData("/api/plugin/v1/%73tatus")]
    [InlineData("/api/plugin/v1/status?")]
    public async Task Podpis_liczy_sie_ze_sciezki_przed_dekodowaniem(string target)
    {
        using var api = new TestApi(database);
        var plugin = await Plugin.CreateActiveAsync(api, await api.AdminAsync());
        Assert.Equal(200, (await plugin.SendAsync(api, HttpMethod.Get, target)).Status);
        Assert.Equal(401, (await plugin.SendAsync(api, HttpMethod.Get, target, signedTarget: "/api/plugin/v1/status")).Status);
    }

    [Fact]
    public async Task Nonce_dziala_raz_na_dwoch_replikach_a_zly_podpis_go_nie_zuzywa()
    {
        using var first = new TestApi(database);
        using var second = new TestApi(database);
        var plugin = await Plugin.CreateActiveAsync(first, await first.AdminAsync());
        const string status = "/api/plugin/v1/status";
        var nonce = Guid.NewGuid().ToString("N");

        Assert.Equal("invalid_signature",
            (await plugin.SendAsync(first, HttpMethod.Get, status, nonce: nonce, signedTarget: "/inna")).ErrorCode);
        var replies = await Task.WhenAll(Enumerable.Range(0, 6).Select(number =>
            plugin.SendAsync(number % 2 == 0 ? first : second, HttpMethod.Get, status, nonce: nonce)));
        Assert.Single(replies, reply => reply.Status == 200);
        Assert.Equal(5, replies.Count(reply => reply.ErrorCode == "replayed_nonce"));
        Assert.True((bool)(await database.RunAsync(DbRole.SecretsApi,
            $"SELECT expires_at > now() + interval '10 minutes' FROM integration.used_nonces WHERE nonce = '{nonce}'"))!);
    }

    [Fact]
    public async Task Za_duza_tresc_jest_odrzucana_przed_podpisem()
    {
        using var api = new TestApi(database);
        var plugin = await Plugin.CreateActiveAsync(api, await api.AdminAsync());
        const string rotate = "/api/plugin/v1/secret/rotate";
        Assert.Equal(413, (await plugin.SendAsync(api, HttpMethod.Post, rotate, new byte[2 * 1024 * 1024 + 1])).Status);
        Assert.Equal(200, (await plugin.SendAsync(api, HttpMethod.Post, rotate, new byte[2 * 1024 * 1024])).Status);
    }

    [Fact]
    public async Task Rotacja_nie_odcina_instancji()
    {
        using var api = new TestApi(database);
        var plugin = await Plugin.CreateActiveAsync(api, await api.AdminAsync());
        Plugin With(Reply reply) => new(plugin.InstanceId, reply.Body.GetProperty("secret").GetString()!);

        // Zgubiona odpowiedź: stary sekret działa, a kolejna rotacja zastępuje nieużyty nowy.
        var lost = With(await plugin.RotateAsync(api));
        Assert.Equal(200, (await plugin.StatusAsync(api)).Status);
        var next = With(await plugin.RotateAsync(api));
        Assert.Equal(401, (await lost.StatusAsync(api)).Status);

        // Nieużyty nowy sekret przepada po 24 godzinach, stary działa dalej.
        await database.RunAsync(DbRole.SecretsApi,
            $"UPDATE integration.instance_secrets SET expires_at = now() WHERE instance_id = '{plugin.InstanceId}' AND slot = 'pending'");
        Assert.Equal(401, (await next.StatusAsync(api)).Status);
        Assert.Equal(200, (await plugin.StatusAsync(api)).Status);

        // Pierwsze użycie nowego sekretu wyłącza stary.
        next = With(await plugin.RotateAsync(api));
        var replies = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => next.StatusAsync(api)));
        Assert.All(replies, reply => Assert.Equal(200, reply.Status));
        Assert.Equal(401, (await plugin.StatusAsync(api)).Status);
        Assert.Equal(200, (await next.RotateAsync(api)).Status);
    }

    [Fact]
    public async Task Ponowne_podlaczenie_zachowuje_identyfikator()
    {
        using var api = new TestApi(database);
        var admin = await api.AdminAsync();
        var plugin = await Plugin.CreateActiveAsync(api, admin);
        var unused = await plugin.RotateAsync(api);

        var replaced = await admin.CreateCodeAsync(plugin.InstanceId);
        var code = await admin.CreateCodeAsync(plugin.InstanceId);
        Assert.Equal("invalid_registration_code", (await Plugin.RegisterAsync(api, replaced)).ErrorCode);
        // Samo wystawienie kodu niczego nie odcina.
        Assert.Equal(200, (await plugin.StatusAsync(api)).Status);

        var reply = await Plugin.RegisterAsync(api, code);
        var reconnected = Plugin.From(reply);
        Assert.Equal(plugin.InstanceId, reconnected.InstanceId);
        Assert.Equal("active", reply.Body.GetProperty("status").GetString());
        Assert.Equal(401, (await plugin.StatusAsync(api)).Status);
        Assert.Equal(401, (await new Plugin(plugin.InstanceId, unused.Body.GetProperty("secret").GetString()!).StatusAsync(api)).Status);
        Assert.Equal(200, (await reconnected.StatusAsync(api)).Status);

        // Cofnięta instancja może wrócić, ale znów czeka na zatwierdzenie. Cofnięcie unieważnia stary kod.
        var stale = await admin.CreateCodeAsync(plugin.InstanceId);
        await admin.SetStatusAsync(plugin.InstanceId, "revoked");
        Assert.Equal("invalid_registration_code", (await Plugin.RegisterAsync(api, stale)).ErrorCode);
        var restored = await Plugin.RegisterAsync(api, await admin.CreateCodeAsync(plugin.InstanceId));
        Assert.Equal("pending", restored.Body.GetProperty("status").GetString());
        Assert.Equal(plugin.InstanceId, restored.Body.GetProperty("instanceId").GetGuid());

        Assert.Equal(404, (await admin.PostAsync("/api/admin/registration-codes", new { instanceId = Guid.NewGuid() })).Status);
    }

    [Theory]
    [InlineData("/api/plugin/v1/pairings")]
    [InlineData("/api/plugin/v1/access")]
    public async Task Zarezerwowane_sciezki_zwracaja_404(string path)
    {
        using var api = new TestApi(database);
        var reply = await api.NewBrowser().GetAsync(path);
        Assert.Equal((404, "not_found"), (reply.Status, reply.ErrorCode));
    }
}
