using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Backup;

public sealed record BackupSettings(
    Guid InstallId, bool Enabled, BackupSchedule Schedule, BackupRotation Rotation, DateTimeOffset ChangedAt, Guid? FolderId, bool FolderAccept);

/// <param name="Run">Po takim czasie bez postępu kopia się przerywa. Dłuższy niż zwykłe ponowne uruchomienie serwera z udziałem.</param>
/// <param name="Check">Tyle czekamy na sam folder.</param>
public sealed record BackupPatience(TimeSpan Run, TimeSpan Check);

/// <summary>Pilnuje folderu, robi kopie o czasie albo na prośbę i usuwa stare.</summary>
public sealed class BackupRunner(
    [FromKeyedServices(DbRole.Backup)] NpgsqlDataSource database, BackupFolder folder, DumpTools tools, PictureBackup pictures, BackupPatience patience, TimeProvider clock, ILogger<BackupRunner> logger)
{
    private static readonly TimeSpan RetryAfter = TimeSpan.FromHours(1);

    /// <summary>Jakaś operacja na folderze zawisła. Pomoże tylko nowy proces, bo zawieszonego wątku nie da się przerwać.</summary>
    public bool IsStuck { get; private set; }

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
        var (status, folderId, space) = await LookAsync(settings, settings.FolderAccept, cancellationToken);
        if (settings.FolderAccept)
            await database.ExecuteAsync("UPDATE backup.settings SET folder_accept = false, folder_id = $1", cancellationToken, folderId);
        var mine = File.Exists("/proc/self/mountinfo") ? Disks.DeviceOf(folder.Root, await File.ReadAllTextAsync("/proc/self/mountinfo", cancellationToken)) : null;
        var theirs = (await database.QueryAsync("SELECT current_setting('filmodex.disk', true)", row => row.Nullable<string>(0), cancellationToken)).Single();
        await database.ExecuteAsync("UPDATE backup.folder SET checked_at = now(), status = $1, free_bytes = $2, total_bytes = $3, same_disk = $4",
            cancellationToken, status, space?.Free, space?.Total, space is not null && Disks.Same(mine, theirs));
        if (status == "ok") await SyncListAsync(settings.InstallId, cancellationToken);
        return status;
    }

    private async Task<(string Status, Guid? FolderId, (long Free, long Total)? Space)> LookAsync(BackupSettings settings, bool accept, CancellationToken cancellationToken)
    {
        try
        {
            return await Quick(() =>
            {
                var (status, folderId) = folder.Check(settings.FolderId, accept);
                // Pusty punkt montowania ma wolne miejsce innego dysku, więc wtedy go nie podajemy.
                return (status, folderId, status is "ok" or "unconfirmed" ? folder.Space() : null);
            }, cancellationToken);
        }
        catch (BackupException exception) when (exception.Code == "stalled")
        {
            return ("stalled", settings.FolderId, null);
        }
    }

    private async Task<T> Quick<T>(Func<T> work, CancellationToken cancellationToken)
    {
        try
        {
            return await new Progress(patience.Check).RunAsync(work, cancellationToken);
        }
        catch (BackupException exception) when (exception.Code == "stalled")
        {
            IsStuck = true;
            throw;
        }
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
            IsStuck |= exception is BackupException { Code: "stalled" };
            error = exception is BackupException known ? known.Code : exception is IOException or UnauthorizedAccessException ? "folder_failed" : "dump_failed";
            // Brak miejsca wychodzi raz jako błąd zapisu, a raz jako błąd pg_dump.
            if (error is "folder_failed" or "dump_failed" && await SpaceAsync(cancellationToken) is { Free: < 32 << 20 }) error = "disk_full";
            logger.LogError(exception, "Kopia się nie udała: {Error}", error);
        }

        await database.ExecuteAsync("UPDATE backup.runs SET status = $2, error = $3, name = $4, bytes = $5, pictures = $6::integer, pictures_missing = $7::integer, finished_at = now() WHERE run_id = $1",
            cancellationToken, runId, error is null ? "done" : "failed", error, copy?.Name, copy?.Bytes, copy?.Pictures, copy?.PicturesMissing);
        // Zawieszony folder zatrzymałby też porządki. Zrobi je następna kopia.
        if (IsStuck) return;
        try
        {
            if (copy is not null) await RotateAsync(settings, copy, cancellationToken);
            await CheckFolderAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BackupException)
        {
            logger.LogError(exception, "Nie udało się uporządkować folderu kopii");
        }

        await database.ExecuteAsync("DELETE FROM backup.runs WHERE coalesce(removed_at, finished_at) < now() - interval '90 days' AND (removed_at IS NOT NULL OR status = 'failed')", cancellationToken);
    }

    private async Task<(long Free, long Total)?> SpaceAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await Quick(folder.Space, cancellationToken);
        }
        catch (BackupException)
        {
            return null;
        }
    }

    private async Task<Copy> MakeAsync(BackupSettings settings, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var (status, _, _) = await LookAsync(settings, false, cancellationToken);
        if (status != "ok") throw new BackupException("folder_" + status);
        var progress = new Progress(patience.Run);
        var name = $"filmodex-{settings.Schedule.Local(now):yyyyMMdd-HHmmss}";
        var target = Path.Combine(folder.Root, name);
        var work = Path.Combine(folder.Root, BackupFolder.WorkPrefix + name);
        string At(string file) => Path.Combine(work, file);
        // Każda operacja na folderze idzie przez progress, bo tylko wtedy zawieszony udział przerywa kopię, a nie cały program.
        Task Save(string file, string text) => progress.RunAsync(() => WriteToDisk(At(file), text), cancellationToken);
        string Info(int? count = null, int? missing = null) => JsonSerializer.Serialize(new CopyInfo(settings.InstallId, now, "auto", count, missing), JsonSerializerOptions.Web);

        await progress.RunAsync(() =>
        {
            folder.Probe();
            folder.DeleteUnfinished(settings.InstallId);
            var last = folder.Copies(settings.InstallId).MaxBy(copy => copy.MadeAt)?.Bytes ?? 0;
            if (folder.Space() is { } space && space.Free < last + last / 10) throw new BackupException("disk_full");
            if (Directory.Exists(target)) throw new BackupException("folder_failed", "Taka kopia już istnieje");
        }, cancellationToken);
        var marks = await KeyMarksAsync(cancellationToken);

        await progress.RunAsync(() => Directory.CreateDirectory(work), cancellationToken);
        try
        {
            await Save(BackupFolder.InfoFile, Info());
            // Oba zrzuty ruszają w tej samej chwili, tak jak w backup.sh.
            var dumps = await Task.WhenAll(tools.DumpAsync(false, At("filmodex.dump"), progress, cancellationToken), tools.DumpAsync(true, At("filmodex_secrets.dump"), progress, cancellationToken));
            // Obrazki dopiero po bazie. W odwrotnej kolejności baza mogłaby wskazywać na plik, którego w kopii nie ma.
            var (count, missing) = await pictures.AddAsync(work, settings.InstallId, progress, cancellationToken);
            await Save(BackupFolder.InfoFile, Info(count, missing));
            await Save("klucze.sha256", string.Concat(marks.Select(mark => mark + "\n")));

            // Czytamy z folderu jeszcze raz. Skrót ma się zgadzać z tym, co wyszło z bazy.
            if (await tools.VerifyAsync(At("filmodex.dump"), progress, cancellationToken) != dumps[0] || await tools.VerifyAsync(At("filmodex_secrets.dump"), progress, cancellationToken) != dumps[1])
                throw new BackupException("verify_failed");
            var sums = new StringBuilder($"{dumps[0]}  filmodex.dump\n{dumps[1]}  filmodex_secrets.dump\n");
            foreach (var file in (string[])["klucze.sha256", BackupFolder.InfoFile, PictureBackup.ListFile])
                sums.Append(await progress.RunAsync(() => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(At(file)))), cancellationToken)).Append("  ").Append(file).Append('\n');
            await Save("SHA256SUMS", sums.ToString());
            await progress.RunAsync(() => Directory.Move(work, target), cancellationToken);
        }
        catch (Exception exception)
        {
            // Resztki po zawieszonym folderze usunie następna kopia.
            if (exception is not BackupException { Code: "stalled" }) await TryDeleteAsync(work);
            throw;
        }

        return await progress.RunAsync(() => folder.Copies(settings.InstallId).SingleOrDefault(copy => copy.Name == name), cancellationToken) ?? throw new BackupException("verify_failed");
    }

    private static void WriteToDisk(string path, string text)
    {
        using var stream = File.Create(path);
        stream.Write(Encoding.UTF8.GetBytes(text));
        stream.Flush(true);
    }

    /// <summary>Tylko po udanej i sprawdzonej kopii. Nowa zostaje zawsze, nawet gdy starsze mają datę z przyszłości.</summary>
    private async Task RotateAsync(BackupSettings settings, Copy fresh, CancellationToken cancellationToken)
    {
        var progress = new Progress(patience.Run);
        try
        {
            await progress.RunAsync(() =>
            {
                var copies = folder.Copies(settings.InstallId);
                var keep = settings.Rotation.Keep(copies.Select(copy => copy.MadeAt), settings.Schedule);
                foreach (var copy in copies.Where(copy => copy.Name != fresh.Name && !keep.Contains(copy.MadeAt)))
                {
                    folder.Delete(copy);
                    progress.Step();
                    logger.LogInformation("Usunięto starą kopię: {Name}", copy.Name);
                }
            }, cancellationToken);
            // Dopiero teraz widać, których obrazków nie potrzebuje już żadna kopia.
            await using var gate = await pictures.LockAsync(progress, cancellationToken);
            if (await pictures.PruneAsync(settings.InstallId, progress, cancellationToken) is > 0 and var removed) logger.LogInformation("Usunięto z kopii {Count} obrazków, których nie potrzebuje już żadna z nich", removed);
        }
        catch (BackupException exception) when (exception.Code == "stalled")
        {
            IsStuck = true;
            throw;
        }
    }

    /// <summary>Lista w panelu ma się zgadzać z folderem, także po odtworzeniu bazy i po ręcznym usunięciu kopii.</summary>
    private async Task SyncListAsync(Guid installId, CancellationToken cancellationToken)
    {
        IReadOnlyList<Copy> copies;
        try
        {
            copies = await Quick(() => folder.Copies(installId), cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BackupException)
        {
            return;
        }

        string[] names = [.. copies.Select(copy => copy.Name)];
        await database.ExecuteAsync(
            """
            INSERT INTO backup.runs (kind, status, name, bytes, created_at, finished_at, pictures, pictures_missing)
            SELECT 'schedule', 'done', name, bytes, at, at, pictures, missing FROM unnest($1::text[], $2::bigint[], $3::timestamptz[], $4::integer[], $5::integer[]) c(name, bytes, at, pictures, missing)
            ON CONFLICT (name) DO UPDATE SET status = 'done', error = NULL, removed_at = NULL
            """, cancellationToken, names, copies.Select(copy => copy.Bytes).ToArray(), copies.Select(copy => copy.MadeAt.ToUniversalTime()).ToArray(),
            copies.Select(copy => copy.Pictures).ToArray(), copies.Select(copy => copy.PicturesMissing).ToArray());
        await database.ExecuteAsync("UPDATE backup.runs SET removed_at = now() WHERE status = 'done' AND removed_at IS NULL AND name <> ALL ($1)", cancellationToken, [names]);
    }

    private async Task<List<string>> KeyMarksAsync(CancellationToken cancellationToken)
    {
        await using var secrets = NpgsqlDataSource.Create(tools.SecretsConnection);
        var marks = await secrets.QueryAsync("SELECT owner, mark FROM integration.key_marks ORDER BY owner, position", row => (Owner: row.GetString(0), Mark: row.GetString(1)), cancellationToken);
        // Bez kompletu nie dałoby się sprawdzić, czy klucze pasują do kopii.
        return marks.Select(mark => mark.Owner).Distinct().Count() == 2 ? [.. marks.Select(mark => mark.Mark)] : throw new BackupException("not_ready");
    }

    private async Task TryDeleteAsync(string path)
    {
        try
        {
            // Bez tokenu, bo sprzątamy także przy wyłączaniu. Docker czeka wtedy 10 sekund.
            await new Progress(TimeSpan.FromSeconds(5)).RunAsync(() => Directory.Delete(path, true), CancellationToken.None);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BackupException)
        {
            logger.LogWarning("Nie udało się usunąć niedokończonej kopii: {Reason}", exception.Message);
        }
    }
}
