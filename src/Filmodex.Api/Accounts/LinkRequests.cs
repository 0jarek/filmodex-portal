using System.Threading.Channels;
using Filmodex.Api.Http;
using Filmodex.Api.Mail;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Accounts;

public sealed record LinkRequest(string Kind, string Email, string? Language);

/// <summary>
/// Prośby niezalogowanych o reset hasła i rejestrację. Żądanie tylko odkłada prośbę, a baza jest sprawdzana
/// w tle. Dzięki temu ani odpowiedź, ani jej czas nie zależą od tego, czy konto istnieje.
/// </summary>
public sealed class LinkRequests(
    AccountStore accounts, MailQueue mail, RateLimiter limiter,
    [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database, ILogger<LinkRequests> logger) : BackgroundService
{
    private readonly Channel<LinkRequest> _requests =
        Channel.CreateBounded<LinkRequest>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropWrite });

    public void Add(LinkRequest request) => _requests.Writer.TryWrite(request);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var request in _requests.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await HandleAsync(request, stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Nie udało się obsłużyć prośby o link");
            }
        }
    }

    private async Task HandleAsync(LinkRequest request, CancellationToken cancellationToken)
    {
        if (!await mail.IsConfiguredAsync(cancellationToken)) return;
        // Limit na adres jest cichy, bo jego przekroczenie nie może nic zdradzić.
        var email = AccountRules.Normalize(request.Email);
        if (await limiter.HitAsync($"mail:{email}", 5, TimeSpan.FromHours(1), cancellationToken) is not null) return;

        var user = (await database.QueryAsync(
            "SELECT user_id, email, blocked_at IS NULL AND NOT is_test_account FROM identity.users WHERE email_normalized = $1",
            row => (Id: row.GetGuid(0), Email: row.GetString(1), Active: row.GetBoolean(2)), cancellationToken, email)).FirstOrDefault();
        var exists = user.Email is not null;
        if (request.Kind == "reset")
        {
            if (!user.Active) return;
            var lifetime = TimeSpan.FromHours(1);
            var token = await accounts.CreateLinkAsync("reset", user.Email!, user.Id, null, true, lifetime, cancellationToken);
            await mail.EnqueueAsync("reset", user.Email!, mail.Link("reset", token), request.Language, lifetime, cancellationToken);
        }
        else if (exists)
        {
            if (user.Active) await mail.EnqueueAsync("account_exists", user.Email!, null, request.Language, TimeSpan.FromHours(24), cancellationToken);
        }
        else if (await accounts.PublicRegistrationAsync(cancellationToken))
        {
            var lifetime = TimeSpan.FromHours(24);
            var token = await accounts.CreateLinkAsync("invitation", request.Email, null, null, true, lifetime, cancellationToken);
            await mail.EnqueueAsync("registration", request.Email, mail.Link("join", token), request.Language, lifetime, cancellationToken);
        }
    }
}
