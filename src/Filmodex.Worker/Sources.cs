using Filmodex.Data;
using Filmodex.Pictures;
using Filmodex.Worker.Adaptations;
using Filmodex.Worker.Mail;
using Filmodex.Worker.Ratings;
using Filmodex.Worker.Tvdb;
using Filmodex.Worker.Vod;
using Npgsql;

namespace Filmodex.Worker;

/// <summary>Składa pobieranie danych z TMDB i TVDB. Każda usługa ma własny klucz, stan, kolejkę i pętlę, a limiter pilnuje tempa każdej osobno.</summary>
public sealed class Sources(
    [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, [FromKeyedServices(DbRole.Availability)] NpgsqlDataSource availability,
    [FromKeyedServices(DbRole.SecretsWorker)] NpgsqlDataSource secrets, PictureLibrary pictures, WorkerKey workerKey, IConfiguration configuration, TmdbLimiter limiter, ILoggerFactory logs) : IDisposable
{
    private readonly TmdbClient _tmdb = new(configuration);
    private readonly TvdbClient _tvdb = new(configuration);
    private readonly MdblistClient _mdblist = new(configuration);
    private readonly WikidataClient _wikidata = new(configuration);
    private readonly SourceKey _tmdbKey = new(secrets, workerKey, "tmdb_api_key"), _tvdbKey = new(secrets, workerKey, "tvdb_api_key"), _tvdbPin = new(secrets, workerKey, "tvdb_pin"), _mdblistKey = new(secrets, workerKey, "mdblist_api_key");
    private readonly SourceState _tmdbState = new(catalog, SourceTables.Tmdb), _tvdbState = new(catalog, SourceTables.Tvdb), _mdblistState = new(catalog, SourceTables.Mdblist), _wikidataState = new(catalog, SourceTables.Wikidata);

    /// <summary>Co ile szukać nowych tytułów.</summary>
    public TimeSpan PlanEvery { get; init; } = TimeSpan.FromSeconds(5);

    public VodProcessor Tmdb() => new(catalog, _tmdbKey, _tmdb, limiter, _tmdbState, new ScanPlanner(catalog, availability, SourceTables.Tmdb), logs.CreateLogger<VodProcessor>()) { PlanEvery = PlanEvery };

    public DetailProcessor Details() => new(catalog, _tmdbKey, _tmdb, limiter, _tmdbState, logs.CreateLogger<DetailProcessor>());

    public PremiereFinder Premieres() => new(catalog, _tmdbKey, _tmdb, limiter, _tmdbState, logs.CreateLogger<PremiereFinder>()) { PlanEvery = PlanEvery == default ? default : TimeSpan.FromMinutes(1) };

    public PhotoProcessor Photos(PhotoTable table) => new(table, catalog, pictures, limiter, configuration, logs.CreateLogger<PhotoProcessor>());

    public TvdbProcessor Tvdb() => new(catalog, _tvdbKey, _tvdbPin, _tvdb, limiter, _tvdbState, new ScanPlanner(catalog, availability, SourceTables.Tvdb), logs.CreateLogger<TvdbProcessor>()) { PlanEvery = PlanEvery };

    public MdblistProcessor Mdblist() => new(catalog, _mdblistKey, _mdblist, limiter, _mdblistState, logs.CreateLogger<MdblistProcessor>()) { PlanEvery = PlanEvery };

    public WikidataProcessor Wikidata() => new(catalog, _wikidata, limiter, _wikidataState, logs.CreateLogger<WikidataProcessor>()) { PlanEvery = PlanEvery == default ? default : TimeSpan.FromMinutes(1) };

    public KeyTester KeyTester() => new(secrets, limiter,
    [
        new KeyProbe("tmdb", TmdbLimiter.Api, _tmdbKey, _tmdbState, _tmdb.TestAsync),
        // Wpisany klucz sprawdzamy razem z zapisanym PIN-em.
        new KeyProbe("tvdb", TmdbLimiter.Tvdb, _tvdbKey, _tvdbState, async (key, turn, cancellationToken) =>
            await _tvdb.TestAsync(key, await _tvdbPin.StoredAsync(cancellationToken) is { } pin ? _tvdbPin.Open(pin) : null, turn, cancellationToken)),
        new KeyProbe("mdblist", TmdbLimiter.Mdblist, _mdblistKey, _mdblistState, (key, turn, cancellationToken) => _mdblist.TestAsync(key, null, turn, cancellationToken)),
    ]);

    public void Dispose()
    {
        _tmdb.Dispose();
        _tvdb.Dispose();
        _mdblist.Dispose();
        _wikidata.Dispose();
    }
}
