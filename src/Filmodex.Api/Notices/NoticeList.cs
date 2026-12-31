using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Mail;
using Filmodex.Api.Requests;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Notices;

/// <param name="Batches">Które powiadomienia są przeczytane. Null: wszystkie.</param>
public sealed record ReadRequest(Guid[]? Batches);
/// <param name="Order">Kolejność wersji: pl, en i original, każda raz. Null: portal wybiera sam.</param>
/// <param name="Language">Język strony. Zapisywany tylko wtedy, gdy portal jeszcze go nie zna.</param>
public sealed record TitlesRequest(string[]? Order, string? Language);

public sealed record MailChoice(string[]? Topics, bool Daily, string? TimeZone, string? Language);

/// <summary>Dzwonek w portalu i wybór maili. Co wolno pokazać, decyduje baza przy każdym odczycie (user_data.notice_rows).</summary>
public sealed class NoticeList([FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database)
{
    /// <summary>Tyle tytułów wymieniamy w jednym powiadomieniu.</summary>
    private const int MaxItems = 12;
    private const int MaxBatches = 100;
    private static readonly string[] Everyone = ["requests", "watchlist", "tracking", "linked", "groups"];

    public static string[] TopicsFor(ClaimsPrincipal user) =>
    [
        .. Everyone,
        .. user.IsMainAdmin() || user.OwnInstances().Length > 0 ? ["new_requests", "servers"] : Array.Empty<string>(),
        .. user.CanModerate() ? ["moderation"] : Array.Empty<string>(),
        .. user.IsMainAdmin() ? ["backups"] : Array.Empty<string>(),
    ];

    public async Task<int> UnreadAsync(Guid viewer, CancellationToken cancellationToken) => (await database.QueryAsync(
        "SELECT CASE WHEN EXISTS (SELECT FROM user_data.notices WHERE user_id = $1 AND read_at IS NULL) THEN (SELECT count(DISTINCT batch)::integer FROM user_data.notice_rows($1) WHERE read_at IS NULL) ELSE 0 END",
        row => row.GetInt32(0), cancellationToken, viewer)).Single();

    public async Task<IEnumerable<object>> ListAsync(Guid viewer, string? lang, CancellationToken cancellationToken)
    {
        var rows = await database.QueryAsync(
            """
            SELECT batch, kind, created_at, read_at IS NULL, happened_at, server, request_id, media_id, CASE WHEN $2 = 'en' THEN title_en ELSE title_pl END, year, seasons, CASE WHEN kind = 'request_rejected' THEN reason END, amount,
                season, episode, episode_end, premiere, day, old_day, list_id, list_name
            FROM user_data.notice_rows($1) ORDER BY created_at DESC, notice_id
            """,
            row => new
            {
                Batch = row.GetGuid(0), Kind = row.GetString(1), CreatedAt = row.GetDateTime(2), Unread = row.GetBoolean(3), HappenedAt = row.Nullable<DateTime?>(4), Server = row.Nullable<string>(5),
                RequestId = row.Nullable<Guid?>(6), MediaId = row.Nullable<Guid?>(7), Title = row.Nullable<string>(8), Year = row.Nullable<int?>(9), Seasons = row.Nullable<int[]>(10),
                Reason = row.Nullable<string>(11), Amount = row.Nullable<int?>(12),
                Season = row.Nullable<int?>(13), First = row.Nullable<int?>(14), Last = row.Nullable<int?>(15), Premiere = row.Nullable<string>(16), Day = row.Nullable<DateOnly?>(17), OldDay = row.Nullable<DateOnly?>(18),
                ListId = row.Nullable<Guid?>(19), ListName = row.Nullable<string>(20),
            }, cancellationToken, viewer, lang ?? "");
        return rows.GroupBy(row => row.Batch).Take(MaxBatches).Select(batch =>
        {
            var newest = batch.First();
            return new
            {
                batch = batch.Key, kind = newest.Kind, createdAt = newest.CreatedAt, unread = batch.Any(row => row.Unread), happenedAt = newest.HappenedAt, amount = newest.Kind == "moderation" ? newest.Amount : null,
                // Tylko własna lista, gdy decyzję podjął moderator.
                list = newest.ListId is { } list ? new { listId = list, name = newest.ListName } : null,
                servers = batch.Select(row => row.Server).OfType<string>().Distinct(), count = batch.Count(),
                items = newest.RequestId is null && newest.MediaId is null ? [] : batch.Take(MaxItems).Select(row => new { requestId = row.RequestId, mediaId = row.MediaId, title = row.Title, year = row.Year, seasons = row.Seasons ?? [], reason = row.Reason,
                    // Śledzenie: sezon bez numerów odcinków to cały sezon.
                    season = row.Season, first = row.First, last = row.Last, count = row.Amount, premiere = row.Premiere, day = row.Day, oldDay = row.OldDay }),
            };
        });
    }

    public Task ReadAsync(Guid viewer, Guid[]? batches, CancellationToken cancellationToken) => database.ExecuteAsync(
        "UPDATE user_data.notices SET read_at = now() WHERE user_id = $1 AND read_at IS NULL AND ($2::uuid[] IS NULL OR batch = ANY ($2))", cancellationToken, viewer, batches);

    public async Task<(string[] Topics, bool Daily, bool Stopped, string Language)> ChoiceAsync(Guid viewer, CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT topics, daily, stopped_at IS NOT NULL, language FROM user_data.mail_preferences WHERE user_id = $1",
            row => (row.GetFieldValue<string[]>(0), row.GetBoolean(1), row.GetBoolean(2), row.GetString(3)), cancellationToken, viewer))
        .DefaultIfEmpty((["requests"], false, false, "")).Single();

    /// <summary>Zapisanie wyboru w portalu przywraca też maile wyłączone linkiem.</summary>
    public Task SaveChoiceAsync(Guid viewer, string[] topics, bool daily, string timeZone, string language, CancellationToken cancellationToken) => database.ExecuteAsync(
        """
        INSERT INTO user_data.mail_preferences (user_id, topics, daily, time_zone, language) VALUES ($1, $2, $3, $4, $5)
        ON CONFLICT (user_id) DO UPDATE SET topics = excluded.topics, daily = excluded.daily, time_zone = excluded.time_zone, language = excluded.language, stopped_at = NULL
        """, cancellationToken, viewer, topics, daily, timeZone, language);

    public Task SaveLanguageAsync(Guid viewer, string language, CancellationToken cancellationToken) => database.ExecuteAsync(
        "INSERT INTO user_data.mail_preferences (user_id, language) VALUES ($1, $2) ON CONFLICT (user_id) DO UPDATE SET language = excluded.language", cancellationToken, viewer, language);

    /// <summary>Kolejność wersji tytułu, którą ułożyła ta osoba. Null: nic nie ustawiła, więc decyduje język strony.</summary>
    public async Task<string[]?> TitlesAsync(Guid viewer, CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT titles FROM user_data.mail_preferences WHERE user_id = $1", row => row.GetString(0), cancellationToken, viewer)).FirstOrDefault() is { } titles and not "portal" ? titles.Split(',') : null;

    public Task SaveTitlesAsync(Guid viewer, string[]? order, string language, CancellationToken cancellationToken) => database.ExecuteAsync(
        "INSERT INTO user_data.mail_preferences (user_id, titles, language) VALUES ($1, $2, $3) ON CONFLICT (user_id) DO UPDATE SET titles = excluded.titles", cancellationToken, viewer, order is null ? "portal" : string.Join(',', order), language);

    /// <summary>Link z maila. Działa bez logowania, także na maile, które już czekają w kolejce.</summary>
    public async Task<bool> StopAsync(Guid token, bool stop, CancellationToken cancellationToken) => await database.ExecuteAsync(
        "UPDATE user_data.mail_preferences SET stopped_at = CASE WHEN $2 THEN coalesce(stopped_at, now()) END WHERE token = $1", cancellationToken, token, stop) > 0;

    /// <summary>Prośby, powiadomienia i wybór maili usuniętego konta.</summary>
    public static async Task ForgetPersonAsync(NpgsqlDataSource database, Guid userId, CancellationToken cancellationToken)
    {
        foreach (var table in new[] { "request_people", "notices", "notice_mails", "mail_preferences" })
            await database.ExecuteAsync($"DELETE FROM user_data.{table} WHERE user_id = $1", cancellationToken, userId);
    }
}

public static class NoticeEndpoints
{
    public static void MapNotices(this IEndpointRouteBuilder app)
    {
        var notices = app.MapGroup("/api/notices");
        notices.MapGet("", (ClaimsPrincipal user, NoticeList all, CancellationToken cancellationToken, string? lang = null) => all.ListAsync(user.Id(), lang, cancellationToken));
        // Liczby do menu.
        notices.MapGet("/summary", async (ClaimsPrincipal user, NoticeList all, TitleRequests requests, CancellationToken cancellationToken) =>
        {
            var servers = RequestEndpoints.Managed(user);
            return new
            {
                unread = await all.UnreadAsync(user.Id(), cancellationToken),
                newRequests = servers is { Length: 0 } ? 0 : await requests.NewCountAsync(servers, cancellationToken),
                language = (await all.ChoiceAsync(user.Id(), cancellationToken)).Language,
            };
        });
        notices.MapPost("/read", async (ReadRequest request, ClaimsPrincipal user, NoticeList all, CancellationToken cancellationToken) =>
        {
            await all.ReadAsync(user.Id(), request.Batches, cancellationToken);
            return Results.NoContent();
        });

        app.MapGet("/api/account/mail", async (ClaimsPrincipal user, NoticeList all, MailQueue mail, [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource identity, CancellationToken cancellationToken) =>
        {
            var (topics, daily, stopped, _) = await all.ChoiceAsync(user.Id(), cancellationToken);
            var available = NoticeList.TopicsFor(user);
            var verified = await identity.QueryAsync("SELECT email_verified_at IS NOT NULL FROM identity.users WHERE user_id = $1", row => row.GetBoolean(0), cancellationToken, user.Id());
            return new
            {
                canMail = !user.IsTestAccount() && await mail.IsConfiguredAsync(cancellationToken), verified = verified.Single(), available, topics = topics.Intersect(available), daily, stopped,
            };
        });
        app.MapPut("/api/account/mail", async Task<IResult> (MailChoice choice, ClaimsPrincipal user, NoticeList all, MailQueue mail, CancellationToken cancellationToken) =>
        {
            if (!await mail.IsConfiguredAsync(cancellationToken)) return MailEndpoints.NotConfigured;
            if (choice.Topics is null || choice.Topics.Except(NoticeList.TopicsFor(user)).Any()) return TitleRequests.Invalid("topics");
            var zone = choice.TimeZone is { Length: <= 60 } name && TimeZoneInfo.TryFindSystemTimeZoneById(name, out _) ? name : "Europe/Warsaw";
            await all.SaveChoiceAsync(user.Id(), [.. choice.Topics.Distinct()], choice.Daily, zone, choice.Language == "en" ? "en" : "pl", cancellationToken);
            return Results.NoContent();
        });
        // Język maili idzie za językiem strony.
        app.MapPut("/api/account/language", async Task<IResult> (LanguageRequest request, ClaimsPrincipal user, NoticeList all, CancellationToken cancellationToken) =>
        {
            if (request.Language is not ("pl" or "en")) return TitleRequests.Invalid("language");
            await all.SaveLanguageAsync(user.Id(), request.Language, cancellationToken);
            return Results.NoContent();
        });

        app.MapGet("/api/account/titles", async (ClaimsPrincipal user, NoticeList all, CancellationToken cancellationToken) => new { order = await all.TitlesAsync(user.Id(), cancellationToken) });
        app.MapPut("/api/account/titles", async Task<IResult> (TitlesRequest request, ClaimsPrincipal user, NoticeList all, CancellationToken cancellationToken) =>
        {
            if (request.Order is { } order && !order.Order(StringComparer.Ordinal).SequenceEqual(["en", "original", "pl"])) return TitleRequests.Invalid("order");
            await all.SaveTitlesAsync(user.Id(), request.Order, request.Language == "en" ? "en" : "pl", cancellationToken);
            return Results.NoContent();
        });

        // Programy pocztowe wysyłają tu puste POST z nagłówka List-Unsubscribe, a strona portalu to samo po otwarciu linku.
        var stop = app.MapGroup("/api/unsubscribe/{token:guid}").AllowAnonymous();
        stop.MapPost("", (Guid token, NoticeList all, CancellationToken cancellationToken) => StopAsync(all, token, true, cancellationToken));
        stop.MapPost("/undo", (Guid token, NoticeList all, CancellationToken cancellationToken) => StopAsync(all, token, false, cancellationToken));
    }

    private static async Task<IResult> StopAsync(NoticeList all, Guid token, bool stop, CancellationToken cancellationToken) =>
        await all.StopAsync(token, stop, cancellationToken) ? Results.NoContent() : new ApiError(404, "not_found", "Ten link już nie działa.");
}
