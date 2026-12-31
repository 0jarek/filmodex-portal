using System.Globalization;
using System.Text.Json;
using Filmodex.Api.Http;
using Filmodex.Api.Personal;
using Microsoft.AspNetCore.Http.Features;

namespace Filmodex.Api.Plugin;

/// <summary>Powiązania, historia i ulubione z API pluginu. Wszystko dotyczy tylko serwera, który podpisał żądanie.</summary>
public static class LinkEndpoints
{
    private const int MaxItems = 1000;
    private const int MaxResults = 100;
    private const int LongestWait = 45;
    private static readonly TimeSpan ClockDifference = TimeSpan.FromMinutes(5);

    public static void MapLinks(this RouteGroupBuilder api)
    {
        var signed = api.MapGroup("").WithMetadata(new RequiresSignature());
        signed.MapPost("/links/codes", async Task<IResult> (HttpContext context, AccountLinks links) =>
            await links.CreateCodeAsync(Instance(context), context.RequestAborted) is var (linkId, code, expiresAt)
                ? Results.Json(new { linkId, code, expiresAt }, statusCode: StatusCodes.Status201Created)
                : new ApiError(429, "too_many_codes", "Za dużo kodów czeka na wpisanie."));
        signed.MapGet("/links/{linkId:guid}", async Task<IResult> (HttpContext context, Guid linkId, AccountLinks links) =>
            await links.FindAsync(Instance(context), linkId, context.RequestAborted) is var (state, accountName) ? Results.Ok(new { state, accountName }) : AccountLinks.UnknownLink);
        signed.MapPut("/links/{linkId:guid}", async Task<IResult> (HttpContext context, Guid linkId, AccountLinks links) =>
        {
            if (Body(context) is not { } root || !root.TryGetProperty("accountRef", out var value) || value.ValueKind != JsonValueKind.String || !value.TryGetGuid(out var account))
                return Invalid("accountRef");
            if (await links.LinkByServerAsync(Instance(context), linkId, account, context.RequestAborted) is { } error) return error;
            return await links.FindAsync(Instance(context), linkId, context.RequestAborted) is var (state, accountName) ? Results.Ok(new { state, accountName }) : AccountLinks.UnknownLink;
        });
        signed.MapDelete("/links/{linkId:guid}", async (HttpContext context, Guid linkId, AccountLinks links) =>
        {
            await links.EndByServerAsync(Instance(context), linkId, context.RequestAborted);
            return Results.NoContent();
        });
        signed.MapGet("/accounts", async (HttpContext context, AccountLinks links) => new { accounts = await links.AccountsAsync(Instance(context), context.RequestAborted) });

        signed.MapPost("/links/{linkId:guid}/history", async Task<IResult> (HttpContext context, Guid linkId, WatchHistory history, TimeProvider clock) =>
        {
            var latest = clock.GetUtcNow().UtcDateTime + ClockDifference;
            var (revision, items, error) = Batch(context, item => Watch(item, latest));
            if (error is not null) return error;
            var (result, refused) = await OrBusy(() => history.SaveAsync(Instance(context), linkId, revision, items, context.RequestAborted));
            return refused ?? Results.Ok(result);
        });
        signed.MapPost("/links/{linkId:guid}/favorites", async Task<IResult> (HttpContext context, Guid linkId, Favorites favorites) =>
        {
            var (revision, items, error) = Batch(context, item => Flag(item, "favorite") is { } favorite ? new FavoriteItem(CopyId(item)!, favorite) : null);
            if (error is not null) return error;
            var (result, refused) = await OrBusy(() => favorites.SaveAsync(Instance(context), linkId, revision, items, context.RequestAborted));
            return refused ?? Results.Ok(result);
        });
        signed.MapGet("/favorites/requests", async (HttpContext context, Favorites favorites, IHostApplicationLifetime life, int? wait) =>
        {
            // Zamykana replika odpowiada od razu pustą listą, a plugin pyta drugą.
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, life.ApplicationStopping);
            List<FavoriteWish> requests = [];
            try
            {
                requests = await favorites.WaitAsync(Instance(context), TimeSpan.FromSeconds(Math.Clamp(wait ?? 0, 0, LongestWait)), stop.Token);
            }
            catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
            {
            }

            return new { requests };
        });
        signed.MapPost("/favorites/results", async Task<IResult> (HttpContext context, Favorites favorites) =>
        {
            if (Body(context) is not { } root || !root.TryGetProperty("results", out var list) || list.ValueKind != JsonValueKind.Array) return Invalid("results");
            if (list.GetArrayLength() > MaxResults) return TooMany(MaxResults);
            List<FavoriteResult> results = [];
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("requestId", out var id) || id.ValueKind != JsonValueKind.String || !id.TryGetGuid(out var requestId)
                    || !item.TryGetProperty("result", out var word) || word.ValueKind != JsonValueKind.String || !Favorites.Results.Contains(word.GetString()))
                    return Invalid("results");
                results.Add(new FavoriteResult(requestId, word.GetString()!));
            }

            await favorites.FinishAsync(Instance(context), results, context.RequestAborted);
            return Results.NoContent();
        });
    }

    private static Guid Instance(HttpContext context) => context.Features.GetRequiredFeature<SignedInstance>().InstanceId;

    private static JsonElement? Body(HttpContext context)
    {
        try
        {
            using var document = JsonDocument.Parse(context.Features.GetRequiredFeature<SignedInstance>().Body);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Zły zapis całej partii odrzuca ją w całości. Plugin nigdy takiej nie wysyła, więc to błąd programu, a nie danych.</summary>
    private static (long Revision, List<T> Items, ApiError? Error) Batch<T>(HttpContext context, Func<JsonElement, T?> read) where T : class
    {
        if (Body(context) is not { } root) return (0, [], new ApiError(400, "invalid_json", "Treść żądania nie jest poprawnym JSON-em."));
        if (!root.TryGetProperty("revision", out var number) || number.ValueKind != JsonValueKind.Number || !number.TryGetInt64(out var revision) || revision < 0) return (0, [], Invalid("revision"));
        if (!root.TryGetProperty("items", out var list) || list.ValueKind != JsonValueKind.Array) return (0, [], Invalid("items"));
        if (list.GetArrayLength() > MaxItems) return (0, [], TooMany(MaxItems));
        List<T> items = [];
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || CopyId(item) is null || read(item) is not { } value) return (0, [], Invalid("items"));
            items.Add(value);
        }

        return (revision, items, null);
    }

    private static WatchItem? Watch(JsonElement item, DateTime latest)
    {
        if (item.TryGetProperty("watched", out var given) && given.ValueKind is not (JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null)) return null;
        var kind = item.TryGetProperty("dateKind", out var word) && word.ValueKind == JsonValueKind.String ? word.GetString() : null;
        int? progress = null;
        if (item.TryGetProperty("progressPercent", out var percent) && percent.ValueKind != JsonValueKind.Null)
        {
            if (percent.ValueKind != JsonValueKind.Number || !percent.TryGetInt32(out var whole) || whole is < 1 or > 99) return null;
            progress = whole;
        }

        return new WatchItem(CopyId(item)!, Flag(item, "watched"), Date(item, "watchedAt", latest), kind is "played" or "marked" ? kind : "unknown",
            progress, progress is null ? null : Date(item, "progressAt", latest));
    }

    /// <summary>Data z przyszłości i nieczytelna znikają, a reszta pozycji zostaje.</summary>
    private static DateTime? Date(JsonElement item, string name, DateTime latest) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
        && DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
        && date.UtcDateTime is { Year: >= 1970 } moment && moment <= latest ? moment : null;

    private static bool? Flag(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) ? value.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;

    private static string? CopyId(JsonElement item) =>
        item.TryGetProperty("copyId", out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: 64 } id && id.All(char.IsAsciiHexDigitLower) ? id : null;

    /// <summary>Długi import trzyma blokadę serwera. Plugin ponowi partię sam.</summary>
    private static async Task<(IntakeResult?, ApiError?)> OrBusy(Func<Task<(IntakeResult?, ApiError?)>> save)
    {
        try
        {
            return await save();
        }
        catch (Npgsql.PostgresException exception) when (exception.SqlState is Npgsql.PostgresErrorCodes.LockNotAvailable or Npgsql.PostgresErrorCodes.DeadlockDetected)
        {
            return (null, new ApiError(503, "busy", "Trwa import. Spróbuj ponownie za chwilę."));
        }
    }

    private static ApiError Invalid(string field) => new(422, "invalid_data", "Brak pola albo ma złą wartość.", field);
    private static ApiError TooMany(int limit) => new(413, "too_many_items", $"Partia może mieć najwyżej {limit} pozycji.");
}
