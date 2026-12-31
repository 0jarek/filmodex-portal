using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Integrations;

/// <param name="NewHours">Do tylu godzin dane są nowe i portal nie pyta o nie ponownie.</param>
/// <param name="OpenDays">Po tylu dniach otwarcie strony tytułu ustawia go w kolejce.</param>
/// <param name="OldDays">Po tylu dniach portal sam odświeża tytuł w tle.</param>
public sealed record DataAgeRequest(int NewHours, int OpenDays, int OldDays);

/// <summary>Wiek danych z TMDB i TVDB.</summary>
public sealed class DataAge([FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource database)
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/admin/data-age").RequireAuthorization(SessionAuthentication.MainAdmin);
        group.MapGet("", async (DataAge ages, CancellationToken cancellationToken) => await ages.StateAsync(cancellationToken));
        group.MapPost("/cost", async Task<IResult> (DataAgeRequest request, DataAge ages, CancellationToken cancellationToken) =>
            Check(request) is { } wrong ? wrong : Results.Ok(await ages.CostAsync(request.OldDays, cancellationToken)));
        group.MapPut("", async Task<IResult> (DataAgeRequest request, ClaimsPrincipal user, DataAge ages, AuditLog audit, CancellationToken cancellationToken) =>
        {
            if (Check(request) is { } wrong) return wrong;
            await ages.SaveAsync(request, cancellationToken);
            await audit.WriteAsync(user.Id(), "data_age_changed", cancellationToken, details: new { request.NewHours, request.OpenDays, request.OldDays });
            return Results.NoContent();
        });
    }

    private async Task<object> StateAsync(CancellationToken cancellationToken)
    {
        var saved = (await database.QueryAsync("SELECT new_hours, open_days, old_days FROM catalog.data_age", row => new DataAgeRequest(row.GetInt32(0), row.GetInt32(1), row.GetInt32(2)), cancellationToken)).Single();
        return new { saved.NewHours, saved.OpenDays, saved.OldDays, cost = await CostAsync(saved.OldDays, cancellationToken) };
    }

    private async Task SaveAsync(DataAgeRequest request, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Nowe terminy tylko po zmianie okresu, żeby samo zapisanie formularza ich nie losowało.
        var changed = await transaction.QueryAsync("UPDATE catalog.data_age SET new_hours = $1, open_days = $2, old_days = $3 RETURNING old.old_days <> new.old_days",
            row => row.GetBoolean(0), cancellationToken, request.NewHours, request.OpenDays, request.OldDays);
        if (changed.Single()) await transaction.ExecuteAsync("SELECT catalog.plan_checks()", cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>Otwarcie strony tytułu. Stare dane odświeży worker, za ręcznymi prośbami, a strona na to nie czeka. Ile osób by nie weszło, tytuł jest w kolejce raz.</summary>
    public async Task OpenedAsync(Guid mediaId, CancellationToken cancellationToken)
    {
        foreach (var tables in new[] { SourceTables.Tmdb, SourceTables.Tvdb })
            await database.ExecuteAsync(
                $"""
                INSERT INTO {tables.Queue} (media_id, priority) SELECT media_id, 2 FROM catalog.data_ages
                WHERE media_id = $1 AND service = '{tables.Service}' AND on_open AND (SELECT enabled AND NOT paused FROM {tables.Settings}) ON CONFLICT DO NOTHING
                """, cancellationToken, mediaId);
    }

    private static ApiError? Check(DataAgeRequest request)
    {
        static ApiError Wrong(string field) => new(422, "invalid_data", $"Nieprawidłowa wartość pola „{field}”.", field);
        if (request.NewHours is < 1 or > 72) return Wrong("newHours");
        if (request.OldDays is < 14 or > 90) return Wrong("oldDays");
        return request.OpenDays is < 3 or > 60 || request.OpenDays > request.OldDays ? Wrong("openDays") : null;
    }

    /// <summary>Średnio tyle zapytań na dobę wysyła samo odświeżanie w tle. Otwarte strony i ręczne prośby dochodzą osobno.</summary>
    private async Task<object> CostAsync(int oldDays, CancellationToken cancellationToken) => (await database.QueryAsync(
        """
        WITH period AS (SELECT make_interval(days => old_days) AS now FROM catalog.data_age),
        -- Zwykły tytuł wraca średnio po okresie dłuższym o jedną szóstą, bo jego dzień jest losowy.
        titles AS (
            SELECT catalog.check_every(c.media_id) AS every FROM catalog.vod_checks c JOIN catalog.vod v USING (media_id) JOIN catalog.media m USING (media_id) WHERE v.enabled AND (m.hidden_at IS NULL OR m.away)),
        series AS (
            SELECT catalog.is_tracked(c.media_id) AS tracked FROM catalog.tvdb_checks c JOIN catalog.tvdb v USING (media_id) JOIN catalog.media m USING (media_id)
            WHERE v.enabled AND m.hidden_at IS NULL AND c.next_check_at < 'infinity')
        SELECT ceil(coalesce((SELECT sum(1 / CASE WHEN every = period.now THEN $1 * 7 / 6.0 ELSE extract(epoch FROM every) / 86400 END) FROM titles, period), 0))::int,
            -- Na serial idą zwykle dwa zapytania.
            ceil(coalesce((SELECT sum(2 / CASE WHEN tracked THEN 4.5 ELSE $1 * 7 / 6.0 END) FROM series), 0))::int
        """, row => new { tmdb = row.GetInt32(0), tvdb = row.GetInt32(1) }, cancellationToken, oldDays)).Single();
}
