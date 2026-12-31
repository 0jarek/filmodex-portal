namespace Filmodex.Backup;

/// <summary>Rozpoznaje, czy dwa miejsca są na tym samym dysku. W razie wątpliwości odpowiada, że nie wiadomo, czyli false.</summary>
public static class Disks
{
    /// <summary>Numer urządzenia (np. 8:1), na którym leży ścieżka, według /proc/self/mountinfo.</summary>
    public static string? DeviceOf(string path, string mountInfo) =>
        (from line in mountInfo.Split('\n')
         let fields = line.Split(' ')
         where fields.Length > 5
         let mount = fields[4]
         where path == mount || path.StartsWith(mount.TrimEnd('/') + "/", StringComparison.Ordinal)
         orderby mount.Length descending
         select fields[2]).FirstOrDefault();

    public static bool Same(string? first, string? second, string sys = "/sys/dev/block")
    {
        if (string.IsNullOrEmpty(first) || string.IsNullOrEmpty(second)) return false;
        if (first == second) return true;
        try
        {
            return Physical(Path.Combine(sys, first)).Overlaps(Physical(Path.Combine(sys, second)));
        }
        catch (IOException)
        {
            return false;
        }
    }

    // Partycja należy do dysku, a wolumin LVM albo szyfrowany do dysków pod spodem.
    private static HashSet<string> Physical(string link)
    {
        if (!Directory.Exists(link)) return [];
        var path = Directory.ResolveLinkTarget(link, true)?.FullName ?? link;
        if (File.Exists(Path.Combine(path, "partition"))) path = Path.GetDirectoryName(path)!;
        var slaves = Path.Combine(path, "slaves");
        var below = Directory.Exists(slaves) ? Directory.GetDirectories(slaves) : [];
        return below.Length == 0 ? [path] : [.. below.SelectMany(Physical)];
    }
}
