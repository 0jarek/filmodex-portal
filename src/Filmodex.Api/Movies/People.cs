using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Personal;
using Filmodex.Data;
using Microsoft.Net.Http.Headers;
using Npgsql;

namespace Filmodex.Api.Movies;

/// <param name="PersonId">Numer w TMDB. Null, gdy znamy tylko nazwisko i strona może łączyć różne osoby.</param>
/// <param name="FaceUrl">Małe zdjęcie, jeśli portal już je ma.</param>
/// <param name="Figure">Rysunek zamiast zdjęcia: female, male albo null, gdy TMDB nie podaje płci.</param>
public sealed record PersonLink(int? PersonId, string Name, string? FaceUrl = null, string? Figure = null);

public sealed record FacesRequest(int[]? PersonIds);

/// <summary>
/// Strony osób. Obsada przychodzi razem z tytułem, a o opis i zdjęcie worker pyta dopiero po otwarciu strony.
/// Opis znika po dobie i następne otwarcie zamawia go od nowa.
/// Osoba bez numeru z TMDB ma stronę według nazwiska.
/// </summary>
public sealed class People(
    [FromKeyedServices(DbRole.Search)] NpgsqlDataSource database, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog,
    MovieSearch search, TileMarks marks, RateLimiter limiter)
{
    /// <summary>Tyle nowych osób i kolekcji na godzinę może zamówić jedna osoba. Tytuły widać zawsze, brakuje wtedy tylko opisu.</summary>
    private const int NewPerHour = 60;
    private const int MaxNameLength = 100;

    /// <summary>Zdjęcia przy nazwiskach mają własny licznik, żeby kilka otwartych tytułów nie zabrało limitu stronom osób. Liczy się prośba, a nie osoba.</summary>
    private const int FaceRequestsPerHour = 120;
    public const int MaxFaces = 100;

    public static string? FaceUrl(int personId, DateTime? at) => at is { } time ? $"/api/people/{personId}/face?v={new DateTimeOffset(time).ToUnixTimeSeconds()}" : null;

    public static string? FigureOf(short? gender) => gender switch { 1 => "female", 2 => "male", _ => null };

    private sealed record Credit(Guid MediaId, string Role, string? Character);

    /// <summary>Reżyserzy, ekipa i obsada tytułu. Z TMDB mają numery. Ekipę wpisaną między aktorów rozpoznajemy przy odczycie, więc także w danych zapisanych wcześniej.</summary>
    public static async Task<object[]> OfTitleAsync(Guid mediaId, JsonElement fromServers, NpgsqlDataSource database, CancellationToken cancellationToken)
    {
        var known = await database.QueryAsync("SELECT person_id, name, role, character, gender, face_at, may_ask FROM catalog.credits WHERE media_id = $1 ORDER BY role DESC, position",
            row => (object)new { personId = (int?)row.GetInt32(0), name = row.GetString(1), role = RoleOf(row.GetString(2), row.Nullable<string>(3)), character = row.Nullable<string>(3),
                figure = FigureOf(row.Nullable<short?>(4)), faceUrl = FaceUrl(row.GetInt32(0), row.Nullable<DateTime?>(5)), mayAsk = row.GetBoolean(6) }, cancellationToken, mediaId);
        if (known.Count > 0) return [.. known];
        if (fromServers.ValueKind != JsonValueKind.Array) return [];
        static string? Text(JsonElement person, string name) => person.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        return [.. fromServers.EnumerateArray().Where(person => person.ValueKind == JsonValueKind.Object && Text(person, "name") is not null)
            .Select(person => new { personId = (int?)null, name = Text(person, "name")!, role = RoleOf(Text(person, "role"), Text(person, "character")), character = Text(person, "character"), figure = (string?)null, faceUrl = (string?)null, mayAsk = false })];
    }

    private static string RoleOf(string? role, string? character) => role is "director" or "crew" ? role : CrewJobs.Is(character) ? "crew" : "actor";

    /// <summary>Dokąd prowadzi nazwisko przy tytule. Bez numeru, gdy go nie znamy albo w tym tytule są dwie takie osoby.</summary>
    public static async Task<Dictionary<(Guid, string), PersonLink>> LinksAsync(NpgsqlDataSource database, (Guid MediaId, string Name)[] wanted, CancellationToken cancellationToken)
    {
        if (wanted.Length == 0) return [];
        var found = await database.QueryAsync(
            """
            SELECT w.media_id, w.name, CASE WHEN count(DISTINCT c.person_id) = 1 THEN min(c.person_id) END, min(c.face_at), min(c.gender) FROM unnest($1::uuid[], $2::text[]) w(media_id, name)
            LEFT JOIN catalog.credits c ON c.media_id = w.media_id AND lower(c.name) = lower(w.name) GROUP BY 1, 2
            """, row => (Key: (row.GetGuid(0), row.GetString(1)), Link: row.Nullable<int?>(2) is { } id
                ? new PersonLink(id, row.GetString(1), FaceUrl(id, row.Nullable<DateTime?>(3)), FigureOf(row.Nullable<short?>(4))) : new PersonLink(null, row.GetString(1))),
            cancellationToken, wanted.Select(item => item.MediaId).ToArray(), wanted.Select(item => item.Name).ToArray());
        return found.ToDictionary(item => item.Key, item => item.Link);
    }

    public async Task<object?> ByIdAsync(Guid viewer, int personId, string? lang, CancellationToken cancellationToken)
    {
        var people = await database.QueryAsync(
            "SELECT name, department, birthday, deathday, birthplace, biography_pl, biography_en, photo_at, checked_at, waiting, biography_at IS NOT NULL, gender, photo_is_wrong FROM catalog.people WHERE person_id = $1",
            row => new
            {
                Name = row.GetString(0), Department = row.Nullable<string>(1), Birthday = row.Nullable<DateOnly?>(2), Deathday = row.Nullable<DateOnly?>(3), Birthplace = row.Nullable<string>(4),
                Polish = row.Nullable<string>(5), English = row.Nullable<string>(6), PhotoAt = row.Nullable<DateTime?>(7), CheckedAt = row.Nullable<DateTime?>(8), Waiting = row.GetBoolean(9), BiographyReady = row.GetBoolean(10),
                Figure = FigureOf(row.Nullable<short?>(11)), PhotoIsWrong = row.GetBoolean(12),
            }, cancellationToken, personId);
        if (people.Count == 0) return null;

        var person = people[0];
        var credits = await database.QueryAsync("SELECT media_id, role, character FROM catalog.credits WHERE person_id = $1",
            row => new Credit(row.GetGuid(0), RoleOf(row.GetString(1), row.Nullable<string>(2)), row.Nullable<string>(2)), cancellationToken, personId);
        var titles = await TilesAsync(viewer, credits, lang, cancellationToken);
        // Bez tytułów w katalogu nie ma strony, więc nie da się pytać o dowolne osoby z TMDB.
        if (titles.Length == 0) return null;

        // Daty i zdjęcie worker odświeża przy okazji, więc o nic innego nie trzeba pytać.
        var asked = !person.BiographyReady && await AskAsync(viewer, personId, cancellationToken);
        var (story, language) = lang == "en" ? (person.English ?? person.Polish, person.English is null ? "pl" : "en") : (person.Polish ?? person.English, person.Polish is null ? "en" : "pl");
        return new
        {
            personId = (int?)personId,
            name = person.Name,
            department = person.Department,
            birthday = person.Birthday,
            deathday = person.Deathday,
            birthplace = person.Birthplace,
            biography = story is null ? null : new { text = story, language },
            photoUrl = person.PhotoAt is { } at ? $"/api/people/{personId}/photo?v={new DateTimeOffset(at).ToUnixTimeSeconds()}" : null,
            figure = person.Figure,
            // Moderator oznaczył zdjęcie jako błędne, a TMDB nie ma jeszcze innego.
            photoIsWrong = person.PhotoIsWrong,
            // Worker ma jeszcze coś dosłać. Strona sama o to dopyta.
            waiting = asked || person.Waiting,
            ready = person.CheckedAt is not null,
            // False, gdy opis wygasł albo jeszcze nie przyszedł. True bez opisu: TMDB go nie ma.
            biographyReady = person.BiographyReady,
            titles,
            // Tytuły bez danych z TMDB, w których jest ktoś o tym nazwisku. Nie wiemy, czy to ta sama osoba.
            sameName = (await NamedAsync(person.Name, lang, true, cancellationToken)).Select(credit => credit.MediaId).Except(credits.Select(credit => credit.MediaId)).Count(),
            people = Array.Empty<object>(),
        };
    }

    /// <summary>Osoba znana tylko z nazwiska. Null, gdy nie ma jej w żadnym tytule.</summary>
    public async Task<object?> ByNameAsync(Guid viewer, string name, string? lang, CancellationToken cancellationToken)
    {
        var titles = await TilesAsync(viewer, await NamedAsync(name, lang, false, cancellationToken), lang, cancellationToken);
        var people = await database.QueryAsync(
            """
            SELECT p.person_id, p.name, p.department, p.gender, (SELECT face_at FROM catalog.faces f WHERE f.person_id = p.person_id) FROM catalog.people p WHERE p.search_name = catalog.search_text($1) AND (p.search_name <> '' OR p.name = $1)
                AND EXISTS (SELECT FROM catalog.credits c JOIN catalog.media m USING (media_id) WHERE c.person_id = p.person_id AND m.hidden_at IS NULL)
            ORDER BY p.person_id LIMIT 20
            """, row => (object)new { personId = row.GetInt32(0), name = row.GetString(1), department = row.Nullable<string>(2), figure = FigureOf(row.Nullable<short?>(3)), faceUrl = FaceUrl(row.GetInt32(0), row.Nullable<DateTime?>(4)) }, cancellationToken, name);
        if (titles.Length == 0 && people.Count == 0) return null;
        return new { personId = (int?)null, name, waiting = false, ready = true, biographyReady = true, titles, sameName = 0, people };
    }

    /// <summary>W których tytułach serwery podają takie nazwisko.</summary>
    /// <param name="onlyUnknown">Tylko tytuły, dla których nie ma obsady z TMDB.</param>
    private async Task<List<Credit>> NamedAsync(string name, string? lang, bool onlyUnknown, CancellationToken cancellationToken)
    {
        var simple = (await database.QueryAsync("SELECT catalog.search_text($1)", row => row.GetString(0), cancellationToken, name)).Single();
        // Nazwisko spoza alfabetu łacińskiego może nie mieć prostej postaci. Wtedy musi zgadzać się dokładnie.
        // OFFSET 0 każe sprawdzać tylko pasujące tytuły. Bez tego baza potrafi przeczytać obsadę całego katalogu.
        var found = await database.QueryAsync(
            $"""
            SELECT DISTINCT ON (d.media_id, p->>'role') d.media_id, p->>'role', p->>'character'
            FROM catalog.media_details d JOIN catalog.media m USING (media_id)
            CROSS JOIN LATERAL jsonb_array_elements(CASE WHEN jsonb_typeof(d.people) = 'array' THEN d.people ELSE '[]' END) p
            WHERE m.hidden_at IS NULL AND {(simple == "" ? "p->>'name' = $1" : "d.search_people LIKE $1 AND catalog.search_text(p->>'name') = $3")}
                {(onlyUnknown ? "AND NOT EXISTS (SELECT FROM catalog.credits c WHERE c.media_id = d.media_id OFFSET 0)" : "")}
            ORDER BY d.media_id, p->>'role', d.language = $2 DESC
            """, row => new Credit(row.GetGuid(0), RoleOf(row.Nullable<string>(1), row.Nullable<string>(2)), row.Nullable<string>(2)), cancellationToken,
            simple == "" ? [name, lang ?? ""] : [$"% {simple}%", lang ?? "", simple]);
        return found;
    }

    /// <summary>Tytuły osoby: najpierw z moich serwerów, potem od najnowszych.</summary>
    private async Task<object[]> TilesAsync(Guid viewer, List<Credit> credits, string? lang, CancellationToken cancellationToken)
    {
        if (credits.Count == 0) return [];
        Guid[] ids = [.. credits.Select(credit => credit.MediaId).Distinct()];
        var movies = (await search.FindAsync(viewer, new MovieFilter(lang), ids, cancellationToken, ids.Length)).Movies.Where(movie => !movie.IsHidden).ToList();
        var mine = await marks.ReadAsync(viewer, movies.Select(movie => movie.MediaId), [], cancellationToken);
        var roles = credits.ToLookup(credit => credit.MediaId);
        return [.. movies.OrderByDescending(movie => movie.ServerCount > 0).ThenByDescending(movie => movie.Year ?? 0)
            .Select(movie => new { movie = MovieEndpoints.Tile(movie, mine), roles = roles[movie.MediaId].Select(credit => new { role = credit.Role, character = credit.Character }) })];
    }

    /// <summary>Zamawia u workera opis i zdjęcie. False, gdy na razie nie można.</summary>
    private async Task<bool> AskAsync(Guid viewer, int personId, CancellationToken cancellationToken)
    {
        // Najpierw sprawdzamy, czy jest o co pytać, żeby odświeżanie strony nie zużywało limitu.
        const string due = "(SELECT enabled AND NOT paused FROM catalog.vod_settings) AND NOT EXISTS (SELECT FROM catalog.person_details WHERE person_id = $1 AND (wanted_at IS NOT NULL OR next_try_at > now()))";
        if (!(await catalog.QueryAsync($"SELECT {due}", row => row.GetBoolean(0), cancellationToken, personId)).Single()) return false;
        if (!await MayAskAsync(limiter, viewer, cancellationToken)) return false;
        await catalog.ExecuteAsync(
            """
            INSERT INTO catalog.person_details AS d (person_id, wanted_at) SELECT person_id, now() FROM catalog.persons WHERE person_id = $1
            ON CONFLICT (person_id) DO UPDATE SET wanted_at = now(), attempts = 0 WHERE d.wanted_at IS NULL
            """, cancellationToken, personId);
        return true;
    }

    /// <summary>
    /// Małe zdjęcia osób, które widać na otwartej stronie tytułu. Brakujące zamawia u workera, bez pytania API TMDB, bo nazwę pliku portal już zna.
    /// Zamówić można tylko osobę z tytułu w katalogu.
    /// </summary>
    public async Task<object> FacesAsync(Guid viewer, int[] ids, CancellationToken cancellationToken)
    {
        var missing = await database.QueryAsync("SELECT DISTINCT person_id FROM catalog.credits JOIN catalog.media m USING (media_id) WHERE person_id = ANY ($1) AND may_ask AND m.hidden_at IS NULL",
            row => row.GetInt32(0), cancellationToken, ids);
        if (missing.Count > 0)
        {
            // Najpierw sprawdzamy, czy jest co zamówić, żeby odświeżanie strony nie zużywało limitu.
            const string wanted = """
                FROM catalog.persons p LEFT JOIN catalog.person_faces f USING (person_id) WHERE p.person_id = ANY ($1) AND p.profile_path IS NOT NULL AND (SELECT enabled AND NOT paused FROM catalog.vod_settings)
                    -- Nowy plik, zastępujący błędny, albo pierwszy raz. Po trzech nieudanych próbach czekamy dobę.
                    AND (f.person_id IS NULL OR f.face_path <> p.profile_path OR f.face_next_at IS NULL AND f.face IS NULL AND f.asked_at <= now() - interval '1 day')
                """;
            if ((await catalog.QueryAsync($"SELECT EXISTS (SELECT {wanted})", row => row.GetBoolean(0), cancellationToken, [missing.ToArray()])).Single()
                && await limiter.HitAsync($"tmdb-faces:{viewer}", FaceRequestsPerHour, TimeSpan.FromHours(1), cancellationToken) is null)
                await catalog.ExecuteAsync(
                    $"""
                    INSERT INTO catalog.person_faces AS n (person_id, face_path) SELECT p.person_id, p.profile_path {wanted} ORDER BY p.person_id
                    ON CONFLICT (person_id) DO UPDATE SET face = NULL, face_at = NULL, face_path = excluded.face_path, face_next_at = now(), face_tries = 0, asked_at = now()
                    """, cancellationToken, [missing.ToArray()]);
        }

        var faces = await database.QueryAsync("SELECT person_id, face_at, waiting FROM catalog.faces WHERE person_id = ANY ($1)",
            row => (Id: row.GetInt32(0), At: row.Nullable<DateTime?>(1), Waiting: row.GetBoolean(2)), cancellationToken, ids);
        return new
        {
            faces = faces.Where(face => face.At is not null).Select(face => new { personId = face.Id, faceUrl = FaceUrl(face.Id, face.At) }),
            // Worker ma jeszcze coś dosłać. Strona sama o to dopyta.
            waiting = faces.Any(face => face.At is null && face.Waiting),
        };
    }

    /// <summary>Obecne zdjęcie nie przedstawia tej osoby: znika od razu, a worker pyta TMDB o aktualne. False, gdy nie ma czego oznaczyć.</summary>
    public async Task<bool> MarkWrongAsync(int personId, CancellationToken cancellationToken)
    {
        await using var connection = await catalog.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var marked = await transaction.ExecuteAsync(
            """
            INSERT INTO catalog.wrong_photos (person_id, path)
            SELECT person_id, photo_path FROM catalog.person_details WHERE person_id = $1 AND photo IS NOT NULL
            UNION SELECT person_id, face_path FROM catalog.person_faces WHERE person_id = $1 AND face IS NOT NULL ON CONFLICT DO NOTHING
            """, cancellationToken, personId);
        if (marked == 0) return false;
        await transaction.ExecuteAsync(
            """
            INSERT INTO catalog.person_details AS d (person_id, wanted_at) VALUES ($1, now()) ON CONFLICT (person_id) DO UPDATE SET wanted_at = now(), attempts = 0, next_try_at = now()
            """, cancellationToken, personId);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>Zdjęcie wraca bez pobierania, bo jego plik nadal jest w bazie. False, gdy nie było oznaczenia.</summary>
    public async Task<bool> UndoWrongAsync(int personId, CancellationToken cancellationToken) =>
        await catalog.ExecuteAsync("DELETE FROM catalog.wrong_photos WHERE person_id = $1", cancellationToken, personId) > 0;

    public async Task<string?> NameAsync(int personId, CancellationToken cancellationToken) =>
        (await catalog.QueryAsync("SELECT name FROM catalog.persons WHERE person_id = $1", row => row.GetString(0), cancellationToken, personId)).FirstOrDefault();

    /// <summary>Wspólny licznik dla osób i kolekcji, żeby nikt nie zasypał TMDB pytaniami.</summary>
    public static async Task<bool> MayAskAsync(RateLimiter limiter, Guid viewer, CancellationToken cancellationToken) =>
        await limiter.HitAsync($"tmdb-details:{viewer}", NewPerHour, TimeSpan.FromHours(1), cancellationToken) is null;

    /// <summary>Usuwa opisy starsze niż doba.</summary>
    public static Task<int> CleanUpAsync(NpgsqlDataSource catalog, CancellationToken cancellationToken) =>
        catalog.ExecuteAsync("DELETE FROM catalog.person_biographies WHERE fetched_at <= now() - interval '1 day'", cancellationToken);

    public static bool IsName(string? name) => !string.IsNullOrWhiteSpace(name) && name.Length <= MaxNameLength && !name.Any(char.IsControl);
}

public static class PeopleEndpoints
{
    public static void MapPeople(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/people/{personId:int}", async Task<IResult> (int personId, ClaimsPrincipal user, People people, CancellationToken cancellationToken, string? lang = null) =>
            await people.ByIdAsync(user.Id(), personId, lang, cancellationToken) is { } person ? Results.Ok(person) : NotFound);
        app.MapGet("/api/people", async Task<IResult> (ClaimsPrincipal user, People people, CancellationToken cancellationToken, string? name = null, string? lang = null) =>
            People.IsName(name) && await people.ByNameAsync(user.Id(), name!.Trim(), lang, cancellationToken) is { } person ? Results.Ok(person) : NotFound);
        foreach (var (path, view) in new[] { ("photo", "catalog.person_photos"), ("face", "catalog.faces") })
            app.MapGet("/api/people/{personId:int}/" + path, async Task<IResult> (HttpContext context, int personId, [FromKeyedServices(DbRole.Search)] NpgsqlDataSource database) =>
            {
                var photos = await database.QueryAsync($"SELECT data FROM {view} WHERE person_id = $1 AND data IS NOT NULL", row => row.GetFieldValue<byte[]>(0), context.RequestAborted, personId);
                if (photos.Count == 0) return new ApiError(404, "not_found", "Nie ma takiego zdjęcia.");
                // Tak jak przy okładkach: przeglądarka za każdym razem pyta portal, czy jej kopia jest aktualna.
                context.Response.Headers.CacheControl = "private, no-cache";
                return Results.Bytes(photos[0], "image/webp", entityTag: new EntityTagHeaderValue($"\"{Convert.ToHexStringLower(SHA256.HashData(photos[0]))}\""));
            }).WithMetadata(new LoadAttribute(Load.Cover));
        app.MapPost("/api/people/faces", async Task<IResult> (FacesRequest request, ClaimsPrincipal user, People people, CancellationToken cancellationToken) =>
            request.PersonIds is { Length: >= 1 and <= People.MaxFaces } ids ? Results.Ok(await people.FacesAsync(user.Id(), ids, cancellationToken))
                : new ApiError(422, "invalid_data", $"Podaj od 1 do {People.MaxFaces} osób.", "personIds"));
        var wrong = app.MapGroup("/api/admin/people/{personId:int}/wrong-photo").RequireAuthorization(SessionAuthentication.ModerateCatalog);
        wrong.MapPut("", async Task<IResult> (int personId, ClaimsPrincipal user, People people, AuditLog audit, CancellationToken cancellationToken) =>
        {
            if (!await people.MarkWrongAsync(personId, cancellationToken)) return new ApiError(404, "not_found", "Nie ma takiego zdjęcia.");
            await audit.WriteAsync(user.Id(), "photo_marked_wrong", cancellationToken, details: new { personId, name = await people.NameAsync(personId, cancellationToken) });
            return Results.NoContent();
        });
        wrong.MapDelete("", async Task<IResult> (int personId, ClaimsPrincipal user, People people, AuditLog audit, CancellationToken cancellationToken) =>
        {
            if (!await people.UndoWrongAsync(personId, cancellationToken)) return new ApiError(404, "not_found", "Nie ma takiego oznaczenia.");
            await audit.WriteAsync(user.Id(), "photo_mark_undone", cancellationToken, details: new { personId, name = await people.NameAsync(personId, cancellationToken) });
            return Results.NoContent();
        });
    }

    private static ApiError NotFound => new(404, "not_found", "Nie ma takiej osoby.");
}
