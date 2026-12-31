using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Filmodex.Pictures;

/// <summary>Co pół minuty sprawdza magazyn, więc po awarii obrazki wracają same.</summary>
public sealed class PictureWatch(PictureLibrary pictures, ILogger<PictureWatch> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            try
            {
                await pictures.CheckAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Nie udało się sprawdzić magazynu obrazków");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
