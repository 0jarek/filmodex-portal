using System.Text.Json;
using Filmodex.Api.Http;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Requests;

/// <param name="Episodes">Wszystkie odcinki, także przyszłe.</param>
/// <param name="Aired">Wyemitowane do dziś. Null, gdy nie wiadomo.</param>
public sealed record AskedSeason(int Number, int Episodes, int? Aired);

/// <param name="Here">Na tym serwerze jest już film albo choć jeden odcinek.</param>
/// <param name="Complete">Sezony, w których są wszystkie wyemitowane odcinki.</param>
public sealed record AskedServer(Guid InstanceId, string Name, bool Here, int[] Complete);

/// <param name="Status">found: znamy tytuł. waiting: worker właśnie pyta TMDB. unverified: jest tylko sprawdzony zapis linku. unknown: TMDB nie zna tego numeru.</param>
/// <param name="Waiting">Coś jeszcze dojdzie: tytuł, plakat albo lista sezonów.</param>
public sealed record AskedTitle(
    Guid AskedId, string Status, bool Waiting, string? Type, string? Title, int? Year, string? PosterUrl, string? Link, Guid? MediaId, AskedSeason[] Seasons, AskedServer[] Servers);

/// <summary>
/// Tytuły, o które ktoś chce poprosić. O nazwę, rok, plakat i sezony pyta TMDB worker, przez tę samą kolejkę i limit co resztę.
/// Gdy tytuł jest już w katalogu, portal nie pyta nikogo.
/// </summary>
public sealed class AskedTitles(
    [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, [FromKeyedServices(DbRole.Search)] NpgsqlDataSource database, RateLimiter limiter)
{
    /// <summary>Tyle nowych tytułów na godzinę może sprawdzić jedna osoba.</summary>
    private const int NewPerHour = 30;

    /// <summary>Tyle nowych tytułów na dobę mogą dodać do katalogu prośby jednej osoby.</summary>
    public const int NewPerDay = 20;

    /// <summary>Czy prośba o ten tytuł doda go do katalogu. Ukryty też już tam jest.</summary>
    public async Task<bool> IsNewAsync(Guid askedId, string? chosenType, CancellationToken cancellationToken) => (await catalog.QueryAsync(
        """
        SELECT catalog.known_title(coalesce(t.type, $2), t.tmdb_id, coalesce(t.imdb_id, a.imdb_id)) IS NULL FROM catalog.asked_titles a
        JOIN catalog.asked_titles t ON t.asked_id = coalesce(a.same_as, a.asked_id) WHERE a.asked_id = $1
        """, row => row.GetBoolean(0), cancellationToken, askedId, chosenType)).FirstOrDefault();

    /// <summary>Tytuł, o który ktoś właśnie poprosił. Niesprawdzony wejdzie po sprawdzeniu, a po awarii w tym miejscu zrobi to sprzątanie.</summary>
    public Task AddToCatalogAsync(Guid askedId, CancellationToken cancellationToken) =>
        catalog.ExecuteAsync("SELECT catalog.add_requested($1)", cancellationToken, askedId);

    /// <summary>Link do tytułu z katalogu. Null, gdy tytułu nie ma albo nie ma ID, po którym dałoby się go znaleźć.</summary>
    public async Task<TitleLink?> OfMediaAsync(Guid mediaId, CancellationToken cancellationToken) => (await database.QueryAsync(
        """
        SELECT e.provider, e.value, e.type FROM catalog.external_ids e JOIN catalog.media m USING (media_id)
        WHERE m.media_id = $1 AND m.hidden_at IS NULL AND (e.provider = 'tmdb' AND e.value ~ '^[1-9][0-9]{0,8}$' OR e.provider = 'imdb' AND e.value ~ '^tt[0-9]{7,10}$')
        ORDER BY e.provider = 'tmdb' DESC LIMIT 1
        """, row => new TitleLink(row.GetString(0), row.GetString(1), row.GetString(2)), cancellationToken, mediaId)).FirstOrDefault();

    /// <summary>Zapamiętuje tytuł i w razie potrzeby zamawia jego dane u workera.</summary>
    public async Task<Guid> OpenAsync(Guid viewer, TitleLink link, CancellationToken cancellationToken)
    {
        var id = await SaveAsync(link, cancellationToken);
        // Najpierw sprawdzamy, czy jest o co pytać, żeby ponowne otwarcie strony nie zużywało limitu.
        const string due = """
            FROM catalog.asked a JOIN catalog.asked_titles t ON t.asked_id = a.poster_id
            WHERE a.asked_id = $1 AND t.wanted_at IS NULL AND t.next_try_at <= now() AND (SELECT enabled AND NOT paused FROM catalog.vod_settings)
                AND (NOT a.checked OR a.type = 'series' AND t.checked_at <= now() - interval '7 days')
                AND (a.media_id IS NULL OR a.type = 'series' AND NOT EXISTS (SELECT FROM catalog.known_episodes e WHERE e.media_id = a.media_id))
            """;
        if ((await catalog.QueryAsync($"SELECT EXISTS (SELECT {due})", row => row.GetBoolean(0), cancellationToken, id)).Single()
            && await limiter.HitAsync($"request-titles:{viewer}", NewPerHour, TimeSpan.FromHours(1), cancellationToken) is null)
            await catalog.ExecuteAsync($"UPDATE catalog.asked_titles SET wanted_at = now(), attempts = 0 WHERE asked_id = (SELECT t.asked_id {due}) AND wanted_at IS NULL", cancellationToken, id);
        return id;
    }

    private async Task<Guid> SaveAsync(TitleLink link, CancellationToken cancellationToken)
    {
        const string known = """
            SELECT e.type, e.value::integer FROM catalog.external_ids i JOIN catalog.external_ids e ON e.media_id = i.media_id AND e.provider = 'tmdb' AND e.value ~ '^[1-9][0-9]{0,8}$'
            JOIN catalog.media m ON m.media_id = i.media_id AND m.hidden_at IS NULL WHERE i.provider = 'imdb' AND i.value = $1
            UNION ALL SELECT type, tmdb_id FROM catalog.asked_titles WHERE imdb_id = $1 AND tmdb_id IS NOT NULL LIMIT 1
            """;
        // Ten sam tytuł z IMDb i z TMDB ma być jednym wpisem.
        if (link.Provider == "imdb" && (await catalog.QueryAsync(known, row => TitleLink.Tmdb(row.GetString(0), row.GetInt32(1)), cancellationToken, link.Id)).FirstOrDefault() is { } same) link = same;
        return (await (link.Provider == "tmdb"
            ? catalog.QueryAsync(
                """
                INSERT INTO catalog.asked_titles AS a (type, tmdb_id) VALUES ($1, $2)
                ON CONFLICT (type, tmdb_id) WHERE tmdb_id IS NOT NULL DO UPDATE SET used_at = now() RETURNING asked_id
                """, row => row.GetGuid(0), cancellationToken, link.Type, int.Parse(link.Id))
            : catalog.QueryAsync(
                """
                INSERT INTO catalog.asked_titles AS a (type, imdb_id) VALUES ($1, $2)
                ON CONFLICT (imdb_id) WHERE tmdb_id IS NULL DO UPDATE SET used_at = now() RETURNING asked_id
                """, row => row.GetGuid(0), cancellationToken, link.Type, link.Id))).Single();
    }

    /// <summary>Tytuł i moje serwery. Nie mówi, że tytuł jest na czyimś serwerze.</summary>
    public async Task<AskedTitle?> FindAsync(Guid viewer, Guid askedId, string? lang, CancellationToken cancellationToken)
    {
        var found = await database.QueryAsync(
            """
            SELECT a.poster_id, a.type, catalog.title_in(catalog.titles_for($3, $2), a.title_pl, a.title_en, a.own_pl, a.own_en, a.original_title), a.year, a.cover, a.poster_at, a.tmdb_id, a.imdb_id, a.media_id,
                a.checked, a.found, a.waiting, a.poster_waiting, a.seasons::text,
                ARRAY(SELECT ARRAY[season_number, count(*)::integer, (count(*) FILTER (WHERE air_date < (now() AT TIME ZONE 'UTC')::date))::integer]
                    FROM catalog.known_episodes e WHERE e.media_id = a.media_id AND season_number > 0 GROUP BY season_number ORDER BY season_number)
            FROM catalog.asked a WHERE a.asked_id = $1
            """,
            row => new
            {
                Id = row.GetGuid(0), Type = row.Nullable<string>(1), Title = row.Nullable<string>(2), Year = row.Nullable<int?>(3), Cover = row.Nullable<string>(4), PosterAt = row.Nullable<DateTime?>(5),
                Tmdb = row.Nullable<int?>(6), Imdb = row.Nullable<string>(7), MediaId = row.Nullable<Guid?>(8), Checked = row.GetBoolean(9), Found = row.GetBoolean(10),
                Waiting = row.GetBoolean(11), PosterWaiting = row.GetBoolean(12), Seasons = row.GetString(13), Listed = row.GetFieldValue<int[,]>(14),
            }, cancellationToken, askedId, lang ?? "", viewer);
        if (found is not [var title]) return null;

        AskedSeason[] seasons = title.Listed.GetLength(0) > 0
            ? [.. Enumerable.Range(0, title.Listed.GetLength(0)).Select(index => new AskedSeason(title.Listed[index, 0], title.Listed[index, 1], title.Listed[index, 2]))]
            : JsonSerializer.Deserialize<AskedSeason[]>(title.Seasons, JsonSerializerOptions.Web) ?? [];
        var servers = await database.QueryAsync(
            """
            SELECT i.instance_id, i.name, h.here, ARRAY(SELECT s.number FROM unnest($3::integer[], $4::integer[]) s(number, aired)
                WHERE h.here AND availability.season_here(i.instance_id, $2, s.number, s.aired) ORDER BY 1)
            FROM availability.user_assignments a JOIN availability.instances i USING (instance_id)
            CROSS JOIN LATERAL (SELECT EXISTS (SELECT FROM availability.copies c JOIN availability.libraries l USING (instance_id, library_id)
                WHERE c.instance_id = i.instance_id AND c.media_id = $2 AND c.removed_at IS NULL AND c.type <> 'series') AS here) h
            WHERE a.user_id = $1 AND i.is_active AND i.access_mode = 'assigned' ORDER BY lower(i.name), i.instance_id
            """, row => new AskedServer(row.GetGuid(0), row.GetString(1), row.GetBoolean(2), row.GetFieldValue<int[]>(3)), cancellationToken,
            viewer, title.MediaId ?? Guid.Empty, seasons.Select(season => season.Number).ToArray(), seasons.Select(season => season.Aired).ToArray());
        var status = title.MediaId is not null || title.Found ? "found" : title.Waiting ? "waiting" : title.Checked ? "unknown" : "unverified";
        return new AskedTitle(title.Id, status, title.Waiting || title.PosterWaiting && title.Cover is null && title.PosterAt is null, title.Type, title.Title, title.Year, Poster(title.Id, title.Cover, title.PosterAt),
            TitleLink.Address(title.Type, title.Tmdb, title.Imdb), title.MediaId, seasons, [.. servers]);
    }

    /// <summary>Tytuły do list próśb.</summary>
    public async Task<Dictionary<Guid, object>> NamesAsync(Guid viewer, Guid[] ids, string? lang, CancellationToken cancellationToken) => ids.Length == 0 ? [] : (await database.QueryAsync(
        """
        SELECT asked_id, catalog.title_in((SELECT catalog.titles_for($3, $2)), title_pl, title_en, own_pl, own_en, original_title), year, poster_id, cover, poster_at, type, tmdb_id, imdb_id, media_id FROM catalog.asked WHERE asked_id = ANY ($1)
        """, row => (Id: row.GetGuid(0), Title: (object)new
        {
            title = row.Nullable<string>(1), year = row.Nullable<int?>(2), posterUrl = Poster(row.GetGuid(3), row.Nullable<string>(4), row.Nullable<DateTime?>(5)),
            link = TitleLink.Address(row.Nullable<string>(6), row.Nullable<int?>(7), row.Nullable<string>(8)), mediaId = row.Nullable<Guid?>(9),
        }), cancellationToken, ids, lang ?? "", viewer)).ToDictionary(item => item.Id, item => item.Title);

    public async Task<byte[]?> PosterAsync(Guid askedId, CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT data FROM catalog.asked_posters WHERE asked_id = $1", row => row.GetFieldValue<byte[]>(0), cancellationToken, askedId)).FirstOrDefault();

    /// <summary>Ten sam tytuł pod innym linkiem.</summary>
    public Task<List<Guid>> AliasesAsync(Guid askedId, CancellationToken cancellationToken) =>
        catalog.QueryAsync("SELECT asked_id FROM catalog.asked_titles WHERE asked_id = $1 OR same_as = $1", row => row.GetGuid(0), cancellationToken, askedId);

    private static string? Poster(Guid id, string? cover, DateTime? posterAt) =>
        cover is not null ? $"/api/covers/{cover}" : posterAt is { } at ? $"/api/requests/posters/{id}?v={new DateTimeOffset(at).ToUnixTimeSeconds()}" : null;
}
