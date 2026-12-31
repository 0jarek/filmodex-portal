using System.Net;
using Filmodex.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;

namespace Filmodex.Tests;

public class DeploymentTests
{
    [Fact]
    public async Task Bootstrap_i_migracje_mozna_powtorzyc_a_haslo_wymienic()
    {
        // Osobny kontener, bo test zmienia hasła ról.
        await using var database = new DatabaseFixture();
        await database.InitializeAsync();
        await database.RunAsync(DbRole.Identity,
            "INSERT INTO identity.users (user_id, email, email_normalized) VALUES (gen_random_uuid(), 'a@example.test', 'a@example.test')");
        var oldConnection = database.ConnectionString(DbRole.Identity);

        database.Settings[DbRoles.PasswordKey(DbRole.Identity)] = "nowe";
        await database.BootstrapAsync();

        Assert.Equal(0, await database.MigrateAsync());
        Assert.Equal(1L, await database.RunAsync(DbRole.Identity, "SELECT count(*) FROM identity.users"));
        await using var connection = new NpgsqlConnection(oldConnection);
        var exception = await Assert.ThrowsAsync<PostgresException>(() => connection.OpenAsync(TestContext.Current.CancellationToken));
        Assert.Equal(PostgresErrorCodes.InvalidPassword, exception.SqlState);
    }

    [Fact]
    public async Task Dwa_migratory_naraz_nie_przeszkadzaja_sobie()
    {
        await using var database = new DatabaseFixture();
        await database.InitializeAsync();
        await database.RunAsync(DbRole.Migrator,
            "DROP SCHEMA identity, catalog, availability, user_data, backup, migrations CASCADE");

        var counts = await Task.WhenAll(
            Task.Run(database.MigrateAsync), Task.Run(database.MigrateAsync), Task.Run(database.MigrateAsync));

        var scripts = typeof(Migrations.MigrationRunner).Assembly.GetManifestResourceNames().Count(name => name.StartsWith("Filmodex.Migrations.Scripts.Main."));
        Assert.Equal([0, 0, scripts], counts.Order());
    }
}

public class ApiHealthTests(DatabaseFixture database)
{
    private static WebApplicationFactory<Program> Api(IEnumerable<KeyValuePair<string, string?>> settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            foreach (var (key, value) in settings) builder.UseSetting(key, value);
        });

    [Fact]
    public async Task Api_jest_gotowe_gdy_laczy_sie_kazda_rola()
    {
        await using var api = Api(database.Settings);
        using var client = api.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready", TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal("""{"name":"Filmodex"}""", await client.GetStringAsync("/api/info", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Zle_haslo_jednej_roli_oznacza_brak_gotowosci_bez_szczegolow()
    {
        await using var api = Api(new Dictionary<string, string?>(database.Settings) { ["db_search"] = "zle" });
        using var client = api.CreateClient();
        var response = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("unavailable", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live", TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task Brak_hasla_zatrzymuje_start()
    {
        await using var api = Api(new Dictionary<string, string?>(database.Settings) { ["db_search"] = "" });
        var exception = Assert.ThrowsAny<Exception>(() => api.CreateClient());
        Assert.Contains("db_search", exception.ToString());
    }
}
