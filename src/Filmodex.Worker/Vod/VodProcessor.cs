using System.Text.Json;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Worker.Vod;

/// <summary>Serwisy VOD, oceny, kraje, obsada i zwiastuny z TMDB.</summary>
public sealed class VodProcessor(
    NpgsqlDataSource catalog, SourceKey keys, TmdbClient tmdb, TmdbLimiter limiter, SourceState state, ScanPlanner planner, ILogger<VodProcessor> logger)
    : TitleProcessor(catalog, SourceTables.Tmdb, "catalog.vod_checks", keys, limiter, state, planner, logger)
{
    private readonly NpgsqlDataSource _catalog = catalog;
    private readonly SourceKey _keys = keys;

    protected override string Limit => TmdbLimiter.Api;

    private const string Next = "ORDER BY c.next_check_at LIMIT 1 FOR UPDATE OF c SKIP LOCKED";
    private const string Due = """
        SELECT c.media_id FROM catalog.vod_checks c JOIN catalog.vod v ON v.media_id = c.media_id AND v.lookup = c.lookup AND v.country = c.country
        JOIN catalog.media m ON m.media_id = c.media_id AND (m.hidden_at IS NULL OR m.away)
        WHERE c.next_check_at <= now() AND NOT EXISTS (SELECT FROM catalog.tmdb_queue q WHERE q.media_id = c.media_id)
        """;

    /// <summary>Tytuł, którego termin minął: najpierw te, których ktoś używa, na końcu niczyje. Próba przesuwa termin od razu: o 10 i 30 minut, a potem coraz dalej, najwyżej o dobę.</summary>
    protected override async Task<Work?> RefreshAsync(CancellationToken cancellationToken) => (await _catalog.QueryAsync(
        $"""
        UPDATE catalog.vod_checks SET attempts = attempts + 1, next_check_at = now() + least(interval '1 day', interval '10 minutes' * power(3, least(attempts, 10)))
        WHERE media_id = coalesce(({Due} AND catalog.is_used(c.media_id) {Next}), ({Due} {Next}))
        RETURNING media_id, old.next_check_at, lookup, country
        """, row => new Work(row.GetGuid(0), null, row.GetDateTime(1), row.GetString(2), row.GetString(3)), cancellationToken)).FirstOrDefault();

    protected override async Task FetchAsync(Work work, byte[]? key, SourceTurn turn, CancellationToken cancellationToken)
    {
        // Tytuł z kolejki nie zna jeszcze kraju oferty.
        if (work.DueAt is null)
            work = work with { Country = (await _catalog.QueryAsync("SELECT country FROM catalog.vod_settings", row => row.GetString(0), cancellationToken)).Single() };
        var texts = (await _catalog.QueryAsync("SELECT from_tmdb FROM catalog.media WHERE media_id = $1", row => row.GetBoolean(0), cancellationToken, work.MediaId)).FirstOrDefault();
        await SaveAsync(work, await tmdb.FindAsync(work.Lookup, work.Country, _keys.Open(key), turn, cancellationToken, texts), cancellationToken);
    }

    protected override Task GiveUpAsync(Work work, int attempts, CancellationToken cancellationToken) => _catalog.ExecuteAsync(
        """
        WITH gone AS (DELETE FROM catalog.tmdb_queue WHERE media_id = $1)
        INSERT INTO catalog.vod_checks AS c (media_id, lookup, country, attempts, next_check_at, error)
        SELECT $1, $2, country, $3, now() + interval '1 day', 'unavailable' FROM catalog.vod_settings
        ON CONFLICT (media_id) DO UPDATE SET lookup = excluded.lookup, country = excluded.country, attempts = excluded.attempts, next_check_at = excluded.next_check_at, error = excluded.error,
            checked_at = CASE WHEN c.lookup = excluded.lookup AND c.country = excluded.country THEN c.checked_at END
        """, cancellationToken, work.MediaId, work.Lookup, attempts);

    /// <summary>
    /// Zapisuje odpowiedź o tytule, który w tej samej transakcji dodało wyszukiwanie premier. Dzięki temu nie pytamy o niego drugi raz,
    /// a tytuł nigdy nie jest w katalogu bez swojej daty. Transakcja musi już mieć blokadę katalogu.
    /// </summary>
    /// <param name="country">Kraj, o który pytaliśmy, a nie ten z ustawień z chwili zapisu.</param>
    /// <returns>False, gdy odpowiedź przestała być aktualna.</returns>
    public static async Task<bool> SaveNewAsync(NpgsqlTransaction transaction, Guid mediaId, string country, VodResult result, CancellationToken cancellationToken)
    {
        var lookup = (await transaction.QueryAsync("SELECT lookup FROM catalog.vod WHERE media_id = $1 AND lookup IS NOT NULL", row => row.GetString(0), cancellationToken, mediaId)).FirstOrDefault();
        return lookup is not null && await WriteAsync(transaction, new Work(mediaId, null, null, lookup, country), result, cancellationToken);
    }

    private async Task SaveAsync(Work work, VodResult result, CancellationToken cancellationToken)
    {
        await using var connection = await _catalog.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Zapis treści, nowych tytułów i łączenie wpisów zmieniają katalog, a to robi jedna transakcja naraz. Blokada jest pierwsza, tak jak w imporcie.
        if (result.Texts is not null || await RenamedAsync(transaction, work.MediaId, result, cancellationToken) || await TwinAsync(transaction, work.MediaId, result, cancellationToken) is not null) await transaction.ExecuteAsync(CatalogRules.Lock, cancellationToken);
        await WriteAsync(transaction, work, result, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task<bool> WriteAsync(NpgsqlTransaction transaction, Work work, VodResult result, CancellationToken cancellationToken)
    {
        // Odpowiedź na pytanie, które przestało być aktualne, odrzucamy. Tytuł zostaje w kolejce. Tak samo, gdy w tym czasie ktoś wyłączył TMDB.
        var current = await transaction.QueryAsync("SELECT true FROM catalog.vod WHERE media_id = $1 AND lookup = $2 AND country = $3 AND enabled",
            row => true, cancellationToken, work.MediaId, work.Lookup, work.Country);
        if (current.Count == 0)
        {
            await transaction.ExecuteAsync("UPDATE catalog.tmdb_queue SET claimed_until = NULL WHERE media_id = $1", cancellationToken, work.MediaId);
            return false;
        }

        var shown = await PremiereMoves.ShownAsync(transaction, work.MediaId, "tmdb", cancellationToken);
        // Od kiedy znamy każdą ofertę. Null: to pierwsza odpowiedź dla tego tytułu i kraju, więc żadna nie jest nowością.
        var known = (await transaction.QueryAsync(
            """
            SELECT (SELECT coalesce(jsonb_agg(jsonb_build_object('kind', o.kind, 'service', o.service, 'since', o.since)), '[]') FROM catalog.vod_offers o WHERE o.media_id = c.media_id)::text
            FROM catalog.vod_checks c WHERE c.media_id = $1 AND c.lookup = $2 AND c.country = $3 AND c.checked_at IS NOT NULL
            """, row => row.GetString(0), cancellationToken, work.MediaId, work.Lookup, work.Country)).FirstOrDefault();
        await transaction.ExecuteAsync(
            """
            INSERT INTO catalog.vod_checks (media_id, lookup, country, attempts, next_check_at, checked_at, found, link, error, vote_average, vote_count, tmdb_id, collection_id, collection_name, season_count, episode_count, tvdb_id, season_list, runtime_minutes, original_language, premieres_at, complete)
            SELECT $1, $2, $3, 0, now(), now(), $4, $5, NULL, $6, $7, $8, $9, $10, $11, $12, $13, $14::jsonb, $15, $16, now(), true
            ON CONFLICT (media_id) DO UPDATE SET lookup = excluded.lookup, country = excluded.country, attempts = 0, next_check_at = excluded.next_check_at, checked_at = now(),
                found = excluded.found, link = excluded.link, error = NULL, vote_average = excluded.vote_average, vote_count = excluded.vote_count,
                tmdb_id = excluded.tmdb_id, collection_id = excluded.collection_id, collection_name = excluded.collection_name, season_count = excluded.season_count, episode_count = excluded.episode_count, tvdb_id = excluded.tvdb_id, season_list = excluded.season_list, runtime_minutes = excluded.runtime_minutes, original_language = excluded.original_language, premieres_at = now(), complete = true
            """, cancellationToken, work.MediaId, work.Lookup, work.Country, result.Found, result.Link, result.Rating, result.Votes, result.TmdbId,
            result.CollectionId, result.Collection, result.Seasons, result.Episodes, result.TvdbId,
            result.SeasonList is { } list ? JsonSerializer.Serialize(list, JsonSerializerOptions.Web) : null, result.Runtime, result.Language);
        await transaction.ExecuteAsync("DELETE FROM catalog.premieres WHERE media_id = $1", cancellationToken, work.MediaId);
        await transaction.ExecuteAsync(
            """
            INSERT INTO catalog.premieres (media_id, kind, season, episode, day, month, year)
            SELECT $1, 'air', season, episode, day, month, year FROM jsonb_to_recordset($2::jsonb) p(season integer, episode integer, day date, month integer, year integer)
            """, cancellationToken, work.MediaId, JsonSerializer.Serialize(result.Premieres ?? [], JsonSerializerOptions.Web));
        await transaction.ExecuteAsync(
            """
            INSERT INTO catalog.releases (media_id, data) VALUES ($1, $2::jsonb) ON CONFLICT (media_id) DO UPDATE SET data = excluded.data WHERE releases.data <> excluded.data
            """, cancellationToken, work.MediaId, ReleasesText(result));
        await transaction.ExecuteAsync("SELECT catalog.place_premieres($1)", cancellationToken, work.MediaId);
        await transaction.ExecuteAsync("DELETE FROM catalog.title_networks WHERE media_id = $1", cancellationToken, work.MediaId);
        await transaction.ExecuteAsync("INSERT INTO catalog.title_networks (media_id, name, position) SELECT $1, * FROM unnest($2::text[]) WITH ORDINALITY", cancellationToken, work.MediaId, (result.Networks ?? []).ToArray());
        // Odstęp do następnego sprawdzenia zależy od dat, a te są dopiero teraz. Zwykły tytuł wraca, gdy dane będą stare, w losowym dniu, żeby duży skan
        // nie wrócił jako fala. Śledzony i znaleziona premiera wracają częściej: pierwszy termin jest losowy, a następne są o tej samej porze.
        await transaction.ExecuteAsync(
            """
            UPDATE catalog.vod_checks c SET next_check_at = CASE WHEN w.every >= make_interval(days => a.old_days) THEN now() + w.every + random() * w.every / 3
                WHEN $2::timestamptz IS NULL THEN now() + interval '1 day' + random() * w.every
                ELSE $2 + w.every * greatest(1, ceil(extract(epoch FROM now() - $2) / extract(epoch FROM w.every))) END
            FROM (SELECT catalog.check_every($1) AS every) w, catalog.data_age a WHERE c.media_id = $1
            """, cancellationToken, work.MediaId, work.DueAt);
        await PremiereMoves.NoteAsync(transaction, work.MediaId, shown, cancellationToken);
        await transaction.ExecuteAsync("DELETE FROM catalog.tmdb_queue WHERE media_id = $1", cancellationToken, work.MediaId);
        await transaction.ExecuteAsync("DELETE FROM catalog.vod_offers WHERE media_id = $1", cancellationToken, work.MediaId);
        var logos = result.Offers.Select(offer => offer.Logo).ToArray();
        // Stała kolejność, żeby dwa workery nie zablokowały się nawzajem.
        await transaction.ExecuteAsync(
            """
            INSERT INTO catalog.vod_logos (path) SELECT DISTINCT logo FROM unnest($1::text[]) logo WHERE logo IS NOT NULL ORDER BY logo
            ON CONFLICT (path) DO UPDATE SET used_at = now()
            """, cancellationToken, [logos]);
        await transaction.ExecuteAsync(
            """
            INSERT INTO catalog.vod_offers (media_id, kind, name, logo, position, since)
            SELECT $1, o.kind, o.name, o.logo, o.position, CASE WHEN $5::jsonb IS NULL THEN '-infinity' ELSE coalesce((
                SELECT min(k.since) FROM jsonb_to_recordset($5::jsonb) k(kind text, service text, since timestamptz) WHERE k.kind = o.kind AND k.service = catalog.service_key(o.name)), now()) END
            FROM unnest($2::text[], $3::text[], $4::text[]) WITH ORDINALITY o(kind, name, logo, position)
            """, cancellationToken, work.MediaId, result.Offers.Select(offer => offer.Kind).ToArray(), result.Offers.Select(offer => offer.Name).ToArray(), logos, known);
        if (result.CollectionId is { } collection)
        {
            // Część dodana dla kolekcji nie otwiera następnych.
            await transaction.ExecuteAsync("INSERT INTO catalog.film_collections (collection_id) SELECT $1 WHERE EXISTS (SELECT FROM catalog.collection_anchors WHERE collection_id = $1) ON CONFLICT DO NOTHING", cancellationToken, collection);
        }

        await transaction.ExecuteAsync("DELETE FROM catalog.trailers WHERE media_id = $1", cancellationToken, work.MediaId);
        var trailers = result.Trailers ?? [];
        await transaction.ExecuteAsync(
            "INSERT INTO catalog.trailers (media_id, language, official, service, key) SELECT $1, * FROM unnest($2::text[], $3::boolean[], $4::text[], $5::text[])", cancellationToken,
            work.MediaId, trailers.Select(video => video.Language).ToArray(), trailers.Select(video => video.Official).ToArray(), trailers.Select(video => video.Service).ToArray(), trailers.Select(video => video.Key).ToArray());
        await SaveCreditsAsync(transaction, work.MediaId, result.Credits ?? [], cancellationToken);
        // Na końcu, żeby nie czekać na nic z zajętym wierszem, którego może potrzebować import.
        await transaction.ExecuteAsync(
            """
            UPDATE catalog.media SET tmdb_country_codes = n.codes FROM (SELECT catalog.country_codes(to_jsonb($2::text[])) AS codes) n
            WHERE media_id = $1 AND tmdb_country_codes IS DISTINCT FROM n.codes
            """, cancellationToken, work.MediaId, (result.Countries ?? []).ToArray());
        if (result.Texts is { } texts)
        {
            await transaction.ExecuteAsync("SELECT catalog.fill_title($1, $2::jsonb)", cancellationToken, work.MediaId, JsonSerializer.Serialize(texts, JsonSerializerOptions.Web));
            await transaction.ExecuteAsync(
                """
                INSERT INTO catalog.external_ids (type, provider, value, media_id)
                SELECT type, 'imdb', $2, media_id FROM catalog.media WHERE media_id = $1 AND from_tmdb AND $2::text IS NOT NULL AND NOT 'imdb' = ANY (manual_fields) ON CONFLICT DO NOTHING
                """, cancellationToken, work.MediaId, texts.ImdbId);
        }

        if (await RenamedAsync(transaction, work.MediaId, result, cancellationToken))
            await transaction.ExecuteAsync("SELECT catalog.save_names($1, $2::jsonb)", cancellationToken, work.MediaId, NamesText(result));
        if (await TwinAsync(transaction, work.MediaId, result, cancellationToken) is { } twin)
            await transaction.ExecuteAsync("SELECT catalog.absorb($1, $2)", cancellationToken, twin.Spare, twin.Kept);
        return true;
    }

    private static string NamesText(VodResult result) => JsonSerializer.Serialize(result.Names ?? new TitleNames(null, null, null, null), JsonSerializerOptions.Web);

    /// <summary>Czy TMDB podało inne wersje tytułu niż zapisane. Zwykle nie, a wtedy zapis nie czeka na import.</summary>
    private static async Task<bool> RenamedAsync(NpgsqlTransaction transaction, Guid mediaId, VodResult result, CancellationToken cancellationToken) => (await transaction.QueryAsync(
        """
        SELECT (SELECT coalesce(jsonb_object_agg(kind, title), '{}') || jsonb_build_object('language', max(language) FILTER (WHERE kind = 'original')) FROM catalog.tmdb_names WHERE media_id = $1)
            IS DISTINCT FROM (SELECT coalesce(jsonb_object_agg(k.key, k.value) FILTER (WHERE k.key <> 'language' AND k.value <> 'null'), '{}')
                || jsonb_build_object('language', CASE WHEN $2::jsonb->>'original' IS NOT NULL THEN $2::jsonb->>'language' END) FROM jsonb_each($2::jsonb) k)
        """, row => row.GetBoolean(0), cancellationToken, mediaId, NamesText(result))).Single();

    /// <summary>Wydania filmu w postaci, którą czyta catalog.place_releases.</summary>
    public static string ReleasesText(VodResult result) => JsonSerializer.Serialize(result.Releases ?? [], JsonSerializerOptions.Web);

    /// <summary>Ten sam tytuł w drugim wpisie, na przykład film z ID z IMDb i część kolekcji z ID z TMDB. Łączymy tylko wtedy, gdy jeden z nich ma dane z TMDB.</summary>
    private static async Task<(Guid Spare, Guid Kept)?> TwinAsync(NpgsqlTransaction transaction, Guid mediaId, VodResult result, CancellationToken cancellationToken) => !result.Found ? null
        : (await transaction.QueryAsync(
            """
            SELECT CASE WHEN o.from_tmdb AND NOT (m.from_tmdb AND o.created_at < m.created_at) THEN o.media_id ELSE m.media_id END, CASE WHEN o.from_tmdb AND NOT (m.from_tmdb AND o.created_at < m.created_at) THEN m.media_id ELSE o.media_id END
            FROM catalog.media m JOIN catalog.external_ids e ON e.type = m.type AND (e.provider = 'tmdb' AND e.value = $2::integer::text OR e.provider = 'imdb' AND e.value = $3)
            JOIN catalog.media o ON o.media_id = e.media_id AND o.media_id <> m.media_id
            WHERE m.media_id = $1 AND (m.from_tmdb OR o.from_tmdb) ORDER BY e.provider = 'tmdb' DESC LIMIT 1
            """, row => ((Guid, Guid)?)(row.GetGuid(0), row.GetGuid(1)), cancellationToken, mediaId, result.TmdbId, result.Texts?.ImdbId)).FirstOrDefault();

    /// <summary>Obsada zmienia się rzadko, więc zapisujemy tylko różnice. Inaczej co tydzień przepisywalibyśmy setki tysięcy wierszy.</summary>
    private static async Task SaveCreditsAsync(NpgsqlTransaction transaction, Guid mediaId, IReadOnlyList<Credit> credits, CancellationToken cancellationToken)
    {
        // Stała kolejność, żeby dwa workery nie zablokowały się nawzajem.
        var people = credits.DistinctBy(person => person.PersonId).OrderBy(person => person.PersonId).ToArray();
        await transaction.ExecuteAsync(
            """
            INSERT INTO catalog.persons AS p (person_id, name, department, profile_path, gender) SELECT * FROM unnest($1::int[], $2::text[], $3::text[], $4::text[], $5::smallint[])
            ON CONFLICT (person_id) DO UPDATE SET name = excluded.name, department = excluded.department, profile_path = excluded.profile_path, gender = excluded.gender
            WHERE (p.name, p.department, p.profile_path, p.gender) IS DISTINCT FROM (excluded.name, excluded.department, excluded.profile_path, excluded.gender)
            """, cancellationToken, people.Select(person => person.PersonId).ToArray(), people.Select(person => person.Name).ToArray(), people.Select(person => person.Department).ToArray(), people.Select(person => person.Photo).ToArray(),
            people.Select(person => (short?)person.Gender).ToArray());
        var (ids, roles) = (credits.Select(person => person.PersonId).ToArray(), credits.Select(person => person.Role).ToArray());
        await transaction.ExecuteAsync(
            "DELETE FROM catalog.title_credits WHERE media_id = $1 AND (person_id, role) NOT IN (SELECT * FROM unnest($2::int[], $3::text[]))", cancellationToken, mediaId, ids, roles);
        // Blokada osób: sprzątanie mogłoby właśnie usuwać kogoś, kto dotąd nie miał tytułów.
        await transaction.ExecuteAsync(
            """
            WITH kept AS MATERIALIZED (SELECT person_id FROM catalog.persons WHERE person_id = ANY ($2::int[]) ORDER BY person_id FOR KEY SHARE)
            INSERT INTO catalog.title_credits AS t (media_id, person_id, role, character, position)
            SELECT $1, person_id, role, character, position FROM unnest($2::int[], $3::text[], $4::text[]) WITH ORDINALITY c(person_id, role, character, position) JOIN kept USING (person_id)
            ON CONFLICT (media_id, role, person_id) DO UPDATE SET character = excluded.character, position = excluded.position
            WHERE (t.character, t.position) IS DISTINCT FROM (excluded.character, excluded.position)
            """, cancellationToken, mediaId, ids, roles, credits.Select(person => person.Character).ToArray());
        // Szukanie obejmuje obsadę i reżyserów, tak jak w danych z serwerów.
        await transaction.ExecuteAsync(
            """
            INSERT INTO catalog.title_people AS t (media_id, people)
            SELECT $1, coalesce(jsonb_agg(jsonb_build_object('name', name, 'role', role, 'character', character) ORDER BY position), '[]')
            FROM unnest($2::text[], $3::text[], $4::text[]) WITH ORDINALITY c(name, role, character, position) WHERE role <> 'crew'
            ON CONFLICT (media_id) DO UPDATE SET people = excluded.people WHERE t.people IS DISTINCT FROM excluded.people
            """, cancellationToken, mediaId, credits.Select(person => person.Name).ToArray(), roles, credits.Select(person => person.Character).ToArray());
    }
}
