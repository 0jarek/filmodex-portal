using System.Text.Json;
using Filmodex.Api.Http;
using Filmodex.Data;
using Filmodex.Images;
using Filmodex.Pictures;
using Npgsql;

namespace Filmodex.Api.Newsletters;

/// <summary>To, co wpisał administrator, w jednym języku. Szablon używa wstępu i zakończenia, a własny HTML tylko pola html.</summary>
public sealed record NewsletterText(string? Subject, string? Intro, string? Outro, string? Html);
public sealed record NewsletterContent(NewsletterText? Pl, NewsletterText? En);
public sealed record NewsletterDraft(int Version, string? Kind, NewsletterContent? Content, Guid[]? Titles, DateTimeOffset Since, DateTimeOffset Until, int ShowMax, string? WhenEmpty);

/// <summary>Szkice, podgląd i historia newsletterów. Wysyłką zajmuje się <see cref="NewsletterService"/>.</summary>
public sealed class NewsletterStore(
    [FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, PictureLibrary pictures, PublicUrl url, IConfiguration configuration)
{
    public const int MaxTitles = 1000;
    private const int MaxSubject = 200;
    private const int MaxText = 10_000;
    private const int MaxHtml = 200_000;
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    public async Task<object> ListAsync(CancellationToken cancellationToken) => await database.QueryAsync<object>(
        """
        SELECT n.newsletter_id, n.state, coalesce(nullif(n.content->'pl'->>'subject', ''), n.content->'en'->>'subject', ''), n.changed_at, n.scheduled_at, n.started_at, n.finished_at, n.people,
            n.sent + coalesce(m.sent, 0)::integer, n.failed + coalesce(m.failed, 0)::integer, n.skipped + coalesce(m.skipped, 0)::integer, n.error
        FROM user_data.newsletters n LEFT JOIN LATERAL (
            SELECT count(*) FILTER (WHERE m.state = 'sent') AS sent, count(*) FILTER (WHERE m.state = 'failed') AS failed, count(*) FILTER (WHERE m.state = 'skipped') AS skipped
            FROM user_data.newsletter_mails m WHERE m.newsletter_id = n.newsletter_id AND NOT m.is_test AND n.finished_at IS NULL) m ON true
        ORDER BY coalesce(n.started_at, 'infinity') DESC, n.newsletter_id DESC LIMIT 200
        """,
        row => new
        {
            newsletterId = row.GetGuid(0), state = row.GetString(1), subject = row.GetString(2), changedAt = row.GetDateTime(3), scheduledAt = row.Nullable<DateTime?>(4), startedAt = row.Nullable<DateTime?>(5),
            finishedAt = row.Nullable<DateTime?>(6), people = row.GetInt32(7), sent = row.GetInt32(8), failed = row.GetInt32(9), skipped = row.GetInt32(10), error = row.Nullable<string>(11),
        }, cancellationToken);

    /// <summary>Nowy szkic zaczyna okres tam, gdzie skończył się poprzedni newsletter, a za pierwszym razem 30 dni temu.</summary>
    public async Task<Guid> CreateAsync(CancellationToken cancellationToken) => (await database.QueryAsync(
        """
        INSERT INTO user_data.newsletters (since, until)
        SELECT least(coalesce((SELECT max(until) FROM user_data.newsletters WHERE started_at IS NOT NULL), now() - interval '30 days'), now() - interval '1 minute'), now() RETURNING newsletter_id
        """, row => row.GetGuid(0), cancellationToken)).Single();

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken) =>
        await database.ExecuteAsync("DELETE FROM user_data.newsletters WHERE newsletter_id = $1 AND state = 'draft'", cancellationToken, id) > 0;

    public async Task<object?> FindAsync(Guid id, CancellationToken cancellationToken) => (await database.QueryAsync<object>(
        """
        SELECT version, kind, content::text, titles, since, until, show_max, when_empty, state, scheduled_at, (SELECT max(until) FROM user_data.newsletters WHERE started_at IS NOT NULL AND newsletter_id <> $1)
        FROM user_data.newsletters WHERE newsletter_id = $1
        """,
        row =>
        {
            var content = JsonSerializer.Deserialize<NewsletterContent>(row.GetString(2), Json)!;
            var kind = row.GetString(1);
            return new
            {
                newsletterId = id, version = row.GetInt32(0), kind, content = new { pl = Full(content.Pl), en = Full(content.En) }, titles = row.GetFieldValue<Guid[]>(3), since = row.GetDateTime(4), until = row.GetDateTime(5),
                showMax = row.GetInt32(6), whenEmpty = row.GetString(7), state = row.GetString(8), scheduledAt = row.Nullable<DateTime?>(9), lastUntil = row.Nullable<DateTime?>(10), check = Prepare(kind, content).Check,
            };
        }, cancellationToken, id)).FirstOrDefault();

    private static object Full(NewsletterText? text) => new { subject = text?.Subject ?? "", intro = text?.Intro ?? "", outro = text?.Outro ?? "", html = text?.Html ?? "" };

    /// <returns>Nowa wersja i to, co wypadło przy czyszczeniu, albo błąd.</returns>
    public async Task<(object? Saved, ApiError? Error)> SaveAsync(Guid id, NewsletterDraft draft, CancellationToken cancellationToken)
    {
        if (draft.Kind is not ("template" or "html")) return (null, Invalid("kind"));
        if (draft.WhenEmpty is not ("text" or "nothing")) return (null, Invalid("whenEmpty"));
        if (draft.ShowMax is < 1 or > 50) return (null, Invalid("showMax"));
        if (draft.Titles is null || draft.Titles.Length > MaxTitles || draft.Titles.Distinct().Count() != draft.Titles.Length) return (null, Invalid("titles"));
        if (draft.Since >= draft.Until) return (null, new ApiError(422, "invalid_period", "Początek okresu musi być przed końcem.", "since"));
        foreach (var text in new[] { draft.Content?.Pl, draft.Content?.En })
            if (text?.Subject?.Length > MaxSubject || text?.Intro?.Length > MaxText || text?.Outro?.Length > MaxText || text?.Html?.Length > MaxHtml) return (null, new ApiError(422, "newsletter_too_long", "Treść jest za długa.", "content"));

        var content = new NewsletterContent(Plain(draft.Content?.Pl), Plain(draft.Content?.En));
        var (prepared, check) = Prepare(draft.Kind, content);
        var version = await database.QueryAsync(
            """
            UPDATE user_data.newsletters SET version = version + 1, kind = $3, content = $4::text::jsonb, prepared = $5::text::jsonb, titles = $6, since = $7, until = $8, show_max = $9, when_empty = $10, changed_at = now()
            WHERE newsletter_id = $1 AND version = $2 AND state = 'draft' RETURNING version
            """, row => row.GetInt32(0), cancellationToken, id, draft.Version, draft.Kind, JsonSerializer.Serialize(content, Json), JsonSerializer.Serialize(prepared), draft.Titles, draft.Since.ToUniversalTime(),
            draft.Until.ToUniversalTime(), draft.ShowMax, draft.WhenEmpty);
        return version.Count == 0 ? (null, new ApiError(409, "newsletter_changed", "Ten newsletter zmieniono gdzie indziej albo już wychodzi.")) : (new { version = version[0], check }, null);
    }

    /// <summary>Znaki sterujące nie mają tu sensu, a w temacie próbowałyby dopisać nagłówek maila. Baza nie przyjmuje też znaku zerowego.</summary>
    private static NewsletterText Plain(NewsletterText? text)
    {
        static string Keep(string? value, bool lines) => string.Concat((value ?? "").Select(character => !char.IsControl(character) || lines && character is '\n' or '\r' or '\t' ? character : ' '));
        return new(Keep(text?.Subject, false).Trim(), Keep(text?.Intro, true), Keep(text?.Outro, true), Keep(text?.Html, true));
    }

    /// <summary>Oczyszczona treść w językach, w których coś napisano. Check mówi administratorowi, co wypadło i czego brakuje.</summary>
    private static (Dictionary<string, NewsletterBody> Prepared, object Check) Prepare(string kind, NewsletterContent content)
    {
        var prepared = new Dictionary<string, NewsletterBody>();
        var (removed, missing) = (new List<object>(), new List<string>());
        foreach (var (language, text) in new[] { ("pl", content.Pl), ("en", content.En) })
        {
            if (text is null) continue;
            var subject = text.Subject ?? "";
            NewsletterBody body;
            if (kind == "html")
            {
                var (html, plain, dropped) = NewsletterCleaner.Clean(text.Html ?? "");
                body = new(subject, html, plain);
                removed.AddRange(dropped.Select(item => new { language, item.Kind, item.Name, item.Count }));
            }
            else
            {
                body = new(subject, NewsletterPage.Paragraphs(text.Intro ?? "") + NewsletterPage.List + NewsletterPage.Paragraphs(text.Outro ?? ""),
                    $"{text.Intro?.Trim()}\n\n{NewsletterPage.List}\n{text.Outro?.Trim()}".Trim());
            }

            var written = kind == "html" ? body.Html.Trim().Length > 0 : !string.IsNullOrWhiteSpace(text.Intro + text.Outro);
            if (subject.Length == 0 && !written) continue;
            prepared[language] = body;
            if (subject.Length == 0) missing.Add($"subject_{language}");
            if (kind == "html" && !written) missing.Add($"html_{language}");
        }

        if (prepared.Count == 0) missing.Add("content");
        return (prepared, new { removed, missing, withList = prepared.Values.All(body => body.Html.Contains(NewsletterPage.List)) });
    }

    /// <summary>Czego brakuje, żeby wysłać. Puste: wszystko jest.</summary>
    public async Task<string[]?> MissingAsync(Guid id, CancellationToken cancellationToken)
    {
        var rows = await database.QueryAsync("SELECT kind, prepared::text FROM user_data.newsletters WHERE newsletter_id = $1", row => (OwnHtml: row.GetString(0) == "html", Prepared: row.GetString(1)), cancellationToken, id);
        if (rows.Count == 0) return null;
        var bodies = JsonSerializer.Deserialize<Dictionary<string, NewsletterBody>>(rows[0].Prepared)!;
        return bodies.Count == 0 ? ["content"] : [.. bodies.Where(entry => entry.Value.Subject.Length == 0 || rows[0].OwnHtml && entry.Value.Html.Trim().Length == 0).Select(entry => entry.Key)];
    }

    /// <summary>Co doszło w tym okresie na wszystkich serwerach.</summary>
    public async Task<object> NewsAsync(Guid viewer, DateTimeOffset since, DateTimeOffset until, string? lang, CancellationToken cancellationToken)
    {
        var rows = await database.QueryAsync($"SELECT {NewsletterTitle.Columns} FROM user_data.newsletter_news(NULL, $1, $2, user_data.newsletter_servers(NULL), $3)", NewsletterTitle.Read, cancellationToken,
            since.ToUniversalTime(), until.ToUniversalTime(), MaxTitles);
        // Tytuł według wyboru osoby, która pisze newsletter. Rola user_data nie czyta katalogu.
        var shown = (await catalog.QueryAsync("SELECT id, catalog.shown_title(id, (SELECT catalog.titles_for($2, $3))) FROM unnest($1) id", row => (Id: row.GetGuid(0), Title: row.Nullable<string>(1)), cancellationToken,
            rows.Select(row => row.MediaId).ToArray(), viewer, lang ?? "")).ToDictionary(row => row.Id, row => row.Title);
        return new
        {
            total = rows.Count == 0 ? 0 : rows[0].Total,
            titles = rows.Select(row => new
            {
                mediaId = row.MediaId, type = row.Type, title = shown.GetValueOrDefault(row.MediaId) ?? row.TitlePl, year = row.Year, servers = row.Servers, episodes = row.Episodes, seasons = row.Seasons,
                coverUrl = row.Cover is null ? null : $"/api/covers/{row.Cover}", arrivedAt = row.ArrivedAt,
            }),
        };
    }

    /// <summary>Gotowy mail dla osoby, a bez niej dla kogoś, kto ma wszystkie serwery. Z osoby bierzemy tylko serwery.</summary>
    public async Task<(string Subject, string Html, string Text, int Shown, int Total, bool Skipped)?> PreviewAsync(Guid id, Guid? person, string language, CancellationToken cancellationToken)
    {
        var letter = (await database.QueryAsync("SELECT prepared::text, kind, when_empty FROM user_data.newsletters WHERE newsletter_id = $1",
            row => (Prepared: row.GetString(0), OwnHtml: row.GetString(1) == "html", WhenEmpty: row.GetString(2)), cancellationToken, id)).FirstOrDefault();
        if (letter.Prepared is null) return null;
        var (body, written) = NewsletterPage.Choose(letter.Prepared, language) ?? (new NewsletterBody("", NewsletterPage.List, NewsletterPage.List), language);
        var titles = await database.QueryAsync(
            $"SELECT t.* FROM user_data.newsletters n CROSS JOIN LATERAL (SELECT {NewsletterTitle.Columns} FROM user_data.newsletter_news(n.titles, n.since, n.until, user_data.newsletter_servers($2), n.show_max)) t WHERE n.newsletter_id = $1",
            NewsletterTitle.Read, cancellationToken, id, person is { } one ? one : (object?)null);
        var covers = titles.Select(title => title.Cover).OfType<string>().Distinct().ToArray();
        var posters = new Dictionary<string, byte[]?>();
        foreach (var (cover, picture) in await catalog.QueryAsync("SELECT sha256, picture FROM catalog.covers WHERE sha256 = ANY ($1) AND picture IS NOT NULL",
            row => (row.GetString(0), row.GetString(1)), cancellationToken, new object[] { covers }))
            posters[cover] = await pictures.ReadAsync(picture, cancellationToken) is { } webp ? SafeImage.ToMail(webp, NewsletterPage.PosterWidth, NewsletterPage.PosterHeight) : null;
        var settings = $"{url.Value}/account#newsletter";
        var (html, text) = NewsletterPage.Render(body, letter.OwnHtml, titles, language, written, configuration["App:Name"] ?? "", url.Value, settings, settings,
            title => title.Cover is { } cover && posters.GetValueOrDefault(cover) is { } picture ? $"data:image/jpeg;base64,{Convert.ToBase64String(picture)}" : null);
        return (body.Subject, html, text, titles.Count, titles.Count == 0 ? 0 : titles[0].Total, titles.Count == 0 && letter.WhenEmpty == "nothing");
    }

    public async Task<string> LanguageAsync(Guid person, CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT language FROM user_data.mail_preferences WHERE user_id = $1", row => row.GetString(0), cancellationToken, person)).FirstOrDefault() ?? "pl";

    public async Task<int> ReadersAsync(CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT count(*)::integer FROM user_data.newsletter_readers()", row => row.GetInt32(0), cancellationToken)).Single();

    public async Task<int> PaceAsync(CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT per_minute FROM user_data.newsletter_settings", row => row.GetInt32(0), cancellationToken)).Single();

    public Task SetPaceAsync(int perMinute, CancellationToken cancellationToken) => database.ExecuteAsync("UPDATE user_data.newsletter_settings SET per_minute = $1", cancellationToken, perMinute);

    // ZGODA

    /// <summary>Null: ta osoba nie dostaje newslettera.</summary>
    public async Task<DateTime?> AgreedAtAsync(Guid person, CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT agreed_at FROM user_data.newsletter_people WHERE user_id = $1 AND stopped_at IS NULL", row => (DateTime?)row.GetDateTime(0), cancellationToken, person)).FirstOrDefault();

    /// <summary>Włączony ponownie zapisuje datę nowej zgody. Zapisanie tego samego wyboru jej nie zmienia.</summary>
    public Task AgreeAsync(Guid person, bool enabled, CancellationToken cancellationToken) => enabled
        ? database.ExecuteAsync(
            "INSERT INTO user_data.newsletter_people (user_id) VALUES ($1) ON CONFLICT (user_id) DO UPDATE SET agreed_at = now(), stopped_at = NULL WHERE newsletter_people.stopped_at IS NOT NULL", cancellationToken, person)
        : database.ExecuteAsync("UPDATE user_data.newsletter_people SET stopped_at = now() WHERE user_id = $1 AND stopped_at IS NULL", cancellationToken, person);

    /// <summary>Link z maila, bez logowania. Działa też na wiadomości, które czekają w kolejce.</summary>
    public async Task<bool> StopAsync(Guid token, bool stop, CancellationToken cancellationToken) => await database.ExecuteAsync(
        """
        UPDATE user_data.newsletter_people SET agreed_at = CASE WHEN $2 OR stopped_at IS NULL THEN agreed_at ELSE now() END, stopped_at = CASE WHEN $2 THEN coalesce(stopped_at, now()) END WHERE token = $1
        """, cancellationToken, token, stop) > 0;

    public static ApiError Invalid(string field) => new(422, "invalid_data", "Brak pola albo ma złą wartość.", field);
}
