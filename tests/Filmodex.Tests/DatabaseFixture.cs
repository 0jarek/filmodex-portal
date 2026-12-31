using System.Text;
using Docker.DotNet;
using Filmodex.Data;
using Filmodex.Migrations;
using Filmodex.Pictures;
using Filmodex.Tests;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(DatabaseFixture))]

namespace Filmodex.Tests;

/// <summary>PostgreSQL w kontenerze, przygotowany tym samym skryptem i migracjami co wdrożenie.</summary>
public class DatabaseFixture : IAsyncLifetime
{
    private PostgreSqlContainer _container = NewContainer();

    private static PostgreSqlContainer NewContainer() => new PostgreSqlBuilder("postgres:18").Build();

    public Dictionary<string, string?> Settings { get; } = [];

    /// <summary>Folder obrazków tej bazy.</summary>
    public string PictureFolder { get; } = Directory.CreateTempSubdirectory("obrazki").FullName;

    /// <summary>Ten sam magazyn, którego używa API na tej bazie.</summary>
    public PictureLibrary Pictures() => new(new FolderStore(PictureFolder), NpgsqlDataSource.Create(ConnectionString(DbRole.Catalog)), NullLogger<PictureLibrary>.Instance);

    public async ValueTask InitializeAsync()
    {
        // Docker losuje port z tej samej puli co zwykłe połączenia, więc czasem trafia na zajęty. Wtedy próbuje nowy kontener.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await _container.StartAsync();
                break;
            }
            catch (DockerApiException error) when (attempt < 5 && error.Message.Contains("address already in use"))
            {
                await _container.DisposeAsync();
                _container = NewContainer();
            }
        }

        Settings["Database:Host"] = _container.Hostname;
        Settings["Database:Port"] = _container.GetMappedPublicPort(5432).ToString();
        foreach (var role in Enum.GetValues<DbRole>())
            Settings[DbRoles.PasswordKey(role)] = $"haslo ' \" \\ {role}";

        Settings["Pictures:Folder"] = PictureFolder;
        Settings["setup_code"] = "kod-startowy";
        Settings["api_encryption_keys"] = "v1:" + Convert.ToBase64String(new byte[32]);

        Settings["worker_encryption_key"] = Convert.ToBase64String([.. Enumerable.Range(1, 32).Select(number => (byte)number)]);

        await _container.CopyAsync(
            await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "bootstrap.sh")), "/tmp/bootstrap.sh");
        await BootstrapAsync();
        await MigrateAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _container.DisposeAsync();
        Directory.Delete(PictureFolder, true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Uruchamia db/bootstrap.sh z hasłami z <see cref="Settings"/>.</summary>
    public async Task BootstrapAsync()
    {
        foreach (var role in Enum.GetValues<DbRole>())
        {
            var key = DbRoles.PasswordKey(role);
            await _container.CopyAsync(Encoding.UTF8.GetBytes(Settings[key]!), $"/tmp/secrets/{key}");
        }

        var result = await _container.ExecAsync(
            ["env", "PGUSER=postgres", "SECRETS_DIR=/tmp/secrets", "sh", "/tmp/bootstrap.sh"]);
        Assert.True(result.ExitCode == 0, result.Stderr);
    }

    public async Task<int> MigrateAsync() =>
        await MigrationRunner.RunAsync(ConnectionString(DbRole.Migrator, false), "Main")
        + await MigrationRunner.RunAsync(ConnectionString(DbRole.Migrator, true), "Secrets");

    /// <summary>Główna baza od nowa, taka jak w wersji portalu z tym numerem ostatniej migracji. Baza sekretów zostaje.</summary>
    public async Task RestartAsync(int last)
    {
        await RunAsync(DbRole.Migrator, "DROP SCHEMA identity, catalog, availability, user_data, backup, migrations CASCADE");
        // Nowa baza to nowy portal, a magazyn poprzedniego jest dla niego cudzy.
        foreach (var part in Directory.GetDirectories(PictureFolder)) Directory.Delete(part, true);
        File.Delete(Path.Combine(PictureFolder, PictureName.Marker));
        Assert.Equal(last, await MigrationRunner.RunAsync(ConnectionString(DbRole.Migrator, false), "Main", last));
    }

    public string ConnectionString(DbRole role, bool? secretsDatabase = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(Settings).Build();
        return DatabaseOptions.From(configuration).ConnectionString(role, configuration, secretsDatabase)
            + ";Pooling=false";
    }

    public async Task<object?> RunAsync(DbRole role, string sql, bool? secretsDatabase = null)
    {
        await using var connection = new NpgsqlConnection(ConnectionString(role, secretsDatabase));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    public async Task AssertDeniedAsync(DbRole role, string sql, bool? secretsDatabase = null)
    {
        var exception = await Assert.ThrowsAsync<PostgresException>(() => RunAsync(role, sql, secretsDatabase));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, exception.SqlState);
    }
}
