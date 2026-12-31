using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace Filmodex.Tests;

/// <summary>Skrypt odtwarzania na podstawionym poleceniu docker: żadna niepewna odpowiedź bazy nie może skończyć się zamianą baz.</summary>
[System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
public sealed class RestoreScriptTests : IDisposable
{
    /// <summary>Zapisuje wywołania i odpowiada tak, jak każe zmienna AWARIA.</summary>
    private const string Docker = """
        #!/bin/sh
        echo "$*" >>"$DZIENNIK"
        case "$*" in
            *"compose ps"*) echo web; echo api; [ "$AWARIA" != ps ] ;;
            *pg_restore*) cat >/dev/null ;;
            *to_regclass*) case "$AWARIA" in users) exit 1 ;; users-puste) ;; users-dziwne) echo "t t" ;; nowa) echo f ;; *) echo t ;; esac ;;
            *"-d odtwarzana -c"*migrations.applied*) case "$AWARIA" in main) echo 0001_a.sql; exit 1 ;; main-puste) ;; main-nowsza) echo 0001_a.sql; echo 0002_b.sql ;; main-nieznana) echo nieznany ;; *) echo 0001_a.sql ;; esac ;;
            *"-d odtwarzana_secrets -c"*migrations.applied*) case "$AWARIA" in secrets) echo 0001_s.sql; exit 1 ;; secrets-puste) ;; *) echo 0001_s.sql ;; esac ;;
            *psql*" -c "*) ;;
            *psql*) cat >>"$DZIENNIK" ;;
        esac
        """;

    private readonly string _root = Directory.CreateTempSubdirectory("odtwarzanie").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    private void Write(string path, string text)
    {
        path = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static string Sum(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private async Task<(int Code, string Calls, string Errors)> RestoreAsync(string fault, params string[] options)
    {
        foreach (var name in new[] { "restore.sh", "common.sh" }) Write("scripts/" + name, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "scripts", name)));
        Write("scripts/backup.sh", "echo KOPIA >>\"$DZIENNIK\"\n[ \"$AWARIA\" != kopia ]\n");
        Write("scripts/pictures.sh", "echo OBRAZKI \"$1\" >>\"$DZIENNIK\"\n[ \"$AWARIA\" != obrazki ]\n");
        Write("src/Filmodex.Migrations/Scripts/Main/0001_a.sql", "");
        Write("src/Filmodex.Migrations/Scripts/Secrets/0001_s.sql", "");
        Write("secrets/api_encryption_keys", "v1:a\n");
        Write("secrets/worker_encryption_key", "b\n");
        var files = new Dictionary<string, string> { ["filmodex.dump"] = "x", ["filmodex_secrets.dump"] = "y", ["klucze.sha256"] = fault == "klucze-puste" ? "" : $"{Sum("v1:a")}\n{Sum("b")}\n" };
        foreach (var (name, text) in files) Write("kopia/" + name, text);
        Write("kopia/SHA256SUMS", string.Concat(files.Select(file => $"{Sum(file.Value)}  {file.Key}\n")));
        Write("bin/docker", Docker);
        File.SetUnixFileMode(Path.Combine(_root, "bin/docker"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var log = Path.Combine(_root, "dziennik");
        var start = new ProcessStartInfo("sh", ["scripts/restore.sh", "kopia", "--tak", .. options]) { WorkingDirectory = _root, RedirectStandardError = true, RedirectStandardOutput = true };
        start.Environment["PATH"] = Path.Combine(_root, "bin") + ":" + Environment.GetEnvironmentVariable("PATH");
        (start.Environment["DZIENNIK"], start.Environment["AWARIA"]) = (log, fault);
        start.Environment.Remove("FILMODEX_SECRETS_DIR");
        using var process = Process.Start(start)!;
        var (output, errors) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
        await process.WaitForExitAsync();
        await output;
        return (process.ExitCode, File.Exists(log) ? await File.ReadAllTextAsync(log) : "", await errors);
    }

    [Theory]
    [InlineData("users", "nie odpowiedziała")]
    [InlineData("users-puste", "nie wiadomo")]
    [InlineData("users-dziwne", "nie wiadomo")]
    [InlineData("kopia", "nie udało się zapisać")]
    [InlineData("main", "nie odpowiedziała")]
    [InlineData("main-puste", "nie ma listy migracji")]
    [InlineData("main-nowsza", "nowszej wersji")]
    [InlineData("main-nieznana", "nowszej wersji")]
    [InlineData("secrets", "nie odpowiedziała")]
    [InlineData("secrets-puste", "nie ma listy migracji")]
    [InlineData("ps", "co jest uruchomione")]
    [InlineData("klucze-puste", "listy kluczy")]
    public async Task Niepewna_odpowiedz_przerywa_przed_zamiana_baz(string fault, string reason)
    {
        var (code, calls, errors) = await RestoreAsync(fault);
        Assert.NotEqual(0, code);
        Assert.Contains(reason, errors);
        Assert.DoesNotContain("RENAME", calls);
        Assert.DoesNotContain("zastapiona", calls);
        // Co zostało zatrzymane, rusza z powrotem.
        Assert.Equal(calls.Contains("compose stop"), calls.Contains("compose start web api"));
    }

    [Fact]
    public async Task Kopie_ratunkowa_pomija_tylko_nowa_instalacja_albo_wyrazna_opcja()
    {
        var usual = await RestoreAsync("");
        Assert.True(usual.Code == 0, usual.Errors);
        Assert.True(usual.Calls.IndexOf("KOPIA") is > 0 and var saved && saved < usual.Calls.IndexOf("RENAME"));
        // Obrazki dopiero po zamianie baz, bo ich magazyn należy do odtworzonego portalu.
        Assert.True(usual.Calls.IndexOf("OBRAZKI restore") > usual.Calls.IndexOf("RENAME"));
        File.Delete(Path.Combine(_root, "dziennik"));
        var without = await RestoreAsync("obrazki");
        Assert.Equal(0, without.Code);
        Assert.Contains("pictures.sh restore", without.Errors);
        foreach (var (fault, options) in new (string, string[])[] { ("nowa", []), ("users", ["--bez-kopii"]) })
        {
            File.Delete(Path.Combine(_root, "dziennik"));
            var (code, calls, errors) = await RestoreAsync(fault, options);
            Assert.True(code == 0, errors);
            Assert.DoesNotContain("KOPIA", calls);
            Assert.Contains("RENAME", calls);
        }
    }
}
