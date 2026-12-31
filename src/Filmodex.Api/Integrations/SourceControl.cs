using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Movies;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Integrations;

/// <param name="Mode">very_slow, slow, normal albo later.</param>
/// <param name="TimeZone">Strefa, w której administrator podał godziny, np. Europe/Warsaw.</param>
public sealed record ScanOptions(string? Mode, int? DailyLimit = null, int? HourFrom = null, int? HourTo = null, string? TimeZone = null);
public sealed record ScanRequest(string? Action, ScanOptions? Options);
public sealed record SourceRequest(bool Paused, int BatchLimit);

/// <summary>Postęp pobierania z jednej usługi (TMDB albo TVDB) i sterowanie nim. Pyta worker, API tylko zapisuje decyzje administratora.</summary>
public sealed class SourceControl(NpgsqlDataSource database, NpgsqlDataSource names, SourceTables tables)
{
    private const string ScanColumns =
        "scan_id, instance_id, state, mode, daily_limit, hour_from, hour_to, time_zone, reason, stopped_at, resume_at, total, created_at, finished_at";

    private sealed record Scan(
        Guid Id, Guid? Instance, string State, string Mode, ScanWindow Window, string TimeZone, string? Reason, DateTime? StoppedAt, DateTime? ResumeAt,
        int Total, DateTime CreatedAt, DateTime? FinishedAt, int Titles, int Requests, double? Measured, int DoneToday, DateTime Here);

    public string Service => tables.Service;
    private string Name => tables.Service.ToUpperInvariant();

    public static void Map(IEndpointRouteBuilder app, SourceControl control)
    {
        var service = control.Service;
        var group = app.MapGroup($"/api/admin/{service}").RequireAuthorization(SessionAuthentication.MainAdmin);
        group.MapGet("", async (CancellationToken cancellationToken) => await control.StateAsync(cancellationToken));
        group.MapGet("/alert", async (CancellationToken cancellationToken) => await control.AlertAsync(cancellationToken));
        // Tytuły bez ID, po którym można zapytać tę usługę.
        group.MapGet("/no-id", async (ClaimsPrincipal user, CancellationToken cancellationToken) => await control.WithoutIdAsync(user.Id(), cancellationToken));
        group.MapPut("", async Task<IResult> (SourceRequest request, ClaimsPrincipal user, AuditLog audit, CancellationToken cancellationToken) =>
        {
            if (request.BatchLimit is < 0 or > 100_000) return new ApiError(422, "invalid_data", "Próg musi być od 0 do 100000.", "batchLimit");
            await control.SaveAsync(request, cancellationToken);
            await audit.WriteAsync(user.Id(), $"{service}_settings_changed", cancellationToken, details: new { paused = request.Paused, batchLimit = request.BatchLimit });
            return Results.NoContent();
        });
        group.MapPost("/scans/{scanId:guid}", async Task<IResult> (
            Guid scanId, ScanRequest request, ClaimsPrincipal user, AuditLog audit, CancellationToken cancellationToken) =>
        {
            if (await control.ChangeAsync(scanId, request, cancellationToken) is { } error) return error;
            await audit.WriteAsync(user.Id(), $"{service}_scan_changed", cancellationToken, details: new { action = request.Action, mode = request.Options?.Mode });
            return Results.NoContent();
        });

        KeyTests.Map(app, service);
    }

    /// <summary>Sprawdza wybór administratora. Null oznacza, że jest poprawny.</summary>
    public async Task<ApiError?> InvalidAsync(ScanOptions options, CancellationToken cancellationToken)
    {
        ApiError Invalid(string field) => new(422, "invalid_data", "Nieprawidłowy sposób skanowania.", field);
        if (options.Mode is not ("very_slow" or "slow" or "normal" or "later")) return Invalid("mode");
        if (options.DailyLimit is < 1 or > 1_000_000) return Invalid("dailyLimit");
        if (options.HourFrom is < 0 or > 23 || options.HourTo is < 0 or > 23 || options.HourFrom is null != options.HourTo is null
            || (options.HourFrom is not null && options.HourFrom == options.HourTo)) return Invalid("hourFrom");
        return options.TimeZone is null || (await database.QueryAsync("SELECT EXISTS (SELECT FROM pg_timezone_names WHERE name = $1)",
            row => row.GetBoolean(0), cancellationToken, options.TimeZone)).Single() ? null : Invalid("timeZone");
    }

    /// <summary>Zapamiętuje sposób pierwszego skanu. Ruszy po pierwszej pełnej synchronizacji serwera.</summary>
    public Task PlanFirstAsync(Guid instance, ScanOptions options, CancellationToken cancellationToken) => database.ExecuteAsync(
        $"""
        INSERT INTO {tables.Scans} (instance_id, state, mode, daily_limit, hour_from, hour_to, time_zone)
        SELECT $1, 'waiting', $2, $3::integer, $4::integer, $5::integer, coalesce($6::text, 'UTC') WHERE NOT EXISTS (SELECT FROM {tables.Scans} WHERE instance_id = $1)
        """, cancellationToken, instance, options.Mode, options.DailyLimit, options.HourFrom, options.HourTo, options.TimeZone);

    private Task<List<object>> WithoutIdAsync(Guid viewer, CancellationToken cancellationToken) => database.QueryAsync<object>(
        $"""
        SELECT m.media_id, t.title, m.year, m.type FROM {tables.Titles} v JOIN catalog.media m ON m.media_id = v.media_id AND m.hidden_at IS NULL
        {MovieSearch.BestTitle("$1", "NULL")}
        WHERE v.lookup IS NULL ORDER BY t.title, m.media_id LIMIT 100
        """, row => new { mediaId = row.GetGuid(0), title = row.GetString(1), year = row.Nullable<int?>(2), type = row.GetString(3) }, cancellationToken, viewer);

    private async Task SaveAsync(SourceRequest request, CancellationToken cancellationToken)
    {
        await database.ExecuteAsync($"UPDATE {tables.Settings} SET paused = $1, batch_limit = $2", cancellationToken, request.Paused, request.BatchLimit);
        // Po przerwie tempo mierzymy od nowa.
        await database.ExecuteAsync($"UPDATE {tables.Scans} SET recent = '{{}}' WHERE state = 'running'", cancellationToken);
    }

    private async Task<ApiError?> ChangeAsync(Guid id, ScanRequest request, CancellationToken cancellationToken)
    {
        if (request.Action is not ("start" or "pause" or "cancel")) return new ApiError(422, "invalid_data", "Nieznane działanie.", "action");
        var changed = 0;
        if (request.Action == "start")
        {
            if (await InvalidAsync(request.Options ?? new ScanOptions(null), cancellationToken) is { } error) return error;
            var blocked = (await database.QueryAsync(
                $"""
                SELECT CASE WHEN error IN ('invalid_key', 'account_blocked') THEN 'key_rejected'
                    WHEN error = 'rate_limited' AND paused_until > now() OR EXISTS (SELECT FROM {tables.Scans} WHERE scan_id = $1 AND resume_at > now()) THEN 'too_early' END
                FROM {tables.Settings}
                """, row => row.Nullable<string>(0), cancellationToken, id)).Single();
            if (blocked == "key_rejected") return new ApiError(409, blocked, $"Najpierw popraw klucz {Name}.");
            if (blocked == "too_early") return new ApiError(409, blocked, $"{Name} poprosiło o przerwę, która jeszcze trwa.");
            var options = request.Options!;
            // Działającemu skanowi można tak zmienić tempo. Czekający na synchronizację tylko zapamiętuje wybór.
            changed = await database.ExecuteAsync(
                $"""
                UPDATE {tables.Scans} SET mode = $2, daily_limit = $3::integer, hour_from = $4::integer, hour_to = $5::integer, time_zone = coalesce($6::text, time_zone),
                    state = CASE WHEN state = 'waiting' THEN state WHEN $2 = 'later' THEN 'idle' ELSE 'running' END,
                    reason = NULL, stopped_at = NULL, resume_at = NULL, recent = ARRAY[]::timestamptz[], next_at = now()
                WHERE scan_id = $1 AND state <> 'done'
                """, cancellationToken, id, options.Mode, options.DailyLimit, options.HourFrom, options.HourTo, options.TimeZone);
            // Administrator zdecydował, więc nie czekamy na koniec przerwy po awarii sieci.
            if (changed > 0)
                await database.ExecuteAsync($"UPDATE {tables.Settings} SET error = NULL, paused_until = NULL, failures = 0 WHERE error = 'unavailable'", cancellationToken);
        }
        else
        {
            changed = await database.ExecuteAsync($"UPDATE {tables.Scans} SET state = $2, recent = '{{}}' WHERE scan_id = $1 AND state = ANY ($3)", cancellationToken,
                id, request.Action == "pause" ? "paused" : "idle", request.Action == "pause" ? new[] { "running" } : ["running", "paused", "stopped", "choice"]);
        }

        return changed > 0 ? null : new ApiError(409, "invalid_transition", "Nie można teraz ustawić tego stanu.");
    }

    /// <summary>Krótka odpowiedź dla ostrzeżenia, które widać na każdym ekranie.</summary>
    private async Task<object> AlertAsync(CancellationToken cancellationToken) => (await database.QueryAsync(
        $"""
        SELECT CASE WHEN NOT enabled THEN NULL
            WHEN error IN ('invalid_key', 'account_blocked') THEN error
            ELSE (SELECT CASE state WHEN 'stopped' THEN 'stopped' ELSE 'choice' END FROM {tables.Scans} WHERE state IN ('stopped', 'choice') ORDER BY state DESC LIMIT 1) END
        FROM {tables.Settings}
        """, row => new { alert = row.Nullable<string>(0) }, cancellationToken)).Single();

    private async Task<object> StateAsync(CancellationToken cancellationToken)
    {
        var state = (await database.QueryAsync(
            $"""
            WITH titles AS MATERIALIZED (SELECT v.media_id, v.lookup, v.checked_at, v.found, v.error, q.priority, m.added_by IN ('collection', 'premiere', 'work') AS is_part FROM {tables.Titles} v
                JOIN catalog.media m ON m.media_id = v.media_id AND (m.hidden_at IS NULL OR m.incomplete AND m.away)
                LEFT JOIN {tables.Queue} q ON q.media_id = v.media_id)
            SELECT s.enabled, s.paused, s.batch_limit, s.error, s.error_at, CASE WHEN isfinite(s.paused_until) AND s.paused_until > now() THEN s.paused_until END,
                l.last_success_at, t.total, t.checked, t.unknown, t.failed, t.no_id, t.waiting, i.total, i.ready, t.parts
            FROM (SELECT * FROM {tables.Settings} LIMIT 1) s JOIN catalog.tmdb_limiter l ON l.name = $1
            CROSS JOIN (SELECT count(lookup)::int AS total, count(*) FILTER (WHERE lookup IS NOT NULL AND checked_at IS NOT NULL)::int AS checked,
                count(*) FILTER (WHERE checked_at IS NOT NULL AND NOT found)::int AS unknown, count(*) FILTER (WHERE error IS NOT NULL)::int AS failed,
                count(*) FILTER (WHERE lookup IS NULL)::int AS no_id, count(priority)::int AS waiting, count(priority) FILTER (WHERE is_part)::int AS parts FROM titles) t
            CROSS JOIN (SELECT count(*)::int AS total, count(picture)::int AS ready FROM catalog.vod_logos) i
            """,
            row => new
            {
                enabled = row.GetBoolean(0), paused = row.GetBoolean(1), batchLimit = row.GetInt32(2), error = row.Nullable<string>(3), errorAt = row.Nullable<DateTime?>(4),
                pausedUntil = row.Nullable<DateTime?>(5), lastSuccessAt = row.Nullable<DateTime?>(6),
                titles = new { total = row.GetInt32(7), done = row.GetInt32(8), unknown = row.GetInt32(9), failed = row.GetInt32(10), noId = row.GetInt32(11), waiting = row.GetInt32(12), parts = row.GetInt32(15) },
                // Logotypy są tylko z TMDB.
                logos = tables == SourceTables.Tmdb ? new { total = row.GetInt32(13), ready = row.GetInt32(14) } : null,
            }, cancellationToken, tables == SourceTables.Tmdb ? "api" : tables.Service)).Single();
        var scans = await ScansAsync(cancellationToken);
        var servers = (await names.QueryAsync("SELECT instance_id, name FROM availability.instances", row => (row.GetGuid(0), row.GetString(1)), cancellationToken)).ToDictionary();
        // Tytuły dodane przez portal, których jeszcze nie widać, i powód. Każdy tytuł jest tu raz.
        var hidden = tables != SourceTables.Tmdb || !state.enabled ? null : (await database.QueryAsync(
            """
            SELECT count(*)::int, count(*) FILTER (WHERE why = 'answer')::int, count(*) FILTER (WHERE why = 'failed')::int, count(*) FILTER (WHERE why = 'unknown')::int, count(*) FILTER (WHERE why = 'poster')::int, count(*) FILTER (WHERE why = 'noPoster')::int
            FROM (SELECT CASE WHEN c.checked_at IS NOT NULL AND NOT c.found THEN 'unknown' WHEN c.checked_at IS NULL AND c.error IS NOT NULL THEN 'failed' WHEN c.checked_at IS NULL THEN 'answer' WHEN m.poster_tries < 3 THEN 'poster' ELSE 'noPoster' END AS why
                FROM catalog.media m LEFT JOIN catalog.vod_checks c USING (media_id) WHERE m.incomplete AND m.away) t
            """, row => new { total = row.GetInt32(0), answer = row.GetInt32(1), failed = row.GetInt32(2), unknown = row.GetInt32(3), poster = row.GetInt32(4), noPoster = row.GetInt32(5) }, cancellationToken)).Single();
        return new
        {
            hidden,
            state.enabled, state.paused, state.batchLimit, state.error, state.errorAt, state.pausedUntil, state.lastSuccessAt, state.titles, state.logos,
            scans = scans.Select(scan => new
            {
                scanId = scan.Id,
                server = scan.Instance is { } instance ? servers.GetValueOrDefault(instance) : null,
                state = scan.State, mode = scan.Mode, dailyLimit = scan.Window.DailyLimit, hourFrom = scan.Window.HourFrom, hourTo = scan.Window.HourTo,
                reason = scan.Reason, stoppedAt = scan.StoppedAt, resumeAt = scan.ResumeAt, total = scan.Total, left = scan.Titles, finishedAt = scan.FinishedAt,
                // Zmierzone tempo nie może obiecać więcej, niż pozwala limit.
                secondsLeft = Seconds(scan, scan.Measured is { } measured && measured > ScanEstimate.Interval(scan.Mode).TotalSeconds
                    ? TimeSpan.FromSeconds(measured) : ScanEstimate.Interval(scan.Mode)),
                isMeasured = scan.Measured is not null,
                // Do porównania sposobów przed wyborem.
                estimates = new[] { "normal", "slow", "very_slow" }.ToDictionary(mode => mode, mode => Seconds(scan with { Window = new ScanWindow(null, null, null) }, ScanEstimate.Interval(mode))),
            }),
        };
    }

    private async Task<List<Scan>> ScansAsync(CancellationToken cancellationToken)
    {
        // Tytuł bez ID TMDB wymaga dwóch zapytań, a serial w TVDB zwykle też: po polsku i po angielsku.
        var second = tables == SourceTables.Tmdb ? "NOT EXISTS (SELECT FROM catalog.external_ids e WHERE e.media_id = q.media_id AND e.provider = 'tmdb')" : "true";
        return await database.QueryAsync(
            $"""
            SELECT {ScanColumns}, q.titles, q.requests,
                CASE WHEN cardinality(recent) >= 5 THEN extract(epoch FROM recent[cardinality(recent)] - recent[1])::float8 / (cardinality(recent) - 1) END,
                CASE WHEN day = (now() AT TIME ZONE time_zone)::date THEN day_count ELSE 0 END, now() AT TIME ZONE time_zone
            FROM {tables.Scans} s CROSS JOIN LATERAL (
                SELECT count(*)::int AS titles, (count(*) + count(*) FILTER (WHERE {second}))::int AS requests
                FROM {tables.Queue} q WHERE q.scan_id = s.scan_id) q
            WHERE state <> 'done' OR finished_at > now() - interval '30 days' ORDER BY state = 'done', created_at DESC LIMIT 20
            """,
            row => new Scan(row.GetGuid(0), row.Nullable<Guid?>(1), row.GetString(2), row.GetString(3), new ScanWindow(row.Nullable<int?>(4), row.Nullable<int?>(5), row.Nullable<int?>(6)),
                row.GetString(7), row.Nullable<string>(8), row.Nullable<DateTime?>(9), row.Nullable<DateTime?>(10), row.GetInt32(11), row.GetDateTime(12), row.Nullable<DateTime?>(13),
                row.GetInt32(14), row.GetInt32(15), row.Nullable<double?>(16), row.GetInt32(17), row.GetDateTime(18)), cancellationToken);
    }

    /// <summary>
    /// Ile tytułów czeka i ile to potrwa. Zatrzymany skan nie kończy się nigdy, więc jego tytuły są osobno i nie liczą się do czasu.
    /// </summary>
    /// <param name="titles">Tylko te tytuły, bez czasu, bo ten zależy od całej kolejki. Null: wszystkie.</param>
    public async Task<object> QueueAsync(Guid[]? titles, CancellationToken cancellationToken)
    {
        var (state, waiting, other) = (await database.QueryAsync(
            $"""
            SELECT CASE WHEN NOT enabled THEN 'disabled' WHEN error IN ('invalid_key', 'account_blocked') THEN 'rejected' WHEN paused OR paused_until > now() THEN 'delayed' ELSE 'ready' END,
                (SELECT count(*)::int FROM {tables.Queue} WHERE $1::uuid[] IS NULL OR media_id = ANY ($1)), (SELECT count(*)::int FROM {tables.Queue} WHERE scan_id IS NULL)
            FROM {tables.Settings} LIMIT 1
            """, row => (row.GetString(0), row.GetInt32(1), row.GetInt32(2)), cancellationToken, new object?[] { titles })).Single();
        if (titles is not null) return new { state, waiting, held = 0, seconds = (long?)null };
        var scans = (await ScansAsync(cancellationToken)).Where(scan => scan.State != "done").ToList();
        var running = scans.Where(scan => scan.State == "running").ToList();
        // Na serial w TVDB idą zwykle dwa zapytania.
        var seconds = running.Sum(scan => Seconds(scan, ScanEstimate.Interval(scan.Mode))) + (long)Math.Ceiling(other * (tables == SourceTables.Tvdb ? 2 : 1) * ScanEstimate.Interval("normal").TotalSeconds);
        return new { state, waiting, held = scans.Except(running).Sum(scan => scan.Titles), seconds = state == "ready" ? seconds : (long?)null };
    }

    private static long Seconds(Scan scan, TimeSpan perRequest) =>
        (long)ScanEstimate.Left(scan.Here, scan.Titles, scan.Requests, perRequest, scan.Window, scan.DoneToday).TotalSeconds;
}

/// <summary>Sterowanie obiema usługami.</summary>
public sealed class SourceControls([FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource database, [FromKeyedServices(DbRole.Search)] NpgsqlDataSource names)
{
    public SourceControl Tmdb { get; } = new(database, names, SourceTables.Tmdb);
    public SourceControl Tvdb { get; } = new(database, names, SourceTables.Tvdb);
}
