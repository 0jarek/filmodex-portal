using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Integrations;
using Filmodex.Api.Plugin;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Stats;

/// <summary>
/// Statystyki portalu dla administratorów: same liczby. Administrator serwera dostaje je policzone wyłącznie z własnych serwerów.
/// Czego nie da się tak policzyć (tytuły dodane przez portal, kwarantanna, czas kolejki), tego nie dostaje, bo zdradzałoby zawartość cudzych.
/// Nic tu nie mówi, kto co ogląda, ocenia, śledzi ani czego szuka.
/// </summary>
public sealed class PortalStats(
    [FromKeyedServices(DbRole.Search)] NpgsqlDataSource search, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog,
    [FromKeyedServices(DbRole.Availability)] NpgsqlDataSource availability, [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource identity,
    [FromKeyedServices(DbRole.UserData)] NpgsqlDataSource userData, [FromKeyedServices(DbRole.SecretsApi)] NpgsqlDataSource secrets,
    InstanceStore instances, SourceControls sources)
{
    private const int Weeks = 12, Months = 12, Days = 30;

    /// <summary>Działające serwery z zakresu osoby. $1 to jej serwery, a null oznacza wszystkie.</summary>
    private const string Servers = "SELECT instance_id FROM availability.instances WHERE is_active AND ($1::uuid[] IS NULL OR instance_id = ANY ($1))";

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin/statistics").RequireAuthorization(SessionAuthentication.ManageInstances);
        group.MapGet("", async Task<IResult> (ClaimsPrincipal user, PortalStats stats, CancellationToken cancellationToken, string? zone = null) =>
            Zone(zone) is { } valid ? Results.Ok(await stats.ReadAsync(user.IsMainAdmin() ? null : user.OwnInstances(), valid, cancellationToken)) : WrongZone);
        group.MapGet("/people", async Task<IResult> (PortalStats stats, CancellationToken cancellationToken, string? zone = null) =>
            Zone(zone) is { } valid ? Results.Ok(await stats.PeopleAsync(valid, cancellationToken)) : WrongZone).RequireAuthorization(SessionAuthentication.MainAdmin);
        group.MapGet("/portal", async (PortalStats stats, CancellationToken cancellationToken) => await stats.PortalAsync(cancellationToken)).RequireAuthorization(SessionAuthentication.MainAdmin);
    }

    private static ApiError WrongZone => new(422, "invalid_data", "Nieznana strefa czasowa.", "zone");

    /// <summary>Nazwa IANA, np. Europe/Warsaw. PostgreSQL zna te same nazwy.</summary>
    private static string? Zone(string? zone) =>
        zone is null ? "UTC" : zone.Length <= 64 && TimeZoneInfo.TryFindSystemTimeZoneById(zone, out var found) && found.HasIanaId ? zone : null;

    /// <param name="own">Serwery administratora serwera. Null: główny administrator, czyli wszystko.</param>
    private async Task<object> ReadAsync(Guid[]? own, string zone, CancellationToken cancellationToken)
    {
        // Rola katalogu nie widzi serwerów, więc dostaje gotową listę tytułów. Null: cały katalog.
        var titles = own is null ? null : (await search.QueryAsync(
            $"SELECT DISTINCT c.media_id FROM availability.copies c JOIN catalog.media m USING (media_id) WHERE c.instance_id IN ({Servers}) AND c.removed_at IS NULL AND m.hidden_at IS NULL",
            row => row.GetGuid(0), cancellationToken, new object?[] { own })).ToArray();
        var servers = ServersAsync(own, cancellationToken);
        var numbers = CatalogAsync(own, cancellationToken);
        var added = own is null ? AddedAsync(cancellationToken) : null;
        var data = DataAsync(titles, cancellationToken);
        var ages = AgesAsync(titles, cancellationToken);
        var growth = GrowthAsync(own, zone, cancellationToken);
        var (tmdb, tvdb) = (sources.Tmdb.QueueAsync(titles, cancellationToken), sources.Tvdb.QueueAsync(titles, cancellationToken));
        await Task.WhenAll(servers, numbers, added ?? Task.CompletedTask, data, ages, growth, tmdb, tvdb);
        return new
        {
            everything = own is null,
            catalog = await numbers, added = added is null ? null : await added, servers = await servers, data = await data,
            ages = await ages, queues = new { tmdb = await tmdb, tvdb = await tvdb }, growth = await growth,
        };
    }

    private async Task<object> CatalogAsync(Guid[]? own, CancellationToken cancellationToken)
    {
        // Odcinek z kilku serwerów liczy się raz, a plik z dwoma odcinkami dwa razy.
        var episodes = search.QueryAsync(
            $"""
            SELECT count(*)::int FROM (SELECT DISTINCT c.media_id, part FROM availability.copies c JOIN catalog.media m USING (media_id)
                CROSS JOIN LATERAL unnest(availability.copy_parts(c.type, c.season_number, c.episode_number, c.episode_number_end, c.air_date, c.copy_id)) part
                WHERE c.instance_id IN ({Servers}) AND c.removed_at IS NULL AND c.type = 'episode' AND m.hidden_at IS NULL) e
            """, row => row.GetInt32(0), cancellationToken, new object?[] { own });
        var here = search.QueryAsync(
            $"""
            SELECT m.type, count(*)::int, count(*) FILTER (WHERE h.servers > 1)::int FROM catalog.media m
            JOIN (SELECT media_id, count(DISTINCT instance_id) AS servers FROM availability.copies WHERE instance_id IN ({Servers}) AND removed_at IS NULL AND media_id IS NOT NULL GROUP BY 1) h USING (media_id)
            WHERE m.hidden_at IS NULL GROUP BY 1
            """, row => (Type: row.GetString(0), Titles: row.GetInt32(1), Repeated: row.GetInt32(2)), cancellationToken, new object?[] { own });
        var pending = availability.QueryAsync(
            $"""
            SELECT count(DISTINCT (instance_id, match_key))::int FROM availability.copies
            WHERE instance_id IN ({Servers}) AND removed_at IS NULL AND type <> 'episode' AND pending_reason <> 'ignored'
            """, row => row.GetInt32(0), cancellationToken, new object?[] { own });
        await Task.WhenAll(episodes, here, pending);
        var counts = await here;
        return new
        {
            movies = counts.Where(row => row.Type == "movie").Sum(row => row.Titles), series = counts.Where(row => row.Type == "series").Sum(row => row.Titles),
            episodes = (await episodes).Single(), repeated = counts.Sum(row => row.Repeated), moderation = (await pending).Single(),
        };
    }

    /// <summary>Tytuły, których nie ma na serwerach. Powód jest też wskazówką, co mają inni, więc widzi to tylko główny administrator.</summary>
    private async Task<object> AddedAsync(CancellationToken cancellationToken)
    {
        var rows = await search.QueryAsync(
            $"""
            SELECT m.type, coalesce(m.added_by, 'other'), count(*) FILTER (WHERE m.hidden_at IS NULL)::int, count(*) FILTER (WHERE m.incomplete AND m.away)::int
            FROM catalog.media m WHERE (m.hidden_at IS NULL OR m.incomplete AND m.away) AND m.type IN ('movie', 'series')
                AND NOT EXISTS (SELECT FROM availability.copies c WHERE c.media_id = m.media_id AND c.removed_at IS NULL AND c.instance_id IN ({Servers})) GROUP BY 1, 2
            """, row => (Type: row.GetString(0), Reason: row.GetString(1), Titles: row.GetInt32(2), Hidden: row.GetInt32(3)), cancellationToken, new object?[] { null });
        return new
        {
            quarantine = rows.Sum(row => row.Hidden),
            // other: dodane ręcznie albo usunięte ze wszystkich serwerów.
            reasons = new[] { "request", "collection", "premiere", "work", "other" }.Select(reason => new
            {
                reason, movies = rows.Where(row => row.Reason == reason && row.Type == "movie").Sum(row => row.Titles), series = rows.Where(row => row.Reason == reason && row.Type == "series").Sum(row => row.Titles),
            }).Where(row => row.movies + row.series > 0),
        };
    }

    private async Task<object> ServersAsync(Guid[]? own, CancellationToken cancellationToken)
    {
        var counts = search.QueryAsync(
            """
            WITH here AS MATERIALIZED (
                SELECT c.instance_id, c.media_id, c.type, c.size_bytes, c.quality, c.audio_languages && ARRAY['pol', 'pl'] AS polish, cardinality(c.audio_languages) > 0 AS known FROM availability.copies c
                WHERE c.removed_at IS NULL AND c.media_id IS NOT NULL AND ($1::uuid[] IS NULL OR c.instance_id = ANY ($1))),
            several AS (SELECT media_id FROM here JOIN availability.instances i USING (instance_id) WHERE i.is_active GROUP BY 1 HAVING count(DISTINCT instance_id) > 1)
            SELECT instance_id, count(DISTINCT media_id) FILTER (WHERE type = 'movie')::int, count(DISTINCT media_id) FILTER (WHERE type <> 'movie')::int, count(*) FILTER (WHERE type = 'episode')::int,
                count(*) FILTER (WHERE type <> 'series')::int, coalesce(sum(size_bytes), 0)::bigint, count(*) FILTER (WHERE type <> 'series' AND size_bytes IS NULL)::int,
                count(DISTINCT media_id) FILTER (WHERE media_id IN (SELECT media_id FROM several))::int,
                count(*) FILTER (WHERE quality = '4K')::int, count(*) FILTER (WHERE quality = '1440p')::int, count(*) FILTER (WHERE quality = '1080p')::int, count(*) FILTER (WHERE quality = '720p')::int,
                count(*) FILTER (WHERE quality = 'SD')::int, count(*) FILTER (WHERE type <> 'series' AND polish)::int, count(*) FILTER (WHERE type <> 'series' AND known IS NOT TRUE)::int
            FROM here GROUP BY 1
            """, row => new
            {
                Id = row.GetGuid(0), Movies = row.GetInt32(1), Series = row.GetInt32(2), Episodes = row.GetInt32(3), Files = row.GetInt32(4), Bytes = row.GetInt64(5), NoSize = row.GetInt32(6), Repeated = row.GetInt32(7),
                Quality = new[] { ("4K", row.GetInt32(8)), ("1440p", row.GetInt32(9)), ("1080p", row.GetInt32(10)), ("720p", row.GetInt32(11)), ("SD", row.GetInt32(12)) }, Polish = row.GetInt32(13), NoAudio = row.GetInt32(14),
            }, cancellationToken, new object?[] { own });
        var rows = (await instances.ListAsync(cancellationToken)).Where(row => row.Status != "revoked" && (own is null || own.Contains(row.InstanceId))).ToList();
        var byServer = (await counts).ToDictionary(row => row.Id);
        return rows.OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase).Select(row =>
        {
            var count = byServer.GetValueOrDefault(row.InstanceId);
            return new
            {
                row.InstanceId, row.Name, row.Status, row.IsSilent, row.LastSyncAt, row.LastSeenAt, row.PluginVersion, row.JellyfinVersion,
                movies = count?.Movies ?? 0, series = count?.Series ?? 0, episodes = count?.Episodes ?? 0, files = count?.Files ?? 0, bytes = count?.Bytes ?? 0, filesWithoutSize = count?.NoSize ?? 0,
                repeated = count?.Repeated ?? 0, quality = (count?.Quality ?? []).Where(item => item.Item2 > 0).Select(item => new { name = item.Item1, files = item.Item2 }),
                polishAudio = count?.Polish ?? 0, unknownAudio = count?.NoAudio ?? 0,
            };
        });
    }

    /// <summary>Ile tytułów ma daną informację, razem i osobno z każdego źródła. Tytuł z kilku źródeł jest w każdym z nich, a razem raz.</summary>
    private async Task<object> DataAsync(Guid[]? titles, CancellationToken cancellationToken)
    {
        const string Titles = "WITH titles AS MATERIALIZED (SELECT * FROM catalog.media WHERE hidden_at IS NULL AND type IN ('movie', 'series') AND ($1::uuid[] IS NULL OR media_id = ANY ($1)))";
        var total = catalog.QueryAsync($"{Titles} SELECT count(*)::int, count(*) FILTER (WHERE type = 'series')::int FROM titles", row => (All: row.GetInt32(0), Series: row.GetInt32(1)), cancellationToken, new object?[] { titles });
        var counts = catalog.QueryAsync(
            $"""
            {Titles}
            SELECT field, source, count(DISTINCT media_id)::int FROM (
                SELECT 'overview' AS field, CASE WHEN 'overview' = ANY (d.manual_fields) THEN 'manual' WHEN t.from_tmdb THEN 'tmdb' ELSE 'jellyfin' END AS source, t.media_id
                    FROM titles t JOIN catalog.media_details d USING (media_id) WHERE d.overview IS NOT NULL
                UNION ALL SELECT 'poster', CASE WHEN 'cover' = ANY (t.manual_fields) THEN 'manual' WHEN t.from_tmdb THEN 'tmdb' ELSE 'jellyfin' END, t.media_id
                    FROM titles t JOIN catalog.covers c ON c.sha256 = t.cover_sha256 WHERE c.picture IS NOT NULL
                UNION ALL SELECT 'cast', 'jellyfin', t.media_id FROM titles t JOIN catalog.media_details d USING (media_id) WHERE jsonb_typeof(d.people) = 'array' AND d.people <> '[]'
                UNION ALL SELECT 'cast', 'tmdb', t.media_id FROM titles t JOIN catalog.title_people p USING (media_id) JOIN catalog.tmdb_titles k USING (media_id) WHERE p.people <> '[]'
                UNION ALL SELECT 'vod', 'tmdb', t.media_id FROM titles t JOIN catalog.vod v USING (media_id) WHERE v.status = 'available'
                UNION ALL SELECT 'episodes', 'tmdb', t.media_id FROM titles t JOIN catalog.vod v USING (media_id) WHERE t.type = 'series' AND v.enabled AND v.found AND v.season_count > 0
                UNION ALL SELECT 'episodes', 'tvdb', t.media_id FROM titles t WHERE t.type = 'series' AND EXISTS (SELECT FROM catalog.known_episodes e WHERE e.media_id = t.media_id)
            ) f GROUP BY GROUPING SETS ((field, source), (field))
            """, row => (Field: row.GetString(0), Source: row.Nullable<string>(1), Count: row.GetInt32(2)), cancellationToken, new object?[] { titles });
        // Oceny osób z portalu to nie są dane pobrane z zewnątrz, więc ich tu nie ma.
        var ratings = search.QueryAsync(
            """
            WITH titles AS MATERIALIZED (SELECT media_id, community_rating FROM catalog.media WHERE hidden_at IS NULL AND type IN ('movie', 'series') AND ($1::uuid[] IS NULL OR media_id = ANY ($1)))
            SELECT 'ratings', source, count(DISTINCT media_id)::int FROM (
                SELECT r.source, r.media_id FROM catalog.ratings_of(NULL) r JOIN titles USING (media_id) WHERE r.source <> 'community'
                UNION ALL SELECT 'jellyfin', media_id FROM titles WHERE community_rating IS NOT NULL) r
            GROUP BY GROUPING SETS ((source), ())
            """, row => (Field: row.GetString(0), Source: row.Nullable<string>(1), Count: row.GetInt32(2)), cancellationToken, new object?[] { titles });
        await Task.WhenAll(total, counts, ratings);
        var rows = (await counts).Concat(await ratings).ToLookup(row => row.Field);
        var (all, series) = (await total).Single();
        return new
        {
            titles = all, series,
            fields = new[] { "overview", "poster", "ratings", "cast", "vod", "episodes" }.Select(field => new
            {
                field, total = field == "episodes" ? series : all, have = rows[field].Where(row => row.Source is null).Sum(row => row.Count),
                sources = rows[field].Where(row => row.Source is not null).OrderByDescending(row => row.Count).ThenBy(row => row.Source, StringComparer.Ordinal).Select(row => new { source = row.Source, titles = row.Count }),
            }),
        };
    }

    /// <summary>Wiek danych według tych samych progów, z których korzysta odświeżanie (catalog.data_ages).</summary>
    private Task<List<object>> AgesAsync(Guid[]? titles, CancellationToken cancellationToken) => catalog.QueryAsync<object>(
        """
        SELECT v.service, count(*) FILTER (WHERE a.is_new)::int, count(*) FILTER (WHERE NOT a.is_new AND NOT a.on_open)::int, count(*) FILTER (WHERE NOT a.is_new AND a.on_open)::int,
            count(*) FILTER (WHERE a.media_id IS NULL AND v.lookup IS NOT NULL)::int, count(*) FILTER (WHERE v.lookup IS NULL)::int
        FROM (SELECT 'tmdb' AS service, media_id, lookup FROM catalog.vod UNION ALL SELECT 'tvdb', media_id, lookup FROM catalog.tvdb) v
        JOIN catalog.media m ON m.media_id = v.media_id AND m.hidden_at IS NULL AND ($1::uuid[] IS NULL OR m.media_id = ANY ($1))
        LEFT JOIN catalog.data_ages a ON a.media_id = v.media_id AND a.service = v.service GROUP BY 1 ORDER BY 1
        """, row => new { service = row.GetString(0), fresh = row.GetInt32(1), current = row.GetInt32(2), old = row.GetInt32(3), none = row.GetInt32(4), noId = row.GetInt32(5) }, cancellationToken, new object?[] { titles });

    /// <summary>
    /// Kiedy tytuły doszły: pierwszy plik na którymkolwiek serwerze z zakresu, także już usuniętym. Zastany plik ma datę dodania z Jellyfina.
    /// </summary>
    private async Task<object> GrowthAsync(Guid[]? own, string zone, CancellationToken cancellationToken)
    {
        var rows = await search.QueryAsync(
            $"""
            WITH moments AS (
                SELECT m.type, min(coalesce(c.arrived_at, '-infinity')) AS at, false AS by_portal FROM availability.copies c JOIN catalog.media m USING (media_id)
                WHERE c.instance_id IN ({Servers}) AND c.type <> 'series' AND m.hidden_at IS NULL GROUP BY m.media_id
                UNION ALL SELECT type, created_at, true FROM catalog.media WHERE $1::uuid[] IS NULL AND from_tmdb AND hidden_at IS NULL),
            here AS (SELECT type, by_portal, at AT TIME ZONE $2 AS at FROM moments WHERE isfinite(at)),
            now AS (SELECT now() AT TIME ZONE $2 AS now)
            SELECT unit, start::date, count(at) FILTER (WHERE type = 'movie' AND NOT by_portal)::int, count(at) FILTER (WHERE type = 'series' AND NOT by_portal)::int, count(at) FILTER (WHERE by_portal)::int
            FROM now CROSS JOIN (VALUES ('week', $3::int), ('month', $4::int)) u (unit, length)
            CROSS JOIN LATERAL generate_series(date_trunc(unit, now) - (length - 1) * ('1 ' || unit)::interval, date_trunc(unit, now), ('1 ' || unit)::interval) start
            LEFT JOIN here ON at >= start AND at < start + ('1 ' || unit)::interval
            GROUP BY 1, 2 ORDER BY 1, 2
            """, row => (Unit: row.GetString(0), Row: new { start = row.GetFieldValue<DateOnly>(1), movies = row.GetInt32(2), series = row.GetInt32(3), portal = row.GetInt32(4) }),
            cancellationToken, own, zone, Weeks, Months);
        return new { weeks = rows.Where(row => row.Unit == "week").Select(row => row.Row), months = rows.Where(row => row.Unit == "month").Select(row => row.Row) };
    }

    /// <summary>Konta i logowania. Logowania są w dzienniku zdarzeń, który trzyma je rok.</summary>
    private async Task<object> PeopleAsync(string zone, CancellationToken cancellationToken)
    {
        var people = identity.QueryAsync(
            """
            SELECT u.user_id, u.display_name, u.blocked_at IS NOT NULL, u.is_test_account, u.created_at, u.last_seen_at, s.created_at, s.method
            FROM identity.users u LEFT JOIN LATERAL (SELECT a.created_at, a.details->>'method' AS method FROM identity.audit a
                WHERE a.actor_id = u.user_id AND a.action = 'signed_in' ORDER BY a.created_at DESC LIMIT 1) s ON true
            ORDER BY u.last_seen_at DESC NULLS LAST, lower(u.display_name), u.user_id
            """, row => new
            {
                userId = row.GetGuid(0), displayName = row.GetString(1), blocked = row.GetBoolean(2), isTestAccount = row.GetBoolean(3), createdAt = row.GetDateTime(4),
                lastSeenAt = row.Nullable<DateTime?>(5), signedInAt = row.Nullable<DateTime?>(6), method = row.Nullable<string>(7),
            }, cancellationToken);
        var days = identity.QueryAsync(
            """
            SELECT day::date, count(a.position)::int, count(DISTINCT a.actor_id)::int FROM generate_series(date_trunc('day', now() AT TIME ZONE $1) - ($2 - 1) * interval '1 day', date_trunc('day', now() AT TIME ZONE $1), '1 day') day
            LEFT JOIN identity.audit a ON a.action = 'signed_in' AND a.created_at > now() - ($2 + 1) * interval '1 day' AND date_trunc('day', a.created_at AT TIME ZONE $1) = day
            GROUP BY 1 ORDER BY 1
            """, row => new { day = row.GetFieldValue<DateOnly>(0), count = row.GetInt32(1), people = row.GetInt32(2) }, cancellationToken, zone, Days);
        var methods = identity.QueryAsync(
            """
            SELECT coalesce(details->>'method', ''), count(*)::int FROM identity.audit WHERE action = 'signed_in' AND created_at > now() - $1 * interval '1 day' GROUP BY 1 ORDER BY 2 DESC, 1
            """, row => new { method = row.GetString(0), count = row.GetInt32(1) }, cancellationToken, Days);
        // Wyniki newslettera portal przenosi z kolejki do osobnej tabeli.
        var mails = secrets.QueryAsync(
            "SELECT count(*) FILTER (WHERE status = 'sent')::int, count(*) FILTER (WHERE status = 'failed')::int, count(*) FILTER (WHERE status = 'queued')::int FROM integration.mail_queue WHERE kind <> 'newsletter' AND created_at > now() - $1 * interval '1 day'",
            row => (Sent: row.GetInt32(0), Failed: row.GetInt32(1), Waiting: row.GetInt32(2)), cancellationToken, Days);
        var letters = userData.QueryAsync(
            """
            SELECT count(*) FILTER (WHERE state = 'sent')::int, count(*) FILTER (WHERE state = 'failed')::int, count(*) FILTER (WHERE state IN ('waiting', 'queued'))::int
            FROM user_data.newsletter_mails WHERE NOT is_test AND coalesce(queued_at, created_at) > now() - $1 * interval '1 day'
            """, row => (Sent: row.GetInt32(0), Failed: row.GetInt32(1), Waiting: row.GetInt32(2)), cancellationToken, Days);
        await Task.WhenAll(people, days, methods, mails, letters);
        var all = await people;
        int Active(int within) => all.Count(person => person.lastSeenAt > DateTime.UtcNow.AddDays(-within));
        var (mail, letter) = ((await mails).Single(), (await letters).Single());
        return new
        {
            accounts = all.Count, active7 = Active(7), active30 = Active(30), never = all.Count(person => person.lastSeenAt is null), blocked = all.Count(person => person.blocked), days = await days, methods = await methods, people = all,
            mails = new { sent = mail.Sent + letter.Sent, failed = mail.Failed + letter.Failed, waiting = mail.Waiting + letter.Waiting },
        };
    }

    private async Task<object> PortalAsync(CancellationToken cancellationToken)
    {
        const string Size = "SELECT pg_database_size(current_database())";
        var (main, other) = (catalog.QueryAsync(Size, row => row.GetInt64(0), cancellationToken), secrets.QueryAsync(Size, row => row.GetInt64(0), cancellationToken));
        var pictures = (await catalog.QueryAsync("SELECT count(*)::int, coalesce(sum(bytes), 0)::bigint FROM catalog.pictures WHERE stored_at IS NOT NULL", row => new { count = row.GetInt32(0), bytes = row.GetInt64(1) }, cancellationToken)).Single();
        var backup = (await identity.QueryAsync("SELECT created_at, bytes FROM backup.runs WHERE status = 'done' ORDER BY created_at DESC LIMIT 1", row => new { createdAt = row.GetDateTime(0), bytes = row.Nullable<long?>(1) }, cancellationToken)).FirstOrDefault();
        return new { backup, databaseBytes = (await main).Single() + (await other).Single(), pictures };
    }
}
