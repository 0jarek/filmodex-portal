using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Accounts;

/// <summary>Jedyna droga do nowej sesji. Dzięki temu żaden sposób logowania nie ominie drugiego kroku.</summary>
public sealed class SignIn(
    [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database, SessionStore sessions, LoginFlows flows, AuditLog audit)
{
    public static readonly TimeSpan SecondStepLifetime = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Po haśle, Google lub zaproszeniu. Przy włączonym MFA zamiast sesji powstaje stan drugiego kroku.
    /// Null, gdy konto w międzyczasie zablokowano albo zmieniono mu zabezpieczenia.
    /// </summary>
    public async Task<IResult?> FirstStepAsync(HttpContext context, Guid userId, Guid stamp, string method)
    {
        var mfa = (await database.QueryAsync("SELECT identity.has_mfa($1)", row => row.GetBoolean(0), context.RequestAborted, userId)).Single();
        if (!mfa) return await CompleteAsync(context, userId, stamp, method);
        await flows.StartAsync(context, LoginFlows.SecondStep, userId, stamp, method, SecondStepLifetime);
        return Results.Ok(new { secondStep = true });
    }

    /// <summary>Po drugim kroku albo passkey, który sam jest dwoma składnikami.</summary>
    public async Task<IResult?> CompleteAsync(HttpContext context, Guid userId, Guid stamp, string method)
    {
        // Stara sesja z tej przeglądarki nie może przetrwać nowego logowania.
        var old = context.Request.Cookies[SessionStore.CookieName];
        if (await sessions.CreateAsync(context, userId, stamp) is not { } token) return null;
        if (old is not null) await sessions.EndAsync(old, context.RequestAborted);
        await audit.WriteAsync(userId, "signed_in", context.RequestAborted, userId, details: new { method });
        return Results.Ok(new { csrfToken = SessionStore.CsrfToken(token) });
    }

    /// <summary>Aktualny znacznik zabezpieczeń aktywnego konta albo null.</summary>
    public async Task<Guid?> StampAsync(Guid userId, CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT security_stamp FROM identity.users WHERE user_id = $1 AND blocked_at IS NULL",
            row => (Guid?)row.GetGuid(0), cancellationToken, userId)).FirstOrDefault();
}
