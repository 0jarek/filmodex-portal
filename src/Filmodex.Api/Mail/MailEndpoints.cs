using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;

namespace Filmodex.Api.Mail;

public sealed record SmtpRequest(
    string? Host, int Port, string? Security, string? Username, string? Password, string? SenderAddress, string? SenderName);

public sealed record TestMailRequest(string? Email, string? Language);

public static class MailEndpoints
{
    public static void MapMail(this IEndpointRouteBuilder app)
    {
        var mail = app.MapGroup("/api/admin/mail").RequireAuthorization(SessionAuthentication.MainAdmin);
        mail.MapGet("", async (MailQueue queue, CancellationToken cancellationToken) =>
            new { settings = await queue.GetSettingsAsync(cancellationToken), log = await queue.LogAsync(cancellationToken) });
        mail.MapPut("", SaveAsync);
        mail.MapDelete("", async Task<IResult> (
            ClaimsPrincipal user, MailQueue queue, AccountStore accounts, AuditLog audit, CancellationToken cancellationToken) =>
        {
            // Bez poczty nikt nie dostałby linku, więc publiczna rejestracja nie miałaby sensu.
            await accounts.SetPublicRegistrationAsync(false, cancellationToken);
            await queue.DeleteSettingsAsync(cancellationToken);
            await audit.WriteAsync(user.Id(), "smtp_removed", cancellationToken);
            return Results.NoContent();
        });
        mail.MapPost("/test", async Task<IResult> (
            TestMailRequest request, ClaimsPrincipal user, MailQueue queue, AuditLog audit, CancellationToken cancellationToken) =>
        {
            if (AccountRules.Email(request.Email) is not { } email) return AccountRules.InvalidEmail;
            if (!await queue.EnqueueAsync("test", email, null, request.Language, TimeSpan.FromHours(1), cancellationToken)) return NotConfigured;
            await audit.WriteAsync(user.Id(), "smtp_tested", cancellationToken);
            return Results.Accepted();
        });
    }

    public static ApiError NotConfigured => new(409, "mail_not_configured", "Poczta nie jest skonfigurowana.");

    private static async Task<IResult> SaveAsync(
        SmtpRequest request, ClaimsPrincipal user, MailQueue queue, AuditLog audit, CancellationToken cancellationToken)
    {
        var host = request.Host?.Trim() ?? "";
        if (host.Length > 253 || Uri.CheckHostName(host) == UriHostNameType.Unknown) return Invalid("host");
        if (request.Port is < 1 or > 65535) return Invalid("port");
        if (request.Security is not ("starttls" or "tls" or "none")) return Invalid("security");
        var username = request.Username?.Trim() is { Length: > 0 } name ? name : null;
        if (username?.Length > 254 || request.Password?.Length > 1000) return Invalid("username");
        if (username is not null && request.Security == "none")
            return new ApiError(422, "smtp_needs_encryption", "Bez szyfrowania nie można podać loginu i hasła.");
        if (AccountRules.Email(request.SenderAddress) is not { } sender) return AccountRules.InvalidEmail;
        var senderName = request.SenderName?.Trim() ?? "";
        if (senderName.Length > 100 || senderName.Any(char.IsControl)) return Invalid("senderName");

        var error = await queue.SaveSettingsAsync(
            new SmtpSettings(host, request.Port, request.Security, username, sender, senderName, false), request.Password, cancellationToken);
        if (error is not null) return new ApiError(409, error, "Nie zapisano ustawień poczty.");
        await audit.WriteAsync(user.Id(), "smtp_changed", cancellationToken, details: new { host, port = request.Port, security = request.Security });
        return Results.NoContent();
    }

    private static ApiError Invalid(string field) => new(422, "invalid_data", "Brak pola albo ma złą wartość.", field);
}
