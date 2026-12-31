using System.Text.RegularExpressions;
using Filmodex.Api.Search;
using Filmodex.Data;

namespace Filmodex.Api.Movies;

public sealed partial class MovieSearch
{
    /// <summary>Gdzie znaleziono słowa. Kolejność jest kolejnością wyników, a tytuł jest zawsze pierwszy.</summary>
    private static readonly string[] Places = ["title", "person", "character", "collection", "episode", "overview", "id", "mixed"];

    /// <summary>
    /// Tytuły zawierające wszystkie wpisane słowa, potem reżyserzy i aktorzy, a przy pełnych wynikach także postacie, kolekcje, tytuły odcinków i opisy.
    /// Dopiero gdy nie pasuje żaden tytuł ani osoba, dopuszczamy odmianę i literówki.
    /// O tym, czy szukać literówek, decyduje cały katalog, a nie filtry użytkownika.
    /// </summary>
    /// <param name="everywhere">Pełne wyniki. Wtedy $1 to użytkownik, bo tytuły odcinków z plików widać tylko z własnych serwerów.</param>
    /// <returns>Wyrażenia WITH, kolejność trafień i złączenie z powodem trafienia (reason.kind, reason.text, reason.season).</returns>
    private async Task<(string With, string Rank, string Reason)> MatchAsync(string typed, bool everywhere, Func<object, string> add, CancellationToken cancellationToken)
    {
        // Tytuły z serwerów, oryginalne i z TMDB. Warunek trafia do każdej części widoku, więc każda korzysta ze swojego indeksu.
        const string titles = """
            (SELECT media_id, search_title AS title, title AS raw FROM catalog.searched_titles) titles
            """;
        const string noReason = "CROSS JOIN (SELECT NULL::text AS kind, NULL::text AS text, NULL::int AS season) reason";
        typed = string.Concat(typed.Where(character => !char.IsControl(character) && !char.IsSurrogate(character))).Trim();
        if (TitleId.Find(typed) is { } id)
            return ($"""
                matched AS (SELECT media_id FROM catalog.external_ids WHERE provider = {add(id.Provider)} AND value = {add(id.Value)})
                """, "0", $"CROSS JOIN (SELECT 'id' AS kind, {add($"{id.Provider.ToUpperInvariant()} {id.Value}")}::text AS text, NULL::int AS season) reason");
        typed = TitleId.Slug(typed) ?? typed;
        var text = (await database.QueryAsync("SELECT catalog.search_text($1)", row => row.GetString(0), cancellationToken, typed)).Single();
        // Same znaki, na przykład "%". Szukamy ich dosłownie.
        if (text == "") return ($"matched AS (SELECT media_id FROM {titles} WHERE strpos(raw, {add(typed)}) > 0)", "0", noReason);

        // Po uproszczeniu zostały tylko litery i cyfry, więc we wzorcach LIKE nie ma znaków specjalnych.
        var words = text.Split(' ');
        // „O kosmosie z Nolanem”: poza tytułem przyimki tylko przeszkadzają.
        var strong = words.Where(word => !Words.Default.Ignored.Contains(word)).ToArray() is { Length: > 0 } some ? some : words;
        var (whole, single) = (add(text), add(words));
        // Każde słowo to osobny warunek, bo z LIKE ALL baza nie użyje indeksu.
        string Like(string column, IEnumerable<string> patterns) => string.Join(" AND ", patterns.Select(pattern => $"{column} LIKE {pattern}").DefaultIfEmpty("true"));
        string[] Patterns(IEnumerable<string> list) => [.. list.Distinct().Select(pattern => add(pattern))];
        var all = Patterns(words.Select(word => $"%{word}%"));
        // Wszystkie słowa muszą dotyczyć jednej osoby. Krótkie słowo musi zaczynać imię lub nazwisko, inaczej "an" pasowałoby do prawie każdego.
        // Pojedyncza litera to za mało. Odstępy w nazwisku nie mają znaczenia: "di caprio" i "DiCaprio" to ta sama osoba.
        var parts = Patterns(strong.Where(word => word.Length < 4).Select(word => $"% {word}%"));
        var longParts = Patterns(strong.Where(word => word.Length >= 4).Select(word => $"%{word}%"));
        var together = text.Replace(" ", "", StringComparison.Ordinal);
        string[] joined = text.Length >= 4 ? Patterns([$"%{together}%"]) : [];
        string IsPerson(string name) => $"({Like(name, parts)} AND {Like($"replace({name}, ' ', '')", longParts)}{(joined is [var one] ? $" OR replace({name}, ' ', '') LIKE {one}" : "")})";
        // Odmiana: „Nolana”, „Władcy”, „obcych”. Słowo bez końcówki musi zaczynać inne słowo.
        var stems = Patterns(strong.Select(word => $"% {Words.Default.Stem(word)}%"));
        var titleStems = Patterns(strong.Select(word => $"%{Words.Default.Stem(word)}%"));
        var textStems = Patterns(strong.Select(word => $"% {Words.Default.Stem(word, 4)}%"));
        const string details = "FROM catalog.media_details d JOIN catalog.media m USING (media_id) WHERE m.hidden_at IS NULL";
        // Obsada z serwerów i z TMDB.
        const string named = "FROM catalog.searched_people d JOIN catalog.media m USING (media_id) WHERE m.hidden_at IS NULL";
        // Jedna litera albo „to” pasowałyby do prawie każdego opisu.
        var deep = everywhere && strong.Any(word => word.Length >= 3);
        List<string> places = [];
        void Place(int tier, string query) => places.Add($"SELECT media_id, {tier} AS tier FROM ({query}) p{tier}");
        if (deep)
        {
            Place(2, $"SELECT d.media_id {named} AND {Like("d.search_characters", textStems)} AND EXISTS (SELECT FROM string_to_table(d.search_characters, chr(10)) name WHERE {Like("name", textStems)})");
            Place(3, $"SELECT media_id FROM catalog.collections WHERE {Like("search_collection", textStems)}");
            Place(4, $"""
                SELECT v.media_id FROM (SELECT instance_id, copy_id FROM availability.copies c WHERE {Like("c.search_episode", textStems)} OFFSET 0) c
                JOIN availability.visible_copies($1) v ON v.instance_id = c.instance_id AND v.copy_id = c.copy_id
                UNION ALL SELECT media_id FROM catalog.known_episodes WHERE {Like("search_titles", textStems)} AND EXISTS (SELECT FROM string_to_table(search_titles, chr(10)) name WHERE {Like("name", textStems)})
                """);
            Place(5, $"SELECT d.media_id {details} AND {Like("d.search_overview", textStems)}");
        }

        // Sam numer może być tytułem albo rokiem, więc jako ID liczy się dopiero na końcu.
        if (everywhere && words is [{ Length: <= 10 } number] && number.All(char.IsAsciiDigit))
            Place(6, $"SELECT media_id FROM catalog.external_ids WHERE value = {whole} AND provider IN ('tmdb', 'tvdb')");

        var people = text.Length < 2 ? "SELECT NULL::uuid AS media_id WHERE false" : $"""
            SELECT DISTINCT d.media_id {named} AND {IsPerson("d.search_people")}
                AND EXISTS (SELECT FROM string_to_table(d.search_people, chr(10)) name WHERE {IsPerson("name")})
            """;
        const string nothing = "NOT EXISTS (SELECT FROM exact) AND NOT EXISTS (SELECT FROM people)";
        const string none = "SELECT NULL::uuid AS media_id, 0 AS tier WHERE false";
        // Przy długiej frazie literówki w każdym słowie naraz niczego sensownego nie znajdą, a trwają najdłużej.
        var similar = words.Length > 8 ? none : $"""
            SELECT media_id, 0 AS tier FROM all_titles WHERE {nothing} AND NOT EXISTS (SELECT FROM inflected) AND (
                NOT EXISTS (SELECT FROM alternatives a WHERE NOT (strpos(title, a.typed) > 0 OR string_to_array(title, ' ') && a.words))
                -- "spiderman" i "Spider-Man".
                {(joined is [var spaceless] ? $"OR replace(title, ' ', '') LIKE {spaceless}" : "")})
            """;
        // „Nolan kosmos”: każde słowo w innym miejscu, gdy nigdzie nie ma wszystkich razem.
        var mixed = !deep || strong.Length is < 2 or > 12 ? none : $"""
            SELECT media_id, 7 AS tier FROM ({string.Join(" INTERSECT ", textStems.Zip(titleStems, (stem, title) => $"""
                (SELECT d.media_id {details} AND NOT EXISTS (SELECT FROM hits) AND d.search_overview LIKE {stem}
                 UNION SELECT d.media_id {named} AND NOT EXISTS (SELECT FROM hits) AND (d.search_people LIKE {stem} OR d.search_characters LIKE {stem})
                 UNION SELECT media_id FROM {titles} WHERE NOT EXISTS (SELECT FROM hits) AND title LIKE {title} AND ' ' || title LIKE {stem})
                """))}) every_word
            """;
        // Podpowiedzi po dwóch literach pokazują tylko początki słów, bo w środku ma je prawie każdy tytuł.
        var with = $"""
            exact AS MATERIALIZED (
                -- Miejsce: cały tytuł, początek tytułu, początek słowa, środek słowa.
                SELECT media_id, CASE WHEN title = {whole} THEN 0 WHEN title LIKE {whole} || '%' THEN 1 WHEN title LIKE '% ' || {whole} || '%' THEN 2 ELSE 3 END AS place
                FROM {titles} WHERE {Like("title", all)}{(everywhere || text.Length > 2 ? "" : $" AND {Like("' ' || title", stems)}")}),
            people AS MATERIALIZED ({people}),
            other AS MATERIALIZED ({(places.Count == 0 ? none : string.Join(" UNION ALL ", places))}),
            inflected AS MATERIALIZED (
                SELECT media_id, 0 AS tier FROM {titles} WHERE {nothing} AND {Like("title", titleStems)} AND {Like("' ' || title", stems)}
                UNION ALL
                SELECT d.media_id, 1 {named} AND {nothing} AND {Like("d.search_people", stems)}
                    AND EXISTS (SELECT FROM string_to_table(d.search_people, chr(10)) name WHERE {Like("name", stems)})
            ),
            all_titles AS MATERIALIZED (SELECT media_id, title FROM {titles}),
            -- Każde wpisane słowo i podobne do niego słowa z tytułów. Porównujemy różne słowa, a nie każdy tytuł osobno.
            alternatives AS MATERIALIZED (
                SELECT typed, coalesce(array_agg(word) FILTER (WHERE word IS NOT NULL), ARRAY[]::text[]) AS words FROM unnest({single}) typed
                LEFT JOIN (SELECT DISTINCT unnest(string_to_array(title, ' ')) AS word FROM all_titles) w
                    ON CASE WHEN length(typed) BETWEEN 4 AND 60 AND abs(length(word) - length(typed)) <= 2 THEN catalog.levenshtein_less_equal(word, typed, 2) <= 2 ELSE false END AND catalog.is_typo(word, typed)
                WHERE {nothing} AND NOT EXISTS (SELECT FROM inflected) GROUP BY typed
            ), similar_titles AS MATERIALIZED ({similar}),
            hits AS MATERIALIZED (
                SELECT media_id, 0 AS tier, place FROM exact UNION ALL SELECT media_id, 1, 3 FROM people
                UNION ALL SELECT media_id, tier, 3 FROM inflected UNION ALL SELECT media_id, tier, 3 FROM similar_titles UNION ALL SELECT media_id, tier, 3 FROM other
            ), matched AS MATERIALIZED (SELECT media_id, tier, place FROM hits UNION ALL SELECT media_id, tier, 3 FROM ({mixed}) mixed)
            """;
        // Dokładny tytuł, potem początek tytułu, początek słowa i reszta. Dalej miejsca z listy Places.
        string At(int tier) => In($"SELECT media_id FROM matched WHERE tier = {tier}");
        int[] tiers = [.. Enumerable.Range(1, Places.Length - 1).Where(tier => tier == 1 || everywhere)];
        var rank = $"""
            CASE {string.Concat(Enumerable.Range(0, 4).Select(place => $"WHEN {In($"SELECT media_id FROM matched WHERE tier = 0 AND place = {place}")} THEN {place} "))}
             {string.Concat(tiers.Select(tier => $"WHEN {At(tier)} THEN {tier + 3} "))} ELSE 99 END
            """;
        // Pierwsza osoba albo postać, której nazwa spełnia warunek.
        string Name(string field, string value, string condition) => $"""
            (SELECT {value} FROM catalog.searched_people d, jsonb_array_elements(CASE WHEN jsonb_typeof(d.people) = 'array' THEN d.people ELSE '[]' END) WITH ORDINALITY x(p, position)
             WHERE d.media_id = m.media_id AND {condition.Replace("{name}", $"(' ' || catalog.search_text(p->>'{field}'))")} ORDER BY position LIMIT 1)
            """;
        var person = $"coalesce({Name("name", "p->>'name'", IsPerson("{name}"))}, {Name("name", "p->>'name'", Like("{name}", stems))})";
        if (!everywhere) return (with, rank, $"LEFT JOIN LATERAL (SELECT 'person' AS kind, {person} AS text WHERE NOT {At(0)}) reason ON true");

        var language = "$2";
        var overview = $"""
            (SELECT overview FROM catalog.media_details d WHERE d.media_id = m.media_id AND ({string.Join(" OR ", textStems.Select(stem => $"d.search_overview LIKE {stem}"))}) ORDER BY language = {language} DESC, language LIMIT 1)
            """;
        // Tytuł odcinka tylko z widocznych plików albo z publicznej listy TVDB.
        var episode = $"""
            SELECT 'episode', e.title, e.season FROM (
                SELECT c.episode_title AS title, c.season_number AS season, c.episode_number AS number FROM {VisibleCopies} WHERE v.media_id = m.media_id AND {Like("c.search_episode", textStems)}
                UNION ALL SELECT CASE WHEN {language} = 'en' THEN coalesce(title_en, title_pl) ELSE coalesce(title_pl, title_en) END, season_number, episode_number
                    FROM catalog.known_episodes k WHERE k.media_id = m.media_id AND {Like("k.search_titles", textStems)}
            ) e WHERE {At(4)} ORDER BY 3, number LIMIT 1
            """;
        var reason = $"""
            LEFT JOIN LATERAL (
                SELECT * FROM (
                    (SELECT NULL::text AS kind, NULL::text AS text, NULL::int AS season WHERE {At(0)}) UNION ALL
                    (SELECT 'person', {person}, NULL WHERE {At(1)}) UNION ALL
                    (SELECT 'character', {Name("character", "p->>'character' || ' (' || (p->>'name') || ')'", Like("{name}", textStems))}, NULL WHERE {At(2)}) UNION ALL
                    (SELECT 'collection', (SELECT name FROM catalog.collections c WHERE c.media_id = m.media_id), NULL WHERE {At(3)}) UNION ALL
                    ({episode}) UNION ALL
                    (SELECT 'overview', {overview}, NULL WHERE {At(5)}) UNION ALL
                    (SELECT 'id', {whole}, NULL WHERE {At(6)}) UNION ALL
                    (SELECT 'mixed', coalesce({Name("name", "p->>'name'", "(" + string.Join(" OR ", textStems.Select(stem => "{name} LIKE " + stem)) + ")")}, {overview}), NULL WHERE {At(7)})
                ) all_reasons LIMIT 1
            ) reason ON true
            """;
        return (with, rank, reason);
    }

    /// <summary>Fragment długiego opisu wokół pierwszego pasującego słowa.</summary>
    public static string? Excerpt(string? text, string typed)
    {
        const int before = 40, length = 140;
        if (text is null || text.Length <= length) return text;
        string[] stems = [.. WordPattern().Matches(Words.Simplify(typed)).Select(match => match.Value).Where(word => !Words.Default.Ignored.Contains(word)).Select(word => Words.Default.Stem(word, 4))];
        var place = WordPattern().Matches(text).FirstOrDefault(match => Words.Simplify(match.Value) is var word && stems.Any(stem => word.StartsWith(stem, StringComparison.Ordinal)))?.Index ?? 0;
        var start = place <= before ? 0 : text.IndexOf(' ', place - before) is var space && space >= 0 && space < place ? space + 1 : place;
        var end = start + length >= text.Length ? text.Length : text.LastIndexOf(' ', start + length) is var last && last > place ? last : start + length;
        // Połowa znaku spoza podstawowego zakresu byłaby błędnym tekstem.
        if (end < text.Length && char.IsLowSurrogate(text[end])) end--;
        return $"{(start > 0 ? "… " : "")}{text[start..end]}{(end < text.Length ? " …" : "")}";
    }

    [GeneratedRegex(@"[\p{L}\p{M}\p{N}'’]+")]
    private static partial Regex WordPattern();

    /// <summary>Który filtr zdjąć, żeby coś było, i ile tytułów to da. Pytane tylko przy pustym wyniku.</summary>
    public async Task<object> RescueAsync(Guid viewer, MovieFilter filter, CancellationToken cancellationToken)
    {
        async Task<int> CountAsync(MovieFilter wanted)
        {
            var conditions = await ConditionsAsync(viewer, wanted, null, cancellationToken);
            return (await database.QueryAsync($"{(conditions.With == "" ? "" : "WITH " + conditions.With)} SELECT count(*)::int FROM catalog.media m WHERE {conditions.Everything}",
                row => row.GetInt32(0), cancellationToken, [.. conditions.Parameters])).Single();
        }

        List<(string[] Names, int Count)> found = [];
        foreach (var (names, without) in filter.WithoutEach()) found.Add((names, await CountAsync(without)));
        return new
        {
            remove = found.Where(item => item.Count > 0).OrderByDescending(item => item.Count).Take(5).Select(item => new { names = item.Names, count = item.Count }),
            similar = await SimilarAsync(viewer, filter.Q, filter.Lang, cancellationToken),
        };
    }

    /// <summary>Tytuły z choć jednym podobnym słowem, od tych z największą liczbą.</summary>
    private async Task<List<Suggestion>> SimilarAsync(Guid viewer, string? typed, string? lang, CancellationToken cancellationToken) => string.IsNullOrWhiteSpace(typed) ? [] : await database.QueryAsync(
        $"""
        WITH typed AS (SELECT DISTINCT word FROM unnest(string_to_array(catalog.search_text($1), ' ')) word WHERE length(word) >= 3),
        titles AS (
            SELECT media_id, search_title AS title FROM catalog.searched_titles
        ), alike AS MATERIALIZED (
            SELECT t.word AS typed, w.word, CASE WHEN w.word = t.word THEN 3 WHEN w.word LIKE t.word || '%' THEN 2 ELSE 1 END AS score
            FROM typed t JOIN (SELECT DISTINCT unnest(string_to_array(title, ' ')) AS word FROM titles) w
                ON w.word LIKE t.word || '%' OR abs(length(w.word) - length(t.word)) <= 2 AND catalog.is_typo(w.word, t.word)
        ), best AS (
            SELECT media_id, sum(score) AS score FROM (
                SELECT t.media_id, a.typed, max(a.score) AS score FROM (SELECT media_id, unnest(string_to_array(title, ' ')) AS word FROM titles) t JOIN alike a USING (word) GROUP BY 1, 2
            ) s GROUP BY media_id ORDER BY 2 DESC, 1 LIMIT 6
        )
        SELECT m.media_id, m.type, t.title, m.year, {Cover} FROM best JOIN catalog.media m USING (media_id) {BestTitle("$3", "$2")} ORDER BY best.score DESC, t.title
        """, row => new Suggestion(row.GetGuid(0), row.GetString(1), row.GetString(2), row.Nullable<int?>(3), row.Nullable<string>(4), null), cancellationToken, typed, lang ?? "", viewer);
}

/// <summary>ID tytułu wpisane wprost albo jako link do IMDb, TMDB lub TVDB.</summary>
public static partial class TitleId
{
    public static (string Provider, string Value)? Find(string text)
    {
        if (Imdb().Match(text) is { Success: true } imdb) return ("imdb", imdb.Value.ToLowerInvariant());
        if (Link().Match(text) is { Success: true } link) return (link.Groups[1].Value.StartsWith("themoviedb", StringComparison.OrdinalIgnoreCase) ? "tmdb" : "tvdb", link.Groups[2].Value);
        return Named().Match(text) is { Success: true } named ? (named.Groups[1].Value.ToLowerInvariant(), named.Groups[2].Value) : null;
    }

    /// <summary>Link do TVDB ma zwykle nazwę zamiast numeru, więc szukamy tej nazwy.</summary>
    public static string? Slug(string text) => SlugLink().Match(text) is { Success: true } link ? link.Groups[1].Value.Replace('-', ' ') : null;

    [GeneratedRegex(@"(?<![\p{L}\p{N}])tt[0-9]{5,10}(?![\p{L}\p{N}])", RegexOptions.IgnoreCase)]
    private static partial Regex Imdb();

    [GeneratedRegex(@"(themoviedb\.org/(?:[a-z-]+/)?(?:movie|tv)/|thetvdb\.com/(?:dereferrer/(?:series|movie)/|\S*[?&](?:series)?id=))([0-9]{1,10})", RegexOptions.IgnoreCase)]
    private static partial Regex Link();

    [GeneratedRegex(@"^\s*(tmdb|tvdb)\s*(?:id)?\s*[:#]?\s*([0-9]{1,10})\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Named();

    [GeneratedRegex(@"thetvdb\.com/(?:series|movies)/([a-z0-9-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex SlugLink();
}
