namespace Filmodex.Worker.Mail;

/// <summary>Osobna pętla, żeby długi import nie wstrzymywał poczty.</summary>
public sealed class MailWorker(MailProcessor processor, ILogger<MailWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var published = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            var pause = TimeSpan.FromSeconds(2);
            try
            {
                if (!published) await processor.PublishKeyAsync(stoppingToken);
                published = true;
                if (await processor.ProcessNextAsync(stoppingToken)) continue;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Kolejka poczty jest niedostępna");
                pause = TimeSpan.FromSeconds(10);
            }

            await Task.Delay(pause, stoppingToken);
        }
    }
}
