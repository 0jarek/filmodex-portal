using System.Globalization;
using Filmodex.Api.Movies;
using Filmodex.Api.Search;

namespace Filmodex.Tests;

/// <summary>Zestaw fraz z pliku frazy.txt. Bez bazy, więc nowy przykład wystarczy tam dopisać.</summary>
public sealed class PhraseTests
{
    private static readonly string[] Titles =
        ["Francuski łącznik", "1917", "Blade Runner", "Blade Runner 2049", "American Psycho", "Amerykański psycho", "Wojna polsko-ruska", "Nowe szaty króla", "American Horror Story", "Przeminęło z wiatrem", "Nie kolejna komedia romantyczna"];
    private static readonly string[] People = ["Brad Pitt", "Christopher Nolan", "America Ferrera", "Agnieszka Holland"];
    private static readonly Known Known = new([("reality tv", "reality tv")], CountryNames.For(["PL", "PE"]), [("netflix", "Netflix"), ("amazon prime video", "Amazon Prime Video")], HasWorks: true);

    public static TheoryData<string, string> Phrases()
    {
        var data = new TheoryData<string, string>();
        foreach (var line in File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "frazy.txt")))
            if (line != "" && !line.StartsWith('#') && line.Split(" => ") is [var phrase, var expected]) data.Add(phrase, expected);
        return data;
    }

    [Fact]
    public void Zestaw_ma_co_najmniej_60_fraz() => Assert.True(Phrases().Count >= 60);

    [Theory]
    [MemberData(nameof(Phrases))]
    public void Fraza_daje_oczekiwane_filtry(string phrase, string expected)
    {
        var wanted = expected.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(part => part.Split('=', 2)).ToDictionary(part => part[0], part => part[1]);
        var extra = wanted.Remove("titles", out var title) ? title : null;
        var result = Read(phrase, extra);
        var got = result.Filters.ToDictionary(filter => filter.Key, filter => string.Join(',', filter.Value).Replace(' ', '_'));
        foreach (var (name, value) in new[] { ("text", result.Text), ("title", result.Title ?? ""), ("ignored", string.Join(',', result.Ignored)), ("corrected", string.Join(',', result.Corrected)) })
            if (value != "") got[name] = value.Replace(' ', '_');
        string Line(Dictionary<string, string> values) => string.Join(' ', values.OrderBy(value => value.Key, StringComparer.Ordinal).Select(value => $"{value.Key}={value.Value}"));
        Assert.Equal(Line(wanted), Line(got));
    }

    /// <summary>Każde słowo musi być w filtrze, w szukanym tekście albo na liście pominiętych.</summary>
    [Fact]
    public void Bardzo_dluga_i_dziwna_fraza_nie_gubi_slow_i_nie_trwa_dlugo()
    {
        var phrase = string.Join(' ', Enumerable.Repeat("komedia qwerty z", 18));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = Read(phrase, null);
        Assert.True(watch.ElapsedMilliseconds < 1000);
        Assert.Equal(["comedy"], result.Filters["genre"]);
        Assert.Equal(18, result.Text.Split(' ').Count(word => word == "qwerty"));
        Assert.Equal(18, result.Ignored.Count);
    }

    [Theory]
    [InlineData("tt0137523", "imdb", "tt0137523")]
    [InlineData("https://www.imdb.com/title/tt0137523/?ref_=nv_sr_srsg_0", "imdb", "tt0137523")]
    [InlineData("https://www.themoviedb.org/movie/550-fight-club?language=pl", "tmdb", "550")]
    [InlineData("themoviedb.org/tv/1396", "tmdb", "1396")]
    [InlineData("TMDB: 550", "tmdb", "550")]
    [InlineData("tvdb 81189", "tvdb", "81189")]
    [InlineData("https://thetvdb.com/dereferrer/series/81189", "tvdb", "81189")]
    [InlineData("https://thetvdb.com/?tab=series&id=81189", "tvdb", "81189")]
    [InlineData("550", null, null)]
    [InlineData("lett0137523x", null, null)]
    public void Numer_i_link_sa_rozpoznawane(string text, string? provider, string? value) =>
        Assert.Equal(provider is null ? null : (provider, value!), TitleId.Find(text));

    [Fact]
    public void Link_z_nazwa_szuka_nazwy() => Assert.Equal("breaking bad", TitleId.Slug("https://thetvdb.com/series/breaking-bad#season"));

    [Fact]
    public void Z_dlugiego_opisu_zostaje_fragment_z_pasujacym_slowem()
    {
        var overview = string.Concat(Enumerable.Repeat("Długi wstęp bez związku. ", 40)) + "Załoga leci w kosmosie ku gwiazdom. " + string.Concat(Enumerable.Repeat("Dalszy ciąg. ", 40));
        var excerpt = MovieSearch.Excerpt(overview, "o kosmosie")!;
        Assert.True(excerpt.Length < 160);
        Assert.Contains("leci w kosmosie ku gwiazdom", excerpt);
        Assert.StartsWith("… ", excerpt);
        Assert.EndsWith(" …", excerpt);
        Assert.Equal("Krótki.", MovieSearch.Excerpt("Krótki.", "x"));
    }

    /// <summary>Ta sama logika, którą w portalu wykonuje zapytanie w PhraseReader.</summary>
    private static Understood Read(string text, string? extra)
    {
        string Simple(string value) => string.Join(' ', Words.Simplify(value).Split([.. " -*.:!?\";\\"], StringSplitOptions.RemoveEmptyEntries));
        string[] titles = [.. Titles.Append(extra).OfType<string>().Select(Simple)], people = [.. People.Select(Simple)];
        var phrase = new Phrase(text, Words.Default, Known, 2026);
        phrase.Correct(phrase.Typos().Where(word => !titles.Concat(people).Any(name => $" {name}".Contains($" {word}", StringComparison.Ordinal))));
        var (whole, parts) = phrase.Candidates();
        return phrase.Read(whole.Where(part => titles.Contains(Simple(part))).ToHashSet(),
            parts.Where(part => titles.Concat(people).Any(name => $" {name}".Contains($" {Simple(part)}", StringComparison.Ordinal))).ToHashSet()).Result;
    }
}
