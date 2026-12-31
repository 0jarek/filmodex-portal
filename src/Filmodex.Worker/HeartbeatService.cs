using Filmodex.Data;

namespace Filmodex.Worker;

/// <summary>
/// Co 15 sekund sprawdza bazę i odświeża plik, na który patrzy healthcheck kontenera.
/// </summary>
public sealed class HeartbeatService(DatabaseProbe probe, IConfiguration configuration, ILogger<HeartbeatService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var file = configuration["Worker:HeartbeatFile"] ?? Path.Combine(Path.GetTempPath(), "filmodex-worker-alive");
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        do
        {
            try
            {
                await probe.CheckAsync(stoppingToken);
                await File.WriteAllTextAsync(file, DateTimeOffset.UtcNow.ToString("O"), stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Baza danych jest niedostępna");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
