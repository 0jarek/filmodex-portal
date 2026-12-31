using System.Security.Cryptography;
using System.Text;
using Filmodex.Data;
using Filmodex.Worker.Mail;
using Npgsql;

namespace Filmodex.Worker.Vod;

/// <summary>Zapisany klucz jednej usługi. Odszyfrowuje go tylko worker.</summary>
public sealed class SourceKey(NpgsqlDataSource secrets, WorkerKey workerKey, string name)
{
    /// <summary>Zaszyfrowana postać, do sprawdzenia, czy klucz się w międzyczasie nie zmienił.</summary>
    public async Task<byte[]?> StoredAsync(CancellationToken cancellationToken) => (await secrets.QueryAsync(
        "SELECT ciphertext FROM integration.worker_secrets WHERE name = $1", row => row.GetFieldValue<byte[]>(0), cancellationToken, name)).FirstOrDefault();

    public string Open(byte[]? ciphertext, string? context = null)
    {
        try
        {
            if (ciphertext is not null) return Encoding.UTF8.GetString(WorkerSeal.Open(ciphertext, workerKey.Pair, context ?? name));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Klucz zapisany dla innego klucza workera. Dla administratora to ten sam przypadek: trzeba wpisać go od nowa.
        }

        throw new SourceException(SourceException.InvalidKey);
    }

    public static bool Same(byte[]? first, byte[]? second) => CryptographicOperations.FixedTimeEquals(first, second);
}
