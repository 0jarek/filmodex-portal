using Filmodex.Api.Ratings;
using Filmodex.Data;

namespace Filmodex.Api.Movies;

public sealed partial class MovieSearch
{
    /// <summary>
    /// Wartości do wyboru w filtrach. Liczba przy wartości mówi, ile tytułów da jej wybranie przy pozostałych włączonych filtrach.
    /// Wartość bez wyników zostaje na liście z zerem. Gatunki, kraje i lata pochodzą z całego katalogu, a jakość, języki
    /// i biblioteki tylko z plików widocznych dla użytkownika.
    /// </summary>
    /// <param name="types">Czy policzyć też tytuły drugiego rodzaju, do wyboru rodzaju na ekranie wyników.</param>
    /// <param name="only">Tylko te tytuły, np. z listy. Null: cały katalog.</param>
    public async Task<object> OptionsAsync(Guid viewer, MovieFilter filter, bool types, CancellationToken cancellationToken, Guid[]? only = null)
    {
        var common = await CommonOptionsAsync(TypeOf(filter, only is not null), cancellationToken);
        var c = await ConditionsAsync(viewer, filter, only, cancellationToken);
        var other = types && c.Type is not null;
        var ids = only is null ? null : c.Add(only);
        if (ids is not null) c.Where.Add(In($"SELECT unnest({ids}::uuid[])"));
        // Bez tego liczniki jednej listy czytałyby pliki całego katalogu.
        string[] narrow = [.. new[] { other || c.FileType is null ? null : c.FileType, ids is null ? null : $"v.media_id = ANY ({ids}::uuid[])" }.OfType<string>()];
        string All(params string?[] conditions) => string.Join(" AND ", conditions.OfType<string>().DefaultIfEmpty("true"));
        // Przy „wszystkie” kolejna wartość dołącza do wybranych, a przy „dowolny” liczymy ją samą.
        string? Own(Choice choice, string condition) => choice.All ? condition : null;
        string Excluded(Choice choice, string keys, string key) => choice.Without.Length == 0 ? "true" : $"NOT {keys} && array_remove({c.Add(choice.Without)}, {key})";
        string Selected(Choice choice, string keys) => choice is { All: true, Values.Length: > 0 } ? $"{keys} @> {c.Add(choice.Values)}" : "true";
        // Bez złączeń między wynikami pośrednimi: baza nie zna ich wielkości i przy świeżym imporcie liczyła je kilkanaście sekund.
        string Chosen(string conditions) => $"IN (SELECT media_id FROM chosen WHERE {conditions})) IS TRUE";
        string File(string name, string value, string? from, params string?[] conditions) => $"""
            SELECT '{name}', {value}, count(DISTINCT f.media_id) FILTER (WHERE {All([.. conditions])} AND f.hdr_ok AND (f.media_id {Chosen("genre_ok AND country_ok AND state_ok")})::int
            FROM files f {from} WHERE f.kind_ok GROUP BY 2
            """;

        var isAdmin = filter.Managed is not [];
        var servers = !isAdmin ? [] : await database.QueryAsync("SELECT instance_id, name FROM availability.instances WHERE $1::uuid[] IS NULL OR instance_id = ANY ($1) ORDER BY lower(name), instance_id",
            row => (Id: row.GetGuid(0), Name: row.GetString(1)), cancellationToken, (object?)filter.Managed);
        var mine = filter.Managed is { Length: > 0 };
        // Na których serwerach jest tytuł. Null: na żadnym.
        var places = isAdmin ? $"LEFT JOIN (SELECT media_id, array_agg(instance_id) AS places FROM ({Present.Replace("SELECT c.media_id", "SELECT DISTINCT c.media_id, c.instance_id", StringComparison.Ordinal)}) c GROUP BY media_id) p USING (media_id)" : "";
        // To samo co warunek listy, ale bez drugiego czytania plików.
        var absentOk = filter.Absent switch { null => "true", "any" => "p.places IS NULL", "mine" => $"(p.places && {c.Add(filter.Managed ?? [])}) IS NOT TRUE", _ => $"({c.Add(Guid.Parse(filter.Absent))} = ANY (p.places)) IS NOT TRUE" };
        var admin = isAdmin ? $"p.places, m.added_by, NOT m.from_tmdb AND m.source_instance_id IS NOT NULL AS was_here, ({absentOk}) AS absent_ok, ({c.Origin ?? "true"}) IS TRUE AS origin_ok, ({c.Requested ?? "true"}) IS TRUE AS requested_ok," : "";
        string adminCounts = "";
        if (isAdmin)
        {
            // Każdy filtr administratora pomija przy liczeniu tylko siebie. Wszystko w jednym przejściu, bo osobno trwało to trzy razy dłużej.
            const string rest = "files_ok AND genre_ok AND country_ok AND own_state_ok", absent = "origin_ok AND requested_ok", origin = "absent_ok AND requested_ok";
            var wanted = c.Add((await requests.WantedAsync(filter.Managed, null, cancellationToken)).Keys.ToArray());
            List<(string Name, string Value, string Condition)> all = [("absent", "any", $"{absent} AND places IS NULL"), ("requested", "true", $"absent_ok AND origin_ok AND media_id = ANY ({wanted}::uuid[])")];
            if (mine) all.Add(("absent", "mine", $"{absent} AND (places && {c.Add(filter.Managed!)}) IS NOT TRUE"));
            all.AddRange(servers.Select(server => ("absent", server.Id.ToString(), $"{absent} AND ('{server.Id}' = ANY (places)) IS NOT TRUE")));
            all.AddRange(Origins.Select(name => ("origin", name, $"{origin} AND {(name == "gone" ? "was_here AND places IS NULL" : $"added_by = '{name}'")}")));
            adminCounts = $"""
                UNION ALL SELECT x.* FROM (SELECT {string.Join(", ", all.Select((count, index) => $"count(*) FILTER (WHERE {count.Condition})::int AS n{index}"))} FROM chosen WHERE {rest}) s
                CROSS JOIN LATERAL (VALUES {string.Join(", ", all.Select((count, index) => $"('{count.Name}', '{count.Value}', n{index})"))}) x
                """;
        }

        var rows = await database.QueryAsync(
            $"""
            WITH {(c.With == "" ? "" : c.With + ",")} files AS MATERIALIZED (
                -- Odcinki sezonu mają zwykle te same cechy, więc zostaje z nich jeden wiersz.
                SELECT DISTINCT v.media_id, c.instance_id, c.library_id, c.quality, c.audio_languages, c.subtitle_languages, {IsHdr("c")} AS is_hdr,
                    ({c.Hdr ?? "true"}) AND ({c.Language ?? "true"}) AND ({c.Server ?? "true"}) AS hdr_ok, ({c.Resolution ?? "true"}) IS TRUE AS resolution_ok, ({c.Audio ?? "true"}) AS audio_ok,
                    ({c.Subtitles ?? "true"}) AS subtitles_ok, ({c.Library ?? "true"}) AS library_ok,
                    (v.media_id IN (SELECT media_id FROM catalog.media WHERE hidden_at IS NULL {(c.Type is null ? "" : $"AND type = '{c.Type}'")})) IS TRUE AS kind_ok
                FROM {VisibleCopies} {(narrow.Length == 0 ? "" : "WHERE " + string.Join(" AND ", narrow))}
            ), found AS MATERIALIZED (
                SELECT *, own_state_ok{(isAdmin ? " AND absent_ok AND origin_ok AND requested_ok" : "")} AS state_ok FROM (
                SELECT m.media_id, m.type, m.country_codes, ({c.State ?? "true"}) IS TRUE AS own_state_ok, {admin} ({c.Genre ?? "true"}) AS genre_ok, ({c.Country ?? "true"}) IS TRUE AS country_ok,
                    {(c.NeedsFile ? In("SELECT media_id FROM files WHERE hdr_ok AND resolution_ok AND audio_ok AND subtitles_ok AND library_ok") : "true")} AS files_ok
                FROM catalog.media m {places} WHERE {string.Join(" AND ", c.Where)} {(other || c.Type is null ? "" : $"AND m.type = '{c.Type}'")}
                ) f
            ), chosen AS (SELECT * FROM found {(c.Type is null ? "" : $"WHERE type = '{c.Type}'")})
            SELECT 'type' AS name, type AS value, count(*)::int AS size FROM found WHERE files_ok AND state_ok AND genre_ok AND country_ok GROUP BY type
            UNION ALL
            SELECT 'genre', key, count(*)::int FROM (
                SELECT media_id, array_agg(DISTINCT key) AS keys FROM catalog.media_details, unnest(genre_keys) key
                WHERE key IS NOT NULL AND (media_id {Chosen("files_ok AND state_ok AND country_ok")} GROUP BY media_id) g, unnest(g.keys) key
            WHERE {Selected(filter.Genre, "g.keys")} AND {Excluded(filter.Genre, "g.keys", "key")} GROUP BY key
            UNION ALL
            SELECT 'country', key, count(*)::int FROM chosen, unnest(country_codes) key
            WHERE files_ok AND state_ok AND genre_ok AND {Selected(filter.Country, "country_codes")} AND {Excluded(filter.Country, "country_codes", "key")} GROUP BY key
            UNION ALL
            {File("resolution", "f.quality", null, "f.audio_ok", "f.subtitles_ok", "f.library_ok")}
            UNION ALL
            {File("audio", "x.code", "CROSS JOIN unnest(f.audio_languages) x(code)", "f.resolution_ok", "f.subtitles_ok", "f.library_ok", Own(filter.Audio, "f.audio_ok"))}
            UNION ALL
            {File("subtitles", "x.code", "CROSS JOIN unnest(f.subtitle_languages) x(code)", "f.resolution_ok", "f.audio_ok", "f.library_ok", Own(filter.Subtitles, "f.subtitles_ok"))}
            UNION ALL
            {File("library", "f.instance_id || '.' || f.library_id", null, "f.resolution_ok", "f.audio_ok", "f.subtitles_ok")}
            UNION ALL
            SELECT 'hdr', 'true', 0 WHERE EXISTS (SELECT FROM files WHERE is_hdr AND kind_ok)
            {adminCounts}
            """,
            row => (Name: row.GetString(0), Value: row.Nullable<string>(1), Count: row.GetInt32(2)), cancellationToken, [.. c.Parameters]);
        var counts = rows.Where(row => row.Value is not null).ToLookup(row => row.Name, row => (Value: row.Value!, row.Count));
        Dictionary<string, int> Counts(string name) => counts[name].ToDictionary(row => row.Value, row => row.Count);
        object[] Values(string name) => [.. counts[name].OrderBy(row => row.Value, StringComparer.Ordinal).Select(row => new { value = row.Value, count = row.Count })];

        // Nazwy tylko bibliotek, w których ta osoba coś widzi.
        var libraries = Counts("library");
        var names = await database.QueryAsync(
            """
            SELECT l.instance_id || '.' || l.library_id, l.name, i.name FROM availability.libraries l JOIN availability.instances i USING (instance_id)
            WHERE l.instance_id || '.' || l.library_id = ANY ($1) ORDER BY l.name, i.name, 1
            """, row => (Value: row.GetString(0), Name: row.GetString(1), Server: row.GetString(2)), cancellationToken, [libraries.Keys.ToArray()]);
        var vod = (await database.QueryAsync("SELECT enabled FROM catalog.vod_settings", row => row.GetBoolean(0), cancellationToken)).Single();
        var (kinds, genres, countries, qualities) = (Counts("type"), Counts("genre"), Counts("country"), Counts("resolution"));
        return new
        {
            types = types ? new { movie = kinds.GetValueOrDefault("movie"), series = kinds.GetValueOrDefault("series") } : null,
            // Przy liście tylko to, co na niej jest, i to, co już wybrano.
            genres = common.Genres.Where(genre => only is null || genres.ContainsKey(genre.Key) || filter.Genre.Values.Contains(genre.Key)).Select(genre => new { key = genre.Key, name = genre.Name, count = genres.GetValueOrDefault(genre.Key) }),
            countries = common.Countries.Where(code => only is null || countries.ContainsKey(code) || filter.Country.Values.Contains(code)).Select(code => new { code, count = countries.GetValueOrDefault(code) }),
            years = common.Years,
            // Bez danych filtr niczego by nie znalazł, więc strona go nie pokazuje.
            rating = common.Rating,
            community = common.Community,
            // Źródła, które mają oceny tytułów tego rodzaju.
            sources = common.Sources,
            favorites = await favorites.IsLinkedAsync(viewer, cancellationToken),
            runtime = common.Runtime,
            state = common.State,
            resolutions = MovieFilter.Qualities.Where(qualities.ContainsKey).Select(value => new { value, count = qualities[value] }),
            hdr = counts["hdr"].Any(),
            audio = Values("audio"),
            subtitles = Values("subtitles"),
            libraries = names.Select(library => new { value = library.Value, name = library.Name, server = library.Server, count = libraries[library.Value] }),
            // Serwery tej osoby, także te bez pasujących tytułów. Przy jednym strona nie pokazuje wyboru.
            servers = await database.QueryAsync(
                """
                SELECT i.instance_id, i.name FROM availability.user_assignments a JOIN availability.instances i USING (instance_id)
                WHERE a.user_id = $1 AND i.is_active AND i.access_mode = 'assigned' ORDER BY lower(i.name), i.instance_id
                """, row => new { value = row.GetGuid(0), name = row.GetString(1) }, cancellationToken, viewer),
            vod,
            services = common.Services,
            // Bez żadnej subskrypcji strona zamiast filtra proponuje jej wybranie.
            subscriptions = (await subscriptions.OwnAsync(viewer, cancellationToken)).Any,
            // Null dla zwykłego użytkownika.
            missing = !isAdmin ? null : new
            {
                any = Counts("absent").GetValueOrDefault("any"),
                mine = mine ? Counts("absent").GetValueOrDefault("mine") : (int?)null,
                servers = servers.Select(server => new { value = server.Id, name = server.Name, count = Counts("absent").GetValueOrDefault(server.Id.ToString()) }),
                origins = Origins.Select(origin => new { value = origin, count = Counts("origin").GetValueOrDefault(origin) }),
                requested = Counts("requested").GetValueOrDefault("true"),
            },
        };
    }

    private static readonly string[] Origins = ["request", "collection", "work", "premiere", "gone"];

    private sealed record CommonOptions((string Key, string Name)[] Genres, string[] Countries, int[] Years, bool Rating, bool Runtime, bool State, bool Community, string[] Services, string[] Sources);
    private readonly SemaphoreSlim _optionsTurn = new(1);
    private readonly Dictionary<string, (CommonOptions Value, long At)> _options = [];

    /// <summary>Nazwa każdego gatunku pod jego kluczem.</summary>
    public async Task<Dictionary<string, string>> GenreNamesAsync(CancellationToken cancellationToken) => (await CommonOptionsAsync(null, cancellationToken)).Genres.ToDictionary(genre => genre.Key, genre => genre.Name);

    /// <summary>Wartości wspólne dla wszystkich, pamiętane w replice przez kilkanaście sekund. Liczy je jedno żądanie, a pozostałe na nie czekają.</summary>
    private async Task<CommonOptions> CommonOptionsAsync(string? type, CancellationToken cancellationToken)
    {
        await _optionsTurn.WaitAsync(cancellationToken);
        try
        {
            if (!_options.TryGetValue(type ?? "", out var known) || Environment.TickCount64 - known.At >= _optionsLifetime.TotalMilliseconds)
                _options[type ?? ""] = known = (await ReadCommonOptionsAsync(type, cancellationToken), Environment.TickCount64);
            return known.Value;
        }
        finally
        {
            _optionsTurn.Release();
        }
    }

    private async Task<CommonOptions> ReadCommonOptionsAsync(string? type, CancellationToken cancellationToken)
    {
        const string titles = "m.hidden_at IS NULL AND ($1::text IS NULL OR m.type = $1)";
        // Trwa tyle co pozostałe razem, więc idzie obok nich.
        var sources = database.QueryAsync($"SELECT DISTINCT r.source FROM catalog.ratings_of(NULL) r JOIN catalog.media m USING (media_id) WHERE {titles}", row => row.GetString(0), cancellationToken, type);
        var genres = await database.QueryAsync(
            $"""
            SELECT g.key, min(g.name) FROM catalog.media_details d JOIN catalog.media m USING (media_id)
            CROSS JOIN LATERAL unnest(d.genre_keys, ARRAY(SELECT jsonb_array_elements_text(d.genres))) g(key, name)
            WHERE {titles} AND d.genre_keys IS NOT NULL AND g.key IS NOT NULL GROUP BY g.key ORDER BY g.key
            """, row => (row.GetString(0), row.GetString(1)), cancellationToken, type);
        var countries = await database.QueryAsync($"SELECT DISTINCT unnest(country_codes) AS code FROM catalog.media m WHERE {titles} ORDER BY code",
            row => row.GetString(0), cancellationToken, type);
        var catalog = (await database.QueryAsync(
            $$"""
            SELECT coalesce(array_agg(DISTINCT year ORDER BY year DESC) FILTER (WHERE year IS NOT NULL), '{}'), count(r.value) > 0, count(runtime_minutes) > 0, count(series_status) > 0,
                bool_or(m.media_id IN (SELECT media_id FROM catalog.community_ratings)) IS TRUE
            FROM catalog.media m JOIN catalog.ratings r USING (media_id) WHERE {{titles}}
            """, row => (Years: row.GetFieldValue<int[]>(0), Rating: row.GetBoolean(1), Runtime: row.GetBoolean(2), State: row.GetBoolean(3), Community: row.GetBoolean(4)), cancellationToken, type)).Single();
        var services = await database.QueryAsync(
            $"SELECT DISTINCT o.name FROM catalog.vod_offers o JOIN catalog.vod USING (media_id) JOIN catalog.media m USING (media_id) WHERE vod.status = 'available' AND {titles} ORDER BY o.name",
            row => row.GetString(0), cancellationToken, type);
        return new CommonOptions([.. genres], [.. countries], catalog.Years, catalog.Rating, catalog.Runtime, catalog.State, catalog.Community, [.. services], [.. RatingSource.Names.Where((await sources).Contains)]);
    }
}
