using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Integrations;

/// <param name="Countries">Null albo puste: ten sam kraj co przy VOD.</param>
/// <param name="Platforms">Włączone platformy.</param>
public sealed record PremiereRequest(bool Enabled, string[]? Countries, string[]? Platforms, int Months, int MovieLimit, int SeriesLimit);

/// <summary>Wyszukiwanie premier. Pyta worker, a tu są tylko ustawienia i liczby.</summary>
public sealed class PremiereSettings([FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource database)
{
    private const int MaxCountries = 10, MaxMonths = 12, MaxLimit = 100;

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin/premieres").RequireAuthorization(SessionAuthentication.MainAdmin);
        group.MapGet("", async (PremiereSettings settings, CancellationToken cancellationToken) => await settings.StateAsync(cancellationToken));
        // Ile pytań kosztowałby taki wybór. Strona pokazuje to, zanim ktoś go zapisze.
        group.MapPost("/cost", async Task<IResult> (PremiereRequest request, PremiereSettings settings, CancellationToken cancellationToken) =>
            await settings.CheckAsync(request, cancellationToken) is { } wrong ? wrong : Results.Ok(Cost(request, await settings.PlatformsAsync(cancellationToken))));
        group.MapPut("", async Task<IResult> (PremiereRequest request, ClaimsPrincipal user, PremiereSettings settings, AuditLog audit, CancellationToken cancellationToken) =>
        {
            if (await settings.CheckAsync(request, cancellationToken) is { } wrong) return wrong;
            await settings.SaveAsync(request, cancellationToken);
            await audit.WriteAsync(user.Id(), "premiere_settings_changed", cancellationToken, details: new { request.Enabled, request.Countries, request.Platforms, request.Months, request.MovieLimit, request.SeriesLimit });
            return Results.NoContent();
        });
    }

    private sealed record Platform(string Id, string Name, int Networks, bool Enabled);

    private Task<List<Platform>> PlatformsAsync(CancellationToken cancellationToken) => database.QueryAsync(
        "SELECT platform_id, name, cardinality(networks), enabled FROM catalog.platforms ORDER BY position", row => new Platform(row.GetString(0), row.GetString(1), row.GetInt32(2), row.GetBoolean(3)), cancellationToken);

    private async Task<ApiError?> CheckAsync(PremiereRequest request, CancellationToken cancellationToken)
    {
        static ApiError Wrong(string field) => new(422, "invalid_data", $"Nieprawidłowa wartość pola „{field}”.", field);
        if (request.Countries is { } countries && (countries.Length > MaxCountries || countries.Distinct().Count() != countries.Length || countries.Except(VodSettings.Countries).Any())) return Wrong("countries");
        if (request.Platforms is null || request.Platforms.Except((await PlatformsAsync(cancellationToken)).Select(platform => platform.Id)).Any()) return Wrong("platforms");
        if (request.Months is < 1 or > MaxMonths) return Wrong("months");
        if (request.MovieLimit is < 0 or > MaxLimit) return Wrong("movieLimit");
        return request.SeriesLimit is < 0 or > MaxLimit ? Wrong("seriesLimit") : null;
    }

    /// <summary>Najwyżej tyle pytań na dobę: listy zapowiedzi, odświeżanie znalezionych tytułów i ile z tego dokłada każdy kolejny kraj.</summary>
    private static object Cost(PremiereRequest request, List<Platform> platforms)
    {
        var (places, networks) = (Math.Max(1, request.Countries?.Length ?? 0), platforms.Where(platform => request.Platforms!.Contains(platform.Id)).Sum(platform => platform.Networks));
        int Searches(int count) => PremierePlan.SearchesPerDay(count, networks, request.Months, request.MovieLimit, request.SeriesLimit);
        return new
        {
            searches = Searches(places), refreshes = PremierePlan.RefreshesPerDay(request.Months, request.MovieLimit, request.SeriesLimit), perCountry = Searches(places + 1) - Searches(places),
            // Najwięcej tytułów, które znajdą się w katalogu jako premiery przed swoim dniem.
            titles = (request.Months + 1) * (request.MovieLimit + request.SeriesLimit),
        };
    }

    private async Task SaveAsync(PremiereRequest request, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Zmiana krajów układa daty wszystkich filmów od nowa, z tego, co portal już ma. Pytania do TMDB nie są potrzebne.
        await transaction.ExecuteAsync("UPDATE catalog.premiere_settings SET enabled = $1, countries = $2, months = $3, movie_limit = $4, series_limit = $5", cancellationToken,
            request.Enabled, request.Countries is { Length: > 0 } ? request.Countries : null, request.Months, request.MovieLimit, request.SeriesLimit);
        await transaction.ExecuteAsync("UPDATE catalog.platforms SET enabled = platform_id = ANY ($1)", cancellationToken, [request.Platforms!]);
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task<object> StateAsync(CancellationToken cancellationToken)
    {
        var platforms = await PlatformsAsync(cancellationToken);
        var (saved, home, vod) = (await database.QueryAsync(
            "SELECT s.enabled, s.countries, s.months, s.movie_limit, s.series_limit, v.country, v.enabled FROM catalog.premiere_settings s CROSS JOIN catalog.vod_settings v",
            row => (new PremiereRequest(row.GetBoolean(0), row.Nullable<string[]>(1), [.. platforms.Where(platform => platform.Enabled).Select(platform => platform.Id)], row.GetInt32(2), row.GetInt32(3), row.GetInt32(4)),
                row.GetString(5), row.GetBoolean(6)), cancellationToken)).Single();
        var found = (await database.QueryAsync(
            """
            SELECT count(*) FILTER (WHERE m.type = 'movie')::int, count(*) FILTER (WHERE m.type = 'series')::int,
                (SELECT max(checked_at) FROM catalog.premiere_searches), (SELECT count(*)::int FROM catalog.premiere_searches WHERE checked_at IS NULL)
            FROM catalog.media m WHERE m.added_by = 'premiere'
            """, row => new { movies = row.GetInt32(0), series = row.GetInt32(1), searchedAt = row.Nullable<DateTime?>(2), waiting = row.GetInt32(3) }, cancellationToken)).Single();
        return new
        {
            // Bez TMDB nic nie szuka, choćby wyszukiwanie było włączone.
            tmdb = vod, saved.Enabled, countries = saved.Countries ?? [], vodCountry = home, allCountries = VodSettings.Countries, saved.Months, saved.MovieLimit, saved.SeriesLimit,
            platforms = platforms.Select(platform => new { platform.Id, platform.Name, platform.Enabled }), found, cost = Cost(saved, platforms),
        };
    }
}
