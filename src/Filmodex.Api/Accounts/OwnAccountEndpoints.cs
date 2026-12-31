using System.Security.Claims;
using Filmodex.Api.Http;
using Filmodex.Api.Mail;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Accounts;

public sealed record NameRequest(string? DisplayName);
public sealed record ChangePasswordRequest(string? Current, string? Password, string? Language);
public sealed record LanguageRequest(string? Language);

/// <summary>Własne konto zalogowanej osoby.</summary>
public static class OwnAccountEndpoints
{
    public static void MapOwnAccount(this IEndpointRouteBuilder app)
    {
        var account = app.MapGroup("/api/account");
        account.MapGet("", async (
            ClaimsPrincipal user, MailQueue mail, [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database, CancellationToken cancellationToken) =>
        {
            var canMail = await mail.IsConfiguredAsync(cancellationToken);
            return (await database.QueryAsync(
                "SELECT email, display_name, email_verified_at IS NOT NULL, is_test_account FROM identity.users WHERE user_id = $1",
                row => new
                {
                    email = row.GetString(0), displayName = row.GetString(1), verified = row.GetBoolean(2), isTestAccount = row.GetBoolean(3),
                    canMail, canVerify = canMail && !row.GetBoolean(2) && !row.GetBoolean(3),
                }, cancellationToken, user.Id())).Single();
        });
        account.MapPut("", async Task<IResult> (
            NameRequest request, ClaimsPrincipal user, AuditLog audit, [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database,
            CancellationToken cancellationToken) =>
        {
            if (AccountRules.Name(request.DisplayName) is not { } name) return AccountRules.InvalidName;
            await database.ExecuteAsync("UPDATE identity.users SET display_name = $2 WHERE user_id = $1", cancellationToken, user.Id(), name);
            await audit.WriteAsync(user.Id(), "name_changed", cancellationToken, user.Id(), details: new { name });
            return Results.NoContent();
        });
        account.MapPost("/password", ChangePasswordAsync);
        account.MapPost("/verification", async Task<IResult> (
            LanguageRequest request, HttpContext context, ClaimsPrincipal user, AccountStore accounts, MailQueue mail, RateLimiter limiter,
            CancellationToken cancellationToken) =>
        {
            var email = user.FindFirstValue(ClaimTypes.Email)!;
            if (AccountRules.Email(email) is null) return AccountRules.InvalidEmail; // Login konta testowego nie musi być adresem.
            if (!await mail.IsConfiguredAsync(cancellationToken)) return MailEndpoints.NotConfigured;
            if (await limiter.HitAsync($"mail:{AccountRules.Normalize(email)}", 5, TimeSpan.FromHours(1), cancellationToken) is { } wait)
                return ApiError.TooManyRequests(context, wait);
            var lifetime = TimeSpan.FromHours(24);
            var token = await accounts.CreateLinkAsync("verification", email, user.Id(), user.Id(), true, lifetime, cancellationToken);
            return await mail.EnqueueAsync("verification", email, mail.Link("verify", token), request.Language, lifetime, cancellationToken)
                ? Results.Accepted() : MailEndpoints.NotConfigured;
        });

        account.MapGet("/sessions", (HttpContext context, ClaimsPrincipal user, SessionStore sessions, CancellationToken cancellationToken) =>
            sessions.ListAsync(user.Id(), context.Request.Cookies[SessionStore.CookieName]!, cancellationToken));
        account.MapDelete("/sessions/{sessionId:guid}", async (
            Guid sessionId, ClaimsPrincipal user, AuditLog audit, [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database, CancellationToken cancellationToken) =>
        {
            var ended = await database.ExecuteAsync(
                "DELETE FROM identity.sessions WHERE session_id = $1 AND user_id = $2", cancellationToken, sessionId, user.Id());
            if (ended > 0) await audit.WriteAsync(user.Id(), "sessions_ended", cancellationToken, user.Id());
            return Results.NoContent();
        });
        account.MapDelete("/sessions", async (
            HttpContext context, ClaimsPrincipal user, SessionStore sessions, AuditLog audit, CancellationToken cancellationToken) =>
        {
            await sessions.DeleteAllAsync(user.Id(), context.Request.Cookies[SessionStore.CookieName], cancellationToken);
            await audit.WriteAsync(user.Id(), "sessions_ended", cancellationToken, user.Id());
            return Results.NoContent();
        });
    }

    private static async Task<IResult> ChangePasswordAsync(
        ChangePasswordRequest request, HttpContext context, ClaimsPrincipal user, AccountStore accounts, PasswordHasher hasher, RateLimiter limiter,
        MailQueue mail, [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database, CancellationToken cancellationToken)
    {
        if (!AccountRules.IsPassword(request.Password)) return AccountRules.InvalidPassword;
        var key = $"password:{user.Id()}";
        if (await limiter.HitAsync(key, 5, TimeSpan.FromMinutes(15), cancellationToken) is { } wait) return ApiError.TooManyRequests(context, wait);
        var (hash, isTest) = (await database.QueryAsync("SELECT password_hash, is_test_account FROM identity.users WHERE user_id = $1",
            row => (row.Nullable<string>(0), row.GetBoolean(1)), cancellationToken, user.Id())).Single();
        if (isTest) return AccountRules.TestAccount;
        // Konto założone przez Google nie ma hasła. Pierwsze ustawia się po potwierdzeniu tożsamości.
        if (hash is null && !user.IsConfirmed()) return AccountRules.ConfirmRequired;
        if (hash is not null && (request.Current is not { Length: > 0 and <= PasswordHasher.MaxLength } current || !await hasher.VerifyAsync(current, hash, cancellationToken)))
            return new ApiError(422, "wrong_password", "Obecne hasło jest nieprawidłowe.");

        var changed = await accounts.ChangePasswordAsync(user.Id(), hash, await hasher.HashAsync(request.Password!, cancellationToken),
            context.Request.Cookies[SessionStore.CookieName]!, cancellationToken);
        if (!changed) return new ApiError(422, "wrong_password", "Obecne hasło jest nieprawidłowe.");
        await limiter.ResetAsync(key, cancellationToken);
        await mail.EnqueueAsync("password_changed", user.FindFirstValue(ClaimTypes.Email)!, null, request.Language, TimeSpan.FromDays(1), cancellationToken);
        return Results.NoContent();
    }
}
