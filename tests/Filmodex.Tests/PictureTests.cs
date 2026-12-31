using System.Diagnostics;
using System.Formats.Tar;
using System.Text;
using Filmodex.Data;
using Filmodex.Pictures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Filmodex.Tests;

/// <summary>Magazyn bez bazy. Folder i S3 mają zachowywać się tak samo.</summary>
public sealed class PictureStoreTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    [Fact]
    public async Task Folder_i_S3_zapisuja_czytaja_i_usuwaja_tak_samo()
    {
        var folder = Directory.CreateTempSubdirectory("obrazki").FullName;
        await using var server = await FakeS3.StartAsync();
        foreach (var store in (IPictureStore[])[new FolderStore(folder), new S3Store(server.Options)])
        {
            using (store)
            {
                Assert.Empty(await store.ListAsync(Token));
                var pictures = Enumerable.Range(1, 5).Select(number => Bytes($"obrazek {number}")).ToList();
                foreach (var data in pictures) await store.WriteAsync(PictureName.Of(PictureName.Hash(data)), data, Token);
                await store.WriteAsync(PictureName.Of(PictureName.Hash(pictures[0])), pictures[0], Token);
                await store.WriteAsync(PictureName.Marker, Bytes("numer"), Token);
                Assert.Equal(pictures[2], await store.ReadAsync(PictureName.Of(PictureName.Hash(pictures[2])), Token));
                // Znacznik i obce pliki nie są obrazkami.
                await store.WriteAsync("ab/notatki.txt", Bytes("x"), Token);
                Assert.Equal(pictures.Select(data => new StoredPicture(PictureName.Hash(data), data.Length)).OrderBy(picture => picture.Sha256),
                    (await store.ListAsync(Token)).OrderBy(picture => picture.Sha256));

                var gone = PictureName.Of(PictureName.Hash(pictures[4]));
                await store.DeleteAsync(gone, Token);
                await store.DeleteAsync(gone, Token);
                await store.DeleteAsync(PictureName.Of(new string('0', 64)), Token);
                Assert.Null(await store.ReadAsync(gone, Token));
                Assert.Equal(4, (await store.ListAsync(Token)).Count);
            }
        }

        Assert.Empty(Directory.GetFiles(folder, "*.tmp", SearchOption.AllDirectories));
        Directory.Delete(folder, true);
    }

    [Theory]
    [InlineData(403, "AccessDenied", "denied")]
    [InlineData(404, "NoSuchBucket", "no_bucket")]
    [InlineData(507, "XMinioStorageFull", "full")]
    [InlineData(503, "SlowDown", "unavailable")]
    public async Task Blad_S3_ma_kod_ktory_panel_umie_wyjasnic(int status, string error, string code)
    {
        await using var server = await FakeS3.StartAsync();
        server.Broken = (status, error);
        using var store = new S3Store(server.Options);
        Assert.Equal(code, (await Assert.ThrowsAsync<PictureStoreException>(() => store.ReadAsync(PictureName.Marker, Token))).Code);
        Assert.Equal(code, (await Assert.ThrowsAsync<PictureStoreException>(() => store.WriteAsync(PictureName.Marker, [1], Token))).Code);
    }

    [Fact]
    public async Task Zawieszony_folder_zajmuje_tylko_swoje_watki_i_szybko_odmawia()
    {
        using var never = new ManualResetEventSlim();
        using var lane = new WorkLane("test", 2, TimeSpan.FromMilliseconds(300));
        var before = ThreadPool.ThreadCount;
        await Assert.ThrowsAsync<TimeoutException>(() => lane.RunAsync(() => { never.Wait(); return 1; }, Token));
        // Następni nie czekają od nowa.
        var time = Stopwatch.StartNew();
        for (var i = 0; i < 200; i++) await Assert.ThrowsAsync<TimeoutException>(() => lane.RunAsync(() => 1, Token));
        Assert.True(time.ElapsedMilliseconds < 250, $"{time.ElapsedMilliseconds} ms");
        Assert.True(ThreadPool.ThreadCount <= before + 8);
        never.Set();
    }

    [Theory]
    [InlineData("FILMODEX_PICTURES", "Pictures:Kind=dysk")]
    [InlineData("FILMODEX_S3_URL", "Pictures:Kind=s3")]
    [InlineData("FILMODEX_S3_URL", "Pictures:Kind=s3;Pictures:S3:Url=http://nas:9000/obrazki")]
    [InlineData("FILMODEX_S3_BUCKET", "Pictures:Kind=s3;Pictures:S3:Url=http://nas:9000;Pictures:S3:Bucket=Zła_nazwa")]
    [InlineData("FILMODEX_S3_OFFLINE", "Pictures:Kind=s3;Pictures:S3:Url=http://nas:9000;Pictures:S3:Bucket=obrazki;Pictures:S3:Offline=true")]
    [InlineData("secrets/s3_secret_key", "Pictures:Kind=s3;Pictures:S3:Url=http://nas:9000;Pictures:S3:Bucket=obrazki;s3_access_key=tajny-klucz")]
    public void Zle_ustawienie_zatrzymuje_start_i_mowi_co_poprawic(string expected, string settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings.Split(';').Select(pair => pair.Split('=', 2)).ToDictionary(pair => pair[0], pair => (string?)pair[1])).Build();
        var error = Assert.Throws<InvalidOperationException>(() => PictureSettings.Open(configuration));
        Assert.Contains(expected, error.Message);
        Assert.DoesNotContain("tajny-klucz", error.Message);
    }
}

/// <summary>Obrazki razem z bazą: przenoszenie, sprzątanie, awarie i polecenia. Na osobnej bazie, bo stan magazynu jest jeden na całą instalację.</summary>
public sealed class PictureTests : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private readonly DatabaseFixture _database = new();
    private NpgsqlDataSource _catalog = null!;

    public async ValueTask InitializeAsync()
    {
        await _database.InitializeAsync();
        _catalog = NpgsqlDataSource.Create(_database.ConnectionString(DbRole.Catalog));
    }

    public async ValueTask DisposeAsync()
    {
        await _catalog.DisposeAsync();
        await _database.DisposeAsync();
    }

    private Task<object?> Sql(string sql) => _database.RunAsync(DbRole.Migrator, sql);

    private PictureLibrary Library(IPictureStore? store = null) => new(store ?? new FolderStore(_database.PictureFolder), _catalog, NullLogger<PictureLibrary>.Instance);

    private PictureKeeper Keeper(PictureLibrary library) => new(library, _catalog, NullLogger<PictureKeeper>.Instance);

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    private static string Hash(string text) => PictureName.Hash(Bytes(text));

    private string File(string sha256) => Path.Combine(_database.PictureFolder, PictureName.Of(sha256));

    private Task CoverAsync(string name, string sha256) => Sql($"INSERT INTO catalog.covers (sha256, picture) VALUES ('{name}', '{sha256}')");

    /// <summary>Baza z wersji 0.9.3 z obrazkami w każdej tabeli.</summary>
    private async Task OldDatabaseAsync(int covers)
    {
        await _database.RestartAsync(53);
        await Sql($$"""
            INSERT INTO catalog.covers (sha256, data) SELECT 'okladka' || n, convert_to('okladka ' || n, 'UTF8') FROM generate_series(1, {{covers}}) n;
            INSERT INTO catalog.covers (sha256, data) VALUES ('bez-pliku', NULL);
            INSERT INTO catalog.persons (person_id, name) VALUES (1, 'Osoba');
            INSERT INTO catalog.person_details (person_id, checked_at, photo_path, photo, photo_at) VALUES (1, now(), '/a.jpg', convert_to('osoba', 'UTF8'), now());
            INSERT INTO catalog.vod_logos (path, data, fetched_at) VALUES ('/logo.png', convert_to('logo', 'UTF8'), now());
            INSERT INTO catalog.rating_signs (source, image) VALUES ('imdb', convert_to('znak', 'UTF8'));
            """);
        await _database.MigrateAsync();
    }

    [Fact]
    public async Task Obrazki_wychodza_z_bazy_a_po_przerwie_praca_idzie_dalej()
    {
        await OldDatabaseAsync(50);
        var library = Library();
        // Zanim plik powstanie, obrazek jest widoczny z bazy.
        Assert.Equal(Bytes("okladka 7"), await library.ReadAsync(Hash("okladka 7"), Token));
        Assert.True(library.IsMoving);

        // Magazyn psuje się po 30 zapisach: z bazy zniknęły tylko obrazki, które na pewno są w plikach.
        var weak = new Broken(new FolderStore(_database.PictureFolder)) { WritesLeft = 31 };
        await Assert.ThrowsAsync<PictureStoreException>(() => Keeper(Library(weak)).RunAsync(Token));
        var left = (long)(await Sql("SELECT count(*) FROM catalog.covers WHERE old_image IS NOT NULL"))!;
        Assert.InRange(left, 21, 50);
        Assert.Equal(0L, await Sql("SELECT count(*) FROM catalog.covers c JOIN catalog.pictures p ON p.sha256 = c.picture WHERE c.old_image IS NULL AND p.stored_at IS NULL"));
        foreach (var number in Enumerable.Range(1, 50)) Assert.NotNull(await library.ReadAsync(Hash($"okladka {number}"), Token));

        // Tak jak po nagłym końcu poprzedniego procesu.
        await Sql("UPDATE catalog.picture_state SET busy_until = '-infinity'");
        await Keeper(library).RunAsync(Token);
        Assert.False(library.IsMoving);
        Assert.Equal(0L, await Sql("SELECT (SELECT count(*) FROM catalog.old_pictures(5)) + (SELECT count(*) FROM catalog.pictures WHERE stored_at IS NULL)"));
        Assert.Equal(true, await Sql("SELECT moved_at IS NOT NULL AND shrunk_at IS NOT NULL AND compared_at IS NOT NULL FROM catalog.picture_state"));
        foreach (var text in (string[])["okladka 1", "okladka 50", "osoba", "logo", "znak"])
        {
            Assert.Equal(Bytes(text), await System.IO.File.ReadAllBytesAsync(File(Hash(text)), Token));
            Assert.Equal(Bytes(text), await library.ReadAsync(Hash(text), Token));
        }

        Assert.Equal(DBNull.Value, await Sql("SELECT picture FROM catalog.covers WHERE sha256 = 'bez-pliku'"));
    }

    [Fact]
    public async Task Sprzatanie_usuwa_tylko_dawno_nieuzywane_i_nie_rusza_swiezych()
    {
        var library = Library();
        var keeper = Keeper(library);
        string used = await library.SaveAsync(Bytes("uzywany"), Token), old = await library.SaveAsync(Bytes("stary"), Token), fresh = await library.SaveAsync(Bytes("swiezy"), Token);
        await CoverAsync("o1", used);
        // Zapisany przed chwilą nie jest jeszcze zbędny, choć nic na niego nie wskazuje.
        await keeper.RunAsync(Token);
        Assert.Equal(0L, await Sql("SELECT count(*) FROM catalog.pictures WHERE unused_since IS NOT NULL"));

        await Sql($"UPDATE catalog.pictures SET saved_at = now() - interval '2 hours' WHERE sha256 <> '{fresh}'");
        await keeper.RunAsync(Token);
        Assert.Equal(old, await Sql("SELECT sha256 FROM catalog.pictures WHERE unused_since IS NOT NULL"));
        // Przez dobę plik jeszcze jest, bo może go potrzebować trwająca kopia.
        Assert.True(System.IO.File.Exists(File(old)));

        // Nawet błędnie oznaczony nie zniknie, dopóki coś na niego wskazuje.
        await Sql("UPDATE catalog.pictures SET unused_since = now() - interval '25 hours' WHERE saved_at < now() - interval '1 hour'");
        await keeper.RunAsync(Token);
        await keeper.RunAsync(Token);
        Assert.Equal((true, false, true), (System.IO.File.Exists(File(used)), System.IO.File.Exists(File(old)), System.IO.File.Exists(File(fresh))));

        // Ten sam obrazek wraca po usunięciu.
        Assert.Equal(old, await library.SaveAsync(Bytes("stary"), Token));
        Assert.Equal(Bytes("stary"), await library.ReadAsync(old, Token));
        // A zapisany ponownie tuż przed usunięciem przestaje być zbędny.
        await Sql($"UPDATE catalog.pictures SET unused_since = now() - interval '25 hours' WHERE sha256 = '{old}'");
        await library.SaveAsync(Bytes("stary"), Token);
        await keeper.RunAsync(Token);
        Assert.True(System.IO.File.Exists(File(old)));
    }

    [Fact]
    public async Task Porownanie_znajduje_obce_i_zgubione_pliki()
    {
        var library = Library();
        string kept = await library.SaveAsync(Bytes("jest"), Token), lost = await library.SaveAsync(Bytes("zginie"), Token), damaged = await library.SaveAsync(Bytes("popsuty"), Token);
        await CoverAsync("jest", kept);
        await CoverAsync("zginie", lost);
        await CoverAsync("popsuty", damaged);
        System.IO.File.Delete(File(lost));
        await System.IO.File.WriteAllTextAsync(File(damaged), "x", Token);
        var stray = Bytes("z innej kopii");
        await new FolderStore(_database.PictureFolder).WriteAsync(PictureName.Of(PictureName.Hash(stray)), stray, Token);
        await Sql("UPDATE catalog.pictures SET stored_at = now() - interval '1 minute', saved_at = now() - interval '1 minute'");

        await Keeper(library).RunAsync(Token);
        Assert.Equal("jest", await Sql("SELECT string_agg(sha256, ',') FROM catalog.covers"));
        Assert.Equal(1L, await Sql($"SELECT count(*) FROM catalog.pictures WHERE sha256 = '{PictureName.Hash(stray)}' AND stored_at IS NOT NULL"));
        // Zgubiony plik wraca, gdy ktoś go znowu przyśle.
        await library.SaveAsync(Bytes("zginie"), Token);
        Assert.Equal(Bytes("zginie"), await library.ReadAsync(lost, Token));
        await library.SaveAsync(Bytes("popsuty"), Token);
        Assert.Equal(Bytes("popsuty"), await library.ReadAsync(damaged, Token));
    }

    [Fact]
    public async Task Odlaczony_albo_cudzy_magazyn_zostaje_nietkniety()
    {
        var library = Library();
        var sha256 = await library.SaveAsync(Bytes("obrazek"), Token);
        await CoverAsync("o", sha256);
        var marker = Path.Combine(_database.PictureFolder, PictureName.Marker);
        var mine = await System.IO.File.ReadAllTextAsync(marker, Token);

        // Pusty punkt montowania.
        System.IO.File.Move(File(sha256), Path.Combine(Path.GetTempPath(), sha256));
        System.IO.File.Delete(marker);
        Assert.Equal("missing", await library.CheckAsync(Token));
        await Keeper(library).RunAsync(Token);
        Assert.Equal("missing", (await Assert.ThrowsAsync<PictureStoreException>(() => library.SaveAsync(Bytes("nowy"), Token))).Code);
        Assert.Empty(Directory.GetFiles(_database.PictureFolder, "*", SearchOption.AllDirectories));
        Assert.Equal(1L, await Sql("SELECT count(*) FROM catalog.covers"));

        await System.IO.File.WriteAllTextAsync(marker, Guid.NewGuid().ToString(), Token);
        Assert.Equal("changed", await library.CheckAsync(Token));
        Assert.Null(await library.ReadAsync(sha256, Token));

        // Udział wrócił.
        await System.IO.File.WriteAllTextAsync(marker, mine, Token);
        System.IO.File.Move(Path.Combine(Path.GetTempPath(), sha256), File(sha256));
        Assert.Null(await library.CheckAsync(Token));
        Assert.Equal(Bytes("obrazek"), await library.ReadAsync(sha256, Token));
    }

    [Fact]
    public async Task Portal_dziala_bez_magazynu_i_ostrzega_administratora()
    {
        var sha256 = await _database.Pictures().SaveAsync(Bytes("okladka"), Token);
        await CoverAsync("aa", sha256);
        await using var server = await FakeS3.StartAsync();
        using var api = new TestApi(_database, ("Pictures:Kind", "s3"), ("Pictures:S3:Url", server.Options.Address.ToString()), ("Pictures:S3:Bucket", "obrazki"),
            ("s3_access_key", "klucz-testowy"), ("s3_secret_key", "sekret-testowy"));
        var admin = await api.AdminAsync();
        // Pusty bucket, a portal miał już obrazki.
        Assert.Equal("missing", (await admin.GetAsync("/api/admin/backups/alert")).Body.GetProperty("pictures").GetString());
        Assert.Equal(404, (await admin.GetAsync("/api/covers/aa")).Status);
        Assert.Equal(200, (await admin.GetAsync("/api/home")).Status);

        server.Files[PictureName.Marker] = await System.IO.File.ReadAllBytesAsync(Path.Combine(_database.PictureFolder, PictureName.Marker), Token);
        server.Files[PictureName.Of(sha256)] = Bytes("okladka");
        using var second = new TestApi(_database, ("Pictures:Kind", "s3"), ("Pictures:S3:Url", server.Options.Address.ToString()), ("Pictures:S3:Bucket", "obrazki"),
            ("s3_access_key", "klucz-testowy"), ("s3_secret_key", "sekret-testowy"));
        var there = admin.At(second);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(second.Address, "/api/covers/aa"));
        request.Headers.Add("Cookie", $"{Filmodex.Api.Accounts.SessionStore.CookieName}={admin.Cookie}");
        using var reply = await second.Http.SendAsync(request, Token);
        Assert.Equal((200, "image/webp", "\"aa\""), ((int)reply.StatusCode, reply.Content.Headers.ContentType?.MediaType, reply.Headers.ETag?.Tag));
        Assert.Equal(Bytes("okladka"), await reply.Content.ReadAsByteArrayAsync(Token));
        // Bez sesji nie ma obrazka, tak jak dotąd.
        Assert.Equal(401, (await second.NewBrowser().GetAsync("/api/covers/aa")).Status);
        var state = (await there.GetAsync("/api/admin/backups")).Body.GetProperty("pictures");
        Assert.Equal(("s3", 1), (state.GetProperty("kind").GetString(), state.GetProperty("count").GetInt32()));
        Assert.DoesNotContain("sekret-testowy", state.ToString() + string.Join('\n', second.Logs));
    }

    [Fact]
    public async Task Kopiowanie_miedzy_magazynami_mozna_przerwac_i_powtorzyc()
    {
        var library = Library();
        for (var i = 0; i < 12; i++) await CoverAsync("o" + i, await library.SaveAsync(Bytes("obrazek " + i), Token));
        await using var server = await FakeS3.StartAsync();
        IConfiguration Settings(string kind) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Pictures:Kind"] = kind, ["Pictures:Folder"] = _database.PictureFolder, ["Pictures:S3:Url"] = server.Options.Address.ToString(), ["Pictures:S3:Bucket"] = "obrazki",
            ["s3_access_key"] = "klucz-testowy", ["s3_secret_key"] = "sekret-testowy",
        }).Build();
        async Task<(int Code, string Text)> RunAsync(string kind, params string[] command)
        {
            using var output = new StringWriter();
            return (await PictureCommands.RunAsync(command, Settings(kind), _catalog, Stream.Null, output), output.ToString());
        }

        Assert.Equal(0, (await RunAsync("folder", "copy", "folder", "s3")).Code);
        Assert.Equal(13, server.Files.Count);
        // Druga próba dokłada tylko to, czego brakuje.
        server.Files.TryRemove(PictureName.Of(Hash("obrazek 3")), out _);
        Assert.Contains("do skopiowania: 1.", (await RunAsync("folder", "copy", "folder", "s3")).Text);
        Assert.Equal(13, server.Files.Count);

        // Usunąć można tylko nieużywany magazyn i tylko wtedy, gdy wszystko jest w drugim.
        Assert.Equal(1, (await RunAsync("folder", "delete", "folder")).Code);
        server.Files.TryRemove(PictureName.Of(Hash("obrazek 3")), out _);
        Assert.Contains("1 potrzebnych obrazków", (await RunAsync("s3", "delete", "folder")).Text);
        Assert.True(System.IO.File.Exists(File(Hash("obrazek 5"))));
        await RunAsync("s3", "copy", "folder", "s3");
        Assert.Equal(0, (await RunAsync("s3", "delete", "folder")).Code);
        Assert.Empty(Directory.GetFiles(_database.PictureFolder, "*", SearchOption.AllDirectories));

        // Z powrotem do pustego folderu.
        Assert.Equal(0, (await RunAsync("s3", "copy", "s3", "folder")).Code);
        Assert.Equal(12, (await new FolderStore(_database.PictureFolder).ListAsync(Token)).Count);
        // Magazyn innego portalu zostaje nietknięty.
        server.Files[PictureName.Marker] = Bytes(Guid.NewGuid().ToString());
        Assert.Equal(1, (await RunAsync("folder", "copy", "folder", "s3")).Code);
    }

    [Fact]
    public async Task Odtwarzanie_przyjmuje_obrazki_i_pomija_uszkodzone()
    {
        var archive = new MemoryStream();
        await using (var tar = new TarWriter(archive, TarEntryFormat.Pax, true))
        {
            foreach (var (name, text) in ((string, string)[])[($"obrazki/x/{PictureName.Of(Hash("dobry"))}", "dobry"), ($"obrazki/x/{PictureName.Of(Hash("zly"))}", "inna tresc"), ("obrazki/x/../../etc/plik", "atak")])
                await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Bytes(text)) }, Token);
        }

        archive.Position = 0;
        using var output = new StringWriter();
        var settings = new ConfigurationBuilder().AddInMemoryCollection(_database.Settings).Build();
        Assert.Equal(0, await PictureCommands.RunAsync(["receive"], settings, _catalog, archive, output));
        Assert.Contains("pominięto 1 uszkodzonych", output.ToString());
        Assert.Equal([new StoredPicture(Hash("dobry"), 5)], await new FolderStore(_database.PictureFolder).ListAsync(Token));
        Assert.Null(await Library().CheckAsync(Token));
    }

    [Fact]
    public async Task Tylko_katalog_zarzadza_wpisami_a_kopie_moga_je_czytac()
    {
        await _database.RunAsync(DbRole.Backup, "SELECT count(*) FROM catalog.pictures");
        foreach (var role in (DbRole[])[DbRole.Search, DbRole.UserData, DbRole.Availability, DbRole.Backup])
        {
            await _database.AssertDeniedAsync(role, "SET transaction_read_only = off; DELETE FROM catalog.pictures");
            await _database.AssertDeniedAsync(role, "SELECT catalog.lose_pictures('{}')");
            await _database.AssertDeniedAsync(role, "SELECT catalog.old_picture('x')");
        }
    }

    /// <summary>Psuje się po podanej liczbie zapisów.</summary>
    private sealed class Broken(IPictureStore inner) : IPictureStore
    {
        private int _writes;

        public int WritesLeft { get; init; }
        public string Kind => inner.Kind;
        public Task<byte[]?> ReadAsync(string name, CancellationToken cancellationToken) => inner.ReadAsync(name, cancellationToken);
        public Task DeleteAsync(string name, CancellationToken cancellationToken) => inner.DeleteAsync(name, cancellationToken);
        public Task<List<StoredPicture>> ListAsync(CancellationToken cancellationToken) => inner.ListAsync(cancellationToken);

        public Task WriteAsync(string name, byte[] data, CancellationToken cancellationToken) =>
            Interlocked.Increment(ref _writes) > WritesLeft ? throw new PictureStoreException("full", "Brak miejsca") : inner.WriteAsync(name, data, cancellationToken);

        public void Dispose() => inner.Dispose();
    }
}
