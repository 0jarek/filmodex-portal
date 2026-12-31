using System.Security.Cryptography;
using System.Text;
using Filmodex.Api.Http;
using Filmodex.Api.Mail;
using Filmodex.Api.Plugin;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Accounts;

/// <summary>Kody z aplikacji i kody odzyskiwania oraz wspólne skutki każdej zmiany MFA.</summary>
public sealed class MfaStore(
    [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database, SecretCipher cipher, AccountStore accounts, RateLimiter limiter,
    MailQueue mail, TimeProvider time)
{
    private const int RecoveryCodeCount = 10;

    /// <summary>Nowy, jeszcze nieaktywny sekret. Null, gdy kody są już włączone.</summary>
    public async Task<byte[]?> StartTotpAsync(Guid userId, CancellationToken cancellationToken)
    {
        var secret = RandomNumberGenerator.GetBytes(20);
        var (ciphertext, version) = cipher.Encrypt(secret, Context(userId));
        var saved = await database.ExecuteAsync(
            """
            INSERT INTO identity.totp (user_id, ciphertext, key_version) VALUES ($1, $2, $3)
            ON CONFLICT (user_id) DO UPDATE SET ciphertext = excluded.ciphertext, key_version = excluded.key_version WHERE totp.confirmed_at IS NULL
            """, cancellationToken, userId, ciphertext, version);
        return saved == 0 ? null : secret;
    }

    /// <summary>Włącza kody, gdy pierwszy z nich się zgadza. Zwraca kody odzyskiwania, jeśli to pierwszy składnik.</summary>
    public async Task<(bool Ok, string[]? RecoveryCodes)> ConfirmTotpAsync(Guid userId, string code, string session, CancellationToken cancellationToken)
    {
        if (await MatchAsync(userId, code, confirmed: false, cancellationToken) is not { } step) return (false, null);
        return await ChangeAsync(userId, userId, "totp_enabled", session, cancellationToken, transaction => transaction.ExecuteAsync(
            "UPDATE identity.totp SET confirmed_at = now(), last_step = $2 WHERE user_id = $1 AND confirmed_at IS NULL", cancellationToken, userId, step));
    }

    public Task<(bool Ok, string[]? RecoveryCodes)> RemoveTotpAsync(Guid userId, string session, CancellationToken cancellationToken) =>
        ChangeAsync(userId, userId, "totp_disabled", session, cancellationToken, transaction =>
            transaction.ExecuteAsync("DELETE FROM identity.totp WHERE user_id = $1", cancellationToken, userId));

    public async Task<string[]?> ReplaceRecoveryCodesAsync(Guid userId, string session, CancellationToken cancellationToken) =>
        (await ChangeAsync(userId, userId, "recovery_codes_created", session, cancellationToken, transaction => transaction.ExecuteAsync(
            """
            WITH removed AS (DELETE FROM identity.recovery_codes WHERE user_id = $1)
            UPDATE identity.users SET user_id = user_id WHERE user_id = $1 AND identity.has_mfa($1)
            """, cancellationToken, userId))).RecoveryCodes;

    /// <summary>Wyłącza MFA innej osobie, która straciła telefon i kody. Kończy jej wszystkie sesje.</summary>
    public async Task<bool> DisableAsync(Guid? actor, Guid userId, CancellationToken cancellationToken) =>
        (await ChangeAsync(actor, userId, "mfa_disabled", null, cancellationToken, async transaction =>
        {
            var had = (await transaction.QueryAsync("SELECT identity.has_mfa($1)", row => row.GetBoolean(0), cancellationToken, userId)).Single();
            await transaction.ExecuteAsync("DELETE FROM identity.totp WHERE user_id = $1", cancellationToken, userId);
            await transaction.ExecuteAsync("DELETE FROM identity.passkeys WHERE user_id = $1", cancellationToken, userId);
            return had ? 1 : 0;
        })).Ok;

    /// <summary>
    /// Wspólny przebieg zmiany MFA: zmiana, kody odzyskiwania przy pierwszym składniku, ich usunięcie przy ostatnim,
    /// koniec pozostałych sesji, wpis w dzienniku i powiadomienie.
    /// </summary>
    public async Task<(bool Ok, string[]? RecoveryCodes)> ChangeAsync(
        Guid? actor, Guid userId, string action, string? keepSession, CancellationToken cancellationToken,
        Func<NpgsqlTransaction, Task<int>> change)
    {
        string[]? codes = null;
        string email;
        await using (var connection = await database.OpenConnectionAsync(cancellationToken))
        await using (var transaction = await connection.BeginTransactionAsync(cancellationToken))
        {
            // Blokada konta ustawia równoczesne zmiany w kolejce.
            var users = await transaction.QueryAsync(
                "SELECT email FROM identity.users WHERE user_id = $1 AND NOT is_test_account FOR UPDATE", row => row.GetString(0), cancellationToken, userId);
            if (users.Count == 0) return (false, null);
            email = users[0];
            if (await change(transaction) == 0) return (false, null);

            var (mfa, hasCodes) = (await transaction.QueryAsync(
                "SELECT identity.has_mfa($1), EXISTS (SELECT FROM identity.recovery_codes WHERE user_id = $1)",
                row => (row.GetBoolean(0), row.GetBoolean(1)), cancellationToken, userId)).Single();
            if (!mfa)
            {
                await transaction.ExecuteAsync("DELETE FROM identity.recovery_codes WHERE user_id = $1", cancellationToken, userId);
            }
            else if (!hasCodes)
            {
                codes = [.. Enumerable.Range(0, RecoveryCodeCount).Select(_ => NewRecoveryCode())];
                await transaction.ExecuteAsync("INSERT INTO identity.recovery_codes (user_id, code_hash) SELECT $1, unnest($2)",
                    cancellationToken, userId, codes.Select(Hash).ToArray());
            }

            await accounts.EndAccessAsync(transaction, userId, cancellationToken, keepSession);
            await AuditLog.WriteAsync(transaction, actor, action, cancellationToken, userId);
            await transaction.CommitAsync(cancellationToken);
        }

        await NotifyAsync(email, action == "mfa_disabled" ? action : "security_changed", cancellationToken);
        return (true, codes);
    }

    /// <summary>Sprawdza kod z aplikacji albo kod odzyskiwania i od razu go zużywa.</summary>
    public async Task<(string? Method, IResult? Error)> VerifyAsync(HttpContext context, Guid userId, string? code)
    {
        // Krótki limit zatrzymuje zgadywanie, a dzienny nie pozwala rozłożyć go na wiele dni.
        var keys = new[] { ($"mfa:{userId}", 5, TimeSpan.FromMinutes(15)), ($"mfa-day:{userId}", 30, TimeSpan.FromDays(1)) };
        foreach (var (key, limit, window) in keys)
        {
            if (await limiter.HitAsync(key, limit, window, context.RequestAborted) is { } wait) return (null, ApiError.TooManyRequests(context, wait));
        }

        var text = string.Concat((code ?? "").Where(char.IsAsciiLetterOrDigit)).ToUpperInvariant();
        string? method = null;
        if (text.Length == 6 && await MatchAsync(userId, text, confirmed: true, context.RequestAborted) is { } step)
        {
            var used = await database.ExecuteAsync("UPDATE identity.totp SET last_step = $2 WHERE user_id = $1 AND last_step < $2 AND confirmed_at IS NOT NULL",
                context.RequestAborted, userId, step);
            if (used > 0) method = "totp";
        }
        else if (text.Length == 16)
        {
            var emails = await database.QueryAsync(
                """
                WITH used AS (UPDATE identity.recovery_codes SET used_at = now() WHERE user_id = $1 AND code_hash = $2 AND used_at IS NULL RETURNING user_id)
                SELECT email FROM identity.users JOIN used USING (user_id)
                """, row => row.GetString(0), context.RequestAborted, userId, Hash(text));
            if (emails.Count > 0)
            {
                method = "recovery";
                await NotifyAsync(emails[0], "recovery_used", context.RequestAborted);
            }
        }

        if (method is null) return (null, new ApiError(422, "wrong_code", "Kod jest nieprawidłowy albo był już użyty."));
        foreach (var (key, _, _) in keys) await limiter.ResetAsync(key, context.RequestAborted);
        return (method, null);
    }

    public Task NotifyAsync(string email, string kind, CancellationToken cancellationToken) =>
        mail.EnqueueAsync(kind, email, null, null, TimeSpan.FromDays(1), cancellationToken);

    private async Task<long?> MatchAsync(Guid userId, string code, bool confirmed, CancellationToken cancellationToken)
    {
        var rows = await database.QueryAsync(
            "SELECT ciphertext, key_version FROM identity.totp WHERE user_id = $1 AND (confirmed_at IS NOT NULL) = $2",
            row => (Ciphertext: row.GetFieldValue<byte[]>(0), Version: row.GetString(1)), cancellationToken, userId, confirmed);
        return rows.Count == 0 ? null : Totp.Match(cipher.Decrypt(rows[0].Ciphertext, rows[0].Version, Context(userId)), code.Trim(), time.GetUtcNow());
    }

    private static string Context(Guid userId) => $"totp:{userId}";

    /// <summary>80 losowych bitów, więc zwykły skrót wystarcza i nie trzeba wolnego liczenia jak przy hasłach.</summary>
    private static string NewRecoveryCode() =>
        string.Join('-', Totp.Base32(RandomNumberGenerator.GetBytes(10)).Chunk(4).Select(part => new string(part)));

    private static byte[] Hash(string code) => SHA256.HashData(Encoding.ASCII.GetBytes(code.Replace("-", "")));
}
