using System.Text.Json;
using Filmodex.Api.Backups;
using Filmodex.Backup;
using Filmodex.Data;
using Filmodex.Pictures;
using Filmodex.Worker.Mail;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Filmodex.Tests;

public class BackupPlanTests
{
    private static readonly BackupSchedule Nightly = new(null, 3, 0, "Europe/Warsaw");

    private static DateTimeOffset Utc(int year, int month, int day, int hour = 0, int minute = 0) => new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    [Fact]
    public void Terminy_sa_w_strefie_administratora_takze_przy_zmianie_czasu()
    {
        // Zimą 3:00 w Warszawie to 2:00 UTC, latem 1:00.
        Assert.Equal(Utc(2026, 1, 10, 2), Nightly.Next(Utc(2026, 1, 10, 1, 59)));
        Assert.Equal(Utc(2026, 7, 10, 1), Nightly.Next(Utc(2026, 7, 9, 12)));
        Assert.Equal(Utc(2026, 7, 9, 1), Nightly.Last(Utc(2026, 7, 9, 12)));
        // 29 marca 2026 nie ma godziny 2:30, a 25 października jest dwa razy.
        var gap = Nightly with { Hour = 2, Minute = 30 };
        Assert.Equal(Utc(2026, 3, 29, 1, 30), gap.Next(Utc(2026, 3, 28, 12)));
        Assert.Equal(Utc(2026, 3, 30, 0, 30), gap.Next(Utc(2026, 3, 29, 12)));
        Assert.Equal(Utc(2026, 10, 26, 1, 30), gap.Next(Utc(2026, 10, 25, 12)));
    }

    [Fact]
    public void Termin_tygodniowy_trafia_w_wybrany_dzien()
    {
        var sundays = Nightly with { Weekday = 7 };
        Assert.Equal(Utc(2026, 1, 11, 2), sundays.Next(Utc(2026, 1, 5)));
        Assert.Equal(Utc(2026, 1, 11, 2), sundays.Last(Utc(2026, 1, 18, 1)));
        Assert.Equal(Utc(2026, 1, 18, 2), sundays.Next(Utc(2026, 1, 11, 2)));
    }

    [Fact]
    public void Rotacja_przez_dwa_lata_zostawia_dni_tygodnie_i_miesiace()
    {
        var rotation = new BackupRotation(7, 4, 6);
        HashSet<DateTimeOffset> kept = [];
        var now = Utc(2025, 1, 1);
        for (var day = 0; day < 730; day++)
        {
            now = Nightly.Next(now);
            kept = rotation.Keep([.. kept, now], Nightly);
            Assert.Contains(now, kept);
        }

        var dates = kept.Select(copy => Nightly.Local(copy).Date).Order().ToList();
        // Ostatnia kopia: 31 grudnia 2026.
        Assert.Equal(new DateTime(2026, 12, 31), dates[^1]);
        Assert.Equal(7, dates.Count(date => date >= new DateTime(2026, 12, 25)));
        // Ostatni dzień każdego z sześciu miesięcy, a niedziele z ostatnich tygodni.
        foreach (var month in (int[])[7, 8, 9, 10, 11, 12]) Assert.Contains(new DateTime(2026, month, DateTime.DaysInMonth(2026, month)), dates);
        foreach (var day in (int[])[13, 20, 27]) Assert.Contains(new DateTime(2026, 12, day), dates);
        Assert.Equal(14, dates.Count);
        Assert.Equal(kept.Order(), rotation.Preview(Nightly, now).Order());
    }

    [Fact]
    public void Przerwa_w_kopiach_nie_kasuje_starych()
    {
        // Portal był wyłączony przez rok. Liczą się dni, w których była kopia, a nie kalendarz.
        DateTimeOffset[] old = [Utc(2025, 1, 1, 2), Utc(2025, 1, 2, 2), Utc(2025, 1, 3, 2)];
        Assert.Equal(4, new BackupRotation(7, 0, 0).Keep([.. old, Utc(2026, 1, 1, 2)], Nightly).Count);
        // Kilka kopii z jednego dnia to jeden dzień. Zostaje najnowsza.
        Assert.Equal([Utc(2026, 1, 1, 9)], new BackupRotation(1, 1, 1).Keep([Utc(2026, 1, 1, 2), Utc(2026, 1, 1, 9)], Nightly));
    }

    [Fact]
    public void Ten_sam_dysk_jest_rozpoznawany_tylko_na_pewno()
    {
        const string info = "1 0 8:2 / / rw - ext4 /dev/sda2 rw\n2 1 8:17 /x /backup rw - ext4 /dev/sdb1 rw\n3 1 0:50 / /backup/sub rw - nfs4 nas:/x rw";
        Assert.Equal("8:17", Disks.DeviceOf("/backup", info));
        Assert.Equal("8:2", Disks.DeviceOf("/backupy", info));

        var sys = Directory.CreateTempSubdirectory().FullName;
        foreach (var disk in (string[])["sda/sda1", "sda/sda2", "sdb/sdb1", "dm-0/slaves"]) Directory.CreateDirectory(Path.Combine(sys, "dev", disk));
        foreach (var part in (string[])["sda/sda1", "sda/sda2", "sdb/sdb1"]) File.WriteAllText(Path.Combine(sys, "dev", part, "partition"), "1");
        foreach (var (number, disk) in (( string, string)[])[("8:1", "sda/sda1"), ("8:2", "sda/sda2"), ("8:17", "sdb/sdb1"), ("253:0", "dm-0")])
            Directory.CreateSymbolicLink(Path.Combine(sys, number), Path.Combine(sys, "dev", disk));
        Directory.CreateSymbolicLink(Path.Combine(sys, "dev", "dm-0", "slaves", "sda1"), Path.Combine(sys, "dev", "sda", "sda1"));
        Assert.True(Disks.Same("8:1", "8:2", sys));
        Assert.True(Disks.Same("253:0", "8:2", sys));
        Assert.False(Disks.Same("8:1", "8:17", sys));
        Assert.False(Disks.Same("8:1", "0:50", sys));
        Assert.False(Disks.Same("", "", sys));
        Assert.True(Disks.Same("0:50", "0:50", sys));
    }
}

/// <summary>Prawdziwy pg_dump na osobnej bazie, bo ustawienia kopii są jedne na całą instalację.</summary>
public sealed class BackupRunnerTests : IAsyncLifetime
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly DatabaseFixture _database = new();
    private readonly string _root = Directory.CreateTempSubdirectory("kopie").FullName;
    private readonly Clock _clock = new();
    private NpgsqlDataSource _source = null!;

    public async ValueTask InitializeAsync()
    {
        await _database.InitializeAsync();
        _source = NpgsqlDataSource.Create(_database.ConnectionString(DbRole.Backup));
        await using var secrets = NpgsqlDataSource.Create(_database.ConnectionString(DbRole.SecretsApi));
        await KeyMarks.SaveAsync(secrets, "api", [KeyMarks.Of("v1:stary"), KeyMarks.Of("v2:nowy")], default);
        await KeyMarks.SaveAsync(secrets, "worker", [KeyMarks.Of("klucz")], default);
    }

    public async ValueTask DisposeAsync()
    {
        await _source.DisposeAsync();
        await _database.DisposeAsync();
        Directory.Delete(_root, true);
    }

    private readonly BackupPatience _patience = new(TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(30));

    private BackupRunner Runner() => new(_source, new BackupFolder(_root),
        new DumpTools(new ConfigurationBuilder().AddInMemoryCollection(_database.Settings).Build(), NullLogger<DumpTools>.Instance),
        new PictureBackup(_source, new FolderStore(_database.PictureFolder), new BackupFolder(_root), NullLogger<PictureBackup>.Instance), _patience, _clock, NullLogger<BackupRunner>.Instance);

    private Task<object?> Sql(string sql) => _database.RunAsync(DbRole.Backup, sql);

    private string[] Folders() => [.. Directory.GetDirectories(_root).Select(path => Path.GetFileName(path)!).Order()];

    private async Task AcceptAsync(BackupRunner runner)
    {
        await Sql("UPDATE backup.settings SET folder_accept = true");
        Assert.Equal("ok", await runner.CheckFolderAsync(Token));
    }

    [Fact]
    public async Task Kopia_powstaje_po_potwierdzeniu_folderu_i_daje_sie_sprawdzic()
    {
        var runner = Runner();
        Assert.Equal("unconfirmed", await runner.CheckFolderAsync(Token));
        await Sql("INSERT INTO backup.runs (kind, status) VALUES ('manual', 'queued')");
        Assert.True(await runner.RunDueAsync(Token));
        Assert.Equal("folder_unconfirmed", await Sql("SELECT error FROM backup.runs"));
        Assert.Empty(Folders());

        await AcceptAsync(runner);
        await Sql("INSERT INTO backup.runs (kind, status) VALUES ('manual', 'queued')");
        Assert.True(await runner.RunDueAsync(Token));
        var name = Assert.Single(Folders());
        Assert.Equal(name, await Sql("SELECT name FROM backup.runs WHERE status = 'done' AND bytes > 0"));
        var copy = Path.Combine(_root, name);
        Assert.Equal(["SHA256SUMS", "filmodex.dump", "filmodex_secrets.dump", "klucze.sha256", "obrazki.sha256", "portal.json"], Directory.GetFiles(copy).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal([KeyMarks.Of("v1:stary"), KeyMarks.Of("v2:nowy"), KeyMarks.Of("klucz")], await File.ReadAllLinesAsync(Path.Combine(copy, "klucze.sha256"), Token));
        foreach (var line in await File.ReadAllLinesAsync(Path.Combine(copy, "SHA256SUMS"), Token))
            Assert.Equal(line[..64], Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(copy, line[66..]), Token))));

        // Lista zgadza się z folderem po ręcznym usunięciu, a po odtworzeniu starszej bazy kopie wracają na listę.
        await Sql("DELETE FROM backup.runs");
        await runner.CheckFolderAsync(Token);
        Assert.Equal(name, await Sql("SELECT name FROM backup.runs WHERE status = 'done' AND removed_at IS NULL"));
        Directory.Delete(copy, true);
        await runner.CheckFolderAsync(Token);
        Assert.Equal(1L, await Sql("SELECT count(*) FROM backup.runs WHERE removed_at IS NOT NULL"));
    }

    [Fact]
    public async Task Kopia_nie_ma_biografii_ale_ma_reszte_osoby_i_pusta_tabele()
    {
        await _database.RunAsync(DbRole.Catalog, """
            INSERT INTO catalog.persons (person_id, name) VALUES (1, 'Osoba z kopii');
            INSERT INTO catalog.person_details (person_id, checked_at, birthplace) VALUES (1, now(), 'Miasto z kopii');
            INSERT INTO catalog.person_biographies (person_id, fetched_at, text_pl, text_en) VALUES (1, now(), 'Polska biografia', 'English biography');
            """);
        var runner = Runner();
        await AcceptAsync(runner);
        await Sql("INSERT INTO backup.runs (kind, status) VALUES ('manual', 'queued')");
        Assert.True(await runner.RunDueAsync(Token));

        var script = Path.Combine(_root, "kopia.sql");
        using var restore = System.Diagnostics.Process.Start("pg_restore", ["--file=" + script, Path.Combine(_root, Assert.Single(Folders()), "filmodex.dump")]);
        await restore.WaitForExitAsync(Token);
        Assert.Equal(0, restore.ExitCode);
        var copy = await File.ReadAllTextAsync(script, Token);
        foreach (var kept in new[] { "Osoba z kopii", "Miasto z kopii", "CREATE TABLE catalog.person_biographies" }) Assert.Contains(kept, copy);
        foreach (var skipped in new[] { "Polska biografia", "English biography" }) Assert.DoesNotContain(skipped, copy);
    }

    private async Task<string> CoverAsync(string text)
    {
        var sha256 = await _database.Pictures().SaveAsync(System.Text.Encoding.UTF8.GetBytes(text), Token);
        await _database.RunAsync(DbRole.Catalog, $"INSERT INTO catalog.covers (sha256, picture) VALUES ('{text}', '{sha256}')");
        return sha256;
    }

    private async Task<string> BackUpAsync(BackupRunner runner)
    {
        await Sql("INSERT INTO backup.runs (kind, status) VALUES ('manual', 'queued')");
        Assert.True(await runner.RunDueAsync(Token));
        // Następna kopia ma nazwę z inną sekundą.
        _clock.Now += TimeSpan.FromSeconds(2);
        return (string)(await Sql("SELECT coalesce(name, error) FROM backup.runs ORDER BY created_at DESC, finished_at DESC LIMIT 1"))!;
    }

    private string[] Pool() => [.. Directory.GetFiles(Path.Combine(_root, "obrazki"), "*", SearchOption.AllDirectories).Select(path => Path.GetFileNameWithoutExtension(path)).Order()];

    [Fact]
    public async Task Kopia_doklada_tylko_nowe_obrazki_a_rotacja_zostawia_potrzebne_starszym()
    {
        var runner = Runner();
        await AcceptAsync(runner);
        await Sql("UPDATE backup.settings SET keep_daily = 1, keep_weekly = 0, keep_monthly = 0");
        string stays = await CoverAsync("zostaje"), leaves = await CoverAsync("znika");
        var first = await BackUpAsync(runner);
        Assert.Equal(new[] { stays, leaves }.Order(), Pool());
        var install = (await runner.SettingsAsync(Token)).InstallId;
        var list = await File.ReadAllLinesAsync(Path.Combine(_root, first, "obrazki.sha256"), Token);
        Assert.Contains($"{stays}  obrazki/{install}/{PictureName.Of(stays)}", list);
        var written = File.GetLastWriteTimeUtc(Path.Combine(_root, "obrazki", install.ToString(), PictureName.Of(stays)));

        // Obrazek zniknął z portalu, ale starsza kopia, przeniesiona z rotacji ręcznie, nadal go potrzebuje.
        await _database.RunAsync(DbRole.Catalog, $"DELETE FROM catalog.covers WHERE sha256 = 'znika'; DELETE FROM catalog.pictures WHERE sha256 = '{leaves}'");
        await CoverAsync("nowy");
        Directory.Move(Path.Combine(_root, first), Path.Combine(_root, "na-zawsze"));
        var second = await BackUpAsync(runner);
        Assert.Equal(3, Pool().Length);
        Assert.Equal(written, File.GetLastWriteTimeUtc(Path.Combine(_root, "obrazki", install.ToString(), PictureName.Of(stays))));

        // Dopiero gdy nie ma jej już wcale, obrazek znika. Drugi portal w tym samym folderze zostaje nietknięty.
        Directory.Delete(Path.Combine(_root, "na-zawsze"), true);
        var other = Path.Combine(_root, "obrazki", Guid.NewGuid().ToString(), PictureName.Of(leaves));
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        await File.WriteAllTextAsync(other, "x", Token);
        var third = await BackUpAsync(runner);
        Assert.False(File.Exists(Path.Combine(_root, "obrazki", install.ToString(), PictureName.Of(leaves))));
        Assert.True(File.Exists(other));
        Assert.Equal([third], Folders().Where(name => name.StartsWith("filmodex-")));
        Assert.NotEqual(second, third);
        Assert.Equal(2, await Sql("SELECT pictures FROM backup.runs WHERE removed_at IS NULL AND status = 'done'"));
    }

    [Fact]
    public async Task Bez_magazynu_kopia_baz_powstaje_i_mowi_ilu_obrazkow_brakuje()
    {
        var runner = Runner();
        await AcceptAsync(runner);
        await CoverAsync("w-poprzedniej");
        await BackUpAsync(runner);
        await CoverAsync("nowy");
        File.Delete(Path.Combine(_database.PictureFolder, PictureName.Marker));
        var name = await BackUpAsync(runner);
        Assert.Equal(1L, await Sql($"SELECT count(*) FROM backup.runs WHERE name = '{name}' AND status = 'done' AND pictures = 1 AND pictures_missing = 1"));
        Assert.Single(await File.ReadAllLinesAsync(Path.Combine(_root, name, "obrazki.sha256"), Token));
    }

    [Fact]
    public async Task Kopia_ktora_stoi_przerywa_sie_i_nie_blokuje_programu()
    {
        // Potok bez czytelnika zatrzymuje zapis tak samo jak zawieszony udział.
        using var gate = new ManualResetEventSlim();
        var progress = new Progress(TimeSpan.FromMilliseconds(300));
        var error = await Assert.ThrowsAsync<BackupException>(() => progress.RunAsync(gate.Wait, Token));
        Assert.Equal("stalled", error.Code);

        // Powolna, ale posuwająca się praca może trwać dłużej.
        Assert.True(await progress.RunAsync(() =>
        {
            for (var i = 0; i < 10; i++)
            {
                Thread.Sleep(100);
                progress.Step();
            }

            return true;
        }, Token));
        // Praca, która kończy się w tej samej chwili co czas oczekiwania, kończy się swoim wynikiem albo jako „stoi”, a nigdy innym błędem.
        await Parallel.ForAsync(0, 400, new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = Token }, async (_, token) =>
        {
            var tight = new Progress(TimeSpan.FromMilliseconds(20));
            try
            {
                Assert.True(await tight.WatchAsync(Task.Delay(20, token).ContinueWith(_ => true, token), token));
            }
            catch (BackupException exception)
            {
                Assert.Equal("stalled", exception.Code);
            }
        });
        // Zatrzymanie kontenera nie czeka na zawieszoną operację.
        using var stop = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new Progress(TimeSpan.FromMinutes(5)).RunAsync(gate.Wait, stop.Token));
        gate.Set();
    }

    [Fact]
    public async Task Odlaczony_dysk_nie_dostaje_kopii_a_inny_wymaga_potwierdzenia()
    {
        _clock.Now = new DateTimeOffset(DateTime.UtcNow.Date.AddHours(12), TimeSpan.Zero); // Z dala od nocnego terminu, żeby przesuwanie zegara go nie minęło.
        var runner = Runner();
        await AcceptAsync(runner);
        var marker = Path.Combine(_root, ".filmodex-kopie");
        var mine = await File.ReadAllTextAsync(marker, Token);

        // Pusty punkt montowania: folder jest i da się w nim pisać, ale nie ma znacznika.
        File.Delete(marker);
        Assert.Equal("missing", await runner.CheckFolderAsync(Token));
        await Sql("UPDATE backup.settings SET enabled = true, changed_at = now() - interval '9 days'");
        Assert.True(await runner.RunDueAsync(Token));
        Assert.Equal("folder_missing", await Sql("SELECT error FROM backup.runs"));
        Assert.Empty(Directory.GetFileSystemEntries(_root));
        Assert.Equal(DBNull.Value, await Sql("SELECT free_bytes FROM backup.folder"));

        // Następna próba dopiero po godzinie i na liście nadal jest jeden wpis.
        Assert.False(await runner.RunDueAsync(Token));
        _clock.Now += TimeSpan.FromMinutes(61);
        Assert.True(await runner.RunDueAsync(Token));
        Assert.Equal(1L, await Sql("SELECT count(*) FROM backup.runs"));

        await File.WriteAllTextAsync(marker, Guid.NewGuid().ToString(), Token);
        Assert.Equal("changed", await runner.CheckFolderAsync(Token));
        await AcceptAsync(runner);

        // Dysk wrócił: kopia robi się sama przy kolejnej próbie.
        await File.WriteAllTextAsync(marker, mine, Token);
        await AcceptAsync(runner);
        _clock.Now += TimeSpan.FromMinutes(61);
        Assert.True(await runner.RunDueAsync(Token));
        Assert.Equal("done", await Sql("SELECT status FROM backup.runs WHERE removed_at IS NULL"));
        Assert.False(await runner.RunDueAsync(Token));
    }

    [Fact]
    public async Task Rotacja_usuwa_tylko_wlasne_i_tylko_po_udanej_kopii()
    {
        var runner = Runner();
        await AcceptAsync(runner);
        await Sql("UPDATE backup.settings SET keep_daily = 2, keep_weekly = 0, keep_monthly = 0");
        var install = (await runner.SettingsAsync(Token)).InstallId;
        void Fake(string name, object? info)
        {
            Directory.CreateDirectory(Path.Combine(_root, name));
            File.WriteAllText(Path.Combine(_root, name, "SHA256SUMS"), "");
            if (info is not null) File.WriteAllText(Path.Combine(_root, name, "portal.json"), JsonSerializer.Serialize(info, JsonSerializerOptions.Web));
        }

        Fake("filmodex-20200101-030000", new { installId = install, madeAt = "2020-01-01T03:00:00Z", kind = "auto" });
        Fake("filmodex-20200102-030000", new { installId = install, madeAt = "2020-01-02T03:00:00Z", kind = "auto" });
        // Zegar był kiedyś źle ustawiony. Nowa kopia i tak musi zostać.
        Fake("filmodex-20990101-030000", new { installId = install, madeAt = "2099-01-01T03:00:00Z", kind = "auto" });
        Fake("filmodex-20200103-030000", null);
        Fake("filmodex-20200104-030000", new { installId = Guid.NewGuid(), madeAt = "2020-01-04T03:00:00Z", kind = "auto" });
        Fake("moje-zdjecia", new { installId = install, madeAt = "2020-01-05T03:00:00Z", kind = "auto" });
        Fake(".w-trakcie-filmodex-20200105-030000", new { installId = install, madeAt = "2020-01-05T03:00:00Z", kind = "auto" });
        Fake(".w-trakcie-filmodex-20200106-030000", null);

        // Nieudana kopia niczego nie usuwa.
        var password = _database.Settings["db_backup"];
        _database.Settings["db_backup"] = "zle";
        await Sql2("INSERT INTO backup.runs (kind, status) VALUES ('manual', 'queued')");
        Assert.True(await Runner().RunDueAsync(Token));
        _database.Settings["db_backup"] = password;
        Assert.Equal("dump_failed", await Sql("SELECT error FROM backup.runs WHERE status = 'failed'"));
        Assert.Contains("filmodex-20200101-030000", Folders());

        await Sql("INSERT INTO backup.runs (kind, status) VALUES ('manual', 'queued')");
        Assert.True(await runner.RunDueAsync(Token));
        var fresh = (string)(await Sql("SELECT name FROM backup.runs WHERE status = 'done' AND kind = 'manual'"))!;
        Assert.Equal(new[] { ".w-trakcie-filmodex-20200106-030000", "filmodex-20200103-030000", "filmodex-20200104-030000", fresh, "filmodex-20990101-030000", "moje-zdjecia" }.Order(), Folders());

        async Task Sql2(string sql)
        {
            await using var command = _source.CreateCommand(sql);
            await command.ExecuteNonQueryAsync(Token);
        }
    }

    [Fact]
    public async Task Wpis_z_przyszlosci_i_usunieta_kopia_nie_blokuja_harmonogramu()
    {
        _clock.Now = new DateTimeOffset(DateTime.UtcNow.Date.AddHours(12), TimeSpan.Zero);
        var runner = Runner();
        await AcceptAsync(runner);
        await Sql("UPDATE backup.settings SET enabled = true, changed_at = now() - interval '9 days'");
        // Kopia i nieudana próba z zegarem przestawionym o miesiąc.
        var install = (await runner.SettingsAsync(Token)).InstallId;
        var future = Directory.CreateDirectory(Path.Combine(_root, "filmodex-20990101-030000")).FullName;
        await File.WriteAllTextAsync(Path.Combine(future, "SHA256SUMS"), "", Token);
        await File.WriteAllTextAsync(Path.Combine(future, "portal.json"), JsonSerializer.Serialize(new { installId = install, madeAt = _clock.Now.AddDays(30), kind = "auto" }, JsonSerializerOptions.Web), Token);
        await runner.CheckFolderAsync(Token);
        Assert.Equal(1L, await Sql("SELECT count(*) FROM backup.runs WHERE status = 'done' AND created_at > now() + interval '20 days'"));
        await Sql("INSERT INTO backup.runs (kind, status, error, created_at, finished_at) VALUES ('manual', 'failed', 'dump_failed', now() + interval '30 days', now())");
        Assert.True(await runner.RunDueAsync(Token));
        Assert.False(await runner.RunDueAsync(Token));

        // Ktoś usunął dzisiejszą kopię, więc powstaje następna, ale jedna.
        var today = Assert.Single(Folders(), name => !name.StartsWith("filmodex-2099"));
        Directory.Delete(Path.Combine(_root, today), true);
        await runner.CheckFolderAsync(Token);
        _clock.Now += TimeSpan.FromMinutes(1);
        Assert.True(await runner.RunDueAsync(Token));
        Assert.False(await runner.RunDueAsync(Token));

        // Nieudana próba czeka godzinę, choć obok jest nieudana z przyszłości.
        Directory.Delete(Path.Combine(_root, Assert.Single(Folders(), name => !name.StartsWith("filmodex-2099"))), true);
        await runner.CheckFolderAsync(Token);
        File.Delete(Path.Combine(_root, ".filmodex-kopie"));
        await Sql("INSERT INTO backup.runs (kind, status, error, created_at, finished_at) VALUES ('manual', 'failed', 'dump_failed', now() + interval '30 days', now())");
        Assert.True(await runner.RunDueAsync(Token));
        Assert.False(await runner.RunDueAsync(Token));
    }

    [Fact]
    public async Task Harmonogram_nie_nadrabia_terminow_sprzed_wlaczenia_a_po_przerwie_robi_jedna_kopie()
    {
        var runner = Runner();
        await AcceptAsync(runner);
        await Sql("UPDATE backup.settings SET enabled = true, changed_at = now()");
        Assert.False(await runner.RunDueAsync(Token));
        _clock.Now += TimeSpan.FromDays(5);
        Assert.True(await runner.RunDueAsync(Token));
        Assert.False(await runner.RunDueAsync(Token));
        await Sql("INSERT INTO backup.runs (kind, status) VALUES ('manual', 'running')");
        await Runner().CloseInterruptedAsync(Token);
        Assert.Equal("interrupted", await Sql("SELECT error FROM backup.runs WHERE status = 'failed'"));
    }

    [Fact]
    public async Task Panel_tylko_dla_glownego_administratora_a_mail_raz_na_serie()
    {
        using var api = new TestApi(_database);
        var admin = await api.AdminAsync();
        Assert.Equal(401, (await api.NewBrowser().GetAsync("/api/admin/backups")).Status);

        var plan = new { enabled = true, weekday = (int?)null, hour = 4, minute = 15, timeZone = "Europe/Warsaw", daily = 7, weekly = 4, monthly = 6 };
        Assert.Equal(204, (await admin.SendAsync(HttpMethod.Put, "/api/admin/backups", plan)).Status);
        Assert.Equal(422, (await admin.SendAsync(HttpMethod.Put, "/api/admin/backups", plan with { daily = 0 })).Status);
        Assert.Equal(422, (await admin.SendAsync(HttpMethod.Put, "/api/admin/backups", plan with { timeZone = "Mars/Olimp" })).Status);
        var preview = (await admin.PostAsync("/api/admin/backups/preview", plan)).Body;
        Assert.InRange(preview.GetProperty("count").GetInt32(), 12, 17);

        // Proces kopii jeszcze się nie odezwał.
        var state = (await admin.GetAsync("/api/admin/backups")).Body;
        Assert.Equal("offline", state.GetProperty("problem").GetString());
        Assert.Equal(4, state.GetProperty("settings").GetProperty("hour").GetInt32());
        Assert.False(state.GetProperty("keysSaved").GetBoolean());
        Assert.DoesNotContain(_root, state.GetRawText());

        Assert.Equal(202, (await admin.PostAsync("/api/admin/backups/folder", new { })).Status);
        await Runner().CheckFolderAsync(Token);
        Assert.Equal(JsonValueKind.Null, (await admin.GetAsync("/api/admin/backups")).Body.GetProperty("problem").ValueKind);
        Assert.Equal(204, (await admin.PostAsync("/api/admin/backups/keys", new { })).Status);
        Assert.True((await admin.GetAsync("/api/admin/backups")).Body.GetProperty("keysSaved").GetBoolean());

        Assert.Equal(202, (await admin.PostAsync("/api/admin/backups/run", new { })).Status);
        Assert.Equal("backup_running", (await admin.PostAsync("/api/admin/backups/run", new { })).ErrorCode);
        File.Delete(Path.Combine(_root, ".filmodex-kopie"));
        await Runner().RunDueAsync(Token);
        Assert.Equal("folder_missing", (await admin.GetAsync("/api/admin/backups")).Body.GetProperty("problem").GetString());

        // Jedno powiadomienie na całą serię, także bez poczty. Dzwonek widzi je zawsze.
        var watch = api.Services.GetRequiredService<BackupWatch>();
        await watch.NotifyAsync(Token);
        await using var worker = NpgsqlDataSource.Create(_database.ConnectionString(DbRole.SecretsWorker));
        await new WorkerKey(new ConfigurationBuilder().AddInMemoryCollection(_database.Settings).Build()).PublishAsync(worker, Token);
        Assert.Equal(204, (await admin.SendAsync(HttpMethod.Put, "/api/admin/mail", new { host = "poczta.example.test", port = 25, security = "none", senderAddress = "portal@example.test" })).Status);
        await watch.NotifyAsync(Token);
        await watch.NotifyAsync(Token);
        Assert.Equal(1L, await _database.RunAsync(DbRole.UserData, "SELECT count(*) FROM user_data.notices WHERE kind = 'backup_failed'"));
        Assert.Equal("backup_failed", Assert.Single((await admin.GetAsync("/api/notices")).Body.EnumerateArray()).GetProperty("kind").GetString());
        // Zmieniony klucz workera to nowe przypomnienie o zapisaniu kluczy.
        Assert.False((await admin.GetAsync("/api/admin/backups")).Body.GetProperty("keysSaved").GetBoolean());
    }
}
