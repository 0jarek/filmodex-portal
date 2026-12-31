namespace Filmodex.Pictures;

/// <summary>
/// Obrazki w folderze, także na udziale sieciowym. Zawieszony udział zatrzymuje wątek na zawsze i nie da się tego przerwać,
/// dlatego wszystko robi kilka własnych wątków, a reszta programu czeka najwyżej kilka sekund.
/// </summary>
public sealed class FolderStore(string root, TimeSpan? patience = null) : IPictureStore
{
    private static readonly TimeSpan ListPatience = TimeSpan.FromMinutes(10);
    private readonly WorkLane _lane = new("obrazki", 8, patience ?? TimeSpan.FromSeconds(4));

    public string Kind => "folder";

    public Task<byte[]?> ReadAsync(string name, CancellationToken cancellationToken) => DoAsync(() =>
    {
        try
        {
            return File.ReadAllBytes(At(name));
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }, cancellationToken);

    public Task WriteAsync(string name, byte[] data, CancellationToken cancellationToken) => DoAsync(() =>
    {
        var target = At(name);
        var folder = Path.GetDirectoryName(target)!;
        const UnixFileMode mine = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
        // Czytać może też grupa, bo kopie robi osobny kontener z innym użytkownikiem.
        if (folder != root && !OperatingSystem.IsWindows()) Directory.CreateDirectory(folder, mine | UnixFileMode.UserExecute | UnixFileMode.GroupExecute);
        var work = Path.Combine(folder, $".{Guid.NewGuid():N}.tmp");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = mine;
            using (var stream = new FileStream(work, options))
            {
                stream.Write(data);
                stream.Flush(true);
            }

            File.Move(work, target, true);
        }
        catch
        {
            TryDelete(work);
            throw;
        }

        return true;
    }, cancellationToken);

    public Task DeleteAsync(string name, CancellationToken cancellationToken) => DoAsync(() =>
    {
        try
        {
            File.Delete(At(name));
        }
        catch (DirectoryNotFoundException)
        {
        }

        return true;
    }, cancellationToken);

    public async Task<List<StoredPicture>> ListAsync(CancellationToken cancellationToken)
    {
        // Na osobnym wątku, bo lista z udziału sieciowego może trwać minutami.
        using var lane = new WorkLane("lista obrazków", 1, ListPatience);
        return await GuardAsync(() => lane.RunAsync(() =>
        {
            var found = new List<StoredPicture>();
            foreach (var folder in new DirectoryInfo(root).EnumerateDirectories("??"))
                foreach (var file in folder.EnumerateFiles())
                    if (PictureName.Sha256Of($"{folder.Name}/{file.Name}") is { } sha256) found.Add(new StoredPicture(sha256, file.Length));
                    // Zostaje po zapisie przerwanym wyłączeniem prądu.
                    else if (file.Extension == ".tmp" && file.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)) TryDelete(file.FullName);
            return found;
        }, cancellationToken));
    }

    private string At(string name) => Path.Combine(root, name);

    private Task<T> DoAsync<T>(Func<T> work, CancellationToken cancellationToken) => GuardAsync(() => _lane.RunAsync(work, cancellationToken));

    private async Task<T> GuardAsync<T>(Func<Task<T>> work)
    {
        try
        {
            return await work();
        }
        catch (TimeoutException exception)
        {
            throw new PictureStoreException("unavailable", $"Folder obrazków {root} nie odpowiada.", exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new PictureStoreException("denied", $"Brak praw do folderu obrazków {root}: {exception.Message}", exception);
        }
        catch (IOException exception)
        {
            // ENOSPC i EDQUOT.
            var full = !OperatingSystem.IsWindows() && exception.HResult is 28 or 122;
            throw new PictureStoreException(full ? "full" : "unavailable", $"Folder obrazków {root}: {exception.Message}", exception);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    public void Dispose() => _lane.Dispose();
}
