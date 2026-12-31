namespace Filmodex.Worker.Vod;

/// <summary>Osobna pętla: kłopot z logotypami nie opóźnia wyników o serwisach.</summary>
public sealed class LogoWorker(LogoProcessor processor, ILogger<LogoWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan pause;
            try
            {
                pause = await processor.ProcessNextAsync(stoppingToken) switch
                {
                    ImageResult.Nothing => TimeSpan.FromSeconds(10),
                    ImageResult.Unavailable => TimeSpan.FromMinutes(1),
                    _ => TimeSpan.Zero, // Tempa pilnuje limit.
                };
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Nie udało się zapisać logo serwisu VOD");
                pause = TimeSpan.FromSeconds(30);
            }

            await Task.Delay(pause, stoppingToken);
        }
    }
}
