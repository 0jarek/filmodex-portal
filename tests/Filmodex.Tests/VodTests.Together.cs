using System.Text.Json;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Znajomi, grupy, wspólny wybór i głosowania. Najważniejsze: kto czego nie zobaczy i czego się nie domyśli.</summary>
public sealed partial class VodTests
{
    private sealed record Human(Browser Browser, Guid Id, string Name);

    private async Task<Human> HumanAsync(string name, params Syncer[] servers)
    {
        var (browser, id) = await ViewerAsync(servers);
        Assert.Equal(204, (await browser.SendAsync(HttpMethod.Put, "/api/account", new { displayName = name })).Status);
        return new Human(browser, id, name);
    }

    private static Task<Reply> PostAsync(Human person, string path, object body) => person.Browser.PostAsync(path, body);
    private static Task<Reply> PutAsync(Human person, string path, object body) => person.Browser.SendAsync(HttpMethod.Put, path, body);
    private static async Task<JsonElement> TogetherAsync(Human person) => (await person.Browser.GetAsync("/api/together")).Body;
    private static string[] NamesIn(JsonElement body, string list) => [.. body.GetProperty(list).EnumerateArray().Select(entry => entry.GetProperty("name").GetString()!)];
    private static async Task<string[]> FriendsOf(Human person, string list = "friends") => NamesIn((await TogetherAsync(person)).GetProperty("people"), list);
    private static async Task<string[]> FoundAsync(Human person, string name) => NamesIn((await PostAsync(person, "/api/friends/search", new { name })).Body, "people");
    private static Task FindableAsync(Human person, bool enabled = true) => PutAsync(person, "/api/together/findable", new { enabled });
    private static async Task<string[]> KindsAsync(Human person) => [.. (await person.Browser.GetAsync("/api/notices?lang=pl")).Body.EnumerateArray().Select(notice => notice.GetProperty("kind").GetString()!)];
    private static async Task OkAsync(Task<Reply> reply) => Assert.InRange((await reply).Status, 200, 204);

    private static async Task BefriendAsync(Human one, Human other)
    {
        var code = (await PostAsync(one, "/api/friends/code", new { })).Body.GetProperty("code").GetString();
        await OkAsync(PostAsync(other, "/api/friends/code/use", new { code }));
    }

    private static async Task<Guid> GroupAsync(Human owner, params Human[] members)
    {
        var groupId = (await PostAsync(owner, "/api/groups", new { name = "Piątkowe kino" })).Body.GetProperty("groupId").GetGuid();
        foreach (var member in members) await JoinAsync(owner, groupId, member);
        return groupId;
    }

    private static async Task JoinAsync(Human owner, Guid groupId, Human member)
    {
        if (!(await FriendsOf(owner)).Contains(member.Name)) await BefriendAsync(owner, member);
        await OkAsync(PostAsync(owner, "/api/groups/invite", new { groupId, personId = member.Id }));
        await OkAsync(PostAsync(member, "/api/groups/answer", new { groupId, accept = true }));
    }

    private static async Task<JsonElement> ReadGroupAsync(Human person, Guid groupId) => (await PostAsync(person, "/api/groups/read", new { groupId })).Body;
    private static Task ShareAsync(Human person, Guid groupId, bool allowed = true) => OkAsync(PutAsync(person, "/api/groups/history", new { groupId, allowed }));

    private static async Task<JsonElement> ChooseAsync(Human person, Guid? groupId, Human[] people, string type = "movie", object? more = null)
    {
        var body = JsonSerializer.SerializeToNode(more ?? new { })!.AsObject();
        body["groupId"] = groupId;
        body["people"] = JsonSerializer.SerializeToNode(people.Select(other => other.Id));
        body["lang"] = "pl";
        body["type"] = type;
        var reply = await person.Browser.PostAsync("/api/together/titles", body);
        Assert.True(reply.Status == 200, $"{reply.Status} {reply.Body}");
        return reply.Body;
    }

    private static async Task<JsonElement> VoteAsync(Human person, Guid voteId) => (await PostAsync(person, "/api/votes/read", new { voteId, lang = "pl" })).Body;
    private static Task CastAsync(Human person, Guid voteId, Guid mediaId, string? choice) => OkAsync(PutAsync(person, "/api/votes/ballot", new { voteId, mediaId, choice }));
    private static Task DoneAsync(Human person, Guid voteId, bool done = true) => OkAsync(PutAsync(person, "/api/votes/done", new { voteId, done }));

    private static async Task<Guid> StartVoteAsync(Human person, Guid groupId, Human[] people, params Guid[] titles)
    {
        var reply = await PostAsync(person, "/api/votes", new { groupId, people = people.Select(other => other.Id), titles, hours = 24 });
        Assert.True(reply.Status == 200, $"{reply.Status} {reply.Body}");
        return reply.Body.GetProperty("voteId").GetGuid();
    }

    // ---------- osoby ----------

    [Fact]
    public async Task Ukryta_osoba_wyglada_jak_nieistniejaca()
    {
        var (ola, jan) = (await HumanAsync("Ola Łąka"), await HumanAsync("Jan"));
        var admin = new Human(_admin, Guid.Empty, "admin");
        foreach (var viewer in new[] { jan, admin })
        {
            Assert.Empty(await FoundAsync(viewer, "ola"));
            foreach (var path in new[] { "/api/friends/invite", "/api/friends/block" })
            {
                var (hidden, nobody) = (await PostAsync(viewer, path, new { personId = ola.Id }), await PostAsync(viewer, path, new { personId = Guid.NewGuid() }));
                Assert.Equal((404, nobody.Body.GetRawText()), (hidden.Status, hidden.Body.GetRawText()));
            }

            Assert.Equal(404, (await PostAsync(viewer, "/api/friends/answer", new { personId = ola.Id, accept = true })).Status);
            Assert.Equal(404, (await PutAsync(viewer, "/api/friends/history", new { personId = ola.Id, allowed = true })).Status);
        }

        // Po zgodzie widać tylko nazwę. Polskie znaki i wielkość liter nie mają znaczenia.
        await FindableAsync(ola);
        var found = (await PostAsync(jan, "/api/friends/search", new { name = "LAKA" })).Body.GetProperty("people")[0];
        Assert.Equal(["name", "personId", "state"], found.EnumerateObject().Select(field => field.Name).Order());
        Assert.Equal(("Ola Łąka", "none"), (found.GetProperty("name").GetString(), found.GetProperty("state").GetString()));
        Assert.Empty(await FoundAsync(ola, "ola"));
        Assert.Equal(422, (await PostAsync(jan, "/api/friends/search", new { name = "o" })).Status);

        // Cofnięcie zgody chowa ją od razu, także z wysłanych zaproszeń.
        await OkAsync(PostAsync(jan, "/api/friends/invite", new { personId = ola.Id }));
        Assert.Equal(["Ola Łąka"], await FriendsOf(jan, "sent"));
        await FindableAsync(ola, false);
        Assert.Empty(await FoundAsync(jan, "ola"));
        Assert.Empty(await FriendsOf(jan, "sent"));
        // Zaproszenie, które już dostała, zostaje jej decyzją.
        Assert.Equal(["Jan"], await FriendsOf(ola, "received"));

        // Zablokowane konto znika tak samo.
        await FindableAsync(ola);
        Assert.Equal(204, (await _admin.PostAsync($"/api/admin/users/{ola.Id}/block", new { })).Status);
        Assert.Empty(await FoundAsync(jan, "ola"));
        Assert.Equal(404, (await PostAsync(jan, "/api/friends/invite", new { personId = ola.Id })).Status);
    }

    [Fact]
    public async Task Odmowa_i_blokada_sa_ciche()
    {
        var (ola, jan) = (await HumanAsync("Ola"), await HumanAsync("Jan"));
        await FindableAsync(ola);
        await OkAsync(PostAsync(jan, "/api/friends/invite", new { personId = ola.Id }));
        Assert.Equal(["friend_invited"], await KindsAsync(ola));
        var before = (await TogetherAsync(jan)).GetRawText() + (await PostAsync(jan, "/api/friends/search", new { name = "ola" })).Body.GetRawText();
        await OkAsync(PostAsync(ola, "/api/friends/answer", new { personId = jan.Id, accept = false }));
        Assert.Equal(before, (await TogetherAsync(jan)).GetRawText() + (await PostAsync(jan, "/api/friends/search", new { name = "ola" })).Body.GetRawText());
        Assert.Empty(await KindsAsync(jan));
        // Ponowne zaproszenie, także po wycofaniu, wygląda na udane, ale druga osoba nic nie dostaje.
        await OkAsync(PostAsync(jan, "/api/friends/invite", new { personId = ola.Id }));
        await OkAsync(PostAsync(jan, "/api/friends/withdraw", new { personId = ola.Id }));
        Assert.Empty(await FriendsOf(jan, "sent"));
        await OkAsync(PostAsync(jan, "/api/friends/invite", new { personId = ola.Id }));
        Assert.Equal(["Ola"], await FriendsOf(jan, "sent"));
        Assert.Empty(await KindsAsync(ola));
        Assert.Empty(await FriendsOf(ola, "received"));

        // Odmowa nie zamyka drogi osobie, która odmówiła: jej zaproszenie od razu łączy, nawet gdy Jan jest ukryty.
        await OkAsync(PostAsync(ola, "/api/friends/invite", new { personId = jan.Id }));
        Assert.Equal(["Ola", "Jan"], [.. await FriendsOf(jan), .. await FriendsOf(ola)]);
        Assert.Equal(409, (await PostAsync(ola, "/api/friends/invite", new { personId = jan.Id })).Status);

        // Usunięcie i blokada wyglądają dla Jana tak samo: Oli nie ma na liście. Nikt mu o tym nie mówi.
        await OkAsync(PostAsync(ola, "/api/friends/block", new { personId = jan.Id }));
        Assert.Empty(await FriendsOf(jan));
        Assert.Empty(await KindsAsync(jan));
        Assert.Empty(await FoundAsync(jan, "ola"));
        Assert.DoesNotContain("Ola", (await TogetherAsync(jan)).GetRawText());
        Assert.Equal(404, (await PostAsync(jan, "/api/friends/invite", new { personId = ola.Id })).Status);
        Assert.Equal(404, (await PostAsync(jan, "/api/friends/block", new { personId = ola.Id })).Status);
        var code = (await PostAsync(ola, "/api/friends/code", new { })).Body.GetProperty("code").GetString();
        var (stopped, wrong) = (await PostAsync(jan, "/api/friends/code/check", new { code }), await PostAsync(jan, "/api/friends/code/check", new { code = "AAAA-BBBB-CCCC" }));
        Assert.Equal((422, wrong.Body.GetRawText()), (stopped.Status, stopped.Body.GetRawText()));
        Assert.Equal(["Jan"], await FriendsOf(ola, "blocked"));
        await OkAsync(PostAsync(ola, "/api/friends/unblock", new { personId = jan.Id }));
        Assert.Equal(["Ola"], await FoundAsync(jan, "ola"));
    }

    [Fact]
    public async Task Kod_laczy_raz_takze_ukryta_osobe()
    {
        var (ola, jan, ewa) = (await HumanAsync("Ola"), await HumanAsync("Jan"), await HumanAsync("Ewa"));
        var code = (await PostAsync(ola, "/api/friends/code", new { })).Body.GetProperty("code").GetString()!;
        // W bazie jest tylko skrót.
        Assert.Equal(0L, await UserSqlAsync($"SELECT count(*) FROM user_data.friend_codes WHERE encode(code_hash, 'escape') ILIKE '%{code[..4]}%' OR octet_length(code_hash) <> 32"));
        Assert.Equal((422, "own_code"), (await PostAsync(ola, "/api/friends/code/use", new { code })) is var own ? (own.Status, own.ErrorCode) : default);
        Assert.Equal("Ola", (await PostAsync(jan, "/api/friends/code/check", new { code = code.ToLowerInvariant().Replace("-", " ") })).Body.GetProperty("name").GetString());
        Assert.Empty(await FriendsOf(jan));
        await OkAsync(PostAsync(jan, "/api/friends/code/use", new { code }));
        Assert.Equal(["Ola", "Jan"], [.. await FriendsOf(jan), .. await FriendsOf(ola)]);
        Assert.Equal((422, "invalid_friend_code"), (await PostAsync(ewa, "/api/friends/code/use", new { code })) is var used ? (used.Status, used.ErrorCode) : default);

        // Kto już jest znajomym, nie zużywa kodu. Unieważniony i stary nie działają.
        code = (await PostAsync(ola, "/api/friends/code", new { })).Body.GetProperty("code").GetString()!;
        Assert.Equal(409, (await PostAsync(jan, "/api/friends/code/use", new { code })).Status);
        await UserSqlAsync("UPDATE user_data.friend_codes SET expires_at = now()");
        Assert.Equal(422, (await PostAsync(ewa, "/api/friends/code/use", new { code })).Status);
        code = (await PostAsync(ola, "/api/friends/code", new { })).Body.GetProperty("code").GetString()!;
        await OkAsync(ola.Browser.SendAsync(HttpMethod.Delete, "/api/friends/code", null));
        Assert.Equal(422, (await PostAsync(ewa, "/api/friends/code/use", new { code })).Status);

        // Zgadywanie: pięć złych prób na kwadrans, a potem nie przechodzi nawet dobry kod. Naraz czeka najwyżej 10 kodów.
        for (var attempt = 0; attempt < 2; attempt++) Assert.Equal(422, (await PostAsync(ewa, "/api/friends/code/check", new { code = "ZZZZ-ZZZZ-ZZZZ" })).Status);
        code = (await PostAsync(ola, "/api/friends/code", new { })).Body.GetProperty("code").GetString()!;
        Assert.Equal(429, (await PostAsync(ewa, "/api/friends/code/use", new { code })).Status);
        for (var number = 2; number <= 10; number++) Assert.Equal(200, (await PostAsync(ola, "/api/friends/code", new { })).Status);
        Assert.Equal((409, "too_many_codes"), (await PostAsync(ola, "/api/friends/code", new { })) is var full ? (full.Status, full.ErrorCode) : default);
        // Zaproszenia też mają limit, liczony także dla numerów, których nie ma.
        for (var number = 0; number < 20; number++) Assert.Equal(404, (await PostAsync(jan, "/api/friends/invite", new { personId = Guid.NewGuid() })).Status);
        Assert.Equal(429, (await PostAsync(jan, "/api/friends/invite", new { personId = Guid.NewGuid() })).Status);
    }

    // ---------- grupy ----------

    [Fact]
    public async Task Grupa_od_zaproszenia_do_ostatniej_osoby()
    {
        var (ola, jan, ewa) = (await HumanAsync("Ola"), await HumanAsync("Jan"), await HumanAsync("Ewa"));
        var groupId = await GroupAsync(ola);
        // Zaprosić można tylko znajomego, a samo zaproszenie nikogo nie dodaje i nie zdradza, kto jest w grupie.
        Assert.Equal(404, (await PostAsync(ola, "/api/groups/invite", new { groupId, personId = jan.Id })).Status);
        await BefriendAsync(ola, jan);
        await BefriendAsync(ola, ewa);
        await OkAsync(PostAsync(ola, "/api/groups/invite", new { groupId, personId = jan.Id }));
        Assert.Equal(["group_invited"], await KindsAsync(jan));
        Assert.Equal(404, (await PostAsync(jan, "/api/groups/read", new { groupId })).Status);
        var invitation = (await TogetherAsync(jan)).GetProperty("invitations")[0];
        Assert.Equal(("Piątkowe kino", 1, "Ola"), (invitation.GetProperty("name").GetString(), Int(invitation, "people"), invitation.GetProperty("from").GetString()));
        // Odmowa jest cicha.
        await OkAsync(PostAsync(jan, "/api/groups/answer", new { groupId, accept = false }));
        Assert.Equal(["Jan"], NamesIn(await ReadGroupAsync(ola, groupId), "invited"));
        await OkAsync(PostAsync(ola, "/api/groups/invite", new { groupId, personId = jan.Id }));
        Assert.Empty(await KindsAsync(jan));
        await UserSqlAsync("DELETE FROM user_data.group_invitations");
        await JoinAsync(ola, groupId, jan);
        await JoinAsync(ola, groupId, ewa);

        // Jan i Ewa się nie znają i są ukryci, ale w grupie widzą swoje nazwy.
        var group = await ReadGroupAsync(jan, groupId);
        Assert.Equal(["Ola", "Jan", "Ewa"], NamesIn(group, "members"));
        Assert.Equal(["isMe", "isOwner", "name", "personId", "shares"], group.GetProperty("members")[0].EnumerateObject().Select(field => field.Name).Order());
        Assert.Equal(["Ola"], await FriendsOf(jan));

        // Tylko właściciel zmienia grupę.
        foreach (var (method, path, body) in new (HttpMethod, string, object)[]
        {
            (HttpMethod.Put, "/api/groups/name", new { groupId, name = "Inna" }), (HttpMethod.Post, "/api/groups/invite", new { groupId, personId = ola.Id }), (HttpMethod.Post, "/api/groups/withdraw", new { groupId, personId = ola.Id }),
            (HttpMethod.Post, "/api/groups/remove", new { groupId, personId = ewa.Id }), (HttpMethod.Put, "/api/groups/owner", new { groupId, personId = jan.Id }),
        }) Assert.Equal((403, "not_group_owner"), await jan.Browser.SendAsync(method, path, body) is var refused ? (refused.Status, refused.ErrorCode) : default);
        await OkAsync(PutAsync(ola, "/api/groups/name", new { groupId, name = " Sobota " }));
        Assert.Equal("Sobota", (await ReadGroupAsync(jan, groupId)).GetProperty("name").GetString());
        Assert.Equal(422, (await PutAsync(ola, "/api/groups/name", new { groupId, name = " " })).Status);

        // Przekazanie, wyjście właściciela i najdłużej obecna osoba.
        Assert.Equal(404, (await PutAsync(ola, "/api/groups/owner", new { groupId, personId = Guid.NewGuid() })).Status);
        Assert.True((await ReadGroupAsync(ola, groupId)).GetProperty("isOwner").GetBoolean());
        await OkAsync(PutAsync(ola, "/api/groups/owner", new { groupId, personId = ewa.Id }));
        Assert.True((await ReadGroupAsync(ewa, groupId)).GetProperty("isOwner").GetBoolean());
        await OkAsync(PostAsync(ewa, "/api/groups/leave", new { groupId }));
        Assert.True((await ReadGroupAsync(ola, groupId)).GetProperty("isOwner").GetBoolean());
        // Zablokowany właściciel oddaje grupę od razu i znika innym z oczu.
        Assert.Equal(204, (await _admin.PostAsync($"/api/admin/users/{ola.Id}/block", new { })).Status);
        group = await ReadGroupAsync(jan, groupId);
        Assert.Equal(["Jan"], NamesIn(group, "members"));
        Assert.True(group.GetProperty("isOwner").GetBoolean());
        await OkAsync(PostAsync(jan, "/api/groups/leave", new { groupId }));
        await UserSqlAsync($"SELECT user_data.leave_group('{groupId}', '{ola.Id}')");
        Assert.Equal(0L, await UserSqlAsync("SELECT (SELECT count(*) FROM user_data.groups) + (SELECT count(*) FROM user_data.group_members) + (SELECT count(*) FROM user_data.group_invitations)"));
    }

    [Fact]
    public async Task Obcy_byly_czlonek_i_administrator_nie_dostaja_nic()
    {
        await SuggestionCatalogAsync();
        var (ola, jan, former, stranger) = (await HumanAsync("Ola", _syncer), await HumanAsync("Jan", _syncer), await HumanAsync("Były", _syncer), await HumanAsync("Obcy", _syncer));
        var (keeper, keeperId) = await PersonAsync(true, _syncer.InstanceId);
        var groupId = await GroupAsync(ola, jan, former);
        await ShareAsync(ola, groupId);
        var titles = new[] { await MediaAsync("kf1"), await MediaAsync("kf2") };
        var voteId = await StartVoteAsync(ola, groupId, [jan, former], titles);
        await CastAsync(former, voteId, titles[0], "yes");
        await OkAsync(PostAsync(ola, "/api/groups/remove", new { groupId, personId = former.Id }));

        (HttpMethod, string, object)[] calls =
        [
            (HttpMethod.Post, "/api/groups/read", new { groupId }), (HttpMethod.Put, "/api/groups/name", new { groupId, name = "x" }), (HttpMethod.Post, "/api/groups/invite", new { groupId, personId = jan.Id }),
            (HttpMethod.Post, "/api/groups/withdraw", new { groupId, personId = jan.Id }), (HttpMethod.Post, "/api/groups/answer", new { groupId, accept = true }), (HttpMethod.Post, "/api/groups/leave", new { groupId }),
            (HttpMethod.Post, "/api/groups/remove", new { groupId, personId = jan.Id }), (HttpMethod.Put, "/api/groups/owner", new { groupId, personId = jan.Id }), (HttpMethod.Put, "/api/groups/history", new { groupId, allowed = true }),
            (HttpMethod.Post, "/api/together/titles", new { groupId, people = new[] { jan.Id } }), (HttpMethod.Post, "/api/votes", new { groupId, people = new[] { jan.Id }, titles, hours = 24 }),
            (HttpMethod.Post, "/api/votes/read", new { voteId }), (HttpMethod.Put, "/api/votes/ballot", new { voteId, mediaId = titles[0], choice = "yes" }), (HttpMethod.Put, "/api/votes/done", new { voteId, done = true }), (HttpMethod.Post, "/api/votes/end", new { voteId }),
        ];
        foreach (var viewer in new[] { former, stranger, new Human(_admin, Guid.Empty, ""), new Human(keeper, keeperId, "") })
            foreach (var (method, path, body) in calls)
            {
                var reply = await viewer.Browser.SendAsync(method, path, body);
                Assert.True(reply.Status == 404, $"{viewer.Name} {path}: {reply.Status}");
                // Ta sama odpowiedź co przy grupie, której nie ma.
                var missing = await viewer.Browser.SendAsync(method, path, JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(body).Replace($"{groupId}", $"{Guid.NewGuid()}").Replace($"{voteId}", $"{Guid.NewGuid()}")));
                Assert.Equal(missing.Body.GetRawText(), reply.Body.GetRawText());
            }

        foreach (var viewer in new[] { former, stranger, new Human(_admin, Guid.Empty, ""), new Human(keeper, keeperId, "") })
        {
            var own = await TogetherAsync(viewer);
            Assert.Equal((0, 0), (own.GetProperty("groups").GetArrayLength(), own.GetProperty("invitations").GetArrayLength()));
        }

        Assert.DoesNotContain("vote_started", await KindsAsync(former));
        // Głos usuniętej osoby zniknął.
        Assert.Equal(0L, await UserSqlAsync("SELECT count(*) FROM user_data.ballots"));
        // Niezalogowany nie wchodzi nigdzie.
        foreach (var (method, path, body) in calls) Assert.Equal(401, (await _api.NewBrowser().SendAsync(method, path, body)).Status);
        Assert.Equal(401, (await _api.NewBrowser().GetAsync("/api/together")).Status);
        // Były członek nie wybierze też nikogo jako znajomego, bo nim nie jest.
        Assert.Equal(404, (await PostAsync(former, "/api/together/titles", new { people = new[] { jan.Id } })).Status);
    }

    // ---------- wspólny wybór ----------

    [Fact]
    public async Task Wynik_jest_tylko_z_serwera_ktory_maja_wszyscy()
    {
        var second = await SuggestionCatalogAsync();
        var (ola, jan, ewa) = (await HumanAsync("Ola", _syncer, second), await HumanAsync("Jan", _syncer), await HumanAsync("Ewa", second));
        var groupId = await GroupAsync(ola, jan, ewa);
        var withJan = TitlesIn(await ChooseAsync(ola, groupId, [jan]), "titles");
        Assert.Equal(17, withJan.Length);
        Assert.DoesNotContain("Komedia z cudzego serwera", withJan);
        Assert.Equal(["Komedia z cudzego serwera"], TitlesIn(await ChooseAsync(ola, groupId, [ewa]), "titles"));
        var none = await ChooseAsync(ola, groupId, [jan, ewa]);
        Assert.Equal(("no_server", 0), (StateOf(none), none.GetProperty("titles").GetArrayLength()));
        // Bez grupy, ze znajomymi. Jan i Ewa się nie znają, więc sami się nie wybiorą.
        Assert.Equal(17, TitlesIn(await ChooseAsync(ola, null, [jan]), "titles").Length);
        Assert.Equal(404, (await PostAsync(jan, "/api/together/titles", new { people = new[] { ewa.Id } })).Status);
        Assert.Equal(422, (await PostAsync(ola, "/api/together/titles", new { groupId, people = new[] { ola.Id } })).Status);

        // Filtry i odebrany serwer.
        Assert.All(TitlesIn(await ChooseAsync(ola, groupId, [jan], more: new { from = 1985, to = 1985 }), "titles"), title => Assert.StartsWith("Horror", title));
        Assert.Empty(TitlesIn(await ChooseAsync(ola, groupId, [jan], "series"), "titles"));
        Assert.Equal(422, (await PostAsync(ola, "/api/together/titles", new { groupId, people = new[] { jan.Id }, qualities = new[] { "8K" } })).Status);
        await UnassignAsync(jan.Id, _syncer);
        Assert.Equal("no_server", StateOf(await ChooseAsync(ola, groupId, [jan])));
    }

    [Fact]
    public async Task Bez_zgody_nie_da_sie_niczego_wywnioskowac()
    {
        await SuggestionCatalogAsync();
        var (ola, jan, ewa) = (await HumanAsync("Ola", _syncer), await HumanAsync("Jan", _syncer), await HumanAsync("Ewa", _syncer));
        var groupId = await GroupAsync(ola, jan, ewa);
        await WatchAsync(ola.Browser, await MediaAsync("wp1"));
        await RateAsync(ola.Browser, await MediaAsync("kf1"), 9);
        // Zgoda Ewy jest po to, żeby sprawdzić, że wynik z Janem różni się od wyniku bez niego tylko podpisem.
        await ShareAsync(ewa, groupId);
        await WatchAsync(ewa.Browser, await MediaAsync("hu1"));

        async Task<string[]> LookAsync() =>
        [
            (await ChooseAsync(ola, groupId, [jan])).GetRawText(), (await ChooseAsync(ola, groupId, [jan, ewa])).GetRawText(), (await ChooseAsync(ola, null, [jan])).GetRawText(),
            (await ChooseAsync(ewa, groupId, [ola, jan])).GetRawText(), (await ChooseAsync(ola, groupId, [jan], more: new { from = 1995, to = 1995 })).GetRawText(), (await ReadGroupAsync(ola, groupId)).GetRawText(),
        ];
        var before = await LookAsync();
        await WatchAsync(jan.Browser, await MediaAsync("kf2"));
        await RateAsync(jan.Browser, await MediaAsync("kf3"), 10);
        await RateAsync(jan.Browser, await MediaAsync("hu2"), 1);
        await TasteAsync(jan.Browser, await MediaAsync("kf4"), "no");
        await TasteAsync(jan.Browser, await MediaAsync("hu3"), "like");
        // Dwie osoby, trzy osoby, znajomi bez grupy, inna osoba z grupy i zawężony filtr: ani jednej różnicy, bajt po bajcie.
        Assert.Equal(before, await LookAsync());

        // Zmiana składu też nic nie mówi: z Janem i bez niego są te same tytuły w tej samej kolejności i z tymi samymi powodami.
        var (with, without) = (await ChooseAsync(ola, groupId, [jan, ewa]), await ChooseAsync(ola, groupId, [ewa]));
        Assert.Equal(without.GetProperty("titles").GetRawText(), with.GetProperty("titles").GetRawText());
        Assert.Equal(["Jan"], with.GetProperty("unknown").EnumerateArray().Select(name => name.GetString()));
        Assert.Equal(0, without.GetProperty("unknown").GetArrayLength());
        Assert.Contains("Komedia francuska 2", TitlesIn(with, "titles"));
        // Własna historia działa zawsze, bo wynik widzi tylko pytający. Zgoda Ewy zabiera to, co widziała.
        Assert.DoesNotContain("Western 1", TitlesIn(with, "titles"));
        Assert.DoesNotContain("Horror 1", TitlesIn(with, "titles"));
        // Zgoda Ewy w grupie nie jest zgodą wobec Oli jako znajomej.
        Assert.Contains("Ewa", (await ChooseAsync(ola, null, [ewa])).GetProperty("unknown").GetRawText());
    }

    [Fact]
    public async Task Zgoda_dziala_tylko_tam_gdzie_ja_dano_i_da_sie_ja_cofnac()
    {
        await SuggestionCatalogAsync();
        var (ola, jan, ewa) = (await HumanAsync("Ola", _syncer), await HumanAsync("Jan", _syncer), await HumanAsync("Ewa", _syncer));
        var (groupId, other) = (await GroupAsync(ola, jan), await GroupAsync(ola, jan));
        var link = await SyncTests.LinkAsync(jan.Browser, _syncer);
        Assert.Equal("1/0/0", await SyncTests.TellAsync(_syncer, link, 1, SyncTests.Seen("kf2", "2026-12-20T20:00:00Z")));
        await WatchAsync(jan.Browser, await MediaAsync("kf3"));
        await ShareAsync(jan, groupId);
        async Task<string[]> TitlesAsync(Human viewer, Guid? group, params Human[] people) => TitlesIn(await ChooseAsync(viewer, group, people), "titles");

        Assert.Empty((await TitlesAsync(ola, groupId, jan)).Intersect(["Komedia francuska 2", "Komedia francuska 3"]));
        // Druga grupa i znajomy bez grupy to osobne zgody.
        Assert.Equal(17, (await TitlesAsync(ola, other, jan)).Length);
        Assert.Equal(17, (await TitlesAsync(ola, null, jan)).Length);
        await OkAsync(PutAsync(jan, "/api/friends/history", new { personId = ola.Id, allowed = true }));
        Assert.Equal(15, (await TitlesAsync(ola, null, jan)).Length);

        // Kto dołączył po zgodzie, nie jest nią objęty, dopóki Jan jej nie ponowi.
        await JoinAsync(ola, groupId, ewa);
        Assert.Equal("some", (await ReadGroupAsync(jan, groupId)).GetProperty("sharing").GetString());
        Assert.Equal(17, (await TitlesAsync(ewa, groupId, jan)).Length);
        Assert.Equal(15, (await TitlesAsync(ola, groupId, jan)).Length);
        await ShareAsync(jan, groupId);
        Assert.Equal(("all", 15), ((await ReadGroupAsync(jan, groupId)).GetProperty("sharing").GetString(), (await TitlesAsync(ewa, groupId, jan)).Length));

        // Lista „Chcę obejrzeć” nigdy nie trafia do cudzego wyniku.
        var before = (await ChooseAsync(ola, groupId, [jan])).GetRawText();
        await OkAsync(PutAsync(jan, "/api/watchlist", new { mediaId = await MediaAsync("wp2"), saved = true }));
        Assert.Equal(before, (await ChooseAsync(ola, groupId, [jan])).GetRawText());

        // Usunięcie historii, blokada wobec jednej osoby i cofnięcie zgody działają od razu.
        await OkAsync(jan.Browser.SendAsync(HttpMethod.Delete, "/api/history", null));
        Assert.Equal(17, (await TitlesAsync(ola, groupId, jan)).Length);
        await WatchAsync(jan.Browser, await MediaAsync("kf3"));
        Assert.Equal(16, (await TitlesAsync(ola, groupId, jan)).Length);
        await OkAsync(PostAsync(jan, "/api/friends/block", new { personId = ola.Id }));
        Assert.Equal((17, 16), ((await TitlesAsync(ola, groupId, jan)).Length, (await TitlesAsync(ewa, groupId, jan)).Length));
        await ShareAsync(jan, groupId, false);
        Assert.Equal(17, (await TitlesAsync(ewa, groupId, jan)).Length);
    }

    // ---------- głosowanie ----------

    [Fact]
    public async Task Glosowanie_od_poczatku_do_wyniku()
    {
        await SuggestionCatalogAsync();
        var (ola, jan, ewa, adam) = (await HumanAsync("Ola", _syncer), await HumanAsync("Jan", _syncer), await HumanAsync("Ewa", _syncer), await HumanAsync("Adam", _syncer));
        var groupId = await GroupAsync(ola, jan, ewa, adam);
        var (first, second, third) = (await MediaAsync("kf1"), await MediaAsync("kf2"), await MediaAsync("kf3"));
        foreach (var body in new object[] { new { groupId, people = new[] { jan.Id }, titles = new[] { first, first }, hours = 24 }, new { groupId, people = new[] { jan.Id }, titles = new[] { first, second }, hours = 5 }, new { groupId, people = Array.Empty<Guid>(), titles = new[] { first, second }, hours = 1 } })
            Assert.Equal(422, (await PostAsync(jan, "/api/votes", body)).Status);
        Assert.Equal(404, (await PostAsync(jan, "/api/votes", new { groupId, people = new[] { ola.Id }, titles = new[] { first, Guid.NewGuid() }, hours = 1 })).Status);
        // Zaczyna zwykły członek. Adam dziś nie ogląda, więc tylko patrzy.
        var voteId = await StartVoteAsync(jan, groupId, [ola, ewa], first, second, third);
        Assert.Equal((409, "vote_running"), (await PostAsync(ola, "/api/votes", new { groupId, people = new[] { jan.Id }, titles = new[] { first, second }, hours = 1 })) is var again ? (again.Status, again.ErrorCode) : default);
        Assert.Contains("vote_started", await KindsAsync(ola));
        Assert.DoesNotContain("vote_started", await KindsAsync(jan));
        Assert.DoesNotContain("vote_started", await KindsAsync(adam));
        Assert.Equal(403, (await PutAsync(adam, "/api/votes/ballot", new { voteId, mediaId = first, choice = "yes" })).Status);
        Assert.Equal(403, (await PostAsync(ewa, "/api/votes/end", new { voteId })).Status);

        // Pierwszy: 3 × tak i nic więcej ponad drugi, który ma jedno „nie”.
        await CastAsync(jan, voteId, first, "maybe");
        var before = (await VoteAsync(ola, voteId)).GetRawText();
        await CastAsync(ewa, voteId, first, "yes");
        await CastAsync(ewa, voteId, second, "yes");
        await CastAsync(ewa, voteId, third, "no");
        // Cudzych głosów w trakcie nie widać wcale.
        Assert.Equal(before, (await VoteAsync(ola, voteId)).GetRawText());
        await CastAsync(ola, voteId, first, "maybe");
        await CastAsync(ola, voteId, second, "yes");
        await CastAsync(ola, voteId, third, "yes");
        await CastAsync(ola, voteId, third, null);
        await CastAsync(jan, voteId, second, "no");
        Assert.Equal(404, (await PutAsync(jan, "/api/votes/ballot", new { voteId, mediaId = await MediaAsync("hu1"), choice = "yes" })).Status);
        Assert.Equal(422, (await PutAsync(jan, "/api/votes/ballot", new { voteId, mediaId = first, choice = "może" })).Status);
        await DoneAsync(jan, voteId);
        await DoneAsync(ewa, voteId);
        var vote = await VoteAsync(ola, voteId);
        Assert.Equal((3, 2, false, JsonValueKind.Null), (Int(vote, "people"), Int(vote, "done"), vote.GetProperty("isDone").GetBoolean(), vote.GetProperty("titles")[0].GetProperty("result").ValueKind));
        await DoneAsync(ola, voteId);

        vote = await VoteAsync(adam, voteId);
        Assert.Equal((first, 3), (vote.GetProperty("winner").GetGuid(), Int(vote, "people")));
        Assert.Equal("""{"yes":1,"maybe":2,"no":0}""", vote.GetProperty("titles")[0].GetProperty("result").GetRawText());
        Assert.Contains("vote_ended", await KindsAsync(ola));
        Assert.DoesNotContain("vote_started", await KindsAsync(ola));
        Assert.Equal((409, "vote_ended"), (await PutAsync(ola, "/api/votes/ballot", new { voteId, mediaId = first, choice = "no" })) is var late ? (late.Status, late.ErrorCode) : default);
        // Kto jak głosował, nie zostaje nawet w bazie.
        Assert.Equal(0L, await UserSqlAsync("SELECT (SELECT count(*) FROM user_data.ballots) + (SELECT count(*) FROM user_data.vote_people)"));
    }

    [Fact]
    public async Task Remis_czas_i_brak_glosow()
    {
        await SuggestionCatalogAsync();
        var (ola, jan, ewa) = (await HumanAsync("Ola", _syncer), await HumanAsync("Jan", _syncer), await HumanAsync("Ewa", _syncer));
        var groupId = await GroupAsync(ola, jan, ewa);
        var (first, second, third) = (await MediaAsync("kf1"), await MediaAsync("kf2"), await MediaAsync("kf3"));

        async Task<Guid?> WinnerAsync(params (Human Who, Guid Title, string Choice)[] ballots)
        {
            var voteId = await StartVoteAsync(ola, groupId, [jan, ewa], first, second, third);
            foreach (var (who, title, choice) in ballots) await CastAsync(who, voteId, title, choice);
            await UserSqlAsync("UPDATE user_data.votes SET ends_at = now() WHERE ended_at IS NULL");
            var vote = await VoteAsync(jan, voteId);
            Assert.NotEqual(JsonValueKind.Null, vote.GetProperty("endedAt").ValueKind);
            return vote.GetProperty("winner") is { ValueKind: JsonValueKind.String } winner ? winner.GetGuid() : null;
        }

        Assert.Null(await WinnerAsync());
        Assert.Null(await WinnerAsync((ola, first, "no"), (jan, first, "yes")));
        // Po 2 punkty: mniej „nie”, potem więcej „tak”, a na końcu miejsce na liście.
        Assert.Equal(second, await WinnerAsync((ola, first, "yes"), (jan, first, "yes"), (ewa, first, "no"), (ola, second, "maybe"), (jan, second, "maybe")));
        Assert.Equal(third, await WinnerAsync((ola, first, "maybe"), (jan, first, "maybe"), (ola, third, "yes")));
        Assert.Equal(second, await WinnerAsync((ola, third, "yes"), (jan, second, "yes")));
        // Czas kończy też usługa w tle, a po 30 dniach głosowanie znika.
        var last = await StartVoteAsync(ola, groupId, [jan], first, second);
        await UserSqlAsync("UPDATE user_data.votes SET ends_at = now() WHERE ended_at IS NULL");
        await UserSqlAsync("SELECT user_data.end_due_votes()");
        Assert.Equal(0L, await UserSqlAsync("SELECT count(*) FROM user_data.votes WHERE ended_at IS NULL"));
        await UserSqlAsync("UPDATE user_data.votes SET ended_at = now() - interval '31 days'");
        await UserSqlAsync("SELECT user_data.tidy_circles()");
        Assert.Equal(404, (await PostAsync(ola, "/api/votes/read", new { voteId = last })).Status);
    }

    [Fact]
    public async Task Blokada_usuniecie_konta_i_polaczenie_tytulow_dzialaja_w_trakcie_glosowania()
    {
        await SuggestionCatalogAsync();
        var (ola, jan, ewa, adam) = (await HumanAsync("Ola", _syncer), await HumanAsync("Jan", _syncer), await HumanAsync("Ewa", _syncer), await HumanAsync("Adam", _syncer));
        var groupId = await GroupAsync(ola, jan, ewa, adam);
        var (first, second, spare) = (await MediaAsync("kf1"), await MediaAsync("kf2"), Guid.NewGuid());
        await SqlAsync($"INSERT INTO catalog.media (media_id, type, from_tmdb, added_by) VALUES ('{spare}', 'movie', true, 'collection')");
        var voteId = await StartVoteAsync(ola, groupId, [jan, ewa, adam], first, second);
        // Tytuł z głosowania nie znika w porządkach, a po połączeniu wpisów głosy przechodzą na właściwy.
        await UserSqlAsync($"UPDATE user_data.vote_titles SET media_id = '{spare}' WHERE media_id = '{second}'");
        foreach (var person in new[] { jan, ewa, adam }) await UserSqlAsync($"INSERT INTO user_data.ballots VALUES ('{voteId}', '{person.Id}', '{spare}', 'yes')");
        await SqlAsync($"SELECT catalog.absorb('{spare}', '{second}')");
        Assert.Equal(3L, await UserSqlAsync($"SELECT count(*) FROM user_data.ballots WHERE media_id = '{second}'"));
        await CastAsync(ola, voteId, first, "yes");
        await DoneAsync(ola, voteId);
        await DoneAsync(adam, voteId);

        // Głosy usuniętego i zablokowanego konta przestają się liczyć, a głosowanie na nich nie czeka.
        await TasteAsync(jan.Browser, first, "like");
        await _database.RunAsync(DbRole.Identity, "UPDATE identity.sessions SET confirmed_at = now()");
        await OkAsync(jan.Browser.SendAsync(HttpMethod.Delete, "/api/account", null));
        Assert.Equal((3, 2), await VoteAsync(ola, voteId) is var vote ? (Int(vote, "people"), Int(vote, "done")) : default);
        foreach (var (table, column) in new[] { ("friends", "user_id"), ("friends", "friend_id"), ("group_members", "user_id"), ("ballots", "user_id"), ("vote_people", "user_id"), ("taste", "user_id"), ("friend_codes", "user_id") })
            Assert.Equal(0L, await UserSqlAsync($"SELECT count(*) FROM user_data.{table} WHERE {column} = '{jan.Id}'"));
        Assert.DoesNotContain("Jan", (await TogetherAsync(ola)).GetRawText());
        Assert.Equal(204, (await _admin.PostAsync($"/api/admin/users/{ewa.Id}/block", new { })).Status);
        vote = await VoteAsync(ola, voteId);
        Assert.NotEqual(JsonValueKind.Null, vote.GetProperty("endedAt").ValueKind);
        Assert.Equal("""{"yes":1,"maybe":0,"no":0}""", vote.GetProperty("titles")[1].GetProperty("result").GetRawText());
    }

    // ---------- powiadomienia, historia i ślady ----------

    [Fact]
    public async Task Maile_o_grupach_sa_domyslnie_wylaczone_a_w_logach_nie_ma_sladu()
    {
        await SuggestionCatalogAsync();
        var (ola, jan) = (await HumanAsync("Ola Tajna", _syncer), await HumanAsync("Jan Tajny", _syncer));
        var audit = await _database.RunAsync(DbRole.Identity, "SELECT count(*) FROM identity.audit");
        _api.Logs.Clear();
        var choice = (await ola.Browser.GetAsync("/api/account/mail")).Body;
        Assert.Contains("groups", choice.GetProperty("available").EnumerateArray().Select(topic => topic.GetString()));
        Assert.DoesNotContain("groups", choice.GetProperty("topics").EnumerateArray().Select(topic => topic.GetString()));

        await FindableAsync(jan);
        await OkAsync(PostAsync(ola, "/api/friends/invite", new { personId = jan.Id }));
        await OkAsync(PostAsync(jan, "/api/friends/answer", new { personId = ola.Id, accept = true }));
        var groupId = await GroupAsync(ola, jan);
        await ShareAsync(jan, groupId);
        await ChooseAsync(ola, groupId, [jan]);
        var voteId = await StartVoteAsync(ola, groupId, [jan], await MediaAsync("kf1"), await MediaAsync("kf2"));
        await CastAsync(jan, voteId, await MediaAsync("kf1"), "yes");
        await DoneAsync(jan, voteId);
        await DoneAsync(ola, voteId);
        await OkAsync(PostAsync(ola, "/api/friends/block", new { personId = jan.Id }));
        await OkAsync(PostAsync(jan, "/api/groups/leave", new { groupId }));

        Assert.Equal(audit, await _database.RunAsync(DbRole.Identity, "SELECT count(*) FROM identity.audit"));
        var logs = string.Join('\n', _api.Logs);
        Assert.Contains("/api/together/titles", logs);
        foreach (var secret in new[] { ola.Id.ToString(), jan.Id.ToString(), groupId.ToString(), voteId.ToString(), ola.Name, jan.Name, "Piątkowe kino" }) Assert.DoesNotContain(secret, logs, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Historie_dla_znajomych_i_grup_widza_tylko_oni()
    {
        await SuggestionCatalogAsync();
        var (ola, friend, fellow, stranger) = (await HumanAsync("Ola", _syncer), await HumanAsync("Znajomy", _syncer), await HumanAsync("Z grupy", _syncer), await HumanAsync("Obcy", _syncer));
        var media = await MediaAsync("kf1");
        await WatchAsync(ola.Browser, media);
        var groupId = await GroupAsync(friend, ola, fellow);
        async Task<(int, string)> PeopleAsync(Human viewer) => (await viewer.Browser.GetAsync($"/api/movies/{media}/mine")).Body.GetProperty("people") is var people ? (Int(people, "count"), people.GetProperty("names").GetRawText()) : default;
        // Domyślnie jak dotąd: liczba bez nazw.
        Assert.Equal("me", (await ola.Browser.GetAsync("/api/history/visibility")).Body.GetProperty("visibility").GetString());
        foreach (var viewer in new[] { friend, fellow, stranger }) Assert.Equal((1, "[]"), await PeopleAsync(viewer));
        await OkAsync(PutAsync(ola, "/api/history/visibility", new { visibility = "friends" }));
        Assert.Equal((1, "[\"Ola\"]"), await PeopleAsync(friend));
        Assert.Equal((1, "[\"Ola\"]"), await PeopleAsync(fellow));
        Assert.Equal((1, "[]"), await PeopleAsync(stranger));
        Assert.Equal((1, "[]"), await PeopleAsync(new Human(_admin, Guid.Empty, "")));
        // Blokada i wyjście z grupy działają od razu, także przy „wszyscy zalogowani”.
        await OkAsync(PostAsync(ola, "/api/friends/block", new { personId = fellow.Id }));
        Assert.Equal((1, "[]"), await PeopleAsync(fellow));
        await OkAsync(PutAsync(ola, "/api/history/visibility", new { visibility = "everyone" }));
        Assert.Equal((1, "[]"), await PeopleAsync(fellow));
        Assert.Equal((1, "[\"Ola\"]"), await PeopleAsync(stranger));
        await OkAsync(PutAsync(ola, "/api/history/visibility", new { visibility = "friends" }));
        await OkAsync(PostAsync(ola, "/api/friends/remove", new { personId = friend.Id }));
        Assert.Equal((1, "[\"Ola\"]"), await PeopleAsync(friend));
        await OkAsync(PostAsync(ola, "/api/groups/leave", new { groupId }));
        Assert.Equal((1, "[]"), await PeopleAsync(friend));
        Assert.Equal(422, (await PutAsync(ola, "/api/history/visibility", new { visibility = "groups" })).Status);
    }
}
