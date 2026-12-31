using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Movies;

public sealed record AssignRequest(string? Email);

/// <summary>
/// Przypisywanie użytkowników do serwerów. Główny administrator wybiera z listy kont. Administrator instancji
/// widzi tylko nazwy osób przypisanych do swojego serwera, a nową dodaje po dokładnym adresie.
/// </summary>
public static class AssignmentEndpoints
{
    public static void MapAssignments(this IEndpointRouteBuilder app)
    {
        var users = app.MapGroup("/api/admin/instances/{instanceId:guid}/users").RequireOwnInstance();

        users.MapGet("", async (
            Guid instanceId, ClaimsPrincipal admin, [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource identity,
            [FromKeyedServices(DbRole.Availability)] NpgsqlDataSource availability, CancellationToken cancellationToken) =>
        {
            var assigned = await availability.QueryAsync(
                "SELECT user_id FROM availability.user_assignments WHERE instance_id = $1", row => row.GetGuid(0), cancellationToken, instanceId);
            var all = admin.IsMainAdmin();
            return await identity.QueryAsync(
                """
                SELECT user_id, display_name, email, user_id = ANY ($1) FROM identity.users
                WHERE blocked_at IS NULL AND ($2 OR user_id = ANY ($1)) ORDER BY lower(display_name), email_normalized
                """,
                row => new
                {
                    userId = row.GetGuid(0), displayName = row.GetString(1), email = all ? row.GetString(2) : null, assigned = row.GetBoolean(3),
                }, cancellationToken, assigned.ToArray(), all);
        });

        users.MapPut("/{userId:guid}", async Task<IResult> (
            Guid instanceId, Guid userId, ClaimsPrincipal admin, AuditLog audit, [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource identity,
            [FromKeyedServices(DbRole.Availability)] NpgsqlDataSource availability, CancellationToken cancellationToken) =>
        {
            var exists = await identity.QueryAsync(
                "SELECT 1 FROM identity.users WHERE user_id = $1 AND blocked_at IS NULL", row => true, cancellationToken, userId);
            return exists.Count > 0 && await AssignAsync(instanceId, userId, admin, availability, audit, cancellationToken)
                ? Results.NoContent() : NotFound;
        }).RequireAuthorization(SessionAuthentication.MainAdmin);

        users.MapPost("", async Task<IResult> (
            Guid instanceId, AssignRequest request, HttpContext context, ClaimsPrincipal admin, AuditLog audit, RateLimiter limiter,
            [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource identity,
            [FromKeyedServices(DbRole.Availability)] NpgsqlDataSource availability, CancellationToken cancellationToken) =>
        {
            // Odpowiedź zdradza, czy adres ma konto, więc zgadywanie musi być powolne.
            if (await limiter.HitAsync($"assign:{admin.Id()}", 20, TimeSpan.FromHours(1), cancellationToken) is { } wait)
                return ApiError.TooManyRequests(context, wait);
            var found = await identity.QueryAsync(
                "SELECT user_id FROM identity.users WHERE email_normalized = $1 AND blocked_at IS NULL",
                row => row.GetGuid(0), cancellationToken, AccountRules.Normalize(request.Email ?? ""));
            return found.Count > 0 && await AssignAsync(instanceId, found[0], admin, availability, audit, cancellationToken)
                ? Results.NoContent() : new ApiError(404, "no_such_account", "Nie ma konta z tym adresem.");
        });

        users.MapDelete("/{userId:guid}", async (
            Guid instanceId, Guid userId, ClaimsPrincipal admin, AuditLog audit,
            [FromKeyedServices(DbRole.Availability)] NpgsqlDataSource availability, CancellationToken cancellationToken) =>
        {
            var removed = await availability.ExecuteAsync(
                "DELETE FROM availability.user_assignments WHERE user_id = $1 AND instance_id = $2",
                cancellationToken, userId, instanceId);
            if (removed > 0) await audit.WriteAsync(admin.Id(), "assignment_removed", cancellationToken, userId, instanceId);
            return Results.NoContent();
        });
    }

    private static ApiError NotFound => new(404, "not_found", "Nie ma takiego użytkownika lub serwera.");

    private static async Task<bool> AssignAsync(
        Guid instanceId, Guid userId, ClaimsPrincipal admin, NpgsqlDataSource availability, AuditLog audit, CancellationToken cancellationToken)
    {
        var known = await availability.QueryAsync(
            "SELECT 1 FROM availability.instances WHERE instance_id = $1", row => true, cancellationToken, instanceId);
        if (known.Count == 0) return false;
        var added = await availability.ExecuteAsync(
            "INSERT INTO availability.user_assignments (user_id, instance_id, granted_by) VALUES ($1, $2, $3) ON CONFLICT DO NOTHING",
            cancellationToken, userId, instanceId, admin.Id());
        if (added > 0) await audit.WriteAsync(admin.Id(), "assignment_added", cancellationToken, userId, instanceId);
        return true;
    }
}
