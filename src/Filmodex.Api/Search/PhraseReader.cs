using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Search;

/// <summary>Czyta frazę z pomocą katalogu: co jest tytułem albo nazwiskiem i jakie gatunki, kraje oraz serwisy zna portal.</summary>
public sealed class PhraseReader([FromKeyedServices(DbRole.Search)] NpgsqlDataSource database, TimeProvider time)
{
    private readonly SemaphoreSlim _turn = new(1);
    private (Known Value, long At)? _known;

    public async Task<Phrase.Reading> ReadAsync(string text, CancellationToken cancellationToken)
    {
        var phrase = new Phrase(text, Words.Default, await KnownAsync(cancellationToken), time.GetUtcNow().Year);
        var typos = phrase.Typos();
        if (typos.Length > 0) phrase.Correct(typos.Except(await StartingAsync(typos, cancellationToken)));
        var (titles, parts) = phrase.Candidates();
        if (titles.Length == 0) return phrase.Read(new HashSet<string>(), new HashSet<string>());
        var exact = await database.QueryAsync(
            """
            WITH typed AS MATERIALIZED (SELECT raw, catalog.search_text(raw) AS simple FROM unnest($1::text[]) raw)
            SELECT raw FROM typed WHERE simple <> '' AND simple IN (
                SELECT search_title FROM catalog.searched_titles WHERE search_title = ANY (ARRAY(SELECT simple FROM typed)))
            """, row => row.GetString(0), cancellationToken, [titles]);
        return phrase.Read(exact.ToHashSet(), (await StartingAsync(parts, cancellationToken)).ToHashSet());
    }

    /// <summary>Które z tekstów są w jakimś tytule albo nazwisku, licząc od początku słowa. Koniec może być niedopisany.</summary>
    private async Task<List<string>> StartingAsync(string[] texts, CancellationToken cancellationToken)
    {
        List<string> found = [];
        foreach (var text in texts)
        {
            // Osobno, bo tylko ze stałym wzorcem baza używa indeksu.
            var simple = (await database.QueryAsync("SELECT catalog.search_text($1)", row => row.GetString(0), cancellationToken, text)).Single();
            if (simple == "") continue;
            if ((await database.QueryAsync(
                """
                SELECT EXISTS (SELECT FROM catalog.searched_titles t WHERE t.search_title LIKE $1 AND ' ' || t.search_title LIKE $2)
                    OR EXISTS (SELECT FROM catalog.searched_people d JOIN catalog.media m USING (media_id) WHERE m.hidden_at IS NULL AND d.search_people LIKE $2)
                """, row => row.GetBoolean(0), cancellationToken, $"%{simple}%", $"% {simple}%")).Single()) found.Add(text);
        }

        return found;
    }

    /// <summary>Nazwy z danych portalu, pamiętane przez minutę.</summary>
    private async Task<Known> KnownAsync(CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken);
        try
        {
            if (_known is { } known && Environment.TickCount64 - known.At < 60_000) return known.Value;
            var genres = await database.QueryAsync(
                """
                SELECT DISTINCT catalog.search_text(g.name), g.key FROM catalog.media_details d
                CROSS JOIN LATERAL unnest(d.genre_keys, ARRAY(SELECT jsonb_array_elements_text(d.genres))) g(key, name)
                WHERE d.genre_keys IS NOT NULL AND g.key IS NOT NULL AND length(catalog.search_text(g.name)) > 2
                """, row => (row.GetString(0), row.GetString(1)), cancellationToken);
            var countries = await database.QueryAsync("SELECT DISTINCT unnest(country_codes) FROM catalog.media", row => row.GetString(0), cancellationToken);
            var services = await database.QueryAsync(
                "SELECT DISTINCT catalog.search_text(o.name), o.name FROM catalog.vod_offers o JOIN catalog.vod USING (media_id) WHERE vod.status = 'available' AND catalog.search_text(o.name) <> ''",
                row => (row.GetString(0), row.GetString(1)), cancellationToken);
            var hasWorks = (await database.QueryAsync("SELECT EXISTS (SELECT FROM catalog.known_works)", row => row.GetBoolean(0), cancellationToken)).Single();
            var value = new Known([.. genres], CountryNames.For(countries), [.. services], hasWorks);
            _known = (value, Environment.TickCount64);
            return value;
        }
        finally
        {
            _turn.Release();
        }
    }
}
