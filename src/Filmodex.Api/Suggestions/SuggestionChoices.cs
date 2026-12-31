using Filmodex.Api.Personal;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Suggestions;

/// <summary>
/// Wyłącznik, „Nie interesuje mnie” i „Lubię”, a także odczyt tego, co portal wie o jednej osobie.
/// Każde zapytanie dotyczy tylko zalogowanego. Niczego stąd nie ma w dzienniku ani w logach.
/// </summary>
public sealed class SuggestionChoices([FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database, WatchHistory history, TimeProvider time)
{
    private const int MaxMarks = 5000;

    /// <summary>Po tylu dniach bez powrotu zaczęty tytuł uznajemy za porzucony.</summary>
    private const int AbandonedAfter = 90;
    private const int FewEpisodes = 3;

    public async Task<bool> EnabledAsync(Guid userId, CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT suggestions FROM user_data.preferences WHERE user_id = $1", row => (bool?)row.GetBoolean(0), cancellationToken, userId)).FirstOrDefault() ?? true;

    /// <summary>Wyłączenie usuwa też wszystko, co ta osoba tu zaznaczyła, bo wtedy portal niczego o jej guście nie trzyma.</summary>
    public async Task SwitchAsync(Guid userId, bool enabled, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await transaction.ExecuteAsync("INSERT INTO user_data.preferences (user_id, suggestions) VALUES ($1, $2) ON CONFLICT (user_id) DO UPDATE SET suggestions = excluded.suggestions", cancellationToken, userId, enabled);
        if (!enabled) await transaction.ExecuteAsync("DELETE FROM user_data.taste WHERE user_id = $1", cancellationToken, userId);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <param name="kind">no, like albo null, czyli cofnięcie.</param>
    /// <returns>False, gdy podpowiedzi są wyłączone albo lista jest pełna.</returns>
    public async Task<bool> MarkAsync(Guid userId, Guid mediaId, string? kind, CancellationToken cancellationToken)
    {
        if (kind is null)
        {
            await database.ExecuteAsync("DELETE FROM user_data.taste WHERE user_id = $1 AND media_id = $2", cancellationToken, userId, mediaId);
            return true;
        }

        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Blokada wiersza: wyłączenie w tej samej chwili nie zostawi po sobie wpisu.
        await transaction.ExecuteAsync("INSERT INTO user_data.preferences (user_id) VALUES ($1) ON CONFLICT DO NOTHING", cancellationToken, userId);
        var enabled = (await transaction.QueryAsync("SELECT suggestions FROM user_data.preferences WHERE user_id = $1 FOR UPDATE", row => row.GetBoolean(0), cancellationToken, userId)).Single();
        var saved = enabled && await transaction.ExecuteAsync(
            $"""
            INSERT INTO user_data.taste (user_id, media_id, kind) SELECT $1, $2, $3 WHERE (SELECT count(*) FROM user_data.taste WHERE user_id = $1) < {MaxMarks}
            ON CONFLICT (user_id, media_id) DO UPDATE SET kind = excluded.kind, at = now()
            """, cancellationToken, userId, mediaId, kind) > 0;
        await transaction.CommitAsync(cancellationToken);
        return saved;
    }

    /// <summary>Zaznaczone tytuły, ostatnie na początku.</summary>
    public async Task<ILookup<string, Guid>> MarksAsync(Guid userId, CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT kind, media_id FROM user_data.taste WHERE user_id = $1 ORDER BY at DESC, media_id", row => (Kind: row.GetString(0), Id: row.GetGuid(1)), cancellationToken, userId))
        .ToLookup(row => row.Kind, row => row.Id);

    /// <summary>Czyta wszystko od nowa przy każdym użyciu. Dlatego usunięcie historii albo rozłączenie konta działa od razu i nie ma czego unieważniać.</summary>
    public async Task<Person> ReadAsync(Guid userId, IReadOnlySet<Guid> here, CancellationToken cancellationToken)
    {
        var states = history.TitlesAsync(userId, null, cancellationToken);
        var seasons = database.QueryAsync("SELECT media_id, season, seen_season FROM user_data.new_seasons($1)", row => new NewSeason(row.GetGuid(0), row.GetInt32(1), row.GetInt32(2)), cancellationToken, userId);
        var told = await database.QueryAsync(
            """
            SELECT 'rated', media_id, updated_at, value::integer FROM user_data.ratings WHERE user_id = $1
            UNION ALL SELECT kind, media_id, at, NULL FROM user_data.taste WHERE user_id = $1
            UNION ALL SELECT DISTINCT 'favorite', media_id, NULL::timestamptz, NULL::integer FROM user_data.favorites WHERE user_id = $1
            UNION ALL SELECT 'asked', media_id, asked_at, NULL FROM user_data.asked_by($1)
            UNION ALL SELECT 'saved', media_id, added_at, NULL FROM user_data.watchlist WHERE user_id = $1
            """,
            row => new Signal(row.GetGuid(1), row.GetString(0) switch { "rated" => SignalKind.Rated, "no" => SignalKind.NotInterested, "like" => SignalKind.Liked, "favorite" => SignalKind.Favorite, "asked" => SignalKind.Asked, _ => SignalKind.Saved },
                row.Nullable<DateTime?>(2), row.Nullable<int?>(3)), cancellationToken, userId);
        var watched = (await states).ToDictionary(state => state.MediaId);
        var today = time.GetUtcNow().UtcDateTime;
        // Każdy tytuł liczy się raz, z najpewniejszym sygnałem. Długi serial waży więc tyle samo co jeden film.
        Signal[] signals = [.. told.Concat(watched.Values.Select(state => From(state, today))).GroupBy(signal => signal.Title).Select(same =>
        {
            var best = same.MinBy(signal => signal.Kind)!;
            var state = watched.GetValueOrDefault(same.Key);
            return best with { At = best.At ?? state?.PlayedAt ?? state?.LastAt, Watched = state is { Watched: > 0 } or { IsWatched: true } };
        }).OrderBy(signal => signal.Title)];
        var finished = watched.Values.Where(state => state.IsWatched).Select(state => state.MediaId).Concat(told.Where(signal => signal.Kind == SignalKind.Rated).Select(signal => signal.Title)).ToHashSet();
        // Bez tytułów ukrytych: kto nie chce serialu, nie chce też jego nowego sezonu.
        var hidden = told.Where(signal => signal.Kind == SignalKind.NotInterested).Select(signal => signal.Title).ToHashSet();
        return new Person(userId, signals, signals.Select(signal => signal.Title).ToHashSet(), finished, here, [.. (await seasons).Where(season => !hidden.Contains(season.Title)).OrderBy(season => season.Title)]);
    }

    private static Signal From(TitleState state, DateTime today)
    {
        var kind = state switch
        {
            // Zaczęty jeszcze raz.
            { IsWatched: true, InProgress: true } => SignalKind.Rewatched,
            { IsWatched: true } => SignalKind.Watched,
            { Watched: <= FewEpisodes, LastAt: { } last } when (today - last).TotalDays > AbandonedAfter => SignalKind.Abandoned,
            _ => SignalKind.Started,
        };
        return new Signal(state.MediaId, kind, state.PlayedAt ?? state.LastAt);
    }
}
