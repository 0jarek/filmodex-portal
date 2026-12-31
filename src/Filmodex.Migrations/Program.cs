using Filmodex.Data;
using Filmodex.Migrations;
using Microsoft.Extensions.Configuration;

var configuration = new ConfigurationManager();
configuration.AddEnvironmentVariables();
configuration.AddSecretFiles();
var database = DatabaseOptions.From(configuration);

try
{
    foreach (var (folder, secrets) in new[] { ("Main", false), ("Secrets", true) })
    {
        var count = await MigrationRunner.RunAsync(
            database.ConnectionString(DbRole.Migrator, configuration, secrets), folder);
        Console.WriteLine($"Baza {folder}: wykonano migracji: {count}.");
    }

    return 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception);
    return 1;
}
