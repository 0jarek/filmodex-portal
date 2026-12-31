using Filmodex.Api.Covers;
using Filmodex.Api.Http;
using Filmodex.Api.Movies;
using Filmodex.Api.Personal;
using Microsoft.AspNetCore.Http.Features;

namespace Filmodex.Api.Plugin;

public sealed record RegisterRequest(
    string? RegistrationCode, string? Name, string? JellyfinVersion, string? PluginVersion, int? ContractVersion);

public static class PluginEndpoints
{
    private const int ContractVersion = 1;

    public static void MapPluginApi(this IEndpointRouteBuilder app)
    {
        // Plugin nie ma sesji użytkownika. Wszystko poza /register pilnuje podpis.
        var api = app.MapGroup("/api/plugin/v1").AllowAnonymous();
        api.MapPost("/register", RegisterAsync);
        api.MapGet("/status", GetStatusAsync).WithMetadata(new RequiresSignature(AnyStatus: true));
        api.MapPost("/secret/rotate", RotateAsync).WithMetadata(new RequiresSignature());
        api.MapSync();
        api.MapCoverUpload();
        api.MapLinks();
        api.MapFallback(() => new ApiError(404, "not_found", "Nie ma takiego adresu."));
    }

    private static async Task<IResult> RegisterAsync(HttpContext context, RateLimiter limiter, InstanceStore instances)
    {
        var client = RateLimiter.ClientKey(context);
        if (await limiter.HitAsync("register:" + client, 10, TimeSpan.FromMinutes(15), context.RequestAborted) is { } wait)
            return ApiError.TooManyRequests(context, wait);

        var (request, error) = await RequestBody.ReadJsonAsync<RegisterRequest>(context, 16 * 1024);
        if (error is not null) return error;
        if (request!.ContractVersion != ContractVersion)
            return new ApiError(400, "unsupported_contract", $"Portal obsługuje kontrakt w wersji {ContractVersion}.");

        List<string> invalid = [];
        var code = Text(request.RegistrationCode, 100, "registrationCode", invalid);
        var name = Text(request.Name, 100, "name", invalid);
        var jellyfin = Text(request.JellyfinVersion, 50, "jellyfinVersion", invalid);
        var plugin = Text(request.PluginVersion, 50, "pluginVersion", invalid);
        if (invalid.Count > 0)
            return new ApiError(422, "invalid_data", "Brak pola albo ma złą wartość.", [.. invalid]);

        return await instances.RegisterAsync(code, name, jellyfin, plugin, context.RequestAborted) is { } result
            ? Results.Json(result, statusCode: StatusCodes.Status201Created)
            : new ApiError(422, "invalid_registration_code", "Kod jest nieprawidłowy, zużyty albo wygasł.");
    }

    /// <summary>Plugin wysyła seriale tylko wtedy, gdy portal poda oba ich typy. Starszy plugin pomija to pole.</summary>
    private static readonly string[] ItemTypes = ["movie", "series", "episode"];

    private static async Task<object> GetStatusAsync(
        HttpContext context, TimeProvider clock, SyncIntake intake, ImportSettings settings, CoverStore covers, InstanceStore instances, RefreshService refresh, FirstImport firstImport, AccountLinks links, FullSyncRequests fullSync)
    {
        var instance = context.Features.GetRequiredFeature<SignedInstance>();
        await instances.SaveVersionsAsync(instance.InstanceId, Version(context, "X-Jellyfin-Version"), Version(context, "X-Plugin-Version"), context.RequestAborted);
        var initialization = await firstImport.ReadAsync(instance.InstanceId, context.RequestAborted);
        var isReady = instance.Status == "active" && initialization.IsComplete;
        var answer = new Dictionary<string, object?>
        {
            ["status"] = instance.Status,
            ["contractVersion"] = ContractVersion,
            ["serverTime"] = clock.GetUtcNow().UtcDateTime,
            ["lastRevision"] = await intake.LastRevisionAsync(instance.InstanceId, context.RequestAborted),
            ["itemTypes"] = ItemTypes,
            ["initialization"] = initialization.Name,
            // Porównanie sumami. Plugin dodaje sumy już do pierwszego importu, więc pole jest zawsze.
            ["compare"] = true,
            ["fields"] = await settings.FieldsAsync(context.RequestAborted),
            // Nieaktywna instancja i tak nie może wysłać okładki.
            ["missingCovers"] = instance.Status == "active"
                ? await covers.MissingAsync(instance.InstanceId, context.RequestAborted) : [],
            // Prośby o odświeżenie czekają na koniec pierwszego importu.
            ["refreshCopies"] = isReady ? await refresh.TakeAsync(instance.InstanceId, context.RequestAborted) : [],
        };
        // Pełne listy czynnych powiązań. Czego na nich nie ma, to plugin rozłącza, więc przed końcem importu nie ma całych pól.
        if (isReady)
        {
            var linked = await links.ActiveAsync(instance.InstanceId, context.RequestAborted);
            answer["history"] = new { links = linked.Select(link => new { linkId = link.LinkId, lastRevision = link.HistoryRevision }) };
            if (await fullSync.TakeAsync(instance.InstanceId, context.RequestAborted) is { } request) answer["fullSync"] = request;
            answer["favorites"] = new { links = linked.Select(link => new { linkId = link.LinkId, lastRevision = link.FavoritesRevision }) };
        }

        return answer;
    }

    /// <summary>Wersja z nagłówka, tylko do wyświetlania, bo podpis jej nie obejmuje. Zły lub brakujący nagłówek zostawia poprzednią.</summary>
    private static string? Version(HttpContext context, string header) =>
        context.Request.Headers[header] is [{ Length: >= 1 and <= 32 } value]
        && value.All(sign => char.IsAsciiLetterOrDigit(sign) || sign is '.' or '-' or '+') ? value : null;

    private static async Task<IResult> RotateAsync(HttpContext context, InstanceStore instances)
    {
        var instance = context.Features.GetRequiredFeature<SignedInstance>();
        return await instances.RotateAsync(instance.InstanceId, instance.Secret, context.RequestAborted) is { } secret
            ? Results.Ok(new { secret })
            : new ApiError(401, "invalid_signature", "Podpis jest nieprawidłowy.");
    }

    private static string Text(string? value, int maxLength, string field, List<string> invalid)
    {
        var text = value?.Trim() ?? "";
        if (text.Length == 0 || text.Length > maxLength || text.Any(char.IsControl)) invalid.Add(field);
        return text;
    }
}
