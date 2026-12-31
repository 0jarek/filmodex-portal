using System.Text.Json;
using System.Text.RegularExpressions;

namespace Filmodex.Backup;

/// <summary>Kopia zrobiona przez portal. Kopie z backup.sh nie mają pliku portal.json, więc portal ich nie liczy i nie usuwa.</summary>
public sealed record Copy(string Name, DateTimeOffset MadeAt, long Bytes, int? Pictures, int? PicturesMissing);

/// <param name="Pictures">Null w kopiach sprzed wyprowadzenia obrazków z bazy.</param>
internal sealed record CopyInfo(Guid InstallId, DateTimeOffset MadeAt, string Kind, int? Pictures = null, int? PicturesMissing = null);

/// <summary>Folder na kopie, zawsze pod /backup. Może to być zwykły folder, inny dysk albo udział sieciowy.</summary>
public sealed partial class BackupFolder(string root)
{
    public const string InfoFile = "portal.json";
    public const string WorkPrefix = ".w-trakcie-";
    private const string MarkerFile = ".filmodex-kopie";

    public string Root => root;

    /// <summary>
    /// Znacznik odróżnia właściwy folder od pustego punktu montowania po odłączonym dysku.
    /// Zapisuje go tylko potwierdzenie administratora, nigdy sam harmonogram.
    /// </summary>
    public (string Status, Guid? FolderId) Check(Guid? folderId, bool accept)
    {
        try
        {
            var found = ReadMarker();
            if (accept)
            {
                Probe();
                if (found is null) File.WriteAllText(Path.Combine(root, MarkerFile), (found = Guid.NewGuid()).ToString());
                return ("ok", found);
            }

            if (folderId is null)
            {
                Probe();
                return ("unconfirmed", null);
            }

            return (found is null ? "missing" : found == folderId ? "ok" : "changed", folderId);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            // Po odłączeniu dysku często zostaje pusty folder należący do kogoś innego.
            return (folderId is not null && !accept ? "missing" : "readonly", folderId);
        }
    }

    /// <summary>Sprawdza zapis, zanim zacznie się długa praca.</summary>
    public void Probe()
    {
        var file = Path.Combine(root, ".proba-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(file, "x");
        File.Delete(file);
    }

    public (long Free, long Total)? Space()
    {
        try
        {
            var drive = new DriveInfo(root);
            return (drive.AvailableFreeSpace, drive.TotalSize);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>Gotowe kopie tej instalacji portalu.</summary>
    public IReadOnlyList<Copy> Copies(Guid installId) =>
    [
        .. from path in Directory.EnumerateDirectories(root)
           let name = Path.GetFileName(path)
           where CopyName().IsMatch(name) && File.Exists(Path.Combine(path, "SHA256SUMS"))
           let info = ReadInfo(path)
           where info?.InstallId == installId
           select new Copy(name, info.MadeAt, new DirectoryInfo(path).EnumerateFiles().Sum(file => file.Length), info.Pictures, info.PicturesMissing),
    ];

    /// <summary>Usuwa niedokończone kopie po przerwanej pracy, tylko własne.</summary>
    public void DeleteUnfinished(Guid installId)
    {
        foreach (var path in Directory.EnumerateDirectories(root, WorkPrefix + "*"))
            if (ReadInfo(path)?.InstallId == installId) Directory.Delete(path, true);
    }

    /// <summary>Usuwa kopię. Najpierw zmienia jej nazwę, więc przerwane usuwanie nie zostawi kopii bez części plików.</summary>
    public void Delete(Copy copy)
    {
        var work = Path.Combine(root, WorkPrefix + copy.Name);
        Directory.Move(Path.Combine(root, copy.Name), work);
        Directory.Delete(work, true);
    }

    private Guid? ReadMarker()
    {
        try
        {
            return Guid.TryParse(File.ReadAllText(Path.Combine(root, MarkerFile)), out var id) ? id : null;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static CopyInfo? ReadInfo(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<CopyInfo>(File.ReadAllText(Path.Combine(path, InfoFile)), JsonSerializerOptions.Web);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    [GeneratedRegex("^filmodex-[0-9]{8}-[0-9]{6}$")]
    private static partial Regex CopyName();
}
