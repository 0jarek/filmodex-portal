using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Filmodex.Api.Accounts;
using Filmodex.Api.Plugin;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;

namespace Filmodex.Tests;

public sealed record Reply(int Status, JsonElement Body, HttpResponseMessage Response)
{
    public string? ErrorCode => Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty("error", out var error)
        ? error.GetProperty("code").GetString() : null;
}

/// <summary>Jedna replika API na prawdziwym serwerze HTTP. Dwa obiekty na tej samej bazie to dwie repliki.</summary>
public sealed class TestApi : IDisposable
{
    public const string AdminEmail = "Admin@example.test";
    public const string AdminPassword = "dobre haslo testowe";

    private static int _lastAddress;
    private readonly WebApplicationFactory<Program> _factory;

    public TestApi(DatabaseFixture database, params (string Key, string Value)[] settings)
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            foreach (var (key, value) in database.Settings) builder.UseSetting(key, value);
            builder.UseSetting("Proxy:TrustedAddresses", "127.0.0.1");
            builder.UseSetting("Catalog:OptionsCacheSeconds", "0");
            builder.UseSetting("Suggestions:CatalogSeconds", "0");
            foreach (var (key, value) in settings) builder.UseSetting(key, value);
            builder.ConfigureLogging(logging => logging.AddFilter<Recorder>(null, LogLevel.Information).AddProvider(new Recorder(Logs)));
        });
        _factory.UseKestrel(options => options.Listen(System.Net.IPAddress.Loopback, 0));
        try
        {
            _factory.StartServer();
        }
        catch
        {
            _factory.Dispose();
            throw;
        }

        Address = _factory.ClientOptions.BaseAddress;
        Http = new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false });
    }

    /// <summary>Wszystko, co API zapisało w logach, razem z adresami żądań.</summary>
    public ConcurrentQueue<string> Logs { get; } = new();

    private sealed class Recorder(ConcurrentQueue<string> lines) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => lines.Enqueue($"{formatter(state, exception)} {exception}");
        public void Dispose() { }
    }

    public Uri Address { get; }
    public HttpClient Http { get; }
    public IServiceProvider Services => _factory.Services;

    /// <summary>Nowy adres klienta, żeby limity prób z różnych testów się nie mieszały.</summary>
    public static string NewAddress()
    {
        var number = Interlocked.Increment(ref _lastAddress);
        return $"10.1.{number / 250}.{number % 250 + 1}";
    }

    public Browser NewBrowser(string? address = null) => new(this, address ?? NewAddress());

    /// <summary>Loguje administratora, a przy pierwszym użyciu bazy najpierw go tworzy.</summary>
    public async Task<Browser> AdminAsync()
    {
        var browser = NewBrowser();
        await browser.PostAsync("/api/setup", new { code = "kod-startowy", email = AdminEmail, password = AdminPassword });
        browser = NewBrowser();
        Assert.Equal(200, (await browser.LoginAsync(AdminEmail, AdminPassword)).Status);
        return browser;
    }

    public async Task<Reply> SendAsync(HttpRequestMessage request)
    {
        var response = await Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return new Reply((int)response.StatusCode, text == "" ? default : JsonDocument.Parse(text).RootElement, response);
    }

    public void Dispose()
    {
        Http.Dispose();
        _factory.Dispose();
    }
}

/// <summary>Minimalna przeglądarka: pamięta cookie sesji i token CSRF.</summary>
public sealed class Browser(TestApi api, string address)
{
    public TestApi Api => api;
    public string? Cookie { get; set; }
    public string? Csrf { get; set; }

    /// <summary>Pozostałe cookies: stany drugiego kroku, passkey i Google.</summary>
    public Dictionary<string, string> Others { get; private init; } = [];

    public Browser At(TestApi other) => new(other, address) { Cookie = Cookie, Csrf = Csrf, Others = Others };

    public Task<Reply> GetAsync(string path) => SendAsync(HttpMethod.Get, path, null);
    public Task<Reply> PostAsync(string path, object body) => SendAsync(HttpMethod.Post, path, body);

    public Task<Reply> LoginAsync(string login, string password) =>
        PostAsync("/api/session", new { email = login, password });

    public async Task<bool> IsSignedInAsync() =>
        (await GetAsync("/api/session")).Body.GetProperty("user").ValueKind == JsonValueKind.Object;

    public async Task<Reply> SendAsync(HttpMethod method, string path, object? body, string? fetchSite = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(api.Address, path));
        request.Headers.Add("X-Forwarded-For", address);
        var sent = Others.Select(cookie => $"{cookie.Key}={cookie.Value}").ToList();
        if (Cookie is not null) sent.Add($"{SessionStore.CookieName}={Cookie}");
        if (sent.Count > 0) request.Headers.Add("Cookie", string.Join("; ", sent));
        if (Csrf is not null) request.Headers.Add(CsrfProtection.Header, Csrf);
        if (fetchSite is not null) request.Headers.Add("Sec-Fetch-Site", fetchSite);
        if (body is not null) request.Content = JsonContent.Create(body);

        var reply = await api.SendAsync(request);
        if (reply.Response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            foreach (var cookie in cookies.Select(cookie => cookie.Split(';')[0].Split('=', 2)))
            {
                if (cookie[0] == SessionStore.CookieName) Cookie = cookie[1] == "" ? null : cookie[1];
                else if (cookie[1] == "") Others.Remove(cookie[0]);
                else Others[cookie[0]] = cookie[1];
            }
        }

        if (reply.Status == 200 && reply.Body.ValueKind == JsonValueKind.Object
            && reply.Body.TryGetProperty("csrfToken", out var csrf)) Csrf = csrf.GetString();
        return reply;
    }

    public async Task<string> CreateCodeAsync(Guid? instanceId = null)
    {
        var reply = await PostAsync("/api/admin/registration-codes", new { instanceId });
        Assert.Equal(200, reply.Status);
        return reply.Body.GetProperty("code").GetString()!;
    }

    public Task<Reply> SetStatusAsync(Guid instanceId, string status) =>
        PostAsync($"/api/admin/instances/{instanceId}/status", new { status });
}

/// <summary>Podpisujący klient z zachowaniem pluginu.</summary>
public sealed class Plugin(Guid instanceId, string secret)
{
    public Guid InstanceId => instanceId;
    public string Secret { get; set; } = secret;

    public static Task<Reply> RegisterAsync(TestApi api, string code, object? contractVersion = null) =>
        api.NewBrowser().PostAsync("/api/plugin/v1/register", new
        {
            registrationCode = code,
            name = "Serwer domowy",
            jellyfinVersion = "12.4.0",
            pluginVersion = "0.1.0",
            contractVersion = contractVersion ?? 1,
            nieznanePole = true,
        });

    public static Plugin From(Reply reply)
    {
        Assert.Equal(201, reply.Status);
        return new Plugin(reply.Body.GetProperty("instanceId").GetGuid(), reply.Body.GetProperty("secret").GetString()!);
    }

    public static async Task<Plugin> CreateActiveAsync(TestApi api, Browser admin)
    {
        var plugin = From(await RegisterAsync(api, await admin.CreateCodeAsync()));
        Assert.Equal(204, (await admin.SetStatusAsync(plugin.InstanceId, "active")).Status);
        return plugin;
    }

    public Task<Reply> StatusAsync(TestApi api) => SendAsync(api, HttpMethod.Get, "/api/plugin/v1/status");
    public Task<Reply> RotateAsync(TestApi api) => SendAsync(api, HttpMethod.Post, "/api/plugin/v1/secret/rotate");

    public Task<Reply> SendAsync(
        TestApi api, HttpMethod method, string target, byte[]? body = null, string? nonce = null, long offset = 0,
        string? signedTarget = null, byte[]? signedBody = null, Action<HttpRequestMessage>? change = null)
    {
        body ??= [];
        nonce ??= Guid.NewGuid().ToString("N");
        var timestamp = (DateTimeOffset.UtcNow.ToUnixTimeSeconds() + offset).ToString();
        var signature = RequestSignature.Compute(Convert.FromBase64String(Secret), method.Method, signedTarget ?? target,
            instanceId.ToString(), timestamp, nonce, signedBody ?? body);

        // Bez normalizacji, żeby ścieżka dotarła dokładnie taka, jak podano.
        var uri = new Uri(api.Address.GetLeftPart(UriPartial.Authority) + target,
            new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true });
        var request = new HttpRequestMessage(method, uri);
        if (method != HttpMethod.Get) request.Content = new ByteArrayContent(body);
        request.Headers.Add("X-Instance-Id", instanceId.ToString());
        request.Headers.Add("X-Timestamp", timestamp);
        request.Headers.Add("X-Nonce", nonce);
        request.Headers.Add("X-Signature", Convert.ToHexStringLower(signature));
        change?.Invoke(request);
        return api.SendAsync(request);
    }
}
