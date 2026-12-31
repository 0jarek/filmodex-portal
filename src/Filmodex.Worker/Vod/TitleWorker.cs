namespace Filmodex.Worker.Vod;

/// <summary>Osobna pętla: awaria jednej usługi nie wstrzymuje drugiej, importu ani poczty. Wolne odpowiedzi mogą się nakładać, a tempa pilnuje limit.</summary>
public sealed class TitleWorker(TitleProcessor processor, ILogger<TitleWorker> logger) : BackgroundService
{
    private const int MaxRunning = 4;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        List<Task> running = [];
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (running.Count >= MaxRunning) await Task.WhenAny(running);
                    foreach (var finished in running.Where(task => task.IsCompleted).ToArray())
                    {
                        running.Remove(finished);
                        await finished;
                    }

                    if (running.Count >= MaxRunning) continue;
                    if (await processor.TakeAsync(stoppingToken) is { } work) running.Add(processor.AskAsync(work, stoppingToken));
                    else await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    logger.LogError(exception, "Nie udało się zapisać danych ({Processor})", processor.GetType().Name);
                    await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
                }
            }
        }
        finally
        {
            // Przerwane zapytania muszą jeszcze oddać swoje miejsca w limicie.
            await Task.WhenAll(running).ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }
}

/// <summary>Test klucza ma własną pętlę, żeby administrator nie czekał na skan.</summary>
public sealed class KeyTestWorker(KeyTester tester, ILogger<KeyTestWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var pause = TimeSpan.FromSeconds(1);
            try
            {
                if (await tester.ProcessNextAsync(stoppingToken)) continue;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Nie udało się sprawdzić klucza");
                pause = TimeSpan.FromSeconds(10);
            }

            await Task.Delay(pause, stoppingToken);
        }
    }
}
