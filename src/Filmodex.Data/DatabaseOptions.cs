using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Filmodex.Data;

/// <summary>Sekcja konfiguracji "Database". Hasła przychodzą osobno, z plików sekretów.</summary>
public sealed class DatabaseOptions
{
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 5432;
    public string MainDatabase { get; set; } = "filmodex";
    public string SecretsDatabase { get; set; } = "filmodex_secrets";
    public SslMode SslMode { get; set; } = SslMode.Prefer;

    /// <summary>Limit połączeń na jedną rolę w jednym procesie.</summary>
    public int MaxPoolSizePerRole { get; set; } = 3;

    public static DatabaseOptions From(IConfiguration configuration) =>
        configuration.GetSection("Database").Get<DatabaseOptions>() ?? new DatabaseOptions();

    public string ConnectionString(DbRole role, IConfiguration configuration, bool? secretsDatabase = null)
    {
        var key = DbRoles.PasswordKey(role);
        var password = configuration[key]?.Trim();
        if (string.IsNullOrEmpty(password))
            throw new InvalidOperationException($"Brak hasła bazy: sekret '{key}' jest pusty lub nie istnieje.");

        return new NpgsqlConnectionStringBuilder
        {
            Host = Host,
            Port = Port,
            Database = secretsDatabase ?? DbRoles.UsesSecretsDatabase(role) ? SecretsDatabase : MainDatabase,
            Username = DbRoles.UserName(role),
            Password = password,
            SslMode = SslMode,
            // Kerberos nie jest używany, a obraz kontenera nie ma jego biblioteki.
            GssEncryptionMode = GssEncryptionMode.Disable,
            MaxPoolSize = MaxPoolSizePerRole,
            // Kompilowanie zapytań (JIT) trwa tu dłużej niż one same. Bez niego szukanie jest trzy razy szybsze.
            // Liczniki filtrów zbierają cechy dziesiątek tysięcy plików. W domyślnych 4 MB baza sortowałaby je na dysku.
            Options = role == DbRole.Search ? "-c jit=off -c work_mem=16MB" : "-c jit=off",
            ApplicationName = AppDomain.CurrentDomain.FriendlyName,
        }.ConnectionString;
    }
}
