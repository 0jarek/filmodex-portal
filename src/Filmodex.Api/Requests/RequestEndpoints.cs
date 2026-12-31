using System.Security.Claims;
using System.Security.Cryptography;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Microsoft.Net.Http.Headers;

namespace Filmodex.Api.Requests;

/// <summary>Jedno z pól: wklejony link, tytuł z katalogu albo numer filmu z TMDB (brakująca część kolekcji).</summary>
public sealed record TitleCheck(string? Link, Guid? MediaId, int? Movie);
/// <param name="Type">Tylko gdy portal nie wie, czy to film.</param>
/// <param name="Seasons">Puste: cały tytuł.</param>
public sealed record NewRequest(Guid AskedId, Guid InstanceId, string? Type, int[]? Seasons);
public sealed record RequestDecision(string? State, string? Reason);
public sealed record RequestLimit(int MaxOpen);

public static class RequestEndpoints
{
    public static void MapRequests(this IEndpointRouteBuilder app)
    {
        var requests = app.MapGroup("/api/requests");
        requests.MapGet("", (ClaimsPrincipal user, TitleRequests all, CancellationToken cancellationToken, string? lang = null) => all.ListMineAsync(user.Id(), lang, cancellationToken));
        requests.MapPost("/check", async Task<IResult> (TitleCheck check, ClaimsPrincipal user, AskedTitles titles, TitleRequests all, CancellationToken cancellationToken, string? lang = null) =>
        {
            TitleLink? link;
            if (check.MediaId is { } mediaId)
            {
                if ((link = await titles.OfMediaAsync(mediaId, cancellationToken)) is null) return new ApiError(422, "title_without_id", "Tego tytułu nie da się wskazać, bo nie ma numeru z TMDB ani IMDb.");
            }
            else if ((link = check.Movie is > 0 and { } movie ? TitleLink.Tmdb("movie", movie) : TitleLinks.Read(check.Link)) is null)
                return new ApiError(422, "invalid_title_link", "To nie jest link do filmu ani serialu w TMDB lub IMDb.", "link");
            return await CardAsync(user.Id(), await titles.OpenAsync(user.Id(), link, cancellationToken), link.Season, lang, titles, all, cancellationToken);
        });
        requests.MapGet("/titles/{askedId:guid}", (Guid askedId, ClaimsPrincipal user, AskedTitles titles, TitleRequests all, CancellationToken cancellationToken, string? lang = null) =>
            CardAsync(user.Id(), askedId, null, lang, titles, all, cancellationToken));
        requests.MapPost("", async Task<IResult> (NewRequest request, HttpContext context, ClaimsPrincipal user, TitleRequests all, AskedTitles titles, RateLimiter limiter, CancellationToken cancellationToken) =>
        {
            if (request.Seasons is { Length: > 100 }) return TitleRequests.Invalid("seasons");
            // Prosić i wycofywać można dowolnie, ale nie w kółko, bo każda prośba to powiadomienie dla administratora.
            if (await limiter.HitAsync($"requests:{user.Id()}", 60, TimeSpan.FromHours(1), cancellationToken) is { } wait) return ApiError.TooManyRequests(context, wait);
            // Prośba dodaje tytuł do katalogu i wycofanie go nie usuwa. Tytuły, które już są, limitu nie zużywają.
            if (await titles.IsNewAsync(request.AskedId, request.Type, cancellationToken)
                && await limiter.HitAsync($"new-titles:{user.Id()}", AskedTitles.NewPerDay, TimeSpan.FromDays(1), cancellationToken) is not null)
                return new ApiError(429, "too_many_new_titles", $"W ciągu doby można dodać do katalogu najwyżej {AskedTitles.NewPerDay} nowych tytułów.");
            var (requestId, error) = await all.AskAsync(user.Id(), request.AskedId, request.InstanceId, request.Type, request.Seasons ?? [], cancellationToken);
            if (error is not null) return error;
            await titles.AddToCatalogAsync(request.AskedId, cancellationToken);
            return Results.Ok(new { requestId });
        });
        requests.MapPost("/{requestId:guid}/people", async Task<IResult> (Guid requestId, ClaimsPrincipal user, TitleRequests all, CancellationToken cancellationToken) =>
            await all.JoinAsync(user.Id(), requestId, cancellationToken) is { } error ? error : Results.NoContent());
        requests.MapDelete("/{requestId:guid}", async (Guid requestId, ClaimsPrincipal user, TitleRequests all, CancellationToken cancellationToken) =>
        {
            await all.LeaveAsync(user.Id(), requestId, cancellationToken);
            return Results.NoContent();
        });
        requests.MapGet("/posters/{askedId:guid}", async Task<IResult> (HttpContext context, Guid askedId, AskedTitles titles) =>
        {
            if (await titles.PosterAsync(askedId, context.RequestAborted) is not { } poster) return new ApiError(404, "not_found", "Nie ma takiego plakatu.");
            context.Response.Headers.CacheControl = "private, no-cache";
            return Results.Bytes(poster, "image/webp", entityTag: new EntityTagHeaderValue($"\"{Convert.ToHexStringLower(SHA256.HashData(poster))}\""));
        }).WithMetadata(new LoadAttribute(Load.Cover));

        var admin = app.MapGroup("/api/admin/requests").RequireAuthorization(SessionAuthentication.ManageInstances);
        admin.MapGet("", async Task<IResult> (ClaimsPrincipal user, TitleRequests all, CancellationToken cancellationToken, string state = "new", Guid? server = null, Guid? media = null, int page = 1, string? lang = null) =>
        {
            if (!TitleRequests.States.Contains(state)) return new ApiError(400, "invalid_filter", "Nieznany filtr.", "state");
            // Cudzy serwer wygląda tak samo jak pusty.
            Guid[]? servers = server is { } one ? user.Manages(one) ? [one] : [] : Managed(user);
            return Results.Ok(await all.ListAsync(user.Id(), servers, state, media, page, lang, cancellationToken));
        });
        admin.MapPut("/{requestId:guid}", async Task<IResult> (Guid requestId, RequestDecision decision, ClaimsPrincipal user, TitleRequests all, CancellationToken cancellationToken) =>
        {
            if (await all.ServerAsync(requestId, cancellationToken) is not { } server || !user.Manages(server)) return new ApiError(404, "not_found", "Nie ma takiej prośby.");
            if (decision.State is not ("accepted" or "rejected")) return TitleRequests.Invalid("state");
            // Zwykły tekst w jednym wierszu.
            var reason = string.Join(' ', string.Concat((decision.Reason ?? "").Select(character => char.IsControl(character) ? ' ' : character)).Split(' ', StringSplitOptions.RemoveEmptyEntries));
            if (decision.State == "rejected" && reason.Length is 0 or > TitleRequests.MaxReason) return TitleRequests.Invalid("reason");
            return await all.DecideAsync(requestId, decision.State, decision.State == "rejected" ? reason : null, cancellationToken) is { } error ? error : Results.NoContent();
        });
        var limit = admin.MapGroup("/settings").RequireAuthorization(SessionAuthentication.MainAdmin);
        limit.MapGet("", async (TitleRequests all, CancellationToken cancellationToken) => new RequestLimit(await all.LimitAsync(cancellationToken)));
        limit.MapPut("", async Task<IResult> (RequestLimit request, TitleRequests all, CancellationToken cancellationToken) =>
        {
            if (request.MaxOpen is < 1 or > 100) return TitleRequests.Invalid("maxOpen");
            await all.SetLimitAsync(request.MaxOpen, cancellationToken);
            return Results.NoContent();
        });
    }

    /// <summary>Null: wszystkie serwery.</summary>
    public static Guid[]? Managed(ClaimsPrincipal user) => user.IsMainAdmin() ? null : user.OwnInstances();

    private static async Task<IResult> CardAsync(Guid viewer, Guid askedId, int? season, string? lang, AskedTitles titles, TitleRequests all, CancellationToken cancellationToken)
    {
        if (await titles.FindAsync(viewer, askedId, lang, cancellationToken) is not { } title) return new ApiError(404, "not_found", "Nie ma takiego tytułu.");
        if (title.Status == "unknown") return new ApiError(404, "title_unknown", "TMDB nie zna tego tytułu.");
        return Results.Ok(new
        {
            title, season, open = await all.OpenAsync(viewer, title.AskedId, cancellationToken),
            left = Math.Max(0, await all.LimitAsync(cancellationToken) - await all.OpenCountAsync(viewer, cancellationToken)),
        });
    }
}
