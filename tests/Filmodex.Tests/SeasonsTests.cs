using Filmodex.Api.Movies;

namespace Filmodex.Tests;

/// <summary>Sezony i odcinki z numerów.</summary>
public class SeasonsTests
{
    private static EpisodeFile File(int? season, int? number, int? end = null, string? date = null, string? title = null, int copy = 0) =>
        new(season, number, end, date is null ? null : DateOnly.Parse(date), title, null, copy);

    private static string Text(IEnumerable<Season> seasons) => string.Join(" | ", seasons.Select(season =>
        $"{season.Number?.ToString() ?? "?"} ({season.EpisodeCount}): " + string.Join(", ", season.Episodes.Select(episode =>
            $"{(episode.Number is null ? episode.AirDate?.ToString("yyyy-MM-dd") ?? "bez" : $"{episode.Number}{(episode.NumberEnd is null ? "" : $"-{episode.NumberEnd}")}")}"
            + $"[{string.Join(' ', episode.Copies)}{string.Concat(episode.Shared.Select(file => $" {file.Copy}:{file.Number}-{file.NumberEnd}"))}]"))));

    [Fact]
    public void Kolejnosc_sezonow_i_wersje_odcinka()
    {
        var seasons = Seasons.Build([
            File(null, null, copy: 1), File(null, null, copy: 1), File(null, 125), File(0, 1), File(2021, null, date: "2021-03-06"), File(2, 10), File(2, 2, copy: 1), File(2, 2, title: "Tytuł"),
            File(2, 2, title: "Inny"), File(1, null), File(1, null, date: "2020-01-02", copy: 3), File(1, null, date: "2020-01-02", copy: 4), File(1, 5, end: 5)]);
        Assert.Equal("1 (3): 5[0], 2020-01-02[3 4], bez[0] | 2 (2): 2[0 1], 10[0] | 2021 (1): 2021-03-06[0] | 0 (1): 1[0] | ? (3): 125[0], bez[1], bez[1]", Text(seasons));
        Assert.Equal("Tytuł", seasons[1].Episodes[0].Title);
    }

    [Fact]
    public void Plik_z_kilkoma_odcinkami_daje_kazdy_z_nich()
    {
        // Oba odcinki mają też własne pliki, więc wspólny jest tylko dopisany.
        Assert.Equal("1 (2): 1[0 7:1-2], 2[0 7:1-2]", Text(Seasons.Build([File(1, 1), File(1, 2), File(1, 1, 2, copy: 7)])));
        // Odcinka 3 nie ma osobno, więc wspólny plik zostaje na liście.
        Assert.Equal("1 (3): 1[0], 2[0 7:2-3], 2-3[7]", Text(Seasons.Build([File(1, 1), File(1, 2), File(1, 2, 3, copy: 7)])));
        Assert.Equal("1 (5): 1-3[0], 2-5[1]", Text(Seasons.Build([File(1, 1, 3), File(1, 2, 5, copy: 1)])));
        Assert.Equal("1 (100000): 0-99999[0]", Text(Seasons.Build([File(1, 0, 99999)])));
    }

    private static string? Compared(EpisodeFile[] files, params KnownEpisode[] known) => Seasons.Compare(files, known, DateOnly.Parse("2026-01-10")) is not { } seasons ? null
        : string.Join(" | ", seasons.Select(season => $"{season.Number?.ToString() ?? "?"} {season.Owned}/{season.Aired}: " + string.Join(", ", season.Episodes.Select(episode => $"{episode.Number}{(episode.NumberEnd is null ? "" : $"-{episode.NumberEnd}")} {episode.State}"))));

    private static KnownEpisode Known(int season, int number, string? date = "2020-01-01") => new(season, number, date is null ? null : DateOnly.Parse(date), null);

    [Fact]
    public void Porownanie_z_lista_odcinkow()
    {
        // Jeden plik z dwoma odcinkami to dwa odcinki, a przyszły odcinek, który już jest, liczy się po obu stronach.
        Assert.Equal("1 3/4: 1-2 here, 3 missing, 4 here, 5 upcoming, 6 unknown", Compared([File(1, 1, 2), File(1, 4)],
            Known(1, 1), Known(1, 2), Known(1, 3), Known(1, 4, "2027-01-01"), Known(1, 5, "2026-01-10"), Known(1, 6, null)));
        // Program codzienny: data wskazuje numer tylko wtedy, gdy tego dnia był jeden odcinek.
        Assert.Equal("2021 1/4: 7 here, 8 missing, 9 missing, 10 missing,  here", Compared([File(2021, null, date: "2021-03-06"), File(2021, null, date: "2021-03-07")],
            Known(2021, 7, "2021-03-06"), Known(2021, 8, "2021-03-07"), Known(2021, 9, "2021-03-07"), Known(2021, 10, "2021-03-08")));
        // Serwer numeruje bez sezonów, więc nie zgadujemy braków.
        Assert.Null(Compared([.. Enumerable.Range(1, 30).Select(number => File(1, number))], [.. Enumerable.Range(1, 3).SelectMany(season => Enumerable.Range(1, 10).Select(number => Known(season, number)))]));
        // Nowy odcinek, którego lista jeszcze nie zna, niczego nie psuje. Brak specjalnego nie jest brakiem.
        Assert.Equal("1 2/2: 1 here, 2 here, 3 here | 0 /: 1 here", Compared([File(1, 1), File(1, 2), File(1, 3), File(0, 1)], Known(1, 1), Known(1, 2), Known(0, 1), Known(0, 2)));
    }

    [Fact]
    public void Zastepczy_tytul_ustepuje_prawdziwemu()
    {
        string?[] Titles(params (int Number, string? Server, string? Tvdb)[] rows) => [.. Seasons.Compare([.. rows.Select(row => File(1, row.Number, title: row.Server))],
            [.. rows.Select(row => new KnownEpisode(1, row.Number, DateOnly.Parse("2020-01-01"), row.Tvdb))], DateOnly.Parse("2026-01-10"))![0].Episodes.Select(episode => episode.Title)];
        Assert.Equal(["Pilot", "Drugi", "Trzeci", "Odcinek 4", "Odcinek 7", "Episode 6: Finał", "Własny"], Titles(
            (1, "Odcinek 1", "Pilot"), (2, "episode 02", "Drugi"), (3, null, "Trzeci"), (4, "Odcinek 4", null), (5, "Odcinek 7", "Piąty"), (6, "Episode 6: Finał", "Szósty"), (7, "Własny", "Siódmy")));
    }
}
