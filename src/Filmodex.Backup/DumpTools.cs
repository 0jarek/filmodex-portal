using System.Diagnostics;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Backup;

public sealed class BackupException(string code, string? details = null) : Exception(details ?? code)
{
    /// <summary>Kod, który panel zamienia na zdanie.</summary>
    public string Code => code;
}

/// <summary>Uruchamia pg_dump i pg_restore. Ten sam format zapisuje backup.sh, a odtwarza restore.sh.</summary>
public sealed class DumpTools(IConfiguration configuration, ILogger<DumpTools> logger)
{
    public string SecretsConnection => DatabaseOptions.From(configuration).ConnectionString(DbRole.Backup, configuration, true);

    /// <summary>Biografie są w bazie najwyżej dobę, więc w kopii jest sama pusta tabela. To samo robi backup.sh.</summary>
    private const string WithoutBiographies = "--exclude-table-data=catalog.person_biographies";

    public Task DumpAsync(bool secretsDatabase, string file, CancellationToken cancellationToken)
    {
        var target = new NpgsqlConnectionStringBuilder(DatabaseOptions.From(configuration).ConnectionString(DbRole.Backup, configuration, secretsDatabase));
        return RunAsync("pg_dump", ["--format=custom", "--no-password", WithoutBiographies, "--file=" + file, target.Database!], "dump_failed", target, cancellationToken);
    }

    /// <summary>Czyta i rozpakowuje całą kopię, a nie sam spis treści.</summary>
    public Task VerifyAsync(string file, CancellationToken cancellationToken) =>
        RunAsync("pg_restore", ["--file=/dev/null", file], "verify_failed", null, cancellationToken);

    private async Task RunAsync(string program, string[] arguments, string error, NpgsqlConnectionStringBuilder? target, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(program, arguments) { RedirectStandardError = true, UseShellExecute = false };
        if (target is not null)
        {
            // Przez środowisko, bo argumenty procesu widać na liście procesów.
            start.Environment["PGHOST"] = target.Host;
            start.Environment["PGPORT"] = target.Port.ToString();
            start.Environment["PGUSER"] = target.Username;
            start.Environment["PGPASSWORD"] = target.Password;
        }

        using var process = Process.Start(start) ?? throw new BackupException(error);
        try
        {
            var message = await process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            if (process.ExitCode == 0) return;
            logger.LogError("{Program} zakończył się błędem: {Message}", program, message.Trim());
            throw new BackupException(error);
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }
}
