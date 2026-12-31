using Filmodex.Api.Http;
using Filmodex.Api.Movies;
using Filmodex.Api.Personal;
using Filmodex.Api.Suggestions;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Together;

/// <param name="GroupId">Null: kilku znajomych bez grupy.</param>
/// <param name="People">Kto ogląda oprócz pytającego.</param>
public sealed record ChoiceRequest(Guid? GroupId, Guid[]? People, string? Lang, string? Type, string[]? Genres, int? From, int? To, int? Runtime, string[]? Qualities);

/// <summary>
/// „Co obejrzymy razem”. Wynik zależy tylko od wspólnych serwerów i od danych osób, które zgodziły się na to wobec pytającego.
/// Historii pozostałych nie czytamy z bazy, więc nie ma czego zdradzić: ani brakiem tytułu, ani kolejnością, ani powodem.
/// Wyniku nigdzie nie zapisujemy.
/// </summary>
public sealed class GroupChoice(
    [FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database, [FromKeyedServices(DbRole.Search)] NpgsqlDataSource catalogs, AccountLinks accounts,
    TasteCatalogSource source, MovieSearch search, TileMarks marks, TimeProvider time)
{
    private const int Count = 48, MaxPeople = 30, FewEpisodes = 3;

    public async Task<(object? Result, ApiError? Error)> FindAsync(Guid viewer, ChoiceRequest request, CancellationToken cancellationToken)
    {
        Guid[] others = [.. (request.People ?? []).Where(person => person != viewer).Distinct()];
        if (others.Length is 0 or >= MaxPeople) return (null, new ApiError(422, "invalid_people", "Wybierz co najmniej jedną osobę.", "people"));
        var (people, error) = await PeopleAsync(viewer, request.GroupId, others, cancellationToken);
        if (error is not null) return (null, error);
        var names = await accounts.NamesAsync(others, false, cancellationToken);
        if (names.Count < others.Length) return (null, Friends.Nobody);
        // Nie mówimy dlaczego, bo powodem może być tylko brak zgody.
        var unknown = people!.Where(person => !person.Shares).Select(person => names[person.Id]).Order(StringComparer.CurrentCultureIgnoreCase).ToList();

        var libraries = await catalogs.QueryAsync(
            """
            SELECT l.instance_id, l.library_id FROM availability.libraries l WHERE l.instance_id IN (
                SELECT a.instance_id FROM availability.user_assignments a JOIN availability.instances i USING (instance_id)
                WHERE a.user_id = ANY ($1) AND i.is_active AND i.access_mode = 'assigned' GROUP BY a.instance_id HAVING count(DISTINCT a.user_id) = cardinality($1))
            """, row => (row.GetGuid(0), row.GetGuid(1)), cancellationToken, [(Guid[])[.. others, viewer]]);
        if (MovieFilter.ForGroup(request.Lang, request.Type ?? "movie", request.Genres ?? [], request.From, request.To, request.Runtime, request.Qualities ?? [], [.. libraries]) is not { } filter)
            return (null, new ApiError(422, "invalid_filter", "Nieprawidłowa wartość filtra."));
        // Pusta lista bibliotek znaczyłaby „wszystkie”.
        if (libraries.Count == 0) return (new { state = "no_server", unknown, titles = Array.Empty<object>() }, null);

        var catalog = source.GetAsync(cancellationToken);
        var allowed = search.MatchingAsync(viewer, filter, cancellationToken);
        var known = await ReadAsync([viewer, .. people!.Where(person => person.Shares).Select(person => person.Id)], cancellationToken);
        var picks = new GroupRanking(await catalog, known, viewer, time.GetUtcNow().UtcDateTime).Choose((await allowed).ToHashSet(), Count);

        Guid[] ids = [.. picks.Select(pick => pick.Title)];
        var movies = ids.Length == 0 ? [] : (await search.FindAsync(viewer, new MovieFilter(request.Lang), ids, cancellationToken, ids.Length)).Movies.Where(movie => !movie.IsHidden).ToDictionary(movie => movie.MediaId);
        var runtimes = (await catalogs.QueryAsync("SELECT media_id, runtime_minutes FROM catalog.media WHERE media_id = ANY ($1) AND runtime_minutes IS NOT NULL", row => (row.GetGuid(0), row.GetInt32(1)), cancellationToken, [ids])).ToDictionary();
        var mine = await marks.ReadAsync(viewer, ids, [], cancellationToken);
        return (new
        {
            state = "ready", unknown,
            titles = picks.Where(pick => movies.ContainsKey(pick.Title)).Select(pick => new
            {
                // Bez średniej społeczności: świeży głos przy tytule mówiłby, że właśnie ocenił go ktoś z wybranych.
                movie = MovieEndpoints.Tile(movies[pick.Title] with { Community = null }, mine),
                features = pick.Features.Select(Suggestions.Suggestions.Describe),
                wellRated = pick.WellRated,
                runtime = runtimes.TryGetValue(pick.Title, out var minutes) ? minutes : (int?)null,
            }),
        }, null);
    }

    /// <summary>Wybrane osoby i to, czy zgodziły się na użycie historii właśnie wobec pytającego. Wszystkie muszą być z tej grupy albo z jego znajomych.</summary>
    private async Task<(List<(Guid Id, bool Shares)>? People, ApiError? Error)> PeopleAsync(Guid viewer, Guid? groupId, Guid[] others, CancellationToken cancellationToken)
    {
        if (groupId is { } id && (await database.QueryAsync("SELECT 1 FROM user_data.group_members WHERE group_id = $1 AND user_id = $2", row => 1, cancellationToken, id, viewer)).Count == 0) return (null, Groups.NoGroup);
        var people = groupId is { } group
            ? await database.QueryAsync(
                """
                SELECT o.user_id, o.history_at IS NOT NULL AND o.history_at >= m.joined_at AND NOT user_data.apart(o.user_id, m.user_id)
                FROM user_data.group_members m JOIN user_data.group_members o USING (group_id) WHERE m.group_id = $1 AND m.user_id = $2 AND o.user_id = ANY ($3)
                """, row => (row.GetGuid(0), row.GetBoolean(1)), cancellationToken, group, viewer, others)
            : await database.QueryAsync("SELECT user_id, history_at IS NOT NULL FROM user_data.friends WHERE friend_id = $1 AND user_id = ANY ($2)", row => (row.GetGuid(0), row.GetBoolean(1)), cancellationToken, viewer, others);
        return people.Count == others.Length ? (people, null) : (null, Friends.Nobody);
    }

    /// <summary>
    /// Dane kilku osób jednym zapytaniem na rodzaj. Bez listy „Chcę obejrzeć” i próśb, bo tych nie widzi nikt poza właścicielem.
    /// Obejrzane, zaczęte, ocenione i „nie interesuje mnie” wypadają z wyniku. Kto wyłączył podpowiedzi, tego gustu nie liczymy.
    /// </summary>
    private async Task<List<Person>> ReadAsync(Guid[] people, CancellationToken cancellationToken)
    {
        var told = database.QueryAsync(
            """
            SELECT 'rated', user_id, media_id, updated_at, value::integer FROM user_data.ratings WHERE user_id = ANY ($1)
            UNION ALL SELECT kind, user_id, media_id, at, NULL FROM user_data.taste WHERE user_id = ANY ($1)
            UNION ALL SELECT DISTINCT 'favorite', user_id, media_id, NULL::timestamptz, NULL::integer FROM user_data.favorites WHERE user_id = ANY ($1)
            """, row => (Person: row.GetGuid(1), Signal: new Signal(row.GetGuid(2), row.GetString(0) switch { "rated" => SignalKind.Rated, "no" => SignalKind.NotInterested, "like" => SignalKind.Liked, _ => SignalKind.Favorite },
                row.Nullable<DateTime?>(3), row.Nullable<int?>(4))), cancellationToken, [people]);
        var off = database.QueryAsync("SELECT user_id FROM user_data.preferences WHERE user_id = ANY ($1) AND NOT suggestions", row => row.GetGuid(0), cancellationToken, [people]);
        var watched = await database.QueryAsync(
            """
            SELECT user_id, media_id, sum(amount)::integer, bool_or(whole), max(at) FROM (
                SELECT user_id, media_id, count(*) AS amount, bool_or(part = '') AS whole, max(played_at) AS at FROM user_data.watched WHERE user_id = ANY ($1) GROUP BY user_id, media_id
                UNION ALL SELECT user_id, media_id, 0, false, max(progress_at) FROM user_data.in_progress WHERE user_id = ANY ($1) GROUP BY user_id, media_id
            ) s GROUP BY user_id, media_id
            """, row => (Person: row.GetGuid(0), Title: row.GetGuid(1), Episodes: row.GetInt32(2), Whole: row.GetBoolean(3), At: row.Nullable<DateTime?>(4)), cancellationToken, [people]);
        var (signalsOf, watchedOf, silent) = ((await told).ToLookup(row => row.Person, row => row.Signal), watched.ToLookup(row => row.Person), await off);
        return [.. people.Select(person =>
        {
            var seen = watchedOf[person].ToDictionary(row => row.Title);
            var signals = signalsOf[person].Concat(seen.Values.Select(row => new Signal(row.Title, row.Whole || row.Episodes > FewEpisodes ? SignalKind.Watched : SignalKind.Started, row.At, Watched: row.Whole)))
                .GroupBy(signal => signal.Title).Select(same => same.MinBy(signal => signal.Kind)!).Select(signal => signal with { At = signal.At ?? (seen.TryGetValue(signal.Title, out var row) ? row.At : null) }).OrderBy(signal => signal.Title).ToArray();
            var leaving = signalsOf[person].Where(signal => signal.Kind is SignalKind.Rated or SignalKind.NotInterested).Select(signal => signal.Title).Concat(seen.Keys).ToHashSet();
            var finished = signalsOf[person].Where(signal => signal.Kind == SignalKind.Rated).Select(signal => signal.Title).Concat(seen.Values.Where(row => row.Whole).Select(row => row.Title)).ToHashSet();
            return new Person(person, silent.Contains(person) ? [] : signals, leaving, finished, new HashSet<Guid>(), []);
        })];
    }
}
