using System.Security.Claims;
using Fido2NetLib;
using Filmodex.Api.Http;
using Filmodex.Api.Mail;
using Filmodex.Api.Notices;
using Filmodex.Api.Personal;
using Filmodex.Data;
using Net.Codecrete.QrCodeGenerator;
using Npgsql;

namespace Filmodex.Api.Accounts;

public sealed record ConfirmRequest(string? Password, string? Code);
public sealed record PasskeyRequest(string? Name, AuthenticatorAttestationRawResponse? Credential);
public sealed record GoogleSettingsRequest(string? ClientId, string? ClientSecret);

/// <summary>Zabezpieczenia własnego konta oraz wyłączanie MFA i ustawienia Google przez administratora.</summary>
public static class SecurityEndpoints
{
    public static void MapSecurity(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/account/security", OverviewAsync);
        app.MapPost("/api/account/confirm", ConfirmAsync);
        app.MapPost("/api/account/confirm/passkey", async (
            AuthenticatorAssertionRawResponse response, HttpContext context, ClaimsPrincipal user, Passkeys passkeys, SessionStore sessions) =>
        {
            if (await passkeys.VerifyAsync(context, response) is not var (userId, _) || userId != user.Id()) return SignInEndpoints.InvalidPasskey;
            await sessions.ConfirmAsync(Session(context), context.RequestAborted);
            return Results.NoContent();
        });

        // Każda zmiana wymaga potwierdzenia tożsamości z ostatnich 10 minut.
        var changes = app.MapGroup("/api/account");
        changes.AddEndpointFilter(async (context, next) =>
        {
            var user = context.HttpContext.User;
            return user.IsTestAccount() ? AccountRules.TestAccount : user.IsConfirmed() ? await next(context) : AccountRules.ConfirmRequired;
        });
        changes.MapPost("/totp", async Task<IResult> (
            ClaimsPrincipal user, MfaStore mfa, IConfiguration configuration, CancellationToken cancellationToken) =>
        {
            if (await mfa.StartTotpAsync(user.Id(), cancellationToken) is not { } secret)
                return new ApiError(409, "totp_enabled", "Kody z aplikacji są już włączone.");
            var (issuer, text) = (configuration["App:Name"] ?? "", Totp.Base32(secret));
            var address = $"otpauth://totp/{Uri.EscapeDataString($"{issuer}:{user.FindFirstValue(ClaimTypes.Email)}")}?secret={text}&issuer={Uri.EscapeDataString(issuer)}";
            var code = QrCode.EncodeText(address, QrCode.Ecc.Medium);
            return Results.Ok(new { secret = text, qrPath = code.ToGraphicsPath(4), qrSize = code.Size + 8 });
        });
        changes.MapPost("/totp/confirm", async Task<IResult> (
            CodeRequest request, HttpContext context, ClaimsPrincipal user, MfaStore mfa, CancellationToken cancellationToken) =>
        {
            var (ok, codes) = await mfa.ConfirmTotpAsync(user.Id(), request.Code ?? "", Session(context), cancellationToken);
            return ok ? Results.Ok(new { recoveryCodes = codes }) : new ApiError(422, "wrong_code", "Kod jest nieprawidłowy.");
        });
        changes.MapDelete("/totp", async (HttpContext context, ClaimsPrincipal user, MfaStore mfa, CancellationToken cancellationToken) =>
        {
            await mfa.RemoveTotpAsync(user.Id(), Session(context), cancellationToken);
            return Results.NoContent();
        });
        changes.MapPost("/recovery-codes", async Task<IResult> (HttpContext context, ClaimsPrincipal user, MfaStore mfa, CancellationToken cancellationToken) =>
            await mfa.ReplaceRecoveryCodesAsync(user.Id(), Session(context), cancellationToken) is { } codes
                ? Results.Ok(new { recoveryCodes = codes }) : new ApiError(409, "mfa_off", "Najpierw włącz drugi krok logowania."));

        changes.MapPost("/passkeys/options", async Task<IResult> (HttpContext context, ClaimsPrincipal user, PublicUrl url, Passkeys passkeys) =>
            url.AllowsPasskeys
                ? Results.Text(await passkeys.CreateOptionsAsync(context, user.Id(), user.FindFirstValue(ClaimTypes.Email)!, user.FindFirstValue(ClaimTypes.Name)!), "application/json")
                : new ApiError(409, "passkeys_unavailable", "Adres portalu nie pozwala na passkeys."));
        changes.MapPost("/passkeys", async Task<IResult> (PasskeyRequest request, HttpContext context, ClaimsPrincipal user, Passkeys passkeys) =>
        {
            var name = string.Concat((request.Name ?? "").Where(character => !char.IsControl(character))).Trim();
            if (name.Length is 0 or > 50) return new ApiError(422, "invalid_data", "Podaj nazwę.", "name");
            if (request.Credential is null) return SignInEndpoints.InvalidPasskey;
            var (ok, codes) = await passkeys.AddAsync(context, user.Id(), name, request.Credential, Session(context));
            return ok ? Results.Ok(new { recoveryCodes = codes }) : SignInEndpoints.InvalidPasskey;
        });
        changes.MapDelete("/passkeys/{passkeyId:guid}", async Task<IResult> (
            Guid passkeyId, HttpContext context, ClaimsPrincipal user, MfaStore mfa, CancellationToken cancellationToken) =>
        {
            var id = user.Id();
            var last = false;
            var (ok, _) = await mfa.ChangeAsync(id, id, "passkey_removed", Session(context), cancellationToken, async transaction =>
            {
                last = (await transaction.QueryAsync(
                    """
                    SELECT password_hash IS NULL AND NOT EXISTS (SELECT FROM identity.external_logins WHERE user_id = $1)
                        AND NOT EXISTS (SELECT FROM identity.passkeys WHERE user_id = $1 AND passkey_id <> $2) FROM identity.users WHERE user_id = $1
                    """, row => row.GetBoolean(0), cancellationToken, id, passkeyId)).Single();
                return last ? 0 : await transaction.ExecuteAsync(
                    "DELETE FROM identity.passkeys WHERE passkey_id = $1 AND user_id = $2", cancellationToken, passkeyId, id);
            });
            return last ? LastMethod : ok ? Results.NoContent() : new ApiError(404, "not_found", "Nie ma takiego klucza.");
        });
        changes.MapDelete("/google", async Task<IResult> (ClaimsPrincipal user, AccountStore accounts, MfaStore mfa, CancellationToken cancellationToken) =>
        {
            if (!await accounts.UnlinkGoogleAsync(user.Id(), cancellationToken)) return LastMethod;
            await mfa.NotifyAsync(user.FindFirstValue(ClaimTypes.Email)!, "security_changed", cancellationToken);
            return Results.NoContent();
        });
        changes.MapPost("/email", ChangeEmailAsync);
        changes.MapDelete("", DeleteAccountAsync);

        var admin = app.MapGroup("/api/admin").RequireAuthorization(SessionAuthentication.MainAdmin);
        admin.MapPost("/users/{userId:guid}/disable-mfa", async Task<IResult> (
            Guid userId, ClaimsPrincipal user, MfaStore mfa, CancellationToken cancellationToken) =>
        {
            // Własne MFA wyłącza się w ustawieniach konta. Inaczej przejęta sesja administratora pozwalałaby je ominąć.
            if (userId == user.Id()) return new ApiError(409, "own_account", "Swoje zabezpieczenia zmień w ustawieniach konta.");
            if (!user.IsConfirmed()) return AccountRules.ConfirmRequired;
            return await mfa.DisableAsync(user.Id(), userId, cancellationToken)
                ? Results.NoContent() : new ApiError(404, "not_found", "To konto nie ma drugiego kroku.");
        });
        admin.MapGet("/google", async (GoogleLogin google, CancellationToken cancellationToken) =>
            new { clientId = await google.ClientIdAsync(cancellationToken), redirectUri = google.RedirectUri, allowed = google.IsAllowed });
        admin.MapPut("/google", async Task<IResult> (
            GoogleSettingsRequest request, ClaimsPrincipal user, GoogleLogin google, AuditLog audit, CancellationToken cancellationToken) =>
        {
            if (request.ClientId?.Trim() is not { Length: > 0 and <= 255 } clientId || request.ClientSecret?.Length > 500)
                return new ApiError(422, "invalid_data", "Podaj identyfikator klienta.", "clientId");
            if (!await google.SaveAsync(clientId, request.ClientSecret?.Trim(), cancellationToken))
                return new ApiError(422, "google_secret_required", "Podaj sekret klienta.");
            await audit.WriteAsync(user.Id(), "google_changed", cancellationToken);
            return Results.NoContent();
        });
        admin.MapDelete("/google", async (ClaimsPrincipal user, GoogleLogin google, AuditLog audit, CancellationToken cancellationToken) =>
        {
            await google.RemoveAsync(cancellationToken);
            await audit.WriteAsync(user.Id(), "google_removed", cancellationToken);
            return Results.NoContent();
        });
    }

    /// <summary>Wysyła link na nowy adres. Odpowiedź nie zdradza, czy ktoś już ma na nim konto.</summary>
    private static async Task<IResult> ChangeEmailAsync(
        EmailRequest request, HttpContext context, ClaimsPrincipal user, AccountStore accounts, MailQueue mail, RateLimiter limiter,
        [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database, CancellationToken cancellationToken)
    {
        if (AccountRules.Email(request.Email) is not { } email) return AccountRules.InvalidEmail;
        if (!await mail.IsConfiguredAsync(cancellationToken)) return MailEndpoints.NotConfigured;
        foreach (var key in new[] { $"email-change:{user.Id()}", $"mail:{AccountRules.Normalize(email)}" })
        {
            if (await limiter.HitAsync(key, 5, TimeSpan.FromHours(1), cancellationToken) is { } wait) return ApiError.TooManyRequests(context, wait);
        }

        var lifetime = TimeSpan.FromHours(24);
        var owners = await database.QueryAsync("SELECT user_id FROM identity.users WHERE email_normalized = $1",
            row => row.GetGuid(0), cancellationToken, AccountRules.Normalize(email));
        var taken = owners.Count > 0 && owners[0] != user.Id();
        var link = taken ? null : mail.Link("verify", await accounts.CreateLinkAsync("email_change", email, user.Id(), user.Id(), true, lifetime, cancellationToken));
        return await mail.EnqueueAsync(taken ? "account_exists" : "email_change", email, link, request.Language, lifetime, cancellationToken)
            ? Results.Accepted() : MailEndpoints.NotConfigured;
    }

    private static async Task<IResult> DeleteAccountAsync(
        HttpContext context, ClaimsPrincipal user, AccountStore accounts, SessionStore sessions, MailQueue mail,
        [FromKeyedServices(DbRole.UserData)] NpgsqlDataSource userData, [FromKeyedServices(DbRole.Availability)] NpgsqlDataSource availability,
        CancellationToken cancellationToken)
    {
        var (id, email) = (user.Id(), user.FindFirstValue(ClaimTypes.Email)!);
        var error = await accounts.DeleteAsync(id, async () =>
        {
            await availability.ExecuteAsync("DELETE FROM availability.user_assignments WHERE user_id = $1", cancellationToken, id);
            await AccountLinks.ForgetPersonAsync(userData, id, cancellationToken);
            await NoticeList.ForgetPersonAsync(userData, id, cancellationToken);
            await userData.ExecuteAsync("SELECT user_data.forget_circle($1)", cancellationToken, id);
            await userData.ExecuteAsync("SELECT user_data.forget_newsletter_person($1)", cancellationToken, id);
            await mail.ForgetAsync(email, cancellationToken);
        }, cancellationToken);
        if (error == "last_admin") return new ApiError(409, error, "To ostatni główny administrator.");
        if (error is not null) return AccountRules.TestAccount;
        await sessions.DeleteAsync(context, Session(context));
        await mail.EnqueueAsync("account_deleted", email, null, context.Request.Query["lang"], TimeSpan.FromDays(1), cancellationToken);
        return Results.NoContent();
    }

    private static ApiError LastMethod => new(409, "last_login_method", "To jedyny sposób logowania na to konto.");

    private static string Session(HttpContext context) => context.Request.Cookies[SessionStore.CookieName]!;

    private static async Task<IResult> OverviewAsync(
        ClaimsPrincipal user, [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database, CancellationToken cancellationToken)
    {
        var passkeys = await database.QueryAsync(
            "SELECT passkey_id, name, created_at, last_used_at FROM identity.passkeys WHERE user_id = $1 ORDER BY created_at",
            row => new { passkeyId = row.GetGuid(0), name = row.GetString(1), createdAt = row.GetDateTime(2), lastUsedAt = row.Nullable<DateTime?>(3) },
            cancellationToken, user.Id());
        return Results.Ok((await database.QueryAsync(
            """
            SELECT password_hash IS NOT NULL, EXISTS (SELECT FROM identity.totp WHERE user_id = $1 AND confirmed_at IS NOT NULL),
                (SELECT count(*)::int FROM identity.recovery_codes WHERE user_id = $1 AND used_at IS NULL),
                (SELECT email FROM identity.external_logins WHERE user_id = $1 AND provider = 'google')
            FROM identity.users WHERE user_id = $1
            """,
            row => new
            {
                hasPassword = row.GetBoolean(0), totp = row.GetBoolean(1), recoveryCodesLeft = row.GetInt32(2), googleEmail = row.Nullable<string>(3),
                passkeys, confirmed = user.IsConfirmed(),
            }, cancellationToken, user.Id())).Single());
    }

    /// <summary>Hasło, a przy włączonym MFA także kod. Bez hasła można potwierdzić się passkey albo zalogować ponownie.</summary>
    private static async Task<IResult> ConfirmAsync(
        ConfirmRequest request, HttpContext context, ClaimsPrincipal user, PasswordHasher hasher, RateLimiter limiter, MfaStore mfa, SessionStore sessions,
        [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database, CancellationToken cancellationToken)
    {
        var (hash, needsCode) = (await database.QueryAsync("SELECT password_hash, identity.has_mfa(user_id) FROM identity.users WHERE user_id = $1",
            row => (row.Nullable<string>(0), row.GetBoolean(1)), cancellationToken, user.Id())).Single();
        if (hash is null) return new ApiError(409, "sign_in_again", "Wyloguj się i zaloguj ponownie.");
        var key = $"password:{user.Id()}";
        if (await limiter.HitAsync(key, 5, TimeSpan.FromMinutes(15), cancellationToken) is { } wait) return ApiError.TooManyRequests(context, wait);
        if (request.Password is not { Length: > 0 and <= PasswordHasher.MaxLength } password || !await hasher.VerifyAsync(password, hash, cancellationToken))
            return new ApiError(422, "wrong_password", "Hasło jest nieprawidłowe.");
        await limiter.ResetAsync(key, cancellationToken);
        if (needsCode && (await mfa.VerifyAsync(context, user.Id(), request.Code)).Error is { } error) return error;
        await sessions.ConfirmAsync(Session(context), cancellationToken);
        return Results.NoContent();
    }
}
