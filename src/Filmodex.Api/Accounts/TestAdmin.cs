using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Accounts;

/// <summary>
/// Testowe konto administratora do lokalnej instalacji, domyślnie wyłączone. Login i hasło są w pliku
/// sekretu test_admin (dwie linie). Nie liczy się jako pierwszy administrator.
/// </summary>
public sealed class TestAdmin
{
    private const long LockId = 7311592028;
    private readonly NpgsqlDataSource _database;
    private readonly PasswordHasher _hasher;
    private readonly string _login = "";
    private readonly string _password = "";

    public TestAdmin(
        IConfiguration configuration, PasswordHasher hasher, [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database)
    {
        (_database, _hasher) = (database, hasher);
        Enabled = configuration["TestAdmin:Enabled"]?.Trim().ToLowerInvariant() is "1" or "true";

        var publicUrl = configuration["App:PublicUrl"]?.Trim() ?? "";
        var isPublic = publicUrl != "" && !(Uri.TryCreate(publicUrl, UriKind.Absolute, out var url) && url.IsLoopback);
        if (isPublic && !publicUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Publiczny adres portalu (App:PublicUrl) musi zaczynać się od https://.");
        if (!Enabled) return;
        if (isPublic)
            throw new InvalidOperationException(
                "Testowy administrator nie może być włączony, gdy portal ma publiczny adres (App:PublicUrl).");

        var lines = (configuration["test_admin"] ?? "").Split('\n', StringSplitOptions.TrimEntries);
        if (lines.Length < 2 || lines[0].Length is 0 or > 254 || lines[1].Length is 0 or > PasswordHasher.MaxLength)
            throw new InvalidOperationException("Sekret 'test_admin' musi mieć login w linii 1 i hasło w linii 2.");
        (_login, _password) = (lines[0], lines[1]);
    }

    public bool Enabled { get; }

    /// <summary>Dopasowuje konto do ustawienia. Wykonuje się przed przyjęciem pierwszego żądania.</summary>
    public async Task ApplyAsync(CancellationToken cancellationToken)
    {
        await using var connection = await _database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await transaction.ExecuteAsync("SELECT pg_advisory_xact_lock($1)", cancellationToken, LockId);

        var login = _login.ToLowerInvariant();
        var current = (await transaction.QueryAsync(
            """
            SELECT password_hash FROM identity.users
            WHERE is_test_account AND blocked_at IS NULL AND email_normalized = $1
            """, row => row.GetString(0), cancellationToken, login)).FirstOrDefault();
        // Bez zmian w pliku restart nie wylogowuje.
        if (Enabled && current is not null && await _hasher.VerifyAsync(_password, current, cancellationToken)) return;

        await transaction.ExecuteAsync(
            "DELETE FROM identity.sessions WHERE user_id IN (SELECT user_id FROM identity.users WHERE is_test_account)",
            cancellationToken);
        await transaction.ExecuteAsync(
            "UPDATE identity.users SET blocked_at = now() WHERE is_test_account AND blocked_at IS NULL", cancellationToken);
        if (Enabled)
        {
            var saved = await transaction.ExecuteAsync(
                """
                INSERT INTO identity.users (user_id, email, email_normalized, password_hash, is_main_admin, is_test_account, display_name)
                VALUES ($1, $2, $3, $4, true, true, 'Testowy administrator')
                ON CONFLICT (email_normalized) DO UPDATE SET password_hash = excluded.password_hash, blocked_at = NULL, security_stamp = gen_random_uuid()
                WHERE users.is_test_account
                """, cancellationToken, Guid.CreateVersion7(), _login, login, await _hasher.HashAsync(_password, cancellationToken));
            if (saved == 0) throw new InvalidOperationException("Login testowego administratora należy do zwykłego konta.");
        }

        await transaction.CommitAsync(cancellationToken);
    }
}
