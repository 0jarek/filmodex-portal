using System.Diagnostics;
using System.Security.Cryptography;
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

    /// <summary>Zapisuje kopię bazy do pliku i zwraca jego skrót. Do folderu pisze ten program, a nie pg_dump, bo inaczej zawieszony udział zatrzymałby także jego.</summary>
    public Task<string> DumpAsync(bool secretsDatabase, string file, Progress progress, CancellationToken cancellationToken)
    {
        var target = new NpgsqlConnectionStringBuilder(DatabaseOptions.From(configuration).ConnectionString(DbRole.Backup, configuration, secretsDatabase));
        return RunAsync("pg_dump", ["--format=custom", "--no-password", WithoutBiographies, target.Database!], "dump_failed", target, process =>
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 1);
            Copy(process.StandardOutput.BaseStream, output, progress, hash);
            // Najpierw na dysk, żeby sprawdzenie nie czytało samej pamięci podręcznej programu.
            output.Flush(true);
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }, progress, cancellationToken);
    }

    /// <summary>Czyta z folderu i rozpakowuje całą kopię, a nie sam spis treści. Zwraca skrót tego, co przeczytał.</summary>
    public Task<string> VerifyAsync(string file, Progress progress, CancellationToken cancellationToken) =>
        RunAsync("pg_restore", ["--file=/dev/null"], "verify_failed", null, process =>
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1))
            using (var target = process.StandardInput.BaseStream)
                Copy(input, target, progress, hash);
            return Convert.ToHexStringLower(hash.GetHashAndReset());
        }, progress, cancellationToken);

    private static void Copy(Stream input, Stream output, Progress progress, IncrementalHash hash)
    {
        var buffer = new byte[256 * 1024];
        while (input.Read(buffer) is var count and > 0)
        {
            hash.AppendData(buffer, 0, count);
            output.Write(buffer, 0, count);
            progress.Step();
        }
    }

    private async Task<T> RunAsync<T>(string program, string[] arguments, string error, NpgsqlConnectionStringBuilder? target, Func<Process, T> move, Progress progress, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(program, arguments) { RedirectStandardError = true, RedirectStandardOutput = target is not null, RedirectStandardInput = target is null, UseShellExecute = false };
        if (target is not null)
        {
            // Przez środowisko, bo argumenty procesu widać na liście procesów.
            start.Environment["PGHOST"] = target.Host;
            start.Environment["PGPORT"] = target.Port.ToString();
            start.Environment["PGUSER"] = target.Username;
            start.Environment["PGPASSWORD"] = target.Password;
        }

        // Bez using: przy zawieszonym zapisie wątek nadal trzyma jego strumienie.
        var process = Process.Start(start) ?? throw new BackupException(error);
        var finished = false;
        try
        {
            var message = process.StandardError.ReadToEndAsync(CancellationToken.None);
            Exception? broken = null;
            T? result = default;
            try
            {
                result = await progress.RunAsync(() => move(process), cancellationToken);
            }
            catch (IOException exception)
            {
                // Program mógł się zatrzymać pierwszy, a wtedy jego komunikat mówi więcej niż zerwany strumień.
                broken = exception;
                if (target is not null && !process.HasExited) process.Kill();
            }

            await process.WaitForExitAsync(cancellationToken);
            finished = true;
            if (process.ExitCode == 0 && broken is null) return result!;
            logger.LogError("{Program} zakończył się błędem: {Message}", program, (await message).Trim());
            // Błąd zapisu w folderze kopii to nie błąd bazy.
            throw target is not null && broken is not null ? broken : new BackupException(error);
        }
        finally
        {
            if (!process.HasExited) process.Kill();
            if (finished) process.Dispose();
        }
    }
}
