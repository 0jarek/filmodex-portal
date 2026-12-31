using System.Text.Json;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Tytuły, których nie ma na żadnym serwerze: z próśb i z kolekcji. Filtr dla administratorów.</summary>
public sealed partial class VodTests
{
    /// <summary>Pełna odpowiedź o filmie: treść po angielsku, a polska w tłumaczeniach.</summary>
    private static string Full(int id, string pl, string en, string released = "1999-03-30", string? poster = null, string? imdb = null, int? collection = null) => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["id"] = id, ["title"] = en, ["original_title"] = en, ["original_language"] = "en", ["overview"] = $"About {en}", ["release_date"] = released, ["runtime"] = 136, ["imdb_id"] = imdb, ["poster_path"] = poster,
        ["genres"] = new[] { new { name = "Action" }, new { name = "Science Fiction" } }, ["production_countries"] = new[] { new { iso_3166_1 = "US", name = "United States of America" } },
        ["vote_average"] = 8.2, ["vote_count"] = 100, ["belongs_to_collection"] = collection is null ? null : new { id = collection, name = $"Seria {collection} Collection" },
        ["translations"] = new { translations = new[] { new { iso_639_1 = "pl", data = new { title = pl, overview = $"O filmie {pl}" } } } },
        ["credits"] = new { cast = new[] { new { id = 6384, name = "Keanu Reeves", character = "Neo", order = 0 } }, crew = Array.Empty<object>() },
        ["watch/providers"] = new { results = new { PL = new { flatrate = new[] { new { provider_name = "Netflix" } } } } },
    });

    private static string Collection(int id, params (int Id, string Title, string Released)[] parts) => JsonSerializer.Serialize(new
    {
        id, name = $"Seria {id} Collection", parts = parts.Select(part => new { id = part.Id, title = part.Title, release_date = part.Released }),
    });

    private void AnswerCollection(int id, params (int Id, string Title, string Released)[] parts) => _answers[$"/3/collection/{id}"] = (200, Collection(id, parts));

    private Task TidyAsync() => SqlAsync("SELECT catalog.tidy_titles()");
    private static async Task<JsonElement[]> TilesAsync(Browser browser, string query = "") => Items((await browser.GetAsync($"/api/movies?lang=pl&type=all&{query}")).Body, "movies");
    private static async Task<string> NamesAsync(Browser browser, string query = "") => string.Join(", ", (await TilesAsync(browser, query)).Select(movie => movie.GetProperty("title").GetString()));
    [Fact]
    public async Task Zapowiedzi_mozna_ukryc_na_kazdej_liscie()
    {
        await ImportAsync(_syncer.Movie("1", "Wydany", tmdb: "1"), _syncer.Movie("2", "Zapowiedziany", tmdb: "2"));
        await SqlAsync("UPDATE catalog.media SET is_announcement = true WHERE media_id IN (SELECT media_id FROM catalog.media_titles WHERE title = 'Zapowiedziany')");
        foreach (var query in new[] { "", "announcements=show", "announcements=false" }) Assert.Equal("Wydany, Zapowiedziany", await NamesAsync(_admin, query));
        Assert.Equal(("Wydany", "Zapowiedziany"), (await NamesAsync(_admin, "announcements=hide"), await NamesAsync(_admin, "announcements=true")));
        Assert.Equal(400, (await _admin.GetAsync("/api/movies?announcements=zle")).Status);
        Assert.Equal(1, Int((await _admin.GetAsync("/api/movies/filters?type=movie&types=true&announcements=hide")).Body.GetProperty("types"), "movie"));
        // Przy pustym wyniku portal mówi, że zapowiedź jest.
        var help = Assert.Single(Items((await _admin.GetAsync("/api/movies/rescue?type=movie&q=Zapowiedziany&announcements=hide")).Body, "remove"), item => item.GetProperty("names")[0].GetString() == "announcements");
        Assert.Equal(1, Int(help, "count"));
        foreach (var title in await TilesAsync(_admin)) Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, "/api/watchlist", new { mediaId = title.GetProperty("mediaId").GetGuid(), saved = true })).Status);
        Assert.Equal((2, 1), (Int((await _admin.GetAsync("/api/watchlist")).Body, "total"), Int((await _admin.GetAsync("/api/watchlist?announcements=hide")).Body, "total")));
    }

    private static string? AskOf(JsonElement tile) => tile.GetProperty("ask").GetString();
    private static async Task<JsonElement> DetailsAsync(Browser browser, Guid media) => (await browser.GetAsync($"/api/movies/{media}?lang=pl")).Body;

    private async Task<(Browser Browser, Guid Id)> ViewerAsync(params Syncer[] servers)
    {
        var person = await PersonAsync();
        foreach (var server in servers) await AssignAsync(person.Id, server);
        return person;
    }

    private async Task AskForAsync(Browser browser, int movie, Syncer? server = null) =>
        Assert.Equal(200, (await AskAsync(browser, await CardAsync(browser, Link(movie)), (server ?? _syncer).InstanceId)).Status);

    [Fact]
    public async Task Prosba_dodaje_tytul_a_plugin_zastepuje_jego_dane()
    {
        _answers["/3/movie/603"] = (200, Full(603, "Matriks", "The Matrix", poster: "/matrix.jpg", imdb: "tt0133093"));
        _answers["/3/movie/603?pl-PL"] = (200, Matrix);
        _images["matrix.jpg"] = (200, Image(342, 513));
        await SqlAsync("UPDATE catalog.import_settings SET fields = '{descriptions,genres}'");
        await ImportSeenAsync(_syncer.Movie("mam", "Mam to", tmdb: "1"));
        await EnableAsync();
        await DrainAsync();
        var (ola, _) = await ViewerAsync(_syncer);
        var (jan, _) = await ViewerAsync(_syncer);
        var (obcy, _) = await ViewerAsync();
        var (keeper, _) = await PersonAsync(false, _syncer.InstanceId);

        // Samo sprawdzenie linku niczego nie dodaje.
        var card = await CardAsync(ola, Link(603));
        Assert.Equal("Mam to", await NamesAsync(ola));
        _requests.Clear();
        _imageRequests.Clear();
        Assert.Equal(200, (await AskAsync(ola, card, _syncer.InstanceId)).Status);
        // Tytuł jest od razu, z plakatem, który portal już miał.
        var tile = Assert.Single(await TilesAsync(obcy, "q=matriks"));
        var media = tile.GetProperty("mediaId").GetGuid();
        Assert.StartsWith("/api/covers/", tile.GetProperty("coverUrl").GetString());
        Assert.Equal(("can", 0), (AskOf(tile), Int(tile, "serverCount")));
        Assert.Equal(("mine", "others"), (AskOf((await TilesAsync(ola, "q=matriks")).Single()), AskOf((await TilesAsync(jan, "q=matriks")).Single())));
        Assert.Equal(JsonValueKind.Null, (await TilesAsync(ola, "q=mam")).Single().GetProperty("ask").ValueKind);
        // Liczbę chętnych zna tylko administrator serwera, a zwykłe osoby nie wiedzą, kto prosi ani gdzie.
        Assert.Equal((1, JsonValueKind.Null), (Int((await TilesAsync(keeper, "q=matriks")).Single(), "wanted"), (await TilesAsync(obcy, "q=matriks")).Single().GetProperty("wanted").ValueKind));
        Assert.Equal(1, Int((await keeper.GetAsync($"/api/movies/{media}/mine")).Body, "wanted"));
        Assert.Equal("others", (await jan.GetAsync($"/api/movies/{media}/mine")).Body.GetProperty("ask").GetString());
        Assert.Single(Items((await keeper.GetAsync($"/api/admin/requests?media={media}&lang=pl")).Body, "requests"));

        // Jedno zapytanie po resztę danych i ani jednego pliku.
        await DrainAsync();
        await DrainDetailsAsync();
        Assert.Equal($"GET /3/movie/603?append_to_response=watch/providers,videos,release_dates,translations,credits&include_video_language=pl,en&api_key={Key}", Assert.Single(_requests));
        Assert.Empty(_imageRequests);
        var details = await DetailsAsync(ola, media);
        Assert.Equal(("Matriks", "The Matrix", 1999, 136, "O filmie Matriks", "action science_fiction", "US", "Keanu Reeves", "available"),
            (details.GetProperty("title").GetString(), details.GetProperty("originalTitle").GetString(), Int(details, "year"), Int(details, "runtimeMinutes"), details.GetProperty("overview").GetString(),
                string.Join(' ', Items(details, "genreKeys").Select(key => key.GetString())), details.GetProperty("countries")[0].GetString(), details.GetProperty("people")[0].GetProperty("name").GetString(),
                details.GetProperty("vod").GetProperty("status").GetString()));
        Assert.Equal("About The Matrix", (await ola.GetAsync($"/api/movies/{media}?lang=en")).Body.GetProperty("overview").GetString());
        Assert.Equal("Matriks", await NamesAsync(ola, "genre=science_fiction&country=US&from=1999&to=1999&rating=8"));

        // Strona główna, powiadomienia i newsletter dalej dotyczą tylko serwerów.
        Assert.DoesNotContain("Matriks", (await ola.GetAsync("/api/home?lang=pl")).Body.GetRawText());

        // Oceny, lista i prośba przechodzą na tytuł z serwera, a dane z TMDB znikają.
        Assert.Equal(204, (await jan.SendAsync(HttpMethod.Put, "/api/watchlist", new { mediaId = media, saved = true })).Status);
        await UserSqlAsync($"INSERT INTO user_data.ratings (media_id, user_id, value) SELECT '{media}', user_id, 9 FROM user_data.watchlist");
        await ChangeAsync(_syncer, _syncer.Movie("nowy", "Matrix z serwera", "tt0133093", "603", extended: new { overview = "Opis z serwera", genres = new[] { "Akcja" } }));
        Assert.Equal(media, await MediaAsync("nowy"));
        details = await DetailsAsync(ola, media);
        // Tytuł jest zawsze według TMDB, a nazwa z serwera stoi przy tym serwerze.
        Assert.Equal("Matrix z serwera", details.GetProperty("servers")[0].GetProperty("titles")[0].GetString());
        Assert.Equal(("Matriks", 2021, "Opis z serwera", JsonValueKind.Null, 1), (details.GetProperty("title").GetString(), Int(details, "year"), details.GetProperty("overview").GetString(),
            details.GetProperty("coverUrl").ValueKind, details.GetProperty("servers").GetArrayLength()));
        Assert.Equal(1L, await SqlAsync($"SELECT count(*) FROM catalog.media_titles WHERE media_id = '{media}'"));
        Assert.Equal("Matriks", string.Join(", ", Items((await jan.GetAsync("/api/watchlist?lang=pl")).Body, "movies").Select(movie => movie.GetProperty("title").GetString())));
        Assert.Equal("9.0", (await TilesAsync(ola, "q=matrix")).Single().GetProperty("community").GetProperty("value").GetRawText());
        // Następne odświeżenie niczego z tego nie zmienia.
        await AgeAsync("next_check_at = now() - interval '1 second'");
        await DrainAsync();
        Assert.Equal("Opis z serwera", (await DetailsAsync(ola, media)).GetProperty("overview").GetString());
    }

    [Fact]
    public async Task Dwie_prosby_naraz_i_dwa_linki_daja_jeden_wpis_a_serial_ma_wlasny()
    {
        _answers["/3/movie/603?pl-PL"] = (200, Matrix);
        _answers["/3/find/tt0133093"] = (200, """{"movie_results":[{"id":603}],"tv_results":[]}""");
        _answers["/3/tv/603?pl-PL"] = (200, """{"id":603,"name":"Serial 603","original_name":"Serial 603","first_air_date":"2020-01-01","seasons":[]}""");
        await ImportSeenAsync();
        await EnableAsync();
        var (ola, _) = await ViewerAsync(_syncer);
        var (jan, _) = await ViewerAsync(_syncer);
        // IMDb sprawdzone, zanim portal poznał ten sam film z TMDB.
        var imdb = await CardAsync(jan, new { link = "https://www.imdb.com/title/tt0133093/" });
        var tmdb = await CardAsync(ola, Link(603));
        var series = await CardAsync(ola, new { link = "https://www.themoviedb.org/tv/603" });
        var replies = await Task.WhenAll(AskAsync(ola, tmdb, _syncer.InstanceId), AskAsync(jan, imdb, _syncer.InstanceId), AskAsync(ola, series, _syncer.InstanceId));
        Assert.All(replies, reply => Assert.Equal(200, reply.Status));
        await TidyAsync();
        Assert.Equal("Matriks, Serial 603", await NamesAsync(ola));
        Assert.Equal(2L, await SqlAsync("SELECT count(*) FROM catalog.media WHERE from_tmdb"));
    }

    [Fact]
    public async Task Tytul_zostaje_po_wycofaniu_a_ukryty_zostaje_ukryty()
    {
        _answers["/3/movie/603?pl-PL"] = (200, Matrix);
        await ImportSeenAsync();
        await EnableAsync();
        var (ola, _) = await ViewerAsync(_syncer);
        await AskForAsync(ola, 603);
        var media = (await TilesAsync(ola)).Single().GetProperty("mediaId").GetGuid();
        var request = (await MyRequestsAsync(ola)).Single().GetProperty("request").GetProperty("requestId").GetGuid();
        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Delete, $"/api/requests/{request}", null)).Status);
        await TidyAsync();
        Assert.Equal(("Matriks", "can"), (await NamesAsync(ola), AskOf((await TilesAsync(ola)).Single())));

        Assert.Equal(204, (await _admin.PostAsync($"/api/admin/movies/{media}/changes", new { changes = new[] { new { field = "hidden", value = true } } })).Status);
        await AskForAsync(ola, 603);
        await SaveAsync(false);
        await SaveAsync();
        await TidyAsync();
        Assert.Equal("", await NamesAsync(ola));
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM catalog.media"));
    }

    [Fact]
    public async Task Bez_tmdb_prosba_dziala_a_tytul_wchodzi_po_sprawdzeniu()
    {
        _answers["/3/movie/603?pl-PL"] = (200, Matrix);
        _answers["/3/movie/604?pl-PL"] = (200, Matrix.Replace("603", "604").Replace("Matriks", "Wycofany"));
        await ImportSeenAsync();
        var (ola, _) = await ViewerAsync(_syncer);
        foreach (var movie in new[] { 603, 604 })
            Assert.Equal(200, (await AskAsync(ola, (await CheckAsync(ola, Link(movie))).Body, _syncer.InstanceId)).Status);
        var withdrawn = (await MyRequestsAsync(ola)).Single(row => row.GetProperty("title").GetProperty("link").GetString()!.EndsWith("604")).GetProperty("request").GetProperty("requestId").GetGuid();
        await ola.SendAsync(HttpMethod.Delete, $"/api/requests/{withdrawn}", null);
        await TidyAsync();
        Assert.Equal("", await NamesAsync(ola));
        await EnableAsync();
        await UserSqlAsync("SELECT user_data.tidy_requests()");
        await DrainDetailsAsync();
        Assert.Equal("Matriks", await NamesAsync(ola));
    }

    [Fact]
    public async Task Wylaczenie_tmdb_chowa_tytul_a_wlaczenie_przywraca_z_ocena()
    {
        _answers["/3/movie/603"] = (200, Full(603, "Matriks", "The Matrix", poster: "/matrix.jpg"));
        _answers["/3/movie/603?pl-PL"] = (200, Matrix);
        _images["matrix.jpg"] = (200, Image(342, 513));
        await ImportSeenAsync(_syncer.Movie("mam", "Mam to", tmdb: "1"));
        await EnableAsync();
        var (ola, _) = await ViewerAsync(_syncer);
        await AskForAsync(ola, 603);
        await DrainAsync();
        var media = (await TilesAsync(ola, "q=matriks")).Single().GetProperty("mediaId").GetGuid();
        await ola.SendAsync(HttpMethod.Put, "/api/watchlist", new { mediaId = media, saved = true });

        await SaveAsync(false);
        Assert.Equal(("Mam to", 404), (await NamesAsync(ola), (await ola.GetAsync($"/api/movies/{media}")).Status));
        // Prośba nadal działa, a na liście zostaje sam wpis.
        Assert.Single(await MyRequestsAsync(ola));
        Assert.True(Assert.Single(Items((await ola.GetAsync("/api/watchlist?lang=pl")).Body, "movies")).GetProperty("isHidden").GetBoolean());
        await SaveAsync();
        Assert.Equal("Mam to, Matriks", await NamesAsync(ola));

        // Z limitem treść po 180 dniach znika z bazy, a po powrocie TMDB przychodzi od nowa do tego samego wpisu.
        await LimitAsync();
        await SqlAsync("UPDATE catalog.media SET tmdb_at = now() - interval '181 days', poster_at = now() - interval '181 days' WHERE from_tmdb; DELETE FROM catalog.vod_checks");
        await TidyAsync();
        Assert.Equal("Mam to", await NamesAsync(ola));
        Assert.Equal(0L, await SqlAsync($"SELECT (SELECT count(*) FROM catalog.media_titles WHERE media_id = '{media}') + (SELECT count(*) FROM catalog.media_details WHERE media_id = '{media}') + (SELECT count(cover_sha256) FROM catalog.media WHERE media_id = '{media}')"));
        await DrainAsync();
        await DrainDetailsAsync();
        var tile = (await TilesAsync(ola, "q=matriks")).Single();
        Assert.Equal((media, true, JsonValueKind.String), (tile.GetProperty("mediaId").GetGuid(), tile.GetProperty("saved").GetBoolean(), tile.GetProperty("coverUrl").ValueKind));
    }

    [Fact]
    public async Task Jedna_osoba_nie_zasypie_katalogu()
    {
        for (var id = 1; id <= 21; id++) _answers[$"/3/movie/{id}?pl-PL"] = (200, Matrix.Replace("603", $"{id}").Replace("tt0133093", ""));
        await ImportSeenAsync();
        await EnableAsync();
        await UserSqlAsync("UPDATE user_data.request_settings SET max_open = 100");
        var (ola, _) = await ViewerAsync(_syncer);
        for (var id = 1; id <= 20; id++) await AskForAsync(ola, id);
        var refused = await AskAsync(ola, await CardAsync(ola, Link(21)), _syncer.InstanceId);
        Assert.Equal((429, "too_many_new_titles"), (refused.Status, refused.ErrorCode));
        // O tytuł, który już jest w katalogu, prosić można.
        var request = (await MyRequestsAsync(ola))[0].GetProperty("request").GetProperty("requestId").GetGuid();
        await ola.SendAsync(HttpMethod.Delete, $"/api/requests/{request}", null);
        for (var id = 1; id <= 20; id++) Assert.Equal(200, (await AskAsync(ola, (await CheckAsync(ola, Link(id))).Body, _syncer.InstanceId)).Status);
        Assert.Equal(20L, await SqlAsync("SELECT count(*) FROM catalog.media"));
    }

    [Fact]
    public async Task Kolekcja_wchodzi_w_calosci_i_nie_ciagnie_nastepnych()
    {
        _answers["/3/movie/1"] = (200, Full(1, "Raz", "One", "2001-01-01", collection: 7));
        // Część należy według TMDB także do innej kolekcji, której portal nie otwiera.
        _answers["/3/movie/2"] = (200, Full(2, "Dwa", "Two", "2003-01-01", poster: "/dwa.jpg", collection: 8));
        _answers["/3/movie/3"] = (200, Full(3, "Trzy", "Three", Day(400), collection: 7));
        _images["dwa.jpg"] = (200, Image(342, 513));
        AnswerCollection(7, (1, "Raz", "2001-01-01"), (2, "Dwa", "2003-01-01"), (3, "Trzy", Day(400)), (4, "Ukryta", "2004-01-01"));
        await ImportSeenAsync(_syncer.Movie("a", "Mój", tmdb: "1", year: 2001));
        await EnableAsync();
        await SqlAsync("""
            WITH m AS (INSERT INTO catalog.media (media_id, type, hidden_at) VALUES (gen_random_uuid(), 'movie', now()) RETURNING media_id)
            INSERT INTO catalog.external_ids (type, provider, value, media_id) SELECT 'movie', 'tmdb', '4', media_id FROM m
            """);
        await DrainAsync();
        _requests.Clear();
        await DrainDetailsAsync();
        Assert.Equal(2, _requests.Count);
        var (ola, _) = await ViewerAsync(_syncer);
        // Części czekają na odpowiedź TMDB.
        Assert.Equal(("Raz", "", "Raz"), (await NamesAsync(ola), await NamesAsync(ola, "announcements=true"), await NamesAsync(ola, "available=true")));
        Assert.Equal(2L, await SqlAsync("SELECT count(*) FROM catalog.media WHERE incomplete"));

        // Tytuł, na który ktoś czeka, wyprzedza części. Administrator widzi, ile ich zostało.
        _requests.Clear();
        _imageRequests.Clear();
        _answers["/3/movie/603"] = (200, Full(603, "Matriks", "The Matrix"));
        _answers["/3/movie/603?pl-PL"] = (200, Matrix);
        await _worker.TakeAsync(Cancel);
        await SqlAsync("UPDATE catalog.tmdb_queue SET claimed_until = NULL");
        Assert.Equal((2, 2), (Int((await StateAsync()).GetProperty("titles"), "waiting"), Int((await StateAsync()).GetProperty("titles"), "parts")));
        await AskForAsync(ola, 603);
        _requests.Clear();
        _imageRequests.Clear();
        await DrainAsync();
        Assert.Equal(["603", "2", "3"], _requests.Select(line => line.Split('/', '?')[3]));
        await DrainDetailsAsync();
        // Część to jedno zapytanie i jeden plakat.
        Assert.Equal((3, "/t/p/w342/dwa.jpg"), (_requests.Count, Assert.Single(_imageRequests)));
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM catalog.film_collections"));
        Assert.True((bool)(await SqlAsync("SELECT bool_and(next_check_at > now() + interval '1 day') FROM catalog.vod_checks"))!);
        Assert.Equal(("Dwa, Matriks, Raz, Trzy", "Trzy", "Raz"), (await NamesAsync(ola), await NamesAsync(ola, "announcements=true"), await NamesAsync(ola, "available=true")));
        var collection = (await ola.GetAsync("/api/collections/7?lang=pl")).Body;
        Assert.Equal(["Raz here", "Dwa catalog", "Ukryta missing", "Trzy announced"], Items(collection, "parts").Select(part => $"{part.GetProperty("title").GetString()} {part.GetProperty("state").GetString()}"));
        Assert.DoesNotContain("Dwa", (await ola.GetAsync("/api/home?lang=pl")).Body.GetRawText());
        Assert.DoesNotContain("Trzy", (await ola.GetAsync("/api/home?lang=pl")).Body.GetRawText());

        // Nowa część z TMDB wchodzi przy zwykłym odświeżeniu.
        AnswerCollection(7, (1, "Raz", "2001-01-01"), (2, "Dwa", "2003-01-01"), (3, "Trzy", Day(400)), (4, "Ukryta", "2004-01-01"), (5, "Pięć", ""));
        _answers["/3/movie/5"] = (200, Full(5, "Pięć", "Five", "", collection: 7));
        await SqlAsync("UPDATE catalog.film_collections SET next_check_at = now()");
        await DrainDetailsAsync();
        await DrainAsync();
        Assert.Equal("Pięć, Trzy", await NamesAsync(ola, "announcements=true"));

        // Gdy ostatni film znika z katalogu, znikają części, na których nikomu nie zależy.
        var two = (await TilesAsync(ola, "q=dwa")).Single().GetProperty("mediaId").GetGuid();
        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Put, "/api/ratings", new { mediaId = two, value = 8 })).Status);
        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Put, "/api/watchlist", new { mediaId = two, saved = true })).Status);
        await ola.SendAsync(HttpMethod.Put, "/api/history", new { mediaId = two, watched = true, parts = new[] { "" } });
        Assert.Equal("Dwa", await NamesAsync(ola, "history=watched"));
        await TidyAsync();
        Assert.Equal("Dwa, Matriks, Pięć, Raz, Trzy", await NamesAsync(ola));
        await SqlAsync($"UPDATE catalog.media SET hidden_at = now() WHERE media_id = '{await MediaAsync("a")}'");
        await TidyAsync();
        await TidyAsync();
        Assert.Equal("Dwa, Matriks", await NamesAsync(ola));
    }

    [Fact]
    public async Task Premiera_wciaga_cala_kolekcje_z_okladkami_a_jeden_film_to_nie_kolekcja()
    {
        _answers["/3/movie/1"] = (200, Full(1, "Raz", "One", "2001-01-01", poster: "/raz.jpg", collection: 7));
        _images["raz.jpg"] = (200, Image(342, 513));
        // Część należy też do innej kolekcji, a tej portal nie otwiera.
        _answers["/3/movie/2"] = (200, Full(2, "Dwa", "Two", "2003-01-01", collection: 10));
        _answers["/3/movie/3"] = (200, Full(3, "Trzy", "Three", Day(40), collection: 7));
        _answers["/3/movie/9"] = (200, Full(9, "Samotny", "Lonely", Day(40), collection: 8));
        _answers["/3/movie/20"] = (200, Full(20, "Zapowiadany", "Coming", Day(40), collection: 9));
        _answers["/3/movie/21"] = (200, Full(21, "Jeszcze dalszy", "Further", "", collection: 9));
        AnswerCollection(7, (1, "Raz", "2001-01-01"), (2, "Dwa", "2003-01-01"), (3, "Trzy", Day(40)));
        AnswerCollection(8, (9, "Samotny", Day(40)));
        AnswerCollection(9, (20, "Zapowiadany", Day(40)), (21, "Jeszcze dalszy", ""));
        await EnableAsync();
        // Atrapa nie podaje dat kinowych, więc porządkowanie uznałoby te tytuły za wycofane premiery.
        await SqlAsync("UPDATE catalog.premiere_settings SET enabled = false");
        foreach (var (id, title) in new[] { (3, "Trzy"), (9, "Samotny"), (20, "Zapowiadany") })
            await SqlAsync($"SELECT catalog.add_title('movie', {id}, NULL, '{title}', '{title}', NULL, current_date + 40, true, 'premiere', NULL, now())");
        await DrainAsync();
        async Task<string[]> ListAsync() => [.. Items((await _admin.GetAsync("/api/collections?lang=pl")).Body, "collections").Select(row => $"{Int(row, "collectionId")} {Int(row, "owned")}/{Int(row, "total")} +{Int(row, "announced")}").Order()];
        Assert.Empty(await ListAsync());
        await DrainDetailsAsync();
        // Kolekcja z samych zapowiedzi też jest kolekcją. Ta, w której TMDB zna tylko jeden film, nie.
        Assert.Equal(["7 0/2 +1", "9 0/0 +2"], await ListAsync());
        await DrainAsync();
        await DrainDetailsAsync();
        Assert.Equal("Dwa, Jeszcze dalszy, Raz, Samotny, Trzy, Zapowiadany", await NamesAsync(_admin));
        Assert.Equal("/t/p/w342/raz.jpg", Assert.Single(_imageRequests));
        Assert.Equal(3L, await SqlAsync("SELECT count(*) FROM catalog.film_collections"));
        var parts = Items((await _admin.GetAsync("/api/collections/7?lang=pl")).Body, "parts");
        Assert.Equal(["Raz catalog", "Dwa catalog", "Trzy announced"], parts.Select(part => $"{part.GetProperty("title").GetString()} {part.GetProperty("state").GetString()}"));

        // Premiera, która wypada z katalogu, zabiera części, na których nikomu nie zależy.
        await SqlAsync("UPDATE catalog.media SET hidden_at = now() WHERE added_by = 'premiere'");
        await TidyAsync();
        Assert.Equal("", await NamesAsync(_admin));
    }

    [Fact]
    public async Task Duza_paczka_czesci_czeka_na_wybor_i_ma_tempo_skanu()
    {
        _answers["/3/movie/1"] = (200, Full(1, "Raz", "One", collection: 7));
        AnswerCollection(7, [.. Enumerable.Range(1, 6).Select(id => (id, $"Część {id}", "2001-01-01"))]);
        for (var id = 2; id <= 6; id++) _answers[$"/3/movie/{id}"] = (200, Full(id, $"Część {id}", $"Part {id}"));
        await ImportSeenAsync(_syncer.Movie("a", "Mój", tmdb: "1"));
        await EnableAsync();
        await DrainAsync();
        await SqlAsync("UPDATE catalog.vod_settings SET batch_limit = 3");
        await DrainDetailsAsync();
        _requests.Clear();
        await DrainAsync();
        Assert.Empty(_requests);
        var scan = await ScanAsync();
        Assert.Equal(("choice", 5, 5), (scan.GetProperty("state").GetString(), Int(scan, "total"), Int((await StateAsync()).GetProperty("titles"), "parts")));
        Assert.Equal(204, (await ScanAsync(scan, "start", new { mode = "normal", dailyLimit = 2 })).Status);
        await DrainAsync();
        Assert.Equal(2, _requests.Count);
        // Na stronie kolekcji są wszystkie nazwy, a w katalogu tylko części, o których TMDB już odpowiedziało.
        Assert.Equal((6, 3), (Items((await _admin.GetAsync("/api/collections/7?lang=pl")).Body, "parts").Length, (await TilesAsync(_admin)).Length));
    }

    [Fact]
    public async Task Wpisy_o_tym_samym_filmie_lacza_sie_z_zachowaniem_ocen()
    {
        // Film z samym ID z IMDb jest już w katalogu, ale TMDB jeszcze nie powiedziało, że to część kolekcji.
        _answers["/3/movie/1"] = (200, Full(1, "Raz", "One", collection: 7));
        _answers["/3/movie/2"] = (200, Full(2, "Dwa", "Two", collection: 7));
        _answers["/3/find/tt0000022"] = (200, """{"movie_results":[{"id":2}],"tv_results":[]}""");
        AnswerCollection(7, (1, "Raz", "2001-01-01"), (2, "Dwa", "2003-01-01"));
        await ImportSeenAsync(_syncer.Movie("a", "Raz z serwera", tmdb: "1"));
        await EnableAsync();
        await DrainAsync();
        await DrainDetailsAsync();
        // Część widać dopiero po odpowiedzi TMDB.
        await DrainAsync();
        var (ola, _) = await ViewerAsync(_syncer);
        var part = (await TilesAsync(ola, "q=dwa")).Single().GetProperty("mediaId").GetGuid();
        await ola.SendAsync(HttpMethod.Put, "/api/ratings", new { mediaId = part, value = 8 });
        await ChangeAsync(_syncer, _syncer.Movie("b", "Dwa z serwera", "tt0000022"));
        Assert.Equal(3, (await TilesAsync(ola)).Length);
        await DrainAsync();
        Assert.Equal("Dwa, Raz", await NamesAsync(ola));
        Assert.Equal(1L, await UserSqlAsync($"SELECT count(*) FROM user_data.ratings WHERE media_id = '{await MediaAsync("b")}'"));

        // Dwa numery z jednego pliku na dwóch wpisach: ten z TMDB ustępuje, więc nie ma konfliktu do moderacji.
        await SqlAsync("SELECT catalog.add_title('movie', 30, NULL, 'Trzydzieści', 'Thirty', 2000, NULL, false, 'request', NULL, now())");
        await ChangeAsync(_syncer, _syncer.Movie("c", "Trzydzieści z serwera", "tt0000030"));
        await ChangeAsync(_syncer, _syncer.Movie("d", "Trzydzieści z serwera", "tt0000030", "30"));
        Assert.Equal(await MediaAsync("c"), await MediaAsync("d"));
        // Ten sam numer z TMDB, a inny z IMDb: liczy się serwer.
        await SqlAsync("SELECT catalog.add_title('movie', 40, 'tt0000041', 'Czterdzieści', NULL, 2000, NULL, false, 'request', NULL, now())");
        await ChangeAsync(_syncer, _syncer.Movie("e", "Czterdzieści z serwera", "tt0000040", "40"));
        // Ten sam numer z IMDb, a inny z TMDB: to dwa tytuły.
        await SqlAsync("SELECT catalog.add_title('movie', 50, 'tt0000050', 'Pięćdziesiąt', NULL, 2000, NULL, false, 'request', NULL, now())");
        await ChangeAsync(_syncer, _syncer.Movie("f", "Inny", "tt0000050", "51"));
        Assert.Equal("Czterdzieści z serwera, Dwa, Inny, Pięćdziesiąt, Raz, Trzydzieści z serwera", await NamesAsync(ola));
    }

    [Fact]
    public async Task Filtr_brakow_jest_tylko_dla_administratorow_i_nie_zdradza_cudzych_serwerow()
    {
        _answers["/3/movie/603"] = (200, Full(603, "Matriks", "The Matrix"));
        _answers["/3/movie/603?pl-PL"] = (200, Matrix);
        _answers["/3/movie/1"] = (200, Full(1, "Oba", "Both", collection: 7));
        _answers["/3/movie/9"] = (200, Full(9, "Część", "Part", collection: 7));
        AnswerCollection(7, (1, "Oba", "2001-01-01"), (9, "Część", "2003-01-01"));
        var other = await Syncer.CreateAsync(_api, _admin);
        var third = await Syncer.CreateAsync(_api, _admin);
        await ImportSeenAsync(_syncer.Movie("oba", "Oba", tmdb: "1"), _syncer.Movie("moj", "Tylko mój", tmdb: "2"), _syncer.Movie("znikl", "Znikł", tmdb: "3"), Series("pusty", "4"));
        await other.FullAsync(other.Movie("oba2", "Oba", tmdb: "1"), other.Movie("cudzy", "Cudzy", tmdb: "5"));
        await ProcessAsync();
        await _syncer.ChangesAsync(_syncer.NextRevision(), [], "znikl");
        await ProcessAsync();
        await EnableAsync();
        await DrainAsync();
        await DrainDetailsAsync();
        await DrainAsync();
        var (ola, _) = await ViewerAsync(_syncer);
        await AskForAsync(ola, 603);
        await DrainAsync();
        var (keeper, _) = await PersonAsync(false, _syncer.InstanceId);
        var (both, _) = await PersonAsync(false, _syncer.InstanceId, third.InstanceId);
        var (moderator, _) = await PersonAsync(true);

        foreach (var query in new[] { "absent=any", "absent=mine", $"absent={_syncer.InstanceId}", "origin=gone", "requested=true" })
            foreach (var path in new[] { "/api/movies", "/api/movies/filters", "/api/movies/rescue", "/api/watchlist" })
                foreach (var browser in new[] { ola, moderator })
                    Assert.Equal((403, "forbidden"), (await browser.GetAsync($"{path}?{query}") is var reply ? reply.Status : 0, reply.ErrorCode));
        // Cudzy serwer i taki, którego nie ma, wyglądają tak samo.
        Assert.Equal((403, 403), ((await keeper.GetAsync($"/api/movies?absent={other.InstanceId}")).Status, (await keeper.GetAsync($"/api/movies?absent={Guid.NewGuid()}")).Status));
        Assert.Equal(400, (await _admin.GetAsync("/api/movies?absent=byle-co")).Status);

        const string nowhere = "Część, Matriks, Serial pusty, Znikł";
        Assert.Equal((nowhere, nowhere), (await NamesAsync(keeper, "absent=any"), await NamesAsync(_admin, "absent=any")));
        Assert.Equal("Cudzy, " + nowhere, await NamesAsync(keeper, $"absent={_syncer.InstanceId}"));
        Assert.Equal("Cudzy, " + nowhere, await NamesAsync(both, "absent=mine"));
        Assert.Equal("Część, Matriks, Serial pusty, Tylko mój, Znikł", await NamesAsync(_admin, $"absent={other.InstanceId}"));
        Assert.Equal(("Matriks", "Część", "Serial pusty, Znikł"), (await NamesAsync(keeper, "origin=request"), await NamesAsync(keeper, "origin=collection"), await NamesAsync(keeper, "origin=gone")));
        Assert.Equal("Matriks", await NamesAsync(keeper, "requested=true&absent=any&genre=action"));
        var (elsewhere, _) = await PersonAsync(false, other.InstanceId);
        Assert.Equal("", await NamesAsync(elsewhere, "requested=true"));

        // Liczby zgadzają się z wynikami, a nazwy serwerów są tylko własne.
        var missing = (await both.GetAsync("/api/movies/filters?lang=pl&type=all&absent=any")).Body.GetProperty("missing");
        Assert.Equal((4, 5, 1), (Int(missing, "any"), Int(missing, "mine"), Int(missing, "requested")));
        Assert.Equal([5, 7], Items(missing, "servers").Select(server => Int(server, "count")).Order());
        Assert.Equal(["request 1", "collection 1", "work 0", "premiere 0", "gone 2"], Items(missing, "origins").Select(origin => $"{origin.GetProperty("value").GetString()} {Int(origin, "count")}"));
        Assert.Equal(1, Int((await keeper.GetAsync("/api/movies/filters?type=series&absent=any")).Body.GetProperty("missing"), "any"));
        Assert.Equal(3, (await _admin.GetAsync("/api/movies/filters?type=all")).Body.GetProperty("missing").GetProperty("servers").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, (await ola.GetAsync("/api/movies/filters")).Body.GetProperty("missing").ValueKind);
        // Tytuł tylko z cudzego serwera wygląda dla zwykłej osoby tak samo jak część kolekcji.
        var tiles = (await TilesAsync(ola)).ToDictionary(tile => tile.GetProperty("title").GetString()!);
        Assert.Equal(("can", "can", 0, 0), (AskOf(tiles["Cudzy"]), AskOf(tiles["Część"]), Int(tiles["Cudzy"], "serverCount"), Int(tiles["Część"], "serverCount")));
        Assert.Equal(tiles["Cudzy"].EnumerateObject().Select(field => field.Name), tiles["Część"].EnumerateObject().Select(field => field.Name));
    }
}
