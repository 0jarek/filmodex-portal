using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Filmodex.Api.Http;
using Filmodex.Api.Legal;
using Filmodex.Api.Mail;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Accounts;

public sealed record SetupRequest(string? Code, string? Email, string? Password);
public sealed record LoginRequest(string? Email, string? Password);

public sealed record EmailRequest(string? Email, string? Language);
public sealed record TokenRequest(string? Token, string? Language = null);
/// <param name="Terms">Wersja regulaminu, którą ta osoba zaakceptowała na formularzu.</param>
public sealed record JoinRequest(string? Token, string? DisplayName, string? Password, int? Terms = null);
public sealed record ResetRequest(string? Token, string? Password, string? Language);

/// <summary>Wszystko, co działa bez zalogowania: pierwszy administrator, logowanie i linki jednorazowe.</summary>
public static class AccountEndpoints
{
    private const long SetupLockId = 7311592027;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    public static void MapAccounts(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/setup", async (
            AccountStore accounts, MailQueue mail, GoogleLogin google, PublicUrl url, [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database, CancellationToken cancellationToken) =>
            new
            {
                required = !await AdminExistsAsync(database, cancellationToken),
                publicRegistration = await accounts.PublicRegistrationAsync(cancellationToken),
                passwordReset = await mail.IsConfiguredAsync(cancellationToken),
                google = await google.ActiveClientIdAsync(cancellationToken) is not null,
                passkeys = url.AllowsPasskeys,
                publicUrl = url.Value,
            }).AllowAnonymous();
        app.MapPost("/api/setup", SetupAsync).AllowAnonymous();
        app.MapGet("/api/session", GetSessionAsync).AllowAnonymous();
        app.MapPost("/api/session", LoginAsync).AllowAnonymous();
        app.MapDelete("/api/session", LogoutAsync);

        app.MapPost("/api/password-reset/request", (EmailRequest request, HttpContext context, RateLimiter limiter, LinkRequests links) =>
            RequestLinkAsync("reset", request, context, limiter, links)).AllowAnonymous();
        app.MapPost("/api/password-reset", ResetPasswordAsync).AllowAnonymous();
        app.MapPost("/api/registration", (EmailRequest request, HttpContext context, RateLimiter limiter, LinkRequests links) =>
            RequestLinkAsync("registration", request, context, limiter, links)).AllowAnonymous();
        app.MapPost("/api/join/check", async Task<IResult> (
            TokenRequest request, HttpContext context, RateLimiter limiter, AccountStore accounts, LegalPages legal, CancellationToken cancellationToken) =>
        {
            if (await LinkLimitAsync(context, limiter) is { } limited) return limited;
            return await accounts.FindLinkAsync(request.Token, "invitation", cancellationToken) is { } email
                ? Results.Ok(new { email, termsVersion = await legal.VersionAsync(cancellationToken) }) : InvalidLink;
        }).AllowAnonymous();
        app.MapPost("/api/join", JoinAsync).AllowAnonymous();
        app.MapPost("/api/email-verification", async Task<IResult> (
            TokenRequest request, HttpContext context, RateLimiter limiter, AccountStore accounts, MailQueue mail, CancellationToken cancellationToken) =>
        {
            if (await LinkLimitAsync(context, limiter) is { } limited) return limited;
            var (confirmed, oldEmail) = await accounts.VerifyEmailAsync(request.Token ?? "", cancellationToken);
            if (!confirmed) return InvalidLink;
            if (oldEmail is not null)
                await mail.EnqueueAsync("email_changed", oldEmail, null, request.Language, TimeSpan.FromDays(1), cancellationToken);
            return Results.NoContent();
        }).AllowAnonymous();
    }

    private static ApiError InvalidLink => new(410, "link_invalid", "Link wygasł albo został już użyty.");

    private static async Task<IResult?> LinkLimitAsync(HttpContext context, RateLimiter limiter) =>
        await limiter.HitAsync("link:" + RateLimiter.ClientKey(context), 30, Window, context.RequestAborted) is { } wait
            ? ApiError.TooManyRequests(context, wait) : null;

    /// <summary>Zawsze ta sama odpowiedź. Czy konto istnieje, sprawdza dopiero LinkRequests w tle.</summary>
    private static async Task<IResult> RequestLinkAsync(
        string kind, EmailRequest request, HttpContext context, RateLimiter limiter, LinkRequests links)
    {
        if (await limiter.HitAsync("link-request:" + RateLimiter.ClientKey(context), 10, Window, context.RequestAborted) is { } wait)
            return ApiError.TooManyRequests(context, wait);
        if (AccountRules.Email(request.Email) is not { } email) return AccountRules.InvalidEmail;
        links.Add(new LinkRequest(kind, email, request.Language));
        return Results.Accepted();
    }

    private static async Task<IResult> JoinAsync(
        JoinRequest request, HttpContext context, RateLimiter limiter, PasswordHasher hasher, SignIn signIn, AccountStore accounts,
        LegalPages legal, CancellationToken cancellationToken)
    {
        if (await LinkLimitAsync(context, limiter) is { } limited) return limited;
        if (await accounts.FindLinkAsync(request.Token, "invitation", cancellationToken) is null) return InvalidLink;
        if (AccountRules.Name(request.DisplayName) is not { } name) return AccountRules.InvalidName;
        if (!AccountRules.IsPassword(request.Password)) return AccountRules.InvalidPassword;
        if (request.Terms is not { } terms) return LegalPages.TermsRequired;
        if (terms != await legal.VersionAsync(cancellationToken)) return LegalPages.TermsChanged;

        var hash = await hasher.HashAsync(request.Password!, cancellationToken);
        var (userId, error) = await accounts.JoinAsync(AccountStore.Hash(request.Token), name, hash, cancellationToken, terms: terms);
        if (error == "account_exists") return new ApiError(409, error, "Konto z tym adresem już istnieje.");
        if (error is not null) return InvalidLink;
        return await signIn.StampAsync(userId, cancellationToken) is { } stamp
            ? await signIn.FirstStepAsync(context, userId, stamp, "password") ?? InvalidLink : InvalidLink;
    }

    private static async Task<IResult> ResetPasswordAsync(
        ResetRequest request, HttpContext context, RateLimiter limiter, PasswordHasher hasher, AccountStore accounts, MailQueue mail,
        CancellationToken cancellationToken)
    {
        if (await LinkLimitAsync(context, limiter) is { } limited) return limited;
        if (await accounts.FindLinkAsync(request.Token, "reset", cancellationToken) is null) return InvalidLink;
        if (!AccountRules.IsPassword(request.Password)) return AccountRules.InvalidPassword;
        var hash = await hasher.HashAsync(request.Password!, cancellationToken);
        if (await accounts.ResetPasswordAsync(request.Token!, hash, cancellationToken) is not { } email) return InvalidLink;
        await mail.EnqueueAsync("password_changed", email, null, request.Language, TimeSpan.FromDays(1), cancellationToken);
        return Results.NoContent();
    }

    private static async Task<object> GetSessionAsync(HttpContext context, TestAdmin testAdmin, LoginFlows flows, Skins skins, Avatars avatars, LegalPages legal)
    {
        var user = context.User;
        var (own, common) = await skins.FindAsync(user, context.RequestAborted);
        var skin = new { own, @default = common };
        if (user.Identity is not { IsAuthenticated: true })
            return new { user = (object?)null, secondStep = await flows.FindAsync(context, LoginFlows.SecondStep) is not null, skin };
        return new
        {
            user = new
            {
                email = user.FindFirstValue(ClaimTypes.Email),
                displayName = user.FindFirstValue(ClaimTypes.Name),
                isMainAdmin = user.IsMainAdmin(),
                canModerate = SessionAuthentication.ModeratorRoles.Any(user.IsInRole),
                managesServers = user.IsMainAdmin() || user.HasClaim(claim => claim.Type == SessionAuthentication.InstanceClaim),
                testAdminEnabled = user.IsMainAdmin() && testAdmin.Enabled,
                avatar = await avatars.OwnAsync(user.Id(), context.RequestAborted),
                isTestAccount = user.HasClaim(claim => claim.Type == SessionAuthentication.TestAccountClaim),
            },
            // Wersja regulaminu do zaakceptowania. Null: nie trzeba o nic pytać.
            termsToAccept = await legal.ToAcceptAsync(user.Id(), context.RequestAborted),
            skin,
            csrfToken = SessionStore.CsrfToken(context.Request.Cookies[SessionStore.CookieName]!),
        };
    }

    private static async Task<IResult> SetupAsync(
        SetupRequest request, HttpContext context, IConfiguration configuration, RateLimiter limiter,
        PasswordHasher hasher, SignIn signIn,
        [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database, CancellationToken cancellationToken)
    {
        if (await limiter.HitAsync("setup:" + RateLimiter.ClientKey(context), 10, Window, cancellationToken) is { } wait)
            return ApiError.TooManyRequests(context, wait);

        var alreadyDone = new ApiError(409, "setup_done", "Pierwszy administrator już istnieje.");
        if (await AdminExistsAsync(database, cancellationToken)) return alreadyDone;

        // Kod zna tylko osoba z dostępem do plików serwera.
        var code = configuration["setup_code"]!.Trim();
        if (!CryptographicOperations.FixedTimeEquals(
                SHA256.HashData(Encoding.UTF8.GetBytes(code)),
                SHA256.HashData(Encoding.UTF8.GetBytes(request.Code?.Trim() ?? ""))))
            return new ApiError(403, "invalid_setup_code", "Kod jest nieprawidłowy.");

        if (AccountRules.Email(request.Email) is not { } email) return AccountRules.InvalidEmail;
        if (!AccountRules.IsPassword(request.Password)) return AccountRules.InvalidPassword;

        var hash = await hasher.HashAsync(request.Password!, cancellationToken);
        var userId = Guid.CreateVersion7();
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        await using (var transaction = await connection.BeginTransactionAsync(cancellationToken))
        {
            // Blokada sprawia, że z dwóch równoczesnych żądań powstanie jeden administrator.
            await transaction.ExecuteAsync("SELECT pg_advisory_xact_lock($1)", cancellationToken, SetupLockId);
            var created = await transaction.ExecuteAsync(
                """
                INSERT INTO identity.users (user_id, email, email_normalized, password_hash, is_main_admin, display_name)
                SELECT $1, $2, $3, $4, true, 'Administrator' WHERE NOT EXISTS (SELECT FROM identity.users WHERE is_main_admin AND NOT is_test_account)
                """, cancellationToken, userId, email, AccountRules.Normalize(email), hash);
            if (created == 0) return alreadyDone;
            await AuditLog.WriteAsync(transaction, userId, "setup", cancellationToken, userId);
            await transaction.CommitAsync(cancellationToken);
        }

        return (await signIn.FirstStepAsync(context, userId, (await signIn.StampAsync(userId, cancellationToken))!.Value, "password"))!;
    }

    private static async Task<IResult> LoginAsync(
        LoginRequest request, HttpContext context, RateLimiter limiter, PasswordHasher hasher, SignIn signIn,
        [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database, CancellationToken cancellationToken)
    {
        var invalid = new ApiError(401, "invalid_credentials", "Nieprawidłowy e-mail lub hasło.");
        var email = AccountRules.Normalize(request.Email ?? "");
        if (email.Length is 0 or > 254 || request.Password is not { Length: > 0 and <= PasswordHasher.MaxLength } password)
            return invalid;

        // Limit konta jest wysoki, żeby obca osoba nie mogła łatwo zablokować komuś logowania.
        var client = RateLimiter.ClientKey(context);
        var pairKey = "login:" + client + ":" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(email)));
        var accountKey = "login-account:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(email)));
        foreach (var (key, limit) in new[] { (pairKey, 5), ("login-ip:" + client, 30), (accountKey, 100) })
        {
            if (await limiter.HitAsync(key, limit, Window, cancellationToken) is { } wait)
                return ApiError.TooManyRequests(context, wait);
        }

        var user = (await database.QueryAsync(
            "SELECT user_id, password_hash, security_stamp FROM identity.users WHERE email_normalized = $1 AND blocked_at IS NULL",
            row => (Id: row.GetGuid(0), Hash: row.Nullable<string>(1), Stamp: row.GetGuid(2)), cancellationToken, email)).FirstOrDefault();
        if (!await hasher.VerifyAsync(password, user.Hash, cancellationToken)) return invalid;
        if (await signIn.FirstStepAsync(context, user.Id, user.Stamp, "password") is not { } signedIn) return invalid;

        await limiter.ResetAsync(pairKey, cancellationToken);
        return signedIn;
    }

    private static async Task<IResult> LogoutAsync(HttpContext context, SessionStore sessions)
    {
        await sessions.DeleteAsync(context, context.Request.Cookies[SessionStore.CookieName]!);
        // Okładki i zdjęcia mają „private, no-cache”, więc przeglądarka trzyma je na dysku. Następna osoba przy tym urządzeniu nie powinna ich tam zastać.
        context.Response.Headers["Clear-Site-Data"] = "\"cache\"";
        return Results.NoContent();
    }

    private static async Task<bool> AdminExistsAsync(NpgsqlDataSource database, CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT EXISTS (SELECT FROM identity.users WHERE is_main_admin AND NOT is_test_account)",
            row => row.GetBoolean(0), cancellationToken)).Single();
}
