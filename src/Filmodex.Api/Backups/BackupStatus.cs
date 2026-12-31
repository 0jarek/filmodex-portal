using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Backups;

public sealed record BackupState(
    bool Enabled, BackupSchedule Schedule, BackupRotation Rotation, string? KeysSaved,
    string FolderStatus, long? FreeBytes, long? TotalBytes, bool SameDisk, bool IsOnline, bool IsAccepting, string? LastError)
{
    /// <summary>Najważniejsza przeszkoda w robieniu kopii albo null. Kod, który panel zamienia na zdanie.</summary>
    public string? Problem => !IsOnline ? "offline" : IsAccepting ? null : FolderStatus != "ok" ? "folder_" + FolderStatus : LastError;
}

public sealed record BackupRun(Guid RunId, string Kind, string Status, string? Error, string? Name, long? Bytes, DateTime CreatedAt, DateTime? FinishedAt, DateTime? RemovedAt, int? Pictures, int? PicturesMissing);

/// <summary>Ustawienia i wyniki kopii. Same kopie robi osobny kontener, bo API nie ma dostępu do folderu.</summary>
public sealed class BackupStatus([FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database)
{
    public async Task<BackupState> ReadAsync(CancellationToken cancellationToken) =>
        (await database.QueryAsync(
            """
            SELECT s.enabled, s.weekday, s.hour, s.minute, s.time_zone, s.keep_daily, s.keep_weekly, s.keep_monthly, s.keys_saved,
                f.status, f.free_bytes, f.total_bytes, f.same_disk,
                -- W trakcie długiej kopii proces nie ogląda folderu.
                coalesce(f.checked_at > now() - interval '15 minutes', false) OR EXISTS (SELECT FROM backup.runs WHERE status = 'running' AND created_at > now() - interval '12 hours'),
                s.folder_accept,
                (SELECT CASE WHEN r.status = 'failed' THEN r.error WHEN r.pictures_missing > 0 THEN 'pictures_missing' END FROM backup.runs r WHERE finished_at IS NOT NULL ORDER BY created_at DESC LIMIT 1)
            FROM backup.settings s, backup.folder f
            """,
            row => new BackupState(row.GetBoolean(0), new BackupSchedule(row.Nullable<int?>(1), row.GetInt32(2), row.GetInt32(3), row.GetString(4)),
                new BackupRotation(row.GetInt32(5), row.GetInt32(6), row.GetInt32(7)), row.Nullable<string>(8),
                row.GetString(9), row.Nullable<long?>(10), row.Nullable<long?>(11), row.GetBoolean(12), row.GetBoolean(13), row.GetBoolean(14), row.Nullable<string>(15)),
            cancellationToken)).Single();

    public Task<List<BackupRun>> RunsAsync(CancellationToken cancellationToken) => database.QueryAsync(
        """
        SELECT run_id, kind, status, error, name, bytes, created_at, finished_at, removed_at, pictures, pictures_missing FROM backup.runs
        ORDER BY status IN ('queued', 'running') DESC, removed_at IS NULL DESC, created_at DESC LIMIT 200
        """,
        row => new BackupRun(row.GetGuid(0), row.GetString(1), row.GetString(2), row.Nullable<string>(3), row.Nullable<string>(4), row.Nullable<long?>(5),
            row.GetDateTime(6), row.Nullable<DateTime?>(7), row.Nullable<DateTime?>(8), row.Nullable<int?>(9), row.Nullable<int?>(10)), cancellationToken);

    public Task SaveAsync(bool enabled, BackupSchedule schedule, BackupRotation rotation, CancellationToken cancellationToken) => database.ExecuteAsync(
        """
        UPDATE backup.settings SET
            -- Zmiana samej rotacji nie może przesunąć zaległej kopii.
            changed_at = CASE WHEN (enabled, weekday, hour, minute, time_zone) IS DISTINCT FROM ($1::boolean, $2::integer, $3::integer, $4::integer, $5::text) THEN now() ELSE changed_at END,
            enabled = $1, weekday = $2, hour = $3, minute = $4, time_zone = $5, keep_daily = $6, keep_weekly = $7, keep_monthly = $8
        """, cancellationToken, enabled, schedule.Weekday, schedule.Hour, schedule.Minute, schedule.TimeZone, rotation.Daily, rotation.Weekly, rotation.Monthly);

    /// <summary>Zwraca false, gdy kopia już trwa albo czeka.</summary>
    public async Task<bool> RequestAsync(CancellationToken cancellationToken) =>
        await database.ExecuteAsync("INSERT INTO backup.runs (kind, status) VALUES ('manual', 'queued') ON CONFLICT DO NOTHING", cancellationToken) == 1;

    public Task AcceptFolderAsync(CancellationToken cancellationToken) => database.ExecuteAsync("UPDATE backup.settings SET folder_accept = true", cancellationToken);

    public Task SaveKeysAsync(string fingerprint, CancellationToken cancellationToken) => database.ExecuteAsync("UPDATE backup.settings SET keys_saved = $1", cancellationToken, fingerprint);

    /// <summary>
    /// Czy trzeba teraz powiadomić administratorów. Tylko jedna replika dostanie true: raz na każdą serię niepowodzeń, a potem co tydzień.
    /// </summary>
    public async Task<bool> TakeNoticeAsync(CancellationToken cancellationToken) => await database.ExecuteAsync(
        """
        UPDATE backup.settings s SET notified_at = now()
        WHERE enabled
            AND ((SELECT status = 'failed' FROM backup.runs WHERE finished_at IS NOT NULL ORDER BY created_at DESC LIMIT 1)
                OR greatest((SELECT checked_at FROM backup.folder), changed_at, (SELECT max(finished_at) FROM backup.runs)) < now() - interval '1 day')
            AND (notified_at IS NULL OR notified_at < now() - interval '7 days'
                OR notified_at < (SELECT max(finished_at) FROM backup.runs WHERE status = 'done'))
        """, cancellationToken) == 1;
}
