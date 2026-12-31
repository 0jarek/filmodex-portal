using System.Formats.Tar;
using Filmodex.Data;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Filmodex.Pictures;

/// <summary>Polecenia uruchamiane na serwerze. Każde można przerwać i powtórzyć: gotowe pliki pomija.</summary>
public static class PictureCommands
{
    public static async Task<int> RunAsync(string[] command, IConfiguration configuration, NpgsqlDataSource database, Stream input, TextWriter output)
    {
        using var stop = new CancellationTokenSource();
        // Postęp zgłasza kilka wątków naraz.
        output = TextWriter.Synchronized(output);
        ConsoleCancelEventHandler cancel = (_, pressed) =>
        {
            pressed.Cancel = true;
            stop.Cancel();
        };
        Console.CancelKeyPress += cancel;
        try
        {
            switch (command)
            {
                case ["copy", ("folder" or "s3") and var from, ("folder" or "s3") and var to] when from != to:
                    await CopyAsync(configuration, database, from, to, output, stop.Token);
                    return 0;
                case ["receive"]:
                    await ReceiveAsync(configuration, database, input, output, stop.Token);
                    return 0;
                case ["delete", ("folder" or "s3") and var kind]:
                    await DeleteAsync(configuration, database, kind, output, stop.Token);
                    return 0;
                default:
                    await output.WriteLineAsync("BŁĄD: nieznane polecenie");
                    return 2;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            await output.WriteLineAsync("Przerwano. Uruchom to samo polecenie jeszcze raz, a zacznie od miejsca przerwania.");
            return 1;
        }
        catch (Exception exception) when (exception is PictureStoreException or InvalidOperationException or InvalidDataException or IOException or NpgsqlException)
        {
            await output.WriteLineAsync("BŁĄD: " + exception.Message);
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
        }
    }

    private static async Task CopyAsync(IConfiguration configuration, NpgsqlDataSource database, string from, string to, TextWriter output, CancellationToken cancellationToken)
    {
        using var source = PictureSettings.Open(configuration, from);
        using var target = PictureSettings.Open(configuration, to);
        if (!await IsOursAsync(source, database, cancellationToken)) throw new InvalidOperationException($"magazyn {from} nie należy do tego portalu albo jest pusty.");
        var there = (await target.ListAsync(cancellationToken)).ToHashSet();
        if (!await IsOursAsync(target, database, cancellationToken))
        {
            if (there.Count > 0 || await target.ReadAsync(PictureName.Marker, cancellationToken) is not null) throw new InvalidOperationException($"w magazynie {to} są już obrazki innego portalu. Wskaż puste miejsce.");
            await PictureLibrary.ClaimAsync(target, database, cancellationToken);
        }

        var all = await source.ListAsync(cancellationToken);
        var missing = all.Where(picture => !there.Contains(picture)).ToList();
        await output.WriteLineAsync($"Obrazków: {all.Count}, do skopiowania: {missing.Count}.");
        var (done, damaged) = (0, 0);
        await Parallel.ForEachAsync(missing, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken }, async (picture, token) =>
        {
            var data = await source.ReadAsync(PictureName.Of(picture.Sha256), token);
            // Portal mógł go w tym czasie posprzątać. Uszkodzonego nie kopiujemy, a po zmianie magazynu portal pobierze go jeszcze raz.
            if (data is null) return;
            if (PictureName.Hash(data) != picture.Sha256) Interlocked.Increment(ref damaged);
            else await PictureKeeper.WriteCheckedAsync(target, picture.Sha256, data, token);
            var now = Interlocked.Increment(ref done);
            if (now % 1000 == 0) await output.WriteLineAsync($"Skopiowano {now} z {missing.Count}.");
        });
        if (damaged > 0) await output.WriteLineAsync($"UWAGA: pominięto {damaged} uszkodzonych plików.");
        await output.WriteLineAsync($"Gotowe. Wszystkie obrazki z {from} są w {to}, a skrót każdego skopiowanego pliku się zgadza.");
    }

    /// <summary>Przyjmuje archiwum tar z kopii i oznacza magazyn jako należący do odtworzonego portalu.</summary>
    private static async Task ReceiveAsync(IConfiguration configuration, NpgsqlDataSource database, Stream input, TextWriter output, CancellationToken cancellationToken)
    {
        using var store = PictureSettings.Open(configuration);
        await PictureLibrary.ClaimAsync(store, database, cancellationToken);
        var there = (await store.ListAsync(cancellationToken)).ToHashSet();
        var (received, written, damaged) = (0, 0, 0);
        await Parallel.ForEachAsync(EntriesAsync(input, there, () => received++, cancellationToken), new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken }, async (picture, token) =>
        {
            if (PictureName.Hash(picture.Data) != picture.Sha256) Interlocked.Increment(ref damaged);
            else await store.WriteAsync(PictureName.Of(picture.Sha256), picture.Data, token);
            var now = Interlocked.Increment(ref written);
            if (now % 1000 == 0) await output.WriteLineAsync($"Odtworzono {now} obrazków.");
        });

        // Portal od razu po starcie porówna magazyn z bazą i pobierze jeszcze raz to, czego brakuje.
        await database.ExecuteAsync("UPDATE catalog.picture_state SET compared_at = NULL", cancellationToken);
        if (damaged > 0) await output.WriteLineAsync($"UWAGA: pominięto {damaged} uszkodzonych plików.");
        await output.WriteLineAsync($"Obrazki z kopii: {received}.");
    }

    /// <summary>Obrazki z archiwum, których nie ma jeszcze w magazynie. Archiwum czyta się po kolei, a zapisywać można kilka naraz.</summary>
    private static async IAsyncEnumerable<(string Sha256, byte[] Data)> EntriesAsync(
        Stream input, HashSet<StoredPicture> there, Action count, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var archive = new TarReader(input);
        while (await archive.GetNextEntryAsync(false, cancellationToken) is { } entry)
        {
            var parts = entry.Name.Split('/');
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || parts.Length < 2 || PictureName.Sha256Of($"{parts[^2]}/{parts[^1]}") is not { } sha256) continue;
            count();
            if (there.Contains(new StoredPicture(sha256, entry.Length))) continue;
            using var memory = new MemoryStream();
            if (entry.DataStream is { } content) await content.CopyToAsync(memory, cancellationToken);
            yield return (sha256, memory.ToArray());
        }
    }

    private static async Task DeleteAsync(IConfiguration configuration, NpgsqlDataSource database, string kind, TextWriter output, CancellationToken cancellationToken)
    {
        if (kind == PictureSettings.Kind(configuration)) throw new InvalidOperationException($"portal używa teraz magazynu {kind}. Najpierw zmień FILMODEX_PICTURES.");
        using var old = PictureSettings.Open(configuration, kind);
        using var current = PictureSettings.Open(configuration);
        if (!await IsOursAsync(old, database, cancellationToken)) throw new InvalidOperationException($"magazyn {kind} nie należy do tego portalu albo jest już pusty.");
        if (!await IsOursAsync(current, database, cancellationToken)) throw new InvalidOperationException("obecny magazyn nie należy do tego portalu.");
        var there = (await current.ListAsync(cancellationToken)).ToHashSet();
        var needed = (await database.QueryAsync("SELECT sha256 FROM catalog.pictures WHERE stored_at IS NOT NULL", row => row.GetString(0), cancellationToken)).ToHashSet();
        var all = await old.ListAsync(cancellationToken);
        // Nic, czego portal jeszcze potrzebuje, nie może zniknąć z jedynego miejsca.
        var only = all.Count(picture => needed.Contains(picture.Sha256) && !there.Contains(picture));
        if (only > 0) throw new InvalidOperationException($"{only} potrzebnych obrazków jest tylko w {kind}. Najpierw skopiuj je poleceniem copy.");
        await Parallel.ForEachAsync(all, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken },
            async (picture, token) => await old.DeleteAsync(PictureName.Of(picture.Sha256), token));
        await old.DeleteAsync(PictureName.Marker, cancellationToken);
        await output.WriteLineAsync($"Usunięto {all.Count} obrazków z {kind}.");
    }

    private static async Task<bool> IsOursAsync(IPictureStore store, NpgsqlDataSource database, CancellationToken cancellationToken)
    {
        var id = (await database.QueryAsync("SELECT catalog.install_id()::text", row => row.GetString(0), cancellationToken)).Single();
        return await store.ReadAsync(PictureName.Marker, cancellationToken) is { } marker && System.Text.Encoding.UTF8.GetString(marker).Trim() == id;
    }
}
