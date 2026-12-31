using System.Security.Claims;
using System.Text.Json.Nodes;
using Filmodex.Api.Http;
using Filmodex.Api.Mail;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Accounts;

public sealed record InvitationRequest(string? Email, bool Send, string? Language);
public sealed record RolesRequest(bool IsMainAdmin, bool IsModerator, Guid[]? Instances);
public sealed record ResetLinkRequest(bool Send, string? Language);
public sealed record RegistrationRequest(bool Enabled);

/// <summary>Konta, zaproszenia, role i audyt. Tylko główny administrator, bo widać tu adresy e-mail.</summary>
public static class UserAdminEndpoints
{
    private const int PageSize = 100;

    public static void MapUserAdmin(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/admin").RequireAuthorization(SessionAuthentication.MainAdmin);
        admin.MapGet("/users", ListAsync);
        admin.MapPut("/users/{userId:guid}/roles", async Task<IResult> (
            Guid userId, RolesRequest request, ClaimsPrincipal user, AccountStore accounts,
            [FromKeyedServices(DbRole.Availability)] NpgsqlDataSource availability, CancellationToken cancellationToken) =>
        {
            var instances = (request.Instances ?? []).Distinct().ToArray();
            var known = await availability.QueryAsync(
                "SELECT 1 FROM availability.instances WHERE instance_id = ANY ($1)", row => true, cancellationToken, instances);
            if (known.Count != instances.Length) return NotFound;
            return Result(await accounts.SetRolesAsync(user.Id(), userId, request.IsMainAdmin, request.IsModerator, instances, cancellationToken));
        });
        admin.MapPost("/users/{userId:guid}/block", async (Guid userId, ClaimsPrincipal user, AccountStore accounts, CancellationToken cancellationToken) =>
            Result(await accounts.SetBlockedAsync(user.Id(), userId, true, cancellationToken)));
        admin.MapPost("/users/{userId:guid}/unblock", async (Guid userId, ClaimsPrincipal user, AccountStore accounts, CancellationToken cancellationToken) =>
            Result(await accounts.SetBlockedAsync(user.Id(), userId, false, cancellationToken)));
        admin.MapPost("/users/{userId:guid}/sign-out", async (
            Guid userId, ClaimsPrincipal user, SessionStore sessions, AuditLog audit, CancellationToken cancellationToken) =>
        {
            await sessions.DeleteAllAsync(userId, null, cancellationToken);
            await audit.WriteAsync(user.Id(), "sessions_ended", cancellationToken, userId);
            return Results.NoContent();
        });
        admin.MapPost("/users/{userId:guid}/reset-link", ResetLinkAsync);

        admin.MapGet("/invitations", async ([FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database, CancellationToken cancellationToken) =>
            await database.QueryAsync(
                """
                SELECT link_id, email, mailed, created_at, expires_at FROM identity.links l
                WHERE kind = 'invitation' AND created_by IS NOT NULL AND used_at IS NULL AND expires_at > now()
                    AND NOT EXISTS (SELECT FROM identity.users WHERE email_normalized = lower(l.email)) ORDER BY created_at DESC
                """,
                row => new
                {
                    invitationId = row.GetGuid(0), email = row.GetString(1), sent = row.GetBoolean(2), createdAt = row.GetDateTime(3), expiresAt = row.GetDateTime(4),
                }, cancellationToken));
        admin.MapPost("/invitations", InviteAsync);
        admin.MapDelete("/invitations/{invitationId:guid}", async (
            Guid invitationId, ClaimsPrincipal user, AuditLog audit, [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database,
            CancellationToken cancellationToken) =>
        {
            var emails = await database.QueryAsync(
                "DELETE FROM identity.links WHERE link_id = $1 AND kind = 'invitation' AND used_at IS NULL RETURNING email",
                row => row.GetString(0), cancellationToken, invitationId);
            if (emails.Count > 0) await audit.WriteAsync(user.Id(), "invitation_revoked", cancellationToken, details: new { email = emails[0] });
            return Results.NoContent();
        });

        admin.MapGet("/registration", async (AccountStore accounts, CancellationToken cancellationToken) =>
            new { enabled = await accounts.PublicRegistrationAsync(cancellationToken) });
        admin.MapPut("/registration", async Task<IResult> (
            RegistrationRequest request, ClaimsPrincipal user, AccountStore accounts, MailQueue mail, AuditLog audit, CancellationToken cancellationToken) =>
        {
            if (request.Enabled && !await mail.IsConfiguredAsync(cancellationToken)) return MailEndpoints.NotConfigured;
            await accounts.SetPublicRegistrationAsync(request.Enabled, cancellationToken);
            await audit.WriteAsync(user.Id(), "registration_changed", cancellationToken, details: new { enabled = request.Enabled });
            return Results.NoContent();
        });
        admin.MapGet("/audit", AuditAsync);
    }

    private static ApiError NotFound => new(404, "not_found", "Nie ma takiego konta lub serwera.");

    private static IResult Result(string? error) => error switch
    {
        null => Results.NoContent(),
        "not_found" => NotFound,
        "last_admin" => new ApiError(409, error, "To ostatni główny administrator."),
        _ => new ApiError(409, error, "Konta testowego nie można tu zmienić."),
    };

    private static async Task<IResult> ListAsync(
        [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database, CancellationToken cancellationToken) =>
        Results.Ok(await database.QueryAsync(
            """
            SELECT user_id, email, display_name, email_verified_at IS NOT NULL, is_main_admin, is_moderator, blocked_at IS NOT NULL, is_test_account, created_at,
                (SELECT max(last_seen_at) FROM identity.sessions s WHERE s.user_id = u.user_id),
                ARRAY(SELECT instance_id FROM identity.instance_admins a WHERE a.user_id = u.user_id), identity.has_mfa(user_id)
            FROM identity.users u ORDER BY lower(display_name), email_normalized
            """,
            row => new
            {
                userId = row.GetGuid(0), email = row.GetString(1), displayName = row.GetString(2), verified = row.GetBoolean(3),
                isMainAdmin = row.GetBoolean(4), isModerator = row.GetBoolean(5), blocked = row.GetBoolean(6), isTestAccount = row.GetBoolean(7),
                createdAt = row.GetDateTime(8), lastSeenAt = row.Nullable<DateTime?>(9), instances = row.GetFieldValue<Guid[]>(10), mfa = row.GetBoolean(11),
            }, cancellationToken));

    private static async Task<IResult> InviteAsync(
        InvitationRequest request, ClaimsPrincipal user, AccountStore accounts, MailQueue mail, AuditLog audit,
        [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database, CancellationToken cancellationToken)
    {
        if (AccountRules.Email(request.Email) is not { } email) return AccountRules.InvalidEmail;
        var exists = await database.QueryAsync(
            "SELECT 1 FROM identity.users WHERE email_normalized = $1", row => true, cancellationToken, AccountRules.Normalize(email));
        if (exists.Count > 0) return new ApiError(409, "account_exists", "Konto z tym adresem już istnieje.");
        if (request.Send && !await mail.IsConfiguredAsync(cancellationToken)) return MailEndpoints.NotConfigured;

        var lifetime = TimeSpan.FromDays(7);
        var token = await accounts.CreateLinkAsync("invitation", email, null, user.Id(), request.Send, lifetime, cancellationToken);
        await audit.WriteAsync(user.Id(), "invitation_created", cancellationToken, details: new { email });
        return await DeliverAsync("invitation", "join", email, token, request.Send, request.Language, lifetime, mail, cancellationToken);
    }

    private static async Task<IResult> ResetLinkAsync(
        Guid userId, ResetLinkRequest request, ClaimsPrincipal user, AccountStore accounts, MailQueue mail, AuditLog audit,
        [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database, CancellationToken cancellationToken)
    {
        var target = (await database.QueryAsync(
            "SELECT email, is_test_account FROM identity.users WHERE user_id = $1 AND blocked_at IS NULL",
            row => (Email: row.GetString(0), IsTest: row.GetBoolean(1)), cancellationToken, userId)).FirstOrDefault();
        if (target.Email is null) return NotFound;
        if (target.IsTest) return Result("test_account");
        if (request.Send && !await mail.IsConfiguredAsync(cancellationToken)) return MailEndpoints.NotConfigured;

        var lifetime = TimeSpan.FromHours(24);
        var token = await accounts.CreateLinkAsync("reset", target.Email, userId, user.Id(), request.Send, lifetime, cancellationToken);
        await audit.WriteAsync(user.Id(), "reset_link_created", cancellationToken, userId);
        return await DeliverAsync("reset", "reset", target.Email, token, request.Send, request.Language, lifetime, mail, cancellationToken);
    }

    /// <summary>Wysyła link albo oddaje go administratorowi do skopiowania. Nigdy jedno i drugie, bo wysłany link potwierdza adres.</summary>
    private static async Task<IResult> DeliverAsync(
        string kind, string page, string email, string token, bool send, string? language, TimeSpan lifetime, MailQueue mail,
        CancellationToken cancellationToken)
    {
        var link = mail.Link(page, token);
        if (!send) return Results.Ok(new { link, expiresAt = DateTime.UtcNow + lifetime });
        return await mail.EnqueueAsync(kind, email, link, language, lifetime, cancellationToken)
            ? Results.Ok(new { link = (string?)null, expiresAt = DateTime.UtcNow + lifetime })
            : MailEndpoints.NotConfigured;
    }

    private static async Task<IResult> AuditAsync(
        [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database, [FromKeyedServices(DbRole.Availability)] NpgsqlDataSource availability,
        CancellationToken cancellationToken, int page = 1)
    {
        page = Math.Clamp(page, 1, 100_000);
        var instances = (await availability.QueryAsync("SELECT instance_id, name FROM availability.instances",
            row => (row.GetGuid(0), row.GetString(1)), cancellationToken)).ToDictionary();
        var entries = await database.QueryAsync(
            """
            SELECT a.position, a.created_at, a.action, actor.display_name, subject.display_name, a.instance_id, a.details::text, actor.user_id
            FROM identity.audit a LEFT JOIN identity.users actor ON actor.user_id = a.actor_id LEFT JOIN identity.users subject ON subject.user_id = a.subject_id
            ORDER BY a.position DESC LIMIT $1 OFFSET $2
            """,
            row => new
            {
                id = row.GetInt64(0), at = row.GetDateTime(1), action = row.GetString(2), actor = row.Nullable<string>(3), subject = row.Nullable<string>(4), actorId = row.Nullable<Guid?>(7),
                instance = row.Nullable<Guid?>(5) is { } id ? instances.GetValueOrDefault(id) : null,
                details = row.Nullable<string>(6) is { } details ? JsonNode.Parse(details) : null,
            }, cancellationToken, PageSize + 1, (page - 1) * PageSize);
        return Results.Ok(new { page, hasMore = entries.Count > PageSize, entries = entries.Take(PageSize) });
    }
}
