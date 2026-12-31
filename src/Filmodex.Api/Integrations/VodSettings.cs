using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Integrations;

/// <param name="SixMonths">Czy usuwać dane z TMDB starsze niż 6 miesięcy. Null zostawia obecny wybór.</param>
public sealed record VodRequest(bool Enabled, string? Country, bool? SixMonths = null);

/// <summary>Czy pokazywać serwisy VOD i dla jakiego kraju. Pyta o nie worker, API tylko czyta zapisane wyniki.</summary>
public sealed class VodSettings([FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource database)
{
    // Kraje, dla których dokumentacja TMDB pokazuje dane JustWatch. Dla innego portal twierdziłby, że filmu nigdzie nie ma.
    public static readonly string[] Countries = (
        "AE AL AR AT AU BA BB BE BG BH BO BR BS CA CH CL CO CR CV CZ DE DK DO EC EE EG ES FI FJ FR GB GF GI GR GT HK HN HR HU ID IE IL IN IQ IS IT JM JO JP "
        + "KR KW LB LI LT LV MD MK MT MU MX MY MZ NL NO NZ OM PA PE PH PK PL PS PT PY QA RO RS RU SA SE SG SI SK SM SV TH TR TT TW UG US UY VE YE ZA").Split(' ');

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin/vod").RequireAuthorization(SessionAuthentication.MainAdmin);
        group.MapGet("", async (VodSettings settings, CancellationToken cancellationToken) => await settings.StateAsync(cancellationToken));
        group.MapPut("", async Task<IResult> (
            VodRequest request, ClaimsPrincipal user, VodSettings settings, AuditLog audit,
            [FromKeyedServices(DbRole.SecretsApi)] NpgsqlDataSource secrets, CancellationToken cancellationToken) =>
        {
            if (!Countries.Contains(request.Country)) return new ApiError(422, "invalid_data", "Nieznany kraj.", "country");
            if (request.Enabled && (await secrets.QueryAsync("SELECT 1 FROM integration.worker_secrets WHERE name = 'tmdb_api_key'", row => true, cancellationToken)).Count == 0)
                return new ApiError(409, "no_tmdb_key", "Najpierw zapisz klucz TMDB.");
            await settings.SaveAsync(request, cancellationToken);
            await audit.WriteAsync(user.Id(), "vod_settings_changed", cancellationToken, details: new { enabled = request.Enabled, country = request.Country, sixMonths = request.SixMonths });
            return Results.NoContent();
        });
    }

    /// <summary>Nowy klucz kończy blokadę po odrzuconym. Przerwy, o którą poprosiło TMDB, nie skraca.</summary>
    public Task RetryAsync(CancellationToken cancellationToken) =>
        database.ExecuteAsync("UPDATE catalog.vod_settings SET error = NULL, paused_until = NULL, failures = 0 WHERE error IN ('invalid_key', 'account_blocked')", cancellationToken);

    public Task DisableAsync(CancellationToken cancellationToken) =>
        database.ExecuteAsync("UPDATE catalog.vod_settings SET enabled = false, error = CASE WHEN error = 'rate_limited' THEN error END, paused_until = CASE WHEN error = 'rate_limited' THEN paused_until END", cancellationToken);

    public async Task<bool> IsEnabledAsync(CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT enabled FROM catalog.vod_settings", row => row.GetBoolean(0), cancellationToken)).Single();

    private Task SaveAsync(VodRequest request, CancellationToken cancellationToken) => database.ExecuteAsync(
        "UPDATE catalog.vod_settings SET enabled = $1, country = $2, six_months = coalesce($3, six_months)", cancellationToken, request.Enabled, request.Country, request.SixMonths);

    private async Task<object> StateAsync(CancellationToken cancellationToken) => (await database.QueryAsync(
        """
        SELECT enabled, country, six_months,
            (SELECT count(*) FROM catalog.vod_checks WHERE checked_at <= t.at)::int,
            ((SELECT count(*) FROM catalog.person_details WHERE photo_at <= t.at) + (SELECT count(*) FROM catalog.person_faces WHERE face_at <= t.at)
                + (SELECT count(*) FROM catalog.media WHERE from_tmdb AND poster_at <= t.at) + (SELECT count(*) FROM catalog.asked_titles WHERE poster_at <= t.at)
                + (SELECT count(*) FROM catalog.vod_logos WHERE fetched_at <= t.at))::int
        FROM catalog.vod_settings CROSS JOIN (SELECT now() - interval '180 days' AS at) t
        """,
        row => new
        {
            enabled = row.GetBoolean(0), country = row.GetString(1), countries = Countries, sixMonths = row.GetBoolean(2),
            // Ilu tytułów i obrazów dotyczyłoby teraz włączenie limitu.
            old = new { titles = row.GetInt32(3), pictures = row.GetInt32(4) },
        }, cancellationToken)).Single();
}
