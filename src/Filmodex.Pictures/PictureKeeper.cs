using Filmodex.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Filmodex.Pictures;

/// <summary>
/// Porządek w magazynie: przenosi obrazki, które są jeszcze w bazie, usuwa nieużywane i raz na dobę porównuje magazyn z bazą.
/// Każdy krok można przerwać w dowolnej chwili. Następnym razem zaczyna się tam, gdzie skończył.
/// </summary>
public sealed class PictureKeeper(PictureLibrary pictures, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, ILogger<PictureKeeper> logger) : BackgroundService
{
    private const int Batch = 20;
    private readonly Guid _id = Guid.NewGuid();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(2));
        do
        {
            try
            {
                await RunAsync(stoppingToken);
            }
            catch (PictureStoreException exception)
            {
                logger.LogWarning("Porządkowanie obrazków przerwane, spróbuję ponownie: {Message}", exception.Message);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Nie udało się uporządkować obrazków");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        // Cudzy albo odłączony magazyn zostaje nietknięty.
        if (await pictures.CheckAsync(cancellationToken) is not null) return;
        await CleanAsync(cancellationToken);
        if (!await TakeAsync(TimeSpan.FromMinutes(2), cancellationToken)) return;
        await MoveAsync(cancellationToken);
        await CompareAsync(cancellationToken);
        await catalog.ExecuteAsync("UPDATE catalog.picture_state SET busy_until = '-infinity' WHERE busy_by = $1", cancellationToken, _id);
    }

    /// <summary>Tylko jedna replika naraz. Po jej nagłym końcu następna czeka najwyżej tyle, ile podano.</summary>
    private async Task<bool> TakeAsync(TimeSpan time, CancellationToken cancellationToken) => await catalog.ExecuteAsync(
        "UPDATE catalog.picture_state SET busy_by = $1, busy_until = now() + $2 WHERE busy_by = $1 OR busy_until < now()", cancellationToken, _id, time) == 1;

    private async Task MoveAsync(CancellationToken cancellationToken)
    {
        var (moved, shrunk) = (await catalog.QueryAsync("SELECT moved_at IS NOT NULL, shrunk_at IS NOT NULL FROM catalog.picture_state", row => (row.GetBoolean(0), row.GetBoolean(1)), cancellationToken)).Single();
        var count = 0;
        while (!moved)
        {
            var batch = (await catalog.QueryAsync("SELECT sha256, data FROM catalog.old_pictures($1)", row => (Sha256: row.GetString(0), Data: row.GetFieldValue<byte[]>(1)), cancellationToken, Batch))
                .DistinctBy(picture => picture.Sha256).ToList();
            if (batch.Count == 0)
            {
                await catalog.ExecuteAsync("UPDATE catalog.picture_state SET moved_at = now()", cancellationToken);
                await pictures.CheckAsync(cancellationToken);
                logger.LogInformation("Wszystkie obrazki są już poza bazą. Teraz przeniesiono {Count}", count);
                break;
            }

            await Parallel.ForEachAsync(batch, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken },
                async (picture, token) => await WriteCheckedAsync(pictures.Store, picture.Sha256, picture.Data, token));
            // Z bazy znikają dopiero te, których pliki odczytaliśmy z magazynu i mają dobry skrót.
            await catalog.ExecuteAsync("SELECT catalog.forget_old_pictures($1)", cancellationToken, [batch.Select(picture => picture.Sha256).ToArray()]);
            if ((count += batch.Count) % 1000 < Batch) logger.LogInformation("Przenoszenie obrazków z bazy: {Count}", count);
            if (!await TakeAsync(TimeSpan.FromMinutes(2), cancellationToken)) return;
        }

        if (!shrunk && await ShrinkAsync(cancellationToken)) await catalog.ExecuteAsync("UPDATE catalog.picture_state SET shrunk_at = now()", cancellationToken);
    }

    /// <summary>Zapisuje plik i czyta go z powrotem.</summary>
    internal static async Task WriteCheckedAsync(IPictureStore store, string sha256, byte[] data, CancellationToken cancellationToken)
    {
        if (PictureName.Hash(data) != sha256) throw new InvalidDataException($"Obrazek {sha256} ma inną treść, niż mówi jego skrót.");
        await store.WriteAsync(PictureName.Of(sha256), data, cancellationToken);
        if (await store.ReadAsync(PictureName.Of(sha256), cancellationToken) is not { } written || PictureName.Hash(written) != sha256)
            throw new PictureStoreException("unavailable", $"Magazyn oddał inny plik, niż zapisano: {PictureName.Of(sha256)}");
    }

    /// <summary>Oddaje miejsce po obrazkach. Tabele są już małe, więc każda jest zajęta przez chwilę. False, gdy któraś była zajęta i trzeba spróbować później.</summary>
    private async Task<bool> ShrinkAsync(CancellationToken cancellationToken)
    {
        await using var connection = await catalog.OpenConnectionAsync(cancellationToken);
        foreach (var statement in (string[])["SET lock_timeout = '2s'", "VACUUM (FULL, ANALYZE) catalog.covers", "VACUUM (FULL, ANALYZE) catalog.person_details", "VACUUM (FULL, ANALYZE) catalog.person_faces",
            "VACUUM (FULL, ANALYZE) catalog.vod_logos", "VACUUM (FULL, ANALYZE) catalog.asked_titles"])
        {
            await using var command = new NpgsqlCommand(statement, connection) { CommandTimeout = 600 };
            try
            {
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
            catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Usuwa pliki, których od doby nic nie używa. Wpis znika w tej samej transakcji co plik: kto w tym czasie zapisuje taki sam obrazek, czeka na jej koniec i zapisuje go od nowa.
    /// </summary>
    private async Task CleanAsync(CancellationToken cancellationToken)
    {
        await catalog.ExecuteAsync("SELECT catalog.mark_unused_pictures()", cancellationToken);
        for (var count = 0; count < 1000; count++)
        {
            await using var connection = await catalog.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            string? sha256;
            try
            {
                sha256 = (await transaction.QueryAsync(
                    """
                    DELETE FROM catalog.pictures WHERE sha256 = (SELECT sha256 FROM catalog.pictures WHERE unused_since <= now() - interval '1 day' ORDER BY unused_since LIMIT 1 FOR UPDATE SKIP LOCKED)
                    RETURNING sha256
                    """, row => row.GetString(0), cancellationToken)).FirstOrDefault();
            }
            catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.ForeignKeyViolation)
            {
                // Przed chwilą ktoś znowu na niego wskazał.
                return;
            }

            if (sha256 is null) return;
            await pictures.Store.DeleteAsync(PictureName.Of(sha256), cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
    }

    /// <summary>Raz na dobę i po odtworzeniu kopii. Pliki, o których baza nie wie, trafiają do sprzątania, a brakujące portal pobiera jeszcze raz.</summary>
    private async Task CompareAsync(CancellationToken cancellationToken)
    {
        var now = (await catalog.QueryAsync("SELECT now() FROM catalog.picture_state WHERE moved_at IS NOT NULL AND (compared_at IS NULL OR compared_at < now() - interval '1 day')",
            row => row.GetFieldValue<DateTimeOffset>(0), cancellationToken)).Select(time => (DateTimeOffset?)time).FirstOrDefault();
        if (now is null || !await TakeAsync(TimeSpan.FromMinutes(15), cancellationToken)) return;
        var found = await pictures.Store.ListAsync(cancellationToken);
        var suspects = await catalog.QueryAsync("SELECT sha256 FROM catalog.compare_pictures($1, $2, $3)", row => row.GetString(0), cancellationToken,
            found.Select(picture => picture.Sha256).ToArray(), found.Select(picture => picture.Bytes).ToArray(), now);
        var lost = new List<string>();
        // Lista to za mało, żeby uznać plik za stracony, więc o każdy pytamy osobno.
        foreach (var sha256 in suspects)
            if (await pictures.Store.ReadAsync(PictureName.Of(sha256), cancellationToken) is not { } data || PictureName.Hash(data) != sha256) lost.Add(sha256);
        // Odłączony udział wygląda jak pusty folder.
        if (await pictures.CheckAsync(cancellationToken) is not null) return;
        if (lost.Count > 0)
        {
            logger.LogWarning("W magazynie brakuje {Count} obrazków. Portal pobierze jeszcze raz te, które potrafi", lost.Count);
            await catalog.ExecuteAsync("SELECT catalog.lose_pictures($1)", cancellationToken, [lost.ToArray()]);
        }

        await catalog.ExecuteAsync("UPDATE catalog.picture_state SET compared_at = now()", cancellationToken);
    }
}
