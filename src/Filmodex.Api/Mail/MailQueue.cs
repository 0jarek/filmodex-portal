using System.Text;
using System.Text.Json;
using Filmodex.Api.Http;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Mail;

public sealed record SmtpSettings(
    string Host, int Port, string Security, string? Username, string SenderAddress, string SenderName, bool HasPassword);

/// <summary>Ustawienia SMTP i kolejka poczty. Hasła i treści wiadomości API umie tylko zapisać, odczytuje je worker.</summary>
public sealed class MailQueue(
    [FromKeyedServices(DbRole.SecretsApi)] NpgsqlDataSource database, PublicUrl publicUrl, IConfiguration configuration)
{
    /// <summary>Token jest po znaku #, więc przeglądarka nie wysyła go do serwera i nie trafia do logów.</summary>
    public string Link(string page, string token) => $"{publicUrl.Value}/{page}#{token}";

    public async Task<bool> IsConfiguredAsync(CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT EXISTS (SELECT FROM integration.smtp_settings)", row => row.GetBoolean(0), cancellationToken)).Single();

    /// <summary>Poczta jest ustawiona, a worker podał już klucz.</summary>
    public async Task<bool> IsReadyAsync(CancellationToken cancellationToken) => await IsConfiguredAsync(cancellationToken) && await WorkerKeyAsync(cancellationToken) is not null;

    /// <summary>Sprawy techniczne konta. Wychodzą przed powiadomieniami. Zwraca false, gdy poczta nie jest skonfigurowana albo worker nie podał jeszcze klucza.</summary>
    public Task<bool> EnqueueAsync(string kind, string recipient, string? link, string? language, TimeSpan lifetime, CancellationToken cancellationToken) =>
        AddAsync(Guid.CreateVersion7(), kind, 0, recipient, language, link, null, null, lifetime, cancellationToken);

    /// <summary>Powiadomienia. W kolejce jest sam numer wiadomości, a treść worker czyta przy wysyłaniu.</summary>
    public Task<bool> EnqueueNoticesAsync(Guid mailId, string recipient, string? language, string settings, StopLinks stop, TimeSpan lifetime, CancellationToken cancellationToken) =>
        AddAsync(mailId, "notices", 1, recipient, language, settings, stop, null, lifetime, cancellationToken);

    /// <summary>Newsletter idzie na końcu. Próbny czeka tyle co powiadomienie, więc działa też w trakcie wysyłki.</summary>
    public Task<bool> EnqueueNewsletterAsync(Guid mailId, bool test, string recipient, string? language, string settings, StopLinks? stop, CancellationToken cancellationToken) =>
        AddAsync(mailId, test ? "newsletter_test" : "newsletter", test ? 1 : 2, recipient, language, settings, stop, publicUrl.Value, test ? TimeSpan.FromHours(1) : TimeSpan.FromDays(3), cancellationToken);

    /// <summary>Newslettery, których worker jeszcze ani razu nie próbował wysłać.</summary>
    public async Task<int> NewslettersWaitingAsync(CancellationToken cancellationToken) => (await database.QueryAsync(
        "SELECT count(*)::integer FROM integration.mail_queue WHERE kind = 'newsletter' AND status = 'queued' AND attempts = 0", row => row.GetInt32(0), cancellationToken)).Single();

    public Task<List<(Guid MailId, string Status, string? Error)>> ResultsAsync(Guid[] mails, CancellationToken cancellationToken) => database.QueryAsync(
        "SELECT mail_id, status, error FROM integration.mail_queue WHERE mail_id = ANY ($1)", row => (row.GetGuid(0), row.GetString(1), row.Nullable<string>(2)), cancellationToken, mails);

    /// <summary>Wynik newslettera jest już policzony, a kolejka zna adresy, więc wpisy znikają od razu.</summary>
    public Task ForgetNewslettersAsync(Guid[] mails, CancellationToken cancellationToken) =>
        database.ExecuteAsync("DELETE FROM integration.mail_queue WHERE mail_id = ANY ($1) AND kind = 'newsletter' AND status <> 'queued'", cancellationToken, mails);

    /// <summary>Zabiera z kolejki newslettery, których worker akurat nie wysyła. Zaczynając próbę, worker czyści błąd poprzedniej.</summary>
    public async Task<Guid[]> WithdrawNewslettersAsync(CancellationToken cancellationToken) => [.. await database.QueryAsync(
        "DELETE FROM integration.mail_queue WHERE kind = 'newsletter' AND status = 'queued' AND (attempts = 0 OR error IS NOT NULL) RETURNING mail_id", row => row.GetGuid(0), cancellationToken)];

    private async Task<bool> AddAsync(
        Guid mailId, string kind, int priority, string recipient, string? language, string? link, StopLinks? stop, string? portal, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        if (!await IsConfiguredAsync(cancellationToken) || await WorkerKeyAsync(cancellationToken) is not { } key) return false;
        var payload = JsonSerializer.SerializeToUtf8Bytes(
            new MailPayload(configuration["App:Name"] ?? "", language == "en" ? "en" : "pl", link, stop, portal));
        await database.ExecuteAsync(
            """
            INSERT INTO integration.mail_queue (mail_id, kind, recipient, payload, key_version, expires_at, priority)
            VALUES ($1, $2, $3, $4, $5, now() + $6, $7) ON CONFLICT (mail_id) DO NOTHING
            """, cancellationToken, mailId, kind, recipient, WorkerSeal.Seal(payload, key.PublicKey, mailId.ToString()), key.Version, lifetime, (short)priority);
        return true;
    }

    /// <summary>Wszystko, co czeka na ten adres. Po usunięciu konta te wiadomości nie mają już sensu.</summary>
    public Task ForgetAsync(string recipient, CancellationToken cancellationToken) =>
        database.ExecuteAsync("DELETE FROM integration.mail_queue WHERE recipient = $1 AND status = 'queued'", cancellationToken, recipient);

    public async Task<SmtpSettings?> GetSettingsAsync(CancellationToken cancellationToken) =>
        (await database.QueryAsync(
            """
            SELECT host, port, security, username, sender_address, sender_name,
                EXISTS (SELECT name FROM integration.worker_secrets WHERE name = 'smtp_password') FROM integration.smtp_settings
            """,
            row => new SmtpSettings(row.GetString(0), row.GetInt32(1), row.GetString(2), row.Nullable<string>(3), row.GetString(4),
                row.GetString(5), row.GetBoolean(6)), cancellationToken)).FirstOrDefault();

    /// <summary>Zwraca kod błędu albo null. Puste hasło oznacza: bez zmian.</summary>
    public async Task<string?> SaveSettingsAsync(SmtpSettings settings, string? password, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await transaction.ExecuteAsync("SELECT pg_advisory_xact_lock(7311592030)", cancellationToken);
        if (settings.Username is null)
        {
            await transaction.ExecuteAsync("DELETE FROM integration.worker_secrets WHERE name = 'smtp_password'", cancellationToken);
        }
        else if (!string.IsNullOrEmpty(password))
        {
            if (await WorkerKeyAsync(cancellationToken) is not { } key) return "worker_not_ready";
            // Bez "excluded", bo to wymagałoby prawa odczytu, którego API nie ma.
            await transaction.ExecuteAsync(
                """
                INSERT INTO integration.worker_secrets (name, ciphertext, key_version) VALUES ('smtp_password', $1, $2)
                ON CONFLICT (name) DO UPDATE SET ciphertext = $1, key_version = $2, updated_at = now()
                """, cancellationToken, WorkerSeal.Seal(Encoding.UTF8.GetBytes(password), key.PublicKey, WorkerSeal.PasswordContext), key.Version);
        }
        else
        {
            // Zapisane hasło nie może pójść do innego serwera, bo tak dałoby się je poznać.
            var same = await transaction.QueryAsync(
                """
                SELECT 1 FROM integration.smtp_settings WHERE host = $1 AND port = $2 AND security = $3 AND username = $4
                    AND EXISTS (SELECT name FROM integration.worker_secrets WHERE name = 'smtp_password')
                """, row => true, cancellationToken, settings.Host, settings.Port, settings.Security, settings.Username);
            if (same.Count == 0) return "smtp_password_required";
        }

        await transaction.ExecuteAsync(
            """
            INSERT INTO integration.smtp_settings (host, port, security, username, sender_address, sender_name) VALUES ($1, $2, $3, $4, $5, $6)
            ON CONFLICT (only_row) DO UPDATE SET host = excluded.host, port = excluded.port, security = excluded.security,
                username = excluded.username, sender_address = excluded.sender_address, sender_name = excluded.sender_name
            """, cancellationToken, settings.Host, settings.Port, settings.Security, settings.Username, settings.SenderAddress, settings.SenderName);
        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    public async Task DeleteSettingsAsync(CancellationToken cancellationToken)
    {
        await database.ExecuteAsync("DELETE FROM integration.smtp_settings", cancellationToken);
        await database.ExecuteAsync("DELETE FROM integration.worker_secrets WHERE name = 'smtp_password'", cancellationToken);
    }

    /// <summary>Bez newslettera: jego wynik to same liczby, bez adresów.</summary>
    public async Task<IReadOnlyList<object>> LogAsync(CancellationToken cancellationToken) => await database.QueryAsync<object>(
        """
        SELECT mail_id, kind, recipient, status, attempts, error, created_at, next_attempt_at, finished_at
        FROM integration.mail_queue WHERE kind <> 'newsletter' ORDER BY created_at DESC, mail_id DESC LIMIT 50
        """,
        row => new
        {
            mailId = row.GetGuid(0), kind = row.GetString(1), recipient = row.GetString(2), status = row.GetString(3), attempts = row.GetInt32(4),
            error = row.Nullable<string>(5), createdAt = row.GetDateTime(6),
            nextAttemptAt = row.GetString(3) == "queued" ? row.GetDateTime(7) : (DateTime?)null, finishedAt = row.Nullable<DateTime?>(8),
        }, cancellationToken);

    /// <summary>Klucz publiczny, którym API szyfruje dla workera.</summary>
    public async Task<(string Version, byte[] PublicKey)?> WorkerKeyAsync(CancellationToken cancellationToken)
    {
        var keys = await database.QueryAsync("SELECT key_version, public_key FROM integration.worker_public_key",
            row => (row.GetString(0), row.GetFieldValue<byte[]>(1)), cancellationToken);
        return keys.Count == 0 ? null : keys[0];
    }
}
