namespace Filmodex.Backup;

/// <summary>Co 5 sekund sprawdza, czy jest coś do zrobienia, a co 2 minuty ogląda folder.</summary>
public sealed class BackupService(BackupRunner runner, IConfiguration configuration, ILogger<BackupService> logger) : BackgroundService
{
    private static readonly TimeSpan FolderEvery = TimeSpan.FromMinutes(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var heartbeat = configuration["Backup:HeartbeatFile"] ?? Path.Combine(Path.GetTempPath(), "filmodex-backup-alive");
        // Po tym czasie bez dysku proces kończy pracę, a Docker uruchamia go ponownie. Tylko wtedy kontener zobaczy dysk podłączony na nowo.
        var restartAfter = TimeSpan.FromMinutes(configuration.GetValue("Backup:RestartAfterMinutes", 10));
        var started = DateTime.UtcNow;
        var checkedAt = DateTime.MinValue;
        var closed = false;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        do
        {
            try
            {
                if (!closed)
                {
                    await runner.CloseInterruptedAsync(stoppingToken);
                    closed = true;
                }

                if (DateTime.UtcNow - checkedAt >= FolderEvery || (await runner.SettingsAsync(stoppingToken)).FolderAccept)
                {
                    var status = await runner.CheckFolderAsync(stoppingToken);
                    checkedAt = DateTime.UtcNow;
                    if (status is "missing" or "stalled" && DateTime.UtcNow - started > restartAfter)
                    {
                        logger.LogWarning("Nie widać folderu kopii. Uruchamiam się ponownie, żeby sprawdzić, czy dysk wrócił.");
                        Environment.Exit(1);
                    }
                }

                await using (new Beat(heartbeat)) await runner.RunDueAsync(stoppingToken);
                if (runner.IsStuck && DateTime.UtcNow - started > restartAfter)
                {
                    // Wynik kopii jest już w bazie. Zawieszona operacja trzyma wątek, więc zaczynamy od nowa.
                    logger.LogWarning("Folder kopii nie odpowiada. Uruchamiam się ponownie.");
                    Environment.Exit(1);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Proces kopii nie mógł sprawdzić zadań");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Odświeża plik dla healthchecku także w trakcie długiej kopii.</summary>
    private sealed class Beat : IAsyncDisposable
    {
        private readonly Timer _timer;

        public Beat(string file) => _timer = new Timer(_ => File.WriteAllText(file, DateTimeOffset.UtcNow.ToString("O")), null, TimeSpan.Zero, TimeSpan.FromSeconds(15));

        public ValueTask DisposeAsync() => _timer.DisposeAsync();
    }
}
