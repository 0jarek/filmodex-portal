using System.Text.Json;
using Filmodex.Api.Tidy;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Reguły podejrzanych plików i warunki filtra, bez bazy.</summary>
public class FileRulesTests
{
    private static readonly Guid Server = Guid.NewGuid(), Media = Guid.NewGuid(), Library = Guid.NewGuid();
    private static readonly DateTime Now = DateTime.UtcNow;
    private static int _copy;

    /// <summary>Zwykły film 1080p H.264: 2 godziny, 6 Mb/s.</summary>
    private static TidyFile Film(double minutes = 120, double mega = 6, string? quality = "1080p", string? codec = "h264", Guid? media = null) => new(Server, $"{++_copy:000000}", Library, media ?? Media, false, null, null, null, null, null, null,
        quality switch { "4K" => 2160, "1080p" => 1080, null => 0, _ => 480 }, quality, "SDR", codec, null, ["pol"], [], false, false, 6, null)
    {
        Duration = (int)(minutes * 60), Size = (long)(minutes * 60 * mega * 1e6 / 8), Bitrate = (long)(mega * 1e6), HasVideo = true, AudioCount = 1, FileSent = true, ChangedAt = Now.AddDays(-9),
    };

    private static TidyFile Part(int number, double minutes = 45, double mega = 6, int? end = null, int season = 1) => Film(minutes, mega) with { IsEpisode = true, Season = season, Number = number, NumberEnd = end };
    private static TidyFile[] Season(int count, double minutes = 45) => [.. Enumerable.Range(1, count).Select(number => Part(number, minutes + (number * 0.01)))];

    private static string Judge(TidyFile[] files, int? runtime = null, string genre = "drama", Dictionary<(Guid, int, int), int>? episodes = null, DoubtLimits? limits = null)
    {
        var titles = files.Select(file => file.Media).Distinct().ToDictionary(id => id, _ => new TitleFacts(2020, [genre], [], [], runtime));
        var found = Doubts.Find(files, titles, episodes ?? [], _ => limits ?? new DoubtLimits(), Now);
        return string.Join("; ", files.Where(found.ContainsKey).Select(file => string.Join("+", found[file].Select(doubt => doubt.Reason + (doubt.Sure ? "!" : "?")))));
    }

    [Fact]
    public void Dlugosc_porownuje_sie_z_tmdb_a_zwykle_roznice_nie_strasza()
    {
        Assert.Equal("short!", Judge([Film(12)], 118));
        Assert.Equal("short?", Judge([Film(80)], 118));
        Assert.Equal("long?", Judge([Film(200)], 100));
        // 25 zamiast 24 klatek, wersja reżyserska, krótki metraż i film bez czasu w TMDB.
        Assert.Equal("", Judge([Film(113)], 118));
        Assert.Equal("", Judge([Film(170)], 125));
        Assert.Equal("", Judge([Film(9)], 11));
        Assert.Equal("", Judge([Film(9)], genre: "short"));
        Assert.Equal("tiny?", Judge([Film(9)]));
        Assert.Equal("", Judge([Film(25)]));
        Assert.Equal("", Judge([Film(80)], 118, limits: new DoubtLimits(ShortPercent: 60)));
    }

    [Fact]
    public void Odcinek_porownuje_sie_z_tvdb_i_z_sezonem()
    {
        Dictionary<(Guid, int, int), int> tvdb = Enumerable.Range(1, 8).ToDictionary(number => (Media, 1, number), _ => 60);
        // TVDB liczy czas z reklamami, więc cały sezon jest krótszy i to nic złego.
        Assert.Equal("", Judge(Season(8, 42), episodes: tvdb));
        Assert.Equal("", Judge([Part(1, 42)], episodes: tvdb));
        Assert.Equal("short!", Judge([.. Season(6, 42), Part(7, 5)], episodes: tvdb));
        // Bez TVDB wzorcem jest reszta sezonu, a wynik tylko podpowiada.
        Assert.Equal("short?", Judge([.. Season(6), Part(7, 5)]));
        Assert.Equal("", Judge([.. Season(3), Part(4, 5)]));
        // Plik z dwoma odcinkami, opisany i nieopisany.
        Assert.Equal("", Judge([.. Season(6), Part(7, 90, end: 8), Part(9, 91)]));
        Assert.Equal("long?", Judge([.. Season(6), Part(7, 170)]));
        // Odcinki specjalne mają dowolną długość.
        Assert.Equal("", Judge([.. Season(6), Part(1, 5, season: 0)]));
    }

    [Fact]
    public void Uciety_plik_zdradza_przeplywnosc_a_nie_czas()
    {
        // Jellyfin podaje czas całego filmu, więc długość się zgadza.
        Assert.Equal("cut!", Judge([Film(120, 1.5) with { VideoBitrate = 5_500_000 }], 120));
        Assert.Equal("cut?", Judge([Film(120, 5) with { VideoBitrate = 6_000_000 }], 120));
        Assert.Equal("", Judge([Film(120, 6) with { VideoBitrate = 5_800_000 }], 120));
        Assert.Equal("low!", Judge([Film(120, 0.08)], 120));
        Assert.Equal("low?", Judge([Film(120, 0.5)], 120));
        Assert.Equal("cut?", Judge([.. Season(6), Part(7, 45, 1)]));
        // Animacja i nowszy kodek zajmują mało i nadal są dobre.
        Assert.Equal("", Judge([Film(120, 0.5)], 120, "animation"));
        Assert.Equal("", Judge([Film(120, 0.6, codec: "hevc")], 120));
        Assert.Equal("high?", Judge([Film(120, 90)], 120));
        Assert.Equal("", Judge([Film(120, 38)], 120));
        Assert.Equal("", Judge([Film(120, 80, "4K", "hevc")], 120));
        Assert.Equal("low?", Judge([Film(120, 0.5)], 120, "animation", limits: new DoubtLimits(LowPercent: 40)));
    }

    [Fact]
    public void Pusty_nieodczytany_i_bez_sciezek()
    {
        var blank = Film(quality: null, codec: null) with { Duration = null, Bitrate = null, HasVideo = null, Audio = [], AudioCount = 0, Range = null, Size = 5_000_000 };
        Assert.Equal("empty!", Judge([blank with { Size = 0 }], 120));
        Assert.Equal("unread?", Judge([blank], 120));
        // Świeży plik może jeszcze czekać na zbadanie, a brak rozmiaru to kopiowanie albo starszy plugin.
        Assert.Equal("", Judge([blank with { ChangedAt = Now.AddHours(-5) }], 120));
        Assert.Equal("", Judge([blank with { Size = null, FileSent = false }], 120));
        Assert.Equal("noVideo!", Judge([Film() with { HasVideo = false }], 120));
        Assert.Equal("noAudio?", Judge([Film() with { Audio = [], AudioCount = 0 }], 120));
        Assert.Equal("zero!", Judge([Film() with { Duration = 0 }], 120));
        // Bez danych o pliku brak ścieżek nic nie znaczy.
        Assert.Equal("", Judge([Film() with { Audio = [], AudioCount = 0, Duration = null, HasVideo = null, Size = null, Bitrate = null }], 120));
    }

    [Fact]
    public void Identyczny_plik_pod_dwoma_tytulami()
    {
        var one = Film();
        var other = Film(media: Guid.NewGuid());
        Assert.Equal("twin?; twin?", Judge([one, other], 120));
        // Ten sam film w dwóch bibliotekach i ten sam plik na innym serwerze to nic dziwnego.
        Assert.Equal("", Judge([one, Film() with { Library = Guid.NewGuid() }], 120));
        Assert.Equal("", Judge([one, other with { Server = Guid.NewGuid() }], 120));
        Assert.Equal("", Judge([one, other with { Size = other.Size + 1 }], 120));
        Assert.Equal("twin?; twin?", Judge([Part(1), Part(2)]));
    }

    private static FileFacts Facts(TidyFile file) => new(file, new TitleFacts(1999, ["comedy", "drama"], [], ["imdb"], null), 1080, []);
    private static string Condition(string field, string op, params string[] values) => JsonSerializer.Serialize(new { field, op, values });
    private static string All(params string[] items) => $$"""{"match":"all","items":[{{string.Join(',', items)}}]}""";
    private static string Any(params string[] items) => $$"""{"match":"any","items":[{{string.Join(',', items)}}]}""";
    private static bool Matches(TidyFile file, string filter) => (FileFilter.Parse(filter) ?? throw new InvalidOperationException(filter)).Matches(Facts(file));

    [Fact]
    public void Brak_danych_nigdy_nie_znaczy_ze_czegos_nie_ma()
    {
        var known = Film() with { Audio = ["eng"], Subtitles = ["pol"], SubtitleCount = 1 };
        var unnamed = known with { AudioUnnamed = true };
        var blank = Film(quality: null) with { Audio = [], AudioCount = 0, Duration = null, HasVideo = null, Size = null, Bitrate = null, Range = null };
        string lacks = All(Condition("audio", "lacks", "pol")), has = All(Condition("audio", "has", "eng", "ger")), only = All(Condition("audio", "only", "eng")), unknown = All(Condition("audio", "unknown"));
        Assert.Equal((true, true, true, false), (Matches(known, lacks), Matches(known, has), Matches(known, only), Matches(known, unknown)));
        // Ścieżka bez języka może być polska, ale angielska na pewno jest.
        Assert.Equal((false, true, false, true), (Matches(unnamed, lacks), Matches(unnamed, has), Matches(unnamed, only), Matches(unnamed, unknown)));
        Assert.Equal((false, false, false, true), (Matches(blank, lacks), Matches(blank, has), Matches(blank, only), Matches(blank, unknown)));
        // Zaprzeczenie i „dowolny” też nie zgadują.
        foreach (var (field, op, values) in new (string, string, string[])[] { ("quality", "not", ["4K"]), ("quality", "below", ["4K"]), ("size", "below", ["100"]), ("duration", "below", ["9999"]), ("hdr", "no", []), ("noAudio", "yes", []), ("noVideo", "no", []), ("videoCodec", "not", ["vc1"]) })
        {
            var file = blank with { Codec = null };
            Assert.False(Matches(file, All(Condition(field, op, values))), field);
            Assert.False(Matches(file, Any(Condition(field, op, values), Condition("year", "below", "1900"))), field);
            Assert.True(Matches(file, All(Condition(field, "unknown"))), field);
            Assert.True(Matches(file, Any(Condition(field, op, values), Condition("year", "atLeast", "1900"))), field);
        }
    }

    [Fact]
    public void Warunki_lacza_sie_w_grupy()
    {
        var film = Film(100, 6) with { Audio = ["eng"], Subtitles = ["pol"], AddedAt = Now.AddDays(-10) };
        Assert.True(Matches(film, All(Condition("audio", "lacks", "pol"), Condition("subtitles", "has", "pol"), Condition("size", "between", "4", "5"))));
        Assert.True(Matches(film, All(Condition("genre", "is", "drama"), Any(Condition("quality", "is", "4K"), Condition("bitrate", "atLeast", "5.5")))));
        Assert.False(Matches(film, All(Condition("genre", "not", "drama"))));
        Assert.True(Matches(film, All(Condition("missingId", "is", "imdb"), Condition("type", "is", "movie"), Condition("added", "lastDays", "11"), Condition("added", "since", "2020-01-01"))));
        Assert.False(Matches(film, All(Condition("added", "lastDays", "9"))));
        Assert.True(Matches(film with { Lines = 720, Quality = "720p" }, All(Condition("quality", "belowLimit"))));
        Assert.True(Matches(film, """{"match":"any","items":[]}"""));
        Assert.True(FilePreset.Known.All(preset => FileFilter.Parse(preset.Filter) is not null && FilePreset.Areas.Contains(preset.Area) && FileList.Columns.ContainsKey(preset.Sort)));
    }

    [Theory]
    [InlineData("""{"match":"all","items":[{"field":"copy_id","op":"is","values":["1"]}]}""")]
    [InlineData("""{"match":"all","items":[{"field":"size","op":"is","values":["1"]}]}""")]
    [InlineData("""{"match":"all","items":[{"field":"size","op":"below","values":["1); DROP TABLE x"]}]}""")]
    [InlineData("""{"match":"all","items":[{"field":"size","op":"below","values":["-1"]}]}""")]
    [InlineData("""{"match":"all","items":[{"field":"size","op":"between","values":["5","1"]}]}""")]
    [InlineData("""{"match":"all","items":[{"field":"quality","op":"is","values":["8K"]}]}""")]
    [InlineData("""{"match":"all","items":[{"field":"audio","op":"has","values":[]}]}""")]
    [InlineData("""{"match":"all","items":[{"field":"server","op":"is","values":["x"]}]}""")]
    [InlineData("""{"match":"all","items":[{"field":"added","op":"since","values":["wczoraj"]}]}""")]
    [InlineData("""{"match":"all","items":[{"match":"any","items":[{"match":"all","items":[]}]}]}""")]
    [InlineData("""{"match":"xor","items":[]}""")]
    [InlineData("[]")]
    [InlineData("nie json")]
    public void Nieznane_pole_wartosc_i_ksztalt_sa_odrzucane(string filter) => Assert.Null(FileFilter.Parse(filter));

    [Fact]
    public void Warunkow_i_wartosci_jest_najwyzej_tyle_ile_wolno()
    {
        Assert.NotNull(FileFilter.Parse(All([.. Enumerable.Repeat(Condition("hdr", "yes"), 20)])));
        Assert.Null(FileFilter.Parse(All([.. Enumerable.Repeat(Condition("hdr", "yes"), 21)])));
        Assert.Null(FileFilter.Parse(All([.. Enumerable.Repeat(Condition("hdr", "yes"), 15), Any([.. Enumerable.Repeat(Condition("hdr", "no"), 6)])])));
        Assert.Null(FileFilter.Parse(All(Condition("audio", "has", [.. Enumerable.Range(0, 21).Select(number => $"x{number}")]))));
        Assert.Null(FileFilter.Parse(All(Condition("audio", "has", [.. Enumerable.Repeat(new string('x', 99), 20)]), Condition("audio", "has", [.. Enumerable.Repeat(new string('x', 99), 20)]))));
    }

    [Fact]
    public void Gatunki_seriali_sa_zawsze_osobno()
    {
        Assert.Equal(["Sci-Fi", "Fantasy", "Action", "Adventure", "Akcja", "Przygoda", "War", "Politics", "Dramat"],
            CatalogRules.Genres(["Sci-Fi & Fantasy", "Action & Adventure", "Akcja i Przygoda", "War & Politics", "Dramat", "Fantasy"]));
    }
}
