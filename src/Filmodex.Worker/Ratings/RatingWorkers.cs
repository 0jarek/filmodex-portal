namespace Filmodex.Worker.Ratings;

/// <summary>Osobne pętle, żeby kłopot z ocenami nie wstrzymał importu, poczty ani TMDB.</summary>
public abstract class RatingWorker(Func<CancellationToken, Task<bool>> next, TimeSpan idle, ILogger logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var pause = idle;
            try
            {
                if (await next(stoppingToken)) continue;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Nie udało się zapisać danych ({Worker})", GetType().Name);
                pause = TimeSpan.FromMinutes(1);
            }

            await Task.Delay(pause, stoppingToken);
        }
    }
}

public sealed class MdblistWorker(MdblistProcessor processor, ILogger<MdblistWorker> logger) : RatingWorker(processor.ProcessNextAsync, TimeSpan.FromSeconds(1), logger);

public sealed class ImdbWorker(ImdbFile file, ILogger<ImdbWorker> logger) : RatingWorker(file.ProcessAsync, TimeSpan.FromSeconds(10), logger);
