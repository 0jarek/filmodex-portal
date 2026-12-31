using Filmodex.Api.Calendar;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Movies;

/// <param name="All">Wszystkie odcinki są nowe, czyli nowy jest cały serial.</param>
/// <param name="Season">Sezon i numer podajemy tylko przy jednym nowym odcinku.</param>
public sealed record NewEpisodes(int Count, bool All, int? Season, int? Number);

/// <param name="Premiere">Co i kiedy wychodzi w tym tygodniu albo wkrótce.</param>
/// <param name="AddedAt">Null, gdy data nie ma znaczenia, na przykład przy zapowiedzi.</param>
public sealed record HomeItem(Guid MediaId, DateTime? AddedAt = null, NewEpisodes? Episodes = null, CalendarEntry? Premiere = null);

/// <summary>
/// Jedna część strony głównej. Nową, na przykład „Dokończ oglądanie”, wystarczy napisać i dopisać do listy w HomePage.
/// Zwraca same tytuły w kolejności, a kafelki dokłada strona. Pusta część się nie pokazuje.
/// </summary>
public interface IHomeSection
{
    /// <summary>Tę samą nazwę zna strona WWW (web/src/home.tsx).</summary>
    string Id { get; }

    Task<List<HomeItem>> FindAsync(Guid viewer, CancellationToken cancellationToken);
}

/// <summary>Filmy, które niedawno doszły na serwery tej osoby.</summary>
public sealed class NewMovies([FromKeyedServices(DbRole.Search)] NpgsqlDataSource database) : IHomeSection
{
    public string Id => "newMovies";

    public Task<List<HomeItem>> FindAsync(Guid viewer, CancellationToken cancellationToken) => database.QueryAsync(
        $"""
        SELECT a.media_id, a.arrived_at FROM availability.arrivals($1, 'movie') a JOIN catalog.media m USING (media_id)
        WHERE a.arrived_at > '-infinity' AND m.hidden_at IS NULL
        ORDER BY a.arrived_at DESC, a.media_id LIMIT {HomePage.Size}
        """, row => new HomeItem(row.GetGuid(0), row.GetDateTime(1)), cancellationToken, viewer);
}

/// <summary>Nowe seriale i nowe odcinki znanych. Każdy serial raz, z datą najnowszego odcinka.</summary>
public sealed class NewSeries([FromKeyedServices(DbRole.Search)] NpgsqlDataSource database) : IHomeSection
{
    public string Id => "newSeries";

    public Task<List<HomeItem>> FindAsync(Guid viewer, CancellationToken cancellationToken) => database.QueryAsync(
        $"""
        WITH episodes AS MATERIALIZED (
            SELECT media_id, season, episode, arrived_at FROM availability.arrivals($1, 'episode')
        ), latest AS MATERIALIZED (
            SELECT media_id, max(arrived_at) AS newest FROM episodes GROUP BY media_id
        ), chosen AS MATERIALIZED (
            -- Najpierw seriale na stronę, a dopiero potem ich odcinki. W dużej bibliotece odcinków są dziesiątki tysięcy.
            SELECT media_id, newest FROM latest JOIN catalog.media m USING (media_id)
            WHERE newest > '-infinity' AND m.hidden_at IS NULL ORDER BY newest DESC, media_id LIMIT {HomePage.Size}
        )
        -- Odcinki z tygodnia przed najnowszym to jedna dostawa.
        SELECT media_id, newest, count(*) FILTER (WHERE arrived_at > newest - interval '7 days')::int, count(*)::int,
            (array_agg(season ORDER BY arrived_at DESC))[1], (array_agg(episode ORDER BY arrived_at DESC))[1]
        FROM chosen JOIN episodes USING (media_id)
        GROUP BY media_id, newest ORDER BY newest DESC, media_id
        """,
        row =>
        {
            var (fresh, all) = (row.GetInt32(2), row.GetInt32(3));
            return new HomeItem(row.GetGuid(0), row.GetDateTime(1),
                new NewEpisodes(fresh, fresh == all, fresh == 1 ? row.Nullable<int?>(4) : null, fresh == 1 ? row.Nullable<int?>(5) : null));
        }, cancellationToken, viewer);
}

/// <summary>
/// Tytuły z listy „Chcę obejrzeć”, które przez ostatni miesiąc pojawiły się na serwerach tej osoby, już po dodaniu do listy.
/// Tu liczy się chwila, od której można je obejrzeć, więc także nowy serwer i nowe przypisanie, a nie data pliku.
/// </summary>
public sealed class ArrivedFromWatchlist([FromKeyedServices(DbRole.Search)] NpgsqlDataSource database, Watchlist list) : IHomeSection
{
    public string Id => "watchlist";

    public async Task<List<HomeItem>> FindAsync(Guid viewer, CancellationToken cancellationToken)
    {
        var saved = await list.DatesAsync(viewer, cancellationToken);
        return saved.Count == 0 ? [] : await database.QueryAsync(
            $"""
            WITH here AS (SELECT media_id, min(here_since) AS since FROM availability.arrivals($1) GROUP BY media_id)
            SELECT media_id, since FROM here JOIN unnest($2, $3) AS saved (media_id, saved_at) USING (media_id) JOIN catalog.media m USING (media_id)
            WHERE since > saved_at AND since > now() - interval '30 days' AND m.hidden_at IS NULL
            ORDER BY since DESC, media_id LIMIT {HomePage.Size}
            """, row => new HomeItem(row.GetGuid(0), row.GetDateTime(1)), cancellationToken,
            viewer, saved.Select(entry => entry.MediaId).ToArray(), saved.Select(entry => entry.AddedAt).ToArray());
    }
}

/// <summary>Nowe w portalu, ale nie na serwerach tej osoby. Nie mówi, na czyich.</summary>
public sealed class NewElsewhere([FromKeyedServices(DbRole.Search)] NpgsqlDataSource database) : IHomeSection
{
    public string Id => "elsewhere";

    public Task<List<HomeItem>> FindAsync(Guid viewer, CancellationToken cancellationToken) => database.QueryAsync(
        $"""
        SELECT a.media_id, a.arrived_at FROM availability.arrivals_elsewhere($1) a JOIN catalog.media m USING (media_id)
        WHERE a.arrived_at > '-infinity' AND m.hidden_at IS NULL ORDER BY a.arrived_at DESC, a.media_id LIMIT {HomePage.Size}
        """, row => new HomeItem(row.GetGuid(0), row.GetDateTime(1)), cancellationToken, viewer);
}

/// <summary>Zapowiedzi dodane przez moderatorów, których ta osoba jeszcze nie ma. Bez części kolekcji i próśb, bo zajęłyby całą stronę.</summary>
public sealed class Announcements([FromKeyedServices(DbRole.Search)] NpgsqlDataSource database) : IHomeSection
{
    public string Id => "announcements";

    public Task<List<HomeItem>> FindAsync(Guid viewer, CancellationToken cancellationToken) => database.QueryAsync(
        $"""
        SELECT media_id FROM catalog.media WHERE is_announcement AND hidden_at IS NULL AND NOT from_tmdb
            AND media_id NOT IN (SELECT media_id FROM availability.visible_copies($1))
        ORDER BY created_at DESC, media_id LIMIT {HomePage.Size}
        """, row => new HomeItem(row.GetGuid(0)), cancellationToken, viewer);
}
