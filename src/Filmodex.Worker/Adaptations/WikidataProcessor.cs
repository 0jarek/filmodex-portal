using System.Text.Json;
using Filmodex.Data;
using Filmodex.Worker.Ratings;
using Filmodex.Worker.Vod;
using Npgsql;

namespace Filmodex.Worker.Adaptations;

/// <summary>
/// Kolekcje „na podstawie tego samego”. Najpierw pyta, na podstawie czego są tytuły z katalogu, a potem, co jeszcze powstało na podstawie tych dzieł.
/// Jedno pytanie obejmuje wiele tytułów. Każde wraca po mniej więcej 60 dniach. Nic nie rusza, dopóki główny administrator nie włączy źródła.
/// </summary>
public sealed class WikidataProcessor(NpgsqlDataSource catalog, WikidataClient client, TmdbLimiter limiter, SourceState state, ILogger<WikidataProcessor> logger)
{
    private const int TitlesAtOnce = 100, WorksAtOnce = 10;

    /// <summary>Tyle tytułów ma najwyżej jedna kolekcja. Dłuższa nic już nie mówi, więc jej nie pokazujemy.</summary>
    public const int MaxTitles = 500;

    public TimeSpan PlanEvery { get; init; } = TimeSpan.FromMinutes(1);
    private long _planned;

    /// <returns>False, gdy teraz nie ma o co pytać.</returns>
    public async Task<bool> ProcessNextAsync(CancellationToken cancellationToken)
    {
        if (!await state.MayAskAsync(cancellationToken)) return false;
        if (_planned == 0 || Environment.TickCount64 - _planned >= PlanEvery.TotalMilliseconds)
        {
            await catalog.ExecuteAsync(
                """
                INSERT INTO catalog.wikidata_checks AS c (media_id, lookup)
                SELECT e.media_id, string_agg(e.provider || ':' || e.value, ' ' ORDER BY e.provider) FROM catalog.external_ids e JOIN catalog.media m USING (media_id)
                WHERE m.hidden_at IS NULL AND m.added_by IS DISTINCT FROM 'work' AND (e.provider = 'tmdb' AND e.value ~ '^[1-9][0-9]{0,8}$' OR e.provider = 'imdb' AND e.value ~ '^tt[0-9]{7,10}$') GROUP BY e.media_id
                ON CONFLICT (media_id) DO UPDATE SET lookup = excluded.lookup, next_check_at = now(), attempts = 0 WHERE c.lookup <> excluded.lookup
                """, cancellationToken);
            // Dzieła, które czekały, aż TMDB opisze tytuł z katalogu i jego kolekcję.
            await AddRelatedAsync(cancellationToken);
            _planned = Environment.TickCount64;
        }

        return await WorksAsync(cancellationToken) ?? await TitlesAsync(cancellationToken) ?? false;
    }

    private Task<Asked> AskAsync(Func<SourceTurn, Task> fetch, CancellationToken cancellationToken) =>
        new SourceGate(null, limiter, state, "wikidata", TmdbLimiter.Wikidata, logger).AskAsync((_, turn) => fetch(turn), null, cancellationToken);

    /// <summary>
    /// Zajmuje paczkę na 5 minut, więc po restarcie wróci sama. To, co już raz zawiodło, idzie na końcu i pojedynczo,
    /// żeby jedno za trudne pytanie nie blokowało reszty.
    /// </summary>
    private Task<List<T>> ClaimAsync<T>(string table, string id, string value, int size, Func<System.Data.Common.DbDataReader, T> read, CancellationToken cancellationToken) => catalog.QueryAsync(
        $"""
        WITH due AS (SELECT {id}, attempts, row_number() OVER (ORDER BY attempts, next_check_at, {id}) AS place FROM catalog.{table} WHERE next_check_at <= now())
        UPDATE catalog.{table} t SET next_check_at = now() + interval '5 minutes' FROM due
        WHERE due.{id} = t.{id} AND due.place <= CASE WHEN (SELECT attempts FROM due WHERE place = 1) > 0 THEN 1 ELSE {size} END AND (due.attempts = 0 OR due.place = 1)
        RETURNING t.{id}, {value}
        """, read, cancellationToken);

    /// <summary>Usługa nie odpowiedziała albo stoi. Po kilku nieudanych próbach dajemy spokój na dobę.</summary>
    private Task ReleaseAsync<T>(string table, string id, Asked asked, T[] ids, CancellationToken cancellationToken) => catalog.ExecuteAsync(asked == Asked.Unavailable
        ? $"UPDATE catalog.{table} SET attempts = attempts + 1, next_check_at = now() + CASE WHEN attempts >= 4 THEN interval '1 day' ELSE interval '0' END WHERE {id} = ANY ($1)"
        : $"UPDATE catalog.{table} SET next_check_at = now() WHERE {id} = ANY ($1)", cancellationToken, ids);

    /// <returns>Null, gdy żaden tytuł nie czeka.</returns>
    private async Task<bool?> TitlesAsync(CancellationToken cancellationToken)
    {
        var titles = await ClaimAsync("wikidata_checks", "media_id", "lookup, (SELECT type FROM catalog.media m WHERE m.media_id = t.media_id)", TitlesAtOnce,
            row => (Id: row.GetGuid(0), Lookup: row.GetString(1), Type: row.GetString(2)), cancellationToken);
        if (titles.Count == 0) return null;
        TitleNumber[] numbers = [.. titles.SelectMany(title => title.Lookup.Split(' ').Select(number => number.Split(':') is ["tmdb", var tmdb]
            ? new TitleNumber(title.Type == "series" ? "tv" : "tmdb", tmdb) : new TitleNumber("imdb", number.Split(':')[^1]))).Distinct()];
        List<(TitleNumber, string Item, string Work)>? found = null;
        var asked = await AskAsync(async turn => found = await client.BasesAsync(numbers, turn, cancellationToken), cancellationToken);
        Guid[] ids = [.. titles.Select(title => title.Id)];
        // Uciętą odpowiedź traktujemy jak nieudaną: następnym razem tytuły pójdą pojedynczo.
        if (asked == Asked.Done && found is null) asked = Asked.Unavailable;
        if (asked != Asked.Done)
        {
            await ReleaseAsync("wikidata_checks", "media_id", asked, ids, cancellationToken);
            return false;
        }

        await using var connection = await catalog.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Dzieło, które już znamy, sprawdzamy wcześniej, gdy na jego liście brakuje tego tytułu.
        await transaction.ExecuteAsync(
            """
            INSERT INTO catalog.works AS w (wikidata) SELECT DISTINCT work FROM unnest($1::text[], $2::text[]) AS n (work, item) ORDER BY work
            ON CONFLICT (wikidata) DO UPDATE SET next_check_at = least(w.next_check_at, now()) WHERE w.checked_at < now() - interval '1 day' AND EXISTS (
                SELECT FROM unnest($1::text[], $2::text[]) AS n (work, item) WHERE n.work = w.wikidata
                    AND NOT EXISTS (SELECT FROM catalog.work_sources s JOIN catalog.work_items i USING (item_id) WHERE s.work_id = w.work_id AND i.wikidata = n.item))
            """, cancellationToken, found!.Select(row => row.Work).ToArray(), found!.Select(row => row.Item).ToArray());
        await transaction.ExecuteAsync(
            "UPDATE catalog.wikidata_checks SET checked_at = now(), attempts = 0, next_check_at = now() + interval '55 days' + random() * interval '10 days' WHERE media_id = ANY ($1)", cancellationToken, ids);
        await transaction.CommitAsync(cancellationToken);
        await AddRelatedAsync(cancellationToken);
        return true;
    }

    /// <summary>Brakujące tytuły dzieł, które otwiera coś z katalogu. Resztę, na przykład po zmianie moderatora, dodają cogodzinne porządki.</summary>
    private Task AddRelatedAsync(CancellationToken cancellationToken) => catalog.ExecuteAsync("SELECT catalog.add_related()", cancellationToken);

    /// <returns>Null, gdy żadne dzieło nie czeka.</returns>
    private async Task<bool?> WorksAsync(CancellationToken cancellationToken)
    {
        var works = await ClaimAsync("works", "work_id", "wikidata", WorksAtOnce, row => (Id: row.GetInt32(0), Wikidata: row.Nullable<string>(1)), cancellationToken);
        if (works.Count == 0) return null;
        // Dzieła dodanego przez moderatora nie ma w Wikidacie.
        int[] own = [.. works.Where(work => work.Wikidata is null).Select(work => work.Id)];
        await catalog.ExecuteAsync("UPDATE catalog.works SET next_check_at = NULL WHERE work_id = ANY ($1)", cancellationToken, own);
        works.RemoveAll(work => work.Wikidata is null);
        if (works.Count == 0) return true;

        Dictionary<string, Work> known = [];
        ILookup<string, WorkItem>? made = null;
        var isCut = false;
        var asked = await AskAsync(async turn =>
        {
            known = (await client.DescribeAsync([.. works.Select(work => work.Wikidata!)], turn, cancellationToken)).DistinctBy(work => work.Wikidata).ToDictionary(work => work.Wikidata);
            // O rzeczy zbyt szerokie albo inne niż książka, sztuka, komiks, film i serial dalej nie pytamy.
            string[] wanted = [.. known.Values.Where(work => work.Kind is not null).Select(work => work.Wikidata)];
            var rows = wanted.Length == 0 ? [] : await client.MadeFromAsync(wanted, turn, cancellationToken);
            isCut = rows is null;
            made = (rows ?? []).ToLookup(row => row.Work, row => row.Item);
        }, cancellationToken);
        int[] ids = [.. works.Select(work => work.Id)];
        // Odpowiedź ucięta przy kilku dziełach nic nie mówi o żadnym z nich. Pytamy o nie jeszcze raz, każde osobno.
        if (asked == Asked.Done && isCut && works.Count > 1) asked = Asked.Unavailable;
        if (asked != Asked.Done)
        {
            await ReleaseAsync("works", "work_id", asked, ids, cancellationToken);
            return false;
        }

        foreach (var (id, wikidata) in works)
        {
            var work = known.GetValueOrDefault(wikidata!);
            List<WorkItem> items = [.. made![wikidata!].Where(item => item.Wikidata != wikidata).DistinctBy(item => item.Wikidata)];
            if (work?.Own is { } original && items.Count > 0) items.Add(original);
            var cut = isCut || items.Count > MaxTitles;
            // Dzieło usunięte albo połączone z innym. Jego tytuły pytamy od nowa, bo mogą już wskazywać to drugie.
            if (work is null)
                await catalog.ExecuteAsync(
                    """
                    UPDATE catalog.wikidata_checks SET next_check_at = now() WHERE media_id IN (
                        SELECT m.media_id FROM catalog.work_sources s JOIN catalog.work_media m USING (item_id) WHERE s.work_id = $1)
                    """, cancellationToken, id);
            await catalog.ExecuteAsync("SELECT catalog.save_work($1, $2::jsonb, $3::jsonb, $4)", cancellationToken, id,
                JsonSerializer.Serialize(new { kind = work?.Kind, titlePl = work?.TitlePl, titleEn = work?.TitleEn, authorPl = work?.AuthorPl, authorEn = work?.AuthorEn, year = work?.Year }),
                JsonSerializer.Serialize(cut ? [] : items, JsonSerializerOptions.Web), cut);
        }

        await AddRelatedAsync(cancellationToken);
        return true;
    }
}

/// <summary>Osobna pętla, żeby kłopot z Wikidatą nie wstrzymał niczego innego.</summary>
public sealed class WikidataWorker(WikidataProcessor processor, ILogger<WikidataWorker> logger) : RatingWorker(processor.ProcessNextAsync, TimeSpan.FromSeconds(10), logger);
