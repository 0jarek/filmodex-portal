using System.Text.RegularExpressions;

namespace Filmodex.Api.Movies;

/// <summary>Plik odcinka widoczny dla użytkownika.</summary>
/// <param name="Copy">Numer kopii, czyli zestawu cech wspólnego dla wielu plików.</param>
/// <param name="Parts">Zapis odcinka w historii oglądania, z availability.copy_parts.</param>
public sealed record EpisodeFile(int? Season, int? Number, int? NumberEnd, DateOnly? AirDate, string? Title, int? Runtime, int Copy, string[]? Parts = null);

/// <summary>Plik, który zawiera kilka odcinków naraz.</summary>
public sealed record SharedFile(int Copy, int Number, int NumberEnd);

public sealed record Episode(int? Number, int? NumberEnd, DateOnly? AirDate, string? Title, int? RuntimeMinutes, int[] Copies, SharedFile[] Shared)
{
    /// <summary>
    /// here: jest na serwerach. missing: wyemitowany, ale go nie ma. upcoming: dopiero będzie. unknown: nie ma go i nie wiadomo, kiedy wyszedł.
    /// </summary>
    public string State { get; init; } = "here";

    /// <summary>Pod jakimi zapisami ten odcinek jest w historii. Plik z kilkoma odcinkami ma ich kilka.</summary>
    public string[] Parts { get; init; } = [];

    /// <summary>
    /// Ile różnych odcinków to jest. Zapisy ponad tę liczbę to inne nazwy tego samego: numer i data.
    /// </summary>
    public int Size => Number is { } first && NumberEnd is { } last ? last - first + 1 : 1;
}

/// <summary>Odcinek, który istnieje według TVDB.</summary>
public sealed record KnownEpisode(int Season, int Number, DateOnly? AirDate, string? Title);

/// <param name="Number">0 to odcinki specjalne, a null oznacza sezon nieznany.</param>
/// <param name="EpisodeCount">Ile odcinków jest na serwerach.</param>
public sealed record Season(int? Number, long EpisodeCount, Episode[] Episodes)
{
    /// <summary>Ile z odcinków wyemitowanych do tej pory jest na serwerach. Null, gdy nie ma z czym porównać.</summary>
    public int? Owned { get; init; }
    public int? Aired { get; init; }
}

/// <summary>
/// Układa pliki w sezony i odcinki według zasad API pluginu i porównuje je z listą odcinków z TVDB.
/// </summary>
public static partial class Seasons
{
    /// <param name="files">Przy kilku tytułach albo czasach tego samego odcinka wygrywa pierwszy plik.</param>
    public static Season[] Build(IEnumerable<EpisodeFile> files) =>
        [.. Ordered(files.GroupBy(file => file.Season).Select(season => Season(season.Key, [.. season])))];

    /// <summary>
    /// Dopisuje do sezonów odcinki, których nie ma na serwerach, oraz brakujące tytuły i daty. Tytuł z serwera ma pierwszeństwo, chyba że to tylko „Odcinek 1”.
    /// </summary>
    /// <param name="today">Odcinek z dzisiejszą datą jeszcze nie jest brakiem, bo gdzie indziej mógł dopiero wyjść.</param>
    /// <returns>Null, gdy numery z serwerów wyraźnie nie pasują do listy. Porównanie wymyśliłoby wtedy braki.</returns>
    public static Season[]? Compare(IReadOnlyList<EpisodeFile> files, IReadOnlyList<KnownEpisode> known, DateOnly today)
    {
        // Programy codzienne mają samą datę. Numer dostają tylko wtedy, gdy tego dnia był dokładnie jeden odcinek.
        var byDate = known.Where(episode => episode is { Season: > 0, AirDate: not null }).GroupBy(episode => episode.AirDate!.Value).Where(day => day.Count() == 1).ToDictionary(day => day.Key, day => day.Single());
        var numbered = files.Select(file => file is { Number: null, AirDate: { } date } && byDate.TryGetValue(date, out var match) && (file.Season ?? match.Season) == match.Season
            ? file with { Season = match.Season, Number = match.Number, Parts = [$"{match.Season}x{match.Number}", .. file.Parts ?? []] } : file).ToList();

        var numbers = known.ToDictionary(episode => (episode.Season, episode.Number));
        var regular = numbered.Where(file => file.Season != 0).Select(file => (Season: file.Season ?? -1, Number: file.Number ?? -1)).Distinct().ToList();
        if (regular.Count(numbers.ContainsKey) * 2 < regular.Count) return null;

        var seasons = Build(numbered).Select(season => season.Number is not { } number ? season : season with
        {
            Episodes = [.. season.Episodes.Select(episode => episode is { Number: { } one, NumberEnd: null } && numbers.TryGetValue((number, one), out var match)
                ? episode with { Title = IsPlaceholder(episode.Title, one) ? match.Title ?? episode.Title : episode.Title, AirDate = episode.AirDate ?? match.AirDate } : episode)],
        }).ToList();
        // Odcinków specjalnych bywa bardzo dużo i mało kto je zbiera, więc brak specjalnego nie jest brakiem.
        foreach (var list in known.Where(episode => episode.Season > 0).GroupBy(episode => episode.Season))
        {
            var index = seasons.FindIndex(season => season.Number == list.Key);
            var season = index < 0 ? new Season(list.Key, 0, []) : seasons[index];
            bool IsHere(KnownEpisode wanted) => season.Episodes.Any(episode => episode.Number <= wanted.Number && wanted.Number <= (episode.NumberEnd ?? episode.Number));
            var (here, absent) = (list.Count(IsHere), list.Where(episode => !IsHere(episode)).Select(episode => new Episode(episode.Number, null, episode.AirDate, episode.Title, null, [], [])
            {
                Parts = [$"{episode.Season}x{episode.Number}"],
                State = episode.AirDate is null ? "unknown" : episode.AirDate < today ? "missing" : "upcoming",
            }).ToList());
            season = season with
            {
                Owned = here,
                Aired = here + absent.Count(episode => episode.State == "missing"),
                Episodes = [.. season.Episodes.Concat(absent).OrderBy(episode => episode.Number is null).ThenBy(episode => episode.Number)],
            };
            if (index < 0) seasons.Add(season);
            else seasons[index] = season;
        }

        return [.. Ordered(seasons)];
    }

    /// <summary>Jellyfin wpisuje „Odcinek 1” albo „Episode 1”, gdy nie zna tytułu.</summary>
    private static bool IsPlaceholder(string? title, int number) =>
        title is null || Placeholder().Match(title) is { Success: true } match && int.TryParse(match.Groups[1].Value, out var written) && written == number;

    [GeneratedRegex(@"^\s*(?:odcinek|episode)\s*#?0*([0-9]{1,5})\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    /// <summary>Najpierw zwykłe sezony, potem odcinki specjalne, a na końcu te bez sezonu.</summary>
    private static IEnumerable<Season> Ordered(IEnumerable<Season> seasons) =>
        seasons.OrderBy(season => season.Number switch { null => 2, 0 => 1, _ => 0 }).ThenBy(season => season.Number);

    private static Season Season(int? number, EpisodeFile[] files)
    {
        var episodes = files.Index()
            // Wersje tego samego odcinka mają te same numery, a bez numeru tę samą datę. Bez obu każdy plik jest osobno.
            .GroupBy(row => (row.Item.Number, End: row.Item.NumberEnd > row.Item.Number ? row.Item.NumberEnd : null, Date: row.Item.Number is null ? row.Item.AirDate : null,
                Alone: row.Item.Number is null && row.Item.AirDate is null ? row.Index : -1), row => row.Item)
            .Select(versions => new Episode(versions.Key.Number, versions.Key.End, versions.Select(file => file.AirDate).FirstOrDefault(date => date is not null),
                versions.Select(file => file.Title).FirstOrDefault(title => title is not null), versions.Select(file => file.Runtime).FirstOrDefault(runtime => runtime is not null),
                [.. versions.Select(file => file.Copy).Distinct().Order()], []) { Parts = [.. versions.SelectMany(file => file.Parts ?? []).Distinct()] })
            .OrderBy(episode => episode.Number is null).ThenBy(episode => episode.Number).ThenBy(episode => episode.NumberEnd)
            .ThenBy(episode => episode.AirDate is null).ThenBy(episode => episode.AirDate).ThenBy(episode => episode.Title, StringComparer.Ordinal).ToList();

        // Plik z odcinkami 1-2 daje oba. Dopisujemy go do odcinków, które mają też własne pliki, a jego wiersz znika, gdy wszystkie je mają.
        var ranges = episodes.Where(episode => episode.NumberEnd is not null).ToList();
        if (ranges.Count > 0)
        {
            Dictionary<Episode, int> found = [];
            for (var index = 0; index < episodes.Count; index++)
            {
                var episode = episodes[index];
                if (episode.Number is null || episode.NumberEnd is not null) continue;
                var covering = ranges.Where(range => range.Number <= episode.Number && episode.Number <= range.NumberEnd).ToList();
                foreach (var range in covering) found[range] = found.GetValueOrDefault(range) + 1;
                episodes[index] = episode with { Shared = [.. covering.SelectMany(range => range.Copies.Select(copy => new SharedFile(copy, range.Number!.Value, range.NumberEnd!.Value)))] };
            }

            episodes.RemoveAll(episode => found.TryGetValue(episode, out var count) && count == episode.NumberEnd - episode.Number + 1);
        }

        // Zakresy mogą na siebie zachodzić, więc każdy numer liczymy raz.
        long total = 0, last = -1;
        foreach (var episode in episodes)
        {
            if (episode.Number is not { } first)
            {
                total++;
                continue;
            }

            long end = episode.NumberEnd ?? first;
            total += Math.Max(0, end - Math.Max(first, last + 1) + 1);
            last = Math.Max(last, end);
        }

        return new Season(number, total, [.. episodes]);
    }
}
