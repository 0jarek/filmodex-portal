using System.Security.Claims;
using Fido2NetLib;
using Filmodex.Api.Http;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Accounts;

public sealed record CodeRequest(string? Code);
public sealed record GoogleStartRequest(string? Purpose, string? Token, string? DisplayName);

/// <summary>Drugi krok logowania, passkeys i Google. Działa bez sesji.</summary>
public static class SignInEndpoints
{
    public static void MapSignIn(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/session/second-step", async (HttpContext context, CodeRequest request, LoginFlows flows, MfaStore mfa, SignIn signIn) =>
        {
            var expired = new ApiError(401, "second_step_expired", "Zaloguj się od początku.");
            if (await flows.FindAsync(context, LoginFlows.SecondStep) is not { UserId: { } userId, Stamp: { } stamp } flow) return expired;
            var (method, error) = await mfa.VerifyAsync(context, userId, request.Code);
            if (error is not null) return error;
            if (await flows.TakeAsync(context, LoginFlows.SecondStep) is null) return expired;
            return await signIn.CompleteAsync(context, userId, stamp, $"{flow.Data}+{method}") ?? expired;
        }).AllowAnonymous();
        app.MapDelete("/api/session/second-step", async (HttpContext context, LoginFlows flows) =>
        {
            await flows.TakeAsync(context, LoginFlows.SecondStep);
            return Results.NoContent();
        }).AllowAnonymous();

        app.MapPost("/api/passkeys/options", async (HttpContext context, RateLimiter limiter, Passkeys passkeys) =>
            await LimitAsync(context, limiter) ?? Results.Text(await passkeys.LoginOptionsAsync(context), "application/json")).AllowAnonymous();
        app.MapPost("/api/passkeys/login", async (
            HttpContext context, AuthenticatorAssertionRawResponse response, RateLimiter limiter, Passkeys passkeys, LoginFlows flows, SignIn signIn) =>
        {
            if (await LimitAsync(context, limiter) is { } limited) return limited;
            if (await passkeys.VerifyAsync(context, response) is not var (userId, stamp)) return InvalidPasskey;
            await flows.TakeAsync(context, LoginFlows.SecondStep); // Hasło podane wcześniej przestaje być potrzebne.
            return await signIn.CompleteAsync(context, userId, stamp, "passkey") ?? InvalidPasskey;
        }).AllowAnonymous();

        app.MapPost("/api/google/start", StartGoogleAsync).AllowAnonymous();
        app.MapGet("/api/google/callback", GoogleCallbackAsync).AllowAnonymous();
    }

    public static ApiError InvalidPasskey => new(422, "invalid_passkey", "Nie udało się potwierdzić passkey.");

    private static async Task<IResult?> LimitAsync(HttpContext context, RateLimiter limiter) =>
        await limiter.HitAsync("sign-in:" + RateLimiter.ClientKey(context), 60, TimeSpan.FromMinutes(15), context.RequestAborted) is { } wait
            ? ApiError.TooManyRequests(context, wait) : null;

    private static async Task<IResult> StartGoogleAsync(
        GoogleStartRequest request, HttpContext context, ClaimsPrincipal user, RateLimiter limiter, GoogleLogin google, AccountStore accounts)
    {
        if (await LimitAsync(context, limiter) is { } limited) return limited;
        Guid? userId = null;
        string? name = null;
        switch (request.Purpose)
        {
            case "login":
                break;
            case "join":
                if (await accounts.FindLinkAsync(request.Token, "invitation", context.RequestAborted) is null)
                    return new ApiError(410, "link_invalid", "Link wygasł albo został już użyty.");
                if ((name = AccountRules.Name(request.DisplayName)) is null) return AccountRules.InvalidName;
                break;
            case "link":
                if (user.Identity is not { IsAuthenticated: true }) return new ApiError(401, "not_signed_in", "Zaloguj się.");
                if (!user.IsConfirmed()) return AccountRules.ConfirmRequired;
                if (user.IsTestAccount()) return AccountRules.TestAccount;
                userId = user.Id();
                break;
            case "avatar":
                if (user.Identity is not { IsAuthenticated: true }) return new ApiError(401, "not_signed_in", "Zaloguj się.");
                if (!await accounts.HasGoogleAsync(user.Id(), context.RequestAborted)) return new ApiError(409, "google_not_linked", "Najpierw połącz konto Google.");
                userId = user.Id();
                break;
            default:
                return new ApiError(422, "invalid_data", "Nieznany cel.", "purpose");
        }

        return await google.StartAsync(context, request.Purpose, userId, request.Purpose == "join" ? AccountStore.Hash(request.Token!) : null, name) is { } address
            ? Results.Ok(new { url = address })
            : new ApiError(503, "google_unavailable", "Logowanie przez Google jest teraz niedostępne.");
    }

    /// <summary>Google odsyła tu przeglądarkę, więc wynik jest przekierowaniem, a nie JSON-em.</summary>
    private static async Task<IResult> GoogleCallbackAsync(
        HttpContext context, ClaimsPrincipal user, GoogleLogin google, AccountStore accounts, SignIn signIn, MfaStore mfa, Avatars avatars,
        [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database, string? state = null, string? code = null)
    {
        static IResult Failed(string error) => Results.Redirect("/google#" + error);
        var token = context.RequestAborted;
        if (await google.FinishAsync(context, state, code) is not var (identity, saved, linkUserId)) return Failed("google_failed");

        if (saved.Purpose == "link")
        {
            // Konto łączy tylko osoba, która na nim zaczęła i nadal jest zalogowana.
            if (user.Identity is not { IsAuthenticated: true } || user.Id() != linkUserId) return Failed("google_failed");
            if (!await accounts.LinkGoogleAsync(user.Id(), identity, token)) return Failed("google_taken");
            await mfa.NotifyAsync(user.FindFirstValue(ClaimTypes.Email)!, "security_changed", token);
            return Results.Redirect("/account");
        }

        var known = await accounts.FindGoogleAsync(identity.Subject, token);
        if (saved.Purpose == "avatar")
        {
            // Zdjęcie tylko z tego konta Google, które jest połączone z tym kontem portalu.
            if (user.Identity is not { IsAuthenticated: true } || user.Id() != linkUserId) return Failed("google_failed");
            if (known != user.Id()) return Failed("google_other_account");
            if (identity.Picture is not { } chosen) return Failed("google_no_picture");
            await avatars.ChooseGoogleAsync(user.Id(), chosen, token);
            GoogleLogin.AskForPicture(context, true);
            return Results.Redirect("/account#avatar");
        }

        Guid userId;
        if (saved.Purpose == "join")
        {
            if (known is not null) return Failed("google_taken");
            (userId, var error) = await accounts.JoinAsync(saved.InvitationHash!, saved.DisplayName!, null, token, identity);
            if (error is not null) return Failed(error);
        }
        else if (known is { } existing)
        {
            userId = existing;
            if (identity.Picture is { } picture) await avatars.RefreshGoogleAsync(userId, picture, token);
        }
        else
        {
            // Ten sam adres nie wystarcza do połączenia kont. Trzeba się zalogować i połączyć je samemu.
            if (!identity.EmailVerified) return Failed("google_no_account");
            var exists = await database.QueryAsync("SELECT 1 FROM identity.users WHERE email_normalized = $1", row => true, token, AccountRules.Normalize(identity.Email));
            if (exists.Count > 0) return Failed("google_link_first");
            if (await accounts.RegisterWithGoogleAsync(identity, token) is not { } created) return Failed("google_no_account");
            userId = created;
        }

        if (await signIn.StampAsync(userId, token) is not { } stamp) return Failed("google_no_account");
        return await signIn.FirstStepAsync(context, userId, stamp, "google") is null ? Failed("google_failed") : Results.Redirect("/");
    }
}
