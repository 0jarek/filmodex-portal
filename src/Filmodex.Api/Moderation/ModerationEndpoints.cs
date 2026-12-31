using System.Data.Common;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Filmodex.Api.Accounts;
using Filmodex.Api.Covers;
using Filmodex.Api.Http;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Moderation;

public sealed record DecisionRequest(
    Guid InstanceId, string? Key, string? Action, Guid? MediaId, Dictionary<string, string?>? Ids, string? Title, string? Language, int? Year);

public sealed record CreateMovieRequest(
    string? Title, string? Language, string? OriginalTitle, int? Year, bool Announcement, Dictionary<string, string?>? Ids, string? Type = null);

public sealed record FieldChange(string? Field, string? Language, JsonNode? Value, bool UseImport);

public sealed record EditMovieRequest(FieldChange[]? Changes);

/// <summary>Kolejka moderacji, decyzje i historia. Tytuły pozycji mogą być nazwami plików, więc wymagają prawa moderowania.</summary>
public static partial class ModerationEndpoints
{
    private const int PageSize = 50;

    private static RouteGroupBuilder Group(IEndpointRouteBuilder app, string path)
    {
        var group = app.MapGroup(path).RequireAuthorization(SessionAuthentication.ModerateCatalog);
        group.AddEndpointFilter(async (context, next) =>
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
        return group;
    }

    public static void MapModeration(this IEndpointRouteBuilder app)
    {
        var moderation = Group(app, "/api/admin/moderation");
        moderation.MapGet("", QueueAsync);
        moderation.MapPost("/decisions", DecideAsync);
        var history = Group(app, "/api/admin/history");
        history.MapGet("", HistoryAsync);
        history.MapPost("/{historyId:guid}/undo", async (Guid historyId, ClaimsPrincipal user, ModerationService service, CancellationToken cancellationToken) =>
        {
            await service.UndoAsync(UserId(user), historyId, cancellationToken);
            return Results.NoContent();
        });
    }

    public static void MapCatalogEditing(this IEndpointRouteBuilder app)
    {
        var movies = Group(app, "/api/admin/movies");
        movies.MapGet("", SearchAsync);
        movies.MapGet("/{mediaId:guid}", GetAsync);
        movies.MapPost("", CreateAsync);
        movies.MapPost("/{mediaId:guid}/changes", EditAsync);
        movies.MapPut("/{mediaId:guid}/cover", UploadCoverAsync);
    }

    /// <summary>Pozycje jednego serwera do odczytu, także dla jego administratora. Decyzje podejmuje tylko moderator.</summary>
    public static void MapPendingItems(this IEndpointRouteBuilder app) =>
        app.MapGroup("/api/admin/instances/{instanceId:guid}/pending").RequireOwnInstance().MapGet("", async (
            Guid instanceId, [FromKeyedServices(DbRole.Availability)] NpgsqlDataSource availability, CancellationToken cancellationToken, Guid? library = null, int page = 1) =>
        {
            page = Math.Clamp(page, 1, 100_000);
            var rows = await availability.QueryAsync(Groups("c.pending_reason <> 'ignored' AND c.instance_id = $1 AND ($4::uuid IS NULL OR c.library_id = $4)") + " LIMIT $2 OFFSET $3",
                Group, cancellationToken, instanceId, PageSize + 1, (page - 1) * PageSize, library);
            return new { page, hasMore = rows.Count > PageSize, groups = rows.Take(PageSize) };
        });

    private static object Group(DbDataReader row) => new
    {
        instanceId = row.GetGuid(0),
        instanceName = row.GetString(1),
        key = row.GetString(2),
        reason = row.Nullable<string>(3),
        title = row.GetString(4),
        originalTitle = row.Nullable<string>(5),
        year = row.Nullable<int?>(6),
        language = row.Nullable<string>(7),
        ids = new { imdb = row.Nullable<string>(8), tmdb = row.Nullable<string>(9), tvdb = row.Nullable<string>(10) },
        copies = row.GetInt32(11),
        decided = row.GetBoolean(12),
        type = row.GetString(13),
    };

    private static string Groups(string where) => $"""
        SELECT c.instance_id, i.name, c.match_key, min(c.pending_reason), min(c.source_title), min(c.source_original_title), min(c.source_year),
            min(c.source_language), min(c.source_imdb), min(c.source_tmdb), min(c.source_tvdb), count(*)::int, bool_or(c.decision_id IS NOT NULL), min(c.type)
        FROM availability.copies c JOIN availability.instances i USING (instance_id)
        WHERE c.removed_at IS NULL AND c.type <> 'episode' AND {where}
        GROUP BY c.instance_id, i.name, c.match_key ORDER BY i.name, c.instance_id, min(c.source_title), c.match_key
        """;

    private static async Task<IResult> QueueAsync(
        ClaimsPrincipal user, [FromKeyedServices(DbRole.Availability)] NpgsqlDataSource availability, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog,
        CancellationToken cancellationToken, bool ignored = false, Guid? instance = null, Guid? library = null, int page = 1)
    {
        page = Math.Clamp(page, 1, 100_000);
        var where = $"c.pending_reason {(ignored ? "=" : "<>")} 'ignored' AND ($1::uuid IS NULL OR c.instance_id = $1) AND ($2::uuid IS NULL OR c.library_id = $2)";
        var total = (await availability.QueryAsync(
            $"SELECT count(DISTINCT (c.instance_id, c.match_key))::int FROM availability.copies c WHERE c.removed_at IS NULL AND c.type <> 'episode' AND {where}",
            row => row.GetInt32(0), cancellationToken, instance, library)).Single();
        var rows = await availability.QueryAsync(Groups(where) + " LIMIT $3 OFFSET $4",
            row => (Group: Group(row), Ids: CatalogRules.Providers.Select((provider, index) => (type: row.GetString(13), provider, value: row.Nullable<string>(8 + index)))
                .Where(id => id.value is not null).ToList()), cancellationToken, instance, library, PageSize, (page - 1) * PageSize);

        // Filmy i seriale, które mają któreś z ID pozycji. Przy konflikcie moderator widzi, o co chodzi.
        var ids = rows.SelectMany(row => row.Ids).Distinct().ToList();
        var candidates = (await catalog.QueryAsync(
            $"""
            SELECT e.type, e.provider, e.value, {MovieColumns("$4")} FROM catalog.external_ids e
            JOIN unnest($1, $2, $3) AS n (type, provider, value) USING (type, provider, value) JOIN catalog.media m USING (media_id)
            """, row => (Id: (row.GetString(0), row.GetString(1), row.Nullable<string>(2)), Movie: Movie(row, 3)), cancellationToken, ids.Select(id => id.type).ToArray(),
            ids.Select(id => id.provider).ToArray(), ids.Select(id => id.value!).ToArray(), user.Id())).ToDictionary(row => row.Id, row => row.Movie);
        return Results.Ok(new
        {
            total, page, pageSize = PageSize,
            groups = rows.Select(row => new { item = row.Group, candidates = row.Ids.Select(id => candidates.GetValueOrDefault(id)).OfType<MovieRow>().Distinct() }),
        });
    }

    public sealed record MovieRow(Guid MediaId, string Title, int? Year, bool Hidden, bool Announcement, string Type);

    /// <param name="viewer">Parametr z moderatorem. Widzi tytuły tak jak w reszcie portalu.</param>
    private static string MovieColumns(string viewer) => $"""
        m.media_id, catalog.shown_title(m.media_id, (SELECT catalog.titles_for({viewer}, NULL))),
        m.year, m.hidden_at IS NOT NULL AND NOT m.away, m.is_announcement, m.type
        """;

    private static MovieRow Movie(DbDataReader row, int first = 0) => new(
        row.GetGuid(first), row.GetString(first + 1), row.Nullable<int?>(first + 2), row.GetBoolean(first + 3), row.GetBoolean(first + 4), row.GetString(first + 5));

    private static async Task<IResult> DecideAsync(
        DecisionRequest request, ClaimsPrincipal user, ModerationService service, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(request.Key)) return Invalid("key");
        var group = new GroupKey(request.InstanceId, request.Key);
        switch (request.Action)
        {
            case "ignore":
                await service.IgnoreAsync(UserId(user), group, cancellationToken);
                return Results.Ok(new { mediaId = (Guid?)null });
            case "match" when request.MediaId is { } mediaId:
                await service.MatchAsync(UserId(user), group, mediaId, cancellationToken);
                return Results.Ok(new { mediaId });
            case "create":
                if (!TryIds(request.Ids, out var ids, out var invalid)) return Invalid(invalid);
                if (!TryLanguage(request.Language, out var language)) return Invalid("language");
                if (request.Year is < 1870 or > 2200) return Invalid("year");
                return Results.Ok(new
                {
                    mediaId = await service.MatchOrCreateAsync(UserId(user), group, ids, Clean(request.Title, 500), language,
                        new Dictionary<string, JsonNode?> { ["year"] = request.Year }, cancellationToken),
                });
            default:
                return Invalid("action");
        }
    }

    private static async Task<IResult> SearchAsync(
        ClaimsPrincipal user, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource database, CancellationToken cancellationToken, string? query = null, string? type = null)
    {
        var text = Clean(query, 200);
        if (text is null) return Results.Ok(Array.Empty<MovieRow>());
        return Results.Ok(await database.QueryAsync(
            $"""
            SELECT {MovieColumns("$4")} FROM catalog.media m
            WHERE m.media_id IN (
                -- Najpierw dwadzieścia tytułów, dopiero potem reszta kolumn, które są drogie.
                SELECT f.media_id FROM catalog.media f LEFT JOIN catalog.shown_titles s USING (media_id)
                WHERE ($3::text IS NULL OR f.type = $3) AND (f.original_title ILIKE $1
                    OR f.media_id IN (SELECT t.media_id FROM catalog.media_titles t WHERE t.title ILIKE $1)
                    OR f.media_id IN (SELECT n.media_id FROM catalog.tmdb_names n WHERE n.title ILIKE $1 AND (SELECT enabled FROM catalog.vod_settings))
                    OR f.media_id IN (SELECT e.media_id FROM catalog.external_ids e WHERE e.value = $2))
                ORDER BY catalog.title_in((SELECT catalog.titles_for($4, NULL)), s.pl, s.en, s.own_pl, s.own_en, s.original_title), f.year, f.media_id LIMIT 20)
            ORDER BY 2, m.year, m.media_id
            """, row => Movie(row), cancellationToken,
            "%" + text.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%", CatalogRules.NormalizeId("imdb", text) ?? text, type, user.Id()));
    }

    private static async Task<IResult> GetAsync(
        Guid mediaId, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog,
        [FromKeyedServices(DbRole.Availability)] NpgsqlDataSource availability, CancellationToken cancellationToken)
    {
        var movies = await catalog.QueryAsync(
            """
            SELECT m.original_title, m.year, m.runtime_minutes, m.is_announcement, m.hidden_at IS NOT NULL AND NOT m.away, m.manual_fields, m.country_codes,
                (SELECT jsonb_object_agg(provider, value)::text FROM catalog.external_ids WHERE media_id = m.media_id),
                (SELECT '/api/covers/' || sha256 FROM catalog.covers WHERE sha256 = m.cover_sha256 AND picture IS NOT NULL),
                (SELECT jsonb_agg(jsonb_build_object('language', language, 'title', t.title, 'overview', d.overview,
                        'genres', coalesce(d.genres, '[]'), 'manualFields',
                        CASE WHEN t.source = 'manual' THEN '["title"]'::jsonb ELSE '[]' END || coalesce(to_jsonb(d.manual_fields), '[]')) ORDER BY language)::text
                 FROM (SELECT * FROM catalog.media_titles WHERE media_id = m.media_id) t
                 FULL JOIN (SELECT * FROM catalog.media_details WHERE media_id = m.media_id) d USING (language)), m.type, m.end_year, m.series_status
            FROM catalog.media m WHERE m.media_id = $1
            """,
            row => new
            {
                mediaId,
                originalTitle = row.Nullable<string>(0),
                year = row.Nullable<int?>(1),
                runtimeMinutes = row.Nullable<int?>(2),
                announcement = row.GetBoolean(3),
                hidden = row.GetBoolean(4),
                manualFields = row.GetFieldValue<string[]>(5),
                countries = row.Nullable<string[]>(6) ?? [],
                ids = JsonNode.Parse(row.Nullable<string>(7) ?? "{}"),
                coverUrl = row.Nullable<string>(8),
                languages = JsonNode.Parse(row.Nullable<string>(9) ?? "[]"),
                type = row.GetString(10),
                endYear = row.Nullable<int?>(11),
                seriesStatus = row.Nullable<string>(12),
            }, cancellationToken, mediaId);
        if (movies.Count == 0) return new ApiError(404, "not_found", "Nie ma takiej pozycji.");
        return Results.Ok(new
        {
            movie = movies[0],
            sources = await availability.QueryAsync(Groups("c.media_id = $1"), Group, cancellationToken, mediaId),
        });
    }

    private static async Task<IResult> CreateAsync(
        CreateMovieRequest request, ClaimsPrincipal user, ModerationService service, CancellationToken cancellationToken)
    {
        if (request.Type is not (null or "movie" or "series")) return Invalid("type");
        if (Clean(request.Title, 500) is not { } title) return Invalid("title");
        if (!TryLanguage(request.Language, out var language)) return Invalid("language");
        if (request.Year is < 1870 or > 2200) return Invalid("year");
        if (!TryIds(request.Ids, out var ids, out var invalid)) return Invalid(invalid);
        var fields = ids.ToDictionary(id => id.Key, id => (JsonNode?)id.Value);
        fields["originalTitle"] = Clean(request.OriginalTitle, 500);
        fields["year"] = request.Year;
        if (request.Announcement) fields["announcement"] = true;
        return Results.Ok(new { mediaId = await service.CreateAsync(UserId(user), request.Type ?? "movie", language, title, fields, cancellationToken) });
    }

    private static async Task<IResult> EditAsync(
        Guid mediaId, EditMovieRequest request, ClaimsPrincipal user, ModerationService service, CancellationToken cancellationToken)
    {
        if (request.Changes is not { Length: > 0 and <= 50 }) return Invalid("changes");
        List<(string, string, JsonNode?, bool)> changes = [];
        foreach (var change in request.Changes)
        {
            var field = change.Field ?? "";
            var language = "";
            if (CatalogEditor.HasLanguage(field) && !TryLanguage(change.Language, out language)) return Invalid("language");
            if (!TryValue(field, change.Value, out var value) || (change.UseImport && field is "hidden" or "announcement")) return Invalid(field);
            changes.Add((field, language, value, !change.UseImport));
        }

        await service.EditAsync(UserId(user), mediaId, changes, cancellationToken);
        return Results.NoContent();
    }

    private static async Task<IResult> UploadCoverAsync(
        Guid mediaId, HttpContext context, ClaimsPrincipal user, CoverStore covers, ModerationService service)
    {
        var (body, error) = await RequestBody.ReadAsync(context, CoverEndpoints.MaxBytes);
        if (error is not null) return error;
        if (await CoverImage.ConvertAsync(body, context.RequestAborted) is not { } image) return CoverEndpoints.InvalidCover;
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(body));
        await covers.SaveAsync(sha256, image, context.RequestAborted);
        await service.EditAsync(UserId(user), mediaId,
            [("cover", "", new JsonObject { ["sha256"] = sha256, ["instanceId"] = null }, true)], context.RequestAborted);
        return Results.NoContent();
    }

    private static async Task<IResult> HistoryAsync(
        ClaimsPrincipal user, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource identity,
        [FromKeyedServices(DbRole.Availability)] NpgsqlDataSource availability, CancellationToken cancellationToken,
        Guid? mediaId = null, int page = 1)
    {
        page = Math.Clamp(page, 1, 100_000);
        // Wydzielenie grupy widać także przy filmie, z którego wyszła.
        var rows = await catalog.QueryAsync(
            """
            SELECT h.history_id, h.created_at, h.user_id, h.instance_id, h.media_id, h.action, h.field, h.language, h.old::text, h.new::text,
                h.undone_at IS NOT NULL, catalog.shown_title(h.media_id, (SELECT catalog.titles_for($4, NULL)))
            FROM catalog.history h
            WHERE $1::uuid IS NULL OR h.media_id = $1::uuid OR (h.action IN ('decision', 'undo') AND h.old->>'mediaId' = $1::uuid::text)
            ORDER BY h.position DESC LIMIT $2 OFFSET $3
            """,
            row => (Id: row.GetGuid(0), At: row.GetDateTime(1), User: row.Nullable<Guid?>(2), Instance: row.Nullable<Guid?>(3), Media: row.Nullable<Guid?>(4),
                Action: row.GetString(5), Field: row.Nullable<string>(6), Language: row.GetString(7), Old: row.Nullable<string>(8), New: row.Nullable<string>(9),
                Undone: row.GetBoolean(10), Title: row.Nullable<string>(11)), cancellationToken, mediaId, PageSize + 1, (page - 1) * PageSize, user.Id());
        var users = (await identity.QueryAsync("SELECT user_id, display_name FROM identity.users WHERE user_id = ANY ($1)",
            row => (row.GetGuid(0), row.GetString(1)), cancellationToken, rows.Select(row => row.User).OfType<Guid>().Distinct().ToArray())).ToDictionary();
        var instances = (await availability.QueryAsync("SELECT instance_id, name FROM availability.instances",
            row => (row.GetGuid(0), row.GetString(1)), cancellationToken)).ToDictionary();
        return Results.Ok(new
        {
            page,
            hasMore = rows.Count > PageSize,
            entries = rows.Take(PageSize).Select(row => new
            {
                historyId = row.Id, at = row.At, user = row.User is { } user ? users.GetValueOrDefault(user, "?") : null, userId = row.User is { } known && users.ContainsKey(known) ? known : (Guid?)null,
                instance = row.Instance is { } instance ? instances.GetValueOrDefault(instance) : null, mediaId = row.Media, movieTitle = row.Title,
                action = row.Action, field = row.Field, language = row.Language, old = Json(row.Old), @new = Json(row.New), undone = row.Undone,
                canUndo = row.User is not null && !row.Undone && row.Action != "undo",
            }),
        });
    }

    private static bool TryValue(string field, JsonNode? value, out JsonNode? result)
    {
        result = null;
        var kind = value?.GetValueKind() ?? JsonValueKind.Null;
        if (kind == JsonValueKind.Null) return field is not ("hidden" or "announcement") && (field == "cover" || IsKnown(field));
        switch (field)
        {
            case "title" or "originalTitle" when kind == JsonValueKind.String:
                result = Clean((string?)value, 500);
                return result is not null;
            case "overview" when kind == JsonValueKind.String:
                result = Clean((string?)value, 10_000, keepLines: true);
                return result is not null;
            case "genres" or "countries" when value is JsonArray { Count: <= 50 } list && list.All(item => item?.GetValueKind() == JsonValueKind.String):
                var names = list.Select(item => Clean((string?)item, 100)).OfType<string>().Distinct().ToArray();
                if (names.Length > 0) result = new JsonArray([.. names.Select(name => (JsonNode)name)]);
                return true;
            case "year" or "endYear" or "runtimeMinutes" when kind == JsonValueKind.Number && value!.AsValue().TryGetValue<int>(out var number):
                result = number;
                return field == "runtimeMinutes" ? number is >= 1 and <= 10_000 : number is >= 1870 and <= 2200;
            case "seriesStatus" when kind == JsonValueKind.String && (string?)value is "continuing" or "ended" or "unreleased":
                result = (string?)value;
                return true;
            case "announcement" or "hidden" when kind is JsonValueKind.True or JsonValueKind.False:
                result = (bool)value!;
                return true;
            case "imdb" or "tmdb" or "tvdb" when kind == JsonValueKind.String:
                result = CatalogRules.NormalizeId(field, ((string?)value)!.Trim());
                return result is not null;
            default:
                return false;
        }
    }

    private static bool IsKnown(string field) =>
        field is "title" or "originalTitle" or "overview" or "genres" or "countries" or "year" or "runtimeMinutes" || CatalogEditor.IsForSeries(field) || CatalogRules.Providers.Contains(field);

    private static bool TryIds(Dictionary<string, string?>? source, out Dictionary<string, string> ids, out string invalid)
    {
        ids = [];
        invalid = "";
        foreach (var (provider, value) in source ?? [])
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            if (!CatalogRules.Providers.Contains(provider) || CatalogRules.NormalizeId(provider, value.Trim()) is not { } id)
            {
                invalid = provider;
                return false;
            }

            ids[provider] = id;
        }

        return true;
    }

    private static bool TryLanguage(string? value, out string language)
    {
        language = value ?? "und";
        return LanguagePattern().IsMatch(language);
    }

    private static string? Clean(string? value, int maxLength, bool keepLines = false)
    {
        var text = string.Concat((value ?? "").Where(character => !char.IsControl(character) || (keepLines && character == '\n'))).Trim();
        return text.Length is 0 || text.Length > maxLength ? null : text;
    }

    private static JsonNode? Json(string? text) => text is null ? null : JsonNode.Parse(text);

    private static ApiError Invalid(string field) => new(422, "invalid_data", "Brak pola albo ma złą wartość.", field);

    private static Guid UserId(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [GeneratedRegex("^[a-z]{2,3}$")]
    private static partial Regex LanguagePattern();
}
