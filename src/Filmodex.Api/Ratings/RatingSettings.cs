using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Integrations;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Ratings;

public sealed record ImdbRequest(bool Enabled);
public sealed record MdblistRequest(bool Paused, int QueueLimit, int ReserveLimit, int MinHours);

/// <summary>Ustawienia pliku IMDb i MDBList. Pobiera worker, API tylko zapisuje decyzje głównego administratora.</summary>
public sealed class RatingSettings([FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource database)
{
    private const int MaxRequests = 1_000_000, MaxHours = 144;

    /// <summary>Kolejka jest na starcie wyłączona, bo MDBList prosi o pytanie na żądanie, a nie według planu.</summary>
    private static readonly object Defaults = new { queueLimit = 0, reserveLimit = 200, minHours = 24 };

    public static void Map(IEndpointRouteBuilder app)
    {
        var imdb = app.MapGroup("/api/admin/imdb").RequireAuthorization(SessionAuthentication.MainAdmin);
        imdb.MapGet("", (RatingSettings settings, CancellationToken cancellationToken) => settings.ImdbAsync(cancellationToken));
        imdb.MapPut("", async (ImdbRequest request, ClaimsPrincipal user, RatingSettings settings, AuditLog audit, CancellationToken cancellationToken) =>
        {
            await settings.SaveImdbAsync(request.Enabled, cancellationToken);
            await audit.WriteAsync(user.Id(), "imdb_settings_changed", cancellationToken, details: new { enabled = request.Enabled });
            return Results.NoContent();
        });

        var mdblist = app.MapGroup("/api/admin/mdblist").RequireAuthorization(SessionAuthentication.MainAdmin);
        mdblist.MapGet("", (RatingSettings settings, CancellationToken cancellationToken) => settings.MdblistAsync(cancellationToken));
        mdblist.MapGet("/alert", (RatingSettings settings, CancellationToken cancellationToken) => settings.AlertAsync(cancellationToken));
        mdblist.MapPut("", async Task<IResult> (MdblistRequest request, ClaimsPrincipal user, RatingSettings settings, AuditLog audit, CancellationToken cancellationToken) =>
        {
            if (request.QueueLimit is < 0 or > MaxRequests) return new ApiError(422, "invalid_data", "Liczba zapytań musi być od 0 do 1000000.", "queueLimit");
            if (request.ReserveLimit is < 0 or > MaxRequests) return new ApiError(422, "invalid_data", "Liczba zapytań musi być od 0 do 1000000.", "reserveLimit");
            if (request.MinHours is < 1 or > MaxHours) return new ApiError(422, "invalid_data", "Odstęp musi być od 1 do 144 godzin.", "minHours");
            if (!await settings.SaveMdblistAsync(request, cancellationToken)) return new ApiError(422, "over_account_limit", "Suma jest większa niż dzienny limit konta MDBList.", "queueLimit");
            await audit.WriteAsync(user.Id(), "mdblist_settings_changed", cancellationToken, details: new { paused = request.Paused, queueLimit = request.QueueLimit, reserveLimit = request.ReserveLimit, minHours = request.MinHours });
            return Results.NoContent();
        });
        KeyTests.Map(app, "mdblist");
    }

    private async Task<object> ImdbAsync(CancellationToken cancellationToken) => (await database.QueryAsync(
        """
        SELECT enabled, result, tried_at, checked_at, next_at, titles, (SELECT count(*)::int FROM catalog.external_ids e JOIN catalog.media m USING (media_id) WHERE e.provider = 'imdb' AND m.hidden_at IS NULL)
        FROM catalog.imdb_file
        """, row => new
        {
            enabled = row.GetBoolean(0), result = row.Nullable<string>(1), triedAt = row.Nullable<DateTime?>(2), checkedAt = row.Nullable<DateTime?>(3), nextAt = row.GetDateTime(4),
            titles = row.GetInt32(5), withId = row.GetInt32(6),
        }, cancellationToken)).Single();

    private Task SaveImdbAsync(bool enabled, CancellationToken cancellationToken) => database.ExecuteAsync("UPDATE catalog.imdb_file SET enabled = $1", cancellationToken, enabled);

    private async Task<object> MdblistAsync(CancellationToken cancellationToken) => (await database.QueryAsync(
        """
        SELECT s.enabled, s.paused, s.error, s.error_at, CASE WHEN isfinite(s.paused_until) AND s.paused_until > now() THEN s.paused_until END, l.last_success_at,
            s.queue_limit, s.reserve_limit, s.min_hours, s.account_limit, CASE WHEN w.is_over THEN s.account_limit ELSE s.account_left END, CASE WHEN NOT w.is_over THEN s.resets_at END,
            CASE WHEN w.is_over THEN 0 ELSE s.queue_used END, CASE WHEN w.is_over THEN 0 ELSE s.reserve_used END, t.total, t.no_id, t.checked, t.found, t.waiting
        FROM catalog.mdblist_settings s JOIN catalog.tmdb_limiter l ON l.name = 'mdblist' CROSS JOIN LATERAL (SELECT coalesce(s.resets_at <= now(), true) AS is_over) w
        CROSS JOIN (SELECT count(t.lookup)::int AS total, count(*) FILTER (WHERE t.lookup IS NULL)::int AS no_id, count(c.checked_at) FILTER (WHERE c.lookup = t.lookup)::int AS checked,
                count(*) FILTER (WHERE c.found AND c.lookup = t.lookup AND c.checked_at > now() - interval '7 days')::int AS found, count(c.wanted_at)::int AS waiting
            FROM catalog.media m LEFT JOIN catalog.mdblist_titles t USING (media_id) LEFT JOIN catalog.mdblist_checks c USING (media_id) WHERE m.hidden_at IS NULL) t
        """, row =>
        {
            var (limit, left, queue, reserve) = (row.Nullable<int?>(9), row.Nullable<int?>(10), row.GetInt32(12), row.GetInt32(13));
            return new
            {
                enabled = row.GetBoolean(0), paused = row.GetBoolean(1), error = row.Nullable<string>(2), errorAt = row.Nullable<DateTime?>(3), pausedUntil = row.Nullable<DateTime?>(4), lastSuccessAt = row.Nullable<DateTime?>(5),
                queueLimit = row.GetInt32(6), reserveLimit = row.GetInt32(7), minHours = row.GetInt32(8), defaults = Defaults,
                // Null, dopóki usługa nie podała swoich liczb.
                accountLimit = limit, accountLeft = left, resetsAt = row.Nullable<DateTime?>(11), queueUsed = queue, reserveUsed = reserve,
                // Zapytania tym samym kluczem spoza portalu.
                otherUsed = limit is null || left is null ? 0 : Math.Max(0, limit.Value - left.Value - queue - reserve),
                titles = new { total = row.GetInt32(14), noId = row.GetInt32(15), @checked = row.GetInt32(16), found = row.GetInt32(17), waiting = row.GetInt32(18) },
            };
        }, cancellationToken)).Single();

    private async Task<object> AlertAsync(CancellationToken cancellationToken) => (await database.QueryAsync(
        "SELECT CASE WHEN enabled AND error IN ('invalid_key', 'account_blocked') THEN error END FROM catalog.mdblist_settings", row => new { alert = row.Nullable<string>(0) }, cancellationToken)).Single();

    /// <returns>False, gdy suma przekracza limit, który podała usługa.</returns>
    private async Task<bool> SaveMdblistAsync(MdblistRequest request, CancellationToken cancellationToken) => await database.ExecuteAsync(
        "UPDATE catalog.mdblist_settings SET paused = $1, queue_limit = $2, reserve_limit = $3, min_hours = $4 WHERE account_limit IS NULL OR $2::int + $3::int <= account_limit",
        cancellationToken, request.Paused, request.QueueLimit, request.ReserveLimit, request.MinHours) > 0;

    /// <summary>Nowy klucz kończy blokadę po odrzuconym i może należeć do konta z innym limitem.</summary>
    public Task RetryAsync(CancellationToken cancellationToken) => database.ExecuteAsync(
        """
        UPDATE catalog.mdblist_settings SET account_limit = NULL, account_left = NULL, error = CASE WHEN error NOT IN ('invalid_key', 'account_blocked') THEN error END,
            paused_until = CASE WHEN error NOT IN ('invalid_key', 'account_blocked') THEN paused_until END, failures = CASE WHEN error NOT IN ('invalid_key', 'account_blocked') THEN failures ELSE 0 END
        """, cancellationToken);

    /// <summary>Od razu ukrywa oceny z MDBList. Po 7 dniach znikną z bazy.</summary>
    public Task DisableAsync(CancellationToken cancellationToken) => database.ExecuteAsync("UPDATE catalog.mdblist_settings SET enabled = false", cancellationToken);

    /// <summary>MDBList pozwala trzymać wyniki 7 dni. Oceny spod dawnego ID nie dotyczą już tego tytułu.</summary>
    public static async Task CleanUpAsync(NpgsqlDataSource catalog, CancellationToken cancellationToken)
    {
        await catalog.ExecuteAsync("DELETE FROM catalog.outside_ratings WHERE origin = 'mdblist' AND updated_at <= now() - interval '7 days'", cancellationToken);
        await catalog.ExecuteAsync(
            """
            DELETE FROM catalog.outside_ratings o WHERE NOT EXISTS (
                SELECT FROM catalog.external_ids e WHERE e.media_id = o.media_id AND e.provider = split_part(o.lookup, ':', 1) AND e.value = split_part(o.lookup, ':', 2))
            """, cancellationToken);
    }
}
