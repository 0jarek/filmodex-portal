using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Data;
using Filmodex.Pictures;
using Npgsql;

namespace Filmodex.Api.Backups;

public sealed record BackupRequest(bool Enabled, int? Weekday, int Hour, int Minute, string? TimeZone, int Daily, int Weekly, int Monthly);

/// <summary>Panel kopii. Celowo nie ma tu ścieżki folderu, pobierania ani odtwarzania.</summary>
public static class BackupEndpoints
{
    public static void MapBackups(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin/backups").RequireAuthorization(SessionAuthentication.MainAdmin);
        group.MapGet("", async (BackupStatus status, PictureLibrary pictures, [FromKeyedServices(DbRole.SecretsApi)] NpgsqlDataSource secrets, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            var state = await status.ReadAsync(cancellationToken);
            var fingerprint = await KeyMarks.FingerprintAsync(secrets, cancellationToken);
            var (count, bytes, waiting) = (await catalog.QueryAsync(
                "SELECT count(stored_at)::integer, coalesce(sum(bytes) FILTER (WHERE stored_at IS NOT NULL), 0)::bigint, (count(*) FILTER (WHERE stored_at IS NULL AND unused_since IS NULL))::integer FROM catalog.pictures",
                row => (row.GetInt32(0), row.GetInt64(1), row.GetInt32(2)), cancellationToken)).Single();
            return new
            {
                // Bez adresu i ścieżki, tak samo jak przy folderze kopii.
                pictures = new { pictures.Store.Kind, pictures.Problem, count, bytes, waiting = pictures.IsMoving ? waiting : 0 },
                settings = new
                {
                    state.Enabled, state.Schedule.Weekday, state.Schedule.Hour, state.Schedule.Minute, state.Schedule.TimeZone,
                    state.Rotation.Daily, state.Rotation.Weekly, state.Rotation.Monthly,
                },
                folder = new { status = state.FolderStatus, state.FreeBytes, state.TotalBytes, state.SameDisk, accepting = state.IsAccepting },
                problem = state.Problem,
                nextAt = state.Enabled ? state.Schedule.Next(clock.GetUtcNow()).ToUniversalTime() : (DateTimeOffset?)null,
                keysSaved = fingerprint is not null && fingerprint == state.KeysSaved,
                runs = await status.RunsAsync(cancellationToken),
            };
        });
        // Wyłączone kopie to decyzja administratora, więc ostrzegamy na każdym ekranie tylko przy włączonych.
        group.MapGet("/alert", async (BackupStatus status, PictureLibrary pictures, CancellationToken cancellationToken) =>
            new { alert = await status.ReadAsync(cancellationToken) is { Enabled: true } state ? state.Problem : null, pictures = pictures.Problem });
        group.MapPost("/preview", async Task<IResult> (BackupRequest request, BackupStatus status, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, TimeProvider clock, CancellationToken cancellationToken) =>
        {
            if (Read(request) is not var (schedule, rotation)) return Invalid;
            var copies = (await status.RunsAsync(cancellationToken)).Where(run => run is { Status: "done", RemovedAt: null }).ToList();
            var now = clock.GetUtcNow();
            var kept = rotation.Preview(schedule, now);
            // Dokładnie to usunie rotacja po następnej kopii.
            var dates = copies.Select(run => new DateTimeOffset(run.CreatedAt, TimeSpan.Zero)).ToList();
            var next = rotation.Keep([.. dates, schedule.Next(now)], schedule);
            var size = copies.MaxBy(run => run.CreatedAt)?.Bytes;
            // Obrazki leżą w folderze kopii raz, a nie w każdej kopii.
            var pictures = (await catalog.QueryAsync("SELECT coalesce(sum(bytes), 0)::bigint FROM catalog.pictures WHERE stored_at IS NOT NULL", row => row.GetInt64(0), cancellationToken)).Single();
            return Results.Ok(new { count = kept.Count, oldest = kept[^1].ToUniversalTime(), bytes = size * kept.Count + pictures, toRemove = dates.Count(date => !next.Contains(date)) });
        });
        group.MapPut("", async Task<IResult> (BackupRequest request, ClaimsPrincipal user, BackupStatus status, AuditLog audit, CancellationToken cancellationToken) =>
        {
            if (Read(request) is not var (schedule, rotation)) return Invalid;
            await status.SaveAsync(request.Enabled, schedule, rotation, cancellationToken);
            await audit.WriteAsync(user.Id(), "backup_settings_changed", cancellationToken, details: new { backups = request.Enabled });
            return Results.NoContent();
        });
        group.MapPost("/run", async Task<IResult> (ClaimsPrincipal user, BackupStatus status, AuditLog audit, CancellationToken cancellationToken) =>
        {
            if (!await status.RequestAsync(cancellationToken)) return new ApiError(409, "backup_running", "Kopia już trwa.");
            await audit.WriteAsync(user.Id(), "backup_requested", cancellationToken);
            return Results.Accepted();
        });
        group.MapPost("/folder", async (ClaimsPrincipal user, BackupStatus status, AuditLog audit, CancellationToken cancellationToken) =>
        {
            await status.AcceptFolderAsync(cancellationToken);
            await audit.WriteAsync(user.Id(), "backup_folder_accepted", cancellationToken);
            return Results.Accepted();
        });
        group.MapPost("/keys", async Task<IResult> (
            ClaimsPrincipal user, BackupStatus status, AuditLog audit, [FromKeyedServices(DbRole.SecretsApi)] NpgsqlDataSource secrets, CancellationToken cancellationToken) =>
        {
            if (await KeyMarks.FingerprintAsync(secrets, cancellationToken) is not { } fingerprint) return new ApiError(409, "worker_not_ready", "Worker jeszcze nie podał klucza.");
            await status.SaveKeysAsync(fingerprint, cancellationToken);
            await audit.WriteAsync(user.Id(), "backup_keys_saved", cancellationToken);
            return Results.NoContent();
        });
    }

    private static (BackupSchedule, BackupRotation)? Read(BackupRequest request) =>
        request is { Weekday: null or (>= 1 and <= 7), Hour: >= 0 and <= 23, Minute: >= 0 and <= 59, Daily: >= 1 and <= 60, Weekly: >= 0 and <= 60, Monthly: >= 0 and <= 60 }
        && request.TimeZone is { Length: <= 64 } zone && TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _)
            ? (new BackupSchedule(request.Weekday, request.Hour, request.Minute, zone), new BackupRotation(request.Daily, request.Weekly, request.Monthly))
            : null;

    private static ApiError Invalid => new(422, "invalid_data", "Brak pola albo ma złą wartość.");
}
