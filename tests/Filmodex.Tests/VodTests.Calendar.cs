using System.Text.Json;
using Filmodex.Data;
using Microsoft.Extensions.DependencyInjection;

namespace Filmodex.Tests;

/// <summary>Kalendarz premier i śledzenie. Nadejście dnia premiery udaje argument collect_tracking.</summary>
public sealed partial class VodTests
{
    private static string Film(int id, string title, string released, params (string Country, int Type, string Day)[] dates)
    {
        var film = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(Full(id, title, title + " EN", released))!;
        film["release_dates"] = JsonSerializer.SerializeToElement(new
        {
            results = dates.GroupBy(date => date.Country).Select(place => new { iso_3166_1 = place.Key, release_dates = place.Select(date => new { type = date.Type, release_date = date.Day + "T00:00:00.000Z" }) }),
        });
        return JsonSerializer.Serialize(film);
    }

    private Task<object?> OwnerSqlAsync(string sql) => _database.RunAsync(DbRole.Migrator, sql);
    private static Task<Reply> TrackAsync(Browser browser, object track) => browser.SendAsync(HttpMethod.Put, "/api/tracking", track);
    private static async Task TrackedAsync(Browser browser, object track) => Assert.Equal(204, (await TrackAsync(browser, track)).Status);
    /// <summary>Śledzenie zaczęte dawno: inaczej dzień jego włączenia nie byłby nowością.</summary>
    private Task TrackedLongAsync() => UserSqlAsync("UPDATE user_data.tracks SET created_at = now() - interval '60 days'");
    private Task AtAsync(string moment) => UserSqlAsync($"SELECT user_data.collect_tracking('{moment}')");
    private static async Task<JsonElement> CalendarAsync(Browser browser, string from, string to) => (await browser.GetAsync($"/api/calendar?from={from}&to={to}&lang=pl")).Body;
    private static string Joined(JsonElement entry, string name) => Items(entry, name) is { Length: > 0 } all ? string.Join("+", all.Select(item => item.GetString())) : "-";
    private static string Dates(JsonElement calendar) => string.Join("; ", Items(calendar, "entries").Select(entry =>
        $"{entry.GetProperty("day").GetString()} {Joined(entry, "kinds")} {Joined(entry, "places")} {Int(entry, "season")}x{Int(entry, "first")}-{Int(entry, "last")} {Int(entry, "here")}/{Int(entry, "count")} {entry.GetProperty("source").GetString()}"));

    /// <summary>Powiadomienia o śledzeniu: rodzaj, sezon, odcinki, premiera i dzień.</summary>
    private async Task<string> ToldAsync(Guid user) => (string)(await UserSqlAsync($"""
        SELECT coalesce(string_agg(concat_ws(' ', kind, 's' || season, 'e' || episode || '-' || episode_end, premiere, day), '; ' ORDER BY kind, day, season, episode, premiere), '')
        FROM user_data.notices WHERE user_id = '{user}' AND kind IN ('premiere', 'tracked_here', 'date_moved', 'watchlist', 'request_done')
        """))!;

    [Fact]
    public async Task Daty_filmu_maja_rodzaj_kraj_i_zrodlo_a_nieznany_dzien_zostaje_nieznany()
    {
        _answers["/3/movie/1"] = (200, Film(1, "Krajowy", "2031-01-01", ("US", 3, "2031-02-01"), ("PL", 3, "2031-03-05"), ("PL", 2, "2031-03-01"), ("DE", 4, "2031-04-09"), ("US", 4, "2031-04-02"), ("PL", 1, "2030-12-01"), ("PL", 5, "2031-09-09")));
        _answers["/3/movie/2"] = (200, Film(2, "Sam dzień", "2031-03-31"));
        _answers["/3/movie/3"] = (200, Film(3, "Sam rok", "2031"));
        _answers["/3/movie/4"] = (200, Film(4, "Miesiąc", "2031-05"));
        await ImportSeenAsync(_syncer.Movie("a", "Krajowy", tmdb: "1"), _syncer.Movie("b", "Sam dzień", tmdb: "2"), _syncer.Movie("c", "Sam rok", tmdb: "3"), _syncer.Movie("d", "Miesiąc", tmdb: "4"));
        await EnableAsync();
        await DrainAsync();

        // Świat i Polska osobno, z polskich dat najwcześniejsza. Festiwal i płyta to nie premiera.
        Assert.Equal("2031-02-01 cinema world 0x0-0 1/1 tmdb", Dates(await CalendarAsync(_admin, "2031-01-20", "2031-02-10")));
        Assert.Equal("2031-03-01 cinema PL 0x0-0 1/1 tmdb; 2031-03-31 release - 0x0-0 1/1 tmdb", Dates(await CalendarAsync(_admin, "2031-02-24", "2031-04-01")));
        Assert.Equal("2031-04-02 digital world 0x0-0 1/1 tmdb", Dates(await CalendarAsync(_admin, "2031-04-02", "2031-05-10")));
        // Sam rok nie jest 1 stycznia.
        var january = await CalendarAsync(_admin, "2031-01-01", "2031-01-31");
        Assert.Equal("", Dates(january));
        Assert.Equal(["5 2031", " 2031"], Items(january, "undated").Select(row => $"{row.GetProperty("month")} {row.GetProperty("year")}"));
        // Bez ani jednego dodatkowego zapytania: każdy film to jedno.
        Assert.Equal(4, _requests.Count);
        Assert.All(_requests, request => Assert.Contains("release_dates", request));
        Assert.Equal(["cinema -", "cinema PL", "digital -"], Items(await TitleAsync("a"), "premieres").Select(row => $"{row.GetProperty("kind").GetString()} {row.GetProperty("country").GetString() ?? "-"}"));
        Assert.Equal(422, (await _admin.GetAsync("/api/calendar?from=2031-01-01&to=2031-12-31")).Status);
        Assert.Equal(422, (await _admin.GetAsync("/api/calendar")).Status);
        Assert.Equal(401, (await _api.NewBrowser().GetAsync("/api/calendar?from=2031-01-01&to=2031-01-31")).Status);
    }

    [Fact]
    public async Task Odcinki_z_tvdb_maja_pierwszenstwo_i_wiadomo_czy_sa_na_serwerze()
    {
        _answers["/3/tv/70"] = (200, $$"""
            {"id":70,"name":"Pakt","original_name":"Pakt","external_ids":{"tvdb_id":777},"watch/providers":{"results":{ } },"next_episode_to_air":{"season_number":2,"episode_number":3,"air_date":"{{Day(9)}}"},
             "last_episode_to_air":{"season_number":2,"episode_number":1,"air_date":"{{Day(-1)}}"},"seasons":[{"season_number":0,"episode_count":4,"air_date":"{{Day(3)}}"},{"season_number":2,"episode_count":3,"air_date":"{{Day(-1)}}"},{"season_number":3,"episode_count":2,"air_date":"{{Day(30)}}"}]}
            """);
        await ImportSeenAsync(Series("s", tmdb: "70", tvdb: "777"), Episode("21", "s", 2, 1));
        await EnableAsync();
        await DrainAsync();
        string All() => Dates(CalendarAsync(_admin, Day(-5), Day(40)).Result);
        Assert.Equal($"{Day(-1)} air - 2x1-1 1/1 tmdb; {Day(9)} air - 2x3-3 0/1 tmdb; {Day(30)} air - 3x1-1 0/1 tmdb", All());

        // TVDB zna oba odcinki i podaje inny dzień o dzień wcześniej. Trzeciego sezonu nie zna, więc zostaje data z TMDB.
        _tvdbAnswers["series/777/episodes/default/pol?page=0"] = (200, Episodes("Continuing", null, (2, 1, Day(-2), "A"), (2, 2, Day(8), "B"), (2, 3, Day(8), "C")));
        Assert.Equal(204, (await SaveTvdbAsync()).Status);
        await SqlAsync("UPDATE catalog.tvdb_checks SET next_check_at = now()");
        await DrainTvdbAsync();
        Assert.Equal($"{Day(-2)} air - 2x1-1 1/1 tvdb; {Day(8)} air - 2x2-3 0/2 tvdb; {Day(30)} air - 3x1-1 0/1 tmdb", All());
        // Inna osoba nie ma tego serwera, więc niczego nie ma u siebie.
        var (obcy, _) = await ViewerAsync();
        Assert.StartsWith($"{Day(-2)} air - 2x1-1 0/1 tvdb", Dates(await CalendarAsync(obcy, Day(-5), Day(40))));
        Assert.False(Items(await CalendarAsync(obcy, Day(-5), Day(40)), "titles")[0].GetProperty("mine").GetBoolean());
        // Wiersz „W tym tygodniu” pokazuje się tylko, gdy coś jest.
        Assert.DoesNotContain("thisWeek", (await _admin.GetAsync("/api/home?lang=pl")).Body.GetRawText());
        await OwnerSqlAsync("UPDATE catalog.episodes SET air_date = (now() AT TIME ZONE 'Europe/Warsaw')::date + 2 WHERE episode_number > 1");
        Assert.Contains("thisWeek", (await _admin.GetAsync("/api/home?lang=pl")).Body.GetRawText());
    }

    /// <summary>Jeden film z datą kinową i VOD oraz jedna osoba, która go śledzi od dawna.</summary>
    private async Task<(Browser Browser, Guid Id, Guid Media)> FanAsync(string cinema, string digital, object? choice = null)
    {
        _answers["/3/movie/1"] = (200, Film(1, "Film", cinema, ("PL", 3, cinema), ("PL", 4, digital)));
        await ImportAsync(_syncer.Movie("inny", "Inny", tmdb: "9"), _syncer.Movie("a", "Film", tmdb: "1"));
        await EnableAsync();
        await DrainAsync();
        var (browser, id) = await ViewerAsync();
        var media = await MediaAsync("a");
        await TrackedAsync(browser, choice ?? new { mediaId = media });
        await TrackedLongAsync();
        return (browser, id, media);
    }

    [Fact]
    public async Task Gdy_premier_jest_za_duzo_sledzone_zostaja()
    {
        var (fan, _, media) = await FanAsync("2032-01-31", "2032-07-01");
        // Inny film ma 2100 wcześniejszych pozycji: tyle sezonów po jednym odcinku.
        await OwnerSqlAsync($"INSERT INTO catalog.premieres (media_id, kind, season, episode, day, year) SELECT media_id, 'air', 1 + n, 1, '2032-01-02', 2032 FROM catalog.media, generate_series(1, 2100) n WHERE media_id = '{await MediaAsync("inny")}'");
        await SqlAsync("UPDATE catalog.vod_checks SET found = true, checked_at = now()");
        var month = await CalendarAsync(fan, "2032-01-01", "2032-01-31");
        Assert.True(month.GetProperty("more").GetBoolean());
        var entries = Items(month, "entries");
        Assert.Equal((2000, media), (entries.Length, entries[^1].GetProperty("mediaId").GetGuid()));
        Assert.True(entries[^1].GetProperty("tracked").GetBoolean());
    }

    [Fact]
    public async Task Premiera_to_dzien_a_nie_chwila()
    {
        var (_, warsaw, media) = await FanAsync("2032-01-01", "2032-03-28");
        var (tokyo, tokyoId) = await ViewerAsync();
        var (york, yorkId) = await ViewerAsync();
        await TrackedAsync(tokyo, new { mediaId = media });
        await TrackedAsync(york, new { mediaId = media });
        await TrackedLongAsync();
        await UserSqlAsync($"INSERT INTO user_data.mail_preferences (user_id, time_zone) VALUES ('{tokyoId}', 'Asia/Tokyo'), ('{yorkId}', 'America/New_York') ON CONFLICT (user_id) DO UPDATE SET time_zone = excluded.time_zone");

        // Koniec roku. W Tokio ósma rano 1 stycznia jest o 23:00 UTC w sylwestra.
        await AtAsync("2031-12-31 22:59:00Z");
        Assert.Equal(("", "", ""), (await ToldAsync(tokyoId), await ToldAsync(warsaw), await ToldAsync(yorkId)));
        await AtAsync("2031-12-31 23:01:00Z");
        Assert.Equal(("premiere cinema 2032-01-01", ""), (await ToldAsync(tokyoId), await ToldAsync(warsaw)));
        await AtAsync("2032-01-01 06:59:00Z");
        Assert.Equal("", await ToldAsync(warsaw));
        await AtAsync("2032-01-01 07:01:00Z");
        await AtAsync("2032-01-01 07:02:00Z");
        Assert.Equal(("premiere cinema 2032-01-01", ""), (await ToldAsync(warsaw), await ToldAsync(yorkId)));
        await AtAsync("2032-01-01 13:01:00Z");
        Assert.Equal("premiere cinema 2032-01-01", await ToldAsync(yorkId));

        // 28 marca 2032 zaczyna się czas letni: ósma w Warszawie jest już o 6:00 UTC.
        await AtAsync("2032-03-28 05:59:00Z");
        Assert.Equal("premiere cinema 2032-01-01", await ToldAsync(warsaw));
        await AtAsync("2032-03-28 06:01:00Z");
        Assert.Equal("premiere cinema 2032-01-01; premiere digital 2032-03-28", await ToldAsync(warsaw));
        // Pierwszy dzień po długiej przerwie: Nowy Jork ma to za sobą i nie dostaje zaległości.
        await AtAsync("2032-04-05 12:00:00Z");
        Assert.Equal("premiere cinema 2032-01-01", await ToldAsync(yorkId));
    }

    [Fact]
    public async Task Wybor_osoby_decyduje_a_dzien_wlaczenia_nie_jest_nowoscia()
    {
        var (ola, id, media) = await FanAsync("2032-01-10", "2032-02-10");
        await TrackedAsync(ola, new { mediaId = media, kinds = new[] { "digital" }, server = false });
        await TrackedLongAsync();
        await AtAsync("2032-01-10 12:00:00Z");
        Assert.Equal("", await ToldAsync(id));
        // Zaczęła śledzić w dniu premiery: tę datę zna ze strony filmu.
        await UserSqlAsync("UPDATE user_data.tracks SET created_at = '2032-02-10 09:00:00Z'");
        await AtAsync("2032-02-10 12:00:00Z");
        Assert.Equal("", await ToldAsync(id));
        await TrackedLongAsync();
        await AtAsync("2032-02-11 12:00:00Z");
        Assert.Equal("premiere digital 2032-02-10", await ToldAsync(id));

        // Zły wybór i nieznany tytuł.
        Assert.Equal("nothing_to_track", (await TrackAsync(ola, new { mediaId = media, kinds = Array.Empty<string>(), server = false })).ErrorCode);
        Assert.Equal(422, (await TrackAsync(ola, new { mediaId = media, kinds = new[] { "air" } })).Status);
        Assert.Equal(422, (await TrackAsync(ola, new { mediaId = media, season = 1 })).Status);
        Assert.Equal(422, (await TrackAsync(ola, new { mediaId = media, collectionId = 1 })).Status);
        Assert.Equal(404, (await TrackAsync(ola, new { mediaId = Guid.NewGuid() })).Status);

        // Domyślny wybór konta działa przy następnym tytule.
        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Put, "/api/tracking/defaults", new { kinds = new[] { "tv" }, server = true, whole = true })).Status);
        var other = await MediaAsync("inny");
        await TrackedAsync(ola, new { mediaId = other });
        var of = (await ola.PostAsync("/api/tracking/of", new { mediaId = other })).Body;
        Assert.Equal("""{"kinds":["tv"],"server":true,"whole":false,"subscribed":false}""", of.GetProperty("tracks")[0].GetProperty("choice").GetRawText());
        Assert.Equal(204, (await ola.PostAsync("/api/tracking/stop", new { mediaId = other })).Status);
        Assert.Single(Items((await ola.GetAsync("/api/tracking?lang=pl")).Body, "tracks"));
    }

    [Fact]
    public async Task Przesunieta_premiera_jest_w_kalendarzu_a_sledzacy_wiedza_raz()
    {
        var (_, id, _) = await FanAsync("2032-01-10", "2032-02-10");
        async Task RefreshAsync(string cinema, string digital)
        {
            _answers["/3/movie/1"] = (200, Film(1, "Film", cinema, ("PL", 3, cinema), ("PL", 4, digital)));
            await AgeAsync("next_check_at = now()");
            await DrainAsync();
            await Notices.CollectAsync(Cancel);
            await Notices.CollectAsync(Cancel);
        }

        await RefreshAsync("2032-01-10", "2032-02-10");
        Assert.Equal("", await ToldAsync(id));
        // Obie daty naraz to jedno powiadomienie, z bliższą.
        await RefreshAsync("2032-01-17", "2032-02-20");
        Assert.Equal("date_moved cinema 2032-01-17", await ToldAsync(id));
        Assert.StartsWith("2032-01-17 cinema", Dates(await CalendarAsync(_admin, "2032-01-01", "2032-01-31")));
        // Inny kraj to inne daty, a nie przesunięcie.
        await SaveAsync(country: "DE");
        await RefreshAsync("2032-01-20", "2032-02-25");
        Assert.Equal("date_moved cinema 2032-01-17", await ToldAsync(id));
        // Po odtworzeniu kopii pierwsze porównanie też milczy.
        await OwnerSqlAsync("UPDATE catalog.vod_checks SET premieres_at = NULL");
        await RefreshAsync("2032-01-29", "2032-02-28");
        Assert.Equal("date_moved cinema 2032-01-17", await ToldAsync(id));
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM catalog.premiere_moves"));
    }

    [Fact]
    public async Task Serial_kazdy_odcinek_albo_caly_sezon()
    {
        _tvdbAnswers["series/777/episodes/default/pol?page=0"] = (200, Episodes("Continuing", null, (1, 1, "2032-01-01", "A"), (1, 2, "2032-01-01", "B"), (1, 3, "2032-01-08", "C"), (2, 1, "2032-05-01", "D"), (2, 2, null, "E")));
        await ImportAsync(Series("s", tvdb: "777"), Episode("91", "s", 9, 1));
        Assert.Equal(204, (await SaveTvdbAsync()).Status);
        await DrainTvdbAsync();
        var media = await MediaAsync("s");
        var (each, eachId) = await ViewerAsync(_syncer);
        var (whole, wholeId) = await ViewerAsync(_syncer);
        var (one, oneId) = await ViewerAsync(_syncer);
        await TrackedAsync(each, new { mediaId = media, whole = false });
        await TrackedAsync(whole, new { mediaId = media, whole = true });
        // Wybór sezonu jest ważniejszy niż wybór serialu.
        await TrackedAsync(one, new { mediaId = media, whole = false });
        await TrackedAsync(one, new { mediaId = media, season = 1, kinds = Array.Empty<string>(), server = true, whole = true });
        await TrackedLongAsync();

        await AtAsync("2032-01-01 12:00:00Z");
        Assert.Equal(("premiere s1 e1-2 air 2032-01-01", "", ""), (await ToldAsync(eachId), await ToldAsync(wholeId), await ToldAsync(oneId)));
        await AtAsync("2032-01-08 12:00:00Z");
        Assert.Equal("premiere s1 air 2032-01-08", await ToldAsync(wholeId));
        // W drugim sezonie jest odcinek bez daty, więc sezon nie jest jeszcze cały.
        await AtAsync("2032-05-01 12:00:00Z");
        Assert.Equal(("premiere s1 air 2032-01-08", "premiere s2 e1-1 air 2032-05-01"), (await ToldAsync(wholeId), await ToldAsync(oneId)));

        // Teraz serwer. Dwa odcinki z jednego sezonu to jeden wiersz, a cały sezon dopiero z ostatnim.
        await UserSqlAsync("DELETE FROM user_data.notices");
        await _syncer.Plugin.StatusAsync(_api);
        await ChangeAsync(_syncer, Episode("11", "s", 1, 1), Episode("12", "s", 1, 2));
        await Notices.CollectAsync(Cancel);
        await Notices.CollectAsync(Cancel);
        Assert.Equal(("tracked_here s1 e1-2", "", ""), (await ToldAsync(eachId), await ToldAsync(wholeId), await ToldAsync(oneId)));
        await ChangeAsync(_syncer, Episode("13", "s", 1, 3));
        await Notices.CollectAsync(Cancel);
        Assert.Equal(("tracked_here s1 e1-2; tracked_here s1 e3-3", "tracked_here s1", "tracked_here s1"), (await ToldAsync(eachId), await ToldAsync(wholeId), await ToldAsync(oneId)));
        // W portalu to jedna grupa.
        Assert.Single((await each.GetAsync("/api/notices?lang=pl")).Body.EnumerateArray());

        // Lepsza jakość tego samego odcinka nie jest nowością.
        await ChangeAsync(_syncer, Episode("11b", "s", 1, 1));
        await Notices.CollectAsync(Cancel);
        Assert.Equal("tracked_here s1 e1-2; tracked_here s1 e3-3", await ToldAsync(eachId));
    }

    [Fact]
    public async Task Jedno_pojawienie_sie_to_jedno_powiadomienie()
    {
        _answers["/3/movie/603"] = (200, Matrix);
        await ImportSeenAsync(_syncer.Movie("mam", "Mam", tmdb: "1"));
        await _syncer.Plugin.StatusAsync(_api); // Kończy pierwszy import.
        await EnableAsync();
        var (ola, olaId) = await ViewerAsync(_syncer);
        var (jan, janId) = await ViewerAsync(_syncer);
        var (ewa, ewaId) = await ViewerAsync(_syncer);
        await AskForAsync(ola, 603);
        var media = (await TilesAsync(ola, "q=matriks")).Single().GetProperty("mediaId").GetGuid();
        // Trzy powody, dwa i jeden.
        foreach (var (person, id, listed) in new[] { (ola, olaId, true), (jan, janId, true), (ewa, ewaId, false) })
        {
            if (listed) await UserSqlAsync($"INSERT INTO user_data.watchlist (user_id, media_id) VALUES ('{id}', '{media}') ON CONFLICT DO NOTHING");
            await TrackedAsync(person, new { mediaId = media });
        }

        await ChangeAsync(_syncer, _syncer.Movie("m", "Matrix", tmdb: "603"));
        await Notices.CollectAsync(Cancel);
        await Notices.CollectAsync(Cancel);
        Assert.Equal(("request_done", "watchlist", "tracked_here"), (await ToldAsync(olaId), await ToldAsync(janId), await ToldAsync(ewaId)));
        // Bez dostępu do serwera nic o nim nie widać.
        Assert.Equal(204, (await UnassignAsync(ewaId, _syncer)).Status);
        Assert.Equal("", await NoticesAsync(ewa));
    }

    [Fact]
    public async Task Pierwszy_import_przerwa_i_odtworzenie_kopii_nie_zalewaja_powiadomieniami()
    {
        await ImportSeenAsync(_syncer.Movie("mam", "Mam", tmdb: "1"));
        var other = await Syncer.CreateAsync(_api, _admin);
        var (ola, id) = await ViewerAsync(_syncer, other);
        async Task<Guid> AddAsync(int number) => (await _admin.PostAsync("/api/admin/movies", new { type = "movie", language = "pl", title = $"Film {number}", ids = new { tmdb = $"{number}" } })).Body.GetProperty("mediaId").GetGuid();
        for (var number = 100; number < 106; number++) await TrackedAsync(ola, new { mediaId = await AddAsync(number) });
        await TrackedLongAsync();
        object Film(int number) => other.Movie($"o{number}", $"Film {number}", tmdb: $"{number}");
        async Task<int> CountAsync()
        {
            await Notices.CollectAsync(Cancel);
            await Notices.CollectAsync(Cancel);
            return (int)(await UserSqlAsync($"SELECT count(*)::int FROM user_data.notices WHERE user_id = '{id}' AND kind = 'tracked_here'"))!;
        }

        // Pierwszy import nowego serwera.
        await other.FullAsync(Film(100));
        await ProcessAsync();
        await other.Plugin.StatusAsync(_api);
        Assert.Equal(0, await CountAsync());
        await ChangeAsync(other, Film(101));
        Assert.Equal(1, await CountAsync());

        // Portal stał przez miesiąc. Zaległości uzbierane przez ten czas przychodzą w pełnym przebiegu.
        await OwnerSqlAsync("UPDATE user_data.tracking_state SET last_run = now() - interval '30 days'");
        Assert.Equal(1, await CountAsync());
        await ChangeAsync(other, Film(102));
        Assert.Equal(1, await CountAsync());
        await other.FullAsync(Film(100), Film(101), Film(102));
        await ProcessAsync();
        Assert.Equal(1, await CountAsync());
        await ChangeAsync(other, Film(103));
        Assert.Equal(2, await CountAsync());

        // Serwer milczał dwa tygodnie.
        await _database.RunAsync(DbRole.SecretsApi, $"UPDATE integration.instances SET last_seen_at = now() - interval '14 days' WHERE instance_id = '{other.InstanceId}'");
        Assert.Equal(2, await CountAsync());
        await other.FullAsync(Film(100), Film(101), Film(102), Film(103), Film(104));
        await ProcessAsync();
        Assert.Equal(2, await CountAsync());
        await ChangeAsync(other, Film(105));
        Assert.Equal(3, await CountAsync());

        // Odtworzona kopia: to samo polecenie co w restore.sh.
        var link = (await ola.PostAsync("/api/tracking/link", new { })).Body.GetProperty("url").GetString()!;
        var script = System.IO.File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../../scripts/restore.sh"));
        var line = script.Split('\n').Single(text => text.Contains("user_data.quiet(NULL)", StringComparison.Ordinal));
        await OwnerSqlAsync(line[(line.IndexOf('\'') + 1)..line.LastIndexOf("' WHERE", StringComparison.Ordinal)]);
        await UserSqlAsync("DELETE FROM user_data.track_told");
        await other.FullAsync([.. Enumerable.Range(100, 6).Select(Film)]);
        await ProcessAsync();
        Assert.Equal(3, await CountAsync());
        Assert.Equal(404, (await _api.NewBrowser().GetAsync(new Uri(link).PathAndQuery)).Status);
        Assert.Equal(DateTime.UtcNow.Year, ((DateOnly)(await UserSqlAsync("SELECT quiet_day FROM user_data.tracking_state"))!).Year);
    }

    [Fact]
    public async Task Nikt_nie_widzi_cudzego_sledzenia_a_adres_kalendarza_da_sie_cofnac()
    {
        var (ola, id, media) = await FanAsync(Day(5), Day(40));
        async Task<int> FeedAsync(string address) => (int)(await _api.Http.GetAsync(new Uri(_api.Address, address), Cancel)).StatusCode;
        var created = (await ola.PostAsync("/api/tracking/link", new { })).Body.GetProperty("url").GetString()!;
        var path = new Uri(created).PathAndQuery;
        var token = path.Split('/')[^1][..^4];
        Assert.Equal(64, token.Length);
        // W bazie jest tylko skrót, a drugi raz adresu nie widać.
        Assert.Equal(0L, await UserSqlAsync($"SELECT count(*) FROM user_data.calendar_links l WHERE l::text LIKE '%{token}%'"));
        var own = (await ola.GetAsync("/api/tracking?lang=pl")).Body;
        Assert.DoesNotContain(token, own.GetRawText());
        Assert.NotEqual(JsonValueKind.Null, own.GetProperty("link").ValueKind);

        // Bez logowania i tylko śledzone: drugiego filmu nie ma.
        using var reply = await _api.Http.GetAsync(new Uri(_api.Address, path), Cancel);
        var text = await reply.Content.ReadAsStringAsync(Cancel);
        Assert.Equal(("text/calendar", true), (reply.Content.Headers.ContentType?.MediaType, reply.Headers.CacheControl?.NoStore));
        Assert.Contains($"DTSTART;VALUE=DATE:{Day(5).Replace("-", "")}\r\n", text);
        Assert.Contains("SUMMARY:Film: premiera w kinach\r\n", text);
        Assert.Equal(2, text.Split("BEGIN:VEVENT").Length - 1);
        Assert.All(text.Split("\r\n"), line => Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(line), 0, 75));

        // Administrator nie widzi śledzenia nigdzie: ani w swoich danych, ani w dzienniku, ani w logach.
        Assert.Empty(Items((await _admin.GetAsync("/api/tracking?lang=pl")).Body, "tracks"));
        Assert.Empty(Items((await _admin.PostAsync("/api/tracking/of", new { mediaId = media })).Body, "tracks"));
        Assert.DoesNotContain("track", (await _admin.GetAsync("/api/admin/audit")).Body.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.All(Items(await CalendarAsync(_admin, Day(0), Day(30)), "entries"), entry => Assert.False(entry.GetProperty("tracked").GetBoolean()));
        Assert.True(Assert.Single(Items(await CalendarAsync(ola, Day(0), Day(30)), "entries")).GetProperty("tracked").GetBoolean());
        Assert.DoesNotContain(_api.Logs, line => line.Contains(media.ToString(), StringComparison.Ordinal));
        // Adresy żądań ASP.NET zapisuje tylko z poziomem Information, a ten jest w portalu wyłączony (appsettings.json).
        Assert.DoesNotContain(_api.Logs, line => line.Contains(token, StringComparison.Ordinal) && !line.StartsWith("Request ", StringComparison.Ordinal));
        Assert.Equal("Warning", _api.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["Logging:LogLevel:Microsoft.AspNetCore"]);
        await _admin.PostAsync("/api/tracking/stop", new { mediaId = media });
        Assert.Single(Items((await ola.GetAsync("/api/tracking?lang=pl")).Body, "tracks"));

        // Nowy adres wyłącza stary, a cofnięty i zablokowane konto nie działają.
        var next = new Uri((await ola.PostAsync("/api/tracking/link", new { })).Body.GetProperty("url").GetString()!).PathAndQuery;
        Assert.Equal((404, 200), (await FeedAsync(path), await FeedAsync(next)));
        await _database.RunAsync(DbRole.Identity, $"UPDATE identity.users SET blocked_at = now() WHERE user_id = '{id}'");
        Assert.Equal(404, await FeedAsync(next));
        await _database.RunAsync(DbRole.Identity, $"UPDATE identity.users SET blocked_at = NULL WHERE user_id = '{id}'");
        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Delete, "/api/tracking/link", null)).Status);
        Assert.Equal(404, await FeedAsync(next));

        // Usunięte konto niczego nie zostawia.
        await ola.PostAsync("/api/tracking/link", new { });
        await Filmodex.Api.Personal.AccountLinks.ForgetPersonAsync(Npgsql.NpgsqlDataSource.Create(_database.ConnectionString(DbRole.UserData)), id, Cancel);
        Assert.Equal(0L, await UserSqlAsync("SELECT (SELECT count(*) FROM user_data.tracks) + (SELECT count(*) FROM user_data.track_told) + (SELECT count(*) FROM user_data.calendar_links)"));
    }

    [Fact]
    public async Task Sledzenie_przechodzi_na_polaczony_tytul_milknie_przy_ukrytym_i_znika_z_usunietym()
    {
        var (ola, id, media) = await FanAsync("2032-01-10", "2032-02-10");
        var spare = await MediaAsync("inny");
        await TrackedAsync(ola, new { mediaId = spare, kinds = new[] { "tv" }, server = false });
        await TrackedLongAsync();
        await SqlAsync($"UPDATE catalog.media SET hidden_at = now() WHERE media_id = '{media}'");
        await AtAsync("2032-01-10 12:00:00Z");
        Assert.Equal("", await ToldAsync(id));
        Assert.Equal(JsonValueKind.Null, Items((await ola.GetAsync("/api/tracking?lang=pl")).Body, "tracks").Single(row => row.GetProperty("mediaId").GetGuid() == media).GetProperty("title").ValueKind);
        await SqlAsync($"UPDATE catalog.media SET hidden_at = NULL WHERE media_id = '{media}'");

        // Połączenie zostawia jeden wiersz, z wyborem przy tytule, który zostaje.
        await OwnerSqlAsync($"UPDATE catalog.media SET from_tmdb = true, added_by = 'request' WHERE media_id = '{spare}'; DELETE FROM availability.copies WHERE media_id = '{spare}'; SELECT catalog.absorb('{spare}', '{media}')");
        Assert.Equal("{cinema,digital,tv}", await UserSqlAsync($"SELECT string_agg(kinds::text, ' ') FROM user_data.tracks WHERE user_id = '{id}' AND media_id = '{media}'"));
        await AtAsync("2032-01-11 12:00:00Z");
        Assert.Equal("premiere cinema 2032-01-10", await ToldAsync(id));

        // Utrata ID: dat nie ma, śledzenie zostaje i nic nie mówi.
        await OwnerSqlAsync($"DELETE FROM catalog.external_ids WHERE media_id = '{media}'");
        await AtAsync("2032-02-10 12:00:00Z");
        Assert.Equal("premiere cinema 2032-01-10", await ToldAsync(id));
        await OwnerSqlAsync($"UPDATE catalog.media SET from_tmdb = true, added_by = 'request' WHERE media_id = '{media}'; DELETE FROM availability.copies WHERE media_id = '{media}'; SELECT catalog.drop_title('{media}')");
        Assert.Equal(0L, await UserSqlAsync($"SELECT (SELECT count(*) FROM user_data.tracks WHERE media_id = '{media}') + (SELECT count(*) FROM user_data.track_told WHERE media_id = '{media}')"));
    }

    [Fact]
    public async Task Sledzona_kolekcja_obejmuje_czesci_ktorych_nikt_nie_ma()
    {
        _answers["/3/movie/1"] = (200, Full(1, "Pierwsza", "First", collection: 10));
        _answers["/3/movie/2"] = (200, Full(2, "Druga", "Second", "2032-06-01", collection: 10));
        AnswerCollection(10, (1, "First", "1999-03-30"), (2, "Second", "2032-06-01"));
        await ImportSeenAsync(_syncer.Movie("a", "Pierwsza", tmdb: "1"));
        await EnableAsync();
        for (var round = 0; round < 3; round++)
        {
            await DrainAsync();
            await DrainDetailsAsync();
            await TidyAsync();
        }

        var (ola, id) = await ViewerAsync(_syncer);
        await TrackedAsync(ola, new { collectionId = 10 });
        await TrackedLongAsync();
        var row = Assert.Single(Items((await ola.GetAsync("/api/tracking?lang=pl")).Body, "tracks"));
        Assert.Equal("2032-06-01", row.GetProperty("next").GetProperty("day").GetString());
        await AtAsync("2032-06-01 12:00:00Z");
        Assert.Equal("premiere release 2032-06-01", await ToldAsync(id));
        Assert.Equal(404, (await TrackAsync(ola, new { collectionId = 99 })).Status);
    }

    [Fact]
    public async Task Mail_o_sledzonych_wychodzi_tylko_za_osobna_zgoda()
    {
        _answers["/3/movie/1"] = (200, Film(1, "Film", Day(-1), ("PL", 3, Day(-1)), ("PL", 4, Day(60))));
        await ImportAsync(_syncer.Movie("a", "Film", tmdb: "1"));
        await EnableAsync();
        await DrainAsync();
        await using var server = new MailServer();
        await server.StartAsync();
        Assert.Equal(204, (await SmtpAsync(server.Host, server.Port)).Status);
        var (ola, _, email) = await MailPersonAsync();
        var (jan, _, silent) = await MailPersonAsync();
        var media = await MediaAsync("a");
        foreach (var person in new[] { ola, jan }) await TrackedAsync(person, new { mediaId = media });
        await TrackedLongAsync();
        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Put, "/api/account/mail", new { topics = new[] { "tracking" }, daily = false, timeZone = "Europe/Warsaw", language = "pl" })).Status);
        await Notices.CollectAsync(Cancel);
        await ComposeAsync();
        await SendMailAsync();
        Assert.Contains($"- Film (2021), w kinach: {Day(-1)}", Assert.Single(await server.ReadAsync(email)));
        Assert.Empty(await server.ReadAsync(silent));
        Assert.Equal("premiere 1", await NoticesAsync(jan));
    }

    [Fact]
    public async Task Portal_proponuje_ogladany_serial_ale_sam_go_nie_sledzi()
    {
        _tvdbAnswers["series/777/episodes/default/pol?page=0"] = (200, Episodes("Continuing", null, (1, 1, Day(-9), "A"), (1, 2, Day(9), "B")));
        await ImportAsync(Series("s", tvdb: "777"), Episode("11", "s", 1, 1));
        Assert.Equal(204, (await SaveTvdbAsync()).Status);
        await DrainTvdbAsync();
        var media = await MediaAsync("s");
        var (ola, id) = await ViewerAsync(_syncer);
        async Task<int> WorthAsync() => Items((await ola.GetAsync("/api/tracking?lang=pl")).Body, "worth").Length;
        Assert.Equal(0, await WorthAsync());
        await UserSqlAsync($"INSERT INTO user_data.watch_marks (user_id, media_id, part, watched) VALUES ('{id}', '{media}', '1x1', true)");
        Assert.Equal(1, await WorthAsync());
        Assert.Empty(Items((await ola.GetAsync("/api/tracking?lang=pl")).Body, "tracks"));
        await TrackedAsync(ola, new { mediaId = media });
        Assert.Equal(0, await WorthAsync());
        // Śledzony serial pyta TVDB co 4-5 dni, a nie co dwa tygodnie.
        Assert.InRange((double)(await SqlAsync("SELECT extract(epoch FROM next_check_at - now())::float8 / 86400 FROM catalog.tvdb_checks"))!, 0, 5.1);
    }
}
