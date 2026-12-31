using System.Text.Json;
using Filmodex.Data;
using Filmodex.Worker.Import;

namespace Filmodex.Tests;

public class ImportItemTests
{
    private static readonly Guid Library = Guid.NewGuid();

    private static (ImportItem? Item, string? Error) Parse(string json, params string[] fields) =>
        ImportItem.Parse(JsonDocument.Parse(json.Replace("LIB", Library.ToString()).Replace("COPY", new string('a', 64))).RootElement,
            new HashSet<Guid> { Library }, fields.ToHashSet());

    [Theory]
    [InlineData("imdb", "tt1160419", "tt1160419")]
    [InlineData("imdb", "TT0111161", "tt0111161")]
    [InlineData("imdb", "tt111161", "tt0111161")]
    [InlineData("imdb", "tt00111161", "tt0111161")]
    [InlineData("imdb", "tt12345678", "tt12345678")]
    [InlineData("imdb", "1160419", null)]
    [InlineData("imdb", "tt0000000", null)]
    [InlineData("tmdb", "0438631", "438631")]
    [InlineData("tmdb", "438631-dune", null)]
    [InlineData("tvdb", "", null)]
    [InlineData("tvdb", "٣", null)]
    public void Id_ma_jeden_zapis(string provider, string value, string? expected) =>
        Assert.Equal(expected, CatalogRules.NormalizeId(provider, value));

    [Theory]
    [InlineData("""{"copyId":"x","libraryId":"LIB","type":"movie","title":"A"}""", "invalid_copy_id")]
    [InlineData("""{"libraryId":"LIB","type":"movie","title":"A"}""", "invalid_copy_id")]
    [InlineData("""["COPY"]""", "invalid_copy_id")]
    [InlineData("""{"copyId":"COPY","libraryId":"LIB","type":"season","title":"A"}""", "unsupported_type")]
    [InlineData("""{"copyId":"COPY","libraryId":"11111111-2222-4333-8444-555555555555","type":"movie","title":"A"}""", "unknown_library")]
    [InlineData("""{"copyId":"COPY","libraryId":"LIB","type":"movie","title":" \u0000 "}""", "missing_title")]
    [InlineData("""{"copyId":"COPY","libraryId":"LIB","type":"movie","title":"\ud800"}""", "missing_title")]
    [InlineData("""{"copyId":"COPY","libraryId":"LIB","type":"movie","title":7}""", "missing_title")]
    [InlineData("""{"copyId":"COPY","libraryId":"LIB","type":"series"}""", "missing_title")]
    [InlineData("""{"copyId":"COPY","libraryId":"LIB","type":"episode","title":"A"}""", "invalid_series")]
    [InlineData("""{"copyId":"COPY","libraryId":"LIB","type":"episode","seriesCopyId":"zle"}""", "invalid_series")]
    public void Bledna_pozycja_ma_kod_przyczyny(string json, string error) => Assert.Equal(error, Parse(json).Error);

    [Fact]
    public void Nieznane_i_bledne_pola_opcjonalne_sa_pomijane()
    {
        var item = Parse("""
            {"copyId":"COPY","libraryId":"LIB","type":"movie","title":"A\u0000 b","year":"2021","metadataLanguage":"pl-PL",
             "providerIds":{"imdb":"zle","tmdb":5},"coverSha256":"zle","nieznane":{},
             "technical":{"width":-1,"height":2160,"videoRange":"NOWY","audio":[{"language":"pol","channels":6},7],"subtitles":null}}
            """).Item!;
        Assert.Equal(("A b", null, "pl", 0), (item.Title, item.Year, item.Language, item.Ids.Count));
        Assert.Equal((null, 2160, null, null), (item.Width, item.Height, item.VideoRange, item.CoverSha256));
        Assert.Equal("""[{"language":"pol","codec":null,"channels":6}]""", item.Audio);
        Assert.Equal("[]", item.Subtitles);

        Assert.NotNull(Parse("""{"copyId":"COPY","libraryId":"LIB","type":"movie","title":"A","technical":null,"providerIds":null}""").Item);
        Assert.Equal(500, Parse($$"""{"copyId":"COPY","libraryId":"LIB","type":"movie","title":"{{new string('x', 900)}}"}""").Item!.Title!.Length);
    }

    [Fact]
    public void Odcinek_moze_nie_miec_tytulu_a_zle_numery_sa_pomijane()
    {
        ImportItem Episode(string more) => Parse($$"""{"copyId":"COPY","libraryId":"LIB","type":"episode","seriesCopyId":"COPY",{{more}}}""", "runtime", "descriptions").Item!;
        var item = Episode("""
            "title":null,"seasonNumber":0,"episodeNumber":3,"episodeNumberEnd":5,"airDate":"2008-02-29","extended":{"runtimeMinutes":48,"overview":"opis"}
            """);
        Assert.Equal((null, 0, 3, 5, new DateOnly(2008, 2, 29)), (item.Title, item.SeasonNumber, item.EpisodeNumber, item.EpisodeNumberEnd, item.AirDate));
        Assert.Equal((48, null), (item.RuntimeMinutes, item.Overview));

        // Koniec równy początkowi to zwykły pojedynczy odcinek, a mniejszy jest błędem.
        Assert.Null(Episode("""  "episodeNumber":3,"episodeNumberEnd":3 """).EpisodeNumberEnd);
        Assert.Null(Episode("""  "episodeNumber":3,"episodeNumberEnd":2 """).EpisodeNumberEnd);
        item = Episode("""  "seasonNumber":10000,"episodeNumber":-1,"episodeNumberEnd":2,"airDate":"29.02.2008" """);
        Assert.Equal((null, null, null, null), (item.SeasonNumber, item.EpisodeNumber, item.EpisodeNumberEnd, item.AirDate));

        var series = Parse("""
            {"copyId":"COPY","libraryId":"LIB","type":"series","title":"A","endYear":2013,"status":"nowy","displayOrder":"dvd","technical":{"width":100},
             "extended":{"runtimeMinutes":48,"overview":"opis"}}
            """, "runtime", "descriptions").Item!;
        Assert.Equal((2013, null, "dvd", null, null, "opis"), (series.EndYear, series.SeriesStatus, series.DisplayOrder, series.Width, series.RuntimeMinutes, series.Overview));
    }

    [Fact]
    public void Pola_rozszerzone_tylko_gdy_wlaczone()
    {
        const string json = """
            {"copyId":"COPY","libraryId":"LIB","type":"movie","title":"A","extended":{"overview":"Raz\ndwa\u0000","genres":["Dramat",5,"Dramat"],
             "countries":[],"people":[{"name":"Anna","role":"actor","character":"Ewa"},{"name":"X","role":"writer"},{"role":"actor"}],
             "runtimeMinutes":155,"ageRating":"PL-16","communityRating":7.84}}
            """;
        var off = Parse(json, "ageRating").Item!;
        Assert.Equal((null, null, null, "PL-16"), (off.Overview, off.Genres, off.RuntimeMinutes, off.AgeRating));

        var on = Parse(json, "descriptions", "genres", "countries", "people", "runtime", "ratings").Item!;
        Assert.Equal(("Raz\ndwa", """["Dramat"]""", null, 155, null, 7.8m),
            (on.Overview, on.Genres!.ToJsonString(), on.Countries, on.RuntimeMinutes, on.AgeRating, on.CommunityRating));
        Assert.Equal("""[{"name":"Anna","role":"actor","character":"Ewa"}]""", on.People!.ToJsonString());
        Assert.Null(Parse("""{"copyId":"COPY","libraryId":"LIB","type":"movie","title":"A","extended":[1]}""", "genres").Item!.Genres);
    }
}
