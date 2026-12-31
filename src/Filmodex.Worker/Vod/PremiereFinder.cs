using Filmodex.Data;
using Npgsql;

namespace Filmodex.Worker.Vod;

/// <summary>
/// Szuka w TMDB nadchodzących premier. Najpierw listy zapowiedzi na każdy miesiąc, a potem po jednym pytaniu o każdy znaleziony tytuł,
/// bo z samej listy nie wiadomo, czy to premiera, wznowienie, czy VOD po kinie. Do katalogu trafiają tylko premiery, w granicach limitu.
/// Korzysta z tego samego klucza i limitu tempa co reszta pytań do TMDB, a w pętli jest ostatnie.
/// </summary>
public sealed class PremiereFinder(
    NpgsqlDataSource catalog, SourceKey keys, TmdbClient tmdb, TmdbLimiter limiter, SourceState state, ILogger<PremiereFinder> logger)
{
    private readonly SourceGate _gate = new(keys, limiter, state, SourceTables.Tmdb.Service, TmdbLimiter.Api, logger);
    private long _planned, _idle;

    /// <summary>Co ile sprawdzać ustawienia oraz, gdy nic nie czeka, listę znalezionych tytułów.</summary>
    public TimeSpan PlanEvery { get; init; } = TimeSpan.FromMinutes(1);

    /// <returns>False, gdy teraz nie ma o co pytać.</returns>
    public async Task<bool> ProcessNextAsync(CancellationToken cancellationToken)
    {
        if (!await state.MayAskAsync(cancellationToken)) return false;
        if (Passed(_planned))
        {
            await PlanAsync(cancellationToken);
            _planned = Environment.TickCount64;
        }

        if (!Passed(_idle)) return false;
        if ((await SearchAsync(cancellationToken) ?? await ProbeAsync(cancellationToken)) is { } asked) return asked;
        _idle = Environment.TickCount64;
        return false;
    }

    private bool Passed(long since) => since == 0 || Environment.TickCount64 - since >= PlanEvery.TotalMilliseconds;

    /// <summary>Jeden wiersz na każde pytanie i miesiąc. Po zmianie ustawień niepotrzebne znikają, a nowe czekają na swoją kolej.</summary>
    private Task PlanAsync(CancellationToken cancellationToken) => catalog.ExecuteAsync("SELECT catalog.plan_searches()", cancellationToken);

    /// <summary>Null, gdy żadna lista nie czeka. Próba od razu przesuwa termin, więc po awarii workera nic nie zawiśnie.</summary>
    private async Task<bool?> SearchAsync(CancellationToken cancellationToken)
    {
        var taken = await catalog.QueryAsync(
            """
            WITH taken AS (
                UPDATE catalog.premiere_searches SET attempts = attempts + 1, next_at = now() + least(interval '1 day', interval '10 minutes' * power(3, least(attempts, 10)))
                WHERE (search, month) = (SELECT search, month FROM catalog.premiere_searches WHERE next_at <= now() ORDER BY month, search LIMIT 1 FOR UPDATE SKIP LOCKED)
                RETURNING search, month
            )
            SELECT t.search, greatest(t.month, current_date), least((t.month + interval '1 month')::date - 1, (current_date + make_interval(months => s.months))::date), t.month, s.movie_limit, s.series_limit
            FROM taken t CROSS JOIN catalog.premiere_settings s
            """, row => (Search: row.GetString(0), From: row.GetFieldValue<DateOnly>(1), To: row.GetFieldValue<DateOnly>(2), Month: row.GetFieldValue<DateOnly>(3), Movies: row.GetInt32(4), Series: row.GetInt32(5)), cancellationToken);
        if (taken is not [var next]) return null;

        var (query, isSeries) = Query(next.Search, next.From, next.To);
        var asked = await _gate.AskAsync(async (key, turn) =>
        {
            // Bez listy zostaje poprzednia, a kolejna próba jest coraz później.
            if (await tmdb.DiscoverAsync(query, PremierePlan.Pages(isSeries ? next.Series : next.Movies), keys.Open(key), turn, cancellationToken) is { } found)
                await SaveListAsync(next.Search, next.Month, isSeries, found, cancellationToken);
            else logger.LogWarning("TMDB nie podało listy premier {Search}", next.Search);
        }, null, cancellationToken);
        if (asked is Asked.Paused or Asked.Stopped)
            await catalog.ExecuteAsync("UPDATE catalog.premiere_searches SET attempts = greatest(0, attempts - 1), next_at = now() WHERE search = $1 AND month = $2", cancellationToken, next.Search, next.Month);
        return asked == Asked.Done;
    }

    private static (string Query, bool IsSeries) Query(string search, DateOnly from, DateOnly to)
    {
        var parts = search.Split(':');
        string Between(string field) => $"{field}.gte={from:yyyy-MM-dd}&{field}.lte={to:yyyy-MM-dd}";
        return parts[0] switch
        {
            // Data najwcześniejszego wydania gdziekolwiek.
            "world" => ($"discover/movie?include_video=false&{Between("primary_release_date")}", false),
            "cinema" => ($"discover/movie?include_video=false&region={parts[1]}&with_release_type=2%7C3&{Between("release_date")}", false),
            "digital" => ($"discover/movie?include_video=false&region={parts[1]}&with_release_type=4&{Between("release_date")}", false),
            // Seriale, które mają wtedy odcinki, czyli także nowe sezony.
            "air" => ($"discover/tv?with_networks={parts[1]}&{Between("air_date")}", true),
            _ => ($"discover/tv?with_networks={parts[1]}&{Between("first_air_date")}", true),
        };
    }

    private async Task SaveListAsync(string search, DateOnly month, bool isSeries, IReadOnlyList<Found> found, CancellationToken cancellationToken)
    {
        await using var connection = await catalog.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Najbliższy miesiąc codziennie, dalsze co tydzień. Losowa godzina, żeby listy nie wracały razem.
        var kept = await transaction.QueryAsync(
            """
            UPDATE catalog.premiere_searches SET attempts = 0, checked_at = now(),
                next_at = now() + CASE WHEN month <= current_date + $3::integer THEN interval '22 hours' + random() * interval '4 hours' ELSE interval '6 days' + random() * interval '2 days' END
            WHERE search = $1 AND month = $2 RETURNING true
            """, row => true, cancellationToken, search, month, PremierePlan.DailyWithin);
        // W czasie pytania ktoś mógł zmienić ustawienia.
        if (kept.Count == 0) return;
        await transaction.ExecuteAsync("DELETE FROM catalog.found_titles WHERE search = $1 AND month = $2", cancellationToken, search, month);
        var type = isSeries ? "series" : "movie";
        await transaction.ExecuteAsync("INSERT INTO catalog.found_titles (search, month, type, tmdb_id, day, popularity) SELECT $1, $2, $3, * FROM unnest($4::int[], $5::date[], $6::float8[])", cancellationToken,
            search, month, type, found.Select(title => title.TmdbId).ToArray(), found.Select(title => title.Day).ToArray(), found.Select(title => title.Popularity).ToArray());
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task<bool?> ProbeAsync(CancellationToken cancellationToken)
    {
        var taken = await catalog.QueryAsync(
            """
            INSERT INTO catalog.probes AS p (type, tmdb_id, day, popularity, attempts, next_at) SELECT type, tmdb_id, day, popularity, 1, now() + interval '10 minutes' FROM catalog.next_probe()
            ON CONFLICT (type, tmdb_id) DO UPDATE SET day = excluded.day, popularity = excluded.popularity, attempts = p.attempts + 1, next_at = now() + least(interval '1 day', interval '10 minutes' * power(3, least(p.attempts, 10)))
            RETURNING type, tmdb_id, popularity
            """, row => (Type: row.GetString(0), TmdbId: row.GetInt32(1), Popularity: row.GetDouble(2)), cancellationToken);
        if (taken is not [var (type, tmdbId, popularity)]) return null;

        var stale = false;
        var asked = await _gate.AskAsync(async (key, turn) =>
        {
            var country = await CountryAsync(cancellationToken);
            var title = await tmdb.FindAsync(type == "series" ? $"tv:tmdb:{tmdbId}" : $"tmdb:{tmdbId}", country, keys.Open(key), turn, cancellationToken, texts: true);
            stale = !await DecideAsync(type, tmdbId, popularity, country, title, cancellationToken);
        }, null, cancellationToken);
        if (stale || asked is Asked.Paused or Asked.Stopped)
            await catalog.ExecuteAsync("UPDATE catalog.probes SET attempts = greatest(0, attempts - 1), next_at = now() WHERE type = $1 AND tmdb_id = $2", cancellationToken, type, tmdbId);
        return asked == Asked.Done;
    }

    private async Task<string> CountryAsync(CancellationToken cancellationToken) => (await catalog.QueryAsync("SELECT country FROM catalog.vod_settings", row => row.GetString(0), cancellationToken)).Single();

    /// <summary>
    /// Decyzja, usunięcie słabszego tytułu, dodanie nowego i jego daty to jedna transakcja. Przerwana w połowie zostawiłaby tytuł bez daty,
    /// którego limit miesiąca nie liczy.
    /// </summary>
    /// <param name="country">Kraj, o którego ofertę pytaliśmy.</param>
    /// <returns>False, gdy w czasie pytania zmienił się kraj. Nic wtedy nie zapisujemy i pytamy od nowa.</returns>
    private async Task<bool> DecideAsync(string type, int tmdbId, double popularity, string country, VodResult title, CancellationToken cancellationToken)
    {
        await using var connection = await catalog.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await transaction.ExecuteAsync(CatalogRules.Lock, cancellationToken);
        if ((await transaction.QueryAsync("SELECT country = $1 FROM catalog.vod_settings", row => row.GetBoolean(0), cancellationToken, country)).Single() == false) return false;
        // Film: pierwszy raz na świecie albo w wybranym kraju. Serial: pierwszy dzień nowego sezonu.
        var opens = !title.Found || title.Texts is null ? null : (await transaction.QueryAsync(
            """
            SELECT CASE $1 WHEN 'movie' THEN catalog.opens_at($2::jsonb, current_date, t.until) ELSE (SELECT min(d) FROM unnest($3::date[]) d WHERE d BETWEEN current_date AND t.until) END
            FROM (SELECT (current_date + make_interval(months => months))::date AS until FROM catalog.premiere_settings) t
            """, row => row.Nullable<DateOnly?>(0), cancellationToken, type, VodProcessor.ReleasesText(title),
            (title.Premieres ?? []).Where(premiere => premiere.Episode == 1).Select(premiere => premiere.Day).ToArray())).Single();
        Guid? added = null;
        if (opens is not null && title.Texts is { } texts)
            added = (await transaction.QueryAsync("SELECT catalog.accept_premiere($1, $2, $3, $4, $5, $6, $7, $8)", row => row.Nullable<Guid?>(0), cancellationToken,
                type, tmdbId, texts.ImdbId, texts.TitlePl, texts.TitleEn ?? texts.Original, texts.Released?.Year, opens, popularity)).Single();
        if (added is { } mediaId && !await VodProcessor.SaveNewAsync(transaction, mediaId, country, title, cancellationToken)) return false;
        // Serial może dostać nowy sezon, a tytuł bez miejsca w limicie poczekać tylko tydzień. Reszta raczej się nie zmieni.
        await transaction.ExecuteAsync(
            """
            UPDATE catalog.probes SET accepted = $3, media_id = $4, attempts = 0, next_at = now() + CASE WHEN $5 THEN interval '7 days' WHEN $1 = 'series' THEN interval '14 days' ELSE interval '28 days' END
            WHERE type = $1 AND tmdb_id = $2
            """, cancellationToken, type, tmdbId, added is not null, added, opens is not null && added is null);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
