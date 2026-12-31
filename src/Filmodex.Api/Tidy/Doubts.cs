namespace Filmodex.Api.Tidy;

/// <summary>Progi jednego serwera. Te same wartości domyślne ma tabela availability.tidy_settings.</summary>
/// <param name="ShortPercent">Film krótszy niż tyle procent czasu z TMDB budzi podejrzenie.</param>
/// <param name="LongPercent">Dłuższy niż tyle procent.</param>
/// <param name="LowPercent">Przepływność obrazu poniżej tylu procent typowej dla tej rozdzielczości i kodeka.</param>
/// <param name="HighPercent">Powyżej tylu procent typowej.</param>
/// <param name="ShortMovie">Od ilu minut plik może być filmem, gdy TMDB nie podaje czasu.</param>
public sealed record DoubtLimits(int ShortPercent = 75, int LongPercent = 150, int LowPercent = 12, int HighPercent = 1000, int ShortMovie = 20)
{
    public bool IsValid => ShortPercent is >= 10 and <= 95 && LongPercent is >= 110 and <= 1000 && LowPercent is >= 1 and <= 90 && HighPercent is >= 150 and <= 10_000 && ShortMovie is >= 1 and <= 120;
}

/// <summary>Jeden powód podejrzenia z liczbami do wyjaśnienia.</summary>
/// <param name="Sure">Prawie na pewno błędny. W przeciwnym razie: warto sprawdzić.</param>
/// <param name="Value">Co ma plik: minuty albo megabity na sekundę.</param>
/// <param name="Other">Z czym to porównano.</param>
/// <param name="Basis">Skąd jest porównanie: tmdb, tvdb, season albo typical.</param>
/// <param name="Twin">Plik innego tytułu o tym samym rozmiarze i długości.</param>
public sealed record Doubt(string Reason, bool Sure, double? Value = null, double? Other = null, string? Basis = null, TidyFile? Twin = null);

/// <summary>
/// Pliki, które wyglądają na uszkodzone albo źle podpisane. Portal zna tylko liczby z Jellyfina, a Jellyfin podaje dla uciętego pliku
/// długość całego filmu, dlatego ucięcie zdradza przepływność, a nie czas.
/// </summary>
public static class Doubts
{
    public static readonly string[] Reasons = ["empty", "unread", "noVideo", "noAudio", "zero", "short", "long", "tiny", "cut", "low", "high", "twin"];

    /// <summary>Tyle plików musi mieć sezon, żeby było z czym porównywać.</summary>
    private const int EnoughFiles = 5;

    /// <summary>Świeżo dodany plik może jeszcze czekać na zbadanie przez Jellyfina.</summary>
    private static readonly TimeSpan Grace = TimeSpan.FromDays(1);

    private readonly record struct Season(double? Minutes, Dictionary<(string?, string?), double> Rates);

    /// <param name="titles">Czas z TMDB i gatunki.</param>
    /// <param name="episodes">Czas odcinków z TVDB.</param>
    public static Dictionary<TidyFile, Doubt[]> Find(IReadOnlyCollection<TidyFile> files, IReadOnlyDictionary<Guid, TitleFacts> titles, IReadOnlyDictionary<(Guid Media, int Season, int Number), int> episodes,
        Func<Guid, DoubtLimits> limits, DateTime now)
    {
        var seasons = files.Where(file => file is { IsEpisode: true, Season: > 0 }).GroupBy(file => (file.Server, file.Media, file.Season!.Value)).Where(season => season.Skip(EnoughFiles - 1).Any())
            .ToDictionary(season => season.Key, season => new Season(
                season.Where(file => file.Duration > 0).Select(file => file.Duration!.Value / 60.0 / file.Parts).ToList() is { Count: >= EnoughFiles } lengths ? Median(lengths) : null,
                season.Where(file => file.Rate is > 0).GroupBy(file => (file.Quality, file.Codec)).Where(same => same.Skip(EnoughFiles - 1).Any()).ToDictionary(same => same.Key, same => Median([.. same.Select(file => file.Rate!.Value)]))));
        // Ten sam rozmiar co do bajtu i ta sama długość to ten sam plik.
        var twins = files.Where(file => file is { Size: >= 1_000_000, Duration: > 0 }).GroupBy(file => (file.Server, file.Size, file.Duration)).Where(same => same.Skip(1).Any())
            .SelectMany(same => same.Select(file => (file, Twin: same.FirstOrDefault(other => !SamePart(file, other))))).Where(pair => pair.Twin is not null).ToDictionary(pair => pair.file, pair => pair.Twin!, (IEqualityComparer<TidyFile>)ReferenceEqualityComparer.Instance);
        // Ten sam obiekt, a nie taka sama treść: rekord ma kilkadziesiąt pól i liczenie ich skrótu trwałoby najdłużej.
        Dictionary<TidyFile, Doubt[]> found = new(ReferenceEqualityComparer.Instance);
        foreach (var file in files)
        {
            var season = file is { IsEpisode: true, Season: { } number } ? seasons.GetValueOrDefault((file.Server, file.Media, number)) : default;
            var doubts = Judge(file, titles.GetValueOrDefault(file.Media), Expected(file, episodes), season, limits(file.Server), now).ToList();
            if (twins.TryGetValue(file, out var twin)) doubts.Add(new Doubt("twin", false, Twin: twin));
            if (doubts.Count > 0) found[file] = [.. doubts.OrderByDescending(doubt => doubt.Sure)];
        }

        return found;
    }

    private static IEnumerable<Doubt> Judge(TidyFile file, TitleFacts? title, int? planned, Season season, DoubtLimits limits, DateTime now)
    {
        if (file.Size == 0)
        {
            yield return new Doubt("empty", true);
            yield break;
        }

        if (file.Size > 0 && !file.IsRead && !file.HasData)
        {
            if (file.ChangedAt < now - Grace) yield return new Doubt("unread", false);
            yield break;
        }

        if (file.HasVideo == false) yield return new Doubt("noVideo", true);
        // Nieme filmy istnieją, więc to tylko podpowiedź.
        if (file is { IsRead: true, AudioCount: 0 }) yield return new Doubt("noAudio", false);
        if (file.Duration == 0) yield return new Doubt("zero", true);
        else if (file.Duration is { } seconds && Length(file, seconds / 60.0, title, planned, season.Minutes, limits) is { } length) yield return length;
        if (file.HasVideo != false && Rate(file, title, season, limits) is { } rate) yield return rate;
    }

    private static Doubt? Length(TidyFile file, double minutes, TitleFacts? title, int? planned, double? usual, DoubtLimits limits)
    {
        if (!file.IsEpisode)
        {
            if (title?.Runtime is not { } film)
                return minutes < limits.ShortMovie && title?.Genres.Contains("short") != true ? new Doubt("tiny", false, minutes) : null;
            // Kilka minut różnicy przy krótkim filmie to napisy końcowe, a 4% to zwykle 25 zamiast 24 klatek.
            if (minutes * 100 < film * limits.ShortPercent && film - minutes >= 5) return new Doubt("short", minutes * 150 < film * limits.ShortPercent && film - minutes >= 10, minutes, film, "tmdb");
            return minutes * 100 > film * limits.LongPercent && minutes - film >= 15 ? new Doubt("long", false, minutes, film, "tmdb") : null;
        }

        var season = usual * file.Parts;
        // Gdy cały sezon ma podobną długość, to TVDB podaje czas z reklamami, a nie plik jest zły.
        if (season is { } typical && minutes >= typical * 0.75 && minutes <= typical * 1.34) return null;
        var (other, basis) = planned is { } listed ? (listed, "tvdb") : (season, "season");
        if (other is not { } expected) return null;
        // Odcinek w telewizji zajmuje więcej miejsca w programie, niż trwa, więc próg jest łagodniejszy.
        var least = basis == "tvdb" ? limits.ShortPercent * 0.8 : limits.ShortPercent * 0.65;
        if (minutes * 100 < expected * least && expected - minutes >= 5) return new Doubt("short", basis == "tvdb" && minutes * 200 < expected * least && expected - minutes >= 10, minutes, expected, basis);
        // Dwa albo trzy odcinki w jednym pliku, choć numer jest jeden.
        bool Several(double? one) => one is { } single && Enumerable.Range(2, 2).Any(times => Math.Abs(minutes - (single * times)) <= single * times * 0.15);
        return minutes * 100 > expected * limits.LongPercent && minutes - expected >= 15 && !Several(expected) && !Several(season) ? new Doubt("long", false, minutes, expected, basis) : null;
    }

    private static Doubt? Rate(TidyFile file, TitleFacts? title, Season season, DoubtLimits limits)
    {
        if (file.Rate is not { } whole) return null;
        var mega = whole / 1e6;
        // Obraz nie może mieć więcej niż cały plik. Taki wynik znaczy, że brakuje końca, a nagłówek pamięta całość.
        if (file.VideoBitrate is { } video && video > whole * 1.1) return new Doubt("cut", video >= whole * 1.5, mega, video / 1e6);
        if (season.Rates?.TryGetValue((file.Quality, file.Codec), out var usual) == true && whole < usual * 0.25) return new Doubt("cut", false, mega, usual / 1e6, "season");
        if (Typical(file.Quality, file.Codec) is not { } typical) return null;
        var picture = (file.VideoBitrate ?? whole) / 1e6;
        // Rysunek kompresuje się dużo lepiej niż zdjęcia.
        var least = typical * limits.LowPercent / 100 * (title?.Genres.Contains("animation") == true ? 0.5 : 1);
        if (picture < least) return new Doubt("low", picture < least / 6, picture, typical, "typical");
        return picture > typical * limits.HighPercent / 100 ? new Doubt("high", false, picture, typical, "typical") : null;
    }

    /// <summary>Orientacyjna przepływność dobrego pliku w megabitach na sekundę. Null, gdy nie ma z czym porównać.</summary>
    public static double? Typical(string? quality, string? codec)
    {
        double? size = quality switch { "SD" => 1.5, "720p" => 3, "1080p" => 6, "1440p" => 10, "4K" => 20, _ => null };
        return codec?.ToLowerInvariant() switch
        {
            null => null, "hevc" or "h265" or "vp9" => size * 0.5, "av1" or "vvc" => size * 0.4, "mpeg2video" or "mpeg1video" => size * 2, "h264" or "avc" => size, _ => size * 1.3,
        };
    }

    private static int? Expected(TidyFile file, IReadOnlyDictionary<(Guid, int, int), int> episodes)
    {
        if (file is not { Season: { } season, Number: { } first }) return null;
        var sum = 0;
        for (var number = first; number <= file.Last; number++)
        {
            if (!episodes.TryGetValue((file.Media, season, number), out var minutes)) return null;
            sum += minutes;
        }

        return sum;
    }

    private static bool SamePart(TidyFile one, TidyFile two) => one.Media == two.Media && (!one.IsEpisode || one.Season == two.Season
        && (one.Number is null || two.Number is null ? one.Date == two.Date && one.Title == two.Title : one.Number <= two.Last && two.Number <= one.Last));

    private static double Median(List<double> values)
    {
        values.Sort();
        return values.Count % 2 == 1 ? values[values.Count / 2] : (values[values.Count / 2 - 1] + values[values.Count / 2]) / 2;
    }
}
