using Filmodex.Data;
using System.Text.Json;

namespace Filmodex.Tests;

/// <summary>Subskrypcje: wybór, odmiany serwisów, prywatność, filtry i powiadomienie.</summary>
public sealed partial class VodTests
{
    private static Task<Reply> SubscribeAsync(Browser browser, string service, bool subscribed = true) => browser.SendAsync(HttpMethod.Put, "/api/account/subscriptions", new { service, subscribed });
    private static async Task SubscribedAsync(Browser browser, params string[] services)
    {
        foreach (var service in services) Assert.Equal(204, (await SubscribeAsync(browser, service)).Status);
    }

    private static async Task SubscriptionSettingsAsync(Browser browser, object settings) => Assert.Equal(204, (await browser.SendAsync(HttpMethod.Put, "/api/account/subscriptions/settings", settings)).Status);
    private static async Task<JsonElement> SubscriptionsAsync(Browser browser) => (await browser.GetAsync("/api/account/subscriptions")).Body;
    private static string Services(IEnumerable<JsonElement> services) => string.Join(", ", services.Select(service => service.GetProperty("service").GetString()));

    /// <summary>Oferty w Polsce: rodzaj i nazwy serwisów.</summary>
    private static string Watch(params (string Kind, string[] Names)[] offers) => JsonSerializer.Serialize(new
    {
        id = 1, results = new Dictionary<string, object> { ["PL"] = offers.ToDictionary(offer => offer.Kind, offer => offer.Names.Select((name, index) => new { provider_name = name, display_priority = index })) },
    });

    /// <summary>Pięć filmów w różnych serwisach. Pierwszy jest na serwerze osoby, która ma do niego przypisanie.</summary>
    private async Task OffersAsync()
    {
        _answers["/3/movie/1/watch/providers"] = (200, Watch(("flatrate", ["Netflix", "Netflix Standard with Ads"]), ("buy", ["Sklep"])));
        _answers["/3/movie/2/watch/providers"] = (200, Watch(("flatrate", ["Disney Plus"])));
        _answers["/3/movie/3/watch/providers"] = (200, Watch(("rent", ["Netflix"])));
        _answers["/3/movie/4/watch/providers"] = (200, Watch(("free", ["Darmowy"]), ("ads", ["Pluto TV"])));
        _answers["/3/movie/5/watch/providers"] = (200, Watch(("flatrate", ["HBO Max Amazon Channel", "Netflix basic with Ads"])));
        await ImportAsync([.. Enumerable.Range(1, 5).Select(number => _syncer.Movie($"{number}", $"Film {number}", tmdb: $"{number}")), _syncer.Movie("6", "Film 6", imdb: "tt0000066")]);
        await EnableAsync();
        await DrainAsync();
    }

    [Fact]
    public async Task Przy_kilku_serwerach_mozna_wybrac_ktore_sprawdzic()
    {
        await OffersAsync();
        var (other, foreign) = (await Syncer.CreateAsync(_api, _admin), await Syncer.CreateAsync(_api, _admin));
        await other.FullAsync(other.Movie("2b", "Film 2", tmdb: "2"), other.Movie("7", "Film 7", tmdb: "7"));
        await foreign.FullAsync(foreign.Movie("8", "Film 8", tmdb: "8"));
        await ProcessAsync();
        var (ola, _) = await ViewerAsync(_syncer, other);
        var (jeden, _) = await ViewerAsync(other);
        await SubscribedAsync(jeden, "netflix");
        string first = $"server={_syncer.InstanceId}", second = $"server={other.InstanceId}";

        Assert.Equal("Film 1, Film 2, Film 3, Film 4, Film 5, Film 6, Film 7", await NamesAsync(ola, "available=true"));
        Assert.Equal("Film 2, Film 7", await NamesAsync(ola, second));
        Assert.Equal("Film 2, Film 7", await NamesAsync(ola, "available=true&" + second));
        Assert.Equal("Film 1, Film 2, Film 3, Film 4, Film 5, Film 6, Film 7", await NamesAsync(ola, $"{first}&{second}"));
        // Cudzy serwer nic nie daje i nie różni się od nieistniejącego.
        Assert.Equal(("", ""), (await NamesAsync(ola, $"server={foreign.InstanceId}"), await NamesAsync(ola, $"server={Guid.NewGuid()}")));
        Assert.Equal(400, (await ola.GetAsync("/api/movies?server=zly")).Status);
        // Razem z subskrypcjami dalej „lub”: serwer zawęża tylko pliki.
        Assert.Equal("Film 1, Film 2, Film 5, Film 7", await NamesAsync(jeden, $"subscribed=true&{second}"));
        Assert.Equal("Film 1, Film 5", await NamesAsync(jeden, $"subscribed=true&{first}"));

        async Task<JsonElement> OptionsAsync(Browser browser, string query = "") => (await browser.GetAsync($"/api/movies/filters?type=movie&{query}")).Body;
        Assert.Equal([_syncer.InstanceId, other.InstanceId], Items(await OptionsAsync(ola), "servers").Select(server => server.GetProperty("value").GetGuid()).ToHashSet());
        Assert.Equal(other.InstanceId, Assert.Single(Items(await OptionsAsync(jeden), "servers")).GetProperty("value").GetGuid());
        // Liczniki jakości też dotyczą wybranego serwera i zgadzają się z listą.
        foreach (var quality in Items(await OptionsAsync(ola, second), "resolutions"))
            Assert.Equal((await TilesAsync(ola, $"{second}&resolution={quality.GetProperty("value").GetString()}")).Length, Int(quality, "count"));
    }

    [Theory]
    [InlineData("Netflix", "netflix")]
    [InlineData("Netflix Standard with Ads", "netflix")]
    [InlineData("Netflix basic with Ads", "netflix")]
    [InlineData("Max", "hbo max")]
    [InlineData("HBO Max", "hbo max")]
    [InlineData("HBO Max Amazon Channel", "hbo max amazon channel")]
    [InlineData("Amazon Prime Video", "prime video")]
    [InlineData("Amazon Prime Video with Ads", "prime video")]
    [InlineData("Disney Plus", "disney")]
    [InlineData("Disney+", "disney")]
    [InlineData("Apple TV Plus", "apple tv")]
    [InlineData("Apple TV+", "apple tv")]
    [InlineData("Paramount Plus Apple TV Channel", "paramount apple tv channel")]
    [InlineData("SkyShowtime", "skyshowtime")]
    [InlineData("MUBI", "mubi")]
    public async Task Odmiany_serwisu_to_jeden_serwis_a_kanal_w_sklepie_to_inny(string name, string key) => Assert.Equal(key, await SqlAsync($"SELECT catalog.service_key('{name}')"));

    [Fact]
    public async Task Wybor_serwisow_dziala_w_kazdym_filtrze_a_wypozyczenie_to_nie_subskrypcja()
    {
        await OffersAsync();
        var (ola, _) = await ViewerAsync(_syncer);
        var (obcy, _) = await ViewerAsync();
        var state = await SubscriptionsAsync(ola);
        // Najczęstszy pierwszy, odmiany razem, a sklepów i wypożyczalni nie ma na liście.
        Assert.Equal("netflix, disney, hbo max amazon channel", Services(Items(state, "services")));
        Assert.Equal(["Netflix", "Netflix Standard with Ads", "Netflix basic with Ads"], Items(Items(state, "services")[0], "names").Select(name => name.GetString()).Order(StringComparer.Ordinal));
        Assert.Equal(("me", false, "PL"), (state.GetProperty("visibility").GetString(), state.GetProperty("free").GetBoolean(), state.GetProperty("country").GetString()));

        // Bez subskrypcji nic nie pasuje, a strona wie, że trzeba je wybrać.
        Assert.Equal("", await NamesAsync(obcy, "subscribed=true"));
        Assert.False((await obcy.GetAsync("/api/movies/filters?type=all")).Body.GetProperty("subscriptions").GetBoolean());
        await SubscribedAsync(obcy, "netflix");
        Assert.True((await obcy.GetAsync("/api/movies/filters?type=all")).Body.GetProperty("subscriptions").GetBoolean());
        Assert.Equal("Film 1, Film 5", await NamesAsync(obcy, "subscribed=true"));
        Assert.Equal("Film 1, Film 5", await NamesAsync(obcy, "watchable=true"));
        await SubscriptionSettingsAsync(obcy, new { free = true });
        Assert.Equal("Film 1, Film 4, Film 5", await NamesAsync(obcy, "subscribed=true"));

        // Dwa miejsca naraz się sumują. „Obcy” ma tylko subskrypcje, a Ola najpierw tylko serwer, a potem oba.
        Assert.Equal("Film 1, Film 4, Film 5", await NamesAsync(obcy, "available=true&subscribed=true"));
        Assert.Equal("Film 1, Film 2, Film 3, Film 4, Film 5, Film 6", await NamesAsync(ola, "available=true&subscribed=true"));
        // Jakość zna tylko plik, więc z nią zostają tytuły z serwera.
        Assert.Equal(await NamesAsync(ola, "available=true&resolution=4K"), await NamesAsync(ola, "available=true&subscribed=true&resolution=4K"));
        Assert.Equal("", await NamesAsync(obcy, "available=true&subscribed=true&resolution=4K&resolution=1080p"));

        // Słowo „mogę obejrzeć” to serwery albo subskrypcje, a samo „dostępne na Jellyfinie” dalej znaczy same serwery.
        Assert.Equal("Film 1, Film 2, Film 3, Film 4, Film 5, Film 6", await NamesAsync(ola, "watchable=true"));
        Assert.Equal("", await NamesAsync(ola, "subscribed=true"));
        Assert.Equal("", await NamesAsync(obcy, "available=true"));
        Assert.Equal("Film 5", await NamesAsync(obcy, "subscribed=true&service=HBO Max Amazon Channel"));
        // Razem z rankingiem i innymi filtrami.
        Assert.Equal("", await NamesAsync(obcy, "subscribed=true&by=tmdb&ranking=true"));
        Assert.Equal("Film 1, Film 5", await NamesAsync(obcy, "subscribed=true&vod=true&service=Netflix&service=Netflix basic with Ads"));

        // Na kafelku i stronie tytułu własne są oznaczone, a na stronie tytułu także pierwsze.
        await SubscribedAsync(obcy, "hbo max amazon channel");
        var tile = (await TilesAsync(obcy, "q=Film 5"))[0].GetProperty("subscribed");
        Assert.Equal((2, "hbo max amazon channel, netflix"), (Int(tile, "count"), Services(Items(tile, "services"))));
        Assert.Equal(JsonValueKind.Null, (await TilesAsync(ola))[0].GetProperty("subscribed").ValueKind);
        await SubscribeAsync(obcy, "hbo max amazon channel", false);
        var offer = Items((await DetailsAsync(obcy, await MediaAsync("5"))).GetProperty("vod"), "offers")[0];
        Assert.Equal(["Netflix basic with Ads True", "HBO Max Amazon Channel False"], Items(offer, "services").Select(service => $"{service.GetProperty("name").GetString()} {service.GetProperty("own").GetBoolean()}"));

        Assert.Equal(422, (await SubscribeAsync(ola, "nie ma takiego")).Status);
        Assert.Equal(422, (await ola.SendAsync(HttpMethod.Put, "/api/account/subscriptions/settings", new { visibility = "wszyscy" })).Status);
        Assert.Equal(401, (await _api.NewBrowser().GetAsync("/api/account/subscriptions")).Status);
    }

    [Fact]
    public async Task Serwis_ktory_zniknal_zostaje_do_odznaczenia_a_zmiana_kraju_niczego_nie_kasuje()
    {
        await OffersAsync();
        var (ola, _) = await ViewerAsync();
        await SubscribedAsync(ola, "disney", "netflix");
        _answers["/3/movie/2/watch/providers"] = (200, Watch(("flatrate", ["Nowy serwis"])));
        await AgeAsync("next_check_at = now()");
        await DrainAsync();
        var state = await SubscriptionsAsync(ola);
        Assert.Equal(("disney", "Disney Plus"), (Items(state, "gone")[0].GetProperty("service").GetString(), Items(state, "gone")[0].GetProperty("name").GetString()));
        Assert.Equal("Film 1, Film 5", await NamesAsync(ola, "subscribed=true"));

        // W nowym kraju nie ma jeszcze ofert, ale wybór czeka.
        Assert.Equal(204, (await SaveAsync(country: "DE")).Status);
        state = await SubscriptionsAsync(ola);
        Assert.Equal((0, 2), (Items(state, "services").Length, Items(state, "gone").Length));
        Assert.Equal("", await NamesAsync(ola, "subscribed=true"));
        await SubscribeAsync(ola, "disney", false);
        Assert.Equal("netflix", Services(Items(await SubscriptionsAsync(ola), "gone")));
    }

    [Fact]
    public async Task Subskrypcje_widzi_tylko_ten_komu_wolno_a_reszta_dostaje_to_samo_co_o_nikim()
    {
        await OffersAsync();
        var people = new List<Human>();
        foreach (var name in new[] { "Ola", "Znajomy", "Z grupy", "Obcy", "Zablokowany", "Bez subskrypcji" }) people.Add(await HumanAsync(name));
        var (ola, friend, member, stranger, enemy, plain) = (people[0], people[1], people[2], people[3], people[4], people[5]);
        var admin = new Human(_admin, Guid.Empty, "admin");
        await BefriendAsync(ola, friend);
        var groupId = await GroupAsync(friend, ola);
        await JoinAsync(friend, groupId, member);
        await SubscribedAsync(ola.Browser, "netflix", "disney");
        async Task<bool> SeesAsync(Human viewer) => (await viewer.Browser.PostAsync("/api/subscriptions", new { people = new[] { ola.Id } })).Body.GetProperty("subscriptions").GetArrayLength() == 1;
        // Kolejno: znajomy, osoba z grupy, obcy i administrator.
        async Task<string> AllAsync() => $"{await SeesAsync(friend)} {await SeesAsync(member)} {await SeesAsync(stranger)} {await SeesAsync(admin)}";

        // Domyślnie nikt, także administrator. Odpowiedź jest taka sama jak o osobie bez subskrypcji i o nikim.
        Assert.Equal("False False False False", await AllAsync());
        Assert.True(await SeesAsync(ola));
        await SubscriptionSettingsAsync(plain.Browser, new { visibility = "everyone" });
        string Raw(Reply reply) => $"{reply.Status} {reply.Body.GetRawText()}";
        var hidden = Raw(await _admin.PostAsync("/api/subscriptions", new { people = new[] { ola.Id } }));
        Assert.Equal(hidden, Raw(await _admin.PostAsync("/api/subscriptions", new { people = new[] { plain.Id } })));
        Assert.Equal(hidden, Raw(await _admin.PostAsync("/api/subscriptions", new { people = new[] { Guid.NewGuid() } })));

        await SubscriptionSettingsAsync(ola.Browser, new { visibility = "friends" });
        Assert.Equal("True True False False", await AllAsync());
        await SubscriptionSettingsAsync(ola.Browser, new { visibility = "everyone" });
        Assert.Equal("True True True True", await AllAsync());
        var shown = Items((await stranger.Browser.PostAsync("/api/subscriptions", new { people = new[] { ola.Id, plain.Id } })).Body, "subscriptions");
        Assert.Equal("disney, netflix", Services(Items(Assert.Single(shown), "services")));
        // Zablokowanie działa od razu i w obie strony.
        await BefriendAsync(ola, enemy);
        await OkAsync(PostAsync(ola, "/api/friends/block", new { personId = enemy.Id }));
        Assert.False(await SeesAsync(enemy));
        // Zmiana widoczności nie rusza drugiego ustawienia.
        await SubscriptionSettingsAsync(ola.Browser, new { free = true });
        await SubscriptionSettingsAsync(ola.Browser, new { visibility = "me" });
        Assert.True((await SubscriptionsAsync(ola.Browser)).GetProperty("free").GetBoolean());
        Assert.Equal("False False False False", await AllAsync());
        Assert.Equal(422, (await _admin.PostAsync("/api/subscriptions", new { people = Array.Empty<Guid>() })).Status);
    }

    [Fact]
    public async Task O_pojawieniu_sie_w_subskrypcji_portal_mowi_raz()
    {
        await OffersAsync();
        var (ola, olaId) = await ViewerAsync();
        var (jan, janId) = await ViewerAsync();
        var (film, old) = (await MediaAsync("3"), await MediaAsync("1"));
        foreach (var person in new[] { ola, jan })
        {
            await SubscribedAsync(person, "netflix");
            await TrackedAsync(person, new { mediaId = film, subscribed = person == ola });
        }

        // Jest tam od dawna, więc to nie nowość.
        await TrackedAsync(ola, new { mediaId = old, subscribed = true });
        await TrackedLongAsync();
        await UserSqlAsync("UPDATE user_data.subscriptions SET added_at = now() - interval '50 days'");
        async Task<string> NewsAsync(Guid person) => (string)(await UserSqlAsync($"SELECT coalesce(string_agg(media_id || ' ' || premiere, '; '), '') FROM user_data.notices WHERE user_id = '{person}' AND kind = 'in_subscription'"))!;
        await UserSqlAsync("SELECT user_data.collect_tracking(now())");
        Assert.Equal("", await NewsAsync(olaId));

        async Task CheckAsync(string answer)
        {
            _answers["/3/movie/3/watch/providers"] = (200, answer);
            await AgeAsync("next_check_at = now()");
            await DrainAsync();
            await UserSqlAsync("SELECT user_data.collect_tracking(now())");
        }

        // Cudzy serwis i wypożyczenie nic nie znaczą.
        await CheckAsync(Watch(("flatrate", ["Disney Plus"]), ("rent", ["Netflix"])));
        Assert.Equal("", await NewsAsync(olaId));
        await CheckAsync(Watch(("flatrate", ["Disney Plus", "Netflix"])));
        Assert.Equal(($"{film} Netflix", ""), (await NewsAsync(olaId), await NewsAsync(janId)));
        // Zniknięcie i powrót albo nowa odmiana to nie druga nowość.
        await CheckAsync(Watch(("flatrate", ["Disney Plus"])));
        await CheckAsync(Watch(("flatrate", ["Netflix", "Netflix Standard with Ads"])));
        Assert.Equal($"{film} Netflix", await NewsAsync(olaId));
        var notice = Assert.Single((await ola.GetAsync("/api/notices?lang=pl")).Body.EnumerateArray(), row => row.GetProperty("kind").GetString() == "in_subscription");
        Assert.Equal("Netflix", Items(notice, "items")[0].GetProperty("premiere").GetString());

        // Domyślny wybór pamięta także to, a śledzenie samych subskrypcji wystarczy.
        Assert.Equal(204, (await jan.SendAsync(HttpMethod.Put, "/api/tracking/defaults", new { kinds = Array.Empty<string>(), server = false, whole = false, subscribed = true })).Status);
        await TrackedAsync(jan, new { mediaId = old });
        Assert.Equal("{} False True", await UserSqlAsync($"SELECT concat_ws(' ', kinds::text, CASE WHEN server THEN 'True' ELSE 'False' END, CASE WHEN subscribed THEN 'True' ELSE 'False' END) FROM user_data.tracks WHERE user_id = '{janId}' AND media_id = '{old}'"));
    }

    [Fact]
    public async Task Kalendarz_wie_co_jest_na_moich_platformach_a_konto_znika_z_subskrypcjami()
    {
        await OffersAsync();
        UpcomingSeries(20, "Serial Netflixa", 60, 213, "Netflix", (1, 1, Day(9)));
        Upcoming(21, "Tylko kino", 50, Day(10), ("PL", 3, Day(10)));
        _answers["/3/movie/21"] = (200, _answers["/3/movie/21"].Body.Replace("Netflix", "Sklep"));
        await SearchPremieresAsync();
        var (ola, olaId) = await ViewerAsync();
        await SubscribedAsync(ola, "netflix");
        async Task<string> MineAsync(Browser browser) => string.Join(" ", Items(await CalendarAsync(browser, Day(0), Day(30)), "entries").Select(entry => entry.GetProperty("subscribed").GetBoolean()));
        Assert.Equal(("True False", "False False"), (await MineAsync(ola), await MineAsync(_admin)));
        Assert.True((await CalendarAsync(ola, Day(0), Day(30))).GetProperty("subscriptions").GetBoolean());

        Assert.Equal(204, (await ola.SendAsync(HttpMethod.Delete, "/api/account", null)).Status);
        Assert.Equal(0L, await UserSqlAsync("SELECT count(*) FROM user_data.subscriptions"));
    }

    [Fact]
    public async Task Pelna_lista_subskrypcji_mowi_o_tym_wprost_takze_przy_dwoch_naraz()
    {
        await OffersAsync();
        var (ola, _) = await ViewerAsync();
        await SubscribedAsync(ola, "netflix");
        await _database.RunAsync(DbRole.UserData, "INSERT INTO user_data.subscriptions (user_id, service, name) SELECT user_id, 'dawny ' || n, 'Dawny' FROM user_data.subscriptions CROSS JOIN generate_series(1, 98) n");
        // 99 zajętych: z dwóch nowych naraz wchodzi jeden, a drugi dostaje jasną odmowę.
        string[] both = ["disney", "hbo max amazon channel"];
        var replies = await Task.WhenAll(both.Select(service => SubscribeAsync(ola, service)));
        Assert.Equal([204, 409], replies.Select(reply => reply.Status).Order());
        Assert.Equal("too_many_subscriptions", replies.Single(reply => reply.Status == 409).ErrorCode);
        Assert.Equal(100, (await SubscriptionsAsync(ola)).GetProperty("own").GetArrayLength());
        // Ponowny wybór się udaje, nieznany serwis to inny błąd, a po odznaczeniu znowu jest miejsce.
        Assert.Equal(204, (await SubscribeAsync(ola, "netflix")).Status);
        Assert.Equal(422, (await SubscribeAsync(ola, "nie ma takiego")).Status);
        await SubscribeAsync(ola, "dawny 1", false);
        await SubscribedAsync(ola, both);
        Assert.Equal(100, (await SubscriptionsAsync(ola)).GetProperty("own").GetArrayLength());
    }
}
