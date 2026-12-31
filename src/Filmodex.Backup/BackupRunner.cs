using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Backup;

public sealed record BackupSettings(
    Guid InstallId, bool Enabled, BackupSchedule Schedule, BackupRotation Rotation, DateTimeOffset ChangedAt, Guid? FolderId, bool FolderAccept);

/// <summary>Pilnuje folderu, robi kopie o czasie albo na prośbę i usuwa stare.</summary>
public sealed class BackupRunner(
    [FromKeyedServices(DbRole.Backup)] NpgsqlDataSource database, BackupFolder folder, DumpTools tools, TimeProvider clock, ILogger<BackupRunner> logger)
{
    private static readonly TimeSpan RetryAfter = TimeSpan.FromHours(1);

    public async Task<BackupSettings> SettingsAsync(CancellationToken cancellationToken) =>
        (await database.QueryAsync(
            """
            SELECT install_id, enabled, weekday, hour, minute, time_zone, keep_daily, keep_weekly, keep_monthly, changed_at, folder_id, folder_accept FROM backup.settings
            """,
            row => new BackupSettings(row.GetGuid(0), row.GetBoolean(1),
                new BackupSchedule(row.Nullable<int?>(2), row.GetInt32(3), row.GetInt32(4), row.GetString(5)),
                new BackupRotation(row.GetInt32(6), row.GetInt32(7), row.GetInt32(8)),
                row.GetFieldValue<DateTimeOffset>(9), row.Nullable<Guid?>(10), row.GetBoolean(11)), cancellationToken)).Single();

    /// <summary>Po starcie: praca przerwana wyłączeniem nie może wyglądać na trwającą.</summary>
    public async Task CloseInterruptedAsync(CancellationToken cancellationToken) => await database.ExecuteAsync(
        "UPDATE backup.runs SET status = 'failed', error = 'interrupted', finished_at = now() WHERE status = 'running'", cancellationToken);

    /// <summary>Zapisuje, co widać w folderze. Zwraca jego stan.</summary>
    public async Task<string> CheckFolderAsync(CancellationToken cancellationToken)
    {
        var settings = await SettingsAsync(cancellationToken);
        var (status, folderId) = folder.Check(settings.FolderId, settings.FolderAccept);
        if (settings.FolderAccept)
            await database.ExecuteAsync("UPDATE backup.settings SET folder_accept = false, folder_id = $1", cancellationToken, folderId);
        // Pusty punkt montowania ma wolne miejsce innego dysku, więc wtedy go nie podajemy.
        var space = status is "ok" or "unconfirmed" ? folder.Space() : null;
        var mine = File.Exists("/proc/self/mountinfo") ? Disks.DeviceOf(folder.Root, await File.ReadAllTextAsync("/proc/self/mountinfo", cancellationToken)) : null;
        var theirs = (await database.QueryAsync("SELECT current_setting('filmodex.disk', true)", row => row.Nullable<string>(0), cancellationToken)).Single();
        await database.ExecuteAsync("UPDATE backup.folder SET checked_at = now(), status = $1, free_bytes = $2, total_bytes = $3, same_disk = $4",
            cancellationToken, status, space?.Free, space?.Total, space is not null && Disks.Same(mine, theirs));
        if (status == "ok") await SyncListAsync(settings.InstallId, cancellationToken);
        return status;
    }

    /// <summary>Robi kopię, jeśli ktoś o nią poprosił albo minął termin. Zwraca true, gdy próbował.</summary>
    public async Task<bool> RunDueAsync(CancellationToken cancellationToken)
    {
        var settings = await SettingsAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var runId = (await database.QueryAsync("UPDATE backup.runs SET status = 'running' WHERE status = 'queued' RETURNING run_id",
            row => (Guid?)row.GetGuid(0), cancellationToken)).FirstOrDefault();
        if (runId is null)
        {
            var slot = settings.Schedule.Last(now).ToUniversalTime();
            if (!settings.Enabled || slot < settings.ChangedAt) return false;
            // Wpis z przyszłości (zegar był źle ustawiony) nic nie mówi o tym terminie, a usunięta kopia już nie chroni danych.
            var since = await database.QueryAsync("SELECT status, created_at FROM backup.runs WHERE created_at BETWEEN $1 AND $2 AND finished_at IS NOT NULL AND removed_at IS NULL",
                row => (Status: row.GetString(0), At: row.GetFieldValue<DateTimeOffset>(1)), cancellationToken, slot, now);
            if (since.Any(run => run.Status == "done" || run.At > now - RetryAfter)) return false;
            // Kolejna próba zastępuje poprzednią, żeby odłączony dysk nie zapełnił listy.
            await database.ExecuteAsync("DELETE FROM backup.runs WHERE kind = 'schedule' AND status = 'failed' AND created_at >= $1", cancellationToken, slot);
            runId = (await database.QueryAsync("INSERT INTO backup.runs (kind, status, created_at) VALUES ('schedule', 'running', $1) ON CONFLICT DO NOTHING RETURNING run_id",
                row => (Guid?)row.GetGuid(0), cancellationToken, now)).FirstOrDefault();
            if (runId is null) return false;
        }

        await RunAsync(runId.Value, settings, now, cancellationToken);
        return true;
    }

    private async Task RunAsync(Guid runId, BackupSettings settings, DateTimeOffset now, CancellationToken cancellationToken)
    {
        string? error;
        Copy? copy = null;
        try
        {
            copy = await MakeAsync(settings, now, cancellationToken);
            error = null;
            logger.LogInformation("Kopia gotowa: {Name}, {Bytes} bajtów", copy.Name, copy.Bytes);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            error = exception is BackupException known ? known.Code : exception is IOException or UnauthorizedAccessException ? "folder_failed" : "dump_failed";
            // Brak miejsca wychodzi raz jako błąd zapisu, a raz jako błąd pg_dump.
            if (error is "folder_failed" or "dump_failed" && folder.Space() is { Free: < 32 << 20 }) error = "disk_full";
            logger.LogError(exception, "Kopia się nie udała: {Error}", error);
        }

        await database.ExecuteAsync("UPDATE backup.runs SET status = $2, error = $3, name = $4, bytes = $5, finished_at = now() WHERE run_id = $1",
            cancellationToken, runId, error is null ? "done" : "failed", error, copy?.Name, copy?.Bytes);
        try
        {
            if (copy is not null) Rotate(settings, copy);
            await CheckFolderAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogError(exception, "Nie udało się uporządkować folderu kopii");
        }

        await database.ExecuteAsync("DELETE FROM backup.runs WHERE coalesce(removed_at, finished_at) < now() - interval '90 days' AND (removed_at IS NOT NULL OR status = 'failed')", cancellationToken);
    }

    private async Task<Copy> MakeAsync(BackupSettings settings, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var (status, _) = folder.Check(settings.FolderId, false);
        if (status != "ok") throw new BackupException("folder_" + status);
        folder.Probe();
        folder.DeleteUnfinished(settings.InstallId);
        var last = folder.Copies(settings.InstallId).MaxBy(copy => copy.MadeAt)?.Bytes ?? 0;
        if (folder.Space() is { } space && space.Free < last + last / 10) throw new BackupException("disk_full");
        var marks = await KeyMarksAsync(cancellationToken);

        var name = $"filmodex-{settings.Schedule.Local(now):yyyyMMdd-HHmmss}";
        var target = Path.Combine(folder.Root, name);
        if (Directory.Exists(target)) throw new BackupException("folder_failed", "Taka kopia już istnieje");
        var work = Path.Combine(folder.Root, BackupFolder.WorkPrefix + name);
        Directory.CreateDirectory(work);
        try
        {
            string At(string file) => Path.Combine(work, file);
            await File.WriteAllTextAsync(At(BackupFolder.InfoFile), JsonSerializer.Serialize(new CopyInfo(settings.InstallId, now, "auto"), JsonSerializerOptions.Web), cancellationToken);
            // Oba zrzuty ruszają w tej samej chwili, tak jak w backup.sh.
            await Task.WhenAll(tools.DumpAsync(false, At("filmodex.dump"), cancellationToken), tools.DumpAsync(true, At("filmodex_secrets.dump"), cancellationToken));
            await File.WriteAllTextAsync(At("klucze.sha256"), string.Concat(marks.Select(mark => mark + "\n")), cancellationToken);
            string[] files = ["filmodex.dump", "filmodex_secrets.dump", "klucze.sha256", BackupFolder.InfoFile];
            var sums = new StringBuilder();
            foreach (var file in files)
            {
                // Najpierw na dysk, potem suma i odczyt, żeby nie sprawdzać samej pamięci podręcznej programu.
                await using var stream = new FileStream(At(file), FileMode.Open, FileAccess.ReadWrite);
                stream.Flush(true);
                sums.Append(Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken))).Append("  ").Append(file).Append('\n');
            }

            await tools.VerifyAsync(At("filmodex.dump"), cancellationToken);
            await tools.VerifyAsync(At("filmodex_secrets.dump"), cancellationToken);
            await using (var stream = File.Create(At("SHA256SUMS")))
            {
                await stream.WriteAsync(Encoding.ASCII.GetBytes(sums.ToString()), cancellationToken);
                stream.Flush(true);
            }

            Directory.Move(work, target);
        }
        catch
        {
            TryDelete(work);
            throw;
        }

        return folder.Copies(settings.InstallId).SingleOrDefault(copy => copy.Name == name) ?? throw new BackupException("verify_failed");
    }

    /// <summary>Tylko po udanej i sprawdzonej kopii. Nowa zostaje zawsze, nawet gdy starsze mają datę z przyszłości.</summary>
    private void Rotate(BackupSettings settings, Copy fresh)
    {
        var copies = folder.Copies(settings.InstallId);
        var keep = settings.Rotation.Keep(copies.Select(copy => copy.MadeAt), settings.Schedule);
        foreach (var copy in copies.Where(copy => copy.Name != fresh.Name && !keep.Contains(copy.MadeAt)))
        {
            folder.Delete(copy);
            logger.LogInformation("Usunięto starą kopię: {Name}", copy.Name);
        }
    }

    /// <summary>Lista w panelu ma się zgadzać z folderem, także po odtworzeniu bazy i po ręcznym usunięciu kopii.</summary>
    private async Task SyncListAsync(Guid installId, CancellationToken cancellationToken)
    {
        IReadOnlyList<Copy> copies;
        try
        {
            copies = folder.Copies(installId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return;
        }

        string[] names = [.. copies.Select(copy => copy.Name)];
        await database.ExecuteAsync(
            """
            INSERT INTO backup.runs (kind, status, name, bytes, created_at, finished_at)
            SELECT 'schedule', 'done', name, bytes, at, at FROM unnest($1::text[], $2::bigint[], $3::timestamptz[]) c(name, bytes, at)
            ON CONFLICT (name) DO UPDATE SET status = 'done', error = NULL, removed_at = NULL
            """, cancellationToken, names, copies.Select(copy => copy.Bytes).ToArray(), copies.Select(copy => copy.MadeAt.ToUniversalTime()).ToArray());
        await database.ExecuteAsync("UPDATE backup.runs SET removed_at = now() WHERE status = 'done' AND removed_at IS NULL AND name <> ALL ($1)", cancellationToken, [names]);
    }

    private async Task<List<string>> KeyMarksAsync(CancellationToken cancellationToken)
    {
        await using var secrets = NpgsqlDataSource.Create(tools.SecretsConnection);
        var marks = await secrets.QueryAsync("SELECT owner, mark FROM integration.key_marks ORDER BY owner, position", row => (Owner: row.GetString(0), Mark: row.GetString(1)), cancellationToken);
        // Bez kompletu nie dałoby się sprawdzić, czy klucze pasują do kopii.
        return marks.Select(mark => mark.Owner).Distinct().Count() == 2 ? [.. marks.Select(mark => mark.Mark)] : throw new BackupException("not_ready");
    }

    private void TryDelete(string path)
    {
        try
        {
            Directory.Delete(path, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Nie udało się usunąć niedokończonej kopii: {Reason}", exception.Message);
        }
    }
}
