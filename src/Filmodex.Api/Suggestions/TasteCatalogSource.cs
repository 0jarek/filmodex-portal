using System.Text.Json;
using Filmodex.Api.Ratings;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Suggestions;

/// <summary>
/// Trzyma w pamięci cechy tytułów, wspólne dla wszystkich. Pierwszy raz liczy je po starcie, a potem w tle, gdy ktoś korzysta z podpowiedzi,
/// więc żadna strona na to nie czeka. Danych osób tu nie ma.
/// </summary>
public sealed class TasteCatalogSource([FromKeyedServices(DbRole.Search)] NpgsqlDataSource database, IConfiguration configuration, TimeProvider time, ILogger<TasteCatalogSource> logger) : BackgroundService
{
    private const int LeadRoles = 3, AllRoles = 10;

    /// <summary>Tak długo cechy są aktualne. Zero w testach: zawsze świeże.</summary>
    private readonly TimeSpan _lifetime = TimeSpan.FromSeconds(configuration.GetValue("Suggestions:CatalogSeconds", 300));
    private readonly SemaphoreSlim _one = new(1);
    private volatile Loaded? _loaded;

    private sealed record Loaded(TasteCatalog Catalog, DateTimeOffset At);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_lifetime > TimeSpan.Zero) await RefreshAsync(stoppingToken);
    }

    public async Task<TasteCatalog> GetAsync(CancellationToken cancellationToken)
    {
        if (_lifetime == TimeSpan.Zero) return await LoadAsync(cancellationToken);
        // Pusty katalog z chwili instalacji czytamy od nowa, żeby po pierwszym imporcie nie czekać na odświeżenie.
        if (_loaded is not { Catalog.Titles.Length: > 0 } loaded)
        {
            await _one.WaitAsync(cancellationToken);
            try
            {
                if (_loaded is not { Catalog.Titles.Length: > 0 }) _loaded = new Loaded(await LoadAsync(cancellationToken), time.GetUtcNow());
                return _loaded.Catalog;
            }
            finally
            {
                _one.Release();
            }
        }

        // Kto trafi na nieaktualne cechy, dostaje je od razu, a nowe będą przy następnym wejściu. Tytuły usunięte w tym czasie odsiewa strona.
        if (time.GetUtcNow() - loaded.At > _lifetime) _ = RefreshAsync(CancellationToken.None);
        return loaded.Catalog;
    }

    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        if (!await _one.WaitAsync(TimeSpan.Zero, CancellationToken.None)) return;
        try
        {
            _loaded = new Loaded(await LoadAsync(cancellationToken), time.GetUtcNow());
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogError(exception, "Nie udało się odświeżyć cech tytułów do podpowiedzi");
        }
        finally
        {
            _one.Release();
        }
    }

    private async Task<TasteCatalog> LoadAsync(CancellationToken cancellationToken)
    {
        // Po kolei, żeby jedno odświeżenie nie zajęło wszystkich połączeń wyszukiwarki.
        var media = await database.QueryAsync(
            """
            SELECT m.media_id, m.type = 'series', m.year, m.country_codes, m.is_announcement OR coalesce(m.added_by = 'premiere', false), o.language,
                (SELECT array_agg(key ORDER BY place) FROM (SELECT key, min(place) AS place FROM catalog.media_details d CROSS JOIN LATERAL unnest(d.genre_keys) WITH ORDINALITY g(key, place)
                    WHERE d.media_id = m.media_id GROUP BY key) keys)
            FROM catalog.media m LEFT JOIN catalog.original_languages o USING (media_id) WHERE m.hidden_at IS NULL
            """,
            row => new TasteTitle(row.GetGuid(0), row.GetBoolean(1), row.Nullable<int?>(2), row.Nullable<string[]>(6), row.Nullable<string[]>(3), row.Nullable<string>(5), Upcoming: row.GetBoolean(4)), cancellationToken);
        var credits = (await database.QueryAsync(
            """
            SELECT media_id, person_id, name, CASE role WHEN 'crew' THEN 'creator' ELSE role END FROM (
                SELECT c.*, row_number() OVER (PARTITION BY media_id, role ORDER BY position, person_id) AS place FROM catalog.credits c
                WHERE role <> 'crew' OR character ~ '(^| / )Creator( / |$)') c
            WHERE place <= $1 ORDER BY media_id, role, place
            """, row => (Id: row.GetGuid(0), Person: new TastePerson(row.GetInt32(1), row.GetString(2)), Role: row.GetString(3)), cancellationToken, AllRoles)).ToLookup(row => row.Id);
        // Bez danych z TMDB zostają nazwiska z serwera. Numer dostają tylko wtedy, gdy portal zna dokładnie jedną taką osobę.
        var names = credits.SelectMany(rows => rows).Select(row => row.Person).Distinct().GroupBy(person => person.Name).ToDictionary(same => same.Key, same => same.Take(2).Count() == 1 ? same.First().Id : null);
        var plain = (await database.QueryAsync("SELECT media_id, people::text FROM catalog.media_details WHERE jsonb_typeof(people) = 'array' ORDER BY media_id, language",
            row => (Id: row.GetGuid(0), People: row.GetString(1)), cancellationToken)).Where(row => !credits.Contains(row.Id)).DistinctBy(row => row.Id).ToDictionary(row => row.Id, row => Read(row.People, names));
        var collections = (await database.QueryAsync(
            """
            SELECT collection_id, media_id FROM catalog.collection_titles WHERE NOT announced
            ORDER BY collection_id, coalesce(released, make_date(year, 1, 1)) NULLS LAST, position, tmdb_id
            """, row => (Id: row.GetInt32(0), MediaId: row.Nullable<Guid?>(1)), cancellationToken)).GroupBy(row => row.Id).ToDictionary(parts => parts.Key, parts => parts.Select(part => part.MediaId).ToArray());
        var partOf = collections.SelectMany(parts => parts.Value.OfType<Guid>(), (parts, id) => (id, parts.Key)).DistinctBy(part => part.id).ToDictionary();
        var stories = (await database.QueryAsync("SELECT t.media_id, t.work_id FROM catalog.work_titles t JOIN catalog.known_works w USING (work_id) WHERE t.media_id IS NOT NULL",
            row => (Id: row.GetGuid(0), Work: row.GetInt32(1)), cancellationToken)).GroupBy(row => row.Id).ToDictionary(works => works.Key, works => works.Select(work => work.Work).ToArray());
        // Ocen z portalu tu nie ma: przy kilku osobach zdradzałyby, co oceniła druga.
        var ratings = await database.QueryAsync("SELECT media_id, source, value, votes FROM catalog.ratings_of($1)",
            row => (row.GetGuid(0), row.GetString(1), row.GetDecimal(2), row.Nullable<int?>(3)), cancellationToken, [RatingSource.Names.Where(name => name != "community").ToArray()]);
        var quality = Quality(ratings, media.Where(title => title.IsSeries).Select(title => title.Id).ToHashSet());

        return new TasteCatalog([.. media.Select(title =>
        {
            var people = credits.Contains(title.Id) ? credits[title.Id].Select(row => (row.Person, row.Role)).ToList() : plain.GetValueOrDefault(title.Id) ?? [];
            TastePerson[] In(string role) => [.. people.Where(entry => entry.Role == role).Select(entry => entry.Person)];
            var actors = In("actor");
            return title with
            {
                Directors = In("director"), Creators = In("creator"), Lead = [.. actors.Take(LeadRoles)], Cast = [.. actors.Skip(LeadRoles)],
                Collection = partOf.TryGetValue(title.Id, out var collection) ? collection : null, Quality = quality.TryGetValue(title.Id, out var better) ? better : null, Stories = stories.GetValueOrDefault(title.Id),
            };
        })], collections);
    }

    private static List<(TastePerson Person, string Role)> Read(string json, Dictionary<string, int?> numbers)
    {
        using var document = JsonDocument.Parse(json);
        return [.. document.RootElement.EnumerateArray().Select(person => (Name: person.GetProperty("name").GetString()!, Role: person.GetProperty("role").GetString()!)).Distinct()
            .GroupBy(person => person.Role).SelectMany(same => same.Take(AllRoles)).Select(person => (new TastePerson(numbers.GetValueOrDefault(person.Name), person.Name), person.Role))];
    }

    /// <summary>
    /// O ile tytuł jest lepszy od średniej, w skali 0-10. Wzór i wagi te same co w rankingu (MovieSearch.Scores): mała liczba głosów przyciąga ocenę do średniej źródła.
    /// </summary>
    public static Dictionary<Guid, double> Quality(IReadOnlyCollection<(Guid Id, string Source, decimal Value, int? Votes)> ratings, IReadOnlySet<Guid> series)
    {
        var means = ratings.GroupBy(rating => (rating.Source, IsSeries: series.Contains(rating.Id))).ToDictionary(same => same.Key, same => same.Average(rating => (double)rating.Value));
        return ratings.GroupBy(rating => rating.Id).ToDictionary(same => same.Key, same => same.Average(rating =>
        {
            var weight = (double)RatingSource.Of(rating.Source).Weight;
            var votes = rating.Votes ?? weight;
            return votes * ((double)rating.Value - means[(rating.Source, series.Contains(rating.Id))]) / (votes + weight);
        }));
    }
}
