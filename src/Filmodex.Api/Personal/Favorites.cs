using System.Collections.Concurrent;
using Filmodex.Api.Http;
using Filmodex.Api.Plugin;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Personal;

public sealed record FavoriteItem(string CopyId, bool Favorite);
public sealed record FavoriteResult(Guid RequestId, string Result);

/// <summary>Jedna prośba dla pluginu.</summary>
public sealed record FavoriteWish(Guid RequestId, Guid LinkId, string[] CopyIds, bool Favorite, int AgeSeconds);

/// <param name="Request">Null, gdy nic się nie dzieje. waiting, unavailable (serwer się nie odzywa), not_available, failed albo expired.</param>
/// <param name="Wanted">O co prosi ostatnia prośba.</param>
public sealed record ServerHeart(Guid InstanceId, bool Favorite, string? Request, bool? Wanted);

/// <summary>
/// Ulubione z Jellyfina. To jedyna rzecz, którą portal zmienia w Jellyfinie, i tylko na prośbę właściciela powiązania.
/// </summary>
public sealed class Favorites(
    [FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database, InstanceStore instances, FavoriteSignal signal)
{
    public static readonly string[] Results = ["done", "superseded", "not_available", "failed"];
    private const int MaxRequests = 100;
    private const int MaxCopies = 50;

    /// <summary>Plugin z powiązaniem pyta bez przerwy, więc po trzech minutach ciszy serwer jest wyłączony albo bez sieci.</summary>
    private static readonly TimeSpan Silence = TimeSpan.FromMinutes(3);

    // ---------- od pluginu ----------

    public async Task<(IntakeResult? Result, ApiError? Error)> SaveAsync(
        Guid instanceId, Guid linkId, long revision, IReadOnlyList<FavoriteItem> sent, CancellationToken cancellationToken)
    {
        var items = sent.GroupBy(item => item.CopyId).Select(group => group.Last()).ToList();
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (await WatchHistory.LockAsync(transaction, instanceId, linkId, "favorites_revision", revision, cancellationToken) is { } error) return (null, error);
        var known = (await transaction.QueryAsync(
            """
            WITH found AS MATERIALIZED (
                SELECT i.*, c.media_id, c.type FROM unnest($4, $5) AS i (copy_id, favorite) JOIN user_data.lock_copies($2, $4) c USING (copy_id)
            ), saved AS (
                INSERT INTO user_data.favorite_states AS f (link_id, copy_id, instance_id, revision, media_id, favorite)
                SELECT $1, copy_id, $2, $3, media_id, favorite FROM found WHERE type <> 'episode'
                ON CONFLICT (link_id, copy_id) DO UPDATE SET revision = excluded.revision, media_id = coalesce(excluded.media_id, f.media_id), favorite = excluded.favorite
                WHERE f.revision < excluded.revision RETURNING copy_id, media_id
            ), told AS (
                -- Serwer sam napisał o tytule, więc odtąd liczy się to, co mówi.
                DELETE FROM user_data.favorite_added WHERE link_id = $1 AND media_id IN (SELECT media_id FROM saved)
            )
            SELECT copy_id, type = 'episode' OR copy_id IN (SELECT copy_id FROM saved) FROM found
            """, row => (CopyId: row.GetString(0), Applied: row.GetBoolean(1)), cancellationToken, linkId, instanceId, revision,
            items.Select(item => item.CopyId).ToArray(), items.Select(item => item.Favorite).ToArray())).ToDictionary(row => row.CopyId, row => row.Applied);
        await transaction.CommitAsync(cancellationToken);
        return (WatchHistory.Count(items.Select(item => item.CopyId), known), null);
    }

    /// <summary>
    /// Prośby czekające na ten serwer. Gdy ich nie ma, czeka na sygnał bez połączenia z bazą, najdłużej przez podany czas.
    /// </summary>
    public async Task<List<FavoriteWish>> WaitAsync(Guid instanceId, TimeSpan longest, CancellationToken cancellationToken)
    {
        var end = Environment.TickCount64 + (long)longest.TotalMilliseconds;
        while (true)
        {
            // Zapis na sygnał przed odczytem, żeby prośba z tej chwili nie przepadła.
            using var bell = signal.Listen(instanceId);
            var wishes = await TakeAsync(instanceId, cancellationToken);
            var left = end - Environment.TickCount64;
            if (wishes.Count > 0 || left <= 0) return wishes;
            if (!await bell.WaitAsync(TimeSpan.FromMilliseconds(left), cancellationToken)) return [];
        }
    }

    private async Task<List<FavoriteWish>> TakeAsync(Guid instanceId, CancellationToken cancellationToken)
    {
        var rows = await database.QueryAsync(
            $"""
            WITH waiting AS MATERIALIZED (
                SELECT r.* FROM user_data.favorite_requests r JOIN user_data.links l USING (link_id)
                WHERE l.instance_id = $1 AND l.ended_at IS NULL AND {FavoriteSignal.IsDue}
                ORDER BY r.created_at LIMIT {MaxRequests}
            ), copies AS MATERIALIZED (
                SELECT media_id, (array_agg(copy_id ORDER BY copy_id))[1:{MaxCopies}] AS ids
                FROM user_data.title_copies($1, ARRAY(SELECT DISTINCT media_id FROM waiting)) GROUP BY media_id
            ), sent AS (
                -- Tytułu nie ma już na serwerze, więc nie ma o co prosić.
                UPDATE user_data.favorite_requests r SET sent_at = now(),
                    result = CASE WHEN c.ids IS NULL THEN 'not_available' END, finished_at = CASE WHEN c.ids IS NULL THEN now() END
                FROM waiting w LEFT JOIN copies c USING (media_id) WHERE r.request_id = w.request_id AND r.result IS NULL
                RETURNING r.request_id
            )
            SELECT w.request_id, w.link_id, c.ids, w.favorite, extract(epoch FROM now() - w.created_at)::int
            FROM waiting w JOIN copies c USING (media_id) JOIN sent USING (request_id) ORDER BY w.created_at
            """, row => new FavoriteWish(row.GetGuid(0), row.GetGuid(1), row.GetFieldValue<string[]>(2), row.GetBoolean(3), Math.Max(0, row.GetInt32(4))), cancellationToken, instanceId);
        return rows;
    }

    /// <summary>Wyniki od pluginu. Po „done” portal sam przyjmuje stan, bez czekania na osobną wiadomość.</summary>
    public async Task FinishAsync(Guid instanceId, IReadOnlyList<FavoriteResult> results, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        foreach (var result in results)
        {
            var done = await transaction.QueryAsync(
                """
                UPDATE user_data.favorite_requests r SET result = $3, finished_at = now() FROM user_data.links l
                WHERE r.request_id = $1 AND l.link_id = r.link_id AND l.instance_id = $2 AND l.ended_at IS NULL AND r.result IS NULL
                RETURNING r.link_id, r.media_id, r.favorite
                """, row => (LinkId: row.GetGuid(0), MediaId: row.GetGuid(1), Favorite: row.GetBoolean(2)), cancellationToken, result.RequestId, instanceId, result.Result);
            if (result.Result != "done" || done is not [var wish]) continue;
            await transaction.ExecuteAsync(wish.Favorite
                ? "INSERT INTO user_data.favorite_added (link_id, media_id) VALUES ($1, $2) ON CONFLICT DO NOTHING"
                : "DELETE FROM user_data.favorite_added WHERE link_id = $1 AND media_id = $2", cancellationToken, wish.LinkId, wish.MediaId);
            if (!wish.Favorite)
                await transaction.ExecuteAsync("UPDATE user_data.favorite_states SET favorite = false WHERE link_id = $1 AND media_id = $2", cancellationToken, wish.LinkId, wish.MediaId);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    // ---------- dla zalogowanej osoby ----------

    /// <summary>Prosi serwer o zmianę. False, gdy ta osoba nie ma tam połączonego konta albo tytułu tam nie ma.</summary>
    public async Task<bool> AskAsync(Guid userId, Guid instanceId, Guid mediaId, bool favorite, CancellationToken cancellationToken)
    {
        var asked = await database.ExecuteAsync(
            """
            INSERT INTO user_data.favorite_requests AS r (link_id, media_id, favorite)
            SELECT l.link_id, $3, $4 FROM user_data.links l JOIN user_data.servers($1) s USING (instance_id)
            WHERE l.user_id = $1 AND l.instance_id = $2 AND l.ended_at IS NULL AND EXISTS (SELECT FROM user_data.title_copies($2, ARRAY[$3]))
            ON CONFLICT (link_id, media_id) DO UPDATE SET request_id = gen_random_uuid(), favorite = excluded.favorite, created_at = now(), sent_at = NULL, result = NULL, finished_at = NULL
            """, cancellationToken, userId, instanceId, mediaId, favorite);
        if (asked > 0) signal.Ring(instanceId);
        return asked > 0;
    }

    /// <summary>Serca przy połączonych serwerach, na których jest ten tytuł.</summary>
    public async Task<List<ServerHeart>> HeartsAsync(Guid userId, Guid mediaId, CancellationToken cancellationToken)
    {
        var rows = await database.QueryAsync(
            """
            SELECT l.instance_id, EXISTS (SELECT FROM user_data.favorites f WHERE f.user_id = $1 AND f.instance_id = l.instance_id AND f.media_id = $2), r.result, r.favorite, r.finished_at IS NULL
            FROM user_data.links l JOIN user_data.servers($1) s USING (instance_id) LEFT JOIN user_data.favorite_requests r ON r.link_id = l.link_id AND r.media_id = $2
            WHERE l.user_id = $1 AND l.ended_at IS NULL AND EXISTS (SELECT FROM user_data.title_copies(l.instance_id, ARRAY[$2]))
            """, row => (InstanceId: row.GetGuid(0), Favorite: row.GetBoolean(1), Result: row.Nullable<string>(2), Wanted: row.Nullable<bool?>(3), Waiting: row.GetBoolean(4)),
            cancellationToken, userId, mediaId);
        var seen = rows.Any(row => row is { Wanted: not null, Waiting: true }) ? await instances.LastSeenAsync(cancellationToken) : [];
        return [.. rows.Select(row => new ServerHeart(row.InstanceId, row.Favorite,
            row.Wanted is null ? null
                : row.Waiting ? seen.GetValueOrDefault(row.InstanceId) is { } last && DateTime.UtcNow - last < Silence ? "waiting" : "unavailable"
                // Po „done” i „superseded” liczy się już tylko stan z serwera.
                : row.Result is "done" or "superseded" ? null : row.Result,
            row.Wanted))];
    }

    /// <summary>Tytuły ulubione na dowolnym połączonym serwerze.</summary>
    public async Task<Guid[]> TitlesAsync(Guid userId, CancellationToken cancellationToken) => [.. await database.QueryAsync(
        "SELECT DISTINCT media_id FROM user_data.favorites WHERE user_id = $1 AND instance_id IN (SELECT instance_id FROM user_data.servers($1))",
        row => row.GetGuid(0), cancellationToken, userId)];

    public async Task<bool> IsLinkedAsync(Guid userId, CancellationToken cancellationToken) => (await database.QueryAsync(
        "SELECT EXISTS (SELECT FROM user_data.links WHERE user_id = $1 AND ended_at IS NULL)", row => row.GetBoolean(0), cancellationToken, userId)).Single();

    /// <summary>Prośby starsze niż doba wygasają, a zakończone znikają po dobie.</summary>
    public static async Task CleanUpAsync(NpgsqlDataSource database, CancellationToken cancellationToken)
    {
        await database.ExecuteAsync(
            "UPDATE user_data.favorite_requests SET result = 'expired', finished_at = now() WHERE result IS NULL AND created_at <= now() - interval '24 hours'", cancellationToken);
        await database.ExecuteAsync("DELETE FROM user_data.favorite_requests WHERE finished_at <= now() - interval '24 hours'", cancellationToken);
    }
}

/// <summary>
/// Budzi czekające żądania pluginów. Prośba z tej samej repliki budzi od razu, a z innej najpóźniej po sekundzie: jedno zapytanie
/// na replikę obsługuje wszystkie czekające serwery naraz, więc żadne z nich nie trzyma połączenia z bazą.
/// </summary>
public sealed class FavoriteSignal(
    [FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database, ILogger<FavoriteSignal> logger) : BackgroundService
{
    /// <summary>
    /// Prośba, którą plugin właśnie dostał, wraca dopiero po 5 sekundach. Inaczej plugin, który jej nie kończy, pytałby bez przerwy.
    /// </summary>
    public const string IsDue = "r.result IS NULL AND r.created_at > now() - interval '24 hours' AND (r.sent_at IS NULL OR r.sent_at <= now() - interval '5 seconds')";

    private readonly ConcurrentDictionary<Bell, bool> _bells = [];

    public Bell Listen(Guid instanceId)
    {
        var bell = new Bell(instanceId, this);
        _bells[bell] = true;
        return bell;
    }

    public void Ring(Guid instanceId)
    {
        foreach (var bell in _bells.Keys.Where(bell => bell.InstanceId == instanceId)) bell.Ring();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            if (_bells.IsEmpty) continue;
            try
            {
                foreach (var instanceId in await database.QueryAsync(
                    $"SELECT DISTINCT l.instance_id FROM user_data.favorite_requests r JOIN user_data.links l USING (link_id) WHERE l.ended_at IS NULL AND {IsDue}",
                    row => row.GetGuid(0), stoppingToken)) Ring(instanceId);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning("Nie udało się sprawdzić próśb o ulubione: {Error}", exception.GetType().Name);
            }
        }
    }

    /// <summary>Jedno czekające żądanie.</summary>
    public sealed class Bell(Guid instanceId, FavoriteSignal owner) : IDisposable
    {
        private readonly TaskCompletionSource _rung = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Guid InstanceId => instanceId;
        public void Ring() => _rung.TrySetResult();

        /// <summary>False, gdy czas minął bez sygnału.</summary>
        public async Task<bool> WaitAsync(TimeSpan longest, CancellationToken cancellationToken)
        {
            try
            {
                await _rung.Task.WaitAsync(longest, cancellationToken);
                return true;
            }
            catch (TimeoutException)
            {
                return false;
            }
        }

        public void Dispose() => owner._bells.TryRemove(this, out _);
    }
}
