using System.Text.Json;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Dane seriali z TMDB: ta sama kolejka co filmy, ale osobne adresy, oraz kraj, którego Jellyfin nie podał.</summary>
public sealed partial class VodTests
{
    private const string Show = """
        {"id":1,"vote_average":8.94,"vote_count":15000,"number_of_seasons":5,"number_of_episodes":62,"origin_country":["US"],
         "production_countries":[{"iso_3166_1":"PL","name":"Poland"},{"iso_3166_1":"XC","name":"Czechoslovakia"}],
         "watch/providers":{"results":{"PL":{"link":"https://www.themoviedb.org/tv/1/watch?locale=PL","flatrate":[{"provider_name":"Serwis"}]}}}}
        """;

    private object Series(string copy, string? tmdb = null, string? imdb = null, string? tvdb = null, string[]? countries = null) => new
    {
        copyId = Syncer.CopyId(copy), libraryId = _syncer.Library, type = "series", title = "Serial " + copy, metadataLanguage = "pl", year = 2008, status = "ended",
        providerIds = new { imdb, tmdb, tvdb }, extended = countries is null ? null : new { countries },
    };

    private async Task<JsonElement> TitleAsync(string copy) => (await _admin.GetAsync($"/api/movies/{await MediaAsync(copy)}?lang=pl")).Body;
    private async Task<string> CountriesAsync(string copy) => string.Join(",", (await TitleAsync(copy)).GetProperty("countries").EnumerateArray().Select(code => code.GetString()));

    [Fact]
    public async Task Serial_ma_ocene_serwisy_liczby_i_wlasne_adresy()
    {
        _answers["/3/tv/1"] = (200, Show);
        _answers["/3/movie/1/watch/providers"] = (200, Offers);
        _answers["/3/find/tt0000033"] = _answers["/3/find/777"] = (200, """{"movie_results":[{"id":5}],"tv_results":[{"id":1}]}""");
        _answers["/3/find/888"] = (200, """{"movie_results":[{"id":1}],"tv_results":[]}""");
        await ImportAsync(_syncer.Movie("film", "Film", tmdb: "1"), Series("tmdb", tmdb: "1"), Series("imdb", imdb: "tt0000033"), Series("tvdb", tvdb: "777"),
            Series("obcy", tvdb: "888"), _syncer.Movie("film-tvdb", "Film TVDB", tvdb: "777"));
        await EnableAsync();
        await DrainAsync();

        // Ten sam numer to inny film i inny serial. O film z samym TVDB nie da się zapytać.
        Assert.Equal(new[]
        {
            $"GET /3/find/777?external_source=tvdb_id&api_key={Key}", $"GET /3/find/888?external_source=tvdb_id&api_key={Key}", $"GET /3/find/tt0000033?external_source=imdb_id&api_key={Key}",
            $"GET /3/movie/1?append_to_response=watch/providers,videos,release_dates,translations,credits&include_video_language=pl,en&api_key={Key}", $"GET /3/tv/1?append_to_response=watch/providers,videos,external_ids,translations,aggregate_credits&include_video_language=pl,en&api_key={Key}",
            $"GET /3/tv/1?append_to_response=watch/providers,videos,external_ids,translations,aggregate_credits&include_video_language=pl,en&api_key={Key}", $"GET /3/tv/1?append_to_response=watch/providers,videos,external_ids,translations,aggregate_credits&include_video_language=pl,en&api_key={Key}",
        }, _requests.Order());
        foreach (var copy in new[] { "tmdb", "imdb", "tvdb" })
        {
            var title = await TitleAsync(copy);
            Assert.Equal(("available", "flatrate: Serwis", "https://www.themoviedb.org/tv/1/watch?locale=PL"),
                (title.GetProperty("vod").GetProperty("status").GetString(), Text(title.GetProperty("vod")), title.GetProperty("vod").GetProperty("link").GetString()));
            Assert.Equal("""{"value":8.9,"source":"tmdb","votes":15000}""", title.GetProperty("rating").GetRawText());
            Assert.Equal("""{"seasons":5,"episodes":62}""", title.GetProperty("whole").GetRawText());
        }

        Assert.Equal(("unmatched", "unmatched"), (await StatusAsync("obcy"), await StatusAsync("film-tvdb")));
        Assert.Equal(JsonValueKind.Null, (await TitleAsync("film")).GetProperty("whole").ValueKind);
        Assert.Equal((3, 1), (await CountAsync("type=series&vod=true&rating=8"), await CountAsync("type=movie&vod=true")));
        Assert.Equal("movie", Assert.Single((await _admin.GetAsync("/api/admin/tmdb/no-id")).Body.EnumerateArray()).GetProperty("type").GetString());

        // Ręczne odświeżenie serialu idzie tą samą drogą.
        _requests.Clear();
        await YesterdayAsync();
        Assert.Equal(1, Int((await _admin.PostAsync("/api/admin/refresh", new { mediaIds = new[] { await MediaAsync("tmdb") } })).Body, "tmdbTitles"));
        await DrainAsync();
        Assert.Single(_requests);
    }

    [Theory]
    [InlineData(2, "choice")] // Więcej niż próg: administrator wybiera sposób.
    [InlineData(3, null)]
    public async Task Seriale_sprzed_aktualizacji_ida_jak_pierwszy_skan(int limit, string? alert)
    {
        _answers["/3/tv/1"] = _answers["/3/tv/2"] = _answers["/3/tv/3"] = (200, Show);
        _answers["/3/movie/1/watch/providers"] = (200, Offers);
        await ImportAsync(_syncer.Movie("film", "Film", tmdb: "1"));
        await EnableAsync();
        await DrainAsync();
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, "/api/admin/tmdb", new { paused = false, batchLimit = limit })).Status);
        _requests.Clear();

        await ImportAsync(_syncer.Movie("film", "Film", tmdb: "1"), Series("a", tmdb: "1"), Series("b", tmdb: "2"), Series("c", tmdb: "3"));
        await DrainAsync();
        Assert.Equal((alert, alert is null ? 3 : 0), (await AlertAsync(), _requests.Count)); // Film ma już wynik i nikt o niego nie pyta.
        if (alert is null) return;
        Assert.Equal(204, (await ScanAsync(await ScanAsync(), "start", new { mode = "normal" })).Status);
        await DrainAsync();
        Assert.Equal(3, _requests.Count);
    }

    [Fact]
    public async Task Kraj_z_tmdb_wchodzi_tylko_gdy_nie_ma_innego()
    {
        _answers["/3/tv/1"] = (200, Show);
        _answers["/3/tv/2"] = (200, """{"id":2,"origin_country":["JP",7,""],"production_countries":[],"watch/providers":{"results":{}}}""");
        _answers["/3/tv/3"] = (200, """{"id":3,"origin_country":"US","production_countries":{},"number_of_seasons":-1,"watch/providers":{"results":{}}}""");
        _answers["/3/movie/4"] = (200, """{"id":4,"production_countries":[{"iso_3166_1":"FR","name":"France"}],"watch/providers":{"results":{}}}""");
        await _admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { fields = new[] { "countries" } });
        object[] items = [Series("bez", tmdb: "1", countries: []), Series("jellyfin", imdb: "tt0000001", countries: ["Germany"]), Series("pochodzenie", tmdb: "2"), Series("zly", tmdb: "3"), _syncer.Movie("film", "Film", tmdb: "4")];
        _answers["/3/find/tt0000001"] = (200, """{"tv_results":[{"id":1}]}""");
        await ImportAsync(items);
        await EnableAsync();
        await DrainAsync();
        Assert.Equal(("PL,CSHH", "DE", "JP", "", "FR"),
            (await CountriesAsync("bez"), await CountriesAsync("jellyfin"), await CountriesAsync("pochodzenie"), await CountriesAsync("zly"), await CountriesAsync("film")));

        // Filtr i jego licznik widzą ten kraj, a następny import go nie kasuje.
        await ImportAsync(items);
        Assert.Equal((1, 1), (await CountAsync("type=series&country=PL"), await CountAsync("type=movie&country=FR")));
        var countries = (await _admin.GetAsync("/api/movies/filters?type=series")).Body.GetProperty("countries").EnumerateArray().Select(row => $"{row.GetProperty("code").GetString()} {Int(row, "count")}");
        Assert.Equal(["CSHH 1", "DE 1", "JP 1", "PL 1"], countries.Order());

        // Ręczna poprawka wygrywa, także pusta. Oddanie pola importowi przywraca kraj z TMDB.
        var path = $"/api/admin/movies/{await MediaAsync("bez")}/changes";
        async Task<string> AfterAsync(object change)
        {
            Assert.Equal(204, (await _admin.PostAsync(path, new { changes = new[] { change } })).Status);
            return await CountriesAsync("bez");
        }
        Assert.Equal("IT", await AfterAsync(new { field = "countries", value = new[] { "Włochy" } }));
        Assert.Equal("", await AfterAsync(new { field = "countries", value = Array.Empty<string>() }));

        // Kraj z TMDB nie zostaje dłużej niż reszta danych i nie przeżywa zmiany ID.
        const string clean = """
            UPDATE catalog.media m SET tmdb_country_codes = NULL WHERE tmdb_country_codes IS NOT NULL AND NOT EXISTS (
                SELECT FROM catalog.vod_checks c JOIN catalog.tmdb_lookups i USING (media_id, lookup) WHERE c.media_id = m.media_id AND c.checked_at IS NOT NULL)
            """;
        await SqlAsync(clean);
        Assert.Equal("JP", await CountriesAsync("pochodzenie"));
        await SqlAsync("UPDATE catalog.external_ids SET value = '99' WHERE type = 'series' AND value = '2'");
        await SqlAsync(clean);
        Assert.Equal(("", "FR"), (await CountriesAsync("pochodzenie"), await CountriesAsync("film")));
    }
}
