using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Filmodex.Data;
using Filmodex.Worker.Import;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Filmodex.Tests;

/// <summary>Własna baza, bo worker w teście opróżnia całą kolejkę.</summary>
public sealed class SyncDatabase : DatabaseFixture;

/// <summary>Plugin z jedną biblioteką i licznikiem rewizji.</summary>
public sealed class Syncer(TestApi api, Plugin plugin)
{
    public static readonly HttpMethod Put = HttpMethod.Put, Post = HttpMethod.Post;
    private long _revision;

    public Guid InstanceId => plugin.InstanceId;
    public Guid Library { get; } = Guid.NewGuid();
    public Plugin Plugin => plugin;

    public static async Task<Syncer> CreateAsync(TestApi api, Browser admin)
    {
        var syncer = new Syncer(api, await Plugin.CreateActiveAsync(api, admin));
        await syncer.LibrariesAsync(syncer.Library);
        return syncer;
    }

    public long NextRevision() => ++_revision;

    public Task<Reply> SendAsync(HttpMethod method, string path, object body) =>
        plugin.SendAsync(api, method, "/api/plugin/v1" + path, JsonSerializer.SerializeToUtf8Bytes(body));

    public async Task<Guid> SendOkAsync(HttpMethod method, string path, object body)
    {
        var reply = await SendAsync(method, path, body);
        Assert.True(reply.Status == 202, $"{path}: {reply.Status} {reply.Body}");
        return reply.Body.GetProperty("jobId").GetGuid();
    }

    public Task<Guid> LibrariesAsync(params Guid[] ids) => SendOkAsync(Put, "/libraries",
        new { revision = NextRevision(), libraries = ids.Select(id => new { libraryId = id, name = "Filmy" }) });

    public async Task<Guid> StartAsync(long? revision = null)
    {
        var runId = Guid.NewGuid();
        await SendOkAsync(Post, "/sync/runs", new { runId, revision = revision ?? NextRevision() });
        return runId;
    }

    public Task<Guid> BatchAsync(Guid runId, int sequence, params object[] items) =>
        SendOkAsync(Post, $"/sync/runs/{runId}/batches", new { sequence, items });

    public Task<Guid> CompleteAsync(Guid runId, int batchCount, int itemCount, bool partial = false) =>
        SendOkAsync(Post, $"/sync/runs/{runId}/complete", partial ? new { batchCount, itemCount, partial } : new { batchCount, itemCount });

    /// <summary>Pełny przebieg w partiach po 200. Zwraca zadanie complete.</summary>
    public Task<Guid> FullAsync(params object[] items) => FullAsync(false, items);

    public async Task<Guid> FullAsync(bool partial, object[] items)
    {
        var runId = await StartAsync();
        object[][] batches = items.Length == 0 ? [[]] : [.. items.Chunk(200)];
        foreach (var (sequence, batch) in batches.Index()) await BatchAsync(runId, sequence, batch);
        return await CompleteAsync(runId, batches.Length, items.Length, partial);
    }

    public Task<Guid> ChangesAsync(long revision, object[] upserts, params string[] removed) => SendOkAsync(Post, "/sync/changes",
        new { changeId = Guid.NewGuid(), revision, upserts, removedCopyIds = removed.Select(CopyId) });

    public async Task<JsonElement> JobAsync(Guid jobId)
    {
        var reply = await plugin.SendAsync(api, HttpMethod.Get, $"/api/plugin/v1/sync/jobs/{jobId}");
        Assert.Equal(200, reply.Status);
        return reply.Body;
    }

    public object Movie(string copy, string title, string? imdb = null, string? tmdb = null, string? tvdb = null,
        string? language = "pl", int? year = 2021, Guid? library = null, string? cover = null, object? extended = null) => new
        {
            copyId = CopyId(copy),
            libraryId = library ?? Library,
            type = "movie",
            title,
            originalTitle = title + " (oryg.)",
            metadataLanguage = language,
            year,
            providerIds = new { imdb, tmdb, tvdb },
            coverSha256 = cover,
            extended,
            technical = new { width = 3840, height = 2160, videoRange = "HDR10", videoCodec = "hevc", audio = new[] { new { language = "pol", codec = "eac3", channels = 6 } } },
        };

    public static string CopyId(string copy) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(copy)));
}

public partial class SyncTests(SyncDatabase database) : IClassFixture<SyncDatabase>, IAsyncDisposable
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Baza jest wspólna, a testy zakładają domyślny zakres importu. Wraca także po nieudanym teście.</summary>
    public async ValueTask DisposeAsync()
    {
        await database.RunAsync(DbRole.Catalog, "UPDATE catalog.import_settings SET fields = DEFAULT, auto_add = DEFAULT");
        GC.SuppressFinalize(this);
    }

    // Losowe ID, żeby testy na wspólnej bazie nie trafiały na te same filmy.
    private static string Number() => RandomNumberGenerator.GetInt32(1_000_000, 100_000_000).ToString();
    private static string Imdb() => "tt" + Number();

    private SyncProcessor Processor(Action? afterCatalog = null) => new(
        NpgsqlDataSource.Create(database.ConnectionString(DbRole.Availability)),
        new CatalogMatcher(NpgsqlDataSource.Create(database.ConnectionString(DbRole.Catalog))),
        NullLogger<SyncProcessor>.Instance) { AfterCatalogSaved = afterCatalog };

    private async Task DrainAsync(SyncProcessor? processor = null)
    {
        processor ??= Processor();
        while (await processor.ProcessNextAsync(Token)) { }
    }

    /// <summary>Kopie instancji jako "nazwa:stan", np. "a:ok", "b:missing_id", "c:removed".</summary>
    private async Task<string> CopiesAsync(Syncer syncer, params string[] names)
    {
        List<string> states = [];
        foreach (var name in names)
        {
            states.Add(name + ":" + (await database.RunAsync(DbRole.Availability, $"""
                SELECT CASE WHEN removed_at IS NOT NULL THEN 'removed' ELSE coalesce(pending_reason, 'ok') END
                FROM availability.copies WHERE instance_id = '{syncer.InstanceId}' AND copy_id = '{Syncer.CopyId(name)}'
                """) ?? "none"));
        }

        return string.Join(' ', states);
    }

    private async Task<Guid?> MediaAsync(Syncer syncer, string copy) => await database.RunAsync(DbRole.Availability,
        $"SELECT media_id FROM availability.copies WHERE instance_id = '{syncer.InstanceId}' AND copy_id = '{Syncer.CopyId(copy)}'") as Guid?;

    private async Task<long> CountMediaAsync(string imdb) => (long)(await database.RunAsync(DbRole.Catalog,
        $"SELECT count(DISTINCT media_id) FROM catalog.external_ids WHERE provider = 'imdb' AND value = '{imdb}'"))!;

    private async Task<(TestApi Api, Browser Admin, Syncer Syncer)> StartAsync()
    {
        var api = new TestApi(database);
        var admin = await api.AdminAsync();
        return (api, admin, await Syncer.CreateAsync(api, admin));
    }

    [Fact]
    public async Task Pelny_import_zapisuje_kopie_i_podaje_wynik()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        string a = Imdb(), b = Imdb();
        var runId = await syncer.StartAsync();
        var batch = await syncer.BatchAsync(runId, 0,
            syncer.Movie("a", "A", a), syncer.Movie("a2", "A inna wersja", a), syncer.Movie("bez", "Plik.Bez.Id"),
            syncer.Movie("zla", "Zła biblioteka", b, library: Guid.NewGuid()));
        var complete = await syncer.CompleteAsync(runId, 1, 4);
        Assert.Equal("queued", (await syncer.JobAsync(batch)).GetProperty("status").GetString());
        await DrainAsync();

        var job = await syncer.JobAsync(batch);
        var counts = job.GetProperty("counts");
        Assert.Equal("done", job.GetProperty("status").GetString());
        Assert.Equal((4, 3, 1), (counts.GetProperty("items").GetInt32(), counts.GetProperty("applied").GetInt32(), counts.GetProperty("pending").GetInt32()));
        Assert.Equal(1, counts.GetProperty("skipped").GetProperty("unknown_library").GetInt32());
        Assert.Equal("done", (await syncer.JobAsync(complete)).GetProperty("status").GetString());
        Assert.Equal("a:ok a2:ok bez:missing_id zla:none", await CopiesAsync(syncer, "a", "a2", "bez", "zla"));
        Assert.Equal(await MediaAsync(syncer, "a"), await MediaAsync(syncer, "a2"));

        Assert.Equal(2, (await syncer.Plugin.StatusAsync(api)).Body.GetProperty("lastRevision").GetInt64());
        var row = (await admin.GetAsync("/api/admin/instances")).Body.EnumerateArray()
            .Single(instance => instance.GetProperty("instanceId").GetGuid() == syncer.InstanceId);
        Assert.Equal((2, 1), (row.GetProperty("copyCount").GetInt32(), row.GetProperty("pendingCount").GetInt32()));
        Assert.Equal(JsonValueKind.String, row.GetProperty("lastSyncAt").ValueKind);

        // Cudzego zadania nie widać.
        var other = await Syncer.CreateAsync(api, admin);
        Assert.Equal("unknown_job", (await other.Plugin.SendAsync(api, HttpMethod.Get, $"/api/plugin/v1/sync/jobs/{batch}")).ErrorCode);
    }

    [Fact]
    public async Task Powtorzenie_daje_to_samo_zadanie_a_inna_tresc_409()
    {
        var (api, _, syncer) = await StartAsync();
        using var __ = api;
        var runId = Guid.NewGuid();
        var start = new { runId, revision = syncer.NextRevision() };
        var movie = syncer.Movie("a", "A", Imdb());
        var batch = new { sequence = 0, items = new[] { movie } };
        var complete = new { batchCount = 1, itemCount = 1 };
        (string Path, object Body, object Other)[] operations =
        [
            ("/sync/runs", start, new { runId, revision = 999 }),
            ($"/sync/runs/{runId}/batches", batch, new { sequence = 0, items = Array.Empty<object>() }),
            ($"/sync/runs/{runId}/complete", complete, new { batchCount = 2, itemCount = 1 }),
        ];
        foreach (var (path, body, other) in operations)
        {
            var jobs = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => syncer.SendOkAsync(Syncer.Post, path, body)));
            Assert.Single(jobs.Distinct());
            var mismatch = await syncer.SendAsync(Syncer.Post, path, other);
            Assert.Equal((409, "content_mismatch"), (mismatch.Status, mismatch.ErrorCode));
            await DrainAsync();
            Assert.Equal(jobs[0], await syncer.SendOkAsync(Syncer.Post, path, body));
        }

        Assert.Equal("a:ok", await CopiesAsync(syncer, "a"));
    }

    [Fact]
    public async Task Zla_struktura_odrzuca_calosc()
    {
        var (api, _, syncer) = await StartAsync();
        using var __ = api;
        var runId = await syncer.StartAsync();
        async Task CheckAsync(int status, string code, HttpMethod method, string path, object body)
        {
            var reply = await syncer.SendAsync(method, path, body);
            Assert.Equal((status, code), (reply.Status, reply.ErrorCode));
        }

        var batches = $"/sync/runs/{runId}/batches";
        await CheckAsync(422, "invalid_data", Syncer.Post, batches, new { sequence = -1, items = Array.Empty<object>() });
        await CheckAsync(422, "invalid_data", Syncer.Post, batches, new { sequence = 0 });
        await CheckAsync(422, "invalid_data", Syncer.Post, batches, new[] { 1 });
        await CheckAsync(413, "too_many_items", Syncer.Post, batches, new { sequence = 0, items = new int[201] });
        await CheckAsync(422, "invalid_data", Syncer.Post, "/sync/runs", new { runId = "x", revision = 1 });
        await CheckAsync(422, "invalid_data", Syncer.Post, $"/sync/runs/{runId}/complete", new { batchCount = 1 });
        await CheckAsync(422, "invalid_data", Syncer.Put, "/libraries", new { revision = 5, libraries = new[] { new { libraryId = "x" } } });
        await CheckAsync(422, "invalid_data", Syncer.Put, "/libraries",
            new { revision = 5, libraries = Enumerable.Repeat(new { libraryId = runId, name = "A" }, 2) });
        await CheckAsync(404, "unknown_run", Syncer.Post, $"/sync/runs/{Guid.NewGuid()}/batches", new { sequence = 0, items = Array.Empty<object>() });
        Assert.Equal("invalid_json", (await syncer.Plugin.SendAsync(api, Syncer.Post, "/api/plugin/v1/sync/runs", "{"u8.ToArray())).ErrorCode);
    }

    [Fact]
    public async Task Complete_usuwa_brakujace_kopie_a_wyzsza_rewizja_je_przywraca()
    {
        var (api, _, syncer) = await StartAsync();
        using var __ = api;
        string a = Imdb(), b = Imdb();
        await syncer.FullAsync(syncer.Movie("a", "A", a), syncer.Movie("b", "B", b));
        await syncer.FullAsync(syncer.Movie("a", "A", a));
        await DrainAsync();
        Assert.Equal("a:ok b:removed", await CopiesAsync(syncer, "a", "b"));
        Assert.Equal(1, await CountMediaAsync(b)); // Film zostaje w katalogu.

        await syncer.FullAsync(syncer.Movie("a", "A", a), syncer.Movie("b", "B", b));
        await DrainAsync();
        Assert.Equal("a:ok b:ok", await CopiesAsync(syncer, "a", "b"));
    }

    [Theory]
    [InlineData("brak partii")]
    [InlineData("luka w numerach")]
    [InlineData("zla liczba pozycji")]
    [InlineData("zla liczba partii")]
    [InlineData("zle copyId")]
    [InlineData("bez complete")]
    public async Task Niekompletny_przebieg_niczego_nie_usuwa(string problem)
    {
        var (api, _, syncer) = await StartAsync();
        using var __ = api;
        string a = Imdb(), b = Imdb();
        await syncer.FullAsync(syncer.Movie("a", "A", a), syncer.Movie("b", "B", b));

        var runId = await syncer.StartAsync();
        await syncer.BatchAsync(runId, problem == "luka w numerach" ? 1 : 0, problem == "zle copyId"
            ? [syncer.Movie("a", "A", a), new { copyId = "zle", libraryId = syncer.Library, type = "movie", title = "X" }]
            : [syncer.Movie("a", "A", a)]);
        Guid? complete = problem switch
        {
            "brak partii" => await syncer.CompleteAsync(runId, 2, 2),
            "zla liczba pozycji" => await syncer.CompleteAsync(runId, 1, 2),
            "zla liczba partii" => await syncer.CompleteAsync(runId, 0, 1),
            "zle copyId" => await syncer.CompleteAsync(runId, 1, 2),
            "luka w numerach" => await syncer.CompleteAsync(runId, 1, 1),
            _ => null,
        };
        await DrainAsync();
        Assert.Equal("a:ok b:ok", await CopiesAsync(syncer, "a", "b"));
        if (complete is not { } jobId) return;
        var job = await syncer.JobAsync(jobId);
        Assert.True(job.GetProperty("counts").GetProperty("removalSkipped").GetBoolean());
        Assert.Equal(problem == "zle copyId" ? "done" : "failed", job.GetProperty("status").GetString());
        Assert.Equal(problem == "zle copyId" ? null : "incomplete_run", job.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Pozycja_z_bledem_liczy_sie_jako_obecna()
    {
        var (api, _, syncer) = await StartAsync();
        using var __ = api;
        string a = Imdb();
        await syncer.FullAsync(syncer.Movie("a", "A", a), syncer.Movie("b", "B", Imdb()));
        await syncer.FullAsync(new { copyId = Syncer.CopyId("a"), libraryId = syncer.Library, type = "movie" });
        await DrainAsync();
        Assert.Equal("a:ok b:removed", await CopiesAsync(syncer, "a", "b"));
    }

    [Fact]
    public async Task Nowszy_przebieg_uniewaznia_poprzedni_a_stary_wygasa()
    {
        var (api, _, syncer) = await StartAsync();
        using var __ = api;
        string a = Imdb(), b = Imdb();
        await syncer.FullAsync(syncer.Movie("a", "A", a), syncer.Movie("b", "B", b));
        var old = await syncer.StartAsync();
        await syncer.BatchAsync(old, 0, syncer.Movie("a", "A", a));
        var current = await syncer.StartAsync();
        Assert.Equal((409, "run_closed"), Code(await syncer.SendAsync(Syncer.Post, $"/sync/runs/{old}/complete", new { batchCount = 1, itemCount = 1 })));
        Assert.Equal((409, "run_closed"), Code(await syncer.SendAsync(Syncer.Post, $"/sync/runs/{old}/batches", new { sequence = 1, items = Array.Empty<object>() })));
        await DrainAsync();
        Assert.Equal("a:ok b:ok", await CopiesAsync(syncer, "a", "b"));

        await database.RunAsync(DbRole.Availability,
            $"UPDATE availability.sync_runs SET created_at = now() - interval '25 hours' WHERE run_id = '{current}'");
        Assert.Equal((409, "run_expired"), Code(await syncer.SendAsync(Syncer.Post, $"/sync/runs/{current}/complete", new { batchCount = 0, itemCount = 0 })));

        static (int, string?) Code(Reply reply) => (reply.Status, reply.ErrorCode);
    }

    [Fact]
    public async Task Starsza_rewizja_nie_cofa_danych_ani_nie_przywraca_usunietej_kopii()
    {
        var (api, _, syncer) = await StartAsync();
        using var __ = api;
        string a = Imdb(), b = Imdb(), c = Imdb();
        var old = await syncer.StartAsync(5);
        await syncer.BatchAsync(old, 0, syncer.Movie("a", "Nowy", a, year: 2000), syncer.Movie("b", "B", b));
        await DrainAsync();
        // Zmiana i usunięcia w trakcie przebiegu. Kopii "d" portal jeszcze nie zna, a i tak musi zapamiętać usunięcie.
        var change = await syncer.ChangesAsync(7, [syncer.Movie("a", "Nowy", a, year: 2000)], "b", "d");
        await DrainAsync();
        Assert.Equal(1, (await syncer.JobAsync(change)).GetProperty("counts").GetProperty("removed").GetInt32());
        var late = await syncer.BatchAsync(old, 1, syncer.Movie("a", "Stary", a, year: 1999), syncer.Movie("b", "B", b),
            syncer.Movie("c", "C", c), syncer.Movie("d", "D", Imdb()));
        await syncer.CompleteAsync(old, 2, 6);
        await DrainAsync();
        Assert.Equal("a:ok b:removed c:ok d:removed", await CopiesAsync(syncer, "a", "b", "c", "d"));
        Assert.Equal(3, (await syncer.JobAsync(late)).GetProperty("counts").GetProperty("outdated").GetInt32());
        Assert.Equal(2000, await database.RunAsync(DbRole.Availability,
            $"SELECT source_year FROM availability.copies WHERE instance_id = '{syncer.InstanceId}' AND copy_id = '{Syncer.CopyId("a")}'"));
    }

    [Fact]
    public async Task Odznaczona_biblioteka_traci_kopie_a_starsza_lista_jest_ignorowana()
    {
        var (api, _, syncer) = await StartAsync();
        using var __ = api;
        var second = Guid.NewGuid();
        await syncer.LibrariesAsync(syncer.Library, second);
        string a = Imdb();
        await syncer.FullAsync(syncer.Movie("a", "A", a), syncer.Movie("a-druga", "A", a, library: second));
        await syncer.LibrariesAsync(second);
        await syncer.SendOkAsync(Syncer.Put, "/libraries", new { revision = 0, libraries = Array.Empty<object>() });
        await DrainAsync();
        Assert.Equal("a:removed a-druga:ok", await CopiesAsync(syncer, "a", "a-druga"));

        await syncer.LibrariesAsync();
        await DrainAsync();
        Assert.Equal("a:removed a-druga:removed", await CopiesAsync(syncer, "a", "a-druga"));
        Assert.Equal(1, await CountMediaAsync(a));
    }

    [Fact]
    public async Task Sprzeczne_id_nie_scalaja_filmow()
    {
        var (api, _, syncer) = await StartAsync();
        using var __ = api;
        string imdb1 = Imdb(), imdb2 = Imdb(), tmdb1 = Number(), tmdb2 = Number(), tvdb = Number();
        await syncer.FullAsync(
            syncer.Movie("a", "A", imdb1, tmdb1),
            syncer.Movie("b", "B", imdb2),
            syncer.Movie("sprzeczne", "A", imdb1, tmdb2),
            syncer.Movie("dwa-filmy", "A", imdb2, tmdb1),
            syncer.Movie("bez-id", "A"),
            syncer.Movie("uzupelnia", "A", tmdb: tmdb1, tvdb: tvdb),
            syncer.Movie("po-nowym", "A", tvdb: tvdb));
        await DrainAsync();
        Assert.Equal("a:ok b:ok sprzeczne:conflict dwa-filmy:conflict bez-id:missing_id uzupelnia:ok po-nowym:ok",
            await CopiesAsync(syncer, "a", "b", "sprzeczne", "dwa-filmy", "bez-id", "uzupelnia", "po-nowym"));
        Assert.Equal(await MediaAsync(syncer, "a"), await MediaAsync(syncer, "po-nowym"));
        Assert.NotEqual(await MediaAsync(syncer, "a"), await MediaAsync(syncer, "b"));
        Assert.Equal(0L, await database.RunAsync(DbRole.Catalog, $"SELECT count(*) FROM catalog.external_ids WHERE value = '{tmdb2}'"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Awaria_miedzy_katalogiem_a_dostepnoscia_nie_gubi_i_nie_dubluje(bool killed)
    {
        var (api, _, syncer) = await StartAsync();
        using var __ = api;
        string a = Imdb(), b = Imdb();
        await syncer.FullAsync(syncer.Movie("a", "A", a), syncer.Movie("b", "B", b));

        // Pierwszy wariant to zwykły błąd, drugi zachowuje się jak zabity proces: nic nie posprząta.
        var crashed = false;
        var crashing = Processor(() =>
        {
            crashed = true;
            throw killed ? new OperationCanceledException() : new InvalidOperationException("awaria");
        });
        try
        {
            while (!crashed) await crashing.ProcessNextAsync(Token);
        }
        catch (OperationCanceledException) when (killed)
        {
        }

        Assert.Equal(1, await CountMediaAsync(a));
        Assert.Equal("a:none b:none", await CopiesAsync(syncer, "a", "b"));
        Assert.Equal(killed ? "processing" : "queued", await database.RunAsync(DbRole.Availability,
            $"SELECT status FROM availability.sync_jobs WHERE instance_id = '{syncer.InstanceId}' AND kind = 'batch'"));
        // Zadanie complete nie może wyprzedzić partii, która czeka na ponowienie.
        if (!killed)
        {
            await DrainAsync();
            Assert.Equal("queued", await database.RunAsync(DbRole.Availability,
                $"SELECT status FROM availability.sync_jobs WHERE instance_id = '{syncer.InstanceId}' AND kind = 'complete'"));
        }

        await database.RunAsync(DbRole.Availability, "UPDATE availability.sync_jobs SET next_attempt_at = now()");
        await DrainAsync();
        Assert.Equal((1, 1), (await CountMediaAsync(a), await CountMediaAsync(b)));
        Assert.Equal("a:ok b:ok", await CopiesAsync(syncer, "a", "b"));
        Assert.Equal(1L, await database.RunAsync(DbRole.Catalog,
            $"SELECT count(*) FROM catalog.media m WHERE m.media_id = '{await MediaAsync(syncer, "a")}'"));
        Assert.Equal(2L, await database.RunAsync(DbRole.Catalog,
            $"SELECT count(*) FROM catalog.media WHERE source_instance_id = '{syncer.InstanceId}'"));
    }

    [Fact]
    public async Task Dwa_workery_i_dwie_instancje_daja_jeden_film_i_zachowuja_kolejnosc()
    {
        var (api, admin, first) = await StartAsync();
        using var _ = api;
        var second = await Syncer.CreateAsync(api, admin);
        var ids = Enumerable.Range(0, 60).Select(_ => Imdb()).ToArray();
        foreach (var syncer in new[] { first, second })
        {
            // Kilka przebiegów pod rząd: gdyby kolejność się pomieszała, wygrałby zły rok albo znikłyby kopie.
            for (var round = 1; round <= 3; round++)
            {
                var runId = await syncer.StartAsync();
                for (var batch = 0; batch < 3; batch++)
                {
                    await syncer.BatchAsync(runId, batch, [.. ids.Skip(batch * 20).Take(20)
                        .Select(id => syncer.Movie(id, $"Film {id}", id, year: 2000 + round))]);
                }

                await syncer.CompleteAsync(runId, 3, 60);
            }
        }

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => DrainAsync()));
        await DrainAsync();
        Assert.Equal(60L, await database.RunAsync(DbRole.Catalog,
            $"SELECT count(DISTINCT media_id) FROM catalog.external_ids WHERE value IN ('{string.Join("','", ids)}')"));
        foreach (var syncer in new[] { first, second })
        {
            Assert.Equal(60L, await database.RunAsync(DbRole.Availability, $"""
                SELECT count(*) FROM availability.copies
                WHERE instance_id = '{syncer.InstanceId}' AND removed_at IS NULL AND media_id IS NOT NULL AND source_year = 2003
                """));
        }

        Assert.Equal(0L, await database.RunAsync(DbRole.Availability, $"""
            SELECT count(*) FROM availability.sync_jobs
            WHERE instance_id IN ('{first.InstanceId}', '{second.InstanceId}') AND (status <> 'done' OR attempts <> 1)
            """));
    }

    [Fact]
    public async Task Obcy_serwer_nie_nadpisuje_tytulu_a_wlasny_moze()
    {
        var (api, admin, first) = await StartAsync();
        using var _ = api;
        var second = await Syncer.CreateAsync(api, admin);
        var id = Imdb();
        await first.FullAsync(first.Movie("a", "Tytuł", id, year: null));
        await DrainAsync();
        await second.FullAsync(second.Movie("a", "Inny", id, year: 1990), second.Movie("en", "Title", id, language: "en"));
        await DrainAsync();
        var media = await MediaAsync(first, "a");
        async Task<object?> TitleAsync(string language) => await database.RunAsync(DbRole.Catalog,
            $"SELECT title FROM catalog.media_titles WHERE media_id = '{media}' AND language = '{language}'");
        Assert.Equal(("Tytuł", "Title"), (await TitleAsync("pl"), await TitleAsync("en")));
        Assert.Equal(1990, await database.RunAsync(DbRole.Catalog, $"SELECT year FROM catalog.media WHERE media_id = '{media}'"));

        await first.FullAsync(first.Movie("a", "Poprawiony", id));
        await DrainAsync();
        Assert.Equal("Poprawiony", await TitleAsync("pl"));
        await database.RunAsync(DbRole.Catalog, $"UPDATE catalog.media_titles SET title = 'Ręczny', source = 'manual' WHERE media_id = '{media}'");
        await first.FullAsync(first.Movie("a", "Z importu", id));
        await DrainAsync();
        Assert.Equal("Ręczny", await TitleAsync("pl"));
    }

    [Fact]
    public async Task Dwa_konta_widza_ten_sam_katalog_ale_inna_dostepnosc()
    {
        var (api, admin, first) = await StartAsync();
        using var _ = api;
        var second = await Syncer.CreateAsync(api, admin);
        string shared = Imdb(), onlySecond = Imdb();
        await first.FullAsync(first.Movie("a", "Wspólny", shared), first.Movie("tajne", "Plik.Bez.Id"));
        await second.FullAsync(second.Movie("a", "Wspólny", shared), second.Movie("b", "Tylko drugi", onlySecond));
        await DrainAsync();
        var sharedId = await MediaAsync(first, "a");
        var secondId = await MediaAsync(second, "b");

        await database.RunAsync(DbRole.Identity, $"""
            INSERT INTO identity.users (user_id, email, email_normalized, password_hash)
            SELECT gen_random_uuid(), 'widz@example.test', 'widz@example.test', password_hash
            FROM identity.users WHERE email = '{TestApi.AdminEmail}' ON CONFLICT DO NOTHING
            """);
        var viewer = api.NewBrowser();
        await viewer.LoginAsync("widz@example.test", TestApi.AdminPassword);

        async Task<(int All, int Available, int Shared, int Second)> SeeAsync(Browser browser)
        {
            var all = (await browser.GetAsync("/api/movies?lang=pl")).Body;
            var available = (await browser.GetAsync("/api/movies?lang=pl&available=true")).Body;
            Assert.DoesNotContain("Plik.Bez.Id", all.ToString());
            async Task<int> ServersAsync(Guid? id) =>
                (await browser.GetAsync($"/api/movies/{id}?lang=pl")).Body.GetProperty("servers").GetArrayLength();
            // Licznik na liście musi zgadzać się ze szczegółami.
            foreach (var movie in all.GetProperty("movies").EnumerateArray())
                Assert.Equal(await ServersAsync(movie.GetProperty("mediaId").GetGuid()), movie.GetProperty("serverCount").GetInt32());
            return (all.GetProperty("total").GetInt32(), available.GetProperty("total").GetInt32(), await ServersAsync(sharedId), await ServersAsync(secondId));
        }

        var users = (await admin.GetAsync($"/api/admin/instances/{first.InstanceId}/users")).Body.EnumerateArray()
            .ToDictionary(user => user.GetProperty("email").GetString()!, user => user.GetProperty("userId").GetGuid());
        Task<Reply> AssignAsync(HttpMethod method, Syncer server, string email) =>
            admin.SendAsync(method, $"/api/admin/instances/{server.InstanceId}/users/{users[email]}", null);

        // Testy tej klasy mają wspólną bazę, więc zaczynamy bez przypisań z innych testów.
        await database.RunAsync(DbRole.Availability, "DELETE FROM availability.user_assignments");
        // Bez przypisania nikt nie widzi dostępności, także administrator.
        var before = await SeeAsync(admin);
        Assert.Equal((0, 0, 0), (before.Available, before.Shared, before.Second));
        Assert.Equal(before, await SeeAsync(viewer));

        Assert.Equal(204, (await AssignAsync(HttpMethod.Put, first, "widz@example.test")).Status);
        Assert.Equal(204, (await AssignAsync(HttpMethod.Put, first, "widz@example.test")).Status);
        await AssignAsync(HttpMethod.Put, first, TestApi.AdminEmail);
        await AssignAsync(HttpMethod.Put, second, TestApi.AdminEmail);
        Assert.Equal((before.All, 1, 1, 0), await SeeAsync(viewer));
        Assert.Equal((before.All, 2, 2, 1), await SeeAsync(admin));

        // Zablokowany serwer i nieznany tryb dostępu niczego nie ujawniają.
        await admin.SetStatusAsync(second.InstanceId, "blocked");
        Assert.Equal((before.All, 1, 1, 0), await SeeAsync(admin));
        await admin.SetStatusAsync(second.InstanceId, "active");
        Assert.Equal((before.All, 2, 2, 1), await SeeAsync(admin));
        await database.RunAsync(DbRole.Availability, $"UPDATE availability.instances SET access_mode = 'paired' WHERE instance_id = '{second.InstanceId}'");
        Assert.Equal((before.All, 1, 1, 0), await SeeAsync(admin));

        await AssignAsync(HttpMethod.Delete, first, "widz@example.test");
        Assert.Equal((before.All, 0, 0, 0), await SeeAsync(viewer));
        Assert.Equal(404, (await admin.SendAsync(HttpMethod.Put, $"/api/admin/instances/{first.InstanceId}/users/{Guid.NewGuid()}", null)).Status);
        Assert.Equal(403, (await viewer.GetAsync($"/api/admin/instances/{first.InstanceId}/users")).Status);
        Assert.Equal(401, (await api.NewBrowser().GetAsync("/api/movies")).Status);
        Assert.Equal(401, (await api.NewBrowser().GetAsync($"/api/movies/{sharedId}")).Status);
    }

    [Fact]
    public async Task Szczegoly_pokazuja_wersje_i_nieaktualny_serwer()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        var id = Imdb();
        await syncer.FullAsync(syncer.Movie("a", "Diuna", id), syncer.Movie("en", "Dune", id, language: "en"));
        await DrainAsync();
        var adminId = (await admin.GetAsync($"/api/admin/instances/{syncer.InstanceId}/users")).Body.EnumerateArray()
            .Single(user => user.GetProperty("email").GetString() == TestApi.AdminEmail).GetProperty("userId").GetGuid();
        await admin.SendAsync(HttpMethod.Put, $"/api/admin/instances/{syncer.InstanceId}/users/{adminId}", null);
        var path = $"/api/movies/{await MediaAsync(syncer, "a")}?lang=";

        var movie = (await admin.GetAsync(path + "pl")).Body;
        Assert.Equal(("Diuna", id), (movie.GetProperty("title").GetString(), movie.GetProperty("externalIds").GetProperty("imdb").GetString()));
        Assert.Equal("Dune", (await admin.GetAsync(path + "en")).Body.GetProperty("title").GetString());
        Assert.Equal("Dune", (await admin.GetAsync(path + "de")).Body.GetProperty("title").GetString());
        var server = movie.GetProperty("servers").EnumerateArray().Single();
        Assert.False(server.GetProperty("stale").GetBoolean());
        var copy = server.GetProperty("copies").EnumerateArray().First();
        Assert.Equal(("HDR10", 3840, "pol"), (copy.GetProperty("videoRange").GetString(), copy.GetProperty("width").GetInt32(),
            copy.GetProperty("audio")[0].GetProperty("language").GetString()));

        await database.RunAsync(DbRole.Availability,
            $"UPDATE availability.instances SET last_sync_at = now() - interval '49 hours' WHERE instance_id = '{syncer.InstanceId}'");
        Assert.True((await admin.GetAsync(path + "pl")).Body.GetProperty("servers")[0].GetProperty("stale").GetBoolean());
        Assert.Equal(404, (await admin.GetAsync($"/api/movies/{Guid.NewGuid()}")).Status);
    }

    [Fact]
    public async Task Wyszukiwarka_nie_widzi_danych_moderacji_ani_kolejki()
    {
        await database.RunAsync(DbRole.Search, "SELECT copy_id, media_id FROM availability.copies LIMIT 1");
        foreach (var column in new[] { "source_title", "source_imdb", "pending_reason" })
            await database.AssertDeniedAsync(DbRole.Search, $"SELECT {column} FROM availability.copies LIMIT 1");
        foreach (var table in new[] { "sync_jobs", "sync_runs", "sync_queues" })
            await database.AssertDeniedAsync(DbRole.Search, $"SELECT count(*) FROM availability.{table}");
    }
}
