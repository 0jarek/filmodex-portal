using System.Security.Cryptography;
using System.Text;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Plugin;

public sealed record InstanceSecret(string Slot, byte[] Ciphertext, byte[] Value);
public sealed record InstanceRow(
    Guid InstanceId, string Name, string Status, string? JellyfinVersion, string? PluginVersion,
    DateTime CreatedAt, DateTime? LastSeenAt, DateTime? LastSyncAt, int CopyCount, int PendingCount, DateTime? LastRunAt, DateTime? ComparedAt, DateTime? PartialAt)
{
    /// <summary>Plugin pyta portal co 15 minut, więc po godzinie ciszy coś jest nie tak.</summary>
    public static readonly TimeSpan Silence = TimeSpan.FromHours(1);

    /// <summary>Aktywny serwer przestał się odzywać. To co innego niż serwer, który odpowiada, ale nie może odczytać części dysków (PartialAt).</summary>
    public bool IsSilent => Status == "active" && LastSeenAt < DateTime.UtcNow - Silence;
}

public sealed record RegistrationResult(Guid InstanceId, string Secret, string Status);

/// <summary>Instancje, kody rejestracji, sekrety i nonce. Nazwa i wersje są w bazie głównej.</summary>
public sealed class InstanceStore(
    [FromKeyedServices(DbRole.SecretsApi)] NpgsqlDataSource secrets,
    [FromKeyedServices(DbRole.Availability)] NpgsqlDataSource availability,
    SecretCipher cipher)
{
    /// <summary>Tworzy kod ważny 24 godziny. Null, gdy podana instancja nie istnieje.</summary>
    public async Task<(string Code, DateTime ExpiresAt)?> CreateCodeAsync(
        Guid? instanceId, Guid createdBy, CancellationToken cancellationToken)
    {
        await using var connection = await secrets.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (instanceId is { } id)
        {
            if (await LockAsync(transaction, id, cancellationToken) is null) return null;
            // Dla jednej instancji działa tylko najnowszy kod.
            await DeleteUnusedCodesAsync(transaction, id, cancellationToken);
        }

        var code = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var expiresAt = (await transaction.QueryAsync(
            """
            INSERT INTO integration.registration_codes (code_hash, instance_id, created_by, expires_at)
            VALUES ($1, $2::uuid, $3, now() + interval '24 hours') RETURNING expires_at
            """, row => row.GetDateTime(0), cancellationToken, CodeHash(code), instanceId, createdBy)).Single();
        await transaction.CommitAsync(cancellationToken);
        return (code, expiresAt);
    }

    /// <summary>Zużywa kod i wydaje sekret. Null, gdy kod jest nieznany, zużyty lub wygasł.</summary>
    public async Task<RegistrationResult?> RegisterAsync(
        string code, string name, string jellyfinVersion, string pluginVersion, CancellationToken cancellationToken)
    {
        await using var connection = await secrets.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        // Warunek i zapis w jednym poleceniu: z równoczesnych żądań tylko jedno dostanie wiersz.
        var used = await transaction.QueryAsync(
            """
            UPDATE integration.registration_codes SET used_at = now()
            WHERE code_hash = $1 AND used_at IS NULL AND expires_at > now() RETURNING instance_id
            """, row => row.Nullable<Guid?>(0), cancellationToken, CodeHash(code));
        if (used.Count == 0) return null;

        var instanceId = used[0] ?? Guid.NewGuid();
        string status;
        if (used[0] is null)
        {
            status = "pending";
            await transaction.ExecuteAsync(
                "INSERT INTO integration.instances (instance_id, status) VALUES ($1, $2)", cancellationToken, instanceId, status);
        }
        else
        {
            // Cofnięta instancja po ponownym podłączeniu znów czeka na zatwierdzenie.
            status = await LockAsync(transaction, instanceId, cancellationToken) == "revoked" ? "pending" : "";
            status = (await transaction.QueryAsync(
                """
                UPDATE integration.instances SET status = coalesce(nullif($2, ''), status), updated_at = now()
                WHERE instance_id = $1 RETURNING status
                """, row => row.GetString(0), cancellationToken, instanceId, status)).Single();
            await transaction.ExecuteAsync(
                "DELETE FROM integration.instance_secrets WHERE instance_id = $1", cancellationToken, instanceId);
        }

        var secret = RandomNumberGenerator.GetBytes(32);
        var (ciphertext, keyVersion) = cipher.Encrypt(secret, Context(instanceId));
        await transaction.ExecuteAsync(
            """
            INSERT INTO integration.instance_secrets (instance_id, slot, ciphertext, key_version)
            VALUES ($1, 'current', $2, $3)
            """, cancellationToken, instanceId, ciphertext, keyVersion);

        // Baza główna przed zatwierdzeniem bazy sekretów: gdy się nie uda, kod pozostanie nieużyty.
        // Odwrotna awaria zostawi najwyżej nieużywany wiersz z nazwą, którego nikt nie pokazuje.
        await availability.ExecuteAsync(
            """
            INSERT INTO availability.instances (instance_id, name, jellyfin_version, plugin_version)
            VALUES ($1, $2, $3, $4)
            ON CONFLICT (instance_id) DO UPDATE SET
                jellyfin_version = excluded.jellyfin_version, plugin_version = excluded.plugin_version
            """, cancellationToken, instanceId, name, jellyfinVersion, pluginVersion);
        await transaction.CommitAsync(cancellationToken);
        return new RegistrationResult(instanceId, Convert.ToBase64String(secret), status);
    }

    public async Task<IReadOnlyList<InstanceSecret>> GetSecretsAsync(Guid instanceId, CancellationToken cancellationToken) =>
        await secrets.QueryAsync(
            """
            SELECT slot, ciphertext, key_version FROM integration.instance_secrets
            WHERE instance_id = $1 AND (expires_at IS NULL OR expires_at > now())
            """,
            row =>
            {
                var ciphertext = row.GetFieldValue<byte[]>(1);
                return new InstanceSecret(
                    row.GetString(0), ciphertext, cipher.Decrypt(ciphertext, row.GetString(2), Context(instanceId)));
            }, cancellationToken, instanceId);

    /// <summary>
    /// Kończy uwierzytelnienie po poprawnym podpisie: zapisuje nonce, a pierwszy raz użyty nowy sekret
    /// czyni obowiązującym. Zwraca stan instancji albo kod błędu.
    /// </summary>
    public async Task<(string? Status, string? Error)> AcceptAsync(
        Guid instanceId, InstanceSecret used, string nonce, CancellationToken cancellationToken)
    {
        await using var connection = await secrets.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var status = await LockAsync(transaction, instanceId, cancellationToken);

        // Od odczytu sekretu mogło minąć ponowne podłączenie lub rotacja, więc sprawdzamy go pod blokadą.
        var slot = (await transaction.QueryAsync(
            """
            SELECT slot FROM integration.instance_secrets
            WHERE instance_id = $1 AND ciphertext = $2 AND (expires_at IS NULL OR expires_at > now())
            """, row => row.GetString(0), cancellationToken, instanceId, used.Ciphertext)).FirstOrDefault();
        if (status is null || slot is null) return (null, "invalid_signature");

        // Znacznik czasu może wyprzedzać zegar portalu o 5 minut i być ważny przez kolejne 5, stąd zapas.
        var fresh = await transaction.ExecuteAsync(
            """
            INSERT INTO integration.used_nonces (instance_id, nonce, expires_at)
            VALUES ($1, $2, now() + interval '15 minutes') ON CONFLICT DO NOTHING
            """, cancellationToken, instanceId, nonce);
        if (fresh == 0) return (null, "replayed_nonce");

        if (slot == "pending")
        {
            await transaction.ExecuteAsync(
                "DELETE FROM integration.instance_secrets WHERE instance_id = $1 AND slot = 'current'", cancellationToken, instanceId);
            await transaction.ExecuteAsync(
                "UPDATE integration.instance_secrets SET slot = 'current', expires_at = NULL WHERE instance_id = $1",
                cancellationToken, instanceId);
        }

        await transaction.ExecuteAsync(
            """
            UPDATE integration.instances SET last_seen_at = now()
            WHERE instance_id = $1 AND (last_seen_at IS NULL OR last_seen_at < now() - interval '1 minute')
            """, cancellationToken, instanceId);
        await transaction.CommitAsync(cancellationToken);
        return (status, null);
    }

    /// <summary>Wydaje nowy sekret, ważny 24 godziny do pierwszego użycia. Null, gdy użyty sekret stracił ważność.</summary>
    public async Task<string?> RotateAsync(Guid instanceId, InstanceSecret used, CancellationToken cancellationToken)
    {
        var secret = RandomNumberGenerator.GetBytes(32);
        var (ciphertext, keyVersion) = cipher.Encrypt(secret, Context(instanceId));
        await using var connection = await secrets.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await LockAsync(transaction, instanceId, cancellationToken);
        var saved = await transaction.ExecuteAsync(
            """
            INSERT INTO integration.instance_secrets (instance_id, slot, ciphertext, key_version, expires_at)
            SELECT instance_id, 'pending', $3, $4, now() + interval '24 hours' FROM integration.instance_secrets
            WHERE instance_id = $1 AND slot = 'current' AND ciphertext = $2
            ON CONFLICT (instance_id, slot) DO UPDATE SET ciphertext = excluded.ciphertext,
                key_version = excluded.key_version, created_at = now(), expires_at = excluded.expires_at
            """, cancellationToken, instanceId, used.Ciphertext, ciphertext, keyVersion);
        if (saved == 0) return null;
        await transaction.CommitAsync(cancellationToken);
        return Convert.ToBase64String(secret);
    }

    /// <summary>Zapisuje wersje podane przez plugin. Null zostawia poprzednią.</summary>
    public Task SaveVersionsAsync(Guid instanceId, string? jellyfin, string? plugin, CancellationToken cancellationToken) =>
        jellyfin is null && plugin is null ? Task.CompletedTask : availability.ExecuteAsync(
            """
            UPDATE availability.instances SET jellyfin_version = coalesce($2::text, jellyfin_version), plugin_version = coalesce($3::text, plugin_version)
            WHERE instance_id = $1 AND (coalesce($2::text, jellyfin_version), coalesce($3::text, plugin_version)) IS DISTINCT FROM (jellyfin_version, plugin_version)
            """, cancellationToken, instanceId, jellyfin, plugin);

    /// <summary>Kiedy który serwer ostatnio się odezwał.</summary>
    public async Task<Dictionary<Guid, DateTime?>> LastSeenAsync(CancellationToken cancellationToken) => (await secrets.QueryAsync(
        "SELECT instance_id, last_seen_at FROM integration.instances", row => (row.GetGuid(0), row.Nullable<DateTime?>(1)), cancellationToken)).ToDictionary();

    public async Task<IReadOnlyList<InstanceRow>> ListAsync(CancellationToken cancellationToken)
    {
        var names = (await availability.QueryAsync(
            """
            SELECT i.instance_id, i.name, i.jellyfin_version, i.plugin_version, i.last_sync_at,
                count(c.media_id) FILTER (WHERE c.type <> 'series')::int, count(*) FILTER (WHERE c.type <> 'episode' AND c.pending_reason <> 'ignored')::int, i.last_run_at, i.compared_at, i.partial_at
            FROM availability.instances i
            LEFT JOIN availability.copies c ON c.instance_id = i.instance_id AND c.removed_at IS NULL
            GROUP BY i.instance_id
            """,
            row => (Id: row.GetGuid(0), Name: row.GetString(1), Jellyfin: row.Nullable<string>(2), Plugin: row.Nullable<string>(3),
                LastSyncAt: row.Nullable<DateTime?>(4), Copies: row.GetInt32(5), Pending: row.GetInt32(6),
                LastRunAt: row.Nullable<DateTime?>(7), ComparedAt: row.Nullable<DateTime?>(8), PartialAt: row.Nullable<DateTime?>(9)),
            cancellationToken)).ToDictionary(row => row.Id);
        return await secrets.QueryAsync(
            "SELECT instance_id, status, created_at, last_seen_at FROM integration.instances ORDER BY created_at",
            row =>
            {
                var id = row.GetGuid(0);
                var info = names.GetValueOrDefault(id);
                return new InstanceRow(id, info.Name ?? id.ToString(), row.GetString(1), info.Jellyfin, info.Plugin,
                    row.GetDateTime(2), row.Nullable<DateTime?>(3), info.LastSyncAt, info.Copies, info.Pending, info.LastRunAt, info.ComparedAt, info.PartialAt);
            }, cancellationToken);
    }

    /// <summary>
    /// Zmienia stan, jeśli przejście jest dozwolone. Ponowienie tego samego stanu jest poprawne, żeby po
    /// częściowej awarii dało się dokończyć zapis w bazie głównej.
    /// </summary>
    public async Task<bool> SetStatusAsync(Guid instanceId, string status, CancellationToken cancellationToken)
    {
        string[] from = status switch
        {
            "active" => ["pending", "blocked", "active"],
            "blocked" => ["active", "blocked"],
            "revoked" => ["pending", "active", "blocked", "revoked"],
            _ => [],
        };
        await using var connection = await secrets.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var changed = await transaction.ExecuteAsync(
            "UPDATE integration.instances SET status = $2, updated_at = now() WHERE instance_id = $1 AND status = ANY($3)",
            cancellationToken, instanceId, status, from);
        if (changed == 0) return false;
        if (status == "revoked") await DeleteUnusedCodesAsync(transaction, instanceId, cancellationToken);
        await SetActiveAsync(instanceId, status == "active", cancellationToken);
        if (status == "revoked") await EndLinksAsync(instanceId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>
    /// Wyrównuje is_active w bazie głównej ze stanem w bazie sekretów, np. po awarii między zapisami.
    /// Blokada wiersza nie pozwala wyprzedzić równoczesnej zmiany stanu.
    /// </summary>
    public async Task ReconcileAsync(CancellationToken cancellationToken)
    {
        var ids = await secrets.QueryAsync(
            "SELECT instance_id FROM integration.instances", row => row.GetGuid(0), cancellationToken);
        foreach (var id in ids)
        {
            await using var connection = await secrets.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            var status = await LockAsync(transaction, id, cancellationToken);
            await SetActiveAsync(id, status == "active", cancellationToken);
            if (status == "revoked") await EndLinksAsync(id, cancellationToken);
        }
    }

    /// <summary>Cofnięty serwer traci powiązania kont. Blokada ich nie rusza.</summary>
    private Task EndLinksAsync(Guid instanceId, CancellationToken cancellationToken) =>
        availability.ExecuteAsync("SELECT availability.end_links($1, NULL)", cancellationToken, instanceId);

    private Task SetActiveAsync(Guid instanceId, bool active, CancellationToken cancellationToken) =>
        availability.ExecuteAsync(
            "UPDATE availability.instances SET is_active = $2 WHERE instance_id = $1 AND is_active <> $2",
            cancellationToken, instanceId, active);

    private static async Task<string?> LockAsync(
        NpgsqlTransaction transaction, Guid instanceId, CancellationToken cancellationToken) =>
        (await transaction.QueryAsync("SELECT status FROM integration.instances WHERE instance_id = $1 FOR UPDATE",
            row => row.GetString(0), cancellationToken, instanceId)).FirstOrDefault();

    private static Task DeleteUnusedCodesAsync(
        NpgsqlTransaction transaction, Guid instanceId, CancellationToken cancellationToken) =>
        transaction.ExecuteAsync("DELETE FROM integration.registration_codes WHERE instance_id = $1 AND used_at IS NULL",
            cancellationToken, instanceId);

    private static byte[] CodeHash(string code) => SHA256.HashData(Encoding.UTF8.GetBytes(code));

    private static string Context(Guid instanceId) => $"instance-secret|{instanceId}";
}
