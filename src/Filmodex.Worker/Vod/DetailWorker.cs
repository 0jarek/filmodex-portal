namespace Filmodex.Worker.Vod;

/// <summary>Osoby, kolekcje i na końcu wyszukiwanie premier, jedna pętla. Osobna od tytułów, żeby otwarta strona osoby nie czekała na koniec skanu.</summary>
public sealed class DetailWorker(DetailProcessor processor, PremiereFinder premieres, ILogger<DetailWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var pause = TimeSpan.FromSeconds(1);
            try
            {
                if (await processor.ProcessNextAsync(stoppingToken) || await premieres.ProcessNextAsync(stoppingToken)) continue;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Nie udało się zapisać osoby, kolekcji albo premier");
                pause = TimeSpan.FromSeconds(30);
            }

            await Task.Delay(pause, stoppingToken);
        }
    }
}

public sealed class PhotoWorker(PhotoProcessor processor, ILogger<PhotoWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var pause = TimeSpan.FromSeconds(1);
            try
            {
                var result = await processor.ProcessNextAsync(stoppingToken);
                // Tempa pilnuje limit, więc po udanym zdjęciu od razu bierzemy następne.
                if (result == ImageResult.Saved) continue;
                if (result == ImageResult.Unavailable) pause = TimeSpan.FromMinutes(1);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Nie udało się zapisać zdjęcia osoby");
                pause = TimeSpan.FromSeconds(30);
            }

            await Task.Delay(pause, stoppingToken);
        }
    }
}
