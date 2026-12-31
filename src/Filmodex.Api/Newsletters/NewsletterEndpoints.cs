using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Mail;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Newsletters;

/// <param name="At">Null: od razu.</param>
public sealed record NewsletterStart(DateTimeOffset? At);
public sealed record NewsletterState(string? State);
public sealed record NewsletterPace(int PerMinute);
public sealed record NewsletterConsent(bool Enabled);

public static class NewsletterEndpoints
{
    /// <summary>Podgląd jest w ramce, która nie uruchamia skryptów i niczego nie pobiera, także gdyby czyszczenie coś przepuściło.</summary>
    private const string PreviewPolicy = "sandbox; default-src 'none'; img-src data:; style-src 'unsafe-inline'; form-action 'none'; base-uri 'none'; frame-ancestors 'self'";

    public static void MapNewsletters(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/admin/newsletters").RequireAuthorization(SessionAuthentication.MainAdmin);
        admin.MapGet("", async (NewsletterStore store, MailQueue mail, CancellationToken cancellationToken) => new
        {
            canMail = await mail.IsConfiguredAsync(cancellationToken), readers = await store.ReadersAsync(cancellationToken), perMinute = await store.PaceAsync(cancellationToken),
            newsletters = await store.ListAsync(cancellationToken),
        });
        admin.MapPost("", async (NewsletterStore store, CancellationToken cancellationToken) => new { newsletterId = await store.CreateAsync(cancellationToken) });
        admin.MapPut("/settings", async Task<IResult> (NewsletterPace request, NewsletterStore store, CancellationToken cancellationToken) =>
        {
            if (request.PerMinute is < 1 or > 600) return NewsletterStore.Invalid("perMinute");
            await store.SetPaceAsync(request.PerMinute, cancellationToken);
            return Results.NoContent();
        });
        admin.MapGet("/news", async Task<IResult> (ClaimsPrincipal user, DateTimeOffset since, DateTimeOffset until, NewsletterStore store, CancellationToken cancellationToken, string? lang = null) =>
            since >= until ? new ApiError(422, "invalid_period", "Początek okresu musi być przed końcem.", "since") : Results.Ok(await store.NewsAsync(user.Id(), since, until, lang, cancellationToken)));
        admin.MapGet("/{id:guid}", async Task<IResult> (Guid id, NewsletterStore store, CancellationToken cancellationToken) => await store.FindAsync(id, cancellationToken) is { } found ? Results.Ok(found) : NotFound);
        admin.MapPut("/{id:guid}", async Task<IResult> (Guid id, NewsletterDraft draft, NewsletterStore store, CancellationToken cancellationToken) =>
        {
            var (saved, error) = await store.SaveAsync(id, draft, cancellationToken);
            return error is null ? Results.Ok(saved) : error;
        });
        admin.MapDelete("/{id:guid}", async Task<IResult> (Guid id, NewsletterStore store, CancellationToken cancellationToken) => await store.DeleteAsync(id, cancellationToken) ? Results.NoContent() : NotFound);
        admin.MapGet("/{id:guid}/preview", async Task<IResult> (Guid id, HttpContext context, NewsletterStore store, CancellationToken cancellationToken, Guid? person = null, string? lang = null) =>
        {
            if (await store.PreviewAsync(id, person, await LanguageAsync(store, person, lang, cancellationToken), cancellationToken) is not { } preview) return NotFound;
            context.Response.Headers.ContentSecurityPolicy = PreviewPolicy;
            // Nowe okno jest w tej ramce zablokowane, więc klik w link nic nie robi. Bez tego podgląd zastąpiłaby strona błędu.
            return Results.Content(preview.Html.Replace("<head>", "<head><base target=\"_blank\">", StringComparison.Ordinal), "text/html; charset=utf-8");
        });
        admin.MapGet("/{id:guid}/summary", async Task<IResult> (Guid id, NewsletterStore store, CancellationToken cancellationToken, Guid? person = null, string? lang = null) =>
        {
            var language = await LanguageAsync(store, person, lang, cancellationToken);
            return await store.PreviewAsync(id, person, language, cancellationToken) is { } preview
                ? Results.Ok(new { language, subject = preview.Subject, text = preview.Text, shown = preview.Shown, total = preview.Total, skipped = preview.Skipped }) : NotFound;
        });
        admin.MapPost("/{id:guid}/test", async Task<IResult> (Guid id, HttpContext context, ClaimsPrincipal user, NewsletterStore store, NewsletterService service, RateLimiter limiter, CancellationToken cancellationToken, string? lang = null) =>
        {
            if (await store.MissingAsync(id, cancellationToken) is not { } missing) return NotFound;
            if (missing.Length > 0) return Incomplete(missing);
            if (await limiter.HitAsync($"newsletter-test:{user.Id()}", 30, TimeSpan.FromHours(1), cancellationToken) is { } wait) return ApiError.TooManyRequests(context, wait);
            return await service.TestAsync(id, user.Id(), lang == "en" ? "en" : "pl", cancellationToken) is { } error ? error : Results.Accepted();
        });
        admin.MapPost("/{id:guid}/send", async Task<IResult> (Guid id, NewsletterStart request, ClaimsPrincipal user, NewsletterStore store, NewsletterService service, MailQueue mail, AuditLog audit, CancellationToken cancellationToken) =>
        {
            if (await store.MissingAsync(id, cancellationToken) is not { } missing) return NotFound;
            if (missing.Length > 0) return Incomplete(missing);
            if (!await mail.IsReadyAsync(cancellationToken)) return MailEndpoints.NotConfigured;
            if (request.At is { } at && (at <= DateTimeOffset.UtcNow || at > DateTimeOffset.UtcNow.AddYears(1))) return new ApiError(422, "invalid_send_time", "Podaj godzinę w przyszłości.", "at");
            if (request.At is null && await store.ReadersAsync(cancellationToken) == 0) return new ApiError(409, "newsletter_no_readers", "Nikt nie włączył newslettera.");
            if (await service.StartAsync(id, request.At, cancellationToken) is { } error) return error;
            await audit.WriteAsync(user.Id(), request.At is null ? "newsletter_started" : "newsletter_scheduled", cancellationToken);
            return Results.NoContent();
        });
        admin.MapPut("/{id:guid}/state", async Task<IResult> (Guid id, NewsletterState request, ClaimsPrincipal user, NewsletterService service, AuditLog audit, CancellationToken cancellationToken) =>
        {
            if (request.State is not ("paused" or "sending" or "stopped" or "draft")) return NewsletterStore.Invalid("state");
            if (await service.ChangeAsync(id, request.State, cancellationToken) is { } error) return error;
            await audit.WriteAsync(user.Id(), request.State switch { "paused" => "newsletter_paused", "sending" => "newsletter_resumed", "stopped" => "newsletter_stopped", _ => "newsletter_unscheduled" }, cancellationToken);
            return Results.NoContent();
        });

        // Zgoda. Zmienić ją może tylko ta osoba.
        app.MapGet("/api/account/newsletter", async (ClaimsPrincipal user, NewsletterStore store, MailQueue mail, [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource identity, CancellationToken cancellationToken) =>
        {
            var agreedAt = await store.AgreedAtAsync(user.Id(), cancellationToken);
            var verified = await identity.QueryAsync("SELECT email_verified_at IS NOT NULL FROM identity.users WHERE user_id = $1", row => row.GetBoolean(0), cancellationToken, user.Id());
            return new { canMail = !user.IsTestAccount() && await mail.IsConfiguredAsync(cancellationToken), verified = verified.Single(), enabled = agreedAt is not null, agreedAt };
        });
        app.MapPut("/api/account/newsletter", async Task<IResult> (NewsletterConsent request, ClaimsPrincipal user, NewsletterStore store, CancellationToken cancellationToken) =>
        {
            if (user.IsTestAccount()) return AccountRules.TestAccount;
            await store.AgreeAsync(user.Id(), request.Enabled, cancellationToken);
            return Results.NoContent();
        });
        var stop = app.MapGroup("/api/unsubscribe/newsletter/{token:guid}").AllowAnonymous();
        stop.MapPost("", (Guid token, NewsletterStore store, CancellationToken cancellationToken) => StopAsync(store, token, true, cancellationToken));
        stop.MapPost("/undo", (Guid token, NewsletterStore store, CancellationToken cancellationToken) => StopAsync(store, token, false, cancellationToken));
    }

    private static async Task<string> LanguageAsync(NewsletterStore store, Guid? person, string? lang, CancellationToken cancellationToken) =>
        lang is "pl" or "en" ? lang : person is { } one ? await store.LanguageAsync(one, cancellationToken) : "pl";

    private static async Task<IResult> StopAsync(NewsletterStore store, Guid token, bool stop, CancellationToken cancellationToken) =>
        await store.StopAsync(token, stop, cancellationToken) ? Results.NoContent() : new ApiError(404, "not_found", "Ten link już nie działa.");

    private static ApiError NotFound => new(404, "not_found", "Nie ma takiego newslettera.");
    private static ApiError Incomplete(string[] missing) => new(422, "newsletter_incomplete", "Newsletter nie ma tematu albo treści.", missing);
}
