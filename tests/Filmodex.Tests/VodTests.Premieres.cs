using Npgsql;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Filmodex.Tests;

/// <summary>Wyszukiwanie premier: co jest premierą, limit, kraje, platformy i sprzątanie.</summary>
public sealed partial class VodTests
{
    private sealed record Announced(string Type, int Id, double Popularity, string? Released, (string Country, int Type, string Day)[] Dates, int[] Networks, string[] Aired);

    /// <summary>Wszystko, co atrapa zna w wyszukiwaniu. Odpowiada na nie tak, jak opisuje dokumentacja: warunki, kolejność i strony po 20.</summary>
    private readonly List<Announced> _announced = [];

    private (int, string) Discover(HttpRequest request)
    {
        if (_answers.TryGetValue("discover", out var fixedAnswer)) return fixedAnswer;
        string? One(string name) => request.Query[name];
        Assert.Equal(("false", "popularity.desc"), (One("include_adult"), One("sort_by")));
        bool Between(string? day, string field) => day is not null && string.CompareOrdinal(day, One(field + ".gte")) >= 0 && string.CompareOrdinal(day, One(field + ".lte")) <= 0;
        var isSeries = request.Path.Value!.EndsWith("/tv");
        var kinds = One("with_release_type")?.Split('|').Select(int.Parse).ToArray() ?? [];
        var found = _announced.Where(title => title.Type == (isSeries ? "series" : "movie") && (isSeries
            ? title.Networks.Contains(int.Parse(One("with_networks")!)) && (One("air_date.gte") is not null ? title.Aired.Any(day => Between(day, "air_date")) : Between(title.Released, "first_air_date"))
            : One("region") is { } region ? title.Dates.Any(date => date.Country == region && kinds.Contains(date.Type) && Between(date.Day, "release_date")) : Between(title.Released, "primary_release_date")))
            .OrderByDescending(title => title.Popularity).ToArray();
        var page = int.Parse(One("page")!);
        return (200, JsonSerializer.Serialize(new
        {
            page, total_pages = (found.Length + 19) / 20, total_results = found.Length,
            results = found.Skip((page - 1) * 20).Take(20).Select(title => new Dictionary<string, object?> { ["id"] = title.Id, ["popularity"] = title.Popularity, [isSeries ? "first_air_date" : "release_date"] = title.Released }),
        }));
    }

    private void Upcoming(int id, string title, double popularity, string released, params (string Country, int Type, string Day)[] dates)
    {
        _answers[$"/3/movie/{id}"] = (200, Film(id, title, released, dates));
        _announced.RemoveAll(other => (other.Type, other.Id) == ("movie", id));
        _announced.Add(new Announced("movie", id, popularity, released, dates, [], []));
    }

    private void UpcomingSeries(int id, string name, double popularity, int network, string networkName, params (int Season, int Episode, string Day)[] episodes)
    {
        _answers[$"/3/tv/{id}"] = (200, JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["id"] = id, ["name"] = name, ["original_name"] = name, ["original_language"] = "pl", ["first_air_date"] = episodes.Min(episode => episode.Day), ["networks"] = new[] { new { id = network, name = networkName } },
            ["watch/providers"] = new { results = new { } }, ["external_ids"] = new { },
            ["seasons"] = episodes.Where(episode => episode.Episode == 1).Select(episode => new { season_number = episode.Season, episode_count = 8, air_date = episode.Day }),
            ["next_episode_to_air"] = episodes.Where(episode => string.CompareOrdinal(episode.Day, Day(0)) >= 0).OrderBy(episode => episode.Day).Select(episode => new { season_number = episode.Season, episode_number = episode.Episode, air_date = episode.Day }).FirstOrDefault(),
        }));
        _announced.RemoveAll(other => (other.Type, other.Id) == ("series", id));
        _announced.Add(new Announced("series", id, popularity, episodes.Min(episode => episode.Day), [], [network], [.. episodes.Select(episode => episode.Day)]));
    }

    private async Task SearchPremieresAsync()
    {
        while (await _finder.ProcessNextAsync(Cancel))
        {
        }
    }

    /// <summary>Wszystkie listy od nowa, jak po kilku dniach.</summary>
    private async Task SearchAgainAsync()
    {
        await SqlAsync("UPDATE catalog.premiere_searches SET next_at = now(); UPDATE catalog.probes SET next_at = now()");
        await SearchPremieresAsync();
    }

    private static object Premieres(string[]? countries = null, string[]? platforms = null, int months = 6, int movies = 40, int series = 30, bool enabled = true) =>
        new { enabled, countries, platforms = platforms ?? ["netflix"], months, movieLimit = movies, seriesLimit = series };
    private async Task SavePremieresAsync(object settings) => Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, "/api/admin/premieres", settings)).Status);

    /// <summary>Tytuł, rola, rodzaje i miejsca. Kalendarz od dziś przez dwa miesiące.</summary>
    private static async Task<string[]> RolesAsync(Browser browser, int from = 0)
    {
        var calendar = await CalendarAsync(browser, Day(from), Day(from + 60));
        var titles = Items(calendar, "titles").ToDictionary(title => title.GetProperty("mediaId").GetGuid(), title => title.GetProperty("title").GetString());
        return [.. Items(calendar, "entries").Select(entry => $"{titles[entry.GetProperty("mediaId").GetGuid()]}: {entry.GetProperty("role").GetString()} {Joined(entry, "kinds")} {Joined(entry, "places")}").Order(StringComparer.Ordinal)];
    }

    private async Task StartAsync()
    {
        var movie = JsonSerializer.SerializeToNode(_syncer.Movie("mam", "Mam to", tmdb: "1"))!;
        movie["addedAt"] = DateTime.UtcNow.AddDays(-1).ToString("yyyy-MM-ddTHH:mm:ssZ");
        await ImportSeenAsync(movie);
        await EnableAsync();
        await DrainAsync();
        _requests.Clear();
    }

    [Theory]
    // Dawno w Polsce i znowu w kinach: wznowienie, a pierwsza data zostaje.
    [InlineData("""[{"country":"PL","kind":"cinema","day":"1994-05-01","year":1994},{"country":"PL","kind":"cinema","day":"2031-03-01","year":2031}]""", "PL cinema 1994-05-01 premiere; PL cinema 2031-03-01 again; world cinema 1994-05-01 premiere")]
    // Kino, a potem VOD.
    [InlineData("""[{"country":"PL","kind":"cinema","day":"2031-01-01","year":2031},{"country":"PL","kind":"digital","day":"2031-04-01","year":2031}]""", "PL cinema 2031-01-01 premiere; PL digital 2031-04-01 later; world cinema 2031-01-01 premiere; world digital 2031-04-01 later")]
    // Od razu na platformę.
    [InlineData("""[{"country":"PL","kind":"digital","day":"2031-04-01","year":2031,"service":"Netflix"}]""", "PL digital 2031-04-01 premiere Netflix; world digital 2031-04-01 premiere Netflix")]
    // Za granicą miesiąc wcześniej.
    [InlineData("""[{"country":"US","kind":"cinema","day":"2031-02-01","year":2031},{"country":"PL","kind":"cinema","day":"2031-03-01","year":2031}]""", "PL cinema 2031-03-01 premiere; world cinema 2031-02-01 premiere")]
    // Za granicą półtora roku wcześniej, a w Polsce nigdy: TMDB zna listę wydań, więc to premiera. Po 30 latach już nie.
    [InlineData("""[{"country":"US","kind":"cinema","day":"2029-09-01","year":2029},{"country":"PL","kind":"cinema","day":"2031-03-01","year":2031}]""", "PL cinema 2031-03-01 premiere; world cinema 2029-09-01 premiere")]
    [InlineData("""[{"country":"US","kind":"cinema","day":"1994-05-01","year":1994},{"country":"PL","kind":"cinema","day":"2031-03-01","year":2031}]""", "PL cinema 2031-03-01 again; world cinema 1994-05-01 premiere")]
    // TMDB zna tylko nowe wydanie, ale data ze strony filmu mówi, że film jest stary. Uwaga przy dacie znaczy to samo.
    [InlineData("""[{"country":"","kind":"primary","day":"1977-05-25","year":1977},{"country":"PL","kind":"cinema","day":"2031-03-01","year":2031}]""", "PL cinema 2031-03-01 again; world cinema 2031-03-01 again")]
    [InlineData("""[{"country":"PL","kind":"cinema","day":"2031-03-01","year":2031,"again":true}]""", "PL cinema 2031-03-01 again; world cinema 2031-03-01 again")]
    // Płyta to nie premiera, ale mówi, że film już był.
    [InlineData("""[{"country":"PL","kind":"physical","day":"2030-01-01","year":2030},{"country":"PL","kind":"cinema","day":"2031-03-01","year":2031}]""", "PL cinema 2031-03-01 later; world cinema 2031-03-01 later")]
    // Sam rok w kinie: nie wiadomo, czy VOD z tego roku było przed kinem.
    [InlineData("""[{"country":"PL","kind":"cinema","year":2031},{"country":"PL","kind":"digital","day":"2031-04-01","year":2031}]""", "PL cinema  unsure; PL digital 2031-04-01 unsure; world cinema  unsure; world digital 2031-04-01 later")]
    // Sama data ze strony filmu.
    [InlineData("""[{"country":"","kind":"primary","day":"2031-03-01","year":2031}]""", "world release 2031-03-01 unsure")]
    public async Task Pierwsze_wydanie_to_premiera_a_nastepne_juz_nie(string releases, string expected) => Assert.Equal(expected, await SqlAsync($"""
        SELECT string_agg(coalesce(country, 'world') || ' ' || kind || ' ' || coalesce(day::text, '') || ' ' || role || coalesce(' ' || service, ''), '; ' ORDER BY country, kind, day)
        FROM catalog.place_releases('{releases}', '{"{PL}"}')
        """));

    [Fact]
    public async Task Do_katalogu_trafiaja_premiery_a_nie_wznowienia_i_vod_po_kinie()
    {
        Upcoming(10, "Nowy", 50, Day(20), ("PL", 3, Day(20)), ("PL", 4, Day(50)));
        Upcoming(11, "Tylko świat", 40, Day(21), ("US", 3, Day(21)));
        Upcoming(12, "Od miesiąca za granicą", 30, Day(-30), ("US", 3, Day(-30)), ("PL", 3, Day(12)));
        Upcoming(13, "Klasyk", 90, "1994-05-01", ("US", 3, "1994-05-01"), ("PL", 3, Day(15)));
        Upcoming(14, "Już był w kinie", 80, Day(-90), ("PL", 3, Day(-90)), ("PL", 4, Day(10)));
        Upcoming(15, "Prosto na platformę", 20, Day(25), ("PL", 4, Day(25)));
        UpcomingSeries(20, "Nowy sezon", 60, 213, "Netflix", (1, 1, "2020-01-01"), (2, 1, Day(9)));
        UpcomingSeries(21, "Trwa", 70, 213, "Netflix", (1, 1, Day(-20)), (1, 5, Day(5)));
        UpcomingSeries(22, "Premiera serialu", 10, 213, "Netflix", (1, 1, Day(30)));
        UpcomingSeries(23, "Inna sieć", 99, 999, "Inna", (1, 1, Day(8)));
        await StartAsync();
        await SearchPremieresAsync();

        Assert.Equal(["Nowy", "Nowy sezon", "Od miesiąca za granicą", "Premiera serialu", "Prosto na platformę", "Tylko świat"], (await NamesAsync(_admin, "origin=premiere")).Split(", "));
        Assert.Equal(
        [
            "Nowy sezon: premiere air -", "Nowy: later digital PL", "Nowy: premiere cinema PL+world", "Od miesiąca za granicą: premiere cinema PL",
            "Premiera serialu: premiere air -", "Prosto na platformę: premiere digital PL+world", "Tylko świat: premiere cinema world",
        ], await RolesAsync(_admin));
        var calendar = await CalendarAsync(_admin, Day(0), Day(60));
        // „Nie ma jeszcze daty dla Polski” tylko przy filmie, dla którego jej naprawdę nie ma.
        Assert.Equal(["PL"], Items(calendar, "entries").Where(entry => Joined(entry, "places") == "world").SelectMany(entry => Items(entry, "missing")).Select(code => code.GetString()));
        Assert.All(Items(calendar, "entries").Where(entry => Joined(entry, "kinds") == "air"), entry => Assert.Equal("netflix", Assert.Single(Items(entry, "services")).GetProperty("service").GetString()));

        // Każdy znaleziony tytuł to jedno pytanie, a po dodaniu nie ma drugiego. Do sieci poszły tylko znane adresy.
        Assert.Equal(9, _requests.Count(request => !request.Contains("discover")));
        await DrainAsync();
        Assert.Equal(9, _requests.Count(request => !request.Contains("discover")));
        // Drugi raz tego samego dnia portal o nic nie pyta.
        _requests.Clear();
        await SearchPremieresAsync();
        Assert.Empty(_requests);
        // Nic nie wypycha tytułów z serwera: ani „Nowo dodanych”, ani podpowiedzi, ani wyróżnionego.
        var home = (await _admin.GetAsync("/api/home?lang=pl")).Body;
        Assert.DoesNotContain("Nowy", home.GetProperty("featured").GetRawText());
        Assert.DoesNotContain("Nowy", (await _admin.GetAsync("/api/suggestions?lang=pl&type=all")).Body.GetRawText());
        var rows = Items(home, "sections").ToDictionary(row => row.GetProperty("id").GetString()!, row => string.Join(", ", Items(row, "items").Select(item => item.GetProperty("movie").GetProperty("title").GetString())));
        Assert.Equal("Mam to", rows["newMovies"]);
        Assert.Equal("Nowy sezon, Od miesiąca za granicą, Nowy, Tylko świat, Prosto na platformę, Premiera serialu", rows["comingSoon"]);
    }

    [Fact]
    public async Task W_dniu_najpierw_sledzone_subskrypcje_i_wybrane_kraje_a_potem_swiat_wedlug_popularnosci()
    {
        Upcoming(1, "Mam to", 1, Day(-400));
        for (var id = 200; id < 212; id++) Upcoming(id, $"Świat {id}", id, Day(20), ("US", 3, Day(20)));
        Upcoming(300, "Polski", 1, Day(20), ("US", 3, Day(20)), ("PL", 3, Day(20)));
        Upcoming(301, "Polski później", 2, Day(20), ("US", 3, Day(20)), ("PL", 3, Day(45)));
        Upcoming(302, "Śledzony", 3, Day(20), ("US", 3, Day(20)));
        // Atrapa podaje Netflixa przy każdym filmie, a tego dnia ma go tylko serial.
        foreach (var film in _answers.Keys.Where(path => path.StartsWith("/3/movie/") && path != "/3/movie/1").ToArray()) _answers[film] = (200, _answers[film].Item2.Replace("Netflix", "MUBI"));
        UpcomingSeries(303, "Na Netfliksie", 4, 213, "Netflix", (1, 1, Day(20)));
        await StartAsync();
        await SearchPremieresAsync();
        await DrainAsync();
        var (fan, _) = await ViewerAsync(_syncer);
        var found = Items(await CalendarAsync(_admin, Day(20), Day(20)), "titles").ToDictionary(title => title.GetProperty("title").GetString()!, title => title.GetProperty("mediaId").GetGuid());
        Assert.Equal(16, found.Count);
        await TrackedAsync(fan, new { mediaId = found["Śledzony"] });
        Assert.Equal(204, (await SubscribeAsync(fan, "netflix")).Status);

        static string Names(JsonElement calendar, Func<JsonElement, bool>? only = null)
        {
            var titles = Items(calendar, "titles").ToDictionary(title => title.GetProperty("mediaId").GetGuid(), title => title.GetProperty("title").GetString());
            return string.Join(", ", Items(calendar, "entries").Where(only ?? (_ => true)).Select(entry => titles[entry.GetProperty("mediaId").GetGuid()]));
        }
        const string world = "Świat 211, Świat 210, Świat 209, Świat 208, Świat 207, Świat 206, Świat 205, Świat 204, Świat 203, Świat 202, Świat 201, Świat 200";
        var day = await CalendarAsync(fan, Day(20), Day(20));
        Assert.Equal($"Śledzony, Na Netfliksie, Polski później, Polski, {world}", Names(day));
        // Zwinąć wolno tylko to, co ma samą datę światową i nikogo tu nie dotyczy.
        Assert.Equal(world, Names(day, entry => entry.GetProperty("worldOnly").GetBoolean()));
        // Bez śledzenia i subskrypcji ten sam dzień ma inną kolejność.
        Assert.StartsWith("Polski później, Polski, Świat 211", Names(await CalendarAsync(_admin, Day(20), Day(20))));

        // „Wkrótce” bierze najpierw to samo, a z reszty najpopularniejsze.
        var soon = Items((await fan.GetAsync("/api/home?lang=pl")).Body, "sections").Single(row => row.GetProperty("id").GetString() == "comingSoon");
        var names = Items(soon, "items").Select(item => item.GetProperty("movie").GetProperty("title").GetString()).ToArray();
        Assert.Equal(["Śledzony", "Na Netfliksie", "Polski później", "Polski", "Świat 211"], names.Take(5));
        Assert.DoesNotContain("popularity", soon.GetRawText());
    }

    [Fact]
    public async Task Limit_miesiaca_wybiera_najpopularniejsze_ze_wszystkich_stron()
    {
        // Ten sam miesiąc przez cały test, także ostatniego dnia: środek następnego miesiąca.
        var day = DateTime.UtcNow.AddMonths(1);
        var middle = $"{day:yyyy-MM}-15";
        for (var id = 100; id < 145; id++) Upcoming(id, $"Film {id}", id, middle, ("PL", 3, middle));
        await StartAsync();
        await SavePremieresAsync(Premieres(movies: 25));
        await SearchPremieresAsync();
        Assert.Contains(_requests, request => request.Contains("primary_release_date") && request.Contains("page=2"));
        Assert.Equal(string.Join(',', Enumerable.Range(120, 25)), await FoundAsync());

        // Trochę popularniejszy się nie mieści, a dużo popularniejszy zajmuje miejsce najsłabszego. Śledzonego nie rusza.
        await TrackedAsync(_admin, new { mediaId = await SqlAsync("SELECT media_id FROM catalog.external_ids WHERE provider = 'tmdb' AND value = '120'") });
        Upcoming(200, "Trochę lepszy", 150, middle, ("PL", 3, middle));
        await SearchAgainAsync();
        Assert.Equal(string.Join(',', Enumerable.Range(120, 25)), await FoundAsync());
        Upcoming(201, "Hit", 900, middle, ("PL", 3, middle));
        await SearchAgainAsync();
        Assert.Equal($"120,{string.Join(',', Enumerable.Range(122, 23))},201", await FoundAsync());
    }

    private async Task<string> FoundAsync() => (string)(await SqlAsync("SELECT coalesce(string_agg(e.value, ',' ORDER BY e.value::int), '') FROM catalog.media m JOIN catalog.external_ids e USING (media_id) WHERE m.added_by = 'premiere' AND e.provider = 'tmdb'"))!;

    [Fact]
    public async Task Tytul_z_serwera_albo_z_prosby_nie_dubluje_sie_a_plik_przejmuje_znaleziony()
    {
        Upcoming(1, "Mam to", 50, Day(20), ("PL", 3, Day(20)));
        Upcoming(10, "Nowy", 50, Day(20), ("PL", 3, Day(20)), ("PL", 4, Day(20)));
        await StartAsync();
        await SearchPremieresAsync();
        // Znaleziony w kinie i na VOD jest raz, a tytułu z serwera nie ma drugi raz.
        Assert.Equal("Mam to, Nowy", await NamesAsync(_admin));
        Assert.Contains("Nowy: premiere cinema+digital PL+world", await RolesAsync(_admin));
        var before = await SqlAsync("SELECT media_id FROM catalog.media WHERE added_by = 'premiere'");
        await ImportAsync(_syncer.Movie("mam", "Mam to", tmdb: "1"), _syncer.Movie("nowy", "Nowy", tmdb: "10"));
        Assert.Equal(before, await MediaAsync("nowy"));
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM catalog.media WHERE from_tmdb"));
    }

    [Fact]
    public async Task Prosba_o_znaleziony_tytul_zostawia_go_na_zawsze()
    {
        Upcoming(603, "Matriks", 50, Day(20), ("PL", 3, Day(20)));
        await StartAsync();
        await SearchPremieresAsync();
        var (ola, _) = await ViewerAsync(_syncer);
        _answers["/3/movie/603?pl-PL"] = (200, Matrix);
        await AskForAsync(ola, 603);
        await SqlAsync("SELECT catalog.add_requested(NULL)");
        Assert.Equal("request", await SqlAsync("SELECT added_by FROM catalog.media WHERE from_tmdb"));

        // Premiera wycofana, ale o tytuł ktoś poprosił, więc zostaje.
        await SqlAsync("DELETE FROM catalog.releases");
        await OwnerSqlAsync("DELETE FROM catalog.premieres; UPDATE catalog.media SET created_at = created_at - interval '400 days'");
        await TidyAsync();
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM catalog.media WHERE from_tmdb"));
    }

    [Fact]
    public async Task Wycofana_premiera_znika_przesunieta_sie_przenosi_a_po_premierze_tytul_zostaje()
    {
        Upcoming(10, "Wycofany", 50, Day(20), ("PL", 3, Day(20)));
        Upcoming(11, "Przesunięty", 50, Day(20), ("PL", 3, Day(20)));
        Upcoming(12, "Śledzony", 50, Day(20), ("PL", 3, Day(20)));
        Upcoming(13, "Zaraz po premierze", 50, Day(1), ("PL", 3, Day(1)));
        await StartAsync();
        await SearchPremieresAsync();
        await TrackedAsync(_admin, new { mediaId = await SqlAsync("SELECT media_id FROM catalog.external_ids WHERE provider = 'tmdb' AND value = '12'") });
        // Najbliższy miesiąc co dwa dni.
        Assert.Equal("2 days", await SqlAsync("SELECT catalog.check_every(media_id)::text FROM catalog.external_ids WHERE provider = 'tmdb' AND value = '10'"));

        _answers["/3/movie/10"] = (404, "{}");
        _answers["/3/movie/12"] = (200, Film(12, "Śledzony", ""));
        Upcoming(11, "Przesunięty", 50, Day(50), ("PL", 3, Day(50)));
        await SqlAsync("UPDATE catalog.vod_checks SET next_check_at = now()");
        await DrainAsync();
        await OwnerSqlAsync("UPDATE catalog.premieres SET day = day - 40, month = extract(month FROM day - 40), year = extract(year FROM day - 40) WHERE day = current_date + 1; UPDATE catalog.media SET created_at = created_at - interval '40 days'");
        await TidyAsync();
        Assert.Equal("Mam to, Przesunięty, Śledzony, Zaraz po premierze", await NamesAsync(_admin));
        Assert.Contains("Przesunięty: premiere cinema PL+world", await RolesAsync(_admin, 45));
        Assert.Equal("30 days", await SqlAsync("SELECT catalog.check_every(media_id)::text FROM catalog.external_ids WHERE provider = 'tmdb' AND value = '13'"));

        // Wyłączenie zatrzymuje szukanie, ale niczego nie usuwa.
        await SavePremieresAsync(Premieres(enabled: false));
        _requests.Clear();
        await SearchAgainAsync();
        await TidyAsync();
        Assert.Empty(_requests);
        Assert.Equal("Mam to, Przesunięty, Śledzony, Zaraz po premierze", await NamesAsync(_admin));
    }

    [Fact]
    public async Task Kilka_krajow_to_jeden_wpis_gdy_dzien_jest_ten_sam()
    {
        Upcoming(10, "Wszędzie naraz", 50, Day(20), ("PL", 3, Day(20)), ("DE", 3, Day(20)), ("US", 3, Day(20)));
        Upcoming(11, "Po kolei", 40, Day(10), ("US", 3, Day(10)), ("PL", 3, Day(20)), ("DE", 4, Day(30)));
        Upcoming(12, "Tylko Niemcy", 30, Day(-400), ("FR", 3, Day(-400)), ("DE", 3, Day(15)));
        await StartAsync();
        await SearchPremieresAsync();
        Assert.Equal(["Po kolei: premiere cinema PL", "Po kolei: premiere cinema world", "Wszędzie naraz: premiere cinema PL+world"], (await RolesAsync(_admin)).Where(row => !row.Contains("digital")));

        // Daty nowego kraju portal już ma, więc układa je bez pytania o znane tytuły.
        _requests.Clear();
        await SavePremieresAsync(Premieres(countries: ["PL", "DE", "FR"]));
        Assert.Equal(["Po kolei: premiere cinema PL", "Po kolei: premiere cinema world", "Po kolei: premiere digital DE", "Wszędzie naraz: premiere cinema DE+PL+world"], await RolesAsync(_admin));
        Assert.Empty(_requests);
        await SearchPremieresAsync();
        Assert.Contains("Tylko Niemcy: premiere cinema DE", await RolesAsync(_admin));
        // Pyta tylko o nowe kraje. O świat i Polskę pytał już dzisiaj.
        Assert.Equal(["DE", "FR"], _requests.Where(request => request.Contains("discover/movie")).Select(request => request.Contains("region=") ? request.Split("region=")[1][..2] : "").Distinct().Order());

        // Po usunięciu kraju znikają jego daty, a tytuł, który był tylko tam, przestaje być premierą.
        await SavePremieresAsync(Premieres(countries: ["PL"]));
        await TidyAsync();
        Assert.Equal(["Po kolei: premiere cinema PL", "Po kolei: premiere cinema world", "Wszędzie naraz: premiere cinema PL+world"], (await RolesAsync(_admin)).Where(row => !row.Contains("digital")));
        Assert.Equal("10,11", await FoundAsync());
    }

    [Fact]
    public async Task Przelom_roku_brak_tmdb_i_odmowa_nie_psuja_wyszukiwania()
    {
        var day = $"{DateTime.UtcNow.Year + 1}-01-15";
        Upcoming(10, "Styczniowy", 50, day, ("PL", 3, day));
        await ImportSeenAsync(_syncer.Movie("mam", "Mam to", tmdb: "1"));
        // Bez klucza i zgody na TMDB nic nie wychodzi.
        await SearchPremieresAsync();
        Assert.Empty(_requests);
        await EnableAsync();
        await DrainAsync();
        await SavePremieresAsync(Premieres(months: 12));

        _answers["discover"] = (429, "{}");
        _requests.Clear();
        await SearchPremieresAsync();
        Assert.Single(_requests);
        await SearchPremieresAsync();
        Assert.Single(_requests);
        _answers.Remove("discover");
        await SqlAsync("UPDATE catalog.vod_settings SET error = NULL, paused_until = NULL");
        // Przerwa nie kosztuje próby, więc lista czeka na swoją kolej.
        await SearchPremieresAsync();
        Assert.Equal("10", await FoundAsync());

        // Zepsuta odpowiedź odkłada tylko tę listę: nie usuwa tego, co już jest, i nie wstrzymuje innych pytań do TMDB.
        foreach (var broken in new[] { (200, "[]"), (404, "{}") })
        {
            _answers["discover"] = broken;
            _requests.Clear();
            await SearchAgainAsync();
            Assert.Equal(await SqlAsync("SELECT count(*) FROM catalog.premiere_searches"), (long)_requests.Count(request => request.Contains("discover")));
            Assert.Equal("10", await FoundAsync());
            Assert.Equal(true, await SqlAsync("SELECT error IS NULL AND paused_until IS NULL AND failures = 0 FROM catalog.vod_settings"));
        }
    }

    [Fact]
    public async Task Ustawienia_premier_podaja_koszt_i_sa_tylko_dla_glownego_administratora()
    {
        await StartAsync();
        var (viewer, _) = await ViewerAsync();
        Assert.Equal(403, (await viewer.GetAsync("/api/admin/premieres")).Status);
        Assert.Equal(403, (await viewer.SendAsync(HttpMethod.Put, "/api/admin/premieres", Premieres())).Status);
        var state = (await _admin.GetAsync("/api/admin/premieres")).Body;
        Assert.True(state.GetProperty("enabled").GetBoolean());
        Assert.Equal(["netflix"], Items(state, "platforms").Where(platform => platform.GetProperty("enabled").GetBoolean()).Select(platform => platform.GetProperty("id").GetString()));
        async Task<JsonElement> CostAsync(object settings) => (await _admin.SendAsync(HttpMethod.Post, "/api/admin/premieres/cost", settings)).Body;
        var (one, three) = (await CostAsync(Premieres()), await CostAsync(Premieres(countries: ["PL", "DE", "FR"])));
        Assert.True(Math.Abs(Int(three, "searches") - Int(one, "searches") - 2 * Int(one, "perCountry")) <= 2);
        // Obliczenie zgadza się z tym, co worker naprawdę zaplanował: 7 miesięcy, 5 list.
        await SearchPremieresAsync();
        Assert.Equal(35L, await SqlAsync("SELECT count(*) FROM catalog.premiere_searches"));
        foreach (var (wrong, field) in new (object, string)[] { (Premieres(countries: ["XX"]), "countries"), (Premieres(platforms: ["nie ma"]), "platforms"), (Premieres(months: 13), "months"), (Premieres(movies: 101), "movieLimit"), (Premieres(series: -1), "seriesLimit") })
        {
            var reply = await _admin.SendAsync(HttpMethod.Put, "/api/admin/premieres", wrong);
            Assert.Equal((422, field), (reply.Status, reply.Body.GetProperty("error").GetProperty("details")[0].GetString()));
        }
    }

    [Fact]
    public async Task Uwagi_przy_datach_i_wytwornie_mowia_tylko_o_znanych_platformach()
    {
        string Noted(int id, string note, string company)
        {
            var film = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Film(id, $"Film {id}", Day(20)))!;
            film["release_dates"] = JsonSerializer.SerializeToElement(new { results = new[] { new { iso_3166_1 = "PL", release_dates = new[] { new { type = 4, release_date = Day(20) + "T00:00:00.000Z", note } } } } });
            film["production_companies"] = JsonSerializer.SerializeToElement(new[] { new { name = company } });
            return JsonSerializer.Serialize(film);
        }

        foreach (var (id, note, company) in new[] { (10, "Netflix", "Studio"), (11, "", "Netflix"), (12, "Venice Film Festival", "Studio"), (13, "Disney Plus", "Netflix") })
        {
            Upcoming(id, "", 50 - id, Day(20), ("PL", 4, Day(20)));
            _answers[$"/3/movie/{id}"] = (200, Noted(id, note, company));
        }

        await StartAsync();
        await SearchPremieresAsync();
        var calendar = await CalendarAsync(_admin, Day(0), Day(60));
        var titles = Items(calendar, "titles").ToDictionary(title => title.GetProperty("mediaId").GetGuid(), title => title.GetProperty("title").GetString());
        Assert.Equal(["Film 10: Netflix", "Film 11: Netflix", "Film 12: ", "Film 13: Disney+"], Items(calendar, "entries").Select(entry =>
            $"{titles[entry.GetProperty("mediaId").GetGuid()]}: {string.Join(",", Items(entry, "services").Select(service => service.GetProperty("name").GetString()))}").Order());
    }

    [Fact]
    public async Task Zwykle_odcinki_widzi_tylko_ten_kto_ma_albo_sledzi_serial()
    {
        UpcomingSeries(20, "Tygodniowy", 60, 213, "Netflix", (3, 1, Day(9)), (3, 2, Day(16)));
        await StartAsync();
        await SearchPremieresAsync();
        await OwnerSqlAsync($"INSERT INTO catalog.premieres (media_id, kind, season, episode, day, month, year) SELECT media_id, 'air', 3, 2, d, extract(month FROM d), extract(year FROM d) FROM catalog.media, (SELECT '{Day(16)}'::date AS d) x WHERE added_by = 'premiere' ON CONFLICT DO NOTHING");
        var (ola, _) = await ViewerAsync();
        Assert.Equal(["Tygodniowy: premiere air -"], await RolesAsync(ola));
        await TrackedAsync(ola, new { mediaId = await SqlAsync("SELECT media_id FROM catalog.media WHERE added_by = 'premiere'") });
        Assert.Equal(["Tygodniowy: episode air -", "Tygodniowy: premiere air -"], await RolesAsync(ola));
        Assert.Equal(["Tygodniowy: premiere air -"], await RolesAsync(_admin));
    }

    [Fact]
    public async Task Przerwany_zapis_premiery_nie_zostawia_tytulu_bez_daty_i_nie_usuwa_slabszego()
    {
        await StartAsync();
        await SavePremieresAsync(Premieres(movies: 1, series: 0));
        Upcoming(10, "Słabszy", 50, Day(40), ("PL", 3, Day(40)));
        await SearchPremieresAsync();
        Assert.Equal("10", await FoundAsync());

        // Zapis dat się nie udaje, więc nie ma też nowego tytułu, a poprzedni zostaje.
        Upcoming(11, "Mocniejszy", 500, Day(40), ("PL", 3, Day(40)));
        await OwnerSqlAsync("CREATE FUNCTION public.awaria() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE 'przerwane'; END $$; CREATE TRIGGER awaria BEFORE INSERT ON catalog.releases FOR EACH ROW EXECUTE FUNCTION public.awaria();");
        await SqlAsync("UPDATE catalog.premiere_searches SET next_at = now()");
        await Assert.ThrowsAsync<PostgresException>(SearchPremieresAsync);
        Assert.Equal("10", await FoundAsync());
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM catalog.media m WHERE added_by = 'premiere' AND NOT EXISTS (SELECT FROM catalog.premieres p WHERE p.media_id = m.media_id)"));

        await OwnerSqlAsync("DROP TRIGGER awaria ON catalog.releases; DROP FUNCTION public.awaria();");
        await SearchAgainAsync();
        Assert.Equal("11", await FoundAsync());
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM catalog.premiere_taken"));
    }

    [Fact]
    public async Task Zmiana_kraju_w_czasie_pytania_nie_przypisuje_oferty_do_innego_kraju()
    {
        await StartAsync();
        Upcoming(10, "Zapowiedź", 50, Day(20), ("PL", 3, Day(20)), ("DE", 3, Day(20)));
        var film = System.Text.Json.Nodes.JsonNode.Parse(_answers["/3/movie/10"].Body)!;
        film["watch/providers"] = System.Text.Json.Nodes.JsonNode.Parse("""{"results":{"PL":{"flatrate":[{"provider_name":"Tylko w Polsce","display_priority":1}]}}}""");
        _answers["/3/movie/10"] = (200, film.ToJsonString());
        var asked = 0;
        _onRequest = async path =>
        {
            if (path == "/3/movie/10" && asked++ == 0) await SqlAsync("UPDATE catalog.vod_settings SET country = 'DE'");
        };
        await SearchPremieresAsync();
        _onRequest = null;
        // Pierwsza odpowiedź przepadła i portal zapytał drugi raz, już o Niemcy.
        Assert.Equal((2, "10"), (asked, await FoundAsync()));
        Assert.Equal("DE 0", await SqlAsync("SELECT c.country || ' ' || (SELECT count(*) FROM catalog.vod_offers o WHERE o.media_id = c.media_id) FROM catalog.vod_checks c WHERE c.tmdb_id = 10"));
    }
}
