using Filmodex.Data;
using Npgsql;
using Sodium;

namespace Filmodex.Worker.Mail;

/// <summary>Klucz prywatny workera z pliku worker_encryption_key. Część publiczną worker podaje API przez bazę sekretów.</summary>
public sealed class WorkerKey
{
    private readonly string _mark;

    public WorkerKey(IConfiguration configuration)
    {
        const string name = "worker_encryption_key";
        var key = new byte[32];
        if (!Convert.TryFromBase64String(configuration[name]?.Trim() ?? "", key, out var length) || length != 32)
            throw new InvalidOperationException($"Sekret '{name}' jest pusty lub nieprawidłowy. Uruchom scripts/init-secrets.sh.");
        _mark = KeyMarks.Of(configuration[name]!.Trim());
        Pair = PublicKeyBox.GenerateKeyPair(key);
        Version = WorkerSeal.KeyVersion(Pair.PublicKey);
    }

    public KeyPair Pair { get; }
    public string Version { get; }

    public async Task PublishAsync(NpgsqlDataSource database, CancellationToken cancellationToken)
    {
        await KeyMarks.SaveAsync(database, "worker", [_mark], cancellationToken);
        await database.ExecuteAsync(
        """
        INSERT INTO integration.worker_public_key (key_version, public_key) VALUES ($1, $2)
        ON CONFLICT (only_row) DO UPDATE SET key_version = excluded.key_version, public_key = excluded.public_key
        WHERE worker_public_key.key_version <> excluded.key_version
        """, cancellationToken, Version, Pair.PublicKey);
    }
}
