using Filmodex.Api.Http;
using Filmodex.Api.Mail;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Newsletters;

/// <summary>
/// Oddaje newsletter do kolejki poczty małymi porcjami w ustawionym tempie i zbiera wyniki. Numer wiadomości powstaje raz, na początku wysyłki,
/// i jest kluczem w kolejce, więc restart nie wyśle nic drugi raz. Może działać w wielu replikach naraz: pracuje ta, która ma blokadę.
/// </summary>
public sealed class NewsletterService(
    [FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database, [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource identity, MailQueue mail, PublicUrl url, ILogger<NewsletterService> logger) : BackgroundService
{
    private const long LockId = 7311592044;
    private const int TicksPerMinute = 6;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1) / TicksPerMinute);
        do
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Nie udało się wysyłać newslettera");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task TickAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var guard = await connection.BeginTransactionAsync(cancellationToken);
        if (!(await guard.QueryAsync("SELECT pg_try_advisory_xact_lock($1)", row => row.GetBoolean(0), cancellationToken, LockId)).Single()) return;
        await CollectAsync(cancellationToken);
        // Wiadomość, którą worker zaczął tuż przed zatrzymaniem. W kolejce zużyłaby wszystkie próby i wyszłoby, że się nie udała.
        if ((await database.QueryAsync("SELECT EXISTS (SELECT FROM user_data.newsletters WHERE state = 'paused')", row => row.GetBoolean(0), cancellationToken)).Single()) await WithdrawAsync(cancellationToken);
        if (await mail.IsReadyAsync(cancellationToken))
        {
            // Zaplanowany czeka, aż poprzedni się skończy.
            await database.ExecuteAsync(
                """
                SELECT user_data.start_newsletter(newsletter_id) FROM (SELECT newsletter_id FROM user_data.newsletters WHERE state = 'scheduled' AND scheduled_at <= now()
                    AND NOT EXISTS (SELECT FROM user_data.newsletters WHERE state IN ('sending', 'paused')) ORDER BY scheduled_at LIMIT 1) due
                """, cancellationToken);
            await QueueAsync(cancellationToken);
        }

        await FinishAsync(cancellationToken);
    }

    /// <summary>Wyniki z kolejki. Najpierw zapis u nas, potem usunięcie wpisu z adresem, więc przerwa w środku niczego nie gubi.</summary>
    private async Task CollectAsync(CancellationToken cancellationToken)
    {
        var waiting = await database.QueryAsync("SELECT mail_id FROM user_data.newsletter_mails WHERE state = 'queued'", row => row.GetGuid(0), cancellationToken);
        if (waiting.Count == 0) return;
        var results = await mail.ResultsAsync([.. waiting], cancellationToken);
        // Wpisu nie ma, gdy zniknęło konto albo kolejkę wyczyściło odtworzenie z kopii.
        var gone = waiting.Except(results.Select(row => row.MailId)).Select(id => (MailId: id, Status: "skipped", Error: (string?)null));
        var finished = results.Where(row => row.Status != "queued").Concat(gone).ToList();
        await database.ExecuteAsync("UPDATE user_data.newsletter_mails m SET state = r.state FROM unnest($1, $2) r(mail_id, state) WHERE m.mail_id = r.mail_id", cancellationToken,
            finished.Select(row => row.MailId).ToArray(), finished.Select(row => row.Status).ToArray());
        foreach (var (id, _, error) in results.Where(row => row.Error is not (null or "paused")).Take(1))
            await database.ExecuteAsync("UPDATE user_data.newsletters SET error = $2 WHERE newsletter_id = (SELECT newsletter_id FROM user_data.newsletter_mails WHERE mail_id = $1 AND NOT is_test)", cancellationToken, id, error);
        await mail.ForgetNewslettersAsync([.. finished.Select(row => row.MailId)], cancellationToken);
    }

    private async Task QueueAsync(CancellationToken cancellationToken)
    {
        var pace = await database.QueryAsync(
            """
            SELECT s.per_minute, (SELECT count(*)::integer FROM user_data.newsletter_mails WHERE NOT is_test AND queued_at > now() - interval '1 minute') FROM user_data.newsletter_settings s
            WHERE EXISTS (SELECT FROM user_data.newsletters WHERE state = 'sending')
            """, row => (PerMinute: row.GetInt32(0), Recent: row.GetInt32(1)), cancellationToken);
        if (pace.Count == 0) return;
        // Gdy worker nie działa, kolejka nie rośnie, więc po jego powrocie tempo nadal obowiązuje.
        var amount = Math.Min((int)Math.Ceiling(pace[0].PerMinute / (double)TicksPerMinute), pace[0].PerMinute - Math.Max(pace[0].Recent, await mail.NewslettersWaitingAsync(cancellationToken)));
        if (amount <= 0) return;
        var next = await database.QueryAsync(
            """
            SELECT m.mail_id, m.user_id, coalesce(p.language, 'pl'), r.token FROM user_data.newsletter_mails m JOIN user_data.newsletters n USING (newsletter_id)
            LEFT JOIN user_data.mail_preferences p ON p.user_id = m.user_id LEFT JOIN user_data.newsletter_people r ON r.user_id = m.user_id AND r.stopped_at IS NULL
            WHERE n.state = 'sending' AND m.state = 'waiting' AND NOT m.is_test ORDER BY m.mail_id LIMIT $1
            """, row => (Id: row.GetGuid(0), UserId: row.Nullable<Guid?>(1), Language: row.GetString(2), Token: row.Nullable<Guid?>(3)), cancellationToken, amount);
        var addresses = await AddressesAsync([.. next.Select(item => item.UserId).OfType<Guid>()], cancellationToken);
        foreach (var item in next)
        {
            var state = "skipped";
            if (item is { UserId: { } person, Token: { } token } && addresses.TryGetValue(person, out var address))
            {
                if (!await mail.EnqueueNewsletterAsync(item.Id, false, address, item.Language, Settings, Links(token), cancellationToken)) return;
                state = "queued";
            }

            await database.ExecuteAsync("UPDATE user_data.newsletter_mails SET state = $2, queued_at = now() WHERE mail_id = $1", cancellationToken, item.Id, state);
        }
    }

    /// <summary>Po ostatniej wiadomości zostają same liczby.</summary>
    private async Task FinishAsync(CancellationToken cancellationToken)
    {
        await database.ExecuteAsync(
            """
            WITH counts AS (
                SELECT n.newsletter_id, count(*) FILTER (WHERE m.state = 'sent') AS sent, count(*) FILTER (WHERE m.state = 'failed') AS failed, count(*) FILTER (WHERE m.state = 'skipped') AS skipped
                FROM user_data.newsletters n LEFT JOIN user_data.newsletter_mails m ON m.newsletter_id = n.newsletter_id AND NOT m.is_test
                WHERE n.state IN ('sending', 'stopped') AND n.finished_at IS NULL GROUP BY n.newsletter_id HAVING count(*) FILTER (WHERE m.state IN ('waiting', 'queued')) = 0
            ), finished AS (
                UPDATE user_data.newsletters n SET state = CASE WHEN n.state = 'sending' THEN 'done' ELSE n.state END, finished_at = now(), sent = c.sent, failed = c.failed, skipped = c.skipped,
                    error = CASE WHEN c.failed > 0 THEN n.error END
                FROM counts c WHERE n.newsletter_id = c.newsletter_id RETURNING n.newsletter_id
            )
            DELETE FROM user_data.newsletter_mails WHERE newsletter_id IN (SELECT newsletter_id FROM finished)
            """, cancellationToken);
        await database.ExecuteAsync("DELETE FROM user_data.newsletter_mails WHERE is_test AND created_at <= now() - interval '1 day'", cancellationToken);
    }

    public async Task<ApiError?> StartAsync(Guid id, DateTimeOffset? at, CancellationToken cancellationToken)
    {
        if (at is { } moment)
            return await database.ExecuteAsync("UPDATE user_data.newsletters SET state = 'scheduled', scheduled_at = $2 WHERE newsletter_id = $1 AND state = 'draft'", cancellationToken, id, moment.ToUniversalTime()) > 0 ? null : WrongState;
        try
        {
            var started = await database.QueryAsync("SELECT user_data.start_newsletter($1)", row => row.Nullable<int?>(0), cancellationToken, id);
            return started[0] is null ? WrongState : null;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return new ApiError(409, "newsletter_busy", "Inny newsletter jeszcze wychodzi.");
        }
    }

    /// <summary>paused, sending, stopped albo draft (odwołanie zaplanowanego).</summary>
    public async Task<ApiError?> ChangeAsync(Guid id, string state, CancellationToken cancellationToken)
    {
        // Ta sama blokada co przy wysyłaniu, ale z czekaniem: po odpowiedzi nic nowego już nie trafi do kolejki.
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var guard = await connection.BeginTransactionAsync(cancellationToken);
        await guard.ExecuteAsync("SELECT pg_advisory_xact_lock($1)", cancellationToken, LockId);
        string[] from = state switch { "paused" => ["sending"], "sending" => ["paused"], "stopped" => ["sending", "paused"], _ => ["scheduled"] };
        if (await database.ExecuteAsync("UPDATE user_data.newsletters SET state = $2, scheduled_at = NULL WHERE newsletter_id = $1 AND state = ANY ($3)", cancellationToken, id, state, from) == 0) return WrongState;
        if (state is "paused" or "stopped") await WithdrawAsync(cancellationToken);
        if (state == "stopped")
        {
            await database.ExecuteAsync("UPDATE user_data.newsletter_mails SET state = 'skipped' WHERE newsletter_id = $1 AND state = 'waiting'", cancellationToken, id);
            await FinishAsync(cancellationToken);
        }

        return null;
    }

    private async Task WithdrawAsync(CancellationToken cancellationToken)
    {
        var withdrawn = await mail.WithdrawNewslettersAsync(cancellationToken);
        await database.ExecuteAsync("UPDATE user_data.newsletter_mails SET state = 'waiting', queued_at = NULL WHERE mail_id = ANY ($1)", cancellationToken, new object[] { withdrawn });
    }

    /// <summary>Próbny mail do siebie, z własnymi serwerami. Nie wymaga zgody na newsletter.</summary>
    public async Task<ApiError?> TestAsync(Guid id, Guid person, string language, CancellationToken cancellationToken)
    {
        if (!await mail.IsReadyAsync(cancellationToken)) return MailEndpoints.NotConfigured;
        if (!(await AddressesAsync([person], cancellationToken)).TryGetValue(person, out var address)) return new ApiError(409, "email_not_verified", "Najpierw potwierdź swój adres e-mail.");
        var token = (await database.QueryAsync("SELECT token FROM user_data.newsletter_people WHERE user_id = $1 AND stopped_at IS NULL", row => (Guid?)row.GetGuid(0), cancellationToken, person)).FirstOrDefault();
        var mailId = Guid.CreateVersion7();
        await database.ExecuteAsync("INSERT INTO user_data.newsletter_mails (mail_id, newsletter_id, user_id, is_test, state) VALUES ($1, $2, $3, true, 'queued')", cancellationToken, mailId, id, person);
        await mail.EnqueueNewsletterAsync(mailId, true, address, language, Settings, token is { } known ? Links(known) : null, cancellationToken);
        return null;
    }

    private string Settings => $"{url.Value}/account#newsletter";
    private StopLinks Links(Guid token) => new(mail.Link("unsubscribe/newsletter", $"{token:N}"), $"{url.Value}/api/unsubscribe/newsletter/{token:N}");
    private static ApiError WrongState => new(409, "newsletter_changed", "Ten newsletter zmieniono gdzie indziej albo już wychodzi.");

    private async Task<Dictionary<Guid, string>> AddressesAsync(Guid[] people, CancellationToken cancellationToken) => (await identity.QueryAsync(
        "SELECT user_id, email FROM identity.users WHERE user_id = ANY ($1) AND blocked_at IS NULL AND email_verified_at IS NOT NULL AND NOT is_test_account",
        row => (row.GetGuid(0), row.GetString(1)), cancellationToken, new object[] { people })).ToDictionary();
}
