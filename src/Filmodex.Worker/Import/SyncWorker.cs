namespace Filmodex.Worker.Import;

/// <summary>Opróżnia kolejkę importu, a gdy jest pusta, zagląda do niej co sekundę.</summary>
public sealed class SyncWorker(SyncProcessor processor, ILogger<SyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextCleanup = DateTimeOffset.UtcNow;
        while (!stoppingToken.IsCancellationRequested)
        {
            var pause = TimeSpan.FromSeconds(1);
            try
            {
                if (DateTimeOffset.UtcNow >= nextCleanup)
                {
                    await processor.CleanUpAsync(stoppingToken);
                    nextCleanup = DateTimeOffset.UtcNow.AddHours(1);
                }

                if (await processor.ProcessNextAsync(stoppingToken)) continue;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Kolejka importu jest niedostępna");
                pause = TimeSpan.FromSeconds(10);
            }

            await Task.Delay(pause, stoppingToken);
        }
    }
}
