using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Filmodex.Api.Http;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Filmodex.Api.Accounts;

public sealed class SessionAuthentication(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, SessionStore sessions)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Session";
    public const string MainAdmin = "MainAdmin";

    /// <summary>Rola moderatora katalogu.</summary>
    public const string Moderator = "Moderator";

    /// <summary>Polityka: moderowanie katalogu. Jest osobna od zarządzania serwerami i ustawieniami.</summary>
    public const string ModerateCatalog = "ModerateCatalog";

    /// <summary>Polityka: zarządzanie serwerami. Do którego serwera, sprawdza AccountRules.RequireOwnInstance.</summary>
    public const string ManageInstances = "ManageInstances";

    /// <summary>Polityka: odświeżanie danych. Zakres zależy od roli i sprawdza go RefreshService.</summary>
    public const string RefreshTitles = "RefreshTitles";

    /// <summary>Administrator instancji ma po jednym takim wpisie na serwer.</summary>
    public const string InstanceClaim = "instance";

    /// <summary>Tożsamość potwierdzona w tej sesji w ostatnich 10 minutach.</summary>
    public const string ConfirmedClaim = "confirmed";
    public const string TestAccountClaim = "test-account";

    /// <summary>Role z prawem moderowania. WWW dostaje wynik jako canModerate.</summary>
    public static readonly string[] ModeratorRoles = [MainAdmin, Moderator];

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Request.Cookies[SessionStore.CookieName] is not { Length: 64 } token) return AuthenticateResult.NoResult();
        if (await sessions.FindAsync(token, Context.RequestAborted) is not { } user) return AuthenticateResult.NoResult();

        List<Claim> claims = [new(ClaimTypes.NameIdentifier, user.UserId.ToString()), new(ClaimTypes.Email, user.Email), new(ClaimTypes.Name, user.DisplayName)];
        if (user.IsMainAdmin) claims.Add(new Claim(ClaimTypes.Role, MainAdmin));
        if (user.IsModerator) claims.Add(new Claim(ClaimTypes.Role, Moderator));
        if (user.Confirmed) claims.Add(new Claim(ConfirmedClaim, ""));
        if (user.IsTestAccount) claims.Add(new Claim(TestAccountClaim, ""));
        claims.AddRange(user.Instances.Select(instance => new Claim(InstanceClaim, instance.ToString())));
        return AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName)), SchemeName));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties) =>
        new ApiError(401, "not_signed_in", "Zaloguj się.").ExecuteAsync(Context);

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) =>
        new ApiError(403, "forbidden", "Brak uprawnień.").ExecuteAsync(Context);
}

/// <summary>
/// Ochrona CSRF dla żądań przeglądarki: odrzuca żądania z innych stron, a przy aktywnej sesji wymaga
/// nagłówka z tokenem. API pluginu nie używa cookies, więc go to nie dotyczy.
/// </summary>
public static class CsrfProtection
{
    public const string Header = "X-CSRF-Token";

    public static async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var method = context.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method)
            || context.Request.Path.StartsWithSegments("/api/plugin"))
        {
            await next(context);
            return;
        }

        var site = context.Request.Headers["Sec-Fetch-Site"].ToString();
        var allowed = site is "" or "same-origin";
        if (allowed && context.User.Identity is { IsAuthenticated: true })
        {
            var expected = SessionStore.CsrfToken(context.Request.Cookies[SessionStore.CookieName]!);
            allowed = CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(context.Request.Headers[Header].ToString()));
        }

        if (allowed) await next(context);
        else await new ApiError(403, "csrf", "Odśwież stronę i spróbuj ponownie.").ExecuteAsync(context);
    }
}
