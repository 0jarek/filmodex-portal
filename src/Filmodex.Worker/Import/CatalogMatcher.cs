using System.Text.Json;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Worker.Import;

/// <summary>Wynik dopasowania: film lub serial albo powód skierowania do moderacji.</summary>
public readonly record struct MatchResult(Guid? MediaId, string? PendingReason);

/// <summary>Decyzja moderatora dla pozycji. MediaId null oznacza ignorowanie.</summary>
public sealed record Decision(Guid DecisionId, Guid? MediaId);

/// <summary>
/// Dopasowuje filmy i seriale do katalogu po ID, a nowe dodaje. Sam tytuł i rok nigdy niczego nie łączą.
/// Film i serial o tym samym ID to różne pozycje. Odcinki tu nie trafiają, bo dziedziczą wynik serialu.
/// Ponowienie tej samej partii znajduje filmy dodane za pierwszym razem, więc nie tworzy duplikatów.
/// </summary>
public sealed class CatalogMatcher([FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource database)
{
    /// <summary>Pola rozszerzone włączone w ustawieniach portalu.</summary>
    public async Task<IReadOnlySet<string>> FieldsAsync(CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT fields FROM catalog.import_settings",
            row => row.GetFieldValue<string[]>(0), cancellationToken)).Single().ToHashSet();

    public async Task<IReadOnlyList<MatchResult>> MatchAsync(
        Guid instanceId, IReadOnlyList<ImportItem> items, IReadOnlyList<Decision?> decisions, CancellationToken cancellationToken)
    {
        if (items.Count == 0) return [];
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Katalog zmienia jedna partia naraz. Dzięki temu dwa serwery z tym samym nowym filmem dadzą jeden rekord.
        await transaction.ExecuteAsync(CatalogRules.Lock, cancellationToken);
        var autoAdd = (await transaction.QueryAsync(
            "SELECT auto_add FROM catalog.import_settings", row => row.GetBoolean(0), cancellationToken)).Single();

        var wanted = items.SelectMany(item => item.Ids.Select(id => (item.Type, Provider: id.Key, id.Value))).Distinct().ToList();
        var known = await transaction.QueryAsync(
            """
            SELECT type, provider, value, media_id FROM catalog.external_ids
            WHERE media_id IN (SELECT e.media_id FROM catalog.external_ids e JOIN unnest($1, $2, $3) AS w (type, provider, value) USING (type, provider, value))
            """,
            row => (Type: row.GetString(0), Provider: row.GetString(1), Value: row.GetString(2), MediaId: row.GetGuid(3)), cancellationToken,
            wanted.Select(id => id.Type).ToArray(), wanted.Select(id => id.Provider).ToArray(), wanted.Select(id => id.Value).ToArray());

        var byId = known.ToDictionary(row => (row.Type, row.Provider, row.Value), row => row.MediaId);
        var byMedia = known.GroupBy(row => row.MediaId).ToDictionary(
            group => group.Key, group => group.ToDictionary(row => row.Provider, row => row.Value));
        // Wpisy z danymi z TMDB: z prośby albo z kolekcji. Mogą być na kilku numerach jednego tytułu, więc nie są konfliktem, tylko czekają na ten import.
        var missing = (await transaction.QueryAsync("SELECT media_id FROM catalog.media WHERE from_tmdb AND media_id = ANY ($1)",
            row => row.GetGuid(0), cancellationToken, byMedia.Keys.ToArray())).ToHashSet();
        // Dostawca ręcznie poprawiony lub usunięty przy filmie. Import nie dopisze tam własnego ID.
        var locked = (await transaction.QueryAsync(
            "SELECT media_id, unnest(manual_fields) FROM catalog.media WHERE media_id = ANY ($1)",
            row => (row.GetGuid(0), row.GetString(1)), cancellationToken, byMedia.Keys.ToArray())).ToHashSet();
        List<(string Type, string Provider, string Value, Guid MediaId)> newIds = [];
        Dictionary<Guid, ImportItem> newMedia = [], seenMedia = [], extended = [];
        Dictionary<(Guid MediaId, string Language), string> titles = [];
        Dictionary<(Guid MediaId, string Language), ImportItem> details = [];
        Dictionary<Guid, string> covers = [];
        var results = new MatchResult[items.Count];

        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            var decision = decisions[index];
            if (decision is { MediaId: null })
            {
                results[index] = new MatchResult(null, "ignored");
                continue;
            }

            if (item.Ids.Count == 0 && decision is null)
            {
                results[index] = new MatchResult(null, "missing_id");
                continue;
            }

            var found = item.Ids.Where(id => byId.ContainsKey((item.Type, id.Key, id.Value)))
                .Select(id => byId[(item.Type, id.Key, id.Value)]).Distinct().ToList();
            if (decision is null) await JoinAsync(item, found);
            // Konflikt: ID wskazują różne filmy albo jedno się zgadza, a inne jest sprzeczne.
            var conflict = found.Count > 1 || (found.Count == 1 && item.Ids.Any(id =>
                byMedia[found[0]].TryGetValue(id.Key, out var current) && current != id.Value));
            if (decision?.MediaId is { } decided && (conflict || found.Count == 0 || found[0] != decided))
            {
                // Decyzja jest ważniejsza niż ID. Tytuł i ID tej pozycji nie trafiają jednak do filmu,
                // bo tytuł może być nazwą pliku, a ID właśnie uznano za złe.
                missing.Remove(decided);
                extended.TryAdd(decided, item);
                Contribute(decided, item);
                results[index] = new MatchResult(decided, null);
                continue;
            }

            if (conflict)
            {
                results[index] = new MatchResult(null, "conflict");
                continue;
            }

            Guid mediaId;
            if (found.Count == 1)
            {
                mediaId = found[0];
            }
            else if (!autoAdd)
            {
                results[index] = new MatchResult(null, "new_film");
                continue;
            }
            else
            {
                mediaId = Guid.CreateVersion7();
                newMedia[mediaId] = item;
                byMedia[mediaId] = [];
            }

            foreach (var (provider, value) in item.Ids)
            {
                if (locked.Contains((mediaId, provider)) || !byMedia[mediaId].TryAdd(provider, value)) continue;
                byId[(item.Type, provider, value)] = mediaId;
                newIds.Add((item.Type, provider, value, mediaId));
            }

            missing.Remove(mediaId);
            seenMedia.TryAdd(mediaId, item);
            extended.TryAdd(mediaId, item);
            Contribute(mediaId, item);
            titles.TryAdd((mediaId, item.Language ?? "und"), item.Title!);
            results[index] = new MatchResult(mediaId, null);
        }

        // Dopóki tytułu nie było na żadnym serwerze, jego numery pochodziły tylko z TMDB. Sprzeczny ustępuje temu z serwera.
        async Task JoinAsync(ImportItem item, List<Guid> found)
        {
            foreach (var id in found.Where(missing.Contains).ToList())
            {
                // Inny numer z TMDB to inny tytuł, więc wspólny numer z IMDb należy do tego z serwera.
                var isOther = item.Ids.TryGetValue("tmdb", out var tmdb) && byMedia[id].TryGetValue("tmdb", out var own) && own != tmdb;
                foreach (var (provider, value) in item.Ids)
                {
                    if (!byMedia[id].TryGetValue(provider, out var current) || locked.Contains((id, provider)) || current == value != isOther) continue;
                    await transaction.ExecuteAsync("DELETE FROM catalog.external_ids WHERE media_id = $1 AND provider = $2", cancellationToken, id, provider);
                    byMedia[id].Remove(provider);
                    byId.Remove((item.Type, provider, current));
                }

                if (isOther && !item.Ids.Any(pair => byId.TryGetValue((item.Type, pair.Key, pair.Value), out var owner) && owner == id)) found.Remove(id);
            }

            if (found.Count < 2 || found.FirstOrDefault(id => !missing.Contains(id), found[0]) is var kept && found.Any(id => id != kept && !missing.Contains(id))) return;
            foreach (var spare in found.Where(id => id != kept).ToList())
            {
                await transaction.ExecuteAsync("SELECT catalog.absorb($1, $2)", cancellationToken, spare, kept);
                foreach (var (provider, value) in byMedia[spare])
                {
                    if (!locked.Contains((kept, provider)) && byMedia[kept].TryAdd(provider, value)) byId[(item.Type, provider, value)] = kept;
                    else byId.Remove((item.Type, provider, value));
                }

                byMedia.Remove(spare);
                found.Remove(spare);
            }
        }

        void Contribute(Guid mediaId, ImportItem item)
        {
            if (item.Overview is not null || item.Genres is not null || item.AgeRating is not null || item.People is not null)
                details.TryAdd((mediaId, item.Language ?? "und"), item);
            if (item.CoverSha256 is not null) covers.TryAdd(mediaId, item.CoverSha256);
        }

        // Historia: nowych filmów nie zapisujemy, tylko zmiany istniejących.
        var batchId = Guid.CreateVersion7();
        var created = newMedia.Keys.ToArray();

        await transaction.ExecuteAsync(
            """
            INSERT INTO catalog.media (media_id, type, source_instance_id)
            SELECT media_id, type, $3 FROM unnest($1, $2) AS n (media_id, type)
            """, cancellationToken, created, newMedia.Values.Select(item => item.Type).ToArray(), instanceId);
        await transaction.ExecuteAsync(
            """
            INSERT INTO catalog.external_ids (type, provider, value, media_id)
            SELECT type, provider, value, media_id FROM unnest($1, $2, $3, $4) AS n (type, provider, value, media_id)
            """, cancellationToken, newIds.Select(id => id.Type).ToArray(), newIds.Select(id => id.Provider).ToArray(), newIds.Select(id => id.Value).ToArray(),
            newIds.Select(id => id.MediaId).ToArray());
        await transaction.ExecuteAsync(
            """
            INSERT INTO catalog.history (batch_id, instance_id, media_id, action, field, old, new)
            SELECT $4, $5, media_id, 'edit', provider, '{"value": null, "manual": false}',
                jsonb_build_object('value', value, 'manual', false)
            FROM unnest($1, $2, $3) AS n (provider, value, media_id) WHERE media_id <> ALL ($6)
            """, cancellationToken, newIds.Select(id => id.Provider).ToArray(), newIds.Select(id => id.Value).ToArray(),
            newIds.Select(id => id.MediaId).ToArray(), batchId, instanceId, created);
        // Dane z TMDB ustępują danym z serwera, zanim zapiszemy cokolwiek z tej partii.
        await transaction.ExecuteAsync("SELECT catalog.arrive($1, $2, $3)", cancellationToken, seenMedia.Keys.ToArray(), extended.Keys.Except(seenMedia.Keys).ToArray(), instanceId);
        // Ukryty film albo zapowiedź, która właśnie pojawiła się na serwerze, staje się zwykłym filmem.
        await transaction.ExecuteAsync(
            """
            WITH changed AS (
                UPDATE catalog.media SET hidden_at = NULL, is_announcement = false
                WHERE media_id = ANY ($1) AND (hidden_at IS NOT NULL OR is_announcement)
                RETURNING media_id, old.hidden_at IS NOT NULL AS was_hidden, old.is_announcement AS was_announcement)
            INSERT INTO catalog.history (batch_id, instance_id, media_id, action, field, old, new)
            SELECT $2, $3, media_id, 'edit', field, '{"value": true, "manual": false}', '{"value": false, "manual": false}'
            FROM changed, LATERAL (VALUES ('hidden', was_hidden), ('announcement', was_announcement)) f (field, was) WHERE was
            """, cancellationToken, results.Select(result => result.MediaId).OfType<Guid>().Distinct().ToArray(), batchId, instanceId);
        // Lata, stan serialu i tytuł oryginalny zmienia tylko serwer, od którego pochodzą. Inne uzupełniają braki.
        await transaction.ExecuteAsync(
            """
            WITH changed AS (UPDATE catalog.media m SET year = n.year, original_title = n.original_title, end_year = n.end_year, series_status = n.series_status, updated_at = now()
            FROM (
                SELECT m.media_id,
                    CASE WHEN 'year' = ANY (m.manual_fields) THEN m.year
                         WHEN m.source_instance_id = $4 THEN coalesce(s.year, m.year) ELSE coalesce(m.year, s.year) END AS year,
                    CASE WHEN 'originalTitle' = ANY (m.manual_fields) THEN m.original_title
                         WHEN m.source_instance_id = $4 THEN coalesce(s.original_title, m.original_title)
                         ELSE coalesce(m.original_title, s.original_title) END AS original_title,
                    CASE WHEN 'endYear' = ANY (m.manual_fields) THEN m.end_year
                         WHEN m.source_instance_id = $4 THEN coalesce(s.end_year, m.end_year) ELSE coalesce(m.end_year, s.end_year) END AS end_year,
                    CASE WHEN 'seriesStatus' = ANY (m.manual_fields) THEN m.series_status
                         WHEN m.source_instance_id = $4 THEN coalesce(s.series_status, m.series_status) ELSE coalesce(m.series_status, s.series_status) END AS series_status
                FROM unnest($1, $2, $3, $6, $7) AS s (media_id, year, original_title, end_year, series_status) JOIN catalog.media m USING (media_id)
            ) n
            WHERE m.media_id = n.media_id AND (m.year, m.original_title, m.end_year, m.series_status) IS DISTINCT FROM (n.year, n.original_title, n.end_year, n.series_status)
            RETURNING m.media_id, old.year AS old_year, new.year AS new_year, old.original_title AS old_title, new.original_title AS new_title,
                old.end_year AS old_end, new.end_year AS new_end, old.series_status AS old_status, new.series_status AS new_status)
            INSERT INTO catalog.history (batch_id, instance_id, media_id, action, field, old, new)
            SELECT $5, $4, media_id, 'edit', field, jsonb_build_object('value', was, 'manual', false), jsonb_build_object('value', now, 'manual', false)
            FROM changed, LATERAL (VALUES ('year', to_jsonb(old_year), to_jsonb(new_year)),
                ('originalTitle', to_jsonb(old_title), to_jsonb(new_title)), ('endYear', to_jsonb(old_end), to_jsonb(new_end)),
                ('seriesStatus', to_jsonb(old_status), to_jsonb(new_status))) f (field, was, now)
            WHERE was IS NOT NULL AND was <> now
            """, cancellationToken, seenMedia.Keys.ToArray(), seenMedia.Values.Select(item => item.Year).ToArray(),
            seenMedia.Values.Select(item => item.OriginalTitle).ToArray(), instanceId, batchId,
            seenMedia.Values.Select(item => item.EndYear).ToArray(), seenMedia.Values.Select(item => item.SeriesStatus).ToArray());
        await transaction.ExecuteAsync(
            """
            WITH changed AS (INSERT INTO catalog.media_titles AS t (media_id, language, title, source, source_instance_id)
            SELECT media_id, language, title, 'import', $4 FROM unnest($1, $2, $3) AS n (media_id, language, title)
            ON CONFLICT (media_id, language) DO UPDATE SET title = excluded.title
            WHERE t.source = 'import' AND t.source_instance_id = excluded.source_instance_id AND t.title <> excluded.title
            RETURNING t.media_id, t.language, old.title AS was, new.title AS now)
            INSERT INTO catalog.history (batch_id, instance_id, media_id, action, field, language, old, new)
            SELECT $5, $4, media_id, 'edit', 'title', language, jsonb_build_object('value', was, 'manual', false), jsonb_build_object('value', now, 'manual', false)
            FROM changed WHERE was IS NOT NULL
            """, cancellationToken, titles.Keys.Select(key => key.MediaId).ToArray(),
            titles.Keys.Select(key => key.Language).ToArray(), titles.Values.ToArray(), instanceId, batchId);
        await SaveExtendedAsync(transaction, instanceId, extended, details, cancellationToken);
        // Okładkę zmienia serwer, od którego pochodzi. Inny może ją przejąć, dopóki portal nie ma pliku.
        await transaction.ExecuteAsync(
            """
            UPDATE catalog.media m SET cover_sha256 = n.sha256, cover_instance_id = $3
            FROM unnest($1, $2) AS n (media_id, sha256)
            WHERE m.media_id = n.media_id AND (m.cover_sha256, m.cover_instance_id) IS DISTINCT FROM (n.sha256, $3)
                AND NOT 'cover' = ANY (m.manual_fields)
                AND (m.cover_instance_id = $3 OR NOT EXISTS (
                    SELECT FROM catalog.covers c WHERE c.sha256 = m.cover_sha256 AND c.picture IS NOT NULL))
            """, cancellationToken, covers.Keys.ToArray(), covers.Values.ToArray(), instanceId);
        await transaction.CommitAsync(cancellationToken);
        return results;
    }

    // Ta sama zasada co przy tytułach: serwer źródłowy zmienia wartości, inne uzupełniają braki, a brak niczego nie kasuje.
    private static async Task SaveExtendedAsync(
        NpgsqlTransaction transaction, Guid instanceId, Dictionary<Guid, ImportItem> media,
        Dictionary<(Guid MediaId, string Language), ImportItem> details, CancellationToken cancellationToken)
    {
        var neutral = media.Where(pair => pair.Value is { RuntimeMinutes: not null } or { CommunityRating: not null } or { Countries: not null })
            .Select(pair => new { media_id = pair.Key, runtime = pair.Value.RuntimeMinutes, rating = pair.Value.CommunityRating, countries = pair.Value.Countries });
        await transaction.ExecuteAsync(
            """
            UPDATE catalog.media m SET
                runtime_minutes = CASE WHEN 'runtimeMinutes' = ANY (m.manual_fields) THEN m.runtime_minutes
                                       WHEN m.source_instance_id = $2 THEN coalesce(n.runtime, m.runtime_minutes)
                                       ELSE coalesce(m.runtime_minutes, n.runtime) END,
                community_rating = CASE WHEN m.source_instance_id = $2 THEN coalesce(n.rating, m.community_rating)
                                        ELSE coalesce(m.community_rating, n.rating) END,
                countries = CASE WHEN 'countries' = ANY (m.manual_fields) THEN m.countries
                                 WHEN m.source_instance_id = $2 THEN coalesce(nullif(n.countries, 'null'), m.countries)
                                 ELSE coalesce(m.countries, nullif(n.countries, 'null')) END
            FROM jsonb_to_recordset($1::jsonb) AS n (media_id uuid, runtime integer, rating numeric, countries jsonb)
            WHERE m.media_id = n.media_id
            """, cancellationToken, JsonSerializer.Serialize(neutral), instanceId);
        await transaction.ExecuteAsync(
            """
            INSERT INTO catalog.media_details AS d (media_id, language, overview, genres, age_rating, people, source_instance_id)
            SELECT media_id, language, overview, nullif(genres, 'null'), age_rating, nullif(people, 'null'), $2 FROM jsonb_to_recordset($1::jsonb)
                AS n (media_id uuid, language text, overview text, genres jsonb, age_rating text, people jsonb)
            ON CONFLICT (media_id, language) DO UPDATE SET (overview, genres, age_rating, people) = (
                SELECT CASE WHEN 'overview' = ANY (d.manual_fields) THEN d.overview WHEN own THEN coalesce(excluded.overview, d.overview) ELSE coalesce(d.overview, excluded.overview) END,
                    CASE WHEN 'genres' = ANY (d.manual_fields) THEN d.genres WHEN own THEN coalesce(excluded.genres, d.genres) ELSE coalesce(d.genres, excluded.genres) END,
                    CASE WHEN own THEN coalesce(excluded.age_rating, d.age_rating) ELSE coalesce(d.age_rating, excluded.age_rating) END,
                    CASE WHEN own THEN coalesce(excluded.people, d.people) ELSE coalesce(d.people, excluded.people) END
                FROM (SELECT d.source_instance_id = excluded.source_instance_id AS own) o)
            """, cancellationToken, JsonSerializer.Serialize(details.Select(pair => new
            {
                media_id = pair.Key.MediaId, language = pair.Key.Language, overview = pair.Value.Overview,
                genres = pair.Value.Genres, age_rating = pair.Value.AgeRating, people = pair.Value.People,
            })), instanceId);
    }
}
