using Filmodex.Api.Http;
using Filmodex.Api.Movies;
using Filmodex.Api.Personal;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Together;

/// <param name="People">Kto głosuje oprócz zaczynającego.</param>
/// <param name="Titles">Od 2 do 20 tytułów. Kolejność rozstrzyga remis.</param>
public sealed record VoteRequest(Guid GroupId, Guid[]? People, Guid[]? Titles, int Hours);

/// <summary>
/// Głosowanie w grupie. W trakcie każdy widzi tylko własne głosy i to, ile osób skończyło. Po zakończeniu zostają same sumy.
/// Głosowanie nie korzysta z niczyjej historii i nie mówi, że ktoś już coś widział.
/// </summary>
public sealed class Votes([FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database, AccountLinks accounts, MovieSearch search, TileMarks marks)
{
    private const int MinTitles = 2, MaxTitles = 20;
    private static readonly int[] Lengths = [1, 3, 24, 72];

    public static readonly ApiError NoVote = new(404, "unknown_vote", "Nie ma takiego głosowania.");
    private static readonly ApiError Ended = new(409, "vote_ended", "To głosowanie już się skończyło.");
    private static readonly ApiError Running = new(409, "vote_running", "W tej grupie trwa już głosowanie.");

    public async Task<(Guid? VoteId, ApiError? Error)> StartAsync(Guid viewer, VoteRequest request, CancellationToken cancellationToken)
    {
        Guid[] titles = [.. (request.Titles ?? []).Distinct()], people = [.. (request.People ?? []).Append(viewer).Distinct()];
        if (titles.Length is < MinTitles or > MaxTitles) return (null, new ApiError(422, "invalid_titles", "Wybierz od 2 do 20 tytułów.", "titles"));
        if (!Lengths.Contains(request.Hours)) return (null, new ApiError(422, "invalid_data", "Nieznany czas trwania.", "hours"));
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (!await Groups.LockAsync(transaction, request.GroupId, cancellationToken)) return (null, Groups.NoGroup);
        var members = await transaction.QueryAsync("SELECT user_id FROM user_data.group_members WHERE group_id = $1", row => row.GetGuid(0), cancellationToken, request.GroupId);
        if (!members.Contains(viewer)) return (null, Groups.NoGroup);
        if (people.Length < 2) return (null, new ApiError(422, "invalid_people", "Wybierz co najmniej jedną osobę.", "people"));
        if (people.Except(members).Any() || (await accounts.NamesAsync(people, false, cancellationToken)).Count < people.Length) return (null, Friends.Nobody);
        foreach (var title in titles)
            if (!await search.ExistsAsync(title, cancellationToken)) return (null, new ApiError(404, "not_found", "Nie ma takiego tytułu."));
        // Dopiero co minął czas poprzedniego.
        await transaction.ExecuteAsync("SELECT user_data.end_vote(vote_id) FROM user_data.votes WHERE group_id = $1 AND ended_at IS NULL AND ends_at <= now()", cancellationToken, request.GroupId);
        if ((await transaction.QueryAsync("SELECT EXISTS (SELECT FROM user_data.votes WHERE group_id = $1 AND ended_at IS NULL)", row => row.GetBoolean(0), cancellationToken, request.GroupId)).Single()) return (null, Running);
        var id = (await transaction.QueryAsync("INSERT INTO user_data.votes (group_id, started_by, ends_at) VALUES ($1, $2, now() + make_interval(hours => $3)) RETURNING vote_id",
            row => row.GetGuid(0), cancellationToken, request.GroupId, viewer, request.Hours)).Single();
        await transaction.ExecuteAsync("INSERT INTO user_data.vote_titles (vote_id, media_id, place) SELECT $1, t.id, t.place FROM unnest($2::uuid[]) WITH ORDINALITY t(id, place)", cancellationToken, id, titles);
        await transaction.ExecuteAsync("INSERT INTO user_data.vote_people (vote_id, user_id) SELECT $1, unnest($2::uuid[])", cancellationToken, id, people);
        await transaction.ExecuteAsync("SELECT user_data.notify_circle(person, 'vote_started', NULL, $1, $2, NULL) FROM unnest($3::uuid[]) person WHERE person <> $4", cancellationToken, request.GroupId, id, people, viewer);
        await transaction.CommitAsync(cancellationToken);
        return (id, null);
    }

    public async Task<object?> ReadAsync(Guid viewer, Guid voteId, string? lang, CancellationToken cancellationToken)
    {
        await database.ExecuteAsync("SELECT user_data.end_vote(vote_id) FROM user_data.votes WHERE vote_id = $1 AND ended_at IS NULL AND ends_at <= now()", cancellationToken, voteId);
        // Jedno zapytanie, więc koniec głosowania w tej chwili nie da połowy starego i połowy nowego stanu.
        var rows = await database.QueryAsync(
            """
            SELECT v.group_id, v.started_by, v.ends_at, v.ended_at, v.winner, v.voters, m.is_owner, t.media_id, t.yes, t.maybe, t.no,
                (SELECT b.choice FROM user_data.ballots b WHERE b.vote_id = v.vote_id AND b.media_id = t.media_id AND b.user_id = $2),
                w.people, w.done, w.mine
            FROM user_data.votes v JOIN user_data.group_members m ON m.group_id = v.group_id AND m.user_id = $2 JOIN user_data.vote_titles t USING (vote_id)
            CROSS JOIN LATERAL (SELECT count(*)::integer AS people, count(*) FILTER (WHERE p.done)::integer AS done, bool_or(p.done) FILTER (WHERE p.user_id = $2) AS mine FROM user_data.voters(v.vote_id) p) w
            WHERE v.vote_id = $1 ORDER BY t.place
            """, row => new
            {
                StartedBy = row.Nullable<Guid?>(1), EndsAt = row.GetDateTime(2), EndedAt = row.Nullable<DateTime?>(3), Winner = row.Nullable<Guid?>(4), Voters = row.Nullable<int?>(5), IsOwner = row.GetBoolean(6),
                Title = row.GetGuid(7), Yes = row.Nullable<int?>(8), Maybe = row.Nullable<int?>(9), No = row.Nullable<int?>(10), Mine = row.Nullable<string>(11), People = row.GetInt32(12), Done = row.GetInt32(13), IsDone = row.Nullable<bool?>(14),
            }, cancellationToken, voteId, viewer);
        if (rows is not [var vote, ..]) return null;
        Guid[] ids = [.. rows.Select(row => row.Title)];
        var movies = (await search.FindAsync(viewer, new MovieFilter(lang), ids, cancellationToken, ids.Length)).Movies.Where(movie => !movie.IsHidden).ToDictionary(movie => movie.MediaId);
        var mine = await marks.ReadAsync(viewer, ids, [], cancellationToken);
        var starter = vote.StartedBy is { } person ? (await accounts.NamesAsync([person], false, cancellationToken)).GetValueOrDefault(person) : null;
        return new
        {
            voteId, startedBy = starter, startedById = starter is null ? null : vote.StartedBy, endsAt = vote.EndsAt, endedAt = vote.EndedAt, canEnd = vote.EndedAt is null && (vote.IsOwner || vote.StartedBy == viewer),
            people = vote.EndedAt is null ? vote.People : vote.Voters, done = vote.EndedAt is null ? vote.Done : vote.Voters,
            // Null: ta osoba nie głosuje, tylko się przygląda.
            isDone = vote.IsDone, winner = vote.Winner is { } winner && movies.ContainsKey(winner) ? vote.Winner : null,
            titles = rows.Where(row => movies.ContainsKey(row.Title)).Select(row => new
            {
                movie = MovieEndpoints.Tile(movies[row.Title], mine), choice = row.Mine,
                result = vote.EndedAt is null ? null : new { yes = row.Yes, maybe = row.Maybe, no = row.No },
            }),
        };
    }

    /// <param name="choice">yes, maybe, no albo null, czyli cofnięcie.</param>
    public Task<ApiError?> CastAsync(Guid viewer, Guid voteId, Guid mediaId, string? choice, CancellationToken cancellationToken) => AsVoterAsync(viewer, voteId, async (transaction, _) =>
    {
        if (choice is null) await transaction.ExecuteAsync("DELETE FROM user_data.ballots WHERE vote_id = $1 AND user_id = $2 AND media_id = $3", cancellationToken, voteId, viewer, mediaId);
        else if (await transaction.ExecuteAsync(
            """
            INSERT INTO user_data.ballots (vote_id, user_id, media_id, choice) SELECT $1, $2, $3, $4 WHERE EXISTS (SELECT FROM user_data.vote_titles WHERE vote_id = $1 AND media_id = $3)
            ON CONFLICT (vote_id, user_id, media_id) DO UPDATE SET choice = excluded.choice
            """, cancellationToken, voteId, viewer, mediaId, choice) == 0) return new ApiError(404, "not_found", "Nie ma takiego tytułu.");
        return null;
    }, cancellationToken);

    /// <summary>„Gotowe”. Gdy skończyli wszyscy, głosowanie kończy się od razu.</summary>
    public Task<ApiError?> FinishAsync(Guid viewer, Guid voteId, bool done, CancellationToken cancellationToken) => AsVoterAsync(viewer, voteId, async (transaction, group) =>
    {
        await transaction.ExecuteAsync("UPDATE user_data.vote_people SET done_at = CASE WHEN $3 THEN now() END WHERE vote_id = $1 AND user_id = $2", cancellationToken, voteId, viewer, done);
        await transaction.ExecuteAsync("SELECT user_data.finish_vote($1)", cancellationToken, group);
        return null;
    }, cancellationToken);

    /// <summary>Wcześniejszy koniec: ten, kto zaczął, albo właściciel grupy.</summary>
    public async Task<ApiError?> EndAsync(Guid viewer, Guid voteId, CancellationToken cancellationToken)
    {
        var found = await database.QueryAsync("SELECT m.is_owner OR v.started_by = $2, v.ended_at IS NULL FROM user_data.votes v JOIN user_data.group_members m ON m.group_id = v.group_id AND m.user_id = $2 WHERE v.vote_id = $1",
            row => (May: row.Nullable<bool?>(0) == true, Open: row.GetBoolean(1)), cancellationToken, voteId, viewer);
        if (found is not [var vote]) return NoVote;
        if (!vote.May) return new ApiError(403, "not_vote_owner", "Głosowanie kończy ten, kto je zaczął, albo właściciel grupy.");
        if (!vote.Open) return Ended;
        await database.ExecuteAsync("SELECT user_data.end_vote($1)", cancellationToken, voteId);
        return null;
    }

    private async Task<ApiError?> AsVoterAsync(Guid viewer, Guid voteId, Func<NpgsqlTransaction, Guid, Task<ApiError?>> change, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var groups = await transaction.QueryAsync("SELECT v.group_id FROM user_data.votes v JOIN user_data.group_members m ON m.group_id = v.group_id AND m.user_id = $2 WHERE v.vote_id = $1", row => row.GetGuid(0), cancellationToken, voteId, viewer);
        if (groups is not [var group] || !await Groups.LockAsync(transaction, group, cancellationToken)) return NoVote;
        // Dopiero pod blokadą wiadomo, czy głosowanie trwa i czy ta osoba nadal głosuje.
        var (open, voter) = (await transaction.QueryAsync(
            "SELECT EXISTS (SELECT FROM user_data.votes WHERE vote_id = $1 AND ended_at IS NULL AND ends_at > now()), EXISTS (SELECT FROM user_data.vote_people WHERE vote_id = $1 AND user_id = $2)",
            row => (row.GetBoolean(0), row.GetBoolean(1)), cancellationToken, voteId, viewer)).Single();
        if (!open) return Ended;
        if (!voter) return new ApiError(403, "not_a_voter", "W tym głosowaniu nie bierzesz udziału.");
        if (await change(transaction, group) is { } error) return error;
        await transaction.CommitAsync(cancellationToken);
        return null;
    }
}
