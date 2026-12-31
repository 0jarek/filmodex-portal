using Filmodex.Data;
using Npgsql;

namespace Filmodex.Worker.Vod;

/// <summary>Miejsce na jedno zapytanie. Trzeba je oddać po odpowiedzi.</summary>
/// <param name="Lease">Termin, po którym miejsce i tak się zwolni.</param>
/// <param name="StartedAt">Start według zegara bazy.</param>
public sealed record TmdbSlot(string Name, DateTime Lease, DateTime StartedAt);

/// <summary>
/// Jeden limit dla całej aplikacji, osobno dla zapytań do TMDB, logotypów, TVDB, MDBList i Wikidaty. Stan jest w bazie, więc obejmuje wszystkie workery i przetrwa restart.
/// Odstęp liczy się od startu do startu. Spóźnione zapytania nie nadrabiają zaległości paczką.
/// </summary>
public sealed class TmdbLimiter([FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog)
{
    public const string Api = "api", Images = "images", Tvdb = "tvdb", Mdblist = "mdblist", Wikidata = "wikidata";
    private const int MaxInFlight = 4;

    /// <summary>
    /// Granica to 10 zapytań na 5 sekund. 20 ms zapasu sprawia, że drobne opóźnienie w sieci nie zmieści jedenastego.
    /// </summary>
    public TimeSpan ApiInterval { get; init; } = TimeSpan.FromMilliseconds(520);
    public TimeSpan ImageInterval { get; init; } = TimeSpan.FromMilliseconds(510);

    /// <summary>Wikidata liczy czas pracy swojego serwera, a portalowi się nie spieszy.</summary>
    public TimeSpan WikidataInterval { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Czeka na swoją kolej. Przerwane czekanie oddaje miejsce, bo inaczej po restarcie blokowałoby je do 30 sekund.</summary>
    public async Task<TmdbSlot> EnterAsync(string name, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Zapisu nie przerywamy, bo nie byłoby wiadomo, czy miejsce zostało zajęte.
            var slots = await catalog.QueryAsync(
                """
                UPDATE catalog.tmdb_limiter SET next_at = greatest(clock_timestamp(), next_at) + $2,
                    in_flight = ARRAY(SELECT x FROM unnest(in_flight) x WHERE x > clock_timestamp()) || greatest(clock_timestamp(), next_at) + $4
                WHERE name = $1 AND (SELECT count(*) FROM unnest(in_flight) x WHERE x > clock_timestamp()) < $3
                RETURNING in_flight[cardinality(in_flight)], next_at - $2, greatest(0, extract(epoch FROM next_at - $2 - clock_timestamp()))::float8
                """,
                row => (Slot: new TmdbSlot(name, row.GetDateTime(0), row.GetDateTime(1)), Wait: row.GetDouble(2)),
                CancellationToken.None, name, name switch { Images => ImageInterval, Wikidata => WikidataInterval, _ => ApiInterval },
                // MDBList podaje, ile zapytań zostało. Przy jednym naraz ta liczba jest zawsze aktualna.
                name is Mdblist or Wikidata ? 1 : MaxInFlight, TimeSpan.FromSeconds(name == Wikidata ? 90 : 30));
            if (slots.Count > 0)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(slots[0].Wait), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    await LeaveAsync(slots[0].Slot, false);
                    throw;
                }

                return slots[0].Slot;
            }

            await Task.Delay(100, cancellationToken);
        }
    }

    public Task LeaveAsync(TmdbSlot slot, bool success) => catalog.ExecuteAsync(
        """
        UPDATE catalog.tmdb_limiter SET in_flight = array_remove(in_flight, $2), last_success_at = CASE WHEN $3 THEN now() ELSE last_success_at END WHERE name = $1
        """, CancellationToken.None, slot.Name, slot.Lease, success);
}
