using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Integrations;

namespace Filmodex.Api.Plugin;

public sealed record CreateCodeRequest(Guid? InstanceId);
/// <param name="Scan">Sposób pierwszego skanu TMDB, wybierany przy zatwierdzaniu nowego serwera.</param>
public sealed record SetStatusRequest(string? Status, ScanOptions? Scan = null);

public static class InstanceAdminEndpoints
{
    public static void MapInstanceAdmin(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/admin").RequireAuthorization(SessionAuthentication.MainAdmin);

        app.MapGet("/api/admin/instances", async (ClaimsPrincipal user, InstanceStore instances, CancellationToken cancellationToken) =>
            (await instances.ListAsync(cancellationToken)).Where(instance => user.Manages(instance.InstanceId)))
            .RequireAuthorization(SessionAuthentication.ManageInstances);

        admin.MapPost("/registration-codes", async Task<IResult> (
            CreateCodeRequest request, ClaimsPrincipal user, InstanceStore instances, AuditLog audit, CancellationToken cancellationToken) =>
        {
            if (await instances.CreateCodeAsync(request.InstanceId, user.Id(), cancellationToken) is not var (code, expiresAt))
                return new ApiError(404, "not_found", "Nie ma takiej instancji.");
            await audit.WriteAsync(user.Id(), "registration_code_created", cancellationToken, instance: request.InstanceId);
            return Results.Ok(new { code, expiresAt });
        });

        admin.MapPost("/instances/{instanceId:guid}/status", async Task<IResult> (
            Guid instanceId, SetStatusRequest request, ClaimsPrincipal user, InstanceStore instances, SourceControls sources, AuditLog audit, CancellationToken cancellationToken) =>
        {
            var scan = request.Scan ?? new ScanOptions("normal");
            if (await sources.Tmdb.InvalidAsync(scan, cancellationToken) is { } error) return error;
            // Serwer, który już coś przysłał, nie zaczyna pierwszego skanu.
            var isNew = request.Status == "active" && (await instances.ListAsync(cancellationToken)).Any(instance => instance.InstanceId == instanceId && instance.LastRunAt is null);
            if (!await instances.SetStatusAsync(instanceId, request.Status ?? "", cancellationToken))
                return new ApiError(409, "invalid_transition", "Nie można teraz ustawić tego stanu.");
            if (isNew)
            {
                await sources.Tmdb.PlanFirstAsync(instanceId, scan, cancellationToken);
                await sources.Tvdb.PlanFirstAsync(instanceId, scan, cancellationToken);
            }

            await audit.WriteAsync(user.Id(), "instance_status_changed", cancellationToken, instance: instanceId, details: new { status = request.Status });
            return Results.NoContent();
        });
    }
}
