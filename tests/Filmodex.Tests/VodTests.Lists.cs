using System.Text.Json;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Własne listy: kto czyją widzi, czego nie da się domyślić, zgłoszenia i losy tytułów oraz kont.</summary>
public sealed partial class VodTests
{
    private const string Lists = "/api/lists";

    private static async Task<Guid> NewListAsync(Human person, string name = "Na jesień", string visibility = "me", string? description = null, params Guid[] titles)
    {
        var reply = await PostAsync(person, Lists, new { name, description, visibility });
        Assert.True(reply.Status == 200, $"{reply.Status} {reply.Body}");
        var listId = reply.Body.GetProperty("listId").GetGuid();
        foreach (var mediaId in titles) await OkAsync(PutAsync(person, Lists + "/titles", new { listId, mediaId, listed = true }));
        return listId;
    }

    private static Task<Reply> ReadListAsync(Human person, Guid listId, string query = "lang=pl", bool moderating = false) => PostAsync(person, $"{Lists}/read?{query}", new { listId, moderating });
    private static async Task<JsonElement> ListAsync(Human person, Guid listId, string query = "lang=pl") => await ReadListAsync(person, listId, query) is { Status: 200 } reply ? reply.Body : throw new InvalidOperationException("Nie widać listy");
    private static string InList(JsonElement body) => string.Join(", ", Items(body, "titles").Select(row => $"{Int(row, "place")} {row.GetProperty("movie").GetProperty("title").GetString()}"));
    private static Task ShowAsync(Human person, Guid listId, string visibility, string name = "Na jesień", string? description = null) => OkAsync(PutAsync(person, Lists, new { listId, name, description, visibility }));
    private static async Task<JsonElement[]> BrowseAsync(Human person, string query = "") => Items((await person.Browser.GetAsync($"{Lists}/browse?{query}")).Body, "lists");
    private static string Named(IEnumerable<JsonElement> lists) => string.Join(", ", lists.Select(list => list.GetProperty("name").GetString() ?? "?"));
    private async Task<Human> ModeratorAsync()
    {
        var person = await HumanAsync("Moderator", _syncer);
        await UserRolesAsync(person.Id, true);
        return person;
    }

    private Task<object?> UserRolesAsync(Guid person, bool moderator) => _database.RunAsync(DbRole.Identity, $"UPDATE identity.users SET is_moderator = {moderator} WHERE user_id = '{person}'");

    /// <summary>Wszystko, czym można zapytać o cudzą listę. Odpowiedzi mają być takie, jakby listy nie było.</summary>
    private static async Task<string> TriedAsync(Human person, Guid listId, Guid mediaId)
    {
        (HttpMethod, string, object)[] ways =
        [
            (HttpMethod.Post, "/read", new { listId }), (HttpMethod.Post, "/read", new { listId, moderating = true }), (HttpMethod.Post, "/filters", new { listId }), (HttpMethod.Post, "/copy", new { listId }), (HttpMethod.Post, "/track", new { listId }),
            (HttpMethod.Post, "/report", new { listId, reason = "spam" }), (HttpMethod.Put, "/saved", new { listId, saved = true }), (HttpMethod.Post, "/delete", new { listId }),
            (HttpMethod.Put, "", new { listId, name = "Moja", visibility = "everyone" }), (HttpMethod.Put, "/titles", new { listId, mediaId, listed = true }), (HttpMethod.Put, "/titles", new { listId, mediaId, listed = false }),
            (HttpMethod.Put, "/note", new { listId, mediaId, note = "x" }), (HttpMethod.Put, "/order", new { listId, mediaId, place = 1 }),
        ];
        var said = "";
        foreach (var (method, path, body) in ways) said += await person.Browser.SendAsync(method, Lists + path, body) is var reply ? $"{path} {reply.Status} {reply.Body}\n" : "";
        return said + (await person.Browser.GetAsync(Lists + "/browse")).Body + (await person.Browser.GetAsync(Lists)).Body + (await PostAsync(person, Lists + "/of", new { mediaId })).Body;
    }

    [Fact]
    public async Task Cudza_lista_ktorej_nie_wolno_zobaczyc_wyglada_jak_nieistniejaca()
    {
        await SuggestionCatalogAsync();
        var (ola, znajoma, z_grupy, obcy) = (await HumanAsync("Ola", _syncer), await HumanAsync("Znajoma", _syncer), await HumanAsync("Zgrupy", _syncer), await HumanAsync("Obcy", _syncer));
        var (moderator, admin) = (await ModeratorAsync(), new Human(_admin, Guid.Empty, "admin"));
        await BefriendAsync(ola, znajoma);
        var posrednik = await HumanAsync("Pośrednik", _syncer);
        var groupId = await GroupAsync(posrednik, ola, z_grupy);
        var media = await MediaAsync("kf1");
        Human[] everyone = [znajoma, z_grupy, obcy, moderator, admin];

        async Task SeenByAsync(Guid listId, string who)
        {
            List<string> seen = [];
            foreach (var person in everyone)
            {
                var reply = await ReadListAsync(person, listId);
                Assert.Equal(reply.Status == 200, (await BrowseAsync(person)).Any(list => list.GetProperty("listId").GetGuid() == listId));
                if (reply.Status == 200) seen.Add(person.Name);
                else Assert.Equal(await TriedAsync(person, Guid.NewGuid(), media), await TriedAsync(person, listId, media));
            }

            Assert.Equal(who, string.Join(' ', seen));
        }

        var id = await NewListAsync(ola, titles: media);
        Assert.Equal("me", (await ListAsync(ola, id)).GetProperty("list").GetProperty("visibility").GetString());
        await SeenByAsync(id, "");
        await ShowAsync(ola, id, "friends");
        await SeenByAsync(id, "Znajoma Zgrupy");
        await ShowAsync(ola, id, "everyone");
        await SeenByAsync(id, "Znajoma Zgrupy Obcy Moderator admin");
        Assert.Equal(401, (await _api.NewBrowser().PostAsync(Lists + "/read", new { listId = id })).Status);

        // Nazwa autora tak, adres e-mail i to, co obejrzał, nie.
        await WatchAsync(ola.Browser, media);
        var shown = await ListAsync(obcy, id);
        Assert.Equal(("Ola", ola.Id), (shown.GetProperty("list").GetProperty("author").GetProperty("name").GetString(), shown.GetProperty("list").GetProperty("author").GetProperty("personId").GetGuid()));
        Assert.DoesNotContain("@", shown.GetRawText());
        Assert.Equal(["author", "changedAt", "covers", "description", "hidden", "isMine", "listId", "name", "saved", "saves", "titles", "visibility"], shown.GetProperty("list").EnumerateObject().Select(field => field.Name).Order());
        Assert.Equal((false, true), (SeenIn(shown), SeenIn(await ListAsync(ola, id))));

        // Zablokowani nie widzą nawzajem swoich list, bez względu na to, kto kogo zablokował.
        await OkAsync(PostAsync(ola, "/api/friends/block", new { personId = znajoma.Id }));
        await SeenByAsync(id, "Zgrupy Obcy Moderator admin");
        var other = await NewListAsync(znajoma, "Lista znajomej", "everyone", titles: media);
        Assert.Equal(await TriedAsync(ola, Guid.NewGuid(), media), await TriedAsync(ola, other, media));

        // Powrót do „tylko ja” działa od razu, także u kogoś, kto listę zapisał i zna jej adres.
        await OkAsync(PutAsync(obcy, Lists + "/saved", new { listId = id, saved = true }));
        Assert.Equal("Na jesień", Named(Items((await obcy.Browser.GetAsync(Lists)).Body, "saved")));
        await ShowAsync(ola, id, "me");
        await SeenByAsync(id, "");
        Assert.Empty(Items((await obcy.Browser.GetAsync(Lists)).Body, "saved"));

        // Zablokowane konto znika razem z listami.
        await ShowAsync(ola, id, "everyone");
        Assert.Equal(204, (await _admin.PostAsync($"/api/admin/users/{ola.Id}/block", new { })).Status);
        await SeenByAsync(id, "");
        Assert.NotEqual(Guid.Empty, groupId);
    }

    private static bool SeenIn(JsonElement list) => Items(list, "titles")[0].GetProperty("movie") .GetProperty("seen").ToString() == "watched";

    [Fact]
    public async Task Wlasna_kolejnosc_notatki_zapis_i_kopia()
    {
        await SuggestionCatalogAsync();
        var (ola, jan) = (await HumanAsync("Ola", _syncer), await HumanAsync("Jan"));
        Guid[] films = [await MediaAsync("kf1"), await MediaAsync("kf2"), await MediaAsync("kf3"), await MediaAsync("hu1")];
        var id = await NewListAsync(ola, visibility: "everyone", description: "Moje ulubione", titles: films);
        await OkAsync(PutAsync(ola, Lists + "/titles", new { listId = id, mediaId = films[0], listed = true }));
        Assert.Equal("1 Komedia francuska 1, 2 Komedia francuska 2, 3 Komedia francuska 3, 4 Horror 1", InList(await ListAsync(ola, id)));

        Task MoveAsync(int film, int place) => OkAsync(PutAsync(ola, Lists + "/order", new { listId = id, mediaId = films[film], place }));
        await MoveAsync(3, 1);
        Assert.Equal("1 Horror 1, 2 Komedia francuska 1, 3 Komedia francuska 2, 4 Komedia francuska 3", InList(await ListAsync(ola, id)));
        await MoveAsync(3, 3);
        await MoveAsync(0, 99);
        Assert.Equal("1 Komedia francuska 2, 2 Horror 1, 3 Komedia francuska 3, 4 Komedia francuska 1", InList(await ListAsync(ola, id)));
        Assert.Equal((422, 404), ((await PutAsync(ola, Lists + "/order", new { listId = id, mediaId = films[0], place = 0 })).Status, (await PutAsync(ola, Lists + "/order", new { listId = id, mediaId = Guid.NewGuid(), place = 1 })).Status));

        await OkAsync(PutAsync(ola, Lists + "/note", new { listId = id, mediaId = films[3], note = "  Straszny\nfilm " }));
        Assert.Equal("Straszny film", Items(await ListAsync(jan, id), "titles")[1].GetProperty("note").GetString());
        Assert.Equal(422, (await PutAsync(ola, Lists + "/note", new { listId = id, mediaId = films[3], note = new string('x', 301) })).Status);
        Assert.Equal((422, 422, 422), ((await PostAsync(ola, Lists, new { name = "  " })).Status, (await PostAsync(ola, Lists, new { name = new string('x', 81) })).Status, (await PostAsync(ola, Lists, new { name = "a", description = new string('x', 1001) })).Status));
        Assert.Equal(422, (await PostAsync(ola, Lists, new { name = "a", visibility = "all" })).Status);

        // Filtry katalogu zawężają listę, a miejsca zostają prawdziwe.
        Assert.Equal("2 Horror 1", InList(await ListAsync(jan, id, "lang=pl&genre=horror")));
        var options = (await PostAsync(jan, Lists + "/filters?lang=pl", new { listId = id })).Body.GetRawText();
        Assert.Contains("horror", options);
        Assert.DoesNotContain("western", options);

        // Autor zna tylko liczbę zapisów. Zapisana lista zmienia się razem z oryginałem, a kopia już nie.
        await OkAsync(PutAsync(jan, Lists + "/saved", new { listId = id, saved = true }));
        await OkAsync(PutAsync(jan, Lists + "/saved", new { listId = id, saved = true }));
        Assert.Equal("own_list", (await PutAsync(ola, Lists + "/saved", new { listId = id, saved = true })).ErrorCode);
        var mine = await ListAsync(ola, id);
        Assert.Equal(1, Int(mine.GetProperty("list"), "saves"));
        Assert.DoesNotContain(jan.Id.ToString(), mine.GetRawText());
        Assert.DoesNotContain("Jan", mine.GetRawText());
        var copy = (await PostAsync(jan, Lists + "/copy", new { listId = id })).Body.GetProperty("listId").GetGuid();
        await OkAsync(PutAsync(ola, Lists + "/titles", new { listId = id, mediaId = films[1], listed = false }));
        await ShowAsync(ola, id, "everyone", "Nowa nazwa");
        Assert.Equal("Nowa nazwa", Named(Items((await jan.Browser.GetAsync(Lists)).Body, "saved")));
        var copied = await ListAsync(jan, copy);
        Assert.Equal(("me", "Na jesień", 4), (copied.GetProperty("list").GetProperty("visibility").GetString(), copied.GetProperty("list").GetProperty("name").GetString(), Int(copied, "total")));
        Assert.DoesNotContain("Straszny", copied.GetRawText());
        Assert.DoesNotContain("ulubione", copied.GetRawText());

        var has = Items((await PostAsync(jan, Lists + "/of", new { mediaId = films[1] })).Body, "lists");
        Assert.True(Assert.Single(has).GetProperty("has").GetBoolean());
        await OkAsync(PutAsync(jan, Lists + "/saved", new { listId = id, saved = false }));
        Assert.Equal(0, Int((await ListAsync(ola, id)).GetProperty("list"), "saves"));
    }

    [Fact]
    public async Task Przegladanie_szuka_i_uklada_a_sledzenie_obejmuje_cala_liste()
    {
        await SuggestionCatalogAsync();
        var (ola, jan, ewa) = (await HumanAsync("Ola Łąka", _syncer), await HumanAsync("Jan", _syncer), await HumanAsync("Ewa", _syncer));
        var (first, second) = (await MediaAsync("kf1"), await MediaAsync("kf2"));
        var older = await NewListAsync(ola, "Święta z rodziną", "everyone", titles: [first, second]);
        await NewListAsync(jan, "Groza", "everyone");
        await NewListAsync(ewa, "Moja", "everyone");
        Assert.Equal("Groza, Święta z rodziną", Named(await BrowseAsync(ewa)));
        await OkAsync(PutAsync(jan, Lists + "/saved", new { listId = older, saved = true }));
        Assert.Equal("Święta z rodziną, Groza", Named(await BrowseAsync(ewa, "sort=saved")));
        Assert.Equal(("Święta z rodziną", "Święta z rodziną", ""), (Named(await BrowseAsync(ewa, "q=swieta")), Named(await BrowseAsync(ewa, "q=LAKA")), Named(await BrowseAsync(ewa, "q=moja"))));
        Assert.Equal(422, (await ewa.Browser.GetAsync(Lists + "/browse?sort=views")).Status);

        await OkAsync(PutAsync(ewa, "/api/tracking", new { mediaId = first, kinds = new[] { "cinema" }, server = false }));
        var tracked = (await PostAsync(ewa, Lists + "/track", new { listId = older })).Body;
        Assert.Equal((1, false), (Int(tracked, "added"), tracked.GetProperty("isFull").GetBoolean()));
        Assert.Equal("{cinema}", await UserSqlAsync($"SELECT kinds::text FROM user_data.tracks WHERE user_id = '{ewa.Id}' AND media_id = '{first}'"));
        Assert.Equal(0, Int((await PostAsync(ewa, Lists + "/track", new { listId = older })).Body, "added"));
    }

    [Fact]
    public async Task Moderator_ukrywa_tylko_zgloszona_publiczna_liste_a_autor_zna_powod()
    {
        await SuggestionCatalogAsync();
        var (ola, jan, moderator) = (await HumanAsync("Ola", _syncer), await HumanAsync("Jan", _syncer), await ModeratorAsync());
        var media = await MediaAsync("kf1");
        const string Secret = "Tajna nazwa";
        var id = await NewListAsync(ola, Secret, "friends", "Tajny opis", media);
        await OkAsync(PutAsync(ola, Lists + "/note", new { listId = id, mediaId = media, note = "Tajna notatka" }));
        await BefriendAsync(ola, jan);
        Task<Reply> ReportAsync(string reason = "offensive") => PostAsync(jan, Lists + "/report", new { listId = id, reason });
        Task<Reply> DecideAsync(string? hide, string? reason = null, Human? by = null) => PutAsync(by ?? moderator, "/api/admin/lists", new { listId = id, hide, reason });
        async Task<JsonElement[]> QueueAsync() => Items((await moderator.Browser.GetAsync("/api/admin/lists")).Body, "lists");

        // Lista dla znajomych nie jest sprawą moderatora.
        Assert.Equal("not_public_list", (await ReportAsync()).ErrorCode);
        Assert.Equal(404, (await DecideAsync("list", "powód")).Status);
        // Publiczna bez zgłoszenia też nie jest.
        await ShowAsync(ola, id, "everyone", Secret, "Tajny opis");
        Assert.Equal(404, (await DecideAsync("list", "powód")).Status);
        Assert.Empty(await QueueAsync());

        await OkAsync(ReportAsync());
        await OkAsync(ReportAsync("personal"));
        Assert.Equal(422, (await ReportAsync("nudna")).Status);
        Assert.Equal(["list_reported"], await KindsAsync(moderator));
        var asked = Assert.Single(await QueueAsync());
        Assert.Equal("personal 1", string.Join(' ', Items(asked, "reports").Select(row => $"{row.GetProperty("reason").GetString()} {Int(row, "count")}")));
        Assert.DoesNotContain("Jan", asked.GetRawText());
        Assert.DoesNotContain(jan.Id.ToString(), asked.GetRawText());
        Assert.Equal((403, 403), ((await DecideAsync("list", "x", jan)).Status, (await jan.Browser.GetAsync("/api/admin/lists")).Status));
        Assert.Equal((422, 422), ((await DecideAsync("list")).Status, (await DecideAsync("wszystko", "x")).Status));

        // Autor chowa listę: moderator od razu jej nie widzi.
        await ShowAsync(ola, id, "me", Secret, "Tajny opis");
        Assert.Empty(await QueueAsync());
        Assert.Empty(await KindsAsync(moderator));
        Assert.Equal((404, 404), ((await DecideAsync("list", "x")).Status, (await ReadListAsync(moderator, id, moderating: true)).Status));
        await ShowAsync(ola, id, "everyone", Secret, "Tajny opis");

        // Ukryty sam tekst: tytuły zostają, a nazwa, opis i notatka znikają, także z wyszukiwania i kopii.
        await OkAsync(DecideAsync("text", "Obraża innych"));
        var seen = (await ListAsync(jan, id)).GetRawText();
        Assert.Contains("Komedia francuska 1", seen);
        Assert.DoesNotContain("Tajn", seen);
        Assert.DoesNotContain("Obraża", seen);
        Assert.Empty(await BrowseAsync(jan, "q=tajna"));
        var copy = (await PostAsync(jan, Lists + "/copy?lang=pl", new { listId = id })).Body.GetProperty("listId").GetGuid();
        Assert.Equal("Skopiowana lista", (await ListAsync(jan, copy)).GetProperty("list").GetProperty("name").GetString());
        Assert.Contains("Tajna notatka", (await ReadListAsync(moderator, id, moderating: true)).Body.GetRawText());
        Assert.DoesNotContain("Tajn", (await ReadListAsync(jan, id, moderating: true)).Body.GetRawText());

        // Autor widzi wszystko razem z powodem i dostaje powiadomienie z nazwą listy.
        var own = (await ListAsync(ola, id)).GetProperty("list");
        Assert.Equal((Secret, "Obraża innych", "text"), (own.GetProperty("name").GetString(), own.GetProperty("hidden").GetProperty("reason").GetString(), own.GetProperty("hidden").GetProperty("what").GetString()));
        var notice = Assert.Single((await ola.Browser.GetAsync("/api/notices?lang=pl")).Body.EnumerateArray(), one => one.GetProperty("kind").GetString() == "list_hidden");
        Assert.Equal((id, Secret), (notice.GetProperty("list").GetProperty("listId").GetGuid(), notice.GetProperty("list").GetProperty("name").GetString()));

        // Ukryta cała lista znika innym, ale nie autorowi. Zmiana widoczności niczego nie obchodzi.
        await OkAsync(DecideAsync("list", "Dane innej osoby"));
        Assert.Equal(await TriedAsync(jan, Guid.NewGuid(), media), await TriedAsync(jan, id, media));
        await ShowAsync(ola, id, "friends", Secret);
        Assert.Equal(404, (await ReadListAsync(jan, id)).Status);
        await ShowAsync(ola, id, "everyone", Secret);
        Assert.Equal(404, (await ReadListAsync(jan, id)).Status);
        Assert.Equal(200, (await ReadListAsync(ola, id)).Status);
        await OkAsync(DecideAsync(null));
        Assert.Equal(200, (await ReadListAsync(jan, id)).Status);
        Assert.Contains("list_shown", await KindsAsync(ola));
        Assert.Empty(await QueueAsync());
        // Zgłoszenie bez skutku nie zawraca autorowi głowy.
        await OkAsync(ReportAsync());
        await OkAsync(DecideAsync(null));
        Assert.Single(await KindsAsync(ola), kind => kind.StartsWith("list_", StringComparison.Ordinal));

        var audit = await _database.RunAsync(DbRole.Identity, "SELECT string_agg(a::text, ' ') FROM identity.audit a") as string ?? "";
        Assert.Contains("list_hidden", audit);
        Assert.Contains("list_kept", audit);
        foreach (var hidden in new[] { "Tajn", "Obraża", "Dane innej", id.ToString() }) Assert.DoesNotContain(hidden, audit);
    }

    [Fact]
    public async Task Limity_i_losy_tytulow_oraz_kont()
    {
        await SuggestionCatalogAsync();
        var (ola, jan) = (await HumanAsync("Ola", _syncer), await HumanAsync("Jan", _syncer));
        var (first, second, spare) = (await MediaAsync("kf1"), await MediaAsync("kf2"), Guid.NewGuid());
        await SqlAsync($"INSERT INTO catalog.media (media_id, type, from_tmdb, added_by) VALUES ('{spare}', 'movie', true, 'collection')");
        var id = await NewListAsync(ola, visibility: "everyone", titles: [first, second]);
        var both = await NewListAsync(ola, "Tylko zapasowy", titles: first);
        await UserSqlAsync($"INSERT INTO user_data.list_titles (list_id, media_id, place, note) VALUES ('{id}', '{spare}', 0, 'zapasowy'), ('{both}', '{spare}', 5, 'zapasowy')");

        // Połączenie: gdzie był tylko zapasowy, przechodzi na właściwy, a gdzie oba, zostaje właściwy na swoim miejscu.
        await SqlAsync($"SELECT catalog.absorb('{spare}', '{second}')");
        Assert.Equal("1 Komedia francuska 1, 2 Komedia francuska 2", InList(await ListAsync(ola, id)));
        Assert.Equal("1 Komedia francuska 1, 2 Komedia francuska 2", InList(await ListAsync(ola, both)));

        // Ukryty tytuł znika innym razem z miejscem, a autor może go usunąć.
        await SqlAsync($"UPDATE catalog.media SET hidden_at = now() WHERE media_id = '{first}'");
        var others = await ListAsync(jan, id);
        Assert.Equal(("1 Komedia francuska 2", 1), (InList(others), Int(others.GetProperty("list"), "titles")));
        Assert.DoesNotContain(first.ToString(), others.GetRawText());
        Assert.Equal(404, (await PutAsync(ola, Lists + "/titles", new { listId = both, mediaId = Guid.NewGuid(), listed = true })).Status);
        await OkAsync(PutAsync(ola, Lists + "/titles", new { listId = id, mediaId = first, listed = false }));
        await SqlAsync($"UPDATE catalog.media SET hidden_at = NULL WHERE media_id = '{first}'");

        await UserSqlAsync($"INSERT INTO user_data.list_titles (list_id, media_id, place) SELECT '{id}', gen_random_uuid(), n FROM generate_series(1, 999) n");
        Assert.Equal("list_titles_full", (await PutAsync(ola, Lists + "/titles", new { listId = id, mediaId = first, listed = true })).ErrorCode);
        await OkAsync(PutAsync(ola, Lists + "/titles", new { listId = id, mediaId = second, listed = true }));
        await UserSqlAsync($"INSERT INTO user_data.lists (user_id, name) SELECT '{ola.Id}', 'x' FROM generate_series(1, 97)");
        // Dwie karty naraz nie obejdą limitu.
        var tried = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => PostAsync(ola, Lists, new { name = "Setna" })));
        Assert.Equal((1, 3), (tried.Count(reply => reply.Status == 200), tried.Count(reply => reply.ErrorCode == "too_many_lists")));

        // Usunięte konto zabiera listy, zapisy i zgłoszenia.
        var kept = await NewListAsync(jan, "Jana", "everyone");
        await OkAsync(PutAsync(ola, Lists + "/saved", new { listId = kept, saved = true }));
        await OkAsync(PostAsync(ola, Lists + "/report", new { listId = kept, reason = "spam" }));
        await OkAsync(PutAsync(jan, Lists + "/saved", new { listId = id, saved = true }));
        await _database.RunAsync(DbRole.Identity, "UPDATE identity.sessions SET confirmed_at = now()");
        await OkAsync(ola.Browser.SendAsync(HttpMethod.Delete, "/api/account", null));
        Assert.Equal("1 0 0 0", await UserSqlAsync("SELECT concat_ws(' ', (SELECT count(*) FROM user_data.lists), (SELECT count(*) FROM user_data.list_titles), (SELECT count(*) FROM user_data.list_saves), (SELECT count(*) FROM user_data.list_reports))"));
        Assert.Empty(Items((await jan.Browser.GetAsync(Lists)).Body, "saved"));
    }

    // ---------- statystyki ----------

    private static async Task<JsonElement> StatsAsync(Browser browser, string query = "") => await browser.GetAsync($"/api/stats?lang=pl&{query}") is { Status: 200 } reply ? reply.Body : throw new InvalidOperationException("Brak statystyk");
    private static string Counted(JsonElement body, string name, string value = "value") => string.Join(", ", Items(body, name).Select(row => $"{(row.GetProperty(value) is { ValueKind: JsonValueKind.Object } person ? person.GetProperty("name") : row.GetProperty(value))} {Int(row, "count")}"));

    [Fact]
    public async Task Statystyki_licza_tylko_to_co_wiadomo_i_tylko_dla_wlasciciela()
    {
        await SuggestionCatalogAsync();
        await _syncer.ChangesAsync(_syncer.NextRevision(), [Series("s", tmdb: "9"), Episode("s1", "s", 1, 1), Episode("s2", "s", 1, 2)]);
        await ProcessAsync();
        var (ola, jan) = (await HumanAsync("Ola", _syncer), await HumanAsync("Jan", _syncer));
        var link = await SyncTests.LinkAsync(ola.Browser, _syncer);
        // Północ w Polsce: 31 grudnia 23:30 czasu światowego to już Nowy Rok.
        Assert.Equal("6/0/0", await SyncTests.TellAsync(_syncer, link, 1, SyncTests.Seen("kf1", "2024-12-31T22:30:00Z"), SyncTests.Seen("n1", "2024-12-31T23:30:00Z"), SyncTests.Seen("n2", "2025-05-10T12:00:00Z"),
            SyncTests.Seen("hu1"), SyncTests.Seen("s1", "2025-06-01T12:00:00Z"), SyncTests.Seen("s2", "2025-06-02T12:00:00Z")));
        await SqlAsync($"UPDATE catalog.media SET runtime_minutes = 100 WHERE media_id = '{await MediaAsync("n1")}'; UPDATE catalog.media SET runtime_minutes = 130 WHERE media_id = '{await MediaAsync("n2")}'");
        await RateAsync(ola.Browser, await MediaAsync("n1"), 8);
        await RateAsync(ola.Browser, await MediaAsync("kf1"), 5);

        var year = await StatsAsync(ola.Browser, "year=2025");
        Assert.Equal((2, 1, 2), (Int(year, "films"), Int(year, "series"), Int(year, "episodes")));
        Assert.Equal("[2025,2024]", year.GetProperty("years").GetRawText());
        Assert.Equal(12, Items(year, "periods").Length);
        Assert.Equal("1:1/0 5:1/0 6:0/2", string.Join(' ', Items(year, "periods").Where(row => Int(row, "films") + Int(row, "episodes") > 0).Select(row => $"{Int(row, "period")}:{Int(row, "films")}/{Int(row, "episodes")}")));
        Assert.Equal(("Nowak pierwszy", "Nowak drugi"), (year.GetProperty("first").GetProperty("title").GetString(), year.GetProperty("longest").GetProperty("title").GetString()));
        Assert.Equal("series", year.GetProperty("last").GetProperty("type").GetString());
        Assert.Equal("Nowak 2", Counted(year, "directors"));
        Assert.Equal("2000 2, 2010 1", Counted(year, "decades"));
        Assert.Equal((1, 8), (Int(year.GetProperty("ratings"), "count"), Int(year.GetProperty("ratings"), "average")));
        // Bez daty nie trafia do żadnego roku, ale jest w całości.
        Assert.Equal((1, "2024-12-31"), (Int(year.GetProperty("undated"), "films"), year.GetProperty("since").GetString()));
        var all = await StatsAsync(ola.Browser);
        Assert.Equal((4, 2, 2), (Int(all, "films"), Int(all, "episodes"), Items(all, "periods").Length));
        Assert.Equal(1, Int(await StatsAsync(ola.Browser, "year=2024"), "films"));

        // Ukryty tytuł liczy się, ale bez nazwy.
        await SqlAsync($"UPDATE catalog.media SET hidden_at = now() WHERE media_id = '{await MediaAsync("n1")}'");
        year = await StatsAsync(ola.Browser, "year=2025");
        Assert.Equal(2, Int(year, "films"));
        Assert.DoesNotContain("Nowak pierwszy", year.GetRawText());

        // Nikt inny niczego nie zobaczy i nie ma parametru, którym mógłby spytać.
        foreach (var browser in new[] { jan.Browser, _admin }) Assert.Equal(0, Int(await StatsAsync(browser, $"userId={ola.Id}&personId={ola.Id}"), "films"));
        Assert.Equal(401, (await _api.NewBrowser().GetAsync("/api/stats")).Status);
        Assert.Equal(400, (await ola.Browser.GetAsync("/api/stats?year=abc")).Status);
    }

    // ---------- nieobejrzane na serwerze ----------

    [Fact]
    public async Task Nikt_nie_obejrzal_mowi_tylko_o_polaczonych_kontach_tego_serwera()
    {
        await ImportSeenAsync(FilmFile("a", "Film A", "1", 100), FilmFile("b", "Film B", "2", 100), FilmFile("c", "Film C", "3", 100), Series("s", tmdb: "9"), Episode("s1", "s", 1, 1), Episode("s2", "s", 1, 2));
        var other = await Syncer.CreateAsync(_api, _admin);
        await other.FullAsync(other.Movie("a", "Film A", tmdb: "1"), other.Movie("b", "Film B", tmdb: "2"));
        await ProcessAsync();
        var nobody = One("watched", "is", "nobody");
        async Task<string> WatchedAsync(string op, string value, Syncer server, Browser? by = null) => await FindAsync($$"""{"match":"all","items":[{"field":"watched","op":"{{op}}","values":[{{value}}]},{"field":"server","op":"is","values":["{{server.InstanceId}}"]}]}""", by: by) is var reply && reply.Status == 200 ? string.Join(", ", Items(reply.Body, "rows").Select(row => row.GetProperty("title").GetString())) : $"{reply.Status} {reply.Body}";
        async Task<string> AccountsAsync() => string.Join(' ', Items((await _admin.GetAsync($"{Files}/overview")).Body, "servers").OrderBy(server => server.GetProperty("instanceId").GetGuid() == other.InstanceId).Select(server => $"{Int(server, "linked")}/{Int(server, "reporting")}"));

        // Bez połączonych kont nie wiadomo nic, więc „nikt” nie pasuje do niczego.
        Assert.Equal(("0/0 0/0", ""), (await AccountsAsync(), Listed(await FindAsync(nobody))));
        Assert.Equal("Film A, Film B, Film C, Serial s", await WatchedAsync("unknown", "", _syncer));

        var ola = await HumanAsync("Ola Obejrzała", _syncer, other);
        var (here, there) = (await SyncTests.LinkAsync(ola.Browser, _syncer), await SyncTests.LinkAsync(ola.Browser, other));
        Assert.Equal("1/0 1/0", await AccountsAsync());
        await SyncTests.TellAsync(_syncer, here, 1, SyncTests.Seen("a"), SyncTests.Seen("s2"));
        await SyncTests.TellAsync(other, there, 1, SyncTests.Seen("b"));
        // Znak w portalu nie mówi nic o tym serwerze, a jeden odcinek to już „ktoś”.
        await WatchAsync(ola.Browser, await MediaAsync("c"));
        Assert.Equal("1/1 1/1", await AccountsAsync());
        Assert.Equal(("Film B, Film C", "Film A, Serial s"), (await WatchedAsync("is", "\"nobody\"", _syncer), await WatchedAsync("is", "\"someone\"", _syncer)));
        Assert.Equal("Film A", await WatchedAsync("is", "\"nobody\"", other));

        // Kto prowadzi jeden serwer, nie dowie się niczego o drugim, a w odpowiedzi nie ma osób, liczb ani dat.
        var (keeper, _) = await PersonAsync(false, _syncer.InstanceId);
        Assert.Equal("Film B, Film C", await WatchedAsync("is", "\"nobody\"", _syncer, keeper));
        Assert.StartsWith("403", await WatchedAsync("is", "\"nobody\"", other, keeper));
        Assert.Equal("Film B, Film C", string.Join(", ", Items((await FindAsync(nobody, by: keeper)).Body, "rows").Select(row => row.GetProperty("title").GetString())));
        var answer = (await FindAsync(One("watched", "is", "someone"), "column=watched", keeper)).Body.GetRawText();
        Assert.Contains("\"watched\":\"someone\"", answer);
        foreach (var hidden in new[] { ola.Id.ToString(), "Obejrzała", here.ToString(), "percent", "progress" }) Assert.DoesNotContain(hidden, answer);
        Assert.Equal(403, (await FindAsync(nobody, by: ola.Browser)).Status);

        // Arkusz sam mówi, na ilu kontach się opiera.
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_api.Address, $"{Files}/export?lang=pl&filter={Uri.EscapeDataString(nobody)}&column=size"));
        request.Headers.Add("Cookie", $"{Filmodex.Api.Accounts.SessionStore.CookieName}={keeper.Cookie}");
        using var client = new HttpClient();
        var sheet = await (await client.SendAsync(request, Cancel)).Content.ReadAsStringAsync(Cancel);
        Assert.Contains("nikt z połączonych kont, które przysłały historię: 1", sheet);

        // Odłączone konto przestaje się liczyć.
        Assert.InRange((await ola.Browser.SendAsync(HttpMethod.Delete, $"/api/account/links/{here}", null)).Status, 200, 204);
        Assert.StartsWith("0/0", await AccountsAsync());
    }
}
