namespace Filmodex.Api.Tidy;

/// <param name="Role">best: najlepszy, extra: nadmiarowy, version: różni się czymś od najlepszego, więc to nie zwykły duplikat.</param>
/// <param name="Differences">Czym różni się od najlepszego: episodes, edition, runtime, resolution, audio, subtitles, library, unknown.</param>
public sealed record RankedFile(TidyFile File, string Role, string[] Differences);

/// <summary>Pliki tego samego filmu albo odcinka na jednym serwerze, od najlepszego.</summary>
/// <param name="Reasons">W czym najlepszy wygrywa z następnym: resolution, hdr, polish, channels, subtitles, picture. Puste, gdy cechy są takie same.</param>
public sealed record DuplicateGroup(int? Season, int? From, int? To, DateOnly? Date, string? Title, RankedFile[] Files, string[] Reasons)
{
    public int Extra => Files.Count(file => file.Role == "extra");
    public long ExtraBytes => Files.Where(file => file.Role == "extra").Sum(file => file.File.Size ?? 0);
}

/// <summary>Ten sam film albo odcinek więcej niż raz na tym samym serwerze.</summary>
public static class Duplicates
{
    private static readonly string?[] Qualities = [null, "SD", "720p", "1080p", "1440p", "4K"];

    private static readonly (string Name, Func<TidyFile, double> Value)[] Factors =
    [
        ("resolution", file => Array.IndexOf(Qualities, file.Quality)),
        ("hdr", file => file.IsHdr ? 1 : 0),
        ("polish", file => file.Audio.Contains("pol") ? 2 : file.Subtitles.Contains("pol") ? 1 : 0),
        ("channels", file => file.Channels),
        ("subtitles", file => file.Subtitles.Length),
        // Kilka obciętych linii obrazu to za mało, żeby plik nazwać lepszym.
        ("picture", file => Math.Round(file.Lines / 40)),
    ];

    /// <param name="files">Pliki jednego tytułu z jednego serwera.</param>
    public static DuplicateGroup[] Find(IReadOnlyList<TidyFile> files) =>
        files.Count < 2 ? [] : [.. Same(files).Where(same => same.Count > 1).Select(Group).OrderBy(group => group.Season is null).ThenBy(group => group.Season == 0).ThenBy(group => group.Season).ThenBy(group => group.From).ThenBy(group => group.Date)];

    private static IEnumerable<List<TidyFile>> Same(IReadOnlyList<TidyFile> files)
    {
        if (!files[0].IsEpisode)
        {
            yield return [.. files];
            yield break;
        }

        // Plik z odcinkami 1-2 dotyczy obu, więc jest w jednej grupie z ich osobnymi plikami.
        foreach (var season in files.Where(file => file.Number is not null).GroupBy(file => file.Season))
        {
            List<TidyFile> group = [];
            var last = -1;
            foreach (var file in season.OrderBy(file => file.Number).ThenByDescending(file => file.Last))
            {
                if (group.Count > 0 && file.Number > last)
                {
                    yield return group;
                    group = [];
                }

                group.Add(file);
                last = Math.Max(last, file.Last);
            }

            yield return group;
        }

        // Bez numeru odcinek wskazuje data. Różne tytuły z jednego dnia to różne odcinki, a plik bez daty i numeru może być czymkolwiek.
        foreach (var day in files.Where(file => file is { Number: null, Date: not null }).GroupBy(file => (file.Season, file.Date)))
        {
            if (day.Select(file => file.Title).Where(title => title is not null).Distinct().Count() < 2) yield return [.. day];
            else
                foreach (var title in day.Where(file => file.Title is not null).GroupBy(file => file.Title)) yield return [.. title];
        }
    }

    private static DuplicateGroup Group(List<TidyFile> files)
    {
        IOrderedEnumerable<TidyFile> ordered = files.OrderByDescending(Factors[0].Value);
        foreach (var factor in Factors.Skip(1)) ordered = ordered.ThenByDescending(factor.Value);
        var ranked = ordered.ThenBy(file => file.CopyId, StringComparer.Ordinal).ToList();
        return new DuplicateGroup(ranked[0].Season, files.Min(file => file.Number), files[0].Number is null ? null : files.Max(file => file.Last), files.Select(file => file.Date).FirstOrDefault(date => date is not null),
            files.Select(file => file.Title).FirstOrDefault(title => title is not null),
            [.. ranked.Select((file, place) => new RankedFile(file, place == 0 ? "best" : ranked.Take(place).Any(better => Differences(better, file).Length == 0) ? "extra" : "version", place == 0 ? [] : Differences(ranked[0], file)))],
            // Liczba linii mówi coś nowego tylko przy tej samej rozdzielczości.
            [.. Factors.Where(factor => factor.Value(ranked[0]) > factor.Value(ranked[1]) && (factor.Name != "picture" || ranked[0].Quality == ranked[1].Quality)).Select(factor => factor.Name)]);
    }

    public static string[] Differences(TidyFile one, TidyFile two)
    {
        List<string> found = [];
        if ((one.Number, one.Last) != (two.Number, two.Last)) found.Add("episodes");
        if (!string.Equals(one.Edition, two.Edition, StringComparison.OrdinalIgnoreCase)) found.Add("edition");
        // Inna długość to zwykle inna wersja, na przykład reżyserska. Napisy końcowe potrafią zmienić wynik o minutę lub dwie.
        if (one.Runtime is { } first && two.Runtime is { } second && Math.Abs(first - second) is var apart && apart >= 3 && apart * 50 >= Math.Max(first, second)) found.Add("runtime");
        if (!one.HasData || !two.HasData) found.Add("unknown");
        else
        {
            if (one.Quality is not null && two.Quality is not null && one.Quality == "4K" != (two.Quality == "4K")) found.Add("resolution");
            if (!one.Audio.SequenceEqual(two.Audio)) found.Add("audio");
            if (!one.Subtitles.SequenceEqual(two.Subtitles)) found.Add("subtitles");
        }

        // Plik, który należy do dwóch bibliotek, przychodzi dwa razy. Usunięcie „duplikatu” skasowałoby jedyny plik.
        if (found.Count == 0 && one.Library != two.Library && Factors.All(factor => factor.Value(one).Equals(factor.Value(two))) && one.Codec == two.Codec && one.Range == two.Range) found.Add("library");
        return [.. found];
    }
}
