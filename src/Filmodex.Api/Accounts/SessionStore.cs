using System.Security.Cryptography;
using System.Text;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Accounts;

public sealed record SessionUser(Guid UserId, string Email, string DisplayName, bool IsMainAdmin, bool IsModerator, Guid[] Instances, bool Confirmed, bool IsTestAccount);

public sealed record SessionRow(Guid SessionId, DateTime CreatedAt, DateTime LastSeenAt, string? UserAgent, bool Current);

/// <summary>Sesje w bazie: wygasają po 7 dniach bez użycia, najpóźniej po 30 dniach.</summary>
public sealed class SessionStore([FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database)
{
    // Prefiks __Host- wymusza w przeglądarce Secure, Path=/ i brak Domain.
    public const string CookieName = "__Host-session";

    /// <summary>
    /// Zwraca null, gdy od pierwszego kroku logowania konto zablokowano albo zmieniono mu zabezpieczenia. FOR SHARE czeka na
    /// trwającą zmianę, więc sesja nie powstanie tuż po tym, jak reset skończył wszystkie pozostałe.
    /// </summary>
    public async Task<string?> CreateAsync(HttpContext context, Guid userId, Guid stamp)
    {
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var agent = context.Request.Headers.UserAgent.ToString();
        var created = await database.ExecuteAsync(
            """
            WITH account AS (SELECT user_id FROM identity.users WHERE user_id = $2 AND security_stamp = $3 AND blocked_at IS NULL FOR SHARE)
            INSERT INTO identity.sessions (token_hash, user_id, expires_at, user_agent)
            SELECT $1, user_id, now() + interval '7 days', $4 FROM account
            """, context.RequestAborted, Hash(token), userId, stamp, agent.Length > 300 ? agent[..300] : agent);
        if (created == 0) return null;
        await SeenAsync(userId, context.RequestAborted);
        context.Response.Cookies.Append(CookieName, token, Options(TimeSpan.FromDays(30)));
        return token;
    }

    public async Task<SessionUser?> FindAsync(string token, CancellationToken cancellationToken)
    {
        var hash = Hash(token);
        var found = await database.QueryAsync(
            """
            SELECT u.user_id, u.email, u.is_main_admin, s.last_seen_at < now() - interval '5 minutes', u.display_name, u.is_moderator,
                ARRAY(SELECT instance_id FROM identity.instance_admins a WHERE a.user_id = u.user_id),
                coalesce(s.confirmed_at > now() - interval '10 minutes', false), u.is_test_account
            FROM identity.sessions s JOIN identity.users u USING (user_id)
            WHERE s.token_hash = $1 AND s.expires_at > now() AND u.blocked_at IS NULL
            """,
            row => (User: new SessionUser(row.GetGuid(0), row.GetString(1), row.GetString(4), row.GetBoolean(2), row.GetBoolean(5), row.GetFieldValue<Guid[]>(6),
                row.GetBoolean(7), row.GetBoolean(8)), Stale: row.GetBoolean(3)),
            cancellationToken, hash);
        if (found.Count == 0) return null;

        if (found[0].Stale)
        {
            await database.ExecuteAsync(
                """
                UPDATE identity.sessions SET last_seen_at = now(),
                    expires_at = least(now() + interval '7 days', created_at + interval '30 days')
                WHERE token_hash = $1
                """, cancellationToken, hash);
            // Osobno, bo zmiana hasła blokuje najpierw konto, a potem sesje. W jednej transakcji mogłyby się zakleszczyć.
            await SeenAsync(found[0].User.UserId, cancellationToken);
        }

        return found[0].User;
    }

    /// <summary>Zostaje po wylogowaniu, więc administrator wie, kto z portalu korzysta.</summary>
    private Task SeenAsync(Guid userId, CancellationToken cancellationToken) =>
        database.ExecuteAsync("UPDATE identity.users SET last_seen_at = now() WHERE user_id = $1", cancellationToken, userId);

    public async Task DeleteAsync(HttpContext context, string token)
    {
        await EndAsync(token, context.RequestAborted);
        context.Response.Cookies.Delete(CookieName, Options(null));
    }

    /// <summary>Zapamiętuje, że w tej sesji właśnie potwierdzono tożsamość.</summary>
    public Task ConfirmAsync(string token, CancellationToken cancellationToken) =>
        database.ExecuteAsync("UPDATE identity.sessions SET confirmed_at = now() WHERE token_hash = $1", cancellationToken, Hash(token));

    public Task EndAsync(string token, CancellationToken cancellationToken) =>
        database.ExecuteAsync("DELETE FROM identity.sessions WHERE token_hash = $1", cancellationToken, Hash(token));

    public Task<List<SessionRow>> ListAsync(Guid userId, string currentToken, CancellationToken cancellationToken) => database.QueryAsync(
        """
        SELECT session_id, created_at, last_seen_at, user_agent, token_hash = $2 FROM identity.sessions
        WHERE user_id = $1 AND expires_at > now() ORDER BY token_hash = $2 DESC, last_seen_at DESC
        """,
        row => new SessionRow(row.GetGuid(0), row.GetDateTime(1), row.GetDateTime(2), row.Nullable<string>(3), row.GetBoolean(4)),
        cancellationToken, userId, Hash(currentToken));

    private const string DeleteAllSql = "DELETE FROM identity.sessions WHERE user_id = $1 AND token_hash IS DISTINCT FROM $2::bytea";

    /// <param name="exceptToken">Sesja, która ma zostać, albo null.</param>
    public Task DeleteAllAsync(Guid userId, string? exceptToken, CancellationToken cancellationToken) =>
        database.ExecuteAsync(DeleteAllSql, cancellationToken, userId, exceptToken is null ? null : Hash(exceptToken));

    public Task DeleteAllAsync(NpgsqlTransaction transaction, Guid userId, string? exceptToken, CancellationToken cancellationToken) =>
        transaction.ExecuteAsync(DeleteAllSql, cancellationToken, userId, exceptToken is null ? null : Hash(exceptToken));

    /// <summary>Token CSRF wynika z tokenu sesji, więc nie trzeba go nigdzie zapisywać.</summary>
    public static string CsrfToken(string sessionToken) => Convert.ToHexStringLower(
        HMACSHA256.HashData(Encoding.UTF8.GetBytes(sessionToken), "csrf"u8));

    private static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    public static CookieOptions Options(TimeSpan? maxAge) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Lax,
        Path = "/",
        MaxAge = maxAge,
    };
}
