using System.Text.Json;
using Filmodex.Api.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Filmodex.Api.Plugin;

/// <summary>
/// Endpointy synchronizacji z API pluginu. Tu sprawdzamy tylko strukturę całości.
/// Pojedyncze pozycje sprawdza worker, bo błędna pozycja nie może odrzucić partii.
/// </summary>
public static class SyncEndpoints
{
    private const int MaxItems = 200;
    private const int MaxLibraries = 500;
    private const int MaxGroups = 32;

    public static void MapSync(this RouteGroupBuilder api)
    {
        api.MapPut("/libraries", (HttpContext context, SyncIntake intake) => AcceptAsync(context, intake, Libraries))
            .WithMetadata(new RequiresSignature());
        api.MapPost("/sync/runs", (HttpContext context, SyncIntake intake) => AcceptAsync(context, intake, RunStart))
            .WithMetadata(new RequiresSignature());
        api.MapPost("/sync/runs/{runId:guid}/batches", (HttpContext context, Guid runId, SyncIntake intake) =>
            AcceptAsync(context, intake, (root, body) => Batch(runId, root, body))).WithMetadata(new RequiresSignature());
        api.MapPost("/sync/runs/{runId:guid}/complete", (HttpContext context, Guid runId, SyncIntake intake) =>
            AcceptAsync(context, intake, (root, body) => Complete(runId, root, body))).WithMetadata(new RequiresSignature());
        api.MapPost("/sync/changes", (HttpContext context, SyncIntake intake) => AcceptAsync(context, intake, Changes))
            .WithMetadata(new RequiresSignature());
        api.MapPost("/sync/compare", (HttpContext context, SyncCompare compare) => ReadAsync(context, (root, instance) => Compare(root, instance, compare, context.RequestAborted)))
            .WithMetadata(new RequiresSignature());
        api.MapPost("/sync/compare/items", (HttpContext context, SyncCompare compare) => ReadAsync(context, (root, instance) => CompareItems(root, instance, compare, context.RequestAborted)))
            .WithMetadata(new RequiresSignature());
        api.MapGet("/sync/jobs/{jobId:guid}", async Task<IResult> (HttpContext context, Guid jobId, SyncIntake intake) =>
            await intake.FindJobAsync(Instance(context).InstanceId, jobId, context.RequestAborted) is { } job
                ? Results.Ok(new { job.JobId, job.Status, job.Error, counts = job.Result })
                : new ApiError(404, "unknown_job", "Nie ma takiego zadania.")).WithMetadata(new RequiresSignature());
    }

    private static SignedInstance Instance(HttpContext context) => context.Features.GetRequiredFeature<SignedInstance>();

    private static Task<IResult> AcceptAsync(HttpContext context, SyncIntake intake, Func<JsonElement, byte[], (SyncRequest?, ApiError?)> parse) =>
        ReadAsync(context, async (root, instance) =>
        {
            var (request, error) = parse(root, instance.Body);
            return error ?? await intake.AcceptAsync(instance.InstanceId, request!, context.RequestAborted);
        });

    private static async Task<IResult> ReadAsync(HttpContext context, Func<JsonElement, SignedInstance, Task<IResult>> run)
    {
        var instance = Instance(context);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(instance.Body);
        }
        catch (JsonException)
        {
            return new ApiError(400, "invalid_json", "Treść żądania nie jest poprawnym JSON-em.");
        }

        using (document)
        {
            return document.RootElement.ValueKind == JsonValueKind.Object ? await run(document.RootElement, instance) : Invalid("object");
        }
    }

    private static (SyncRequest?, ApiError?) Libraries(JsonElement root, byte[] body)
    {
        if (Number(root, "revision") is not { } revision) return (null, Invalid("revision"));
        if (!root.TryGetProperty("libraries", out var libraries) || libraries.ValueKind != JsonValueKind.Array
            || libraries.GetArrayLength() > MaxLibraries)
            return (null, Invalid("libraries"));
        HashSet<Guid> ids = [];
        foreach (var library in libraries.EnumerateArray())
        {
            if (library.ValueKind != JsonValueKind.Object || Uuid(library, "libraryId") is not { } id || !ids.Add(id))
                return (null, Invalid("libraryId"));
            if (!library.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String)
                return (null, Invalid("name"));
        }

        return (new SyncRequest("libraries", $"libraries:{revision}", body, Revision: revision), null);
    }

    private static (SyncRequest?, ApiError?) RunStart(JsonElement root, byte[] body)
    {
        if (Uuid(root, "runId") is not { } runId) return (null, Invalid("runId"));
        if (Number(root, "revision") is not { } revision) return (null, Invalid("revision"));
        return (new SyncRequest("run_start", $"run:{runId}", body, Revision: revision, RunId: runId), null);
    }

    private static (SyncRequest?, ApiError?) Batch(Guid runId, JsonElement root, byte[] body)
    {
        if (Number(root, "sequence") is not { } sequence || sequence > int.MaxValue) return (null, Invalid("sequence"));
        if (!root.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) return (null, Invalid("items"));
        var count = items.GetArrayLength();
        if (count > MaxItems)
            return (null, new ApiError(413, "too_many_items", $"Partia może mieć najwyżej {MaxItems} pozycji."));
        return (new SyncRequest("batch", $"batch:{runId}:{sequence}", body,
            RunId: runId, Sequence: (int)sequence, ItemCount: count), null);
    }

    private static (SyncRequest?, ApiError?) Changes(JsonElement root, byte[] body)
    {
        if (Uuid(root, "changeId") is not { } changeId) return (null, Invalid("changeId"));
        if (Number(root, "revision") is not { } revision) return (null, Invalid("revision"));
        if (!root.TryGetProperty("upserts", out var upserts) || upserts.ValueKind != JsonValueKind.Array)
            return (null, Invalid("upserts"));
        if (!root.TryGetProperty("removedCopyIds", out var removed) || removed.ValueKind != JsonValueKind.Array)
            return (null, Invalid("removedCopyIds"));
        var count = upserts.GetArrayLength() + removed.GetArrayLength();
        if (count > MaxItems)
            return (null, new ApiError(413, "too_many_items", $"Zmiany mogą mieć razem najwyżej {MaxItems} pozycji."));
        return (new SyncRequest("changes", $"change:{changeId}", body, Revision: revision, ItemCount: count), null);
    }

    private static (SyncRequest?, ApiError?) Complete(Guid runId, JsonElement root, byte[] body)
    {
        if (Number(root, "batchCount") is null) return (null, Invalid("batchCount"));
        if (Number(root, "itemCount") is null) return (null, Invalid("itemCount"));
        if (Partial(root) is null) return (null, Invalid("partial"));
        return (new SyncRequest("complete", $"complete:{runId}", body, RunId: runId), null);
    }

    private static async Task<IResult> Compare(JsonElement root, SignedInstance instance, SyncCompare compare, CancellationToken cancellationToken) =>
        Number(root, "revision") is not { } revision ? Invalid("revision")
        : Number(root, "count") is not { } count ? Invalid("count")
        : Hex(root, "total") is not { Length: 64 } total ? Invalid("total")
        : Partial(root) is not { } partial ? Invalid("partial")
        : await compare.CompareAsync(instance.InstanceId, revision, count, total, partial, cancellationToken);

    private static async Task<IResult> CompareItems(JsonElement root, SignedInstance instance, SyncCompare compare, CancellationToken cancellationToken)
    {
        if (Number(root, "revision") is not { } revision) return Invalid("revision");
        if (!root.TryGetProperty("groups", out var groups) || groups.ValueKind != JsonValueKind.Array || groups.GetArrayLength() is 0 or > MaxGroups) return Invalid("groups");
        var names = groups.EnumerateArray().Select(group => Hex(group)).ToArray();
        return names.All(name => name is { Length: 2 }) ? await compare.ItemsAsync(instance.InstanceId, revision, names!, cancellationToken) : Invalid("groups");
    }

    private static string? Hex(JsonElement parent, string name) => parent.TryGetProperty(name, out var value) ? Hex(value) : null;

    /// <summary>Małe litery i cyfry szesnastkowe, takie jak w sumach i copyId.</summary>
    private static string? Hex(JsonElement value) => value.ValueKind == JsonValueKind.String && value.GetString()!.All(char.IsAsciiHexDigitLower) ? value.GetString() : null;

    /// <summary>Pole nieobowiązkowe. Null oznacza złą wartość.</summary>
    private static bool? Partial(JsonElement root) =>
        !root.TryGetProperty("partial", out var value) || value.ValueKind == JsonValueKind.False ? false : value.ValueKind == JsonValueKind.True ? true : null;

    private static ApiError Invalid(string field) => new(422, "invalid_data", "Brak pola albo ma złą wartość.", field);

    private static long? Number(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out var number) && number >= 0 ? number : null;

    private static Guid? Uuid(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
        && value.TryGetGuid(out var id) ? id : null;
}
