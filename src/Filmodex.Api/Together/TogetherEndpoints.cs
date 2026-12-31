using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Personal;

namespace Filmodex.Api.Together;

public sealed record FindableRequest(bool Enabled);
public sealed record FindRequest(string? Name);
public sealed record PersonRequest(Guid PersonId);
public sealed record AnswerRequest(Guid PersonId, bool Accept);
public sealed record ShareRequest(Guid PersonId, bool Allowed);
public sealed record FriendCodeRequest(string? Code);
public sealed record GroupNameRequest(Guid GroupId, string? Name);
public sealed record GroupRequest(Guid GroupId);
public sealed record GroupPersonRequest(Guid GroupId, Guid PersonId);
public sealed record GroupAnswerRequest(Guid GroupId, bool Accept);
public sealed record GroupShareRequest(Guid GroupId, bool Allowed);
public sealed record VoteReadRequest(Guid VoteId, string? Lang);
public sealed record BallotRequest(Guid VoteId, Guid MediaId, string? Choice);
public sealed record DoneRequest(Guid VoteId, bool Done);

/// <summary>
/// Znajomi, grupy, wspólny wybór i głosowania. Nie ma tu żadnego wyjątku dla administratorów.
/// Numery osób, grup i głosowań są zawsze w treści żądania, także przy odczycie, żeby nie trafiły do logów WWW.
/// </summary>
public static class TogetherEndpoints
{
    private static readonly TimeSpan Day = TimeSpan.FromDays(1), CodeWindow = TimeSpan.FromMinutes(15);

    public static void MapTogether(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/together", async (ClaimsPrincipal user, Friends friends, Groups groups, CancellationToken cancellationToken) =>
        {
            var (own, invitations) = await groups.ListAsync(user.Id(), cancellationToken);
            return new { people = await friends.ReadAsync(user.Id(), cancellationToken), groups = own, invitations };
        });
        app.MapPut("/api/together/findable", async (FindableRequest request, ClaimsPrincipal user, Friends friends, CancellationToken cancellationToken) =>
        {
            await friends.SetFindableAsync(user.Id(), request.Enabled, cancellationToken);
            return Results.NoContent();
        });
        app.MapPost("/api/together/titles", async (ChoiceRequest request, ClaimsPrincipal user, GroupChoice choice, CancellationToken cancellationToken) =>
        {
            var (found, error) = await choice.FindAsync(user.Id(), request, cancellationToken);
            return error is null ? Results.Ok(found) : error;
        });

        MapFriends(app.MapGroup("/api/friends"));
        MapGroups(app.MapGroup("/api/groups"));
        MapVotes(app.MapGroup("/api/votes"));
    }

    private static void MapFriends(RouteGroupBuilder friends)
    {
        friends.MapPost("/search", async Task<IResult> (FindRequest request, HttpContext context, ClaimsPrincipal user, Friends all, RateLimiter limiter, CancellationToken cancellationToken) =>
        {
            if (request.Name?.Trim() is not { Length: >= 2 and <= 50 } name) return new ApiError(422, "invalid_name", "Wpisz co najmniej 2 znaki nazwy.", "name");
            if (await limiter.HitAsync($"friend-search:{user.Id()}", 60, CodeWindow, cancellationToken) is { } wait) return ApiError.TooManyRequests(context, wait);
            return Results.Ok(new { people = await all.SearchAsync(user.Id(), name, cancellationToken) });
        });
        // Limit liczy też próby z numerem osoby, której nie ma, więc nie da się ich odgadywać.
        friends.MapPost("/invite", async Task<IResult> (PersonRequest request, HttpContext context, ClaimsPrincipal user, Friends all, RateLimiter limiter, CancellationToken cancellationToken) =>
            await limiter.HitAsync($"friend-invite:{user.Id()}", 20, Day, cancellationToken) is { } wait ? ApiError.TooManyRequests(context, wait) : Reply(await all.InviteAsync(user.Id(), request.PersonId, cancellationToken)));
        friends.MapPost("/answer", async (AnswerRequest request, ClaimsPrincipal user, Friends all, CancellationToken cancellationToken) => Reply(await all.AnswerAsync(user.Id(), request.PersonId, request.Accept, cancellationToken)));
        friends.MapPost("/withdraw", async (PersonRequest request, ClaimsPrincipal user, Friends all, CancellationToken cancellationToken) =>
        {
            await all.WithdrawAsync(user.Id(), request.PersonId, cancellationToken);
            return Results.NoContent();
        });
        friends.MapPost("/remove", async (PersonRequest request, ClaimsPrincipal user, Friends all, CancellationToken cancellationToken) =>
        {
            await all.RemoveAsync(user.Id(), request.PersonId, cancellationToken);
            return Results.NoContent();
        });
        friends.MapPut("/history", async (ShareRequest request, ClaimsPrincipal user, Friends all, CancellationToken cancellationToken) => Reply(await all.ShareAsync(user.Id(), request.PersonId, request.Allowed, cancellationToken)));
        friends.MapPost("/block", async (PersonRequest request, ClaimsPrincipal user, Friends all, CancellationToken cancellationToken) => Reply(await all.BlockAsync(user.Id(), request.PersonId, cancellationToken)));
        friends.MapPost("/unblock", async (PersonRequest request, ClaimsPrincipal user, Friends all, CancellationToken cancellationToken) =>
        {
            await all.UnblockAsync(user.Id(), request.PersonId, cancellationToken);
            return Results.NoContent();
        });

        friends.MapPost("/code", async Task<IResult> (HttpContext context, ClaimsPrincipal user, Friends all, RateLimiter limiter, CancellationToken cancellationToken) =>
            await limiter.HitAsync($"friend-codes:{user.Id()}", 30, Day, cancellationToken) is { } wait ? ApiError.TooManyRequests(context, wait)
                : await all.CreateCodeAsync(user.Id(), cancellationToken) is { } made ? Results.Ok(new { code = made.Code, expiresAt = made.ExpiresAt })
                : new ApiError(409, "too_many_codes", "Czeka już 10 kodów. Unieważnij je albo poczekaj, aż wygasną."));
        friends.MapDelete("/code", async (ClaimsPrincipal user, Friends all, CancellationToken cancellationToken) =>
        {
            await all.CancelCodesAsync(user.Id(), cancellationToken);
            return Results.NoContent();
        });
        // Najpierw nazwa do potwierdzenia, a dopiero drugie żądanie łączy. Tylko zły kod zużywa próbę.
        friends.MapPost("/code/check", (FriendCodeRequest request, HttpContext context, ClaimsPrincipal user, Friends all, RateLimiter limiter, CancellationToken cancellationToken) =>
            PersonalEndpoints.GuessAsync(context, $"friend-code:{user.Id()}", limiter, async () =>
            {
                var (name, error) = await all.CheckCodeAsync(user.Id(), request.Code, cancellationToken);
                return (error != Friends.WrongCode, error is null ? Results.Ok(new { name }) : error);
            }, cancellationToken));
        friends.MapPost("/code/use", (FriendCodeRequest request, HttpContext context, ClaimsPrincipal user, Friends all, RateLimiter limiter, CancellationToken cancellationToken) =>
            PersonalEndpoints.GuessAsync(context, $"friend-code:{user.Id()}", limiter, async () =>
            {
                var error = await all.UseCodeAsync(user.Id(), request.Code, cancellationToken);
                return (error != Friends.WrongCode, Reply(error));
            }, cancellationToken));
    }

    private static void MapGroups(RouteGroupBuilder groups)
    {
        groups.MapPost("", async Task<IResult> (GroupNameRequest request, HttpContext context, ClaimsPrincipal user, Groups all, RateLimiter limiter, CancellationToken cancellationToken) =>
        {
            if (await limiter.HitAsync($"group-create:{user.Id()}", 20, Day, cancellationToken) is { } wait) return ApiError.TooManyRequests(context, wait);
            var (groupId, error) = await all.CreateAsync(user.Id(), request.Name, cancellationToken);
            return error is null ? Results.Ok(new { groupId }) : error;
        });
        groups.MapPost("/read", async (GroupRequest request, ClaimsPrincipal user, Groups all, CancellationToken cancellationToken) =>
            await all.ReadAsync(user.Id(), request.GroupId, cancellationToken) is { } group ? Results.Ok(group) : Groups.NoGroup);
        groups.MapPut("/name", async (GroupNameRequest request, ClaimsPrincipal user, Groups all, CancellationToken cancellationToken) => Reply(await all.RenameAsync(user.Id(), request.GroupId, request.Name, cancellationToken)));
        groups.MapPost("/invite", async Task<IResult> (GroupPersonRequest request, HttpContext context, ClaimsPrincipal user, Groups all, RateLimiter limiter, CancellationToken cancellationToken) =>
            await limiter.HitAsync($"group-invite:{user.Id()}", 60, Day, cancellationToken) is { } wait ? ApiError.TooManyRequests(context, wait) : Reply(await all.InviteAsync(user.Id(), request.GroupId, request.PersonId, cancellationToken)));
        groups.MapPost("/withdraw", async (GroupPersonRequest request, ClaimsPrincipal user, Groups all, CancellationToken cancellationToken) => Reply(await all.WithdrawAsync(user.Id(), request.GroupId, request.PersonId, cancellationToken)));
        groups.MapPost("/answer", async (GroupAnswerRequest request, ClaimsPrincipal user, Groups all, CancellationToken cancellationToken) => Reply(await all.AnswerAsync(user.Id(), request.GroupId, request.Accept, cancellationToken)));
        groups.MapPost("/leave", async (GroupRequest request, ClaimsPrincipal user, Groups all, CancellationToken cancellationToken) => Reply(await all.LeaveAsync(user.Id(), request.GroupId, cancellationToken)));
        groups.MapPost("/remove", async (GroupPersonRequest request, ClaimsPrincipal user, Groups all, CancellationToken cancellationToken) => Reply(await all.RemoveAsync(user.Id(), request.GroupId, request.PersonId, cancellationToken)));
        groups.MapPut("/owner", async (GroupPersonRequest request, ClaimsPrincipal user, Groups all, CancellationToken cancellationToken) => Reply(await all.HandOverAsync(user.Id(), request.GroupId, request.PersonId, cancellationToken)));
        groups.MapPut("/history", async (GroupShareRequest request, ClaimsPrincipal user, Groups all, CancellationToken cancellationToken) => Reply(await all.ShareAsync(user.Id(), request.GroupId, request.Allowed, cancellationToken)));
    }

    private static void MapVotes(RouteGroupBuilder votes)
    {
        votes.MapPost("", async Task<IResult> (VoteRequest request, HttpContext context, ClaimsPrincipal user, Votes all, RateLimiter limiter, CancellationToken cancellationToken) =>
        {
            if (await limiter.HitAsync($"vote-start:{user.Id()}", 30, Day, cancellationToken) is { } wait) return ApiError.TooManyRequests(context, wait);
            var (voteId, error) = await all.StartAsync(user.Id(), request, cancellationToken);
            return error is null ? Results.Ok(new { voteId }) : error;
        });
        votes.MapPost("/read", async (VoteReadRequest request, ClaimsPrincipal user, Votes all, CancellationToken cancellationToken) =>
            await all.ReadAsync(user.Id(), request.VoteId, request.Lang, cancellationToken) is { } vote ? Results.Ok(vote) : Votes.NoVote);
        votes.MapPut("/ballot", async (BallotRequest request, ClaimsPrincipal user, Votes all, CancellationToken cancellationToken) =>
            request.Choice is null or "yes" or "maybe" or "no" ? Reply(await all.CastAsync(user.Id(), request.VoteId, request.MediaId, request.Choice, cancellationToken)) : new ApiError(422, "invalid_data", "Nieznany głos.", "choice"));
        votes.MapPut("/done", async (DoneRequest request, ClaimsPrincipal user, Votes all, CancellationToken cancellationToken) => Reply(await all.FinishAsync(user.Id(), request.VoteId, request.Done, cancellationToken)));
        votes.MapPost("/end", async (VoteReadRequest request, ClaimsPrincipal user, Votes all, CancellationToken cancellationToken) => Reply(await all.EndAsync(user.Id(), request.VoteId, cancellationToken)));
    }

    private static IResult Reply(ApiError? error) => error is null ? Results.NoContent() : error;
}
