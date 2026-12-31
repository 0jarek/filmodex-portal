using DbUp;
using Npgsql;

namespace Filmodex.Migrations;

public static class MigrationRunner
{
    private const long LockId = 7311592026;

    /// <summary>
    /// Wykonuje brakujące skrypty z podanego katalogu. Każdy skrypt ma własną transakcję, a blokada
    /// doradcza sprawia, że dwa migratory uruchomione naraz wykonają je po kolei.
    /// </summary>
    /// <param name="last">Numer ostatniego skryptu do wykonania. Tylko testy aktualizacji zatrzymują się wcześniej, żeby dostać starszą bazę.</param>
    public static async Task<int> RunAsync(string connectionString, string folder, int last = int.MaxValue)
    {
        var prefix = $"Filmodex.Migrations.Scripts.{folder}.";
        await using var guard = new NpgsqlConnection(connectionString);
        await guard.OpenAsync();
        await ExecuteAsync(guard, $"SELECT pg_advisory_lock({LockId})");
        try
        {
            await ExecuteAsync(guard, "CREATE SCHEMA IF NOT EXISTS migrations");

            var result = DeployChanges.To
                .PostgresqlDatabase(connectionString)
                .WithScriptsEmbeddedInAssembly(
                    typeof(MigrationRunner).Assembly,
                    name => name.StartsWith(prefix, StringComparison.Ordinal) && int.Parse(name.AsSpan(prefix.Length, 4)) <= last)
                .JournalToPostgresqlTable("migrations", "applied")
                .WithVariablesDisabled()
                .WithTransactionPerScript()
                // Domyślne 30 sekund to za mało na dużą bazę i wolny dysk.
                .WithExecutionTimeout(TimeSpan.FromHours(2))
                .LogToConsole()
                .Build()
                .PerformUpgrade();

            return result.Successful
                ? result.Scripts.Count()
                : throw new InvalidOperationException($"Migracja {folder} nie powiodła się.", result.Error);
        }
        finally
        {
            await ExecuteAsync(guard, $"SELECT pg_advisory_unlock({LockId})");
        }
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 300 };
        await command.ExecuteNonQueryAsync();
    }
}
