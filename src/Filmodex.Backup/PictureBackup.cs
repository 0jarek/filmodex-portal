using System.Text;
using Filmodex.Data;
using Filmodex.Pictures;
using Npgsql;

namespace Filmodex.Backup;

/// <summary>
/// Obrazki w kopii. Leżą obok kopii, w jednym wspólnym folderze, więc każdy jest zapisany raz, a następna kopia dokłada tylko nowe.
/// Każda kopia ma listę swoich obrazków i plik znika dopiero wtedy, gdy nie ma go już na żadnej liście.
/// </summary>
public sealed class PictureBackup([FromKeyedServices(DbRole.Backup)] NpgsqlDataSource database, IPictureStore store, BackupFolder folder, ILogger<PictureBackup> logger)
{
    /// <summary>W formacie sha256sum, ze ścieżką względem folderu kopii. Można ją więc sprawdzić zwykłym poleceniem.</summary>
    public const string ListFile = "obrazki.sha256";
    private const string Pool = "obrazki";

    /// <summary>Lista obrazków do kopii, której bazy są już zapisane. Jest w niej wszystko, czego ta kopia używa, bo plik znika z magazynu dopiero dobę po tym, jak przestał być potrzebny.</summary>
    public async Task<List<StoredPicture>> ListAsync(CancellationToken cancellationToken) =>
        await database.QueryAsync("SELECT sha256, bytes FROM catalog.pictures WHERE stored_at IS NOT NULL ORDER BY sha256", row => new StoredPicture(row.GetString(0), row.GetInt64(1)), cancellationToken);

    public static string Lines(Guid installId, IEnumerable<StoredPicture> pictures) =>
        pictures.Aggregate(new StringBuilder(), (text, picture) => text.Append(picture.Sha256).Append("  ").Append(PathOf(installId, picture.Sha256)).Append('\n')).ToString();

    // Osobny folder dla każdego portalu, bo kilka może mieć kopie w jednym miejscu.
    private static string PathOf(Guid installId, string sha256) => $"{Pool}/{installId}/{PictureName.Of(sha256)}";

    /// <summary>Dokłada brakujące obrazki i zwraca te, których nie udało się zabrać. Kopię baz warto zachować także bez nich.</summary>
    public async Task<List<StoredPicture>> CopyAsync(Guid installId, IReadOnlyCollection<StoredPicture> pictures, Progress progress, CancellationToken cancellationToken)
    {
        if (pictures.Count == 0) return [];
        await CheckStoreAsync(installId, cancellationToken);
        var root = Path.Combine(folder.Root, Pool, installId.ToString());
        var there = await progress.RunAsync(() =>
        {
            Directory.CreateDirectory(root);
            var found = new HashSet<StoredPicture>();
            foreach (var part in new DirectoryInfo(root).EnumerateDirectories("??"))
                foreach (var file in part.EnumerateFiles())
                {
                    progress.Step();
                    if (PictureName.Sha256Of($"{part.Name}/{file.Name}") is { } sha256) found.Add(new StoredPicture(sha256, file.Length));
                    // Zostaje po przerwanej kopii.
                    else if (file.Extension == ".tmp") file.Delete();
                }

            return found;
        }, cancellationToken);

        var missing = new System.Collections.Concurrent.ConcurrentBag<StoredPicture>();
        var needed = pictures.Where(picture => !there.Contains(picture)).ToList();
        if (await progress.RunAsync(folder.Space, cancellationToken) is { } space && space.Free < needed.Sum(picture => picture.Bytes)) throw new BackupException("disk_full");
        await Parallel.ForEachAsync(needed, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken }, async (picture, token) =>
        {
            byte[]? data;
            try
            {
                data = await store.ReadAsync(PictureName.Of(picture.Sha256), token);
            }
            catch (PictureStoreException exception) when (exception.Code == "denied")
            {
                data = null;
            }

            if (data is null || PictureName.Hash(data) != picture.Sha256)
            {
                missing.Add(picture);
                return;
            }

            await progress.RunAsync(() => Write(Path.Combine(root, PictureName.Of(picture.Sha256)), data), token);
        });
        if (!missing.IsEmpty) logger.LogWarning("W magazynie nie ma {Count} obrazków z listy, więc nie ma ich też w kopii", missing.Count);
        return [.. missing];
    }

    private static void Write(string target, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var work = Path.Combine(Path.GetDirectoryName(target)!, $".{Guid.NewGuid():N}.tmp");
        using (var stream = new FileStream(work, FileMode.CreateNew))
        {
            stream.Write(data);
            stream.Flush(true);
        }

        if (!File.ReadAllBytes(work).AsSpan().SequenceEqual(data)) throw new IOException("Zapisany obrazek ma inną treść");
        File.Move(work, target, true);
    }

    /// <summary>Usuwa obrazki, których nie ma na liście żadnej kopii, także robionej właśnie, przeniesionej ręcznie albo z backup.sh.</summary>
    public async Task<int> PruneAsync(Guid installId, Progress progress, CancellationToken cancellationToken) => await progress.RunAsync(() =>
    {
        var root = Path.Combine(folder.Root, Pool, installId.ToString());
        if (!Directory.Exists(root)) return 0;
        var needed = new HashSet<string>();
        foreach (var copy in Directory.EnumerateDirectories(folder.Root))
        {
            var list = Path.Combine(copy, ListFile);
            if (!File.Exists(list)) continue;
            foreach (var line in File.ReadLines(list))
                if (line.Length > 66) needed.Add(line[66..]);
            progress.Step();
        }

        // Bez ani jednej listy coś jest nie tak, więc niczego nie usuwamy.
        if (needed.Count == 0) return 0;
        var removed = 0;
        foreach (var part in new DirectoryInfo(root).EnumerateDirectories("??"))
            foreach (var file in part.EnumerateFiles())
            {
                progress.Step();
                if (PictureName.Sha256Of($"{part.Name}/{file.Name}") is not { } sha256 || needed.Contains(PathOf(installId, sha256))) continue;
                file.Delete();
                removed++;
            }

        return removed;
    }, cancellationToken);

    private async Task CheckStoreAsync(Guid installId, CancellationToken cancellationToken)
    {
        var marker = await store.ReadAsync(PictureName.Marker, cancellationToken);
        if (marker is null || Encoding.UTF8.GetString(marker).Trim() != installId.ToString()) throw new PictureStoreException("missing", "To nie jest magazyn obrazków tego portalu");
    }

    /// <summary>
    /// Zabiera obrazki do kopii zapisanej w folderze o tej nazwie. Kopia z panelu i z backup.sh robią to tak samo i nigdy naraz: blokada jest w bazie, bo na udziale sieciowym blokady zawodzą.
    /// Zwraca liczbę obrazków na liście i liczbę brakujących. Gdy magazyn nie działa, brakuje wszystkich, których nie ma jeszcze w poprzednich kopiach.
    /// </summary>
    public async Task<(int Count, int Missing)> AddAsync(string copyFolder, Guid installId, Progress progress, CancellationToken cancellationToken)
    {
        await using var gate = await LockAsync(progress, cancellationToken);
        var pictures = await ListAsync(cancellationToken);
        // Lista jest pierwsza, żeby sprzątanie obok nie usunęło tego, co ta kopia zaraz zabierze.
        await progress.RunAsync(() => File.WriteAllText(Path.Combine(copyFolder, ListFile), Lines(installId, pictures)), cancellationToken);
        IReadOnlyCollection<StoredPicture> missing;
        try
        {
            missing = await CopyAsync(installId, pictures, progress, cancellationToken);
        }
        catch (PictureStoreException exception)
        {
            logger.LogError("Kopia nie zabrała nowych obrazków, bo magazyn nie działa: {Message}", exception.Message);
            missing = await progress.RunAsync(() => pictures.Where(picture =>
            {
                progress.Step();
                return !File.Exists(Path.Combine(folder.Root, PathOf(installId, picture.Sha256)));
            }).ToList(), cancellationToken);
        }

        // Na liście zostaje tylko to, co naprawdę jest w kopii.
        if (missing.Count > 0) await progress.RunAsync(() => File.WriteAllText(Path.Combine(copyFolder, ListFile), Lines(installId, pictures.Except(missing))), cancellationToken);
        return (pictures.Count - missing.Count, missing.Count);
    }

    public async Task<Gate> LockAsync(Progress progress, CancellationToken cancellationToken)
    {
        var connection = await database.OpenConnectionAsync(cancellationToken);
        while (true)
        {
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(7311592054)", connection);
            if (await command.ExecuteScalarAsync(cancellationToken) is true) return new Gate(connection);
            // Druga kopia właśnie pracuje i sama pilnuje swojego czasu.
            progress.Step();
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
        }
    }

    public sealed class Gate(NpgsqlConnection connection) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            // Wprost, bo samo oddanie połączenia do puli blokady nie zwalnia.
            await using (var command = new NpgsqlCommand("SELECT pg_advisory_unlock(7311592054)", connection)) await command.ExecuteNonQueryAsync();
            await connection.DisposeAsync();
        }
    }
}
