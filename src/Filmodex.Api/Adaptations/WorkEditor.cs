using System.Globalization;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Moderation;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Adaptations;

/// <param name="Items">Numery tytułów z kolekcji, z której wydzielamy.</param>
public sealed record WorkRequest(string? TitlePl, string? TitleEn, string? Author, string? Kind, bool Hidden = false, Guid[]? Titles = null, int? From = null, int[]? Items = null);

/// <param name="Shown">True: należy do kolekcji. False: nie należy.</param>
public sealed record WorkTitleRequest(Guid? MediaId, int? ItemId, bool Shown);
public sealed record WorkJoinRequest(int WorkId);

/// <summary>
/// Zmiany moderatora w kolekcjach „na podstawie”. Mają pierwszeństwo przed Wikidatą, bo są w osobnych kolumnach i w osobnej tabeli.
/// Każda zmiana to lista „co było i co jest” w catalog.history (pole „work”), więc cofnięcie przywraca dokładnie to i nic więcej.
/// </summary>
public static class WorkEditor
{
    private const int MaxText = 300, MaxTitles = 500;
    private static readonly string[] Kinds = ["book", "play", "comic", "film", "series"];
    private static readonly ApiError NotFound = new(404, "not_found", "Nie ma takiej pozycji.");
    private static readonly ApiError ChangedLater = new(409, "changed_later", "Ta pozycja zmieniła się później, więc nie można cofnąć tej zmiany.");

    public static void Map(IEndpointRouteBuilder app)
    {
        var works = app.MapGroup("/api/admin/works").RequireAuthorization(SessionAuthentication.ModerateCatalog);
        works.AddEndpointFilter(async (context, next) =>
        {
            try
            {
                return await next(context);
            }
            catch (ChangeRefusedException refused)
            {
                return refused.Error;
            }
        });
        works.MapGet("", FindAsync);
        works.MapGet("/{workId:int}", OneAsync);
        works.MapPost("", CreateAsync);
        works.MapPut("/{workId:int}", (int workId, WorkRequest request, ClaimsPrincipal user, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, CancellationToken cancellationToken) =>
            ChangeAsync(catalog, user.Id(), workId, null, _ =>
            {
                var changes = Described(request).ToDictionary(change => $"{workId}.{change.Name}", change => change.Value);
                changes[$"{workId}.hidden"] = request.Hidden;
                return Task.FromResult(changes);
            }, cancellationToken));
        works.MapPost("/{workId:int}/titles", (int workId, WorkTitleRequest request, ClaimsPrincipal user, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, CancellationToken cancellationToken) =>
            ChangeAsync(catalog, user.Id(), workId, request.MediaId, async transaction =>
            {
                var item = request.ItemId ?? (request.MediaId is { } media ? await ItemAsync(transaction, workId, media, cancellationToken) : throw Refused("mediaId"));
                return await ChoiceAsync(transaction, workId, item, request.Shown, cancellationToken);
            }, cancellationToken));
        works.MapPost("/{workId:int}/join", (int workId, WorkJoinRequest request, ClaimsPrincipal user, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, CancellationToken cancellationToken) =>
            ChangeAsync(catalog, user.Id(), workId, null, async transaction =>
            {
                var group = await transaction.QueryAsync("SELECT work_id FROM catalog.works WHERE (work_id = $1 AND joined_to IS NULL) OR joined_to = $1", row => row.GetInt32(0), cancellationToken, request.WorkId);
                if (request.WorkId == workId || !group.Contains(request.WorkId)) throw new ChangeRefusedException(NotFound);
                // Wszystkie wskazują od razu na to jedno, więc nigdy nie powstaje łańcuch ani pętla.
                return group.ToDictionary(id => $"{id}.joinedTo", JsonNode? (_) => workId);
            }, cancellationToken));
        works.MapPost("/{workId:int}/unjoin", (int workId, WorkJoinRequest request, ClaimsPrincipal user, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, CancellationToken cancellationToken) =>
            ChangeAsync(catalog, user.Id(), workId, null, async transaction =>
                (await transaction.QueryAsync("SELECT 1 FROM catalog.works WHERE work_id = $1 AND joined_to = $2", row => true, cancellationToken, request.WorkId, workId)).Count == 0
                    ? throw new ChangeRefusedException(NotFound) : new Dictionary<string, JsonNode?> { [$"{request.WorkId}.joinedTo"] = null }, cancellationToken));
    }

    private static ChangeRefusedException Refused(string field) => new(new ApiError(422, "invalid_data", $"Nieprawidłowa wartość pola „{field}”.", field));

    private static IEnumerable<(string Name, JsonNode? Value)> Described(WorkRequest request)
    {
        foreach (var (name, typed) in new[] { ("titlePl", request.TitlePl), ("titleEn", request.TitleEn), ("author", request.Author), ("kind", request.Kind) })
        {
            var text = string.IsNullOrWhiteSpace(typed) ? null : typed.Trim();
            if (text is { Length: > MaxText } || text?.Any(char.IsControl) == true || name == "kind" && text is not null && !Kinds.Contains(text)) throw Refused(name);
            yield return (name, text);
        }
    }

    /// <summary>Dzieła do wyboru przy łączeniu, także ukryte i takie, z których nie ma kolekcji.</summary>
    private static async Task<object> FindAsync([FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, CancellationToken cancellationToken, string? q = null, bool hidden = false) => new
    {
        works = await catalog.QueryAsync(
            """
            SELECT w.work_id, coalesce(own_title_pl, title_pl, own_title_en, title_en), coalesce(own_author, author_pl, author_en), coalesce(own_kind, kind), year, hidden, shown AND NOT repeats, (SELECT count(*)::int FROM catalog.work_members m WHERE m.work_id = w.work_id)
            FROM catalog.works w WHERE joined_to IS NULL AND coalesce(own_title_pl, title_pl, own_title_en, title_en) IS NOT NULL AND (hidden OR NOT $2)
                AND (coalesce(own_kind, kind) IS NOT NULL OR wikidata IS NULL) AND ' ' || search_name LIKE '% ' || catalog.search_text($1) || '%'
            ORDER BY shown AND NOT repeats DESC, 2, 1 LIMIT 20
            """, row => new { workId = row.GetInt32(0), title = row.GetString(1), author = row.Nullable<string>(2), kind = row.Nullable<string>(3), year = row.Nullable<int?>(4), hidden = row.GetBoolean(5), shown = row.GetBoolean(6), titles = row.GetInt32(7) },
            cancellationToken, q ?? "", hidden),
    };

    /// <summary>Wszystko o jednym dziele: co podaje źródło, co zmienił moderator i co ukrył.</summary>
    private static async Task<IResult> OneAsync(int workId, ClaimsPrincipal user, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, CancellationToken cancellationToken)
    {
        var found = await catalog.QueryAsync(
            "SELECT own_title_pl, own_title_en, own_author, own_kind, title_pl, title_en, author_pl, kind, year, hidden, wikidata, checked_at, shown AND NOT repeats FROM catalog.works WHERE work_id = $1 AND joined_to IS NULL",
            row => new
            {
                workId, titlePl = row.Nullable<string>(0), titleEn = row.Nullable<string>(1), author = row.Nullable<string>(2), kind = row.Nullable<string>(3),
                source = row.IsDBNull(10) ? null : new { titlePl = row.Nullable<string>(4), titleEn = row.Nullable<string>(5), author = row.Nullable<string>(6), kind = row.Nullable<string>(7), link = $"https://www.wikidata.org/wiki/{row.GetString(10)}", checkedAt = row.Nullable<DateTime?>(11) },
                year = row.Nullable<int?>(8), hidden = row.GetBoolean(9), shown = row.GetBoolean(12),
            }, cancellationToken, workId);
        if (found.Count == 0) return new ApiError(404, "not_found", "Nie ma takiej kolekcji.");
        var titles = await catalog.QueryAsync(
            """
            SELECT i.item_id, i.type, coalesce(catalog.shown_title(f.media_id, (SELECT catalog.titles_for($2, NULL))), i.title_pl, i.title_en), i.year, CASE WHEN NOT f.broken THEN f.media_id END, f.broken,
                m.item_id IS NOT NULL, coalesce(m.original, false), x.manual
            FROM (SELECT item_id, bool_or(manual) AS manual FROM (
                    SELECT s.item_id, false AS manual FROM catalog.work_sources s JOIN catalog.works w USING (work_id) WHERE $1 IN (w.work_id, w.joined_to)
                    UNION ALL SELECT c.item_id, c.shown FROM catalog.work_choices c JOIN catalog.works w USING (work_id) WHERE $1 IN (w.work_id, w.joined_to)) a GROUP BY item_id) x
            JOIN catalog.work_items i USING (item_id) JOIN catalog.work_media f USING (item_id) LEFT JOIN catalog.work_members m ON m.work_id = $1 AND m.item_id = i.item_id
            ORDER BY i.year DESC NULLS LAST, 3, 1
            """, row => new
            {
                itemId = row.GetInt32(0), type = row.GetString(1), title = row.Nullable<string>(2), year = row.Nullable<int?>(3), mediaId = row.Nullable<Guid?>(4),
                // Numery z Wikidaty prowadzą do dwóch różnych tytułów, więc portal go nie pokazuje.
                broken = row.GetBoolean(5), shown = row.GetBoolean(6), original = row.GetBoolean(7), manual = row.GetBoolean(8),
            }, cancellationToken, workId, user.Id());
        var joined = await catalog.QueryAsync("SELECT work_id, coalesce(own_title_pl, title_pl, own_title_en, title_en), coalesce(own_author, author_pl, author_en) FROM catalog.works WHERE joined_to = $1 ORDER BY 2, 1",
            row => new { workId = row.GetInt32(0), title = row.Nullable<string>(1), author = row.Nullable<string>(2) }, cancellationToken, workId);
        return Results.Ok(new { work = found[0], titles, joined });
    }

    /// <summary>Nowa kolekcja: z tytułów katalogu albo wydzielona z innej. Cofnięcie ją ukrywa, a wydzielone tytuły wracają.</summary>
    private static async Task<IResult> CreateAsync(WorkRequest request, ClaimsPrincipal user, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, CancellationToken cancellationToken)
    {
        var described = Described(request).ToArray();
        if (described[0].Value is null && described[1].Value is null) throw Refused("titlePl");
        if (request.Titles?.Length > MaxTitles || request.Items?.Length > MaxTitles || request.Items is { Length: > 0 } && request.From is null) throw Refused("titles");
        await using var connection = await catalog.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await LockAsync(transaction, cancellationToken);
        var workId = (await transaction.QueryAsync("INSERT INTO catalog.works (own_title_pl, own_title_en, own_author, own_kind, hidden, next_check_at) VALUES ($1, $2, $3, $4, true, NULL) RETURNING work_id",
            row => row.GetInt32(0), cancellationToken, [.. described.Select(change => (object?)(string?)change.Value)])).Single();
        Dictionary<string, JsonNode?> changes = new() { [$"{workId}.hidden"] = false };
        foreach (var media in (request.Titles ?? []).Distinct()) changes[$"{workId}.item.{await ItemAsync(transaction, workId, media, cancellationToken)}"] = true;
        foreach (var item in (request.Items ?? []).Distinct())
        {
            foreach (var (key, value) in await ChoiceAsync(transaction, request.From!.Value, item, false, cancellationToken)) changes[key] = value;
            changes[$"{workId}.item.{item}"] = true;
        }

        await SaveAsync(transaction, user.Id(), workId, null, changes, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Results.Ok(new { workId });
    }

    private static Task LockAsync(NpgsqlTransaction transaction, CancellationToken cancellationToken) => transaction.ExecuteAsync("SELECT pg_advisory_xact_lock(7311592045)", cancellationToken);

    private static async Task<IResult> ChangeAsync(NpgsqlDataSource catalog, Guid userId, int workId, Guid? mediaId, Func<NpgsqlTransaction, Task<Dictionary<string, JsonNode?>>> plan, CancellationToken cancellationToken)
    {
        await using var connection = await catalog.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await LockAsync(transaction, cancellationToken);
        if ((await transaction.QueryAsync("SELECT 1 FROM catalog.works WHERE work_id = $1 AND joined_to IS NULL", row => true, cancellationToken, workId)).Count == 0) throw new ChangeRefusedException(NotFound);
        await SaveAsync(transaction, userId, workId, mediaId, await plan(transaction), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return Results.NoContent();
    }

    /// <summary>Pozycja dla tytułu z katalogu. Gdy kolekcja już go zna, np. ukryty, to ta sama.</summary>
    private static async Task<int> ItemAsync(NpgsqlTransaction transaction, int workId, Guid mediaId, CancellationToken cancellationToken)
    {
        var known = await transaction.QueryAsync(
            """
            SELECT f.item_id FROM catalog.work_media f WHERE f.media_id = $2 AND NOT f.broken AND f.item_id IN (
                SELECT s.item_id FROM catalog.work_sources s JOIN catalog.works w USING (work_id) WHERE $1 IN (w.work_id, w.joined_to)
                UNION SELECT c.item_id FROM catalog.work_choices c JOIN catalog.works w USING (work_id) WHERE $1 IN (w.work_id, w.joined_to)) ORDER BY 1 LIMIT 1
            """, row => row.GetInt32(0), cancellationToken, workId, mediaId);
        if (known.Count > 0) return known[0];
        // Numery zapisujemy od razu, bo po scaleniu dwóch wpisów katalogu tylko one doprowadzą do tego, który został.
        var added = await transaction.QueryAsync(
            """
            INSERT INTO catalog.work_items AS i (media_id, type, title_pl, title_en, year, tmdb_id, imdb_id)
            SELECT m.media_id, m.type, (SELECT title FROM catalog.media_titles t WHERE t.media_id = m.media_id ORDER BY language = 'pl' DESC, language LIMIT 1),
                (SELECT title FROM catalog.media_titles t WHERE t.media_id = m.media_id ORDER BY language = 'en' DESC, language LIMIT 1), m.year,
                (SELECT value::integer FROM catalog.external_ids e WHERE e.media_id = m.media_id AND e.provider = 'tmdb' AND e.value ~ '^[1-9][0-9]{0,8}$'),
                (SELECT value FROM catalog.external_ids e WHERE e.media_id = m.media_id AND e.provider = 'imdb' AND e.value ~ '^tt[0-9]{7,10}$')
            FROM catalog.media m WHERE m.media_id = $1 AND m.hidden_at IS NULL
            ON CONFLICT (media_id) DO UPDATE SET title_pl = excluded.title_pl, title_en = excluded.title_en, year = excluded.year, tmdb_id = excluded.tmdb_id, imdb_id = excluded.imdb_id RETURNING item_id
            """, row => row.GetInt32(0), cancellationToken, mediaId);
        return added.Count > 0 ? added[0] : throw new ChangeRefusedException(NotFound);
    }

    /// <summary>
    /// Co trzeba zapisać, żeby tytuł należał albo nie należał do kolekcji. W połączonej to samo źródło może podawać go kilka razy, więc ukrycie obejmuje każde z nich.
    /// </summary>
    private static async Task<Dictionary<string, JsonNode?>> ChoiceAsync(NpgsqlTransaction transaction, int workId, int itemId, bool shown, CancellationToken cancellationToken)
    {
        var places = await transaction.QueryAsync(
            """
            SELECT w.work_id, EXISTS (SELECT FROM catalog.work_sources s WHERE s.work_id = w.work_id AND s.item_id = $2), (SELECT shown FROM catalog.work_choices c WHERE c.work_id = w.work_id AND c.item_id = $2)
            FROM catalog.works w WHERE $1 IN (w.work_id, w.joined_to)
            """, row => (Id: row.GetInt32(0), Source: row.GetBoolean(1), Choice: row.Nullable<bool?>(2)), cancellationToken, workId, itemId);
        if ((await transaction.QueryAsync("SELECT 1 FROM catalog.work_items WHERE item_id = $1", row => true, cancellationToken, itemId)).Count == 0 || !shown && places.TrueForAll(place => !place.Source && place.Choice is null))
            throw new ChangeRefusedException(NotFound);
        Dictionary<string, JsonNode?> changes = [];
        foreach (var place in places.Where(place => place.Source || place.Choice is not null)) changes[$"{place.Id}.item.{itemId}"] = shown || !place.Source ? null : false;
        if (shown && !places.Exists(place => place.Source)) changes[$"{workId}.item.{itemId}"] = true;
        return changes;
    }

    private static string Column(string name) => name switch { "titlePl" => "own_title_pl", "titleEn" => "own_title_en", "author" => "own_author", "kind" => "own_kind", "hidden" => "hidden", "joinedTo" => "joined_to", _ => throw new InvalidOperationException(name) };

    private static async Task<JsonNode?> ReadAsync(NpgsqlTransaction transaction, string key, CancellationToken cancellationToken)
    {
        var parts = key.Split('.');
        var work = int.Parse(parts[0], CultureInfo.InvariantCulture);
        var rows = parts[1] == "item"
            ? await transaction.QueryAsync("SELECT to_jsonb(shown)::text FROM catalog.work_choices WHERE work_id = $1 AND item_id = $2", row => row.GetString(0), cancellationToken, work, int.Parse(parts[2], CultureInfo.InvariantCulture))
            : await transaction.QueryAsync($"SELECT coalesce(to_jsonb({Column(parts[1])}), 'null')::text FROM catalog.works WHERE work_id = $1", row => row.GetString(0), cancellationToken, work);
        return rows.Count == 0 ? parts[1] == "item" ? null : throw new ChangeRefusedException(ChangedLater) : JsonNode.Parse(rows[0]);
    }

    private static async Task WriteAsync(NpgsqlTransaction transaction, string key, JsonNode? value, CancellationToken cancellationToken)
    {
        var parts = key.Split('.');
        var work = int.Parse(parts[0], CultureInfo.InvariantCulture);
        if (parts[1] != "item")
        {
            object? typed = parts[1] switch { "hidden" => (bool)value!, "joinedTo" => (int?)value, _ => (string?)value };
            await transaction.ExecuteAsync($"UPDATE catalog.works SET {Column(parts[1])} = {(parts[1] == "joinedTo" ? "$2::integer" : parts[1] == "hidden" ? "$2" : "$2::text")} WHERE work_id = $1", cancellationToken, work, typed);
            return;
        }

        var item = int.Parse(parts[2], CultureInfo.InvariantCulture);
        if (value is null) await transaction.ExecuteAsync("DELETE FROM catalog.work_choices WHERE work_id = $1 AND item_id = $2", cancellationToken, work, item);
        else if (await transaction.ExecuteAsync(
            """
            INSERT INTO catalog.work_choices (work_id, item_id, shown) SELECT $1, item_id, $3 FROM catalog.work_items WHERE item_id = $2
            ON CONFLICT (work_id, item_id) DO UPDATE SET shown = excluded.shown
            """, cancellationToken, work, item, (bool)value) == 0) throw new ChangeRefusedException(ChangedLater);
    }

    private static async Task SaveAsync(NpgsqlTransaction transaction, Guid userId, int workId, Guid? mediaId, Dictionary<string, JsonNode?> changes, CancellationToken cancellationToken)
    {
        JsonObject old = [], now = [];
        foreach (var (key, value) in changes)
        {
            var before = await ReadAsync(transaction, key, cancellationToken);
            if (JsonNode.DeepEquals(before, value)) continue;
            (old[key], now[key]) = (before, value?.DeepClone());
            await WriteAsync(transaction, key, value, cancellationToken);
        }

        if (now.Count == 0) return;
        await BuildAsync(transaction, now, cancellationToken);
        // Nazwy tylko do pokazania w historii, więc nie są częścią porównania przy cofaniu.
        var item = now.Select(change => change.Key.Split('.')).Where(parts => parts[1] == "item").Select(parts => int.Parse(parts[2], CultureInfo.InvariantCulture)).Distinct().ToArray();
        var names = (await transaction.QueryAsync(
            """
            SELECT coalesce(own_title_pl, title_pl, own_title_en, title_en), ARRAY(SELECT coalesce(title_pl, title_en, imdb_id, '') FROM catalog.work_items WHERE item_id = ANY ($2) ORDER BY 1 LIMIT 10) FROM catalog.works WHERE work_id = $1
            """, row => (Work: row.Nullable<string>(0), Titles: row.GetFieldValue<string[]>(1)), cancellationToken, workId, item)).Single();
        JsonObject State(JsonObject set) => new() { ["work"] = workId, ["name"] = names.Work, ["titles"] = new JsonArray([.. names.Titles.Select(title => (JsonNode)title)]), ["set"] = set };
        await transaction.ExecuteAsync(
            "INSERT INTO catalog.history (batch_id, user_id, media_id, action, field, old, new) VALUES ($1, $2, $3::uuid, 'edit', 'work', $4::jsonb, $5::jsonb)",
            cancellationToken, Guid.CreateVersion7(), userId, mediaId, State(old).ToJsonString(), State(now).ToJsonString());
    }

    private static Task BuildAsync(NpgsqlTransaction transaction, JsonObject changes, CancellationToken cancellationToken)
    {
        // Po rozłączeniu przeliczyć trzeba też dzieło, z którego coś wyszło, a wśród kluczy go nie ma.
        var works = changes.Select(change => int.Parse(change.Key.Split('.')[0], CultureInfo.InvariantCulture)).Distinct().ToArray();
        return transaction.ExecuteAsync("SELECT catalog.build_works($1::integer[] || ARRAY(SELECT DISTINCT work_id FROM catalog.work_members WHERE item_id IN (SELECT item_id FROM catalog.work_sources WHERE work_id = ANY ($1) UNION SELECT item_id FROM catalog.work_choices WHERE work_id = ANY ($1))))",
            cancellationToken, works);
    }

    /// <summary>Cofa jedną zmianę, o ile nic z tego, co zmieniła, nie zmieniło się później.</summary>
    public static async Task UndoAsync(NpgsqlDataSource catalog, Guid userId, Guid historyId, CancellationToken cancellationToken)
    {
        await using var connection = await catalog.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await LockAsync(transaction, cancellationToken);
        var (old, now, mediaId, undone) = (await transaction.QueryAsync("SELECT old::text, new::text, media_id, undone_at IS NOT NULL FROM catalog.history WHERE history_id = $1",
            row => (JsonNode.Parse(row.GetString(0))!, JsonNode.Parse(row.GetString(1))!, row.Nullable<Guid?>(2), row.GetBoolean(3)), cancellationToken, historyId)).Single();
        if (undone) throw new ChangeRefusedException(ChangedLater);
        foreach (var (key, value) in now["set"]!.AsObject())
        {
            if (!JsonNode.DeepEquals(await ReadAsync(transaction, key, cancellationToken), value)) throw new ChangeRefusedException(ChangedLater);
            // Dzieło, do którego wracamy, mogło zostać w międzyczasie połączone z innym.
            if (key.EndsWith(".joinedTo", StringComparison.Ordinal) && (int?)old["set"]![key] is { } target
                && (await transaction.QueryAsync("SELECT 1 FROM catalog.works WHERE work_id = $1 AND joined_to IS NULL AND NOT EXISTS (SELECT FROM catalog.works WHERE joined_to = $2)", row => true, cancellationToken,
                    target, int.Parse(key.Split('.')[0], CultureInfo.InvariantCulture))).Count == 0 && !now["set"]!.AsObject().ContainsKey($"{target}.joinedTo")) throw new ChangeRefusedException(ChangedLater);
        }

        await SaveAsync(transaction, userId, (int)old["work"]!, mediaId, old["set"]!.AsObject().ToDictionary(change => change.Key, change => change.Value?.DeepClone()), cancellationToken);
        await transaction.ExecuteAsync("UPDATE catalog.history SET undone_at = now() WHERE history_id = $1", cancellationToken, historyId);
        await transaction.CommitAsync(cancellationToken);
    }
}
