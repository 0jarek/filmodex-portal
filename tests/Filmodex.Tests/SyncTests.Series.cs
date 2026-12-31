using System.Text.Json;
using Filmodex.Data;

namespace Filmodex.Tests;

/// <summary>Seriale i odcinki.</summary>
public partial class SyncTests
{
    private static object Series(Syncer syncer, string copy, string title, string? imdb = null, string? tmdb = null, string? status = "continuing",
        int? endYear = 2013, Guid? library = null) => new
        {
            copyId = Syncer.CopyId(copy), libraryId = library ?? syncer.Library, type = "series", title, metadataLanguage = "pl", year = 2008, endYear, status,
            displayOrder = (string?)null, providerIds = new { imdb, tmdb, tvdb = (string?)null },
        };

    private static object Episode(Syncer syncer, string copy, string series, int? season = 1, int? number = 1, string? title = "Tytuł odcinka", Guid? library = null) => new
    {
        copyId = Syncer.CopyId(copy), libraryId = library ?? syncer.Library, type = "episode", seriesCopyId = Syncer.CopyId(series),
        seasonNumber = season, episodeNumber = number, title, providerIds = new { tmdb = "62086" },
        technical = new { width = 1920, height = 1080, videoRange = "SDR", videoCodec = "h264" },
    };

    private async Task<JsonElement> CountsAsync(Syncer syncer, Guid job)
    {
        await DrainAsync();
        var result = await syncer.JobAsync(job);
        Assert.Equal("done", result.GetProperty("status").GetString());
        return result.GetProperty("counts");
    }

    private static int Count(JsonElement counts, string name) => counts.GetProperty(name).GetInt32();

    /// <summary>Ile plików tej pozycji pokazuje polityka dostępu osobie przypisanej do serwera.</summary>
    private async Task<long> VisibleAsync(Syncer syncer, Guid? media)
    {
        var viewer = Guid.NewGuid();
        await database.RunAsync(DbRole.Availability, $"INSERT INTO availability.user_assignments (user_id, instance_id, granted_by) VALUES ('{viewer}', '{syncer.InstanceId}', '{viewer}')");
        return (long)(await database.RunAsync(DbRole.Search, $"SELECT count(*) FROM availability.visible_copies('{viewer}') WHERE media_id = '{media}'"))!;
    }

    [Fact]
    public async Task Serial_i_film_o_tym_samym_id_to_dwie_pozycje()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        Assert.Equal(["movie", "series", "episode"], (await syncer.Plugin.StatusAsync(api)).Body.GetProperty("itemTypes").EnumerateArray().Select(type => type.GetString()));
        string tmdb = Number(), imdb = Imdb();
        // Odcinek przed serialem w tej samej partii, a oba pliki odcinka 1 to dwie wersje.
        var job = await syncer.ChangesAsync(syncer.NextRevision(),
            [Episode(syncer, "o1", "s"), Episode(syncer, "o1b", "s"), syncer.Movie("f", "Film", imdb, tmdb), Series(syncer, "s", "Serial", tmdb: tmdb), Episode(syncer, "o2", "s", number: 2, title: null)]);
        var counts = await CountsAsync(syncer, job);
        Assert.Equal((5, 5, 0, 0), (Count(counts, "items"), Count(counts, "applied"), Count(counts, "pending"), Count(counts, "waitingForSeries")));

        var (film, series) = (await MediaAsync(syncer, "f"), await MediaAsync(syncer, "s"));
        Assert.NotEqual(film, series);
        Assert.Equal((series, series), (await MediaAsync(syncer, "o1"), await MediaAsync(syncer, "o2")));
        // Wpis serialu nie jest plikiem.
        Assert.Equal((1, 3), (await VisibleAsync(syncer, film), await VisibleAsync(syncer, series)));
        var row = (await admin.GetAsync("/api/admin/instances")).Body.EnumerateArray().Single(instance => instance.GetProperty("instanceId").GetGuid() == syncer.InstanceId);
        Assert.Equal((4, 0), (Count(row, "copyCount"), Count(row, "pendingCount")));
        var total = (await admin.GetAsync($"/api/admin/instances/{syncer.InstanceId}/libraries")).Body.GetProperty("total");
        Assert.Equal(["movie 1 1", "series 1 3"], total.GetProperty("types").EnumerateArray().Select(type => $"{type.GetProperty("type").GetString()} {Count(type, "titles")} {Count(type, "files")}"));

        // Drugi serwer trafia w ten sam serial. Lista filmów go nie pokazuje.
        var second = await Syncer.CreateAsync(api, admin);
        await second.FullAsync(Series(second, "x", "Series", tmdb: tmdb), Episode(second, "x1", "x"));
        await DrainAsync();
        Assert.Equal(series, await MediaAsync(second, "x1"));
        Assert.DoesNotContain($"{series}", (await admin.GetAsync("/api/movies?lang=pl&sort=added")).Body.ToString());
        Assert.Contains($"{series}", (await admin.GetAsync("/api/movies?lang=pl&sort=added&type=series")).Body.ToString());

        // Serwer źródłowy zmienia stan serialu i zostaje po tym ślad w historii.
        await syncer.ChangesAsync(syncer.NextRevision(), [Series(syncer, "s", "Serial", tmdb: tmdb, status: "ended", endYear: 2014)]);
        await second.ChangesAsync(second.NextRevision(), [Series(second, "x", "Series", tmdb: tmdb, status: "unreleased", endYear: 1999)]);
        await DrainAsync();
        var edited = await EditedAsync(admin, series);
        Assert.Equal(("series", "ended", 2014), (edited.GetProperty("type").GetString(), edited.GetProperty("seriesStatus").GetString(), Count(edited, "endYear")));
        Assert.Contains(await HistoryAsync(admin, series), entry => entry.GetProperty("field").GetString() == "seriesStatus");
    }

    [Fact]
    public async Task Odcinek_bez_serialu_czeka_ukryty_i_wraca_razem_z_nim()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        var tmdb = Number();
        var counts = await CountsAsync(syncer, await syncer.ChangesAsync(syncer.NextRevision(), [Episode(syncer, "o1", "s"), Episode(syncer, "o2", "s", number: 2)]));
        Assert.Equal((2, 0, 2), (Count(counts, "applied"), Count(counts, "pending"), Count(counts, "waitingForSeries")));
        Assert.Equal("o1:no_series o2:no_series", await CopiesAsync(syncer, "o1", "o2"));
        Assert.Equal(0, (await admin.GetAsync($"/api/admin/moderation?instance={syncer.InstanceId}")).Body.GetProperty("total").GetInt32());

        await syncer.ChangesAsync(syncer.NextRevision(), [Series(syncer, "s", "Serial", tmdb: tmdb)]);
        await DrainAsync();
        var series = await MediaAsync(syncer, "s");
        Assert.Equal(2, await VisibleAsync(syncer, series));

        // Usunięcie serialu ukrywa odcinki, ale ich nie kasuje. Odcinek przysłany w tym czasie też czeka.
        await syncer.ChangesAsync(syncer.NextRevision(), [], "s");
        counts = await CountsAsync(syncer, await syncer.ChangesAsync(syncer.NextRevision(), [Episode(syncer, "o3", "s", number: 3)]));
        Assert.Equal(1, Count(counts, "waitingForSeries"));
        Assert.Equal("s:removed o1:no_series o3:no_series", await CopiesAsync(syncer, "s", "o1", "o3"));
        Assert.Equal(0, await VisibleAsync(syncer, series));
        await syncer.ChangesAsync(syncer.NextRevision(), [Series(syncer, "s", "Serial", tmdb: tmdb)]);
        await DrainAsync();
        Assert.Equal(3, await VisibleAsync(syncer, series));

        // Pełny przebieg bez jednego odcinka usuwa tylko jego.
        await syncer.FullAsync(Series(syncer, "s", "Serial", tmdb: tmdb), Episode(syncer, "o1", "s"), Episode(syncer, "o3", "s", number: 3));
        await DrainAsync();
        Assert.Equal("s:ok o1:ok o2:removed o3:ok", await CopiesAsync(syncer, "s", "o1", "o2", "o3"));

        // Serial musi być z tej samej biblioteki i musi być serialem.
        var other = Guid.NewGuid();
        await syncer.LibrariesAsync(syncer.Library, other);
        counts = await CountsAsync(syncer, await syncer.ChangesAsync(syncer.NextRevision(),
            [Episode(syncer, "o4", "s", library: other), syncer.Movie("film", "Film", Imdb()), Episode(syncer, "o5", "film")]));
        Assert.Equal((1, 2), (Count(counts, "applied"), counts.GetProperty("skipped").GetProperty("invalid_series").GetInt32()));

        // Odznaczona biblioteka zabiera wszystko naraz, a serial zostaje w katalogu.
        await syncer.LibrariesAsync(other);
        await DrainAsync();
        Assert.Equal("s:removed o1:removed", await CopiesAsync(syncer, "s", "o1"));
        Assert.Equal("Serial", (await EditedAsync(admin, series)).GetProperty("languages")[0].GetProperty("title").GetString());
    }

    [Fact]
    public async Task Decyzja_o_serialu_obejmuje_odcinki_i_mozna_ja_cofnac()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        var title = "Folder.Serialu." + Number();
        // Film bez ID o tym samym tytule i roku to osobna grupa.
        object film = syncer.Movie("f", title, year: 2008);
        object[] items = [Series(syncer, "s", title), Episode(syncer, "o1", "s"), Episode(syncer, "o2", "s", number: 2), film];
        var counts = await CountsAsync(syncer, await syncer.ChangesAsync(syncer.NextRevision(), items));
        Assert.Equal((4, 2, 0), (Count(counts, "applied"), Count(counts, "pending"), Count(counts, "waitingForSeries")));
        Assert.Equal("s:missing_id o1:missing_id f:missing_id", await CopiesAsync(syncer, "s", "o1", "f"));

        var queue = (await admin.GetAsync($"/api/admin/moderation?instance={syncer.InstanceId}")).Body;
        Assert.Equal(2, queue.GetProperty("total").GetInt32());
        var group = queue.GetProperty("groups").EnumerateArray().Select(row => row.GetProperty("item")).Single(item => item.GetProperty("type").GetString() == "series");
        Assert.Equal(1, Count(group, "copies"));
        var key = group.GetProperty("key").GetString()!;

        // Serialu nie da się połączyć z filmem. Nowa pozycja z decyzji jest serialem, choć ID ma już film.
        var tmdb = Number();
        await syncer.ChangesAsync(syncer.NextRevision(), [syncer.Movie("inny", "Inny film", tmdb: tmdb)]);
        await DrainAsync();
        await DecideAsync(admin, syncer, key, "match", new { mediaId = await MediaAsync(syncer, "inny") }, "other_type");
        var media = await DecideAsync(admin, syncer, key, "create", new { title = "Dobry serial", language = "pl", ids = new { tmdb } });
        Assert.NotEqual(await MediaAsync(syncer, "inny"), media);
        Assert.Equal("series", (await EditedAsync(admin, media)).GetProperty("type").GetString());
        Assert.Equal((media, 2), (await MediaAsync(syncer, "o1"), await VisibleAsync(syncer, media)));
        Assert.Equal("f:missing_id", await CopiesAsync(syncer, "f"));

        // Ponowny import nie cofa decyzji, a nowy odcinek też ją przejmuje.
        await syncer.ChangesAsync(syncer.NextRevision(), [.. items, Episode(syncer, "o3", "s", number: 3)]);
        await DrainAsync();
        Assert.Equal(3, await VisibleAsync(syncer, media));

        await UndoAsync(admin, media, "decision");
        Assert.Equal("s:missing_id o1:missing_id o3:missing_id", await CopiesAsync(syncer, "s", "o1", "o3"));
        await DecideAsync(admin, syncer, key, "ignore");
        Assert.Equal("s:ignored o3:ignored", await CopiesAsync(syncer, "s", "o3"));
    }

    [Fact]
    public async Task Serial_mozna_dodac_i_poprawic_recznie()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        var tmdb = Number();
        await syncer.ChangesAsync(syncer.NextRevision(), [syncer.Movie("f", "Film", tmdb: tmdb)]);
        await DrainAsync();
        Assert.Equal("invalid_data", (await admin.PostAsync("/api/admin/movies", new { title = "Zły", type = "episode" })).ErrorCode);
        var created = await admin.PostAsync("/api/admin/movies", new { title = "Ręczny serial " + tmdb, language = "pl", type = "series", ids = new { tmdb } });
        Assert.Equal(200, created.Status);
        var media = created.Body.GetProperty("mediaId").GetGuid();
        await ChangeAsync(admin, media, null, new { field = "endYear", value = 2020 }, new { field = "seriesStatus", value = "ended" });
        await ChangeAsync(admin, media, "invalid_data", new { field = "seriesStatus", value = "nieznany" });
        await ChangeAsync(admin, await MediaAsync(syncer, "f"), "invalid_data", new { field = "endYear", value = 2020 });
        async Task<int> FoundAsync(string type) => (await admin.GetAsync($"/api/admin/movies?query={tmdb}{type}")).Body.GetArrayLength();
        Assert.Equal((2, 1, 1), (await FoundAsync(""), await FoundAsync("&type=series"), await FoundAsync("&type=movie")));

        // Import nie zmienia ręcznych pól, a cofnięcie przywraca poprzednią wartość.
        await syncer.ChangesAsync(syncer.NextRevision(), [Series(syncer, "s", "Z serwera", tmdb: tmdb), Episode(syncer, "o", "s")]);
        await DrainAsync();
        Assert.Equal(media, await MediaAsync(syncer, "o"));
        var edited = await EditedAsync(admin, media);
        Assert.Equal((2020, "ended"), (Count(edited, "endYear"), edited.GetProperty("seriesStatus").GetString()));
        await UndoAsync(admin, media, "endYear");
        Assert.Equal(JsonValueKind.Null, (await EditedAsync(admin, media)).GetProperty("endYear").ValueKind);
        await ChangeAsync(admin, media, "has_copies", new { field = "hidden", value = true });
    }

    private static async Task<string?> InitializationAsync(TestApi api, Syncer syncer) =>
        (await syncer.Plugin.StatusAsync(api)).Body.GetProperty("initialization").GetString();

    private static async Task<JsonElement> FirstImportAsync(Browser admin, Syncer syncer) =>
        (await admin.GetAsync($"/api/admin/instances/{syncer.InstanceId}/libraries")).Body.GetProperty("firstImport");

    [Fact]
    public async Task Pierwszy_import_konczy_sie_po_przebiegu_i_okladkach_takze_po_restarcie()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        byte[] good = Image(SkiaSharp.SKEncodedImageFormat.Png, 100, 150), broken = [.. "to nie obraz"u8, .. Guid.NewGuid().ToByteArray()];
        object[] items = [syncer.Movie("a", "A", Imdb(), cover: Hash(good)), syncer.Movie("b", "B", Imdb(), cover: Hash(broken))];
        Assert.Equal("importing", await InitializationAsync(api, syncer));

        // Nieudany pierwszy przebieg niczego nie kończy, choć jego pozycje są zapisane.
        var run = await syncer.StartAsync();
        await syncer.BatchAsync(run, 0, items);
        Assert.Equal((0, 2), (Count(await FirstImportAsync(admin, syncer), "saved"), Count(await FirstImportAsync(admin, syncer), "received")));
        await syncer.CompleteAsync(run, 1, 99);
        await DrainAsync();
        await UploadAsync(api, syncer, good);
        Assert.Equal("importing", await InitializationAsync(api, syncer));

        // Prośba o odświeżenie czeka na koniec, a nie przepada.
        var media = await MediaAsync(syncer, "a");
        Assert.Equal(200, (await admin.PostAsync("/api/admin/refresh", new { mediaIds = new[] { media } })).Status);
        await syncer.StartAsync();
        Assert.Equal(0, (await syncer.Plugin.StatusAsync(api)).Body.GetProperty("refreshCopies").GetArrayLength());

        await syncer.FullAsync(items);
        await DrainAsync();
        Assert.Equal("importing", await InitializationAsync(api, syncer));
        Assert.Equal(JsonValueKind.Null, (await FirstImportAsync(admin, syncer)).GetProperty("completedAt").ValueKind);

        // Nowa replika API po restarcie widzi ten sam stan. Uszkodzona okładka go kończy, bo portal już o nią nie prosi.
        using var restarted = new TestApi(database);
        Assert.Equal("importing", await InitializationAsync(restarted, syncer));
        Assert.Equal("invalid_cover", (await UploadAsync(restarted, syncer, broken)).ErrorCode);
        Assert.Equal("complete", await InitializationAsync(restarted, syncer));
        Assert.Equal(JsonValueKind.String, (await FirstImportAsync(admin, syncer)).GetProperty("completedAt").ValueKind);

        // Stan jest trwały, także gdy przyjdą nowe okładki i biblioteki.
        await syncer.LibrariesAsync(syncer.Library, Guid.NewGuid());
        await syncer.FullAsync([.. items, syncer.Movie("c", "C", Imdb(), cover: Hash(Guid.NewGuid().ToByteArray()))]);
        await DrainAsync();
        Assert.Single(await MissingAsync(api, syncer));
        Assert.Equal("complete", await InitializationAsync(api, syncer));
    }

    [Fact]
    public async Task Niepelny_przebieg_konczy_pierwszy_import_i_niczego_nie_usuwa()
    {
        var (api, admin, syncer) = await StartAsync();
        using var _ = api;
        async Task<JsonElement> LastAsync() => (await admin.GetAsync($"/api/admin/instances/{syncer.InstanceId}/libraries")).Body.GetProperty("lastSync");
        await syncer.ChangesAsync(syncer.NextRevision(), [syncer.Movie("a", "A", Imdb()), syncer.Movie("b", "B", Imdb())]);
        var counts = await CountsAsync(syncer, await syncer.FullAsync(true, [syncer.Movie("a", "A", Imdb())]));
        Assert.Equal((0, true, true), (Count(counts, "removed"), counts.GetProperty("removalSkipped").GetBoolean(), counts.GetProperty("partial").GetBoolean()));
        Assert.NotNull(await MediaAsync(syncer, "b"));
        Assert.Equal("complete", await InitializationAsync(api, syncer));
        Assert.Equal((true, true), ((await LastAsync()).GetProperty("isComplete").GetBoolean(), (await LastAsync()).GetProperty("partial").GetBoolean()));

        // Niepełny przebieg z niezgodnymi liczbami nadal jest nieudany.
        var run = await syncer.StartAsync();
        var failed = await syncer.CompleteAsync(run, 3, 3, partial: true);
        await DrainAsync();
        Assert.Equal("incomplete_run", (await syncer.JobAsync(failed)).GetProperty("error").GetString());
        Assert.Equal("partial", (await syncer.SendAsync(HttpMethod.Post, $"/sync/runs/{await syncer.StartAsync()}/complete", new { batchCount = 0, itemCount = 0, partial = "tak" }))
            .Body.GetProperty("error").GetProperty("details")[0].GetString());

        // Zwykły pełny przebieg usuwa jak zawsze i kończy ostrzeżenie.
        counts = await CountsAsync(syncer, await syncer.FullAsync(syncer.Movie("a", "A", Imdb())));
        Assert.Equal((1, false), (Count(counts, "removed"), counts.GetProperty("partial").GetBoolean()));
        Assert.False((await LastAsync()).GetProperty("partial").GetBoolean());
    }

    [Fact]
    public async Task Pierwszy_import_nie_czeka_na_okladki_dluzej_niz_godzine_ciszy()
    {
        var (api, _, syncer) = await StartAsync();
        using var __ = api;
        byte[] sent = Image(SkiaSharp.SKEncodedImageFormat.Png, 100, 150);
        // Starszy plugin nie zna pola i wysyła zmiany od razu. Portal je przyjmuje.
        await syncer.ChangesAsync(syncer.NextRevision(), [syncer.Movie("z", "Z", Imdb())]);
        await syncer.FullAsync(syncer.Movie("z", "Z", Imdb()), syncer.Movie("a", "A", Imdb(), cover: Hash(sent)), syncer.Movie("b", "B", Imdb(), cover: Hash(Guid.NewGuid().ToByteArray())));
        await DrainAsync();
        Assert.Equal("z:ok a:ok", await CopiesAsync(syncer, "z", "a"));
        await UploadAsync(api, syncer, sent);

        // Przebieg skończył się dawno, ale okładka przyszła przed chwilą.
        await database.RunAsync(DbRole.Availability, $"UPDATE availability.instances SET last_run_at = now() - interval '3 hours' WHERE instance_id = '{syncer.InstanceId}'");
        Assert.Equal("importing", await InitializationAsync(api, syncer));
        await database.RunAsync(DbRole.Catalog, $"UPDATE catalog.covers SET created_at = now() - interval '61 minutes' WHERE sha256 = '{Hash(sent)}'");
        Assert.Equal("complete", await InitializationAsync(api, syncer));
    }
}
