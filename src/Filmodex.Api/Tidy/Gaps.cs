using Filmodex.Api.Movies;

namespace Filmodex.Api.Tidy;

/// <summary>To, po czym poznajemy odcinek w pliku.</summary>
/// <param name="Order">Kolejność odcinków ustawiona w serialu na serwerze.</param>
public readonly record struct FileNumbers(int? Season, int? Number, int? NumberEnd, DateOnly? Date, string? Order)
{
    /// <summary>Granica 100 odcinków chroni przed błędnym numerem końca, tak samo jak w bazie (copy_parts).</summary>
    public int Last => NumberEnd is { } end && end > Number ? Math.Min(end, Number.Value + 99) : Number ?? -1;
}

/// <summary>Plik filmu albo odcinka na jednym serwerze.</summary>
/// <param name="Order">Kolejność odcinków ustawiona w serialu na serwerze.</param>
/// <param name="AudioUnnamed">Jest ścieżka bez podanego języka.</param>
public sealed record TidyFile(
    Guid Server, string CopyId, Guid Library, Guid Media, bool IsEpisode, int? Season, int? Number, int? NumberEnd, DateOnly? Date, string? Title, string? Order,
    double Lines, string? Quality, string? Range, string? Codec, string? Edition, string[] Audio, string[] Subtitles, bool AudioUnnamed, bool SubtitlesUnnamed, int Channels, int? Runtime)
{
    public FileNumbers Numbers => new(Season, Number, NumberEnd, Date, Order);

    public int Last => Numbers.Last;

    public int? Width { get; init; }
    public int? Height { get; init; }
    public int AudioCount { get; init; }
    public int SubtitleCount { get; init; }
    public string[] AudioCodecs { get; init; } = [];
    public string[] SubtitleCodecs { get; init; } = [];

    // Dane o samym pliku, od pluginu 0.7.0. Null: nie wiadomo.
    /// <summary>W bajtach.</summary>
    public long? Size { get; init; }
    /// <summary>W sekundach, z odczytu pliku.</summary>
    public int? Duration { get; init; }
    public long? Bitrate { get; init; }
    public long? VideoBitrate { get; init; }
    public string? Container { get; init; }
    public double? FrameRate { get; init; }
    public int? BitDepth { get; init; }
    public bool? HasVideo { get; init; }
    /// <summary>Plugin przysyła dane o plikach.</summary>
    public bool FileSent { get; init; }

    /// <summary>Język opisu na serwerze.</summary>
    public string? Language { get; init; }
    public DateTime? AddedAt { get; init; }
    public DateTime ChangedAt { get; init; }

    /// <summary>Ile odcinków jest w pliku.</summary>
    public int Parts => Number is { } first ? Last - first + 1 : 1;

    /// <summary>Bity na sekundę całego pliku.</summary>
    public double? Rate => Bitrate ?? (Size > 0 && Duration > 0 ? Size * 8.0 / Duration : null);

    /// <summary>Megabajty na minutę.</summary>
    public double? PerMinute => Size is { } size && Duration > 0 ? size / 1e6 / (Duration / 60.0) : Rate * 60 / 8e6;

    /// <summary>Jellyfin odczytał ten plik, więc brak ścieżki dźwięku znaczy, że jej nie ma.</summary>
    public bool IsRead => Duration is not null || HasVideo is not null || Container is not null || VideoBitrate is not null;

    public bool HasData => Quality is not null || Audio.Length > 0 || AudioUnnamed;

    public bool HasAudioData => Audio.Length > 0 || AudioUnnamed;

    public bool IsHdr => Range is not null and not "SDR" and not "DOVIWithSDR";
}

/// <summary>Co portal wie o tytule pliku.</summary>
/// <param name="Runtime">Długość filmu z TMDB w minutach.</param>
/// <param name="Genres">Klucze gatunków.</param>
/// <param name="MissingIds">Których identyfikatorów brakuje. Film nie potrzebuje ID z TVDB.</param>
public sealed record TitleFacts(int? Year, string[] Genres, string[] Countries, string[] MissingIds, int? Runtime);

/// <summary>Sezon według TMDB. Null w <paramref name="Aired"/>: nie wiadomo, ile odcinków już wyszło.</summary>
public sealed record TmdbSeason(int Number, int Episodes, int? Aired);

/// <param name="Kind">whole: brak całego sezonu, latest: najnowszy sezon bez ostatnich odcinków, gap: brak innych odcinków, specials: odcinki specjalne.</param>
/// <param name="Aired">Ile odcinków sezonu już wyemitowano.</param>
/// <param name="Missing">Zakresy numerów. Puste, gdy TMDB podaje tylko liczbę.</param>
public sealed record SeasonGap(int Season, string Kind, int Aired, int Count, int[][] Missing, int First, int Last);

/// <param name="State">missing, complete, different (numeracja się nie zgadza) albo unknown.</param>
/// <param name="Basis">tvdb: lista odcinków, tmdb: same liczby. Null, gdy nie ma z czym porównać.</param>
/// <param name="Unplaced">Pliki bez numeru, których data też niczego nie wskazuje. Mogą być wśród brakujących.</param>
/// <param name="Total">Ile odcinków ma cały serial według TMDB, gdy tylko tyle wiadomo.</param>
public sealed record SeriesGaps(string State, string? Basis, SeasonGap[] Seasons, int Unplaced, int Owned, int? Total = null)
{
    public int Count => Seasons.Sum(season => season.Count);
}

/// <summary>Których wyemitowanych odcinków nie ma na serwerze. Lepiej powiedzieć „nie wiadomo” niż wymyślić braki.</summary>
public static class Gaps
{
    /// <param name="known">Lista z TVDB, razem z odcinkami specjalnymi i zapowiedzianymi.</param>
    /// <param name="listed">Sezony z TMDB. Null, gdy jeszcze nie przyszły.</param>
    /// <param name="total">Liczba odcinków z TMDB, bez specjalnych.</param>
    /// <param name="today">Odcinek z dzisiejszą datą jeszcze nie jest brakiem, bo gdzie indziej mógł dopiero wyjść.</param>
    public static SeriesGaps Judge(IReadOnlyList<FileNumbers> files, IReadOnlyList<KnownEpisode> known, IReadOnlyList<TmdbSeason>? listed, int? total, DateOnly today, bool specials)
    {
        // Programy codzienne mają samą datę. Numer dostają tylko wtedy, gdy tego dnia był dokładnie jeden odcinek.
        var byDate = known.Where(episode => episode is { Season: > 0, AirDate: not null }).GroupBy(episode => episode.AirDate!.Value).Where(day => day.Count() == 1).ToDictionary(day => day.Key, day => day.Single());
        HashSet<(int Season, int Number)> owned = [];
        var unplaced = 0;
        foreach (var file in files)
        {
            if (file is { Season: { } season, Number: { } first })
            {
                for (var number = first; number <= file.Last; number++) owned.Add((season, number));
            }
            else if (file is { Number: null, Date: { } date } && byDate.TryGetValue(date, out var match) && (file.Season ?? match.Season) == match.Season) owned.Add((match.Season, match.Number));
            else if (file.Season != 0) unplaced++;
        }

        var regular = owned.Where(part => part.Season > 0).ToList();
        SeriesGaps Result(string state, string? basis, params SeasonGap[] seasons) => new(state, basis, seasons, unplaced, regular.Count);
        var usual = files.All(file => file.Order is null or "aired" or "official" or "default");

        var aired = known.Where(episode => episode.AirDate < today && (specials || episode.Season > 0)).ToList();
        if (known.Any(episode => episode.Season > 0))
        {
            if (!usual) return Result("different", "tvdb");
            // Nic nie wyszło albo lista nie ma dat. Tak samo, gdy żadnego pliku nie da się przypisać do odcinka.
            if (aired.Count == 0 || regular.Count == 0 && unplaced > 0) return Result("unknown", "tvdb");
            var numbers = known.Select(episode => (episode.Season, episode.Number)).ToHashSet();
            var seasons = Seasons([.. aired.GroupBy(episode => episode.Season).Select(season => (season.Key, season.Select(episode => episode.Number).Order().ToArray()))], owned);
            return Misplaced(regular.Count, regular.Count(part => !numbers.Contains(part)), seasons) || seasons.Length > 0 && Shuffled(files, known, byDate)
                ? Result("different", "tvdb") : Result(seasons.Length > 0 ? "missing" : "complete", "tvdb", seasons);
        }

        if (listed is { Count: > 0 })
        {
            if (!usual) return Result("different", "tmdb");
            if (listed.All(season => season.Aired is null) || listed.Sum(season => season.Aired ?? 0) == 0 || regular.Count == 0 && unplaced > 0) return Result("unknown", "tmdb") with { Total = total };
            var sizes = listed.ToDictionary(season => season.Number, season => season.Episodes);
            // TMDB daje tu tylko liczby, więc numerów brakujących odcinków nie podajemy.
            var seasons = Seasons([.. listed.Where(season => season.Aired > 0).Select(season => (season.Number, Enumerable.Range(1, season.Aired!.Value).ToArray()))], owned)
                .Select(season => season with { Missing = [] }).ToArray();
            return Misplaced(regular.Count, regular.Count(part => part.Number > sizes.GetValueOrDefault(part.Season)), seasons)
                ? Result("different", "tmdb") : Result(seasons.Length > 0 ? "missing" : listed.Any(season => season.Aired is null) ? "unknown" : "complete", "tmdb", seasons);
        }

        if (total is not > 0) return Result("unknown", null);
        // Sama suma nie mówi, ile odcinków już wyszło, więc mniejsza liczba na serwerze jeszcze nic nie znaczy.
        return Result(usual && regular.Count >= total ? "complete" : "unknown", "tmdb") with { Total = total };
    }

    private static SeasonGap[] Seasons((int Season, int[] Numbers)[] aired, HashSet<(int, int)> owned)
    {
        List<SeasonGap> gaps = [];
        var newest = aired.Max(season => season.Season);
        foreach (var (season, numbers) in aired.OrderBy(season => season.Season == 0).ThenBy(season => season.Season))
        {
            var missing = numbers.Where(number => !owned.Contains((season, number))).ToArray();
            if (missing.Length == 0) continue;
            var here = numbers.Except(missing).ToArray();
            var kind = season == 0 ? "specials" : here.Length == 0 ? "whole" : season == newest && missing[0] > here[^1] ? "latest" : "gap";
            gaps.Add(new SeasonGap(season, kind, numbers.Length, missing.Length, Ranges(missing), numbers[0], numbers[^1]));
        }

        return [.. gaps];
    }

    /// <summary>
    /// Czy numery z serwera wyraźnie nie pasują. Kilka odcinków spoza listy to zwykle nowości, ale gdy jednocześnie innych brakuje, to pewnie te same odcinki pod innym numerem.
    /// </summary>
    private static bool Misplaced(int all, int outside, SeasonGap[] missing) =>
        outside * 2 > all || missing.Any(season => season.Season > 0) && outside >= 2 && outside * 5 >= all;

    /// <summary>Numery są te same, ale daty wskazują inne odcinki, na przykład przy kolejności z płyt DVD.</summary>
    private static bool Shuffled(IReadOnlyList<FileNumbers> files, IReadOnlyList<KnownEpisode> known, Dictionary<DateOnly, KnownEpisode> byDate)
    {
        var dates = known.Where(episode => episode is { Season: > 0, AirDate: not null }).ToDictionary(episode => (episode.Season, episode.Number), episode => episode.AirDate!.Value);
        var (checkedFiles, moved) = (0, 0);
        foreach (var file in files)
        {
            if (file is not { Season: { } season, Number: { } number, Date: { } date } || !dates.TryGetValue((season, number), out var expected)) continue;
            checkedFiles++;
            // Dzień różnicy to strefa czasowa albo kraj emisji.
            if (Math.Abs(date.DayNumber - expected.DayNumber) > 2 && byDate.TryGetValue(date, out var other) && (other.Season, other.Number) != (season, number)) moved++;
        }

        return moved >= 2 && moved * 5 >= checkedFiles;
    }

    /// <summary>3, 7, 8, 9 to [3, 3] i [7, 9].</summary>
    public static int[][] Ranges(IEnumerable<int> numbers)
    {
        List<int[]> ranges = [];
        foreach (var number in numbers.Distinct().Order())
        {
            if (ranges.Count > 0 && ranges[^1][1] == number - 1) ranges[^1][1] = number;
            else ranges.Add([number, number]);
        }

        return [.. ranges];
    }

    public static string Text(int[][] ranges) => string.Join(", ", ranges.Select(range => range[0] == range[1] ? $"{range[0]}" : range[1] == range[0] + 1 ? $"{range[0]}, {range[1]}" : $"{range[0]}–{range[1]}"));
}
