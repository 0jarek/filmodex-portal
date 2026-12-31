using System.Data.Common;
using System.Text.Json.Serialization;
using Filmodex.Api.Movies;
using Filmodex.Api.Personal;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Calendar;

/// <summary>Jedna pozycja kalendarza: premiera filmu albo odcinki jednego sezonu z tego samego dnia.</summary>
/// <param name="Kind">cinema, digital, tv, release (rodzaj nieznany) albo air (odcinki).</param>
/// <param name="Country">Null: data światowa, bo dla kraju z ustawień jej nie ma.</param>
/// <param name="Here">Ile z tego jest już na serwerach tej osoby.</param>
/// <param name="Source">tmdb, tvdb albo portal.</param>
public sealed record Premiere(Guid MediaId, string Kind, string? Country, int Season, DateOnly Day, int First, int Last, int Count, int Here, string Source);

/// <summary>
/// Wpis kalendarza: jeden tytuł jednego dnia. Ta sama premiera w kilku krajach albo w kinie i na platformie to jeden wpis.
/// </summary>
/// <param name="Role">premiere, unsure (nie wiadomo, co było pierwsze), later (np. VOD po kinie), again (wznowienie) albo episode (odcinek w trakcie sezonu).</param>
/// <param name="Kinds">cinema, digital, tv, release albo air. Pierwszy jest najważniejszy.</param>
/// <param name="Places">Wybrane kraje, a „world” to najwcześniejsza data na świecie. Puste przy odcinkach i gdy nie wiadomo, czego dotyczy data.</param>
/// <param name="Missing">Wybrane kraje, dla których TMDB nie ma jeszcze żadnej daty.</param>
/// <param name="Services">Platformy, które podało źródło. Klucz jest wspólny dla odmian serwisu.</param>
/// <param name="WorldOnly">Mało ważny dla tej osoby tytuł, który ma tylko datę światową. Kalendarz pokazuje ich kilka na dzień, a resztę po kliknięciu.</param>
public sealed record CalendarEntry(
    Guid MediaId, string Role, string[] Kinds, string[] Places, string[] Missing, int Season, DateOnly Day, int First, int Last, int Count, int Here, string Source, ShownService[] Services, bool Subscribed = false, bool WorldOnly = false)
{
    public const string World = "world";

    /// <summary>Kolejność w dniu: 0 śledzony, 1 z subskrypcji, 2 z datą w wybranym kraju, 3 z serwerów tej osoby, 4 pozostałe.</summary>
    [JsonIgnore]
    public int Rank { get; init; } = Others;
    [JsonIgnore]
    public double Popularity { get; init; }

    public const int Others = 4;
}

/// <summary>Data bez dnia: sam rok albo rok z miesiącem.</summary>
public sealed record Undated(Guid MediaId, string Kind, int? Month, int Year, string Source);

/// <param name="Mine">Czy cokolwiek z tego tytułu jest na serwerach tej osoby.</param>
public sealed record CalendarTitle(Guid MediaId, string Type, string Title, int? Year, string? CoverUrl, string[] Countries, string[] Genres, string[] GenreKeys, bool Mine);

/// <summary>Daty premier z catalog.calendar_dates, a dla śledzących z catalog.premiere_dates. Premiera to dzień, a nie chwila, więc nigdzie nie ma tu godzin ani przeliczania stref.</summary>
public sealed class PremiereDates([FromKeyedServices(DbRole.Search)] NpgsqlDataSource database, Subscriptions subscriptions)
{
    public const int MaxEntries = 2000;

    /// <summary>Wszystko, co kalendarz pokazuje w tym okresie. Zwykłe odcinki tylko w serialach śledzonych i z serwerów tej osoby.</summary>
    /// <remarks>W każdym dniu najpierw to, co dotyczy tej osoby i jej krajów, a potem reszta od najpopularniejszych.</remarks>
    /// <param name="tracked">Śledzone. Gdy dat jest za dużo, zostają najpierw one, potem to, co ta osoba ma na serwerach, i premiery.</param>
    /// <param name="premieresOnly">Bez późniejszych wydań i wznowień.</param>
    public async Task<List<CalendarEntry>> EntriesAsync(Guid viewer, DateOnly from, DateOnly to, Tracked tracked, bool premieresOnly, CancellationToken cancellationToken)
    {
        var owning = subscriptions.OwnAsync(viewer, cancellationToken);
        var rows = await database.QueryAsync(
            $"""
            WITH dates AS MATERIALIZED (
                SELECT d.* FROM catalog.calendar_dates d JOIN catalog.media m USING (media_id)
                WHERE d.day BETWEEN $2 AND $3 AND m.hidden_at IS NULL AND NOT ($5 AND d.role IN ('later', 'again'))
            ), files AS MATERIALIZED (
                SELECT DISTINCT v.media_id, p.part FROM availability.visible_copies($1) v
                JOIN availability.copies c ON c.instance_id = v.instance_id AND c.copy_id = v.copy_id
                CROSS JOIN LATERAL unnest(availability.copy_parts(c.type, c.season_number, c.episode_number, c.episode_number_end, c.air_date, c.copy_id)) p(part)
                WHERE v.media_id = ANY (ARRAY(SELECT media_id FROM dates))
            ), mine AS MATERIALIZED (
                SELECT DISTINCT v.media_id FROM availability.visible_copies($1) v WHERE v.media_id = ANY (ARRAY(SELECT media_id FROM dates))
            ), here AS (
                -- Same równości, bo tylko je baza łączy tablicą mieszającą. Warunek z OR porównywał każdą datę z każdym plikiem.
                SELECT media_id, season, episode, day FROM dates WHERE kind <> 'air' AND media_id IN (SELECT media_id FROM files)
                UNION SELECT d.media_id, d.season, d.episode, d.day FROM dates d JOIN files f ON f.media_id = d.media_id AND f.part = d.season || 'x' || d.episode WHERE d.kind = 'air'
                UNION SELECT d.media_id, d.season, d.episode, d.day FROM dates d JOIN files f ON f.media_id = d.media_id AND f.part = availability.day_part(d.day) WHERE d.kind = 'air'
            ), days AS (
                SELECT d.media_id, d.season, d.day,
                    CASE WHEN bool_or(d.role = 'premiere') THEN 'premiere' WHEN bool_or(d.role = 'unsure') THEN 'unsure' WHEN bool_or(d.role = 'again') THEN 'again' WHEN bool_or(d.role = 'later') THEN 'later' ELSE 'episode' END AS role,
                    array_agg(DISTINCT d.kind) AS kinds, array_agg(DISTINCT coalesce(d.country, '{CalendarEntry.World}')) FILTER (WHERE d.kind NOT IN ('air', 'release')) AS places,
                    min(d.episode) AS first, max(d.episode) AS last, count(DISTINCT d.episode)::int AS size, count(DISTINCT d.episode) FILTER (WHERE h.media_id IS NOT NULL)::int AS here, min(d.source) AS source,
                    array_agg(DISTINCT d.service) FILTER (WHERE d.service IS NOT NULL) AS services, d.media_id = ANY ($4) AS is_tracked, d.media_id IN (SELECT media_id FROM mine) AS is_mine
                FROM dates d LEFT JOIN here h ON h.media_id = d.media_id AND h.season = d.season AND h.episode = d.episode AND h.day = d.day
                GROUP BY d.media_id, d.season, d.day
            ), kept AS MATERIALIZED (
                SELECT * FROM days WHERE role <> 'episode' OR is_tracked OR is_mine
                ORDER BY CASE WHEN is_tracked THEN 0 WHEN is_mine THEN 1 WHEN role IN ('premiere', 'unsure') THEN 2 ELSE 3 END, day, media_id, season LIMIT {MaxEntries}
            ), named AS (
                SELECT k.*, CASE WHEN 'air' = ANY (k.kinds) THEN ARRAY(SELECT n.name FROM catalog.title_networks n WHERE n.media_id = k.media_id ORDER BY n.position LIMIT 2) ELSE k.services END AS platforms FROM kept k
            )
            SELECT media_id, role, kinds, coalesce(places, ARRAY[]::text[]), CASE WHEN places IS NULL THEN ARRAY[]::text[] ELSE ARRAY(SELECT p FROM catalog.premiere_places s CROSS JOIN LATERAL unnest(s.places) p
                    WHERE NOT EXISTS (SELECT FROM catalog.dated_places x WHERE x.media_id = k.media_id AND x.country = p) ORDER BY p) END,
                season, day, first, last, size, here, source, coalesce(platforms, ARRAY[]::text[]), ARRAY(SELECT catalog.service_key(n) FROM unnest(platforms) WITH ORDINALITY u(n, place) ORDER BY place),
                is_mine, EXISTS (SELECT FROM catalog.premiere_places s JOIN catalog.dated_places x ON x.country = ANY (s.places) WHERE x.media_id = k.media_id), coalesce(p.popularity, 0)
            FROM named k LEFT JOIN catalog.title_popularity p USING (media_id) ORDER BY day, media_id, season
            """,
            row => (Entry: new CalendarEntry(row.GetGuid(0), row.GetString(1), [.. row.GetFieldValue<string[]>(2).OrderBy(kind => Array.IndexOf(Kinds, kind))], row.GetFieldValue<string[]>(3), row.GetFieldValue<string[]>(4),
                    row.GetInt32(5), row.GetFieldValue<DateOnly>(6), row.GetInt32(7), row.GetInt32(8), row.GetInt32(9), row.GetInt32(10), row.GetString(11), []),
                Services: row.GetFieldValue<string[]>(13).Zip(row.GetFieldValue<string[]>(12)).DistinctBy(service => service.First).ToArray(),
                IsMine: row.GetBoolean(14), IsLocal: row.GetBoolean(15), Popularity: row.GetDouble(16)), cancellationToken, viewer, from, to, tracked.Titles, premieresOnly);
        var own = await owning;
        var known = (await subscriptions.DescribeAsync(rows.SelectMany(row => row.Services), cancellationToken)).ToDictionary(service => service.Service);
        var there = await subscriptions.OfTitlesAsync(own, [.. rows.Select(row => row.Entry.MediaId).Distinct()], cancellationToken);
        return [.. rows.Select(row =>
        {
            var subscribed = there.ContainsKey(row.Entry.MediaId) || row.Services.Any(service => own.Services.Contains(service.First));
            var rank = tracked.Covers(row.Entry) ? 0 : subscribed ? 1 : row.IsLocal ? 2 : row.IsMine ? 3 : CalendarEntry.Others;
            return row.Entry with
            {
                Services = [.. row.Services.Select(service => known[service.First])], Subscribed = subscribed, Rank = rank, Popularity = row.Popularity,
                WorldOnly = rank == CalendarEntry.Others && row.Entry.Places is [CalendarEntry.World],
            };
        }).OrderBy(entry => entry.Day).ThenBy(entry => entry.Rank).ThenByDescending(entry => entry.Popularity).ThenBy(entry => entry.MediaId).ThenBy(entry => entry.Season)];
    }

    private static readonly string[] Kinds = ["cinema", "digital", "tv", "release", "air"];

    /// <summary>Daty wybranych tytułów, na przykład śledzonych. Każdy rodzaj premiery raz: z kraju VOD, a bez niego ze świata.</summary>
    public Task<List<Premiere>> BetweenAsync(Guid viewer, DateOnly from, DateOnly to, Guid[] titles, CancellationToken cancellationToken) => database.QueryAsync(
        $"""
        WITH dates AS MATERIALIZED (
            SELECT d.* FROM catalog.premiere_dates d JOIN catalog.media m USING (media_id)
            WHERE d.day BETWEEN $2 AND $3 AND m.hidden_at IS NULL AND d.media_id = ANY ($4)
        ), files AS MATERIALIZED (
            SELECT DISTINCT v.media_id, p.part FROM availability.visible_copies($1) v
            JOIN availability.copies c ON c.instance_id = v.instance_id AND c.copy_id = v.copy_id
            CROSS JOIN LATERAL unnest(availability.copy_parts(c.type, c.season_number, c.episode_number, c.episode_number_end, c.air_date, c.copy_id)) p(part)
            WHERE v.media_id = ANY (ARRAY(SELECT media_id FROM dates))
        ), here AS (
            -- Same równości, bo tylko je baza łączy tablicą mieszającą. Warunek z OR porównywał każdą datę z każdym plikiem.
            SELECT media_id, kind, season, episode, day FROM dates WHERE kind <> 'air' AND media_id IN (SELECT media_id FROM files)
            UNION SELECT d.media_id, d.kind, d.season, d.episode, d.day FROM dates d JOIN files f ON f.media_id = d.media_id AND f.part = d.season || 'x' || d.episode WHERE d.kind = 'air'
            UNION SELECT d.media_id, d.kind, d.season, d.episode, d.day FROM dates d JOIN files f ON f.media_id = d.media_id AND f.part = availability.day_part(d.day) WHERE d.kind = 'air'
        )
        SELECT d.media_id, d.kind, d.country, d.season, d.day, min(d.episode), max(d.episode), count(*)::int, count(h.media_id)::int, min(d.source)
        FROM dates d LEFT JOIN here h ON h.media_id = d.media_id AND h.kind = d.kind AND h.season = d.season AND h.episode = d.episode AND h.day = d.day
        GROUP BY d.media_id, d.kind, d.country, d.season, d.day
        ORDER BY d.day, d.media_id, d.kind, d.season LIMIT {MaxEntries}
        """,
        row => new Premiere(row.GetGuid(0), row.GetString(1), row.Nullable<string>(2), row.GetInt32(3), row.GetFieldValue<DateOnly>(4), row.GetInt32(5), row.GetInt32(6), row.GetInt32(7), row.GetInt32(8), row.GetString(9)),
        cancellationToken, viewer, from, to, titles);

    /// <summary>Tytuły, o których wiemy tylko, w którym roku albo miesiącu będą. Bez tych, które mają już dokładną datę.</summary>
    public Task<List<Undated>> UndatedAsync(int year, CancellationToken cancellationToken) => database.QueryAsync(
        """
        SELECT d.media_id, d.kind, d.month, d.year, d.source FROM catalog.premiere_dates d JOIN catalog.media m USING (media_id)
        WHERE d.day IS NULL AND d.year = $1 AND d.year >= extract(year FROM now()) AND m.hidden_at IS NULL
            AND NOT EXISTS (SELECT FROM catalog.premiere_dates o WHERE o.media_id = d.media_id AND o.day IS NOT NULL)
        ORDER BY d.month NULLS LAST, d.media_id LIMIT 200
        """, row => new Undated(row.GetGuid(0), row.GetString(1), row.Nullable<int?>(2), row.GetInt32(3), row.GetString(4)), cancellationToken, year);

    /// <summary>Najbliższe daty tych tytułów, od podanego dnia. Tytuł bez żadnej może mieć sam rok.</summary>
    public async Task<(ILookup<Guid, Premiere> Dated, ILookup<Guid, Undated> Undated)> NextAsync(Guid[] titles, DateOnly today, CancellationToken cancellationToken)
    {
        var rows = await database.QueryAsync(
            """
            SELECT media_id, kind, country, season, day, min(episode), max(episode), count(*)::int, min(source), month, year
            FROM catalog.premiere_dates WHERE media_id = ANY ($1) AND (day >= $2 OR day IS NULL AND year >= extract(year FROM $2))
            GROUP BY media_id, kind, country, season, day, month, year ORDER BY day NULLS LAST, season, kind
            """,
            row => (Day: row.Nullable<DateOnly?>(4), Row: row.GetGuid(0), Kind: row.GetString(1), Country: row.Nullable<string>(2), Season: row.GetInt32(3), First: row.GetInt32(5), Last: row.GetInt32(6), Count: row.GetInt32(7),
                Source: row.GetString(8), Month: row.Nullable<int?>(9), Year: row.GetInt32(10)), cancellationToken, titles, today);
        return (rows.Where(row => row.Day is not null).ToLookup(row => row.Row, row => new Premiere(row.Row, row.Kind, row.Country, row.Season, row.Day!.Value, row.First, row.Last, row.Count, 0, row.Source)),
            rows.Where(row => row.Day is null).ToLookup(row => row.Row, row => new Undated(row.Row, row.Kind, row.Month, row.Year, row.Source)));
    }

    public async Task<Dictionary<Guid, CalendarTitle>> TitlesAsync(Guid viewer, Guid[] titles, string? lang, CancellationToken cancellationToken) => titles.Length == 0 ? [] : (await database.QueryAsync(
        $"""
        WITH mine AS MATERIALIZED (SELECT DISTINCT v.media_id FROM availability.visible_copies($1) v WHERE v.media_id = ANY ($3))
        SELECT m.media_id, m.type, t.title, m.year, {MovieSearch.Cover}, m.country_codes, d.genres, d.genre_keys, m.media_id IN (SELECT media_id FROM mine)
        FROM catalog.media m {MovieSearch.BestTitle("$1", "$2")}
        LEFT JOIN LATERAL (
            SELECT ARRAY(SELECT jsonb_array_elements_text(genres)) AS genres, genre_keys FROM catalog.media_details WHERE media_id = m.media_id
            ORDER BY language = $2 DESC, language = 'en' DESC, language LIMIT 1
        ) d ON true
        WHERE m.media_id = ANY ($3) AND m.hidden_at IS NULL
        """,
        row => new CalendarTitle(row.GetGuid(0), row.GetString(1), row.GetString(2), row.Nullable<int?>(3), row.Nullable<string>(4), row.Nullable<string[]>(5) ?? [], row.Nullable<string[]>(6) ?? [],
            row.Nullable<string[]>(7) ?? [], row.GetBoolean(8)), cancellationToken, viewer, lang ?? "", titles)).ToDictionary(title => title.MediaId);

    /// <summary>Kraje, których premiery pokazujemy, i czy portal pyta TMDB.</summary>
    public async Task<(string[] Countries, bool Enabled)> PlacesAsync(CancellationToken cancellationToken) => (await database.QueryAsync(
        "SELECT p.places, v.enabled FROM catalog.premiere_places p CROSS JOIN catalog.vod_settings v", row => (row.GetFieldValue<string[]>(0), row.GetBoolean(1)), cancellationToken)).Single();

    /// <summary>Daty na stronie tytułu: przy filmie wszystkie, a przy serialu najbliższa.</summary>
    public static async Task<object[]> OfTitleAsync(Guid mediaId, string type, string country, NpgsqlDataSource database, CancellationToken cancellationToken)
    {
        // Najpierw daty z kraju VOD, bo o niego pyta większość osób, a potem świat i pozostałe kraje.
        var rows = await database.QueryAsync(
            """
            SELECT kind, country, season, min(episode), max(episode), count(*)::int, day, month, year, min(source), min(role), min(service) FROM catalog.calendar_dates
            WHERE media_id = $1 AND (kind <> 'air' OR day >= current_date) GROUP BY kind, country, season, day, month, year ORDER BY day NULLS LAST, country = $2 DESC NULLS LAST, season, kind LIMIT 30
            """, Row, cancellationToken, mediaId, country);
        return [.. type == "series" ? rows.Take(1) : rows];
    }

    private static object Row(DbDataReader row) => new
    {
        kind = row.GetString(0), country = row.Nullable<string>(1), season = row.GetInt32(2), first = row.GetInt32(3), last = row.GetInt32(4), count = row.GetInt32(5),
        day = row.Nullable<DateOnly?>(6), month = row.Nullable<int?>(7), year = row.GetInt32(8), source = row.GetString(9),
        role = row.GetString(10), service = row.Nullable<string>(11),
    };
}

/// <summary>Wiersz strony głównej z premierami z najbliższych dni. Wybiera w tej samej kolejności co kalendarz w dniu, a pokazuje według dat.</summary>
/// <param name="first">Od którego dnia licząc od dziś.</param>
/// <param name="last">Do którego dnia włącznie.</param>
public abstract class PremiereRow(PremiereDates dates, Tracking tracking, int first, int last) : IHomeSection
{
    public abstract string Id { get; }

    public async Task<List<HomeItem>> FindAsync(Guid viewer, CancellationToken cancellationToken)
    {
        var today = await tracking.TodayAsync(viewer, cancellationToken);
        var tracked = await tracking.TrackedAsync(viewer, cancellationToken);
        // Tak samo jak domyślny widok kalendarza, czyli bez VOD po kinie i wznowień. Śledzone mają także późniejsze wydania.
        var found = (await dates.EntriesAsync(viewer, today.AddDays(first), today.AddDays(last), tracked, false, cancellationToken)).Where(entry => entry.Role is not ("later" or "again") || tracked.Covers(entry)).ToList();
        // Z tego, co dotyczy tej osoby i jej krajów, wchodzi najbliższe, a z reszty najpopularniejsze.
        return [.. found.OrderBy(entry => entry.Rank).ThenByDescending(entry => entry.Rank == CalendarEntry.Others ? entry.Popularity : 0).ThenBy(entry => entry.Day).DistinctBy(entry => entry.MediaId).Take(HomePage.Size)
            .OrderBy(entry => entry.Day).ThenBy(entry => entry.Rank).ThenByDescending(entry => entry.Popularity).Select(entry => new HomeItem(entry.MediaId, Premiere: entry))];
    }
}

/// <summary>„W tym tygodniu”.</summary>
public sealed class ThisWeek(PremiereDates dates, Tracking tracking) : PremiereRow(dates, tracking, 0, 6)
{
    public override string Id => "thisWeek";
}

/// <summary>„Wkrótce”: od następnego tygodnia przez dwa miesiące.</summary>
public sealed class ComingSoon(PremiereDates dates, Tracking tracking) : PremiereRow(dates, tracking, 7, 60)
{
    public override string Id => "comingSoon";
}
