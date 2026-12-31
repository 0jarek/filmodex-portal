using System.Net.Security;
using System.Text;
using System.Text.Json;
using Filmodex.Data;
using Filmodex.Images;
using Filmodex.Pictures;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using Npgsql;

namespace Filmodex.Worker.Mail;

/// <summary>
/// Wysyła wiadomości z kolejki: najpierw sprawy techniczne konta, potem powiadomienia, na końcu newsletter. Próba jest zaliczana przed wysłaniem.
/// Gdy proces padnie w chwili oddawania wiadomości, nie wiadomo, czy serwer poczty ją przyjął. Sprawa techniczna idzie wtedy
/// jeszcze raz z tym samym Message-ID, bo bez niej ktoś nie ustawi hasła. Powiadomienia ani newslettera nie ponawiamy,
/// bo powiadomienie jest też w portalu, a podwójny newsletter jest gorszy niż brakujący.
/// </summary>
public sealed class MailProcessor(
    [FromKeyedServices(DbRole.SecretsWorker)] NpgsqlDataSource database, [FromKeyedServices(DbRole.Availability)] NpgsqlDataSource main,
    [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, PictureLibrary pictures, WorkerKey key, ILogger<MailProcessor> logger)
{
    private const int MaxAttempts = 6;
    /// <summary>Więcej plakatów się nie dołącza, bo część serwerów odrzuca duże wiadomości. Tytuły zostają.</summary>
    private const int MaxPictures = 700 * 1024;
    private readonly Dictionary<string, byte[]?> _posters = [];
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(40);

    /// <summary>Tylko do testów. Null oznacza zwykłe sprawdzanie certyfikatu.</summary>
    public RemoteCertificateValidationCallback? CertificateCheck { get; init; }

    private sealed record Mail(Guid Id, string Kind, string Recipient, byte[] Payload, int Attempts, bool Expired, bool Handed)
    {
        /// <summary>Gdy nie wiadomo, czy doszła, nie wychodzi drugi raz.</summary>
        public bool Once => Kind == "notices" || IsNewsletter;
        public bool IsNewsletter => Kind is "newsletter" or "newsletter_test";
    }

    private sealed record Settings(string Host, int Port, string Security, string? Username, string SenderAddress, string SenderName, byte[]? Password);
    private sealed class MailException(string code, bool permanent = false) : Exception(code)
    {
        public bool Permanent => permanent;
    }

    public Task PublishKeyAsync(CancellationToken cancellationToken) => key.PublishAsync(database, cancellationToken);

    public async Task<bool> ProcessNextAsync(CancellationToken cancellationToken)
    {
        // Następna próba po 1, 5, 25, 125 i 625 minutach. Pierwsza przerwa jest dłuższa niż limit czasu wysyłki.
        var mail = (await database.QueryAsync(
            """
            UPDATE integration.mail_queue SET attempts = attempts + 1, error = NULL, next_attempt_at = now() + interval '1 minute' * power(5, attempts)
            WHERE mail_id = (SELECT mail_id FROM integration.mail_queue WHERE status = 'queued' AND next_attempt_at <= now()
                ORDER BY priority, next_attempt_at LIMIT 1 FOR UPDATE SKIP LOCKED)
            RETURNING mail_id, kind, recipient, payload, attempts, expires_at <= now(), handed_at IS NOT NULL
            """,
            row => new Mail(row.GetGuid(0), row.GetString(1), row.GetString(2), row.GetFieldValue<byte[]>(3), row.GetInt32(4), row.GetBoolean(5), row.GetBoolean(6)),
            cancellationToken)).FirstOrDefault();
        if (mail is null) return false;

        string? error = null;
        var (permanent, sent) = (false, true);
        try
        {
            if (mail is { Once: true, Handed: true }) throw new MailException("interrupted", permanent: true);
            if (mail.Expired) throw new MailException("expired", permanent: true);
            sent = await SendAsync(mail, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Odpowiedzi serwera nie zapisujemy, bo może zawierać adres lub treść.
            (error, permanent) = exception switch
            {
                MailException own => (own.Message, own.Permanent),
                AuthenticationException => ("authentication", false),
                SslHandshakeException => ("tls", false),
                NotSupportedException => ("tls", false),
                SmtpCommandException command => ($"rejected {(int)command.StatusCode}", (int)command.StatusCode >= 500),
                _ => ("connection", false),
            };
            logger.LogWarning("Wiadomość {MailId} nie została wysłana: {Error}, próba {Attempt}", mail.Id, error, mail.Attempts);
        }

        // Wyniku nie przerywa nawet zatrzymanie programu, bo bez niego wiadomość poszłaby drugi raz.
        if (error is null)
            await FinishAsync(mail.Id, sent ? "sent" : "skipped", null);
        else if (permanent || mail.Attempts >= MaxAttempts)
            await FinishAsync(mail.Id, "failed", error);
        else
            await database.ExecuteAsync("UPDATE integration.mail_queue SET error = $2, handed_at = NULL WHERE mail_id = $1", CancellationToken.None, mail.Id, error);
        return true;
    }

    private Task FinishAsync(Guid mailId, string status, string? error) => database.ExecuteAsync(
        "UPDATE integration.mail_queue SET status = $2, error = $3, payload = NULL, finished_at = now() WHERE mail_id = $1",
        CancellationToken.None, mailId, status, error);

    /// <returns>False, gdy nie ma już o czym pisać.</returns>
    private async Task<bool> SendAsync(Mail mail, CancellationToken cancellationToken)
    {
        var settings = (await database.QueryAsync(
            """
            SELECT host, port, security, username, sender_address, sender_name,
                (SELECT ciphertext FROM integration.worker_secrets WHERE name = 'smtp_password') FROM integration.smtp_settings
            """,
            row => new Settings(row.GetString(0), row.GetInt32(1), row.GetString(2), row.Nullable<string>(3), row.GetString(4), row.GetString(5),
                row.Nullable<byte[]>(6)), cancellationToken)).FirstOrDefault() ?? throw new MailException("not_configured");

        MailPayload payload;
        try
        {
            payload = JsonSerializer.Deserialize<MailPayload>(WorkerSeal.Open(mail.Payload, key.Pair, mail.Id.ToString()))!;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new MailException("key", permanent: true);
        }

        var password = "";
        if (settings.Username is not null)
        {
            try
            {
                password = Encoding.UTF8.GetString(WorkerSeal.Open(settings.Password!, key.Pair, WorkerSeal.PasswordContext));
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                throw new MailException("password");
            }
        }

        string subject, body;
        MimeEntity? page = null;
        if (mail.IsNewsletter)
        {
            if (await ComposeAsync(mail, payload, cancellationToken) is not { } newsletter) return false;
            (subject, body, page) = (newsletter.Subject, "", newsletter.Page);
        }
        else if (mail.Kind == "notices")
        {
            // Dopiero teraz, bo wiadomość mogła czekać, a odbiorca stracić dostęp do serwera.
            var notices = await main.QueryAsync("SELECT kind, server, title_pl, title_en, year, imdb_id, tmdb_id, seasons, reason, amount, happened_at, season, episode, episode_end, premiere, day, old_day FROM availability.mail_notices($1, $2)", NoticeTexts.Read,
                cancellationToken, mail.Id, mail.Recipient);
            if (notices.Count == 0 || payload.Stop is null) return false;
            (subject, body) = NoticeTexts.For(notices, payload);
        }
        else (subject, body) = MailTexts.For(mail.Kind, payload);
        using var message = new MimeMessage();
        message.From.Add(new MailboxAddress(settings.SenderName, settings.SenderAddress));
        message.To.Add(new MailboxAddress("", mail.Recipient));
        message.Subject = subject;
        message.MessageId = $"{mail.Id:N}@{settings.SenderAddress.Split('@')[^1]}";
        message.Headers.Add("Auto-Submitted", "auto-generated");
        if (payload.Stop is { } stop)
        {
            message.Headers.Add("List-Unsubscribe", $"<{stop.Address}>");
            message.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
        }

        message.Body = page ?? new TextPart("plain") { Text = body };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SendTimeout);
        using var client = new SmtpClient { ServerCertificateValidationCallback = CertificateCheck };
        await client.ConnectAsync(settings.Host, settings.Port, settings.Security switch
        {
            "tls" => SecureSocketOptions.SslOnConnect,
            "none" => SecureSocketOptions.None,
            _ => SecureSocketOptions.StartTls, // Wymagane, a nie „jeśli się da”.
        }, timeout.Token);
        if (settings.Username is not null) await client.AuthenticateAsync(settings.Username, password, timeout.Token);
        await database.ExecuteAsync("UPDATE integration.mail_queue SET handed_at = now() WHERE mail_id = $1", cancellationToken, mail.Id);
        // Od tej chwili zatrzymanie programu czeka na odpowiedź serwera, a pilnuje tego tylko limit czasu.
        using var handing = new CancellationTokenSource(SendTimeout);
        try
        {
            await client.SendAsync(message, handing.Token);
        }
        catch (Exception exception) when (mail.Once && exception is not (SmtpCommandException or NotSupportedException))
        {
            throw new MailException("interrupted", permanent: true);
        }

        try
        {
            await client.DisconnectAsync(true, timeout.Token);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            // Serwer już przyjął wiadomość, więc błąd pożegnania nie może spowodować ponownej wysyłki.
            logger.LogDebug(exception, "Błąd przy rozłączaniu z serwerem poczty");
        }

        return true;
    }

    /// <summary>
    /// Newsletter jednej osoby. Zgodę, adres, stan wysyłki i serwery sprawdza baza dopiero teraz, więc wypisanie się i odebranie serwera
    /// działają też na wiadomość z kolejki. Null, gdy nie ma już komu albo o czym pisać.
    /// </summary>
    private async Task<(string Subject, MimeEntity Page)?> ComposeAsync(Mail mail, MailPayload payload, CancellationToken cancellationToken)
    {
        var letter = (await main.QueryAsync("SELECT is_paused, prepared, kind, show_max, when_empty FROM availability.newsletter_mail($1, $2)",
            row => (Paused: row.GetBoolean(0), Prepared: row.GetString(1), OwnHtml: row.GetString(2) == "html", WhenEmpty: row.GetString(4)), cancellationToken, mail.Id, mail.Recipient)).FirstOrDefault();
        if (letter.Prepared is null || NewsletterPage.Choose(letter.Prepared, payload.Language) is not var (content, written)) return null;
        // Próba zaczęta tuż przed zatrzymaniem wysyłki. Portal zabierze tę wiadomość z kolejki.
        if (letter.Paused) throw new MailException("paused");
        var titles = await main.QueryAsync($"SELECT {NewsletterTitle.Columns} FROM availability.newsletter_titles($1)", NewsletterTitle.Read, cancellationToken, mail.Id);
        if (titles.Count == 0 && letter.WhenEmpty == "nothing") return null;

        await LoadPostersAsync(titles, cancellationToken);
        var builder = new BodyBuilder();
        var size = 0;
        var used = new Dictionary<string, string>();
        var settings = payload.Link ?? "";
        var (html, text) = NewsletterPage.Render(content, letter.OwnHtml, titles, payload.Language, written, payload.AppName, payload.Portal ?? "", settings, payload.Stop?.Page ?? settings, title =>
        {
            if (title.Cover is not { } cover || _posters.GetValueOrDefault(cover) is not { } picture) return null;
            if (used.TryGetValue(cover, out var known)) return known;
            if (size + picture.Length > MaxPictures) return null;
            size += picture.Length;
            var part = builder.LinkedResources.Add($"{used.Count + 1}.jpg", picture, new ContentType("image", "jpeg"));
            part.ContentId = $"plakat{used.Count + 1}@filmodex";
            return used[cover] = $"cid:{part.ContentId}";
        });
        (builder.HtmlBody, builder.TextBody) = (html, text);
        var subject = string.Concat(content.Subject.Select(character => char.IsControl(character) ? ' ' : character));
        return (mail.Kind == "newsletter_test" ? (payload.Language == "en" ? "[Test] " : "[Próba] ") + subject : subject, builder.ToMessageBody());
    }

    /// <summary>Każdy odbiorca dostaje podobną listę, więc pomniejszone plakaty zostają w pamięci. Wiadomości wychodzą pojedynczo.</summary>
    private async Task LoadPostersAsync(List<NewsletterTitle> titles, CancellationToken cancellationToken)
    {
        if (_posters.Count > 300) _posters.Clear();
        var missing = titles.Select(title => title.Cover).OfType<string>().Where(cover => !_posters.ContainsKey(cover)).Distinct().ToArray();
        if (missing.Length == 0) return;
        foreach (var (cover, picture) in await catalog.QueryAsync("SELECT sha256, picture FROM catalog.covers WHERE sha256 = ANY ($1) AND picture IS NOT NULL",
            row => (row.GetString(0), row.GetString(1)), cancellationToken, new object[] { missing }))
            if (await pictures.ReadAsync(picture, cancellationToken) is { } data) _posters[cover] = SafeImage.ToMail(data, NewsletterPage.PosterWidth, NewsletterPage.PosterHeight);
    }
}
