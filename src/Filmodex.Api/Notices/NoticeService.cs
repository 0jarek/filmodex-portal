using Filmodex.Api.Http;
using Filmodex.Api.Mail;
using Filmodex.Api.Plugin;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Notices;

/// <summary>
/// Co pół minuty szuka zdarzeń, a z tych, o których ktoś chce maile, układa wiadomości i oddaje je do kolejki poczty.
/// Wiadomość w kolejce nie zawiera tytułów. Worker pyta o nie bazę dopiero przy wysyłaniu, więc sprawdza dostęp w ostatniej chwili.
/// Może działać w wielu replikach naraz.
/// </summary>
public sealed class NoticeService(
    [FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database, [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource identity,
    MailQueue mail, InstanceStore instances, PublicUrl url, ILogger<NoticeService> logger) : BackgroundService
{
    private const long MailLockId = 7311592043;

    /// <summary>Codzienny mail wychodzi o tej godzinie w strefie czasowej osoby.</summary>
    private const int DailyHour = 18;
    private static readonly TimeSpan Silence = TimeSpan.FromHours(24), LongSilence = TimeSpan.FromDays(7);
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(3);

    private sealed record Waiting(Guid UserId, DateTime Oldest, DateTime Newest, bool Daily, string TimeZone, DateTime? LastMailAt);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            try
            {
                await CollectAsync(stoppingToken);
                await MailAsync(DateTimeOffset.UtcNow, stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Nie udało się przygotować powiadomień");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task CollectAsync(CancellationToken cancellationToken)
    {
        var seen = await instances.LastSeenAsync(cancellationToken);
        // Najpierw to: co serwer uzbierał przez tydzień milczenia, nie jest nowością.
        if (seen.Where(entry => entry.Value < DateTime.UtcNow - LongSilence).Select(entry => entry.Key).ToArray() is { Length: > 0 } gone)
            await database.ExecuteAsync("SELECT user_data.quiet($1)", cancellationToken, [gone]);
        await database.ExecuteAsync("SELECT user_data.end_partial_quiet()", cancellationToken);
        await database.ExecuteAsync("SELECT user_data.collect_events()", cancellationToken);
        await database.ExecuteAsync("SELECT user_data.end_due_votes()", cancellationToken);
        var silent = seen.Where(entry => entry.Value < DateTime.UtcNow - Silence).ToList();
        await database.ExecuteAsync("SELECT user_data.collect_silent($1, $2)", cancellationToken, silent.Select(entry => entry.Key).ToArray(), silent.Select(entry => entry.Value!.Value).ToArray());
    }

    public async Task MailAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        // Bez poczty nic nie czeka „na później”.
        if (!await mail.IsReadyAsync(cancellationToken))
        {
            await database.ExecuteAsync("UPDATE user_data.notices SET mail_waits = false WHERE mail_waits", cancellationToken);
            await database.ExecuteAsync("DELETE FROM user_data.notice_mails WHERE queued_at IS NULL", cancellationToken);
            return;
        }

        var people = await database.QueryAsync(
            "SELECT DISTINCT user_id FROM user_data.notices WHERE mail_waits UNION SELECT user_id FROM user_data.notice_mails WHERE queued_at IS NULL", row => row.GetGuid(0), cancellationToken);
        if (people.Count == 0) return;
        var addresses = (await identity.QueryAsync(
            "SELECT user_id, email FROM identity.users WHERE user_id = ANY ($1) AND blocked_at IS NULL AND email_verified_at IS NOT NULL AND NOT is_test_account",
            row => (row.GetGuid(0), row.GetString(1)), cancellationToken, people.ToArray())).ToDictionary();
        await ComposeAsync(now, [.. addresses.Keys], cancellationToken);
        await QueueAsync(addresses, cancellationToken);
    }

    /// <summary>Przypisuje zdarzenia do wiadomości. Każde zdarzenie trafia najwyżej do jednej.</summary>
    private async Task ComposeAsync(DateTimeOffset now, Guid[] reachable, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (!(await transaction.QueryAsync("SELECT pg_try_advisory_xact_lock($1)", row => row.GetBoolean(0), cancellationToken, MailLockId)).Single()) return;
        // O czym ktoś nie chce maili w chwili zdarzenia, tego nie dostanie też po zmianie ustawień.
        await transaction.ExecuteAsync(
            """
            UPDATE user_data.notices n SET mail_waits = false WHERE mail_waits AND NOT (user_id = ANY ($1) AND EXISTS (
                SELECT FROM (SELECT 1) one LEFT JOIN user_data.mail_preferences p ON p.user_id = n.user_id
                WHERE p.stopped_at IS NULL AND user_data.topic(n.kind) = ANY (coalesce(p.topics, '{requests}'))))
            """, cancellationToken, reachable);
        var waiting = await transaction.QueryAsync(
            """
            SELECT n.user_id, min(n.created_at), max(n.created_at), coalesce(p.daily, false), coalesce(p.time_zone, 'Europe/Warsaw'),
                (SELECT max(m.created_at) FROM user_data.notice_mails m WHERE m.user_id = n.user_id)
            FROM user_data.notices n LEFT JOIN user_data.mail_preferences p USING (user_id) WHERE n.mail_waits GROUP BY n.user_id, p.daily, p.time_zone
            """, row => new Waiting(row.GetGuid(0), row.GetDateTime(1), row.GetDateTime(2), row.GetBoolean(3), row.GetString(4), row.Nullable<DateTime?>(5)), cancellationToken);
        foreach (var person in waiting.Where(person => IsDue(person, now)))
        {
            // Wiersz z językiem i tokenem do wyłączenia maili musi istnieć, zanim wyjdzie pierwszy mail.
            await transaction.ExecuteAsync("INSERT INTO user_data.mail_preferences (user_id) VALUES ($1) ON CONFLICT DO NOTHING", cancellationToken, person.UserId);
            var mailId = Guid.CreateVersion7();
            await transaction.ExecuteAsync("INSERT INTO user_data.notice_mails (mail_id, user_id) VALUES ($1, $2)", cancellationToken, mailId, person.UserId);
            await transaction.ExecuteAsync("UPDATE user_data.notices SET mail_waits = false, mail_id = $2 WHERE user_id = $1 AND mail_waits", cancellationToken, person.UserId, mailId);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Od razu: po 5 spokojnych minutach albo pół godzinie, żeby jeden import był jednym mailem, i najwyżej raz na godzinę.</summary>
    private static bool IsDue(Waiting person, DateTimeOffset now) => person.Daily
        ? new BackupSchedule(null, DailyHour, 0, person.TimeZone).Last(now) is var slot && person.Oldest < slot && !(person.LastMailAt > slot)
        : (person.Newest <= now - TimeSpan.FromMinutes(5) || person.Oldest <= now - TimeSpan.FromMinutes(30)) && !(person.LastMailAt > now - TimeSpan.FromHours(1));

    /// <summary>Numer wiadomości jest kluczem w kolejce, więc powtórzony zapis po awarii nic nie dubluje.</summary>
    private async Task QueueAsync(Dictionary<Guid, string> addresses, CancellationToken cancellationToken)
    {
        var mails = await database.QueryAsync(
            "SELECT m.mail_id, m.user_id, p.language, p.token FROM user_data.notice_mails m JOIN user_data.mail_preferences p USING (user_id) WHERE m.queued_at IS NULL",
            row => (Id: row.GetGuid(0), UserId: row.GetGuid(1), Language: row.GetString(2), Token: row.GetGuid(3)), cancellationToken);
        foreach (var item in mails)
        {
            if (addresses.TryGetValue(item.UserId, out var address)
                && !await mail.EnqueueNoticesAsync(item.Id, address, item.Language, url.Value + "/account#notices", new StopLinks(mail.Link("unsubscribe", $"{item.Token:N}"), $"{url.Value}/api/unsubscribe/{item.Token:N}"), Lifetime, cancellationToken)) return;
            await database.ExecuteAsync("UPDATE user_data.notice_mails SET queued_at = now() WHERE mail_id = $1", cancellationToken, item.Id);
        }
    }
}
