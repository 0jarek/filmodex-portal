using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Filmodex.Api.Http;
using Filmodex.Api.Plugin;
using Filmodex.Data;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace Filmodex.Api.Accounts;

/// <param name="Picture">Ścieżka zdjęcia konta. Google podaje ją tylko wtedy, gdy poprosiliśmy o profil.</param>
public sealed record GoogleIdentity(string Subject, string Email, bool EmailVerified, string? Picture = null);

/// <summary>Co ma się stać po powrocie z Google. Trzymane w bazie, więc przeglądarka nie może tego zmienić.</summary>
public sealed record GoogleState(string Purpose, string Nonce, string Verifier, byte[]? InvitationHash, string? DisplayName);

/// <summary>
/// Logowanie przez Google: OpenID Connect z kodem, PKCE, state i nonce. Podpis i pola tokenu sprawdza
/// biblioteka Microsoft.IdentityModel. Włączone dopiero po podaniu danych klienta.
/// </summary>
public sealed class GoogleLogin(
    [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database, [FromKeyedServices(DbRole.SecretsApi)] NpgsqlDataSource secrets,
    SecretCipher cipher, LoginFlows flows, PublicUrl url, IConfiguration configuration, ILogger<GoogleLogin> logger) : IDisposable
{
    public const string Provider = "google";
    private const string SecretName = "google_oidc_client_secret";

    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(10) })
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    private ConfigurationManager<OpenIdConnectConfiguration>? _discovery;

    // Inny adres jest tylko do testów z lokalną atrapą.
    private string Authority => (configuration["Google:Authority"] ?? "https://accounts.google.com").TrimEnd('/');

    /// <summary>
    /// Znak w przeglądarce osoby, która wybrała zdjęcie z Google. Tylko wtedy zwykłe logowanie prosi też o profil,
    /// a wszyscy inni oddają portalowi sam adres e-mail.
    /// </summary>
    private const string PictureCookie = "__Host-google-picture";

    public static void AskForPicture(HttpContext context, bool enabled)
    {
        if (enabled) context.Response.Cookies.Append(PictureCookie, "1", SessionStore.Options(TimeSpan.FromDays(365)));
        else if (context.Request.Cookies.ContainsKey(PictureCookie)) context.Response.Cookies.Delete(PictureCookie, SessionStore.Options(null));
    }

    public string RedirectUri => url.Value + "/api/google/callback";

    public void Dispose() => _http.Dispose();

    public async Task<string?> ClientIdAsync(CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT google_client_id FROM identity.settings", row => row.Nullable<string>(0), cancellationToken)).Single();

    /// <summary>Czy API może wyjść do Internetu. Decyduje plik .env, bo bez tego kontener nie ma nawet sieci na zewnątrz.</summary>
    public bool IsAllowed => !configuration.GetValue("Google:Offline", false);

    /// <summary>Identyfikator klienta, gdy logowanie jest ustawione i dozwolone.</summary>
    public async Task<string?> ActiveClientIdAsync(CancellationToken cancellationToken) => IsAllowed ? await ClientIdAsync(cancellationToken) : null;

    /// <summary>Zwraca false, gdy brakuje sekretu dla nowego klienta.</summary>
    public async Task<bool> SaveAsync(string clientId, string? secret, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(secret))
        {
            var (ciphertext, version) = cipher.Encrypt(Encoding.UTF8.GetBytes(secret), SecretName);
            await secrets.ExecuteAsync(
                """
                INSERT INTO integration.api_secrets (name, ciphertext, key_version) VALUES ($1, $2, $3)
                ON CONFLICT (name) DO UPDATE SET ciphertext = excluded.ciphertext, key_version = excluded.key_version, updated_at = now()
                """, cancellationToken, SecretName, ciphertext, version);
        }
        else if (await ClientIdAsync(cancellationToken) != clientId)
        {
            return false;
        }

        await database.ExecuteAsync("UPDATE identity.settings SET google_client_id = $1", cancellationToken, clientId);
        return true;
    }

    public async Task RemoveAsync(CancellationToken cancellationToken)
    {
        await database.ExecuteAsync("UPDATE identity.settings SET google_client_id = NULL", cancellationToken);
        await secrets.ExecuteAsync("DELETE FROM integration.api_secrets WHERE name = $1", cancellationToken, SecretName);
    }

    /// <summary>Adres strony Google, na którą trzeba przejść, albo null, gdy logowanie jest wyłączone lub Google nie odpowiada.</summary>
    public async Task<string?> StartAsync(HttpContext context, string purpose, Guid? userId, byte[]? invitationHash, string? displayName)
    {
        if (await ActiveClientIdAsync(context.RequestAborted) is not { } clientId || await DiscoverAsync(context.RequestAborted) is not { } google) return null;
        var state = new GoogleState(purpose, Random(), Random(), invitationHash, displayName);
        var token = await flows.StartAsync(context, LoginFlows.Google, userId, null, state, TimeSpan.FromMinutes(10));
        return QueryHelpers.AddQueryString(google.AuthorizationEndpoint, new Dictionary<string, string?>
        {
            ["client_id"] = clientId,
            ["redirect_uri"] = RedirectUri,
            ["response_type"] = "code",
            ["scope"] = purpose == "avatar" || (purpose == "login" && context.Request.Cookies.ContainsKey(PictureCookie)) ? "openid email profile" : "openid email",
            ["state"] = token,
            ["nonce"] = state.Nonce,
            ["code_challenge"] = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(state.Verifier))),
            ["code_challenge_method"] = "S256",
            ["prompt"] = "select_account",
        });
    }

    /// <summary>Sprawdza powrót z Google. Null oznacza, że czegokolwiek nie dało się potwierdzić.</summary>
    public async Task<(GoogleIdentity Identity, GoogleState State, Guid? UserId)?> FinishAsync(HttpContext context, string? state, string? code)
    {
        // Adres powrotu musi otworzyć ta sama przeglądarka, która zaczęła logowanie.
        if (string.IsNullOrEmpty(state) || LoginFlows.TokenOf(context, LoginFlows.Google) != state) return null;
        if (await flows.TakeAsync(context, LoginFlows.Google) is not { } flow || string.IsNullOrEmpty(code)) return null;
        var saved = flow.Read<GoogleState>();
        var cancellationToken = context.RequestAborted;
        if (await ActiveClientIdAsync(cancellationToken) is not { } clientId || await DiscoverAsync(cancellationToken) is not { } google
            || await SecretAsync(cancellationToken) is not { } secret) return null;

        try
        {
            using var response = await _http.PostAsync(google.TokenEndpoint, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = RedirectUri,
                ["client_id"] = clientId, ["client_secret"] = secret, ["code_verifier"] = saved.Verifier,
            }), cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Google odmówił wymiany kodu: {Status}", (int)response.StatusCode);
                return null;
            }

            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var result = await new JsonWebTokenHandler { MapInboundClaims = false }.ValidateTokenAsync(body.RootElement.GetProperty("id_token").GetString(),
                new TokenValidationParameters
                {
                    ValidIssuer = google.Issuer, ValidAudience = clientId, IssuerSigningKeys = google.SigningKeys,
                    ValidAlgorithms = [SecurityAlgorithms.RsaSha256], RequireSignedTokens = true, RequireExpirationTime = true,
                });
            if (!result.IsValid)
            {
                logger.LogWarning("Token Google jest nieprawidłowy: {Reason}", result.Exception?.GetType().Name);
                return null;
            }

            string? Claim(string name) => result.Claims.TryGetValue(name, out var value) ? value?.ToString() : null;
            if (Claim("nonce") != saved.Nonce || Claim("sub") is not { Length: > 0 and <= 255 } subject || AccountRules.Email(Claim("email")) is not { } email)
                return null;
            return (new GoogleIdentity(subject, email, string.Equals(Claim("email_verified"), "true", StringComparison.OrdinalIgnoreCase), Avatars.PathOf(Claim("picture"))), saved, flow.UserId);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Logowanie przez Google nie powiodło się: {Reason}", exception.GetType().Name);
            return null;
        }
    }

    private async Task<string?> SecretAsync(CancellationToken cancellationToken) =>
        (await secrets.QueryAsync("SELECT ciphertext, key_version FROM integration.api_secrets WHERE name = $1",
            row => Encoding.UTF8.GetString(cipher.Decrypt(row.GetFieldValue<byte[]>(0), row.GetString(1), SecretName)), cancellationToken, SecretName)).FirstOrDefault();

    private async Task<OpenIdConnectConfiguration?> DiscoverAsync(CancellationToken cancellationToken)
    {
        _discovery ??= new ConfigurationManager<OpenIdConnectConfiguration>(Authority + "/.well-known/openid-configuration",
            new OpenIdConnectConfigurationRetriever(), new HttpDocumentRetriever(_http) { RequireHttps = Authority.StartsWith("https://", StringComparison.Ordinal) });
        try
        {
            return await _discovery.GetConfigurationAsync(cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Google nie odpowiada: {Reason}", exception.GetType().Name);
            return null;
        }
    }

    private static string Random() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
}
