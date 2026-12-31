using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Movies;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Personal;

public sealed record SubscriptionRequest(string? Service, bool Subscribed);

/// <param name="Visibility">Null: bez zmiany. To samo dotyczy drugiego pola.</param>
public sealed record SubscriptionSettingsRequest(string? Visibility, bool? Free);

/// <summary>Serwis z logo do pokazania. Service to klucz wspólny dla odmian tej samej platformy.</summary>
public sealed record ShownService(string Service, string Name, string? LogoUrl);

/// <summary>Co ta osoba ma opłacone. Free: liczą się też serwisy bezpłatne i z reklamami.</summary>
public sealed record OwnSubscriptions(string[] Services, bool Free)
{
    public bool Any => Services.Length > 0 || Free;

    /// <summary>Warunek na ofertę o.</summary>
    /// <param name="services">Miejsce parametru z listą serwisów.</param>
    public string Fits(string services) => $"(o.kind = 'flatrate' AND o.service = ANY ({services}){(Free ? " OR o.kind IN ('free', 'ads')" : "")})";
}

/// <summary>
/// Subskrypcje serwisów VOD. Kto czyje widzi, decyduje funkcja user_data.visible_subscriptions, także dla administratorów.
/// Kto ich nie pokazuje i kto żadnych nie ma, wygląda tak samo: po prostu nie ma go w odpowiedzi. Zmian nie zapisujemy w dzienniku.
/// </summary>
public sealed class Subscriptions([FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database, [FromKeyedServices(DbRole.Search)] NpgsqlDataSource catalog)
{
    private const int MaxServices = 100, MaxPeople = 200;

    private static ApiError Invalid(string field) => new(422, "invalid_data", "Brak pola albo ma złą wartość.", field);

    public static void Map(IEndpointRouteBuilder app)
    {
        var own = app.MapGroup("/api/account/subscriptions");
        own.MapGet("", async (ClaimsPrincipal user, Subscriptions subscriptions, CancellationToken cancellationToken) => await subscriptions.StateAsync(user.Id(), cancellationToken));
        own.MapPut("", async Task<IResult> (SubscriptionRequest request, ClaimsPrincipal user, Subscriptions subscriptions, CancellationToken cancellationToken) =>
            string.IsNullOrEmpty(request.Service) ? Invalid("service") : await subscriptions.SaveAsync(user.Id(), request.Service, request.Subscribed, cancellationToken) switch
            {
                Saved.Unknown => Invalid("service"),
                Saved.Full => new ApiError(409, "too_many_subscriptions", "Lista subskrypcji jest pełna.", "service"),
                _ => Results.NoContent(),
            });
        own.MapPut("/settings", async Task<IResult> (SubscriptionSettingsRequest request, ClaimsPrincipal user, Subscriptions subscriptions, CancellationToken cancellationToken) =>
        {
            if (request.Visibility is not (null or "me" or "friends" or "everyone")) return Invalid("visibility");
            await subscriptions.SaveSettingsAsync(user.Id(), request, cancellationToken);
            return Results.NoContent();
        });

        // Numery osób są w treści, żeby nie trafiły do logów WWW. Dlatego odczyt to POST.
        app.MapPost("/api/subscriptions", async Task<IResult> (AvatarsRequest request, ClaimsPrincipal user, HttpContext context, Subscriptions subscriptions, CancellationToken cancellationToken) =>
        {
            if (request.People is not { Length: > 0 and <= MaxPeople } people) return Invalid("people");
            context.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(new { subscriptions = await subscriptions.VisibleAsync(user.Id(), people, cancellationToken) });
        });
    }

    public async Task<OwnSubscriptions> OwnAsync(Guid user, CancellationToken cancellationToken) => (await database.QueryAsync(
        "SELECT ARRAY(SELECT service FROM user_data.subscriptions WHERE user_id = $1 ORDER BY service), coalesce((SELECT subscription_free FROM user_data.preferences WHERE user_id = $1), false)",
        row => new OwnSubscriptions(row.GetFieldValue<string[]>(0), row.GetBoolean(1)), cancellationToken, user)).Single();

    /// <summary>Własne serwisy, w których można obejrzeć te tytuły. Każdy serwis raz.</summary>
    public async Task<Dictionary<Guid, ShownService[]>> OfTitlesAsync(OwnSubscriptions own, Guid[] titles, CancellationToken cancellationToken) => !own.Any || titles.Length == 0 ? [] : (await catalog.QueryAsync(
        $"""
        SELECT DISTINCT ON (o.media_id, o.service) o.media_id, o.service, o.name, l.path FROM catalog.vod_offers o JOIN catalog.vod v ON v.media_id = o.media_id AND v.status = 'available'
        LEFT JOIN catalog.vod_ready_logos l ON l.path = o.logo WHERE o.media_id = ANY ($1) AND {own.Fits("$2")} ORDER BY o.media_id, o.service, length(o.name), o.name
        """, row => (Title: row.GetGuid(0), Service: Shown(row.GetString(1), row.GetString(2), row.Nullable<string>(3))), cancellationToken, titles, own.Services))
        .GroupBy(row => row.Title).ToDictionary(title => title.Key, title => title.Select(row => row.Service).ToArray());

    /// <summary>Logotypy serwisów. Nazwa jest z TMDB, a gdy TMDB już serwisu nie zna, zostaje podana.</summary>
    public async Task<ShownService[]> DescribeAsync(IEnumerable<(string Service, string Name)> services, CancellationToken cancellationToken)
    {
        var wanted = services.DistinctBy(service => service.Service).ToArray();
        if (wanted.Length == 0) return [];
        var known = (await catalog.QueryAsync("SELECT s.service, s.name, l.path FROM catalog.services s LEFT JOIN catalog.vod_ready_logos l ON l.path = s.logo WHERE s.service = ANY ($1)",
            row => Shown(row.GetString(0), row.GetString(1), row.Nullable<string>(2)), cancellationToken, [wanted.Select(service => service.Service).ToArray()])).ToDictionary(service => service.Service);
        return [.. wanted.Select(service => known.GetValueOrDefault(service.Service) ?? new ShownService(service.Service, service.Name, null))];
    }

    private static ShownService Shown(string service, string name, string? logo) => new(service, name, logo is null ? null : LogoEndpoints.Url(logo));

    private async Task<object> VisibleAsync(Guid viewer, Guid[] people, CancellationToken cancellationToken)
    {
        var rows = await database.QueryAsync("SELECT user_id, service, name FROM user_data.visible_subscriptions($1, $2) ORDER BY name",
            row => (Person: row.GetGuid(0), Service: row.GetString(1), Name: row.GetString(2)), cancellationToken, viewer, people);
        var services = (await DescribeAsync(rows.Select(row => (row.Service, row.Name)), cancellationToken)).ToDictionary(service => service.Service);
        return rows.GroupBy(row => row.Person).Select(person => new { personId = person.Key, services = person.Select(row => services[row.Service]) });
    }

    private async Task<object> StateAsync(Guid user, CancellationToken cancellationToken)
    {
        var mine = await database.QueryAsync("SELECT service, name FROM user_data.subscriptions WHERE user_id = $1 ORDER BY name", row => (Service: row.GetString(0), Name: row.GetString(1)), cancellationToken, user);
        var (visibility, free) = (await database.QueryAsync(
            "SELECT coalesce((SELECT subscription_visibility FROM user_data.preferences WHERE user_id = $1), 'me'), coalesce((SELECT subscription_free FROM user_data.preferences WHERE user_id = $1), false)",
            row => (row.GetString(0), row.GetBoolean(1)), cancellationToken, user)).Single();
        var services = await catalog.QueryAsync("SELECT s.service, s.name, l.path, s.names, s.titles FROM catalog.services s LEFT JOIN catalog.vod_ready_logos l ON l.path = s.logo ORDER BY s.titles DESC, s.name",
            row => new { service = row.GetString(0), name = row.GetString(1), logoUrl = row.IsDBNull(2) ? null : LogoEndpoints.Url(row.GetString(2)), names = row.GetFieldValue<string[]>(3), titles = row.GetInt32(4) }, cancellationToken);
        var (enabled, country) = (await catalog.QueryAsync("SELECT enabled, country FROM catalog.vod_settings", row => (row.GetBoolean(0), row.GetString(1)), cancellationToken)).Single();
        return new
        {
            enabled, country, visibility, free, services,
            own = mine.Select(service => service.Service),
            // Serwis, którego TMDB już nie podaje. Zostaje na liście, żeby dało się go odznaczyć.
            gone = mine.Where(service => services.TrueForAll(known => known.service != service.Service)).Select(service => new { service = service.Service, name = service.Name }),
        };
    }

    /// <summary>Unknown: portal nie zna takiego serwisu. Odznaczyć można każdy, a ponowny wybór tego samego się udaje.</summary>
    private enum Saved { Done, Unknown, Full }

    private async Task<Saved> SaveAsync(Guid user, string service, bool subscribed, CancellationToken cancellationToken)
    {
        if (!subscribed)
        {
            await database.ExecuteAsync("DELETE FROM user_data.subscriptions WHERE user_id = $1 AND service = $2", cancellationToken, user, service);
            return Saved.Done;
        }

        var name = (await catalog.QueryAsync("SELECT name FROM catalog.services WHERE service = $1", row => row.GetString(0), cancellationToken, service)).FirstOrDefault();
        if (name is null) return Saved.Unknown;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Zmiany jednej osoby idą po kolei. Inaczej dwie naraz zobaczyłyby to samo ostatnie wolne miejsce.
        await transaction.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended('subscriptions:' || $1::text, 0))", cancellationToken, user);
        var (known, count) = (await transaction.QueryAsync("SELECT coalesce(bool_or(service = $2), false), count(*)::int FROM user_data.subscriptions WHERE user_id = $1",
            row => (row.GetBoolean(0), row.GetInt32(1)), cancellationToken, user, service)).Single();
        if (known) return Saved.Done;
        if (count >= MaxServices) return Saved.Full;
        await transaction.ExecuteAsync("INSERT INTO user_data.subscriptions (user_id, service, name) VALUES ($1, $2, $3)", cancellationToken, user, service, name);
        await transaction.CommitAsync(cancellationToken);
        return Saved.Done;
    }

    private Task SaveSettingsAsync(Guid user, SubscriptionSettingsRequest request, CancellationToken cancellationToken) => database.ExecuteAsync(
        """
        INSERT INTO user_data.preferences AS p (user_id, subscription_visibility, subscription_free) VALUES ($1, coalesce($2, 'me'), coalesce($3, false))
        ON CONFLICT (user_id) DO UPDATE SET subscription_visibility = coalesce($2, p.subscription_visibility), subscription_free = coalesce($3, p.subscription_free)
        """, cancellationToken, user, request.Visibility, request.Free);
}
