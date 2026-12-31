using System.Text.Json;
using Filmodex.Api.Movies;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Obsada, strony osób, kolekcje i zwiastuny na atrapie TMDB.</summary>
public sealed partial class VodTests
{
    private static string Person(int id, string name, string? character = null, string? job = null, string? photo = null, int order = 0) => JsonSerializer.Serialize(new
    {
        id, name, character, job, profile_path = photo, order, known_for_department = job is null ? "Acting" : "Directing",
    });

    /// <summary>Odpowiedź o tytule: obsada, ekipa i to, co jeszcze trzeba.</summary>
    private static string Credits(int id, string[] cast, string[] crew, string rest = "", string part = "credits") =>
        $$$"""{"id":{{{id}}},"{{{part}}}":{"cast":[{{{string.Join(',', cast)}}}],"crew":[{{{string.Join(',', crew)}}}]},"watch/providers":{"results":{}}{{{rest}}}}""";

    private static string InCollection(int id, string name) => $$""","belongs_to_collection":{"id":{{id}},"name":"{{name}}"}""";
    private async Task DrainDetailsAsync()
    {
        while (await _details.ProcessNextAsync(Cancel))
        {
        }

        foreach (var images in new[] { _photos, _faces, _posters, _missingPosters })
        {
            while (await images.ProcessNextAsync(Cancel) != Filmodex.Worker.Vod.ImageResult.Nothing)
            {
            }
        }
    }

    private Task<Reply> OpenAsync(string address, string lang = "pl") => _admin.GetAsync($"{address}{(address.Contains('?') ? '&' : '?')}lang={lang}");
    private async Task<string[]> PeopleAsync(string copy) => [.. (await TitleAsync(copy)).GetProperty("people").EnumerateArray().Select(person =>
        $"{person.GetProperty("role").GetString()} {person.GetProperty("personId")} {person.GetProperty("name").GetString()} [{person.GetProperty("character")}]")];

    /// <summary>„Tytuł: role” w kolejności ze strony.</summary>
    private static string[] TitlesOf(JsonElement person) => [.. person.GetProperty("titles").EnumerateArray().Select(title =>
        title.GetProperty("movie").GetProperty("title").GetString() + ": " + string.Join(", ", title.GetProperty("roles").EnumerateArray().Select(role => $"{role.GetProperty("role").GetString()} {role.GetProperty("character")}".Trim()).Order()))];

    private object People(string copy, string title, string? tmdb, params (string Name, string Role, string? Character)[] people) => _syncer.Movie(copy, title, tmdb: tmdb,
        extended: new { people = people.Select(person => new { name = person.Name, role = person.Role, character = person.Character }) });

    [Fact]
    public async Task Strona_osoby_ma_wlasny_numer_a_o_opis_pyta_dopiero_po_otwarciu()
    {
        await _admin.SendAsync(HttpMethod.Put, "/api/admin/import-settings", new { fields = new[] { "people" } });
        _answers["/3/movie/1"] = (200, Credits(1, [Person(11, "Jan Kowalski", "Neo", photo: "/twarz.jpg", order: 1), Person(12, "Jan Kowalski", "Agent", order: 0), Person(16, "Iza Głos", "Dialogue Coach", order: 2)], [Person(11, "Jan Kowalski", job: "Director"), Person(13, "Ktoś", job: "Makeup Artist"), Person(21, "Pisarz", job: "Producer"), Person(21, "Pisarz", job: "Screenplay"), Person(22, "Operator", job: "Director of Photography"), Person(11, "Jan Kowalski", job: "Editor")]));
        _answers["/3/movie/2"] = (200, Credits(2, [Person(11, "Jan Kowalski", "Stary Neo")], []));
        _answers["/3/tv/1"] = (200, """
            {"id":1,"watch/providers":{"results":{}},"aggregate_credits":{"cast":[{"id":12,"name":"Jan Kowalski","roles":[{"character":"Brat"},{"character":"Bliźniak"}],"order":0}],
             "crew":[{"id":14,"name":"Rzadki","jobs":[{"job":"Director"}],"total_episode_count":1},{"id":15,"name":"Częsty","jobs":[{"job":"Writer"},{"job":"Director"}],"total_episode_count":9}]}}
            """);
        _answers["/3/movie/99"] = (404, "{}");
        _answers["/3/person/11"] = (200, """
            {"id":11,"name":"Jan Kowalski","known_for_department":"Acting","birthday":"1960-02-03","deathday":null,"place_of_birth":"Łódź","profile_path":"/twarz.jpg","biography":"English story",
             "translations":{"translations":[{"iso_639_1":"de","data":{"biography":"Deutsch"}},{"iso_639_1":"pl","data":{"biography":"Polski opis\n\nDrugi akapit"}}]}}
            """);
        _images["twarz.jpg"] = (200, Image(400, 600));
        await ImportSeenAsync(_syncer.Movie("a", "Pierwszy", tmdb: "1", year: 1999), _syncer.Movie("b", "Drugi", tmdb: "2", year: 2005), Series("s", tmdb: "1"),
            People("j", "Tylko z Jellyfina", "99", ("Jan Kowalski", "actor", "Gość"), ("Anna Szminka", "actor", "Makeup Artist"), ("Ewa", "director", null)));
        await EnableAsync();
        await DrainAsync();
        await DrainDetailsAsync();

        // Obsada przychodzi z tytułem jednym zapytaniem. O żadną osobę ani zdjęcie nikt jeszcze nie pytał.
        Assert.Equal(4, _requests.Count);
        Assert.Empty(_imageRequests);
        // TMDB też wpisuje ekipę do obsady.
        Assert.Equal(["director 11 Jan Kowalski []", "crew 21 Pisarz [Screenplay / Producer]", "crew 22 Operator [Director of Photography]", "crew 11 Jan Kowalski [Editor]", "actor 12 Jan Kowalski [Agent]", "actor 11 Jan Kowalski [Neo]", "crew 16 Iza Głos [Dialogue Coach]"], await PeopleAsync("a"));
        Assert.Equal(["Pierwszy: crew Dialogue Coach"], TitlesOf((await OpenAsync("/api/people/16")).Body));
        await _database.RunAsync(DbRole.Catalog, "DELETE FROM catalog.person_details");
        Assert.Equal(["director 15 Częsty []", "director 14 Rzadki []", "crew 15 Częsty [Writer]", "actor 12 Jan Kowalski [Brat / Bliźniak]"], await PeopleAsync("s"));
        Assert.Equal(["actor  Jan Kowalski [Gość]", "crew  Anna Szminka [Makeup Artist]", "director  Ewa []"], (await PeopleAsync("j")).Order());

        // Strona jest od razu, a opis i zdjęcie dochodzą później. Drugie otwarcie o nic nie pyta.
        _requests.Clear();
        var person = (await OpenAsync("/api/people/11")).Body;
        Assert.Equal((true, false, JsonValueKind.Null), (person.GetProperty("waiting").GetBoolean(), person.GetProperty("ready").GetBoolean(), person.GetProperty("photoUrl").ValueKind));
        Assert.Equal(["Drugi: actor Stary Neo", "Pierwszy: actor Neo, crew Editor, director"], TitlesOf(person));
        Assert.Equal(1, Int(person, "sameName"));
        await OpenAsync("/api/people/11");
        await DrainDetailsAsync();
        person = (await OpenAsync("/api/people/11")).Body;
        Assert.Equal((false, true, "1960-02-03", "Łódź"), (person.GetProperty("waiting").GetBoolean(), person.GetProperty("ready").GetBoolean(), person.GetProperty("birthday").GetString(), person.GetProperty("birthplace").GetString()));
        Assert.Equal(("Polski opis\n\nDrugi akapit", "pl"), (person.GetProperty("biography").GetProperty("text").GetString(), person.GetProperty("biography").GetProperty("language").GetString()));
        Assert.Equal("English story", (await OpenAsync("/api/people/11", "en")).Body.GetProperty("biography").GetProperty("text").GetString());
        await DrainDetailsAsync();
        Assert.Equal($"GET /3/person/11?append_to_response=translations&api_key={Key}", Assert.Single(_requests));
        Assert.Equal("/t/p/h632/twarz.jpg", Assert.Single(_imageRequests));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_api.Address, person.GetProperty("photoUrl").GetString()));
        Assert.Equal(401, (int)(await _api.Http.SendAsync(request, Cancel)).StatusCode);

        // Druga osoba o tym samym nazwisku ma własną stronę, a strona według nazwiska mówi o obu.
        Assert.Equal(["Serial s: actor Brat / Bliźniak", "Pierwszy: actor Agent"], TitlesOf((await OpenAsync("/api/people/12")).Body).OrderDescending());
        var named = (await OpenAsync("/api/people?name=jan%20KOWALSKI")).Body;
        Assert.Equal(["Tylko z Jellyfina: actor Gość"], TitlesOf(named));
        Assert.Equal([11, 12], named.GetProperty("people").EnumerateArray().Select(found => Int(found, "personId")));
        Assert.Equal(["Tylko z Jellyfina: crew Makeup Artist"], TitlesOf((await OpenAsync("/api/people?name=Anna%20Szminka")).Body));
        foreach (var address in new[] { "/api/people/999", "/api/people?name=Nikt", "/api/people?name=", "/api/people?name=Jan" }) Assert.Equal(404, (await OpenAsync(address)).Status);

        // Wyszukiwarka prowadzi do osoby: po numerze, gdy go zna, a inaczej po nazwisku.
        var reasons = (await _admin.GetAsync("/api/movies?type=all&lang=pl&q=kowalski")).Body.GetProperty("movies").EnumerateArray().ToDictionary(movie => movie.GetProperty("title").GetString()!, movie => movie.GetProperty("reason").GetProperty("person"));
        Assert.Equal("""{"personId":null,"name":"Jan Kowalski","faceUrl":null,"figure":null}""", Assert.Single(reasons, reason => reason.Key == "Tylko z Jellyfina").Value.GetRawText());
        // W pierwszym filmie są dwie takie osoby, więc tam numeru też nie ma.
        Assert.Equal(["""{"personId":11,"name":"Jan Kowalski","faceUrl":null,"figure":null}""", """{"personId":null,"name":"Jan Kowalski","faceUrl":null,"figure":null}"""], new[] { "Drugi", "Pierwszy" }.Select(title => reasons[title].GetRawText()));
        Assert.Equal(4, reasons.Count);
        // Postać znana tylko z TMDB też prowadzi do osoby.
        var hero = Assert.Single((await _admin.GetAsync("/api/movies?type=all&lang=pl&q=stary%20neo")).Body.GetProperty("movies").EnumerateArray()).GetProperty("reason");
        Assert.Equal(("character", "Stary Neo (Jan Kowalski)", 11), (hero.GetProperty("kind").GetString(), hero.GetProperty("text").GetString(), Int(hero.GetProperty("person"), "personId")));
        Assert.Equal("""[{"personId":11,"name":"Jan Kowalski","faceUrl":null,"figure":null},{"personId":12,"name":"Jan Kowalski","faceUrl":null,"figure":null}]""", (await _admin.GetAsync("/api/movies/suggest?q=kowalski")).Body.GetProperty("people").GetRawText());

        // Po wyłączeniu TMDB i, z limitem, po 6 miesiącach danych nie widać, choć jeszcze są w bazie.
        await SaveAsync(enabled: false);
        Assert.Equal(1, Int((await _admin.GetAsync("/api/movies?type=all&lang=pl&q=kowalski")).Body, "total"));
        Assert.Equal(404, (await OpenAsync("/api/people/11")).Status);
        Assert.Equal(404, (await _admin.GetAsync("/api/people/11/photo")).Status);
        Assert.Empty(await PeopleAsync("a"));
        await SaveAsync();
        await LimitAsync();
        await SqlAsync("UPDATE catalog.person_details SET checked_at = now() - interval '181 days', photo_at = photo_at - interval '181 days'");
        await SqlAsync("UPDATE catalog.person_biographies SET fetched_at = now() - interval '25 hours'");
        person = (await OpenAsync("/api/people/11")).Body;
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null, true), (person.GetProperty("biography").ValueKind, person.GetProperty("photoUrl").ValueKind, person.GetProperty("waiting").GetBoolean()));
        await AgeAsync("checked_at = now() - interval '181 days'");
        Assert.Equal(404, (await OpenAsync("/api/people/11")).Status);
    }

    [Fact]
    public async Task Nikt_nie_zasypie_tmdb_a_blad_nie_psuje_strony()
    {
        const int people = 70;
        _answers["/3/movie/1"] = (200, Credits(1, [.. Enumerable.Range(1, people).Select(id => Person(id, $"Osoba {id}", order: id))], []));
        await ImportSeenAsync(_syncer.Movie("a", "Film", tmdb: "1"));
        await EnableAsync();
        await DrainAsync();
        _requests.Clear();
        for (var id = 1; id <= people; id++) Assert.Equal(200, (await OpenAsync($"/api/people/{id}")).Status);
        Assert.Equal(60L, await SqlAsync("SELECT count(*) FROM catalog.person_details WHERE wanted_at IS NOT NULL"));

        // Wstrzymanie przez administratora dotyczy też osób. Strona działa, ale niczego nie obiecuje.
        await _admin.SendAsync(HttpMethod.Put, "/api/admin/tmdb", new { paused = true, batchLimit = 100 });
        await DrainDetailsAsync();
        Assert.Empty(_requests);
        Assert.False((await OpenAsync($"/api/people/{people}")).Body.GetProperty("waiting").GetBoolean());
        await _admin.SendAsync(HttpMethod.Put, "/api/admin/tmdb", new { paused = false, batchLimit = 100 });

        // Błąd serwera: próba później. Nieznana osoba: koniec pytań, tytuły zostają.
        await SqlAsync("DELETE FROM catalog.person_details WHERE person_id > 2");
        _answers["/3/person/1"] = (500, "");
        Assert.False(await _details.ProcessNextAsync(Cancel));
        await SqlAsync("UPDATE catalog.vod_settings SET paused_until = NULL");
        Assert.True(await _details.ProcessNextAsync(Cancel));
        Assert.Equal("1 true, 0 false", await SqlAsync("SELECT string_agg(attempts || ' ' || (wanted_at IS NOT NULL)::text, ', ' ORDER BY person_id) FROM catalog.person_details"));
        var gone = (await OpenAsync("/api/people/2")).Body;
        Assert.Equal((true, false, 1), (gone.GetProperty("ready").GetBoolean(), gone.GetProperty("waiting").GetBoolean(), gone.GetProperty("titles").GetArrayLength()));
        Assert.Equal(2, _requests.Count);
    }

    [Fact]
    public async Task Biografia_zyje_dobe_a_zdjecie_i_daty_zostaja()
    {
        static string Answer(string story, string born = "1960-02-03") => $$$"""
            {"id":11,"name":"Jan","known_for_department":"Acting","birthday":"{{{born}}}","place_of_birth":"Łódź","profile_path":"/twarz.jpg","biography":"{{{story}}}","translations":{"translations":[]}}
            """;
        static string State(JsonElement person) => $"{(person.GetProperty("biography") is { ValueKind: JsonValueKind.Object } story ? story.GetProperty("text").GetString() : "brak")}, "
            + $"opis {person.GetProperty("biographyReady")}, czeka {person.GetProperty("waiting")}, {person.GetProperty("birthday")}, zdjęcie {person.GetProperty("photoUrl").ValueKind == JsonValueKind.String}";
        async Task<string> SeeAsync() => State((await OpenAsync("/api/people/11", "en")).Body);
        Task ExpireAsync() => SqlAsync("UPDATE catalog.person_biographies SET fetched_at = now() - interval '24 hours 1 second'");

        _answers["/3/movie/1"] = (200, Credits(1, [Person(11, "Jan", photo: "/twarz.jpg")], []));
        _answers["/3/person/11"] = (200, Answer("First"));
        _images["twarz.jpg"] = (200, Image(400, 600));
        await ImportSeenAsync(_syncer.Movie("a", "Film", tmdb: "1"));
        await EnableAsync();
        await DrainAsync();
        await OpenAsync("/api/people/11");
        await DrainDetailsAsync();
        _requests.Clear();
        _imageRequests.Clear();

        // Prawie dobę później nadal jest ta sama i nikt o nic nie pyta.
        await SqlAsync("UPDATE catalog.person_biographies SET fetched_at = now() - interval '23 hours 50 minutes'");
        Assert.Equal("First, opis True, czeka False, 1960-02-03, zdjęcie True", await SeeAsync());
        await DrainDetailsAsync();
        Assert.Empty(_requests);

        // Po dobie API jej nie pokazuje, choć jeszcze jest w bazie. Reszta strony jest od razu.
        await ExpireAsync();
        _answers["/3/person/11"] = (200, Answer("Second", "1999-09-09"));
        Assert.Equal("brak, opis False, czeka True, 1960-02-03, zdjęcie True", await SeeAsync());
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM catalog.person_biographies"));
        await DrainDetailsAsync();
        Assert.Equal("Second, opis True, czeka False, 1960-02-03, zdjęcie True", await SeeAsync());
        Assert.Single(_requests);
        Assert.Empty(_imageRequests);

        // Po miesiącu odświeżają się daty, a zdjęcie tylko wtedy, gdy go nie ma.
        await SqlAsync("UPDATE catalog.person_details SET photo = NULL, photo_at = NULL");
        await SqlAsync("UPDATE catalog.person_details SET checked_at = now() - interval '31 days'");
        await ExpireAsync();
        await SeeAsync();
        await DrainDetailsAsync();
        Assert.Equal("Second, opis True, czeka False, 1999-09-09, zdjęcie True", await SeeAsync());
        Assert.Single(_imageRequests);

        // O tym, że TMDB nie ma biografii, też pamiętamy przez dobę.
        _answers["/3/person/11"] = (200, Answer(""));
        await ExpireAsync();
        await SeeAsync();
        await DrainDetailsAsync();
        _requests.Clear();
        Assert.Equal("brak, opis True, czeka False, 1999-09-09, zdjęcie True", await SeeAsync());
        await DrainDetailsAsync();
        Assert.Empty(_requests);
        await ExpireAsync();
        Assert.Equal("brak, opis False, czeka True, 1999-09-09, zdjęcie True", await SeeAsync());

        // Wstrzymane pytania: strona działa i niczego nie obiecuje, także gdy ktoś zamówił opis wcześniej.
        await _admin.SendAsync(HttpMethod.Put, "/api/admin/tmdb", new { paused = true, batchLimit = 100 });
        Assert.Equal("brak, opis False, czeka False, 1999-09-09, zdjęcie True", await SeeAsync());
        await DrainDetailsAsync();
        Assert.Empty(_requests);
        await _admin.SendAsync(HttpMethod.Put, "/api/admin/tmdb", new { paused = false, batchLimit = 100 });

        // TMDB nie odpowiada: trzy próby i koniec. Samo odświeżanie strony nie zamawia zaraz następnych.
        _answers["/3/person/11"] = (500, "");
        for (var attempt = 0; attempt < 5; attempt++)
        {
            await SqlAsync("UPDATE catalog.vod_settings SET paused_until = NULL");
            await SqlAsync("UPDATE catalog.person_details SET next_try_at = now() WHERE wanted_at IS NOT NULL");
            await _details.ProcessNextAsync(Cancel);
        }

        Assert.Equal(3, _requests.Count);
        Assert.Equal("brak, opis False, czeka False, 1999-09-09, zdjęcie True", await SeeAsync());
        Assert.Equal(0L, await SqlAsync("SELECT count(*) FROM catalog.person_details WHERE wanted_at IS NOT NULL"));
    }

    [Fact]
    public async Task Sprzatanie_kasuje_stare_biografie_takze_przy_wylaczonym_tmdb()
    {
        await SaveAsync(enabled: false);
        await SqlAsync("INSERT INTO catalog.persons (person_id, name) VALUES (1, 'Stara'), (2, 'Świeża')");
        // Tytuły trzymają obie osoby w bazie.
        await ImportSeenAsync(_syncer.Movie("a", "Film", tmdb: "1"));
        await SqlAsync($"INSERT INTO catalog.vod_checks (media_id, lookup, country, next_check_at) VALUES ('{await MediaAsync("a")}', 'tmdb:1', 'PL', now()) ON CONFLICT DO NOTHING");
        await SqlAsync("INSERT INTO catalog.title_credits (media_id, person_id, role, position) SELECT media_id, person_id, 'actor', person_id FROM catalog.vod_checks, catalog.persons");
        await SqlAsync("INSERT INTO catalog.person_biographies (person_id, fetched_at, text_pl) VALUES (1, now() - interval '25 hours', 'Stara'), (2, now() - interval '23 hours', 'Świeża')");

        // Sprzątanie rusza razem z API.
        using var api = new TestApi(_database);
        for (var wait = 0; wait < 100 && (long)(await SqlAsync("SELECT count(*) FROM catalog.person_biographies"))! > 1; wait++) await Task.Delay(100, Cancel);
        Assert.Equal("Świeża", await SqlAsync("SELECT string_agg(text_pl, ',') FROM catalog.person_biographies"));
    }

    [Fact]
    public async Task Migracja_usuwa_biografie_starsze_niz_doba()
    {
        // Baza sprzed migracji 0032.
        await _database.RunAsync(DbRole.Migrator, """
            DROP VIEW catalog.people;
            DROP TABLE catalog.person_biographies;
            ALTER TABLE catalog.person_details ADD COLUMN biography_pl text, ADD COLUMN biography_en text;
            CREATE VIEW catalog.people AS SELECT person_id, biography_pl, biography_en FROM catalog.person_details;
            DELETE FROM migrations.applied WHERE scriptname LIKE '%0032_%';
            INSERT INTO catalog.persons (person_id, name) VALUES (1, 'Stara'), (2, 'Świeża'), (3, 'Nieznana');
            INSERT INTO catalog.person_details (person_id, checked_at, birthday, biography_pl, biography_en) VALUES
                (1, now() - interval '25 hours', '1960-02-03', 'Stara', 'Old'), (2, now() - interval '1 hour', NULL, NULL, 'Fresh'), (3, NULL, NULL, NULL, NULL);
            """);
        Assert.Equal(1, await _database.MigrateAsync());
        Assert.Equal("2 - Fresh", await SqlAsync("SELECT string_agg(concat_ws(' ', person_id, coalesce(text_pl, '-'), text_en), ',') FROM catalog.person_biographies WHERE fetched_at < now() - interval '59 minutes'"));
        Assert.Equal(1L, await SqlAsync("SELECT count(*) FROM catalog.person_biographies"));
        Assert.Equal("3, 1960-02-03", await SqlAsync("SELECT count(*) || ', ' || min(birthday) FROM catalog.person_details"));
    }

    [Fact]
    public async Task Kolekcja_liczy_tylko_moje_serwery_i_nie_wytyka_zapowiedzi()
    {
        static string Parts(string name, string[] titles) => $$"""
            {"id":7,"name":"{{name}}","parts":[
              {"id":4,"title":"{{titles[3]}}","release_date":"{{Day(400)}}"},{"id":5,"title":"{{titles[4]}}","release_date":""},{"id":3,"title":"{{titles[2]}}","release_date":"2005-01-01"},
              {"id":1,"title":"{{titles[0]}}","release_date":"2001-01-01"},{"id":2,"title":"{{titles[1]}}","release_date":"2003-01-01"},{"id":9,"media_type":"tv","name":"Serial"}]}
            """;
        _answers["/3/movie/1"] = (200, Credits(1, [], [], InCollection(7, "Seria Collection")));
        _answers["/3/find/tt0000022"] = (200, """{"movie_results":[{"id":2}],"tv_results":[]}""");
        _answers["/3/movie/2"] = (200, Credits(2, [], [], InCollection(7, "Seria Collection")));
        _answers["/3/movie/6"] = (200, Credits(6, [], [], InCollection(8, "Inna Collection")));
        _answers["/3/collection/7?pl-PL"] = (200, Parts("Seria - Kolekcja", ["Raz", "Dwa", "Trzy", "Cztery", "Pięć"]));
        _answers["/3/collection/7?en-US"] = (200, Parts("Series Collection", ["One", "Two", "Three", "Four", "Five"]));
        // Drugi film pasuje do części po numerze z TMDB, choć sam ma tylko ID z IMDb.
        await ImportSeenAsync(_syncer.Movie("a", "Mój pierwszy", tmdb: "1", year: 2001), _syncer.Movie("b", "Mój drugi", imdb: "tt0000022", year: 2003), _syncer.Movie("c", "Samotny", tmdb: "6"));
        await EnableAsync();
        await DrainAsync();
        await SqlAsync("UPDATE catalog.film_collections SET next_check_at = now() + interval '5 days'");

        // Zanim przyjdzie lista części, widać to, co jest w katalogu. Otwarcie przyspiesza pytanie.
        Assert.Equal("""{"collectionId":7,"name":"Seria"}""", (await TitleAsync("a")).GetProperty("collection").GetRawText());
        _requests.Clear();
        await DrainDetailsAsync();
        Assert.Empty(_requests);
        var early = (await OpenAsync("/api/collections/7")).Body;
        Assert.Equal((false, true, 2), (early.GetProperty("ready").GetBoolean(), early.GetProperty("waiting").GetBoolean(), early.GetProperty("parts").GetArrayLength()));
        Assert.Equal(0, Int((await OpenAsync("/api/collections?filter=incomplete")).Body, "total"));
        await DrainDetailsAsync();
        Assert.Equal([$"GET /3/collection/7?language=en-US&api_key={Key}", $"GET /3/collection/7?language=pl-PL&api_key={Key}"], _requests.Order());
        // Część, na którą portal ma już odpowiedź TMDB, jest w katalogu.
        _answers["/3/movie/3"] = (200, Full(3, "Trzy", "Three", "2005-01-01", collection: 7));
        await DrainAsync();

        static string[] Rows(JsonElement collection) => [.. collection.GetProperty("parts").EnumerateArray().Select(part => $"{part.GetProperty("title").GetString()} {part.GetProperty("state").GetString()}{(part.GetProperty("watched").GetBoolean() ? " ✓" : "")}")];
        static string Numbers(JsonElement collection) => $"{Int(collection, "owned")}/{Int(collection, "total")}/{Int(collection, "watched")}";
        Assert.Equal(204, (await _admin.SendAsync(HttpMethod.Put, "/api/history", new { mediaId = await MediaAsync("a"), watched = true })).Status);
        var collection = (await OpenAsync("/api/collections/7")).Body;
        Assert.Equal(["Mój pierwszy here ✓", "Mój drugi here", "Trzy catalog", "Cztery announced", "Pięć announced"], Rows(collection));
        Assert.Equal(("Seria", "2/3/1"), (collection.GetProperty("name").GetString(), Numbers(collection)));
        Assert.Equal("Three catalog", Rows((await OpenAsync("/api/collections/7", "en")).Body)[2]);

        async Task<string> ListAsync(string filter = "", Browser? browser = null) => string.Join("; ", (await (browser ?? _admin).GetAsync($"/api/collections?lang=pl&filter={filter}")).Body.GetProperty("collections").EnumerateArray().Select(row => $"{row.GetProperty("name").GetString()} {Numbers(row)}"));
        // „Inna” ma jeden film, więc nie ma jej na liście.
        Assert.Equal(("Seria 2/3/1", "Seria 2/3/1", "Seria 2/3/1"), (await ListAsync(), await ListAsync("incomplete"), await ListAsync("started")));
        Assert.Equal(400, (await OpenAsync("/api/collections?filter=zly")).Status);
        Assert.Equal(404, (await OpenAsync("/api/collections/99")).Status);

        // Osoba bez tego serwera nie odróżni filmu z cudzego serwera od części, której nikt nie ma. Cudzej historii też nie widzi.
        await _database.RunAsync(DbRole.Identity, "INSERT INTO identity.users (user_id, email, email_normalized, password_hash) SELECT gen_random_uuid(), 'obcy@example.test', 'obcy@example.test', password_hash FROM identity.users LIMIT 1");
        var stranger = _api.NewBrowser();
        await stranger.LoginAsync("obcy@example.test", TestApi.AdminPassword);
        var seen = (await stranger.GetAsync("/api/collections/7?lang=pl")).Body;
        Assert.Equal(["Mój pierwszy catalog", "Mój drugi catalog", "Trzy catalog", "Cztery announced", "Pięć announced"], Rows(seen));
        Assert.DoesNotContain("instance", seen.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Seria 0/3/0", await ListAsync(browser: stranger));

        // Z kolekcji „Inna” portal zna tylko ten film, więc nic do niej nie prowadzi.
        Assert.Equal(JsonValueKind.Null, (await TitleAsync("c")).GetProperty("collection").ValueKind);
        var lonely = (await _admin.GetAsync("/api/movies?lang=pl&q=inna")).Body.GetProperty("movies")[0].GetProperty("reason");
        Assert.Equal(("collection", JsonValueKind.Null), (lonely.GetProperty("kind").GetString(), lonely.GetProperty("collectionId").ValueKind));

        // Wyszukiwanie po nazwie kolekcji prowadzi na jej stronę. Wyłączenie TMDB chowa kolekcje.
        var found = (await _admin.GetAsync("/api/movies?lang=pl&q=seria")).Body.GetProperty("movies")[0].GetProperty("reason");
        Assert.Equal(("collection", 7), (found.GetProperty("kind").GetString(), Int(found, "collectionId")));
        await SaveAsync(enabled: false);
        Assert.Equal((404, ""), ((await OpenAsync("/api/collections/7")).Status, await ListAsync()));
        Assert.Equal(JsonValueKind.Null, (await TitleAsync("a")).GetProperty("collection").ValueKind);
    }

    [Fact]
    public async Task Zwiastun_ma_kolejnosc_jezykow_i_adres_tylko_znanego_serwisu()
    {
        static string Video(string language, bool official, string key, string site = "YouTube", string type = "Trailer") => JsonSerializer.Serialize(new { iso_639_1 = language, official, key, site, type });
        static string Videos(params string[] videos) => $$$""","videos":{"results":[{{{string.Join(',', videos)}}}]}""";
        _answers["/3/movie/1"] = (200, Credits(1, [], [], Videos(Video("en", true, "angielski"), Video("pl", false, "polski_fan"), Video("pl", true, "polski_of"), Video("pl", true, "zajawka1", type: "Teaser"))));
        _answers["/3/movie/2"] = (200, Credits(2, [], [], Videos(Video("en", false, "zwykly_en"), Video("en", true, "angielski"), Video("pl", false, "polski_fan"))));
        _answers["/3/movie/3"] = (200, Credits(3, [], [], Videos(Video("en", true, "76979871", "Vimeo"), Video("de", true, "niemiecki"))));
        _answers["/3/movie/4"] = (200, Credits(4, [], [], Videos(Video("en", true, "javascript:1"), Video("en", true, "abc", "Vimeo"), Video("en", true, "dobry_klucz", "Obcy serwis"))));
        await ImportAsync([.. Enumerable.Range(1, 4).Select(id => _syncer.Movie($"{id}", $"Film {id}", tmdb: $"{id}"))]);
        await EnableAsync();
        await DrainAsync();
        async Task<string> TrailerAsync(string copy, string lang) => (await OpenAsync($"/api/movies/{await MediaAsync(copy)}", lang)).Body.GetProperty("trailer") is { ValueKind: JsonValueKind.Object } trailer
            ? $"{trailer.GetProperty("language").GetString()} {trailer.GetProperty("url").GetString()}" : "brak";
        // Oficjalny polski jest pierwszy w obu językach strony.
        Assert.Equal(("pl https://www.youtube.com/watch?v=polski_of", "pl https://www.youtube.com/watch?v=polski_of"), (await TrailerAsync("1", "pl"), await TrailerAsync("1", "en")));
        Assert.Equal(("pl https://www.youtube.com/watch?v=polski_fan", "en https://www.youtube.com/watch?v=angielski"), (await TrailerAsync("2", "pl"), await TrailerAsync("2", "en")));
        Assert.Equal(("en https://vimeo.com/76979871", "brak"), (await TrailerAsync("3", "pl"), await TrailerAsync("4", "pl")));
        await Assert.ThrowsAnyAsync<Npgsql.PostgresException>(() => SqlAsync("UPDATE catalog.trailers SET key = 'x\"onclick' WHERE service = 'youtube'"));
        await SaveAsync(enabled: false);
        Assert.Equal("brak", await TrailerAsync("1", "pl"));
    }

    [Fact]
    public async Task Zwykle_odswiezenie_uzupelnia_obsade_i_nie_pyta_czesciej()
    {
        await ImportAsync([.. Enumerable.Range(1, 30).Select(id => _syncer.Movie($"{id}", $"Film {id}", tmdb: $"{id}"))]);
        for (var id = 1; id <= 30; id++) _answers[$"/3/movie/{id}"] = (200, Credits(id, [], [], InCollection(id % 5 + 1, "K")));
        await EnableAsync();
        await DrainAsync();
        Assert.Equal((30, 5L), (_requests.Count, await SqlAsync("SELECT count(*) FROM catalog.film_collections")));
        for (var id = 1; id <= 30; id++) _answers[$"/3/movie/{id}"] = (200, Credits(id, [Person(id % 7 + 1, $"Osoba {id % 7}", "Rola")], [], InCollection(id % 5 + 1, "K")));
        _requests.Clear();
        await SqlAsync("UPDATE catalog.vod_checks SET next_check_at = now() - interval '1 minute'");
        await DrainAsync();
        await DrainDetailsAsync();
        // Tytuły: tyle samo zapytań co dotąd. Kolekcje: 404 kończy się na pierwszym zapytaniu i nie wraca.
        Assert.Equal(35, _requests.Count);
        await DrainDetailsAsync();
        Assert.Equal((35, 30L, 7L), (_requests.Count, await SqlAsync("SELECT count(*) FROM catalog.title_credits"), await SqlAsync("SELECT count(*) FROM catalog.persons")));
    }

    [Theory]
    [InlineData("Makeup Artist", true)]
    [InlineData("Script Supervisor", true)]
    [InlineData("Key Hair Stylist", true)]
    [InlineData("First Assistant Director", true)]
    [InlineData("Executive Producer", true)]
    [InlineData("Original Music Composer", true)]
    [InlineData("Stunt Coordinator", true)]
    [InlineData("Dialogue Coach", true)]
    [InlineData("Third Assistant Director", true)]
    [InlineData("Makeup Artist (uncredited)", true)]
    [InlineData("Makeup Artist / Hair Stylist", true)]
    [InlineData("Makeup Artist / Neo", false)]
    [InlineData("Trinity (voice)", false)]
    [InlineData("Neo", false)]
    [InlineData("Driver", false)]
    [InlineData("Producer", false)]
    [InlineData("The Director", false)]
    [InlineData("Con Artist", false)]
    [InlineData("Self", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Prace_ekipy_nie_sa_rolami(string? character, bool isCrew) => Assert.Equal(isCrew, CrewJobs.Is(character));

    [Theory]
    [InlineData("Alien Collection", "Alien")]
    [InlineData("Obcy - Kolekcja", "Obcy")]
    [InlineData("Toy Story (kolekcja)", "Toy Story")]
    [InlineData("Kolekcja", "Kolekcja")]
    [InlineData("The Collection Agency", "The Collection Agency")]
    public void Nazwa_kolekcji_nie_powtarza_slowa_kolekcja(string name, string expected) => Assert.Equal(expected, Collections.ShortName(name));
}
