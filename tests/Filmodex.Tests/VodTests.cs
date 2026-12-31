using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Filmodex.Api.Accounts;
using Filmodex.Data;
using Filmodex.Worker;
using Filmodex.Worker.Import;
using Filmodex.Worker.Mail;
using Filmodex.Worker.Ratings;
using Filmodex.Worker.Tvdb;
using Filmodex.Worker.Vod;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using SkiaSharp;

namespace Filmodex.Tests;

/// <summary>Serwisy VOD na atrapie TMDB. Osobna baza, bo ustawienie dotyczy całego portalu.</summary>
public sealed partial class VodTests : IAsyncLifetime
{
    private const string Key = "0123456789abcdef0123456789abcdef", Token = "naglowek.tresc-tokenu.podpis";
    private const string Offers = """
        {"id":1,"results":{"PL":{"link":"https://www.themoviedb.org/movie/1/watch?locale=PL",
          "buy":[{"provider_name":"Sklep","provider_id":3,"logo_path":"/x.jpg","display_priority":1}],
          "flatrate":[{"provider_name":"Drugi","display_priority":9},{"provider_name":"Pierwszy","display_priority":2},{"provider_name":"Pierwszy","display_priority":3}],
          "free":[{"provider_name":"Darmowy"}],"ads":[],"nowy_rodzaj":[{"provider_name":"Nieznany"}]},
          "DE":{"link":"javascript:alert(1)","rent":[{"provider_name":"Verleih","display_priority":1}]}}}
        """;

    private readonly DatabaseFixture _database = new();
    private readonly ConcurrentQueue<string> _requests = new();
    private readonly List<string> _logs = [];
    private readonly Dictionary<string, (int Status, string Body)> _answers = [];
    private readonly ConcurrentQueue<string> _imageRequests = new();
    private readonly Dictionary<string, (int Status, byte[] Body)> _images = [];
    private WebApplication _tmdb = null!;
    private LogoProcessor _logos = null!;
    private TestApi _api = null!;
    private Browser _admin = null!;
    private Syncer _syncer = null!;
    private VodProcessor _worker = null!;
    private KeyTester _tester = null!;
    private TvdbProcessor _tvdb = null!;
    private DetailProcessor _details = null!;
    private PremiereFinder _finder = null!;
    private PhotoProcessor _photos = null!, _faces = null!, _posters = null!, _missingPosters = null!;
    private IConfiguration _configuration = null!;
    private readonly ConcurrentQueue<long> _arrivals = new();
    private Func<int, TimeSpan>? _delay;
    /// <summary>Co ma się stać, zanim atrapa odpowie na ten adres.</summary>
    private Func<string, Task>? _onRequest;
    private int _open, _peak;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _database.InitializeAsync();
        _tmdb = WebApplication.CreateSlimBuilder().Build();
        _tmdb.Urls.Add("http://127.0.0.1:0");
        _tmdb.Run(async context =>
        {
            if (context.Request.Path.StartsWithSegments("/v4"))
            {
                await TvdbAsync(context);
                return;
            }

            if (context.Request.Path.StartsWithSegments("/mdblist") || context.Request.Path.StartsWithSegments("/imdb"))
            {
                await (context.Request.Path.StartsWithSegments("/imdb") ? ImdbAsync(context) : MdblistAsync(context));
                return;
            }

            if (context.Request.Path.StartsWithSegments("/sparql"))
            {
                await WikidataAsync(context);
                return;
            }

            if (context.Request.Path.StartsWithSegments("/t/p"))
            {
                // Bez klucza i niczego, co mówi o użytkownikach.
                Assert.Equal(["Host", "User-Agent"], context.Request.Headers.Keys.Order());
                _imageRequests.Enqueue($"{context.Request.Path}{context.Request.QueryString}");
                var (code, image) = _images.GetValueOrDefault(context.Request.Path.Value!.Split('/')[^1], (404, []));
                context.Response.StatusCode = code;
                if (code == 302) context.Response.Headers.Location = "/t/p/w154/dobre.png";
                await context.Response.Body.WriteAsync(image);
                return;
            }

            _requests.Enqueue($"{context.Request.Method} {context.Request.Path}{context.Request.QueryString} {context.Request.Headers.Authorization}".Trim());
            Assert.Equal(["Authorization", "Host", "User-Agent"], context.Request.Headers.Keys.Append("Authorization").Distinct().Order());
            _arrivals.Enqueue(Stopwatch.GetTimestamp());
            _peak = Math.Max(_peak, Interlocked.Increment(ref _open));
            if (_delay is not null) await Task.Delay(_delay(_requests.Count));
            if (_onRequest is not null) await _onRequest(context.Request.Path.Value!);
            Interlocked.Decrement(ref _open);
            var (status, body) = context.Request.Path.StartsWithSegments("/3/discover") ? Discover(context.Request) : Answer(context.Request.Path.Value!, context.Request.Query["language"]);
            context.Response.StatusCode = status;
            if (status == 429) context.Response.Headers.RetryAfter = "120"; // sekund
            if (status == 302) context.Response.Headers.Location = "/3/gdzie-indziej";
            await context.Response.WriteAsync(body);
        });
        await _tmdb.StartAsync();

        _api = new TestApi(_database);
        _admin = await _api.AdminAsync();
        _syncer = await Syncer.CreateAsync(_api, _admin);
        _configuration = new ConfigurationBuilder().AddInMemoryCollection(_database.Settings)
            .AddInMemoryCollection([new("Tmdb:BaseUrl", _tmdb.Urls.Single() + "/3/"), new("Tmdb:ImageUrl", _tmdb.Urls.Single() + "/t/p/"), new("Tvdb:BaseUrl", _tmdb.Urls.Single() + "/v4/"),
                new("Wikidata:QueryUrl", _tmdb.Urls.Single() + "/sparql"), new("Mdblist:BaseUrl", _tmdb.Urls.Single() + "/mdblist/"), new("Imdb:FileUrl", _tmdb.Urls.Single() + "/imdb/title.ratings.tsv.gz"), new("Imdb:MinRows", "3"), new("Imdb:MaxBytes", "20000"), new("Imdb:MaxTextBytes", "100000")]).Build();
        var secrets = NpgsqlDataSource.Create(_database.ConnectionString(DbRole.SecretsWorker));
        await new WorkerKey(_configuration).PublishAsync(secrets, default);
        (_worker, _tester, _logos, _tvdb) = NewWorker(TimeSpan.Zero);
    }

    /// <summary>Osobny komplet, jak w drugim kontenerze albo po restarcie. Zerowy odstęp przyspiesza czas.</summary>
    private (VodProcessor Vod, KeyTester Tester, LogoProcessor Logos, TvdbProcessor Tvdb) NewWorker(TimeSpan? interval = null, TimeSpan planEvery = default)
    {
        var (catalog, availability, secrets) = (NpgsqlDataSource.Create(_database.ConnectionString(DbRole.Catalog)),
            NpgsqlDataSource.Create(_database.ConnectionString(DbRole.Availability)), NpgsqlDataSource.Create(_database.ConnectionString(DbRole.SecretsWorker)));
        var logs = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(new Recorder(_logs)));
        var limiter = interval is { } fast ? new TmdbLimiter(catalog) { ApiInterval = fast, ImageInterval = fast, WikidataInterval = fast } : new TmdbLimiter(catalog);
        var sources = new Sources(catalog, availability, secrets, _database.Pictures(), new WorkerKey(_configuration), _configuration, limiter, logs) { PlanEvery = planEvery };
        (_details, _finder) = (sources.Details(), sources.Premieres());
        (_photos, _posters, _missingPosters) = (sources.Photos(PhotoTable.People), sources.Photos(PhotoTable.AskedPosters), sources.Photos(PhotoTable.MissingPosters));
        _faces = sources.Photos(PhotoTable.Faces);
        (_mdblist, _imdb) = (sources.Mdblist(), new ImdbFile(catalog, _configuration, logs.CreateLogger<ImdbFile>()));
        _wikidata = sources.Wikidata();
        return (sources.Tmdb(), sources.KeyTester(), new LogoProcessor(catalog, _database.Pictures(), limiter, _configuration, logs.CreateLogger<LogoProcessor>()), sources.Tvdb());
    }

    /// <summary>Odpowiedź o filmie składa się z podanych części. Test podaje zwykle tylko serwisy.</summary>
    private (int Status, string Body) Answer(string path, string? language = null)
    {
        if (_answers.TryGetValue($"{path}?{language}", out var translated)) return translated;
        if (_answers.TryGetValue(path, out var answer)) return answer;
        if (path.StartsWith("/3/movie/") && _answers.TryGetValue(path + "/watch/providers", out answer))
            return answer is (200, ['{', ..]) ? (200, $$"""{"id":1,"watch/providers":{{answer.Body}}}""") : answer;
        return (404, """{"status_code":34}""");
    }

    public async ValueTask DisposeAsync()
    {
        _api.Dispose();
        await _tmdb.DisposeAsync();
        await _database.DisposeAsync();
    }

    private sealed class Recorder(List<string> lines) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> format)
        {
            lock (lines) lines.Add(format(state, exception) + exception);
        }
        public void Dispose()
        {
        }
    }

    private Task<Reply> SaveKeyAsync(string key = Key) => _admin.SendAsync(HttpMethod.Put, "/api/admin/integrations/tmdb", new { value = key });
    private Task<Reply> SaveAsync(bool enabled = true, string? country = "PL") => _admin.SendAsync(HttpMethod.Put, "/api/admin/vod", new { enabled, country });

    private async Task EnableAsync(string key = Key)
    {
        Assert.Equal(204, (await SaveKeyAsync(key)).Status);
        Assert.Equal(204, (await SaveAsync()).Status);
    }

    private async Task DrainAsync()
    {
        while (await _worker.ProcessNextAsync(Cancel))
        {
        }
    }

    private async Task ImportAsync(params object[] movies)
    {
        await _syncer.FullAsync(movies);
        await ProcessAsync();
    }

    private async Task<Guid> MediaAsync(string copy) => (Guid)(await _database.RunAsync(DbRole.Availability,
        $"SELECT media_id FROM availability.copies WHERE copy_id = '{Syncer.CopyId(copy)}'"))!;

    private async Task<JsonElement> VodAsync(string copy, Browser? browser = null) =>
        (await (browser ?? _admin).GetAsync($"/api/movies/{await MediaAsync(copy)}?lang=pl")).Body.GetProperty("vod");

    private async Task<string> StatusAsync(string copy) => (await VodAsync(copy)).GetProperty("status").GetString()!;
    private static string Text(JsonElement vod) => string.Join("; ", vod.GetProperty("offers").EnumerateArray().Select(offer =>
        offer.GetProperty("kind").GetString() + ": " + string.Join(", ", offer.GetProperty("services").EnumerateArray().Select(service => service.GetProperty("name").GetString()))));

    private async Task<int> CountAsync(string query) => (await _admin.GetAsync($"/api/movies?{query}")).Body.GetProperty("total").GetInt32();
    private Task AgeAsync(string change) => _database.RunAsync(DbRole.Catalog, $"UPDATE catalog.vod_checks SET {change}");

    [Fact]
    public async Task Bez_klucza_i_zgody_nic_nie_wychodzi_a_potem_sa_wszystkie_stany()
    {
        _answers["/3/movie/1/watch/providers"] = (200, Offers);
        _answers["/3/movie/2/watch/providers"] = (200, """{"id":2,"results":{"US":{"buy":[{"provider_name":"Shop"}]}}}""");
        _answers["/3/find/tt0000033"] = (200, """{"movie_results":[{"id":1}],"tv_results":[]}""");
        _answers["/3/find/tt0000044"] = (200, """{"movie_results":[],"tv_results":[{"id":1}]}""");
        await ImportAsync(_syncer.Movie("tmdb", "Z TMDB", "tt0000011", "1"), _syncer.Movie("nigdzie", "Nigdzie", tmdb: "2"), _syncer.Movie("imdb", "Z IMDb", "tt0000033"),
            _syncer.Movie("obcy", "Obcy", "tt0000044"), _syncer.Movie("zly", "Zły numer", tmdb: "5"), _syncer.Movie("tvdb", "Tylko TVDB", tvdb: "6"));

        Assert.Equal("no_tmdb_key", (await SaveAsync()).ErrorCode);
        Assert.Equal(204, (await SaveKeyAsync()).Status);
        await DrainAsync();
        Assert.Equal("disabled", await StatusAsync("tmdb"));
        Assert.Empty(_requests);
        Assert.False((await _admin.GetAsync("/api/movies/filters")).Body.GetProperty("vod").GetBoolean());

        foreach (var country in new[] { "pl", "XX", "", null }) Assert.Equal("invalid_data", (await SaveAsync(country: country)).ErrorCode);
        Assert.Equal(204, (await SaveAsync()).Status);
        Assert.Equal("unchecked", await StatusAsync("tmdb"));
        Assert.Equal(0, await CountAsync("vod=true"));
        Assert.Empty(_requests); // Otwarcie strony nie pyta TMDB.
        await DrainAsync();

        var vod = await VodAsync("tmdb");
        Assert.Equal("flatrate: Pierwszy, Drugi; free: Darmowy; buy: Sklep", Text(vod));
        Assert.Equal(("available", "PL", "https://www.themoviedb.org/movie/1/watch?locale=PL"),
            (vod.GetProperty("status").GetString(), vod.GetProperty("country").GetString(), vod.GetProperty("link").GetString()));
        Assert.Equal("available none unmatched unmatched unmatched",
            string.Join(' ', await StatusAsync("imdb"), await StatusAsync("nigdzie"), await StatusAsync("obcy"), await StatusAsync("zly"), await StatusAsync("tvdb")));
        Assert.Equal(2, await CountAsync("vod=true"));
        Assert.True((await _admin.GetAsync("/api/movies/filters")).Body.GetProperty("vod").GetBoolean());
        var titles = (await StateAsync()).GetProperty("titles");
        Assert.Equal((5, 5, 2, 0, 1, 0), (Int(titles, "total"), Int(titles, "done"), Int(titles, "unknown"), Int(titles, "failed"), Int(titles, "noId"), Int(titles, "waiting")));
        Assert.Single((await _admin.GetAsync("/api/admin/tmdb/no-id")).Body.EnumerateArray());

        // Każdy film raz i tylko ID filmu z kluczem.
        Assert.Equal([
            $"GET /3/find/tt0000033?external_source=imdb_id&api_key={Key}", $"GET /3/find/tt0000044?external_source=imdb_id&api_key={Key}",
            $"GET /3/movie/1?append_to_response=watch/providers,videos,release_dates,translations,credits&include_video_language=pl,en&api_key={Key}", $"GET /3/movie/1?append_to_response=watch/providers,videos,release_dates,translations,credits&include_video_language=pl,en&api_key={Key}",
            $"GET /3/movie/2?append_to_response=watch/providers,videos,release_dates,translations,credits&include_video_language=pl,en&api_key={Key}", $"GET /3/movie/5?append_to_response=watch/providers,videos,release_dates,translations,credits&include_video_language=pl,en&api_key={Key}"], _requests.Order());

        // Osoba bez serwerów widzi serwisy VOD, a na kafelku nie ma serwera.
        await _database.RunAsync(DbRole.Identity, $"""
            INSERT INTO identity.users (user_id, email, email_normalized, password_hash)
            SELECT gen_random_uuid(), 'widz@example.test', 'widz@example.test', password_hash FROM identity.users LIMIT 1
            """);
        var viewer = _api.NewBrowser();
        await viewer.LoginAsync("widz@example.test", TestApi.AdminPassword);
        Assert.Equal("available", (await VodAsync("tmdb", viewer)).GetProperty("status").GetString());
        var tile = (await viewer.GetAsync("/api/movies?lang=pl&q=z%20tmdb")).Body.GetProperty("movies")[0];
        Assert.Equal((JsonValueKind.Null, true), (tile.GetProperty("best").ValueKind, tile.GetProperty("onVod").GetBoolean()));
        Assert.Equal(403, (await viewer.GetAsync("/api/admin/vod")).Status);
        Assert.Equal(403, (await viewer.SendAsync(HttpMethod.Put, "/api/admin/vod", new { enabled = false, country = "PL" })).Status);

        // Usunięcie klucza wyłącza funkcję.
        await _admin.SendAsync(HttpMethod.Delete, "/api/admin/integrations/tmdb", null);
        Assert.Equal(("disabled", 0), (await StatusAsync("tmdb"), await CountAsync("vod=true")));
        Assert.False((await _admin.GetAsync("/api/admin/vod")).Body.GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task Zmiana_kraju_i_id_uniewaznia_wynik_a_stary_jest_odswiezany()
    {
        _answers["/3/movie/1/watch/providers"] = (200, Offers);
        await ImportAsync(_syncer.Movie("a", "Film", tmdb: "1"));
        await EnableAsync(Token);
        await DrainAsync();
        Assert.Equal($"GET /3/movie/1?append_to_response=watch/providers,videos,release_dates,translations,credits&include_video_language=pl,en Bearer {Token}", Assert.Single(_requests)); // Długi token nie trafia do adresu.

        // Świeżego wyniku nie sprawdzamy ponownie, po tygodniu tak.
        await DrainAsync();
        Assert.Single(_requests);
        await AgeAsync("next_check_at = now() - interval '1 second', checked_at = now() - interval '8 days'");
        _answers["/3/movie/1/watch/providers"] = (200, """{"results":{}}""");
        Assert.Equal("available", await StatusAsync("a"));
        await DrainAsync();
        Assert.Equal(("none", 2), (await StatusAsync("a"), _requests.Count));

        _answers["/3/movie/1/watch/providers"] = (200, Offers);
        await SaveAsync(country: "DE");
        Assert.Equal("unchecked", await StatusAsync("a"));
        await DrainAsync();
        var vod = await VodAsync("a");
        Assert.Equal(("rent: Verleih", JsonValueKind.Null), (Text(vod), vod.GetProperty("link").ValueKind)); // Obcy adres odrzucony.

        await _database.RunAsync(DbRole.Catalog, "UPDATE catalog.external_ids SET value = '9' WHERE provider = 'tmdb'");
        Assert.Equal(("unchecked", 0), (await StatusAsync("a"), await CountAsync("vod=true")));
        await DrainAsync();
        Assert.Equal("unmatched", await StatusAsync("a"));

        // Limit z regulaminu TMDB: po 6 miesiącach danych nie widać.
        await LimitAsync();
        await AgeAsync("checked_at = now() - interval '181 days'");
        Assert.Equal("unchecked", await StatusAsync("a"));
    }

    private static byte[] Image(int width = 154, int height = 154, SKEncodedImageFormat format = SKEncodedImageFormat.Png)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Teal);
        using var data = bitmap.Encode(format, 90);
        return data.ToArray();
    }

    private static string Services(params (string Name, string? Logo)[] services) => JsonSerializer.Serialize(new
    {
        results = new { PL = new { flatrate = services.Select(service => new { provider_name = service.Name, logo_path = service.Logo }) } },
    });

    private async Task<Dictionary<string, string?>> LogosAsync(string copy) => (await VodAsync(copy)).GetProperty("offers").EnumerateArray()
        .SelectMany(offer => offer.GetProperty("services").EnumerateArray())
        .ToDictionary(service => service.GetProperty("name").GetString()!, service => service.GetProperty("logoUrl").GetString());

    private async Task DrainLogosAsync()
    {
        while (await _logos.ProcessNextAsync(Cancel) != ImageResult.Nothing)
        {
        }
    }

    [Fact]
    public async Task Logo_jest_pobierane_raz_a_zle_zostaje_nazwa()
    {
        _images["dobre.png"] = (200, Image());
        _images["zdjecie.jpg"] = (200, Image(format: SKEncodedImageFormat.Jpeg));
        _images["tekst.png"] = (200, "<svg xmlns='http://www.w3.org/2000/svg'/>"u8.ToArray());
        _images["ciezkie.png"] = (200, [.. Image(), .. new byte[600 * 1024]]);
        _images["wielkie.png"] = (200, Image(1200, 1200));
        _images["dalej.png"] = (302, []);
        _answers["/3/movie/1/watch/providers"] = (200, Services(("Dobre", "/dobre.png"), ("Zdjęcie", "/zdjecie.jpg"), ("Brak", null),
            ("SVG", "/logo.svg"), ("Folder", "/../3/x.png"), ("Adres", "https://zly.example/x.png"), ("Koniec wiersza", "/x.png\n"), ("Zapytanie", "/x.png?a=1"),
            ("Tekst", "/tekst.png"), ("Ciężkie", "/ciezkie.png"), ("Wielkie", "/wielkie.png"), ("Dalej", "/dalej.png"), ("Nie ma", "/niema.png")));
        _answers["/3/movie/2/watch/providers"] = (200, Services(("Dobre", "/dobre.png")));
        await ImportAsync(_syncer.Movie("a", "Pierwszy", tmdb: "1"), _syncer.Movie("b", "Drugi", tmdb: "2"));
        await EnableAsync();
        await DrainAsync();

        // Wynik o serwisach nie czeka na logotypy.
        Assert.Equal(13, (await LogosAsync("a")).Count);
        Assert.All((await LogosAsync("a")).Values, Assert.Null);
        await DrainLogosAsync();
        await DrainLogosAsync();
        Assert.Equal(["ciezkie.png", "dalej.png", "dobre.png", "niema.png", "tekst.png", "wielkie.png", "zdjecie.jpg"],
            _imageRequests.Select(path => path["/t/p/w154/".Length..]).Order());

        var logos = await LogosAsync("a");
        Assert.Equal(["Dobre", "Zdjęcie"], logos.Where(logo => logo.Value is not null).Select(logo => logo.Key));
        Assert.Equal(logos["Dobre"], (await LogosAsync("b"))["Dobre"]);
        Assert.Equal(1L, await _database.RunAsync(DbRole.Catalog, "SELECT count(*) FROM catalog.vod_logos WHERE path = '/dobre.png'"));

        // Obraz podaje portal, zapisany od nowa i tylko zalogowanym.
        async Task<HttpResponseMessage> OpenAsync(string url, string? cookie, string? tag = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_api.Address, url));
            if (cookie is not null) request.Headers.Add("Cookie", $"{SessionStore.CookieName}={cookie}");
            if (tag is not null) request.Headers.Add("If-None-Match", tag);
            return await _api.Http.SendAsync(request, Cancel);
        }
        var url = logos["Dobre"]!;
        using var reply = await OpenAsync(url, _admin.Cookie);
        Assert.Equal((200, "image/webp"), ((int)reply.StatusCode, reply.Content.Headers.ContentType!.ToString()));
        Assert.Equal("RIFF"u8.ToArray(), (await reply.Content.ReadAsByteArrayAsync(Cancel))[..4]);
        Assert.Equal(304, (int)(await OpenAsync(url, _admin.Cookie, reply.Headers.ETag!.ToString())).StatusCode);
        Assert.Equal(401, (int)(await OpenAsync(url, null)).StatusCode);
        foreach (var bad in new[] { "/api/vod-logos/tekst.png", "/api/vod-logos/nieznane.png", "/api/vod-logos/%C4%85" })
            Assert.Equal(404, (int)(await OpenAsync(bad, _admin.Cookie)).StatusCode);
        await _database.AssertDeniedAsync(DbRole.Search, "SELECT * FROM catalog.vod_logos");
    }

    [Fact]
    public async Task Awaria_logo_zostawia_poprzednie_a_stare_i_nieuzywane_znika()
    {
        Task AgeLogoAsync(string change) => _database.RunAsync(DbRole.Catalog, $"UPDATE catalog.vod_logos SET {change}");
        _images["dobre.png"] = (200, Image());
        _answers["/3/movie/1/watch/providers"] = (200, Services(("Dobre", "/dobre.png")));
        await ImportAsync(_syncer.Movie("a", "Film", tmdb: "1"));
        await EnableAsync();
        await DrainAsync();
        await DrainLogosAsync();
        Assert.NotNull((await LogosAsync("a"))["Dobre"]);

        // Świeżego nie pobieramy ponownie. Po awarii zostaje poprzednie, a następna próba jest później.
        Assert.Equal(ImageResult.Nothing, await _logos.ProcessNextAsync(Cancel));
        foreach (var (status, result) in new[] { (500, ImageResult.Unavailable), (429, ImageResult.Unavailable), (404, ImageResult.Rejected) })
        {
            _images["dobre.png"] = (status, []);
            await AgeLogoAsync("next_fetch_at = now()");
            Assert.Equal(result, await _logos.ProcessNextAsync(Cancel));
            Assert.Equal(ImageResult.Nothing, await _logos.ProcessNextAsync(Cancel));
            Assert.NotNull((await LogosAsync("a"))["Dobre"]);
        }

        // Wyłączona funkcja niczego nie pobiera.
        var before = _imageRequests.Count;
        await SaveAsync(enabled: false);
        await AgeLogoAsync("next_fetch_at = now()");
        Assert.Equal(ImageResult.Nothing, await _logos.ProcessNextAsync(Cancel));
        await SaveAsync();
        Assert.Equal(before, _imageRequests.Count);

        // Z limitem po 6 miesiącach wraca nazwa, a przy starcie portalu znikają też dane.
        await LimitAsync();
        await AgeLogoAsync("fetched_at = now() - interval '181 days'");
        Assert.Null((await LogosAsync("a"))["Dobre"]);
        async Task CleanAsync(string query)
        {
            using var replica = new TestApi(_database);
            for (var attempt = 0; (long)(await _database.RunAsync(DbRole.Catalog, query))! > 0; attempt++)
            {
                Assert.True(attempt < 100, "sprzątanie nie zadziałało");
                await Task.Delay(100, Cancel);
            }
        }
        await CleanAsync("SELECT count(*) FROM catalog.vod_logos WHERE picture IS NOT NULL");
        Assert.Equal(1L, await _database.RunAsync(DbRole.Catalog, "SELECT count(*) FROM catalog.vod_logos"));

        // Film nie ma już tego serwisu, więc logo jest zbędne.
        _answers["/3/movie/1/watch/providers"] = (200, Services(("Inne", null)));
        await AgeAsync("next_check_at = now()");
        await DrainAsync();
        await AgeLogoAsync("used_at = now() - interval '8 days'");
        await CleanAsync("SELECT count(*) FROM catalog.vod_logos");
    }

    /// <summary>Baza ze starszej wersji portalu z podanymi danymi, zaktualizowana do obecnej. Potem zwykłe pierwsze konto i klucz.</summary>
    private async Task UpgradeAsync(int from, string old)
    {
        await _database.RestartAsync(from);
        await _database.RunAsync(DbRole.Migrator, old);
        Assert.True(await _database.MigrateAsync() > 0);
        _api.Dispose();
        _api = new TestApi(_database);
        _admin = await _api.AdminAsync();
        Assert.Equal(204, (await SaveKeyAsync()).Status);
    }

    [Fact]
    public async Task Po_aktualizacji_ze_starszej_wersji_zapisane_filmy_same_dostaja_logotypy()
    {
        _images["dobre.png"] = (200, Image());
        _answers["/3/movie/1/watch/providers"] = (200, Services(("Dobre", "/dobre.png")));
        // Baza sprzed migracji 0014, z zapisaną ofertą i terminem dopiero za tydzień.
        await UpgradeAsync(13, """
            INSERT INTO catalog.media (media_id, type) VALUES ('11111111-1111-4111-8111-111111111111', 'movie');
            INSERT INTO catalog.external_ids (type, provider, value, media_id) SELECT 'movie', 'tmdb', '1', media_id FROM catalog.media;
            UPDATE catalog.vod_settings SET enabled = true;
            INSERT INTO catalog.vod_checks (media_id, lookup, country, next_check_at, checked_at, found) SELECT media_id, 'tmdb:1', country, now() + interval '7 days', now(), true FROM catalog.media, catalog.vod_settings;
            INSERT INTO catalog.vod_offers (media_id, kind, name, position) SELECT media_id, 'flatrate', 'Dobre', 1 FROM catalog.media;
            """);
        async Task<string?> LogoAsync() => (string?)await SqlAsync("SELECT coalesce((SELECT 'pobrane' FROM catalog.vod_ready_logos l WHERE l.path = o.logo), 'brak') FROM catalog.vod_offers o");
        Assert.Equal(("available", "brak"), (await SqlAsync("SELECT status FROM catalog.vod"), await LogoAsync()));
        Assert.Equal("dobre Dobre 1", await SqlAsync("SELECT service || ' ' || name || ' ' || titles FROM catalog.services"));
        Assert.False(await _worker.ProcessNextAsync(Cancel)); // Zapas na zatrzymanie poprzedniego workera.
        // Późniejsze migracje rozkładają sprawdzanie na najwyżej dobę.
        await AgeAsync("next_check_at = next_check_at - interval '1 day 2 minutes'");
        await DrainAsync();
        await DrainLogosAsync();
        Assert.Equal("pobrane", await LogoAsync());
    }
}
