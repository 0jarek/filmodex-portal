using System.Text.Json.Nodes;
using Filmodex.Api.Http;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Moderation;

/// <summary>Przerywa zmianę i wycofuje transakcję. Endpoint zwraca zawarty błąd.</summary>
public sealed class ChangeRefusedException(ApiError error) : Exception
{
    public ApiError Error => error;
}

/// <summary>
/// Czyta i zapisuje pojedyncze pola filmu lub serialu, a każdą zmianę dopisuje do historii. Stan pola to {"value", "manual"}.
/// Pola z manual = true import omija. Wołający trzyma blokadę <see cref="CatalogRules.Lock"/>.
/// </summary>
public sealed class CatalogEditor
{
    private sealed record Field(string Read, string[] Write);

    private static readonly Dictionary<string, Field> Fields = new()
    {
        ["title"] = new(
            "SELECT jsonb_build_object('value', title, 'manual', source = 'manual')::text FROM catalog.media_titles WHERE media_id = $1 AND language = $2",
            [
                "DELETE FROM catalog.media_titles WHERE media_id = $1 AND language = $2 AND $3::jsonb->>'value' IS NULL",
                """
                INSERT INTO catalog.media_titles (media_id, language, title, source)
                SELECT $1, $2, $3::jsonb->>'value', CASE WHEN ($3::jsonb->>'manual')::boolean THEN 'manual' WHEN (SELECT from_tmdb FROM catalog.media WHERE media_id = $1) THEN 'tmdb' ELSE 'import' END
                WHERE $3::jsonb->>'value' IS NOT NULL
                ON CONFLICT (media_id, language) DO UPDATE SET title = excluded.title, source = excluded.source
                """,
            ]),
        ["overview"] = Detail("overview", "overview = $3::jsonb->>'value'"),
        ["genres"] = Detail("genres", "genres = nullif($3::jsonb->'value', 'null')"),
        ["originalTitle"] = Media("originalTitle", "original_title", "original_title = $3::jsonb->>'value'"),
        ["year"] = Media("year", "year", "year = ($3::jsonb->>'value')::integer"),
        ["endYear"] = Media("endYear", "end_year", "end_year = ($3::jsonb->>'value')::integer"),
        ["seriesStatus"] = Media("seriesStatus", "series_status", "series_status = $3::jsonb->>'value'"),
        ["countries"] = Media("countries", "countries", "countries = nullif($3::jsonb->'value', 'null')"),
        ["runtimeMinutes"] = Media("runtimeMinutes", "runtime_minutes", "runtime_minutes = ($3::jsonb->>'value')::integer"),
        ["cover"] = Media("cover", "CASE WHEN cover_sha256 IS NOT NULL THEN jsonb_build_object('sha256', cover_sha256, 'instanceId', cover_instance_id) END",
            "cover_sha256 = $3::jsonb #>> '{value,sha256}', cover_instance_id = ($3::jsonb #>> '{value,instanceId}')::uuid"),
        ["announcement"] = Media("announcement", "is_announcement", "is_announcement = ($3::jsonb->>'value')::boolean"),
        ["hidden"] = // Tytuł, który zniknął razem z TMDB, nie jest ukryty przez moderatora.
            Media("hidden", "hidden_at IS NOT NULL AND NOT away",
            "hidden_at = CASE WHEN ($3::jsonb->>'value')::boolean THEN now() WHEN away THEN hidden_at END, away = away AND NOT ($3::jsonb->>'value')::boolean"),
        ["imdb"] = Id("imdb"),
        ["tmdb"] = Id("tmdb"),
        ["tvdb"] = Id("tvdb"),
    };

    public static bool IsForSeries(string field) => field is "endYear" or "seriesStatus";

    public static bool HasLanguage(string field) => field is "title" or "overview" or "genres";

    private static string ManualFlag(string field) => $"""
        manual_fields = CASE WHEN ($3::jsonb->>'manual')::boolean
            THEN array_append(array_remove(manual_fields, '{field}'), '{field}') ELSE array_remove(manual_fields, '{field}') END
        """;

    private static Field Media(string field, string read, string write) => new(
        $"SELECT jsonb_build_object('value', {read}, 'manual', '{field}' = ANY (manual_fields))::text FROM catalog.media WHERE media_id = $1 AND $2::text IS NOT NULL",
        [$"UPDATE catalog.media SET {write}, {ManualFlag(field)}, updated_at = now() WHERE media_id = $1 AND $2::text IS NOT NULL"]);

    private static Field Detail(string field, string write) => new(
        $"SELECT jsonb_build_object('value', {field}, 'manual', '{field}' = ANY (manual_fields))::text FROM catalog.media_details WHERE media_id = $1 AND language = $2",
        [
            "INSERT INTO catalog.media_details (media_id, language) SELECT $1, $2 WHERE $3::text IS NOT NULL ON CONFLICT DO NOTHING",
            $"UPDATE catalog.media_details SET {write}, {ManualFlag(field)} WHERE media_id = $1 AND language = $2",
        ]);

    private static Field Id(string provider) => new(
        $"""
        SELECT jsonb_build_object('value', (SELECT value FROM catalog.external_ids WHERE media_id = $1 AND provider = '{provider}'),
            'manual', '{provider}' = ANY (manual_fields))::text FROM catalog.media WHERE media_id = $1 AND $2::text IS NOT NULL
        """,
        [
            $"DELETE FROM catalog.external_ids WHERE media_id = $1 AND provider = '{provider}' AND $2::text IS NOT NULL AND $3::text IS NOT NULL",
            $"""
            INSERT INTO catalog.external_ids (type, provider, value, media_id)
            SELECT type, '{provider}', $3::jsonb->>'value', $1 FROM catalog.media WHERE media_id = $1 AND $3::jsonb->>'value' IS NOT NULL AND $2::text IS NOT NULL
            """,
            $"UPDATE catalog.media SET {ManualFlag(provider)}, updated_at = now() WHERE media_id = $1 AND $2::text IS NOT NULL",
        ]);

    public static JsonObject State(JsonNode? value, bool manual = true) => new() { ["value"] = value?.DeepClone(), ["manual"] = manual };

    public async Task<JsonNode> ReadAsync(
        NpgsqlTransaction transaction, Guid mediaId, string field, string language, CancellationToken cancellationToken) =>
        (await transaction.QueryAsync(Fields[field].Read, row => JsonNode.Parse(row.GetString(0))!, cancellationToken, mediaId, language))
        .FirstOrDefault() ?? State(null, false);

    /// <summary>Zapisuje stan pola i wpis w historii. Bez różnicy nie robi nic.</summary>
    public async Task ChangeAsync(
        NpgsqlTransaction transaction, Guid batchId, Guid userId, Guid mediaId, string field, string language, JsonNode state,
        CancellationToken cancellationToken)
    {
        var old = await ReadAsync(transaction, mediaId, field, language, cancellationToken);
        if (JsonNode.DeepEquals(old, state)) return;
        await WriteAsync(transaction, mediaId, field, language, state, cancellationToken);
        await transaction.ExecuteAsync(
            """
            INSERT INTO catalog.history (batch_id, user_id, media_id, action, field, language, old, new)
            VALUES ($1, $2, $3, 'edit', $4, $5, $6::jsonb, $7::jsonb)
            """, cancellationToken, batchId, userId, mediaId, field, language, old.ToJsonString(), state.ToJsonString());
    }

    private static async Task WriteAsync(
        NpgsqlTransaction transaction, Guid mediaId, string field, string language, JsonNode state, CancellationToken cancellationToken)
    {
        if (CatalogRules.Providers.Contains(field) && (string?)state["value"] is { } id)
        {
            var owner = await transaction.QueryAsync(
                "SELECT media_id FROM catalog.external_ids WHERE type = (SELECT type FROM catalog.media WHERE media_id = $3) AND provider = $1 AND value = $2 AND media_id <> $3",
                row => row.GetGuid(0), cancellationToken, field, id, mediaId);
            if (owner.Count > 0)
                throw new ChangeRefusedException(new ApiError(409, "id_taken", "To ID ma już inny film lub serial.", field, owner[0].ToString()));
        }

        foreach (var sql in Fields[field].Write)
            await transaction.ExecuteAsync(sql, cancellationToken, mediaId, language, state.ToJsonString());
        if (field == "title" && state["value"] is null)
        {
            var left = await transaction.QueryAsync(
                "SELECT 1 FROM catalog.media_titles WHERE media_id = $1 LIMIT 1", row => true, cancellationToken, mediaId);
            if (left.Count == 0)
                throw new ChangeRefusedException(new ApiError(422, "last_title", "Film lub serial musi mieć co najmniej jeden tytuł."));
        }
    }

    /// <summary>Dodaje film albo serial. Pola podane ręcznie są chronione, a ID mają własne wpisy w historii.</summary>
    public async Task<Guid> CreateAsync(
        NpgsqlTransaction transaction, Guid batchId, Guid userId, Guid? instanceId, string type, string language, string title,
        IReadOnlyDictionary<string, JsonNode?> fields, CancellationToken cancellationToken)
    {
        var mediaId = Guid.CreateVersion7();
        await transaction.ExecuteAsync(
            "INSERT INTO catalog.media (media_id, type, source_instance_id) VALUES ($1, $3, $2::uuid)", cancellationToken, mediaId, instanceId, type);
        await WriteAsync(transaction, mediaId, "title", language, State(title), cancellationToken);
        await transaction.ExecuteAsync(
            """
            INSERT INTO catalog.history (batch_id, user_id, instance_id, media_id, action, language, new)
            VALUES ($1, $2, $3::uuid, $4, 'create', $5, $6::jsonb)
            """, cancellationToken, batchId, userId, instanceId, mediaId, language, State(title).ToJsonString());
        foreach (var (field, value) in fields.Where(pair => pair.Value is not null))
        {
            if (CatalogRules.Providers.Contains(field))
                await ChangeAsync(transaction, batchId, userId, mediaId, field, "", State(value), cancellationToken);
            else
                await WriteAsync(transaction, mediaId, field, HasLanguage(field) ? language : "", State(value), cancellationToken);
        }

        return mediaId;
    }
}
