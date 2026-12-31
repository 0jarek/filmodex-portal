using System.Text;
using Filmodex.Api.Movies;
using Filmodex.Api.Tidy;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Reguły braków w serialach, duplikatów i eksportu.</summary>
public class TidyRulesTests
{
    private static readonly Guid Server = Guid.NewGuid(), Media = Guid.NewGuid(), Library = Guid.NewGuid();
    private static readonly DateOnly Today = DateOnly.Parse("2026-01-10");
    private static int _copy;

    private static TidyFile Episode(int? season, int? number, int? end = null, string? date = null, string? title = null, string quality = "1080p", string? order = null) =>
        File(quality) with { IsEpisode = true, Season = season, Number = number, NumberEnd = end, Date = date is null ? null : DateOnly.Parse(date), Title = title, Order = order };

    private static TidyFile File(string? quality = "1080p", string audio = "pol", string subtitles = "", string? range = "SDR", int channels = 6, int? runtime = 120, Guid? library = null) =>
        new(Server, $"{++_copy:000000}", library ?? Library, Media, false, null, null, null, null, null, null, quality switch { "4K" => 2160, "1080p" => 1080, "720p" => 720, null => 0, _ => 480 }, quality, range, quality is null ? null : "hevc", null,
            audio == "" ? [] : audio.Split(','), subtitles == "" ? [] : subtitles.Split(','), false, false, channels, runtime);

    private static KnownEpisode Known(int season, int number, string? date = "2020-01-01") => new(season, number, date is null ? null : DateOnly.Parse(date), null);
    private static KnownEpisode[] Season(int season, int count, string start = "2020-01-01") => [.. Enumerable.Range(1, count).Select(number => new KnownEpisode(season, number, DateOnly.Parse(start).AddDays((season * 400) + (number * 7)), null))];
    private static TidyFile[] Files(int season, params int[] numbers) => [.. numbers.Select(number => Episode(season, number))];

    private static string Judge(TidyFile[] files, KnownEpisode[] known, TmdbSeason[]? listed = null, int? total = null, bool specials = false)
    {
        var gaps = Gaps.Judge([.. files.Select(file => file.Numbers)], known, listed, total, Today, specials);
        return $"{gaps.State} {gaps.Basis}".Trim() + string.Concat(gaps.Seasons.Select(season => $" | {season.Season} {season.Kind} {season.Count}/{season.Aired}: {Gaps.Text(season.Missing)}")) + (gaps.Unplaced > 0 ? $" +{gaps.Unplaced}?" : "");
    }

    [Fact]
    public void Braki_dziela_sie_na_luke_caly_sezon_i_niedokonczony_najnowszy()
    {
        KnownEpisode[] known = [.. Season(1, 3), .. Season(2, 10), .. Season(3, 4), .. Season(4, 5), Known(4, 6, "2026-01-10"), Known(4, 7, null), Known(0, 1), Known(0, 2)];
        TidyFile[] files = [.. Files(1, 1, 2, 3), .. Files(2, 1, 2, 4, 5, 6, 10), .. Files(4, 1, 2, 3)];
        Assert.Equal("missing tvdb | 2 gap 4/10: 3, 7–9 | 3 whole 4/4: 1–4 | 4 latest 2/5: 4, 5", Judge(files, known));
        Assert.Equal("missing tvdb | 2 gap 4/10: 3, 7–9 | 3 whole 4/4: 1–4 | 4 latest 2/5: 4, 5 | 0 specials 1/2: 2", Judge([.. files, Episode(0, 1)], known, specials: true));
        // Starszy sezon bez końcówki to zwykła luka, bo następny już jest.
        Assert.Equal("missing tvdb | 1 gap 1/3: 3", Judge([.. Files(1, 1, 2), .. Files(2, 1, 2)], [.. Season(1, 3), .. Season(2, 2)]));
        // Dzisiejszy, przyszły i niedatowany odcinek nie są brakami.
        Assert.Equal("complete tvdb", Judge(Files(4, 1, 2, 3, 4, 5), [.. Season(4, 5), Known(4, 6, "2026-01-10"), Known(4, 7, "2027-01-01"), Known(4, 8, null)]));
    }

    [Fact]
    public void Plik_z_kilkoma_odcinkami_i_numeracja_wedlug_dat()
    {
        Assert.Equal("missing tvdb | 1 gap 1/5: 4", Judge([Episode(1, 1, 3), Episode(1, 5)], Season(1, 5)));
        // Błędny numer końca nie udaje kompletu.
        Assert.Equal("different tvdb", Judge([Episode(1, 1, 99999)], Season(1, 5)));
        KnownEpisode[] daily = [Known(2021, 7, "2021-03-06"), Known(2021, 8, "2021-03-07"), Known(2021, 9, "2021-03-08")];
        Assert.Equal("missing tvdb | 2021 gap 1/3: 8", Judge([Episode(2021, null, date: "2021-03-06"), Episode(null, null, date: "2021-03-08")], daily));
        // Pliku bez numeru i daty nie da się przypisać, więc portal mówi, że może być wśród brakujących.
        Assert.Equal("missing tvdb | 2021 latest 1/3: 9 +1?", Judge([Episode(2021, 7), Episode(2021, 8), Episode(2021, null)], daily));
        Assert.Equal("unknown tvdb +2?", Judge([Episode(1, null), Episode(null, null)], Season(1, 5)));
    }

    [Fact]
    public void Inna_numeracja_nie_wymysla_brakow()
    {
        KnownEpisode[] two = [.. Season(1, 10), .. Season(2, 10)];
        // Serwer liczy bez sezonów: połowa numerów pasuje, a drugi sezon wyglądałby na brakujący.
        Assert.Equal("different tvdb", Judge(Files(1, [.. Enumerable.Range(1, 20)]), two));
        Assert.Equal("different tvdb", Judge([.. Files(1, 1, 2, 3).Select(file => file with { Order = "dvd" })], two));
        // Te same numery, ale daty mówią, że odcinki są przestawione.
        TidyFile Dated(int number, int real) => Episode(1, number, date: two[real - 1].AirDate!.Value.ToString("yyyy-MM-dd"));
        Assert.Equal("different tvdb", Judge([Dated(1, 3), Dated(2, 1), Dated(3, 2), Dated(4, 4)], Season(1, 6)));
        // Dzień różnicy to strefa czasowa, a pojedynczy nowy odcinek spoza listy niczego nie psuje.
        Assert.Equal("missing tvdb | 1 gap 1/10: 2", Judge([.. Files(1, 1, 3, 4, 5, 6, 7, 8, 9, 10, 11)], Season(1, 10)));
        Assert.Equal("complete tvdb", Judge([.. Files(1, 1, 2, 3, 4)], Season(1, 2)));
    }

    [Fact]
    public void Bez_listy_z_tvdb_sa_same_liczby_z_tmdb()
    {
        TmdbSeason[] listed = [new(1, 10, 10), new(2, 8, 8), new(3, 8, 3)];
        Assert.Equal("missing tmdb | 1 gap 2/10:  | 3 latest 1/3: ", Judge([.. Files(1, 1, 2, 3, 4, 5, 6, 7, 8), .. Files(2, 1, 2, 3, 4, 5, 6, 7, 8), .. Files(3, 1, 2)], [], listed));
        Assert.Equal("different tmdb", Judge([.. Files(1, [.. Enumerable.Range(1, 21)])], [], listed));
        Assert.Equal("unknown tmdb", Judge(Files(1, 1), [], [new(1, 10, null)]));
        // Sama suma: mniejsza liczba jeszcze nic nie znaczy, bo nie wiadomo, ile już wyszło.
        Assert.Equal(("complete tmdb", "unknown tmdb", "unknown"), (Judge(Files(1, 1, 2), [], total: 2), Judge(Files(1, 1), [], total: 2), Judge(Files(1, 1), [])));
        Assert.Equal("unknown tvdb", Judge(Files(1, 1), [Known(1, 1, null), Known(1, 2, null)]));
    }

    private static string Text(params TidyFile[] files) => string.Join(" | ", Duplicates.Find(files).Select(group =>
        $"{group.Season}x{group.From}-{group.To} [{string.Join(' ', group.Reasons)}] " + string.Join(", ", group.Files.Select(file => $"{file.File.Quality ?? "?"} {file.Role} {string.Join('+', file.Differences)}".Trim()))));

    [Fact]
    public void Najlepszy_plik_i_wersje_ktore_nie_sa_duplikatem()
    {
        Assert.Equal("", Text(File()));
        Assert.Equal("x- [resolution] 1080p best, 720p extra", Text(File("720p"), File("1080p")));
        Assert.Equal("x- [hdr] 1080p best, 1080p extra", Text(File(), File(range: "HDR10")));
        Assert.Equal("x- [] 1080p best, 1080p extra", Text(File(), File()));
        // 4K obok niższej jakości, inna długość, inne języki i brak danych to nie zwykłe duplikaty.
        Assert.Equal("x- [resolution] 4K best, 1080p version resolution", Text(File("4K"), File()));
        Assert.Equal("x- [channels] 1080p best, 1080p version runtime", Text(File(runtime: 142), File(runtime: 120, channels: 2)));
        Assert.Equal("x- [channels] 1080p best, 1080p extra", Text(File(runtime: 121), File(runtime: 120, channels: 2)));
        Assert.Equal("x- [polish] 1080p best, 1080p version audio+subtitles", Text(File(audio: "eng", subtitles: "eng"), File(audio: "eng,pol")));
        Assert.Equal("x- [resolution polish channels] 1080p best, ? version unknown", Text(File(), File(null, audio: "", channels: 0)));
        // Drugi plik 1080p jest nadmiarowy wobec pierwszego, choć oba różnią się od 4K.
        Assert.Equal("x- [resolution] 4K best, 1080p version resolution, 1080p extra resolution", Text(File(), File("4K"), File()));
        // Ten sam plik w dwóch bibliotekach przychodzi dwa razy.
        Assert.Equal("x- [] 1080p best, 1080p version library", Text(File(), File(library: Guid.NewGuid())));
        Assert.Equal("x- [channels] 1080p best, 1080p version edition", Text(File(), File(channels: 2) with { Edition = "Director's Cut" }));
    }

    [Fact]
    public void Duplikaty_odcinkow_i_zakresow()
    {
        Assert.Equal("1x2-2 [resolution] 1080p best, SD extra", Text(Episode(1, 1), Episode(1, 2, quality: "SD"), Episode(1, 2), Episode(2, 2), Episode(1, null), Episode(1, null)));
        // Plik z odcinkami 1-2 powtarza oba, ale ma inny zakres, więc portal to zaznacza.
        Assert.Equal("1x1-2 [resolution] 1080p best, SD version episodes, SD version episodes", Text(Episode(1, 1, quality: "SD"), Episode(1, 2, quality: "SD"), Episode(1, 1, 2)));
        // Dwa programy z tego samego dnia to nie duplikat, gdy mają różne tytuły.
        Assert.Equal("", Text(Episode(2021, null, date: "2021-03-06", title: "Poranny"), Episode(2021, null, date: "2021-03-06", title: "Wieczorny")));
        Assert.Equal("2021x- [] 1080p best, 1080p extra", Text(Episode(2021, null, date: "2021-03-06"), Episode(2021, null, date: "2021-03-06")));
    }

    [Theory]
    [InlineData("=1+1", "\"'=1+1\"")]
    [InlineData("  @SUM(A1)", "\"'  @SUM(A1)\"")]
    [InlineData("-2 stopnie", "\"'-2 stopnie\"")]
    [InlineData("＝HYPERLINK()", "\"'＝HYPERLINK()\"")]
    [InlineData("\t=1", "\"'\t=1\"")]
    [InlineData("On \"tam\"; koniec", "\"On \"\"tam\"\"; koniec\"")]
    [InlineData("", "\"\"")]
    public void Komorka_nie_jest_formula(string value, string expected) => Assert.Equal(expected, TidyExport.Cell(value));

    [Fact]
    public void Sezon_zero_to_odcinki_specjalne() => Assert.Equal(
        ("odcinki specjalne", "sezon 1 i odcinki specjalne", "sezony 1, 2", "seasons 1, 2 and specials", ""),
        (SeasonNames.Text([0], true), SeasonNames.Text([0, 1], true), SeasonNames.Text([2, 1], true), SeasonNames.Text([0, 1, 2], false), SeasonNames.Text([], true)));
}
