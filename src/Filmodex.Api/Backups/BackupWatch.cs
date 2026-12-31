using Filmodex.Api.Plugin;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Backups;

/// <summary>Podaje skróty kluczy procesowi kopii i powiadamia administratorów, gdy kopie się nie robią.</summary>
public sealed class BackupWatch(
    BackupStatus status, SecretCipher cipher, [FromKeyedServices(DbRole.SecretsApi)] NpgsqlDataSource secrets,
    [FromKeyedServices(DbRole.UserData)] NpgsqlDataSource userData, ILogger<BackupWatch> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(5));
        do
        {
            try
            {
                await KeyMarks.SaveAsync(secrets, "api", cipher.Marks, stoppingToken);
                await NotifyAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Nie udało się sprawdzić kopii zapasowych");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task NotifyAsync(CancellationToken cancellationToken)
    {
        if (await status.TakeNoticeAsync(cancellationToken)) await userData.ExecuteAsync("SELECT user_data.collect_backup_failure()", cancellationToken);
    }
}
