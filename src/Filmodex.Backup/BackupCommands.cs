using Npgsql;

namespace Filmodex.Backup;

/// <summary>Polecenia dla backup.sh.</summary>
public static class BackupCommands
{
    public static async Task<int> RunAsync(string[] command, IServiceProvider services)
    {
        var pictures = services.GetRequiredService<PictureBackup>();
        var progress = new Progress(services.GetRequiredService<BackupPatience>().Run);
        try
        {
            var install = (await services.GetRequiredService<BackupRunner>().SettingsAsync(CancellationToken.None)).InstallId;
            switch (command)
            {
                case ["add", var name] when name == Path.GetFileName(name):
                    var (count, missing) = await pictures.AddAsync(Path.Combine(services.GetRequiredService<BackupFolder>().Root, name), install, progress, CancellationToken.None);
                    Console.WriteLine($"Obrazki w kopii: {count}");
                    if (missing > 0) Console.WriteLine($"UWAGA: w kopii brakuje {missing} obrazków. Sprawdź magazyn obrazków w panelu");
                    return 0;
                case ["prune"]:
                    await using (await pictures.LockAsync(progress, CancellationToken.None)) await pictures.PruneAsync(install, progress, CancellationToken.None);
                    return 0;
                default:
                    Console.WriteLine("BŁĄD: nieznane polecenie");
                    return 2;
            }
        }
        // Baza ze starszej wersji portalu ma obrazki w środku.
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            return 0;
        }
        catch (Exception exception) when (exception is BackupException or IOException or UnauthorizedAccessException or NpgsqlException)
        {
            Console.WriteLine("BŁĄD: " + exception.Message);
            return 1;
        }
    }
}
