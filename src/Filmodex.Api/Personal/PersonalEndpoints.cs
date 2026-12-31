using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Movies;
using Filmodex.Api.Requests;

namespace Filmodex.Api.Personal;

public sealed record LinkCodeRequest(string? Code);
/// <param name="Parts">Części z listy odcinków. Null: cały tytuł.</param>
public sealed record WatchedRequest(Guid MediaId, bool Watched, string[]? Parts);
public sealed record VisibilityRequest(string? Visibility);
public sealed record FavoriteChange(Guid MediaId, Guid InstanceId, bool Favorite);
public sealed record RatingRequest(Guid MediaId, int? Value);

/// <summary>
/// Własne powiązania, historia, ulubione i oceny. Każdy endpoint działa tylko na danych zalogowanego, także gdy jest administratorem.
/// Zmieniany tytuł jest w treści żądania, a nie w adresie, żeby nie trafił do logów WWW.
/// </summary>
public static class PersonalEndpoints
{
    private const int MaxParts = 3000;
    private static readonly TimeSpan CodeWindow = TimeSpan.FromMinutes(15);

    public static void MapPersonal(this IEndpointRouteBuilder app)
    {
        var links = app.MapGroup("/api/account/links");
        links.MapGet("", async (ClaimsPrincipal user, AccountLinks accounts, CancellationToken cancellationToken) =>
            new { servers = await accounts.OverviewAsync(user.Id(), cancellationToken) });
        // Najpierw nazwa serwera do potwierdzenia, a dopiero drugie żądanie łączy.
        links.MapPost("/check", (LinkCodeRequest request, HttpContext context, ClaimsPrincipal user, AccountLinks accounts, RateLimiter limiter, CancellationToken cancellationToken) =>
            GuessAsync(context, $"link-code:{user.Id()}", limiter, async () => await accounts.CheckAsync(user.Id(), request.Code, cancellationToken) is { } server
                ? (true, Results.Ok(new { instanceId = server.InstanceId, name = server.Name, linked = server.Linked })) : (false, WrongCode), cancellationToken));
        links.MapPost("", (LinkCodeRequest request, HttpContext context, ClaimsPrincipal user, AccountLinks accounts, RateLimiter limiter, CancellationToken cancellationToken) =>
            GuessAsync(context, $"link-code:{user.Id()}", limiter, async () =>
            {
                var (linked, error) = await accounts.LinkAsync(user.Id(), request.Code, cancellationToken);
                return linked ? (true, Results.NoContent()) : (false, error ?? WrongCode);
            }, cancellationToken));
        links.MapGet("/{linkId:guid}/titles", async Task<IResult> (Guid linkId, ClaimsPrincipal user, AccountLinks accounts, CancellationToken cancellationToken) =>
            await accounts.CountOwnedAsync(user.Id(), linkId, cancellationToken) is { } titles ? Results.Ok(new { titles }) : NoLink);
        links.MapPost("/{linkId:guid}/notice", async (Guid linkId, ClaimsPrincipal user, AccountLinks accounts, CancellationToken cancellationToken) =>
        {
            await accounts.CloseNoticeAsync(user.Id(), linkId, cancellationToken);
            return Results.NoContent();
        });
        links.MapDelete("/{linkId:guid}", async (Guid linkId, ClaimsPrincipal user, AccountLinks accounts, CancellationToken cancellationToken) =>
        {
            await accounts.EndByPersonAsync(user.Id(), linkId, cancellationToken);
            return Results.NoContent();
        });
        links.MapDelete("/{linkId:guid}/history", async Task<IResult> (Guid linkId, ClaimsPrincipal user, AccountLinks accounts, CancellationToken cancellationToken) =>
            await accounts.DisownAsync(user.Id(), linkId, cancellationToken) ? Results.NoContent() : NoLink);

        var history = app.MapGroup("/api/history");
        history.MapGet("", ListAsync).AddEndpointFilter(MovieFilter.RefuseWrong);
        history.MapPut("", async Task<IResult> (WatchedRequest request, ClaimsPrincipal user, WatchHistory watch, MovieSearch search, CancellationToken cancellationToken) =>
        {
            if (request.Parts is { Length: 0 or > MaxParts }) return new ApiError(422, "invalid_data", "Zła lista odcinków.", "parts");
            if (request.Watched)
            {
                if (!await search.ExistsAsync(request.MediaId, cancellationToken) || await watch.MarkAsync(user.Id(), request.MediaId, request.Parts, cancellationToken) == 0) return NoTitle;
            }
            // Wpis można usunąć także wtedy, gdy tytuł zniknął z katalogu.
            else await watch.UnmarkAsync(user.Id(), request.MediaId, request.Parts, cancellationToken);
            return Results.NoContent();
        });
        history.MapDelete("", async (ClaimsPrincipal user, WatchHistory watch, CancellationToken cancellationToken) =>
        {
            await watch.ClearAsync(user.Id(), cancellationToken);
            return Results.NoContent();
        });
        history.MapGet("/visibility", async (ClaimsPrincipal user, WatchHistory watch, CancellationToken cancellationToken) =>
            new { visibility = await watch.VisibilityAsync(user.Id(), cancellationToken) });
        history.MapPut("/visibility", async Task<IResult> (VisibilityRequest request, ClaimsPrincipal user, WatchHistory watch, CancellationToken cancellationToken) =>
        {
            if (request.Visibility is not ("me" or "friends" or "everyone")) return new ApiError(422, "invalid_data", "Nieznane ustawienie.", "visibility");
            await watch.SetVisibilityAsync(user.Id(), request.Visibility, cancellationToken);
            return Results.NoContent();
        });

        app.MapPut("/api/favorites", async Task<IResult> (FavoriteChange change, ClaimsPrincipal user, Favorites favorites, CancellationToken cancellationToken) =>
            await favorites.AskAsync(user.Id(), change.InstanceId, change.MediaId, change.Favorite, cancellationToken)
                ? Results.Accepted() : new ApiError(409, "not_linked", "Na tym serwerze nie masz połączonego konta albo nie ma tam tego tytułu."));
        app.MapPut("/api/ratings", async Task<IResult> (RatingRequest request, ClaimsPrincipal user, CommunityRatings ratings, MovieSearch search, CancellationToken cancellationToken) =>
        {
            if (request.Value is < 1 or > 10) return new ApiError(422, "invalid_data", "Ocena musi być od 1 do 10.", "value");
            if (request.Value is not null && !await search.ExistsAsync(request.MediaId, cancellationToken)) return NoTitle;
            await ratings.SaveAsync(user.Id(), request.MediaId, request.Value, cancellationToken);
            return Results.NoContent();
        });
        app.MapGet("/api/movies/{mediaId:guid}/mine", MineAsync);
    }

    private static readonly ApiError WrongCode = new(422, "invalid_link_code", "Kod jest nieprawidłowy, zużyty albo wygasł.");
    private static readonly ApiError NoLink = new(404, "not_found", "Nie ma takiego powiązania.");
    private static readonly ApiError NoTitle = new(404, "not_found", "Nie ma takiego tytułu.");

    /// <summary>Najwyżej 5 błędnych prób na 15 minut. Próbę liczymy przed sprawdzeniem, żeby równoczesne żądania nie ominęły limitu, a udaną oddajemy.</summary>
    public static async Task<IResult> GuessAsync(HttpContext context, string key, RateLimiter limiter, Func<Task<(bool Right, IResult Result)>> check, CancellationToken cancellationToken)
    {
        if (await limiter.HitAsync(key, 5, CodeWindow, cancellationToken) is { } wait) return ApiError.TooManyRequests(context, wait);
        var (right, result) = await check();
        if (right) await limiter.ReturnAsync(key, cancellationToken);
        return result;
    }

    /// <summary>„Moja historia”: ostatnio oglądane na początku, a tytuły bez znanej daty na końcu.</summary>
    private static async Task<object> ListAsync(
        MovieFilter filter, ClaimsPrincipal user, WatchHistory history, TileMarks marks, MovieSearch search, CancellationToken cancellationToken, bool started = false)
    {
        var states = (await history.TitlesAsync(user.Id(), null, cancellationToken)).Where(state => !started || state.InProgress).ToList();
        var (total, movies) = await search.FindAsync(user.Id(), filter, [.. states.Select(state => state.MediaId)], cancellationToken);
        var mine = await marks.ReadAsync(user.Id(), movies.Select(movie => movie.MediaId), RequestEndpoints.Managed(user), cancellationToken);
        return new
        {
            total, page = filter.Page, pageSize = MovieSearch.PageSize,
            entries = movies.Where(movie => mine.History.ContainsKey(movie.MediaId)).Select(movie => new { movie = MovieEndpoints.Tile(movie, mine), history = Title(mine.History[movie.MediaId]) }),
        };
    }

    private static object? Title(TitleState? state) => state is null ? null : new
    {
        watched = state.IsWatched, inProgress = state.InProgress, episodes = state.Watched, total = state.Total, listed = state.Listed, percent = state.Percent, playedAt = state.PlayedAt, lastAt = state.LastAt,
    };

    /// <summary>Wszystko, co przy tytule zależy od tej osoby, razem z oceną i liczbą osób, które zmieniają się po kliknięciu.</summary>
    private static async Task<IResult> MineAsync(
        Guid mediaId, ClaimsPrincipal user, WatchHistory history, Favorites favorites, AccountLinks accounts, MovieSearch search, TileMarks marks, CancellationToken cancellationToken)
    {
        if (!await search.ExistsAsync(mediaId, cancellationToken)) return NoTitle;
        var id = user.Id();
        var states = history.TitlesAsync(id, [mediaId], cancellationToken);
        var parts = history.PartsAsync(id, mediaId, cancellationToken);
        var people = history.PeopleAsync(id, mediaId, cancellationToken);
        var hearts = favorites.HeartsAsync(id, mediaId, cancellationToken);
        var linked = accounts.LinkedServersAsync(id, cancellationToken);
        var community = search.CommunityAsync(mediaId, cancellationToken);
        var asked = marks.ReadAsync(id, [mediaId], RequestEndpoints.Managed(user), cancellationToken);
        await Task.WhenAll(states, parts, people, hearts, linked, community, asked);
        return Results.Ok(new
        {
            history = Title((await states).FirstOrDefault()),
            parts = await parts,
            linkedServers = await linked,
            hearts = await hearts,
            rating = (await asked).Rating(mediaId),
            community = await community,
            // Czy pokazać przycisk prośby, wie strona, bo zna serwery tej osoby.
            ask = (await asked).Ask(mediaId),
            wanted = (await asked).People(mediaId),
            people = new { count = (await people).Count, names = (await people).Shared.Select(person => person.Value), ids = (await people).Shared.Select(person => person.Key) },
        });
    }
}
