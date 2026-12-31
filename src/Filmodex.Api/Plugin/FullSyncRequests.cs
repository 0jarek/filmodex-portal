using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Plugin;

/// <summary>
/// Prośba administratora o pełną listę od nowa. Plugin dostaje jej numer w /status, a wynik zapisuje worker po zwykłym complete
/// przebiegu rozpoczętego po prośbie. Pełny przebieg zawsze zapisuje wszystkie pozycje, więc portal nie musi niczego zmieniać wcześniej.
/// </summary>
public sealed class FullSyncRequests([FromKeyedServices(DbRole.Availability)] NpgsqlDataSource database, AuditLog audit)
{
    /// <param name="State">
    /// none, waiting (plugin jeszcze nie dostał prośby), asked (dostał), running, partial (lista przyszła niepełna, prośba czeka dalej), failed, done albo expired.
    /// </param>
    /// <param name="Blocked">Dlaczego nie można teraz poprosić: inactive, importing, waiting albo recent. Null: można.</param>
    /// <param name="NextAt">Kiedy będzie można poprosić ponownie, gdy Blocked to recent.</param>
    public sealed record Overview(string State, DateTime? RequestedAt, DateTime? FinishedAt, int Received, int Removed, bool RemovalSkipped, string? Blocked, DateTime? NextAt);

    public static void Map(IEndpointRouteBuilder app) =>
        app.MapGroup("/api/admin/instances/{instanceId:guid}/full-sync").RequireOwnInstance().MapPost("", async (
            Guid instanceId, ClaimsPrincipal user, FullSyncRequests requests, CancellationToken cancellationToken) =>
            await requests.RequestAsync(instanceId, user.Id(), cancellationToken));

    public async Task<Overview> ReadAsync(Guid instanceId, CancellationToken cancellationToken) => (await database.QueryAsync(
        """
        SELECT q.requested_at, q.finished_at, coalesce(q.received, 0), coalesce(q.removed, 0), coalesce(q.removal_skipped, false), i.is_active, i.is_initialized,
            CASE WHEN q.instance_id IS NULL THEN 'none' WHEN q.finished_at IS NOT NULL THEN 'done'
                WHEN r.status IN ('open', 'closing') AND r.created_at > now() - interval '24 hours' THEN 'running'
                WHEN q.requested_at <= now() - interval '7 days' THEN 'expired'
                WHEN r.status = 'completed' THEN 'partial' WHEN r.status = 'failed' THEN 'failed'
                WHEN q.taken_at IS NULL THEN 'waiting' ELSE 'asked' END,
            q.requested_at + interval '1 hour', q.requested_at > now() - interval '1 hour'
        FROM availability.instances i LEFT JOIN availability.full_sync_requests q USING (instance_id)
        LEFT JOIN LATERAL (
            SELECT status, created_at FROM availability.sync_runs WHERE instance_id = q.instance_id AND created_at >= q.requested_at ORDER BY created_at DESC LIMIT 1) r ON true
        WHERE i.instance_id = $1
        """, row =>
        {
            var (state, isRecent) = (row.GetString(7), row.Nullable<bool?>(9) == true);
            var blocked = !row.GetBoolean(5) ? "inactive" : !row.GetBoolean(6) ? "importing" : state is not ("none" or "done" or "expired") ? "waiting" : isRecent ? "recent" : null;
            return new Overview(state, row.Nullable<DateTime?>(0), row.Nullable<DateTime?>(1), row.GetInt32(2), row.GetInt32(3), row.GetBoolean(4), blocked,
                blocked == "recent" ? row.Nullable<DateTime?>(8) : null);
        }, cancellationToken, instanceId)).FirstOrDefault() ?? new Overview("none", null, null, 0, 0, false, "inactive", null);

    /// <summary>Numer czekającej prośby. Znika po wykonaniu, a niewykonana po 7 dniach.</summary>
    public async Task<Guid?> TakeAsync(Guid instanceId, CancellationToken cancellationToken) => (await database.QueryAsync(
        """
        UPDATE availability.full_sync_requests SET taken_at = coalesce(taken_at, now())
        WHERE instance_id = $1 AND finished_at IS NULL AND requested_at > now() - interval '7 days' RETURNING request_id
        """, row => (Guid?)row.GetGuid(0), cancellationToken, instanceId)).FirstOrDefault();

    private async Task<IResult> RequestAsync(Guid instanceId, Guid user, CancellationToken cancellationToken)
    {
        // Warunki są w samym zapisie, więc dwie osoby naraz nie zlecą dwóch przebiegów.
        var added = await database.ExecuteAsync(
            """
            INSERT INTO availability.full_sync_requests AS q (instance_id, request_id, requested_by)
            SELECT instance_id, gen_random_uuid(), $2 FROM availability.instances WHERE instance_id = $1 AND is_active AND is_initialized
            ON CONFLICT (instance_id) DO UPDATE SET request_id = excluded.request_id, requested_by = excluded.requested_by, requested_at = now(),
                taken_at = NULL, finished_at = NULL, received = NULL, removed = NULL, removal_skipped = false
            WHERE q.requested_at <= now() - CASE WHEN q.finished_at IS NULL THEN interval '7 days' ELSE interval '1 hour' END
            """, cancellationToken, instanceId, user);
        var now = await ReadAsync(instanceId, cancellationToken);
        if (added == 0)
        {
            return now.Blocked is "inactive" or "importing"
                ? new ApiError(409, "server_not_ready", "Serwer nie jest aktywny albo trwa jego pierwszy import.")
                : new ApiError(409, "full_sync_recent", "Prośba już czeka albo ostatnia była mniej niż godzinę temu.");
        }

        await audit.WriteAsync(user, "full_sync_requested", cancellationToken, instance: instanceId);
        return Results.Ok(now);
    }
}
