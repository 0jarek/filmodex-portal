using System.Security.Cryptography;
using System.Text;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Accounts;

/// <summary>Zmiany kont, linki jednorazowe i role. Metody z wynikiem string? zwracają kod błędu albo null.</summary>
public sealed class AccountStore([FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database, SessionStore sessions)
{
    /// <summary>Wspólna blokada zmian, które mogłyby zostawić portal bez głównego administratora.</summary>
    private const long AdminLockId = 7311592029;

    private const string ValidLink = """
        l.token_hash = $1 AND l.kind = $2 AND l.used_at IS NULL AND l.expires_at > now()
        AND (l.kind <> 'invitation' OR l.created_by IS NOT NULL OR (SELECT public_registration FROM identity.settings))
        """;

    public async Task<bool> PublicRegistrationAsync(CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT public_registration FROM identity.settings", row => row.GetBoolean(0), cancellationToken)).Single();

    public Task SetPublicRegistrationAsync(bool enabled, CancellationToken cancellationToken) =>
        database.ExecuteAsync("UPDATE identity.settings SET public_registration = $1", cancellationToken, enabled);

    public async Task<string> CreateLinkAsync(
        string kind, string email, Guid? userId, Guid? createdBy, bool mailed, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        await database.ExecuteAsync(
            """
            INSERT INTO identity.links (link_id, token_hash, kind, email, user_id, mailed, created_by, expires_at)
            VALUES ($1, $2, $3, $4, $5, $6, $7, now() + $8)
            """, cancellationToken, Guid.CreateVersion7(), Hash(token), kind, email, userId, mailed, createdBy, lifetime);
        return token;
    }

    /// <summary>Adres, dla którego jest ważny link, albo null.</summary>
    public async Task<string?> FindLinkAsync(string? token, string kind, CancellationToken cancellationToken) =>
        (await database.QueryAsync($"SELECT l.email FROM identity.links l WHERE {ValidLink}", row => row.GetString(0),
            cancellationToken, Hash(token), kind)).FirstOrDefault();

    public async Task<(Guid UserId, string? Error)> JoinAsync(byte[] tokenHash, string name, string? passwordHash, CancellationToken cancellationToken, GoogleIdentity? google = null, int? terms = null)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Drugie równoczesne użycie czeka na tym wierszu, a potem widzi used_at i nic nie dostaje.
        var links = await UseLinkAsync(transaction, tokenHash, "invitation", cancellationToken);
        if (links.Count == 0) return (default, "link_invalid");

        var userId = Guid.CreateVersion7();
        var created = await transaction.ExecuteAsync(
            """
            INSERT INTO identity.users (user_id, email, email_normalized, display_name, password_hash, email_verified_at, terms_version, terms_accepted_at)
            VALUES ($1, $2, $3, $4, $5, CASE WHEN $6 THEN now() END, $7::integer, CASE WHEN $7::integer IS NOT NULL THEN now() END) ON CONFLICT (email_normalized) DO NOTHING
            """, cancellationToken, userId, links[0].Email, AccountRules.Normalize(links[0].Email), name, passwordHash,
            links[0].Mailed || (google is { EmailVerified: true } && AccountRules.Normalize(google.Email) == AccountRules.Normalize(links[0].Email)), terms);
        if (created == 0) return (default, "account_exists");
        if (google is not null && !await AddGoogleAsync(transaction, userId, google, cancellationToken)) return (default, "google_taken");
        await AuditLog.WriteAsync(transaction, userId, "joined", cancellationToken, userId);
        await transaction.CommitAsync(cancellationToken);
        return (userId, null);
    }

    /// <summary>Ustawia hasło z linku i kończy wszystkie sesje. Zwraca adres do powiadomienia albo null, gdy link nie działa.</summary>
    public async Task<string?> ResetPasswordAsync(string token, string passwordHash, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Najpierw konto, potem link. Ta sama kolejność co przy blokadzie, więc transakcje się nie zakleszczą.
        var users = await transaction.QueryAsync(
            """
            SELECT user_id, email FROM identity.users WHERE blocked_at IS NULL AND NOT is_test_account
                AND user_id = (SELECT user_id FROM identity.links WHERE token_hash = $1) FOR UPDATE
            """, row => (Id: row.GetGuid(0), Email: row.GetString(1)), cancellationToken, Hash(token));
        var links = users.Count == 0 ? [] : await UseLinkAsync(transaction, Hash(token), "reset", cancellationToken);
        if (links.Count == 0) return null;

        await transaction.ExecuteAsync(
            """
            UPDATE identity.users SET password_hash = $2, email_verified_at = coalesce(email_verified_at, CASE WHEN $3 THEN now() END)
            WHERE user_id = $1
            """, cancellationToken, users[0].Id, passwordHash, links[0].Mailed);
        await EndAccessAsync(transaction, users[0].Id, cancellationToken);
        await AuditLog.WriteAsync(transaction, users[0].Id, "password_reset", cancellationToken, users[0].Id);
        await transaction.CommitAsync(cancellationToken);
        return users[0].Email;
    }

    /// <summary>Potwierdza obecny adres albo zmienia go na nowy. Stary adres zwraca tylko po zmianie.</summary>
    public async Task<(bool Confirmed, string? OldEmail)> VerifyEmailAsync(string token, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Najpierw konto, potem link, jak przy resecie hasła.
        var users = await transaction.QueryAsync(
            """
            SELECT user_id, email FROM identity.users WHERE blocked_at IS NULL AND NOT is_test_account
                AND user_id = (SELECT user_id FROM identity.links WHERE token_hash = $1 AND kind = 'email_change') FOR UPDATE
            """, row => (Id: row.GetGuid(0), Email: row.GetString(1)), cancellationToken, Hash(token));
        if (users.Count > 0) return (await ChangeEmailAsync(transaction, users[0].Id, token, cancellationToken), users[0].Email);

        var links = await UseLinkAsync(transaction, Hash(token), "verification", cancellationToken);
        if (links.Count == 0) return (false, null);
        await transaction.ExecuteAsync(
            "UPDATE identity.users SET email_verified_at = coalesce(email_verified_at, now()) WHERE user_id = $1 AND email = $2",
            cancellationToken, links[0].UserId, links[0].Email);
        await AuditLog.WriteAsync(transaction, links[0].UserId, "email_verified", cancellationToken, links[0].UserId);
        await transaction.CommitAsync(cancellationToken);
        return (true, null);
    }

    private static async Task<bool> ChangeEmailAsync(NpgsqlTransaction transaction, Guid userId, string token, CancellationToken cancellationToken)
    {
        var links = await UseLinkAsync(transaction, Hash(token), "email_change", cancellationToken);
        if (links.Count == 0) return false;
        try
        {
            await transaction.ExecuteAsync(
                "UPDATE identity.users SET email = $2, email_normalized = $3, email_verified_at = now() WHERE user_id = $1",
                cancellationToken, userId, links[0].Email, AccountRules.Normalize(links[0].Email));
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return false; // Ktoś w międzyczasie założył konto na ten adres.
        }

        // Linki wysłane na stary adres nie mogą już działać.
        await transaction.ExecuteAsync("DELETE FROM identity.links WHERE user_id = $1 AND used_at IS NULL", cancellationToken, userId);
        await AuditLog.WriteAsync(transaction, userId, "email_changed", cancellationToken, userId);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Usuwa konto. Sesje, hasło, kody, passkeys, role i linki znikają razem z nim. Dane w innych schematach usuwa
    /// <paramref name="deleteOther"/>, tuż przed zatwierdzeniem: gdy zawiedzie, konto zostaje i można spróbować ponownie.
    /// </summary>
    public async Task<string?> DeleteAsync(Guid userId, Func<Task> deleteOther, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (await CheckAsync(transaction, userId, staysMainAdmin: false, cancellationToken) is { } error) return error;
        await transaction.ExecuteAsync(
            "DELETE FROM identity.links WHERE lower(email) = (SELECT email_normalized FROM identity.users WHERE user_id = $1)", cancellationToken, userId);
        await transaction.ExecuteAsync("DELETE FROM identity.users WHERE user_id = $1", cancellationToken, userId);
        await AuditLog.WriteAsync(transaction, null, "account_deleted", cancellationToken);
        await deleteOther();
        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    /// <summary>Zmiana hasła przez zalogowaną osobę. Kończy pozostałe sesje.</summary>
    public async Task<bool> ChangePasswordAsync(
        Guid userId, string? oldHash, string newHash, string sessionToken, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var changed = await transaction.ExecuteAsync(
            "UPDATE identity.users SET password_hash = $3 WHERE user_id = $1 AND password_hash IS NOT DISTINCT FROM $2::text AND blocked_at IS NULL AND NOT is_test_account",
            cancellationToken, userId, oldHash, newHash);
        if (changed == 0) return false;
        await EndAccessAsync(transaction, userId, cancellationToken, sessionToken);
        await AuditLog.WriteAsync(transaction, userId, "password_changed", cancellationToken, userId);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<string?> SetBlockedAsync(Guid actor, Guid userId, bool blocked, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (await CheckAsync(transaction, userId, staysMainAdmin: !blocked, cancellationToken) is { } error) return error;
        await transaction.ExecuteAsync(
            "UPDATE identity.users SET blocked_at = CASE WHEN $2 THEN coalesce(blocked_at, now()) END WHERE user_id = $1", cancellationToken, userId, blocked);
        if (blocked) await EndAccessAsync(transaction, userId, cancellationToken);
        await AuditLog.WriteAsync(transaction, actor, blocked ? "blocked" : "unblocked", cancellationToken, userId);
        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    public async Task<string?> SetRolesAsync(
        Guid actor, Guid userId, bool mainAdmin, bool moderator, Guid[] instances, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (await CheckAsync(transaction, userId, mainAdmin, cancellationToken) is { } error) return error;
        await transaction.ExecuteAsync(
            "UPDATE identity.users SET is_main_admin = $2, is_moderator = $3 WHERE user_id = $1", cancellationToken, userId, mainAdmin, moderator);
        await transaction.ExecuteAsync(
            "DELETE FROM identity.instance_admins WHERE user_id = $1 AND instance_id <> ALL ($2)", cancellationToken, userId, instances);
        await transaction.ExecuteAsync(
            "INSERT INTO identity.instance_admins (user_id, instance_id) SELECT $1, unnest($2) ON CONFLICT DO NOTHING",
            cancellationToken, userId, instances);
        await AuditLog.WriteAsync(transaction, actor, "roles_changed", cancellationToken, userId, new { mainAdmin, moderator, instances });
        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    public async Task<Guid?> FindGoogleAsync(string subject, CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT user_id FROM identity.external_logins WHERE provider = 'google' AND subject = $1",
            row => (Guid?)row.GetGuid(0), cancellationToken, subject)).FirstOrDefault();

    public async Task<bool> HasGoogleAsync(Guid userId, CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT 1 FROM identity.external_logins WHERE provider = 'google' AND user_id = $1", row => true, cancellationToken, userId)).Count > 0;

    /// <summary>Zakłada konto przez Google tylko przy włączonej publicznej rejestracji.</summary>
    public async Task<Guid?> RegisterWithGoogleAsync(GoogleIdentity google, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var userId = Guid.CreateVersion7();
        var created = await transaction.ExecuteAsync(
            """
            INSERT INTO identity.users (user_id, email, email_normalized, email_verified_at)
            SELECT $1, $2, $3, now() FROM identity.settings WHERE public_registration ON CONFLICT (email_normalized) DO NOTHING
            """, cancellationToken, userId, google.Email, AccountRules.Normalize(google.Email));
        if (created == 0 || !await AddGoogleAsync(transaction, userId, google, cancellationToken)) return null;
        await AuditLog.WriteAsync(transaction, userId, "joined", cancellationToken, userId);
        await transaction.CommitAsync(cancellationToken);
        return userId;
    }

    public async Task<bool> LinkGoogleAsync(Guid userId, GoogleIdentity google, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (!await AddGoogleAsync(transaction, userId, google, cancellationToken)) return false;
        await AuditLog.WriteAsync(transaction, userId, "google_linked", cancellationToken, userId);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>Odmawia, gdy bez Google nie dałoby się już zalogować.</summary>
    public async Task<bool> UnlinkGoogleAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var other = await transaction.QueryAsync(
            """
            SELECT password_hash IS NOT NULL OR EXISTS (SELECT FROM identity.passkeys p WHERE p.user_id = u.user_id)
            FROM identity.users u WHERE user_id = $1 FOR UPDATE
            """, row => row.GetBoolean(0), cancellationToken, userId);
        if (!other.Single()) return false;
        await transaction.ExecuteAsync("DELETE FROM identity.external_logins WHERE user_id = $1 AND provider = 'google'", cancellationToken, userId);
        await AuditLog.WriteAsync(transaction, userId, "google_unlinked", cancellationToken, userId);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private static async Task<bool> AddGoogleAsync(
        NpgsqlTransaction transaction, Guid userId, GoogleIdentity google, CancellationToken cancellationToken) => await transaction.ExecuteAsync(
        "INSERT INTO identity.external_logins (provider, subject, user_id, email) VALUES ('google', $1, $2, $3) ON CONFLICT DO NOTHING",
        cancellationToken, google.Subject, userId, google.Email) > 0;

    /// <summary>Kończy sesje i zaczęte logowania oraz unieważnia linki do zmiany hasła i adresu. Drugiego kroku (MFA) nie zmienia.</summary>
    public async Task EndAccessAsync(
        NpgsqlTransaction transaction, Guid userId, CancellationToken cancellationToken, string? exceptSession = null)
    {
        await transaction.ExecuteAsync("UPDATE identity.users SET security_stamp = gen_random_uuid() WHERE user_id = $1", cancellationToken, userId);
        await sessions.DeleteAllAsync(transaction, userId, exceptSession, cancellationToken);
        await transaction.ExecuteAsync(
            "DELETE FROM identity.links WHERE user_id = $1 AND kind IN ('reset', 'email_change') AND used_at IS NULL", cancellationToken, userId);
    }

    private static async Task<string?> CheckAsync(
        NpgsqlTransaction transaction, Guid userId, bool staysMainAdmin, CancellationToken cancellationToken)
    {
        await transaction.ExecuteAsync("SELECT pg_advisory_xact_lock($1)", cancellationToken, AdminLockId);
        var users = await transaction.QueryAsync(
            """
            SELECT is_test_account, is_main_admin AND blocked_at IS NULL AND NOT EXISTS (SELECT FROM identity.users o
                WHERE o.is_main_admin AND o.blocked_at IS NULL AND NOT o.is_test_account AND o.user_id <> u.user_id)
            FROM identity.users u WHERE user_id = $1
            """, row => (IsTest: row.GetBoolean(0), IsLast: row.GetBoolean(1)), cancellationToken, userId);
        if (users.Count == 0) return "not_found";
        // Kontem testowym rządzi tylko ustawienie FILMODEX_TEST_ADMIN.
        if (users[0].IsTest) return "test_account";
        return users[0].IsLast && !staysMainAdmin ? "last_admin" : null;
    }

    private static Task<List<(string Email, Guid? UserId, bool Mailed)>> UseLinkAsync(
        NpgsqlTransaction transaction, byte[] tokenHash, string kind, CancellationToken cancellationToken) => transaction.QueryAsync(
        $"UPDATE identity.links l SET used_at = now() WHERE {ValidLink} RETURNING l.email, l.user_id, l.mailed",
        row => (row.GetString(0), row.Nullable<Guid?>(1), row.GetBoolean(2)), cancellationToken, tokenHash, kind);

    /// <summary>W bazie jest tylko skrót tokenu, także w stanach logowania.</summary>
    public static byte[] Hash(string? token) => SHA256.HashData(Encoding.UTF8.GetBytes(token ?? ""));
}
