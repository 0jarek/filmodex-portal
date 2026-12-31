using System.Text.Json.Nodes;
using Filmodex.Api.Adaptations;
using Filmodex.Api.Http;
using Filmodex.Api.Movies;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Moderation;

/// <summary>Grupa kopii jednego filmu albo wpisów jednego serialu na jednym serwerze. Decyzja obejmuje całą grupę, a przy serialu także odcinki.</summary>
public sealed record GroupKey(Guid InstanceId, string Key);

/// <summary>
/// Decyzje moderatora i cofanie zmian. Najpierw blokuje kolejkę instancji, czyli czeka na koniec bieżącego zadania
/// importu, a dopiero potem katalog. Worker robi to w tej samej kolejności, więc decyzja i import się nie nadpiszą.
/// </summary>
public sealed class ModerationService(
    [FromKeyedServices(DbRole.Availability)] NpgsqlDataSource availability,
    [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, CatalogEditor editor)
{
    private static readonly ApiError ChangedLater = new(409, "changed_later", "Ta pozycja zmieniła się później, więc nie można cofnąć tej zmiany.");
    private static readonly ApiError HasCopies = new(409, "has_copies", "Ta pozycja ma kopie na serwerach.");
    private static readonly ApiError NotFound = new(404, "not_found", "Nie ma takiej pozycji.");

    private sealed record HistoryRow(
        Guid Id, Guid BatchId, Guid? UserId, Guid? InstanceId, Guid? MediaId, string Action, string? Field, string Language,
        JsonNode? Old, JsonNode? New, bool Undone);

    /// <param name="change">Dostaje połączenia z obu schematów i numer, pod którym zapisuje historię.</param>
    /// <summary>Zapisuje w obu schematach. Katalog zatwierdzamy pierwszy, bo kopie nie mogą wskazywać nieistniejącego filmu.</summary>
    private async Task<T> RunAsync<T>(
        Guid userId, Guid? instanceId, bool allInstances, Func<NpgsqlTransaction, NpgsqlTransaction, Guid, Task<T>> change, CancellationToken cancellationToken)
    {
        try
        {
            await using var copiesConnection = await availability.OpenConnectionAsync(cancellationToken);
            await using var copies = await copiesConnection.BeginTransactionAsync(cancellationToken);
            await copies.ExecuteAsync("SET LOCAL lock_timeout = '20s'", cancellationToken);
            await copies.ExecuteAsync(
                "SELECT FROM availability.sync_queues WHERE instance_id = $1::uuid OR $2 ORDER BY instance_id FOR UPDATE",
                cancellationToken, instanceId, allInstances);
            await using var mediaConnection = await catalog.OpenConnectionAsync(cancellationToken);
            await using var media = await mediaConnection.BeginTransactionAsync(cancellationToken);
            await media.ExecuteAsync("SET LOCAL lock_timeout = '20s'", cancellationToken);
            await media.ExecuteAsync(CatalogRules.Lock, cancellationToken);
            var batchId = Guid.CreateVersion7();
            var result = await change(copies, media, batchId);
            await media.CommitAsync(cancellationToken);
            await copies.CommitAsync(cancellationToken);
            await RereadAsync(userId, batchId, cancellationToken);
            return result;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            throw new ChangeRefusedException(new ApiError(503, "busy", "Trwa import. Spróbuj ponownie za chwilę."));
        }
    }

    public Task EditAsync(
        Guid userId, Guid mediaId, IReadOnlyList<(string Field, string Language, JsonNode? Value, bool Manual)> changes,
        CancellationToken cancellationToken)
    {
        var hides = changes.Any(change => change.Field == "hidden" && (bool?)change.Value == true);
        return RunAsync(userId, null, hides, async (copies, media, batchId) =>
        {
            var type = await TypeAsync(media, mediaId, cancellationToken);
            if (type != "series" && changes.FirstOrDefault(change => CatalogEditor.IsForSeries(change.Field)).Field is { } field)
                throw new ChangeRefusedException(new ApiError(422, "invalid_data", "To pole ma tylko serial.", field));
            if (hides) await RequireNoCopiesAsync(copies, mediaId, null, cancellationToken);
            foreach (var change in changes)
            {
                // Powrót do importu zostawia wartość, tylko zdejmuje ochronę.
                var value = change.Manual
                    ? change.Value
                    : (await editor.ReadAsync(media, mediaId, change.Field, change.Language, cancellationToken))["value"];
                await editor.ChangeAsync(media, batchId, userId, mediaId, change.Field, change.Language,
                    CatalogEditor.State(value, change.Manual), cancellationToken);
            }

            return true;
        }, cancellationToken);
    }

    public Task<Guid> CreateAsync(
        Guid userId, string type, string language, string title, IReadOnlyDictionary<string, JsonNode?> fields, CancellationToken cancellationToken) =>
        RunAsync(userId, null, false, (_, media, batchId) =>
            editor.CreateAsync(media, batchId, userId, null, type, language, title, fields, cancellationToken), cancellationToken);

    public Task IgnoreAsync(Guid userId, GroupKey group, CancellationToken cancellationToken) =>
        DecideAsync(userId, group, (_, _, _, _) => Task.FromResult<Guid?>(null), cancellationToken);

    public Task MatchAsync(Guid userId, GroupKey group, Guid mediaId, CancellationToken cancellationToken) =>
        DecideAsync(userId, group, async (media, _, _, type) =>
        {
            if (await TypeAsync(media, mediaId, cancellationToken) != type)
                throw new ChangeRefusedException(new ApiError(409, "other_type", "Filmu nie można połączyć z serialem."));
            return mediaId;
        }, cancellationToken);

    /// <summary>
    /// Łączy grupę z filmem o podanych ID, a gdy go nie ma, tworzy nowy. ID należące do filmu, z którego grupa
    /// jest wydzielana, przechodzą na nowy film.
    /// </summary>
    public Task<Guid?> MatchOrCreateAsync(
        Guid userId, GroupKey group, IReadOnlyDictionary<string, string> ids, string? title, string language,
        IReadOnlyDictionary<string, JsonNode?> fields, CancellationToken cancellationToken) =>
        DecideAsync(userId, group, async (media, batchId, origin, type) =>
        {
            var owners = await media.QueryAsync(
                """
                SELECT e.provider, e.media_id FROM catalog.external_ids e JOIN unnest($1, $2) AS n (provider, value)
                    ON e.provider = n.provider AND e.value = n.value WHERE e.type = $3
                """, row => (Provider: row.GetString(0), MediaId: row.GetGuid(1)), cancellationToken, ids.Keys.ToArray(), ids.Values.ToArray(), type);
            var targets = owners.Select(owner => owner.MediaId).Where(id => id != origin).Distinct().ToList();
            if (targets.Count > 1)
                throw new ChangeRefusedException(new ApiError(409, "ids_conflict", "Te ID należą do różnych pozycji."));
            if (targets.Count == 0 && title is null)
                throw new ChangeRefusedException(new ApiError(422, "invalid_data", "Nowa pozycja musi mieć tytuł.", "title"));

            foreach (var owner in owners.Where(owner => owner.MediaId == origin))
            {
                await editor.ChangeAsync(media, batchId, userId, owner.MediaId, owner.Provider, "",
                    CatalogEditor.State(null, false), cancellationToken);
            }

            if (targets.Count == 0)
            {
                return await editor.CreateAsync(media, batchId, userId, group.InstanceId, type, language, title!,
                    fields.Concat(ids.Select(id => KeyValuePair.Create(id.Key, (JsonNode?)id.Value))).ToDictionary(), cancellationToken);
            }

            foreach (var (provider, value) in ids)
            {
                var current = (string?)(await editor.ReadAsync(media, targets[0], provider, "", cancellationToken))["value"];
                if (current is not null && current != value)
                    throw new ChangeRefusedException(new ApiError(409, "ids_conflict", "Znaleziona pozycja ma inne ID.", provider));
                if (current is null)
                    await editor.ChangeAsync(media, batchId, userId, targets[0], provider, "", CatalogEditor.State(value), cancellationToken);
            }

            return targets[0];
        }, cancellationToken);

    private Task<Guid?> DecideAsync(
        Guid userId, GroupKey group, Func<NpgsqlTransaction, Guid, Guid?, string, Task<Guid?>> choose, CancellationToken cancellationToken) =>
        RunAsync(userId, group.InstanceId, false, async (copies, media, batchId) =>
        {
            var current = (await copies.QueryAsync(
                """
                SELECT c.media_id, c.pending_reason, c.source_title, c.cover_sha256, count(*) OVER ()::int, d.action, d.media_id, c.type
                FROM availability.copies c LEFT JOIN availability.decisions d USING (instance_id, match_key)
                WHERE instance_id = $1 AND match_key = $2 AND removed_at IS NULL ORDER BY c.cover_sha256 NULLS LAST LIMIT 1
                """,
                row => (MediaId: row.Nullable<Guid?>(0), Reason: row.Nullable<string>(1), Title: row.GetString(2), Cover: row.Nullable<string>(3),
                    Copies: row.GetInt32(4), Action: row.Nullable<string>(5), DecisionMedia: row.Nullable<Guid?>(6), Type: row.GetString(7)),
                cancellationToken, group.InstanceId, group.Key)).Cast<(Guid? MediaId, string? Reason, string Title, string? Cover, int Copies,
                    string? Action, Guid? DecisionMedia, string Type)?>().FirstOrDefault() ?? throw new ChangeRefusedException(NotFound);

            var target = await choose(media, batchId, current.MediaId, current.Type);
            if (target is { } mediaId)
            {
                foreach (var field in new[] { "hidden", "announcement" })
                {
                    if ((bool)(await editor.ReadAsync(media, mediaId, field, "", cancellationToken))["value"]!)
                        await editor.ChangeAsync(media, batchId, userId, mediaId, field, "", CatalogEditor.State(false, false), cancellationToken);
                }

                // Tytuł z prośby albo z kolekcji właśnie dostał pliki, więc dane z TMDB ustępują.
                await media.ExecuteAsync("SELECT catalog.arrive('{}', ARRAY[$1], $2)", cancellationToken, mediaId, group.InstanceId);
                // Bez czekania na następny import. Istniejącej ani ręcznej okładki nie ruszamy.
                await media.ExecuteAsync(
                    """
                    UPDATE catalog.media SET cover_sha256 = $2, cover_instance_id = $3
                    WHERE media_id = $1 AND cover_sha256 IS NULL AND $2::text IS NOT NULL AND NOT 'cover' = ANY (manual_fields)
                    """, cancellationToken, mediaId, current.Cover, group.InstanceId);
            }

            var decisionId = Guid.CreateVersion7();
            var old = new JsonObject { ["mediaId"] = current.MediaId, ["reason"] = current.Reason, ["action"] = current.Action, ["decisionMediaId"] = current.DecisionMedia };
            var now = new JsonObject
            {
                ["mediaId"] = target, ["action"] = target is null ? "ignore" : "match", ["decisionId"] = decisionId,
                ["key"] = group.Key, ["title"] = current.Title, ["copies"] = current.Copies,
            };
            await media.ExecuteAsync(
                """
                INSERT INTO catalog.history (batch_id, user_id, instance_id, media_id, action, old, new)
                VALUES ($1, $2, $3, $4::uuid, 'decision', $5::jsonb, $6::jsonb)
                """, cancellationToken, batchId, userId, group.InstanceId, target, old.ToJsonString(), now.ToJsonString());
            await SaveDecisionAsync(copies, userId, group, decisionId, target is null ? "ignore" : "match", target,
                target, target is null ? "ignored" : null, cancellationToken);
            return target;
        }, cancellationToken);

    private static async Task SaveDecisionAsync(
        NpgsqlTransaction copies, Guid userId, GroupKey group, Guid decisionId, string? action, Guid? decisionMedia,
        Guid? mediaId, string? reason, CancellationToken cancellationToken)
    {
        await copies.ExecuteAsync("DELETE FROM availability.decisions WHERE instance_id = $1 AND match_key = $2",
            cancellationToken, group.InstanceId, group.Key);
        if (action is not null)
        {
            await copies.ExecuteAsync(
                """
                INSERT INTO availability.decisions (decision_id, instance_id, match_key, action, media_id, decided_by)
                VALUES ($1, $2, $3, $4, $5::uuid, $6)
                """, cancellationToken, decisionId, group.InstanceId, group.Key, action, decisionMedia, userId);
        }

        await copies.ExecuteAsync(
            """
            UPDATE availability.copies SET media_id = $3::uuid, pending_reason = $4, decision_id = $5::uuid, updated_at = now()
            WHERE instance_id = $1 AND match_key = $2
            """, cancellationToken, group.InstanceId, group.Key, mediaId, reason, action is null ? null : decisionId);
        // Ignorowana pozycja nie ma czego uzupełniać.
        if (reason != "ignored") await RefreshService.RereadGroupAsync(copies, userId, group.InstanceId, group.Key, cancellationToken);
    }

    /// <summary>
    /// Prosi serwery o kopie, których dotyczy ręczna zmiana. Dopiero po zapisie, bo wcześniej import mógłby je dopasować do starych danych.
    /// </summary>
    private async Task RereadAsync(Guid userId, Guid batchId, CancellationToken cancellationToken)
    {
        var changed = await catalog.QueryAsync(
            """
            WITH changed AS (
                SELECT media_id, action, field, old FROM catalog.history
                WHERE batch_id = $1 AND media_id IS NOT NULL AND (action = 'create' OR field = ANY ($2) OR (action = 'edit' AND NOT (new->>'manual')::boolean)))
            SELECT media_id, CASE WHEN field = ANY ($2) THEN old->>'value' END FROM changed
            UNION SELECT media_id, e.value FROM changed JOIN catalog.external_ids e USING (media_id) WHERE action = 'create' OR field = ANY ($2)
            """, row => (MediaId: row.GetGuid(0), Id: row.Nullable<string>(1)), cancellationToken, batchId, CatalogRules.Providers.ToArray());
        if (changed.Count == 0) return;
        await RefreshService.RereadAsync(availability, userId, [.. changed.Select(row => row.MediaId).Distinct()], [.. changed.Select(row => row.Id).OfType<string>().Distinct()], cancellationToken);
    }

    /// <summary>
    /// Cofa jedną ręczną zmianę, a przy decyzji także ID i film, które powstały razem z nią. Odmawia, gdy któraś
    /// z tych wartości zmieniła się później. Innych pól nie dotyka.
    /// </summary>
    public async Task UndoAsync(Guid userId, Guid historyId, CancellationToken cancellationToken)
    {
        var found = await catalog.QueryAsync("SELECT action, instance_id, field FROM catalog.history WHERE history_id = $1 AND user_id IS NOT NULL",
            row => (Action: row.GetString(0), InstanceId: row.Nullable<Guid?>(1), Field: row.Nullable<string>(2)), cancellationToken, historyId);
        if (found.Count == 0 || found[0].Action == "undo") throw new ChangeRefusedException(NotFound);
        if (found[0].Field == "work")
        {
            await WorkEditor.UndoAsync(catalog, userId, historyId, cancellationToken);
            return;
        }

        var isDecision = found[0].Action == "decision";
        // Ukrycie filmu wymaga pewności, że żaden import właśnie nie dodaje mu kopii.
        var hides = found[0].Action != "edit" || found[0].Field == "hidden";
        await RunAsync(userId, found[0].InstanceId, hides, async (copies, media, batchId) =>
        {
            var rows = await media.QueryAsync(
                $"""
                SELECT history_id, batch_id, user_id, instance_id, media_id, action, field, language, old::text, new::text, undone_at IS NOT NULL
                FROM catalog.history WHERE {(isDecision ? "batch_id = (SELECT batch_id FROM catalog.history WHERE history_id = $1)" : "history_id = $1")}
                ORDER BY position DESC
                """,
                row => new HistoryRow(row.GetGuid(0), row.GetGuid(1), row.Nullable<Guid?>(2), row.Nullable<Guid?>(3), row.Nullable<Guid?>(4),
                    row.GetString(5), row.Nullable<string>(6), row.GetString(7), Parse(row.Nullable<string>(8)), Parse(row.Nullable<string>(9)),
                    row.GetBoolean(10)), cancellationToken, historyId);
            var group = rows.Where(row => row.Action == "decision").Select(row => new GroupKey(row.InstanceId!.Value, (string)row.New!["key"]!)).FirstOrDefault();
            if (rows.Any(row => row.Id == historyId && row.Undone)) throw new ChangeRefusedException(ChangedLater);

            foreach (var row in rows.Where(row => !row.Undone))
            {
                switch (row.Action)
                {
                    case "edit":
                        var current = await editor.ReadAsync(media, row.MediaId!.Value, row.Field!, row.Language, cancellationToken);
                        if (!JsonNode.DeepEquals(current, row.New)) throw new ChangeRefusedException(ChangedLater);
                        if (row.Field == "hidden" && (bool)row.Old!["value"]!)
                            await RequireNoCopiesAsync(copies, row.MediaId.Value, group, cancellationToken);
                        await editor.ChangeAsync(media, batchId, userId, row.MediaId.Value, row.Field!, row.Language, row.Old!, cancellationToken);
                        break;
                    case "create":
                        await RequireNoCopiesAsync(copies, row.MediaId!.Value, group, cancellationToken);
                        await editor.ChangeAsync(media, batchId, userId, row.MediaId.Value, "hidden", "", CatalogEditor.State(true, false), cancellationToken);
                        break;
                    case "decision":
                        await UndoDecisionAsync(copies, media, userId, batchId, group!, row, cancellationToken);
                        break;
                }
            }

            await media.ExecuteAsync("UPDATE catalog.history SET undone_at = now() WHERE history_id = ANY ($1)",
                cancellationToken, rows.Select(row => row.Id).ToArray());
            return true;
        }, cancellationToken);
    }

    private static async Task UndoDecisionAsync(
        NpgsqlTransaction copies, NpgsqlTransaction media, Guid userId, Guid batchId, GroupKey group, HistoryRow row,
        CancellationToken cancellationToken)
    {
        var active = await copies.QueryAsync(
            "SELECT decision_id FROM availability.decisions WHERE instance_id = $1 AND match_key = $2",
            reader => reader.GetGuid(0), cancellationToken, group.InstanceId, group.Key);
        if (active.Count == 0 || active[0] != (Guid)row.New!["decisionId"]!) throw new ChangeRefusedException(ChangedLater);

        var mediaId = (Guid?)row.Old!["mediaId"];
        await SaveDecisionAsync(copies, userId, group, Guid.CreateVersion7(), (string?)row.Old["action"], (Guid?)row.Old["decisionMediaId"],
            mediaId, mediaId is null ? (string?)row.Old["reason"] ?? "conflict" : null, cancellationToken);
        await media.ExecuteAsync(
            """
            INSERT INTO catalog.history (batch_id, user_id, instance_id, media_id, action, old, new)
            VALUES ($1, $2, $3, $4::uuid, 'undo', $5::jsonb, $6::jsonb)
            """, cancellationToken, batchId, userId, group.InstanceId, row.MediaId, row.New!.ToJsonString(), row.Old.ToJsonString());
    }

    private static JsonNode? Parse(string? json) => json is null ? null : JsonNode.Parse(json);

    private static async Task<string> TypeAsync(NpgsqlTransaction media, Guid mediaId, CancellationToken cancellationToken) =>
        (await media.QueryAsync("SELECT type FROM catalog.media WHERE media_id = $1", row => row.GetString(0), cancellationToken, mediaId)).FirstOrDefault()
        ?? throw new ChangeRefusedException(NotFound);

    private static async Task RequireNoCopiesAsync(
        NpgsqlTransaction copies, Guid mediaId, GroupKey? except, CancellationToken cancellationToken)
    {
        var rows = await copies.QueryAsync(
            """
            SELECT 1 FROM availability.copies WHERE media_id = $1 AND removed_at IS NULL AND type <> 'episode'
                AND ($2::uuid IS NULL OR (instance_id, match_key) IS DISTINCT FROM ($2::uuid, $3::text)) LIMIT 1
            """, row => true, cancellationToken, mediaId, except?.InstanceId, except?.Key);
        if (rows.Count > 0) throw new ChangeRefusedException(HasCopies);
    }
}
