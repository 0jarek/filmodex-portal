using System.Security.Claims;
using System.Text.Json;
using Filmodex.Api.Accounts;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Plugin;

/// <summary>
/// Co przyszło z bibliotek jednego serwera, jego okładki i wynik ostatniej pełnej synchronizacji.
/// Widok administracyjny: same liczby, bez tytułów, więc nie korzysta z polityki dostępu do kopii.
/// </summary>
public sealed class LibraryOverview(
    [FromKeyedServices(DbRole.Availability)] NpgsqlDataSource availability,
    [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog,
    [FromKeyedServices(DbRole.Search)] NpgsqlDataSource search, FirstImport firstImport, FullSyncRequests fullSync)
{
    /// <param name="Library">Null to suma serwera. Tytuł z dwóch bibliotek liczy się w niej raz.</param>
    /// <param name="Kind">movie albo series. Pliki serialu to jego odcinki.</param>
    /// <param name="Waiting">Odcinki, których serialu serwer jeszcze nie przysłał.</param>
    private sealed record Counts(Guid? Library, string Kind, int Titles, int Files, int Pending, int Ignored, int Waiting, DateTime? ChangedAt);

    public static void Map(IEndpointRouteBuilder app) =>
        app.MapGroup("/api/admin/instances/{instanceId:guid}/libraries").RequireOwnInstance().MapGet("", async (
            Guid instanceId, ClaimsPrincipal user, LibraryOverview overview, CancellationToken cancellationToken) =>
            await overview.ReadAsync(instanceId, user.Id(), cancellationToken));

    private async Task<object> ReadAsync(Guid instanceId, Guid viewer, CancellationToken cancellationToken)
    {
        var names = availability.QueryAsync("SELECT library_id, name FROM availability.libraries WHERE instance_id = $1 ORDER BY name, library_id",
            row => (Id: row.GetGuid(0), Name: row.GetString(1)), cancellationToken, instanceId);
        var counts = availability.QueryAsync(
            """
            SELECT library_id, kind, count(DISTINCT media_id) FILTER (WHERE type <> 'episode' AND removed_at IS NULL)::int,
                count(media_id) FILTER (WHERE type <> 'series' AND removed_at IS NULL)::int,
                count(*) FILTER (WHERE type <> 'episode' AND removed_at IS NULL AND pending_reason <> 'ignored')::int,
                count(*) FILTER (WHERE type <> 'episode' AND removed_at IS NULL AND pending_reason = 'ignored')::int,
                count(*) FILTER (WHERE removed_at IS NULL AND pending_reason = 'no_series')::int, max(greatest(changed_at, removed_at))
            FROM availability.copies, LATERAL (SELECT CASE type WHEN 'movie' THEN 'movie' ELSE 'series' END) k (kind)
            WHERE instance_id = $1 AND library_id IS NOT NULL GROUP BY GROUPING SETS ((library_id, kind), (kind))
            """, row => new Counts(row.Nullable<Guid?>(0), row.GetString(1), row.GetInt32(2), row.GetInt32(3), row.GetInt32(4), row.GetInt32(5), row.GetInt32(6), row.Nullable<DateTime?>(7)),
            cancellationToken, instanceId);
        // Tylko rola wyszukiwarki czyta oba schematy naraz.
        var gaps = search.QueryAsync(
            """
            WITH here AS MATERIALIZED (SELECT DISTINCT library_id, type, media_id FROM availability.copies WHERE instance_id = $1 AND type <> 'episode' AND removed_at IS NULL AND media_id IS NOT NULL),
            titles AS MATERIALIZED (
                SELECT h.library_id, h.type, h.media_id, NOT EXISTS (SELECT FROM catalog.media_details d WHERE d.media_id = h.media_id AND d.overview IS NOT NULL) AS no_overview,
                    NOT EXISTS (SELECT FROM catalog.media m JOIN catalog.covers c ON c.sha256 = m.cover_sha256 WHERE m.media_id = h.media_id AND c.picture IS NOT NULL) AS no_cover
                FROM here h)
            SELECT library_id, type, count(DISTINCT media_id) FILTER (WHERE no_overview)::int, count(DISTINCT media_id) FILTER (WHERE no_cover)::int
            FROM titles GROUP BY GROUPING SETS ((library_id, type), (type))
            """, row => (Library: row.Nullable<Guid?>(0), Kind: row.GetString(1), Overview: row.GetInt32(2), Cover: row.GetInt32(3)), cancellationToken, instanceId);
        // O okładki prosimy jeden serwer na film, więc suma dotyczy tylko tych, które ma przysłać ten.
        var covers = catalog.QueryAsync(
            """
            SELECT count(*)::int, count(*) FILTER (WHERE c.picture IS NOT NULL)::int, count(*) FILTER (WHERE c.sha256 IS NOT NULL AND c.picture IS NULL)::int
            FROM (SELECT DISTINCT cover_sha256 FROM catalog.media WHERE cover_instance_id = $1 AND cover_sha256 IS NOT NULL) m
            LEFT JOIN catalog.covers c ON c.sha256 = m.cover_sha256
            """, row => new { total = row.GetInt32(0), ready = row.GetInt32(1), rejected = row.GetInt32(2) }, cancellationToken, instanceId);
        var fields = catalog.QueryAsync("SELECT 'descriptions' = ANY (fields) FROM catalog.import_settings", row => row.GetBoolean(0), cancellationToken);
        // Bez przypisania katalog nie pokaże tej osobie kopii z serwera, więc odnośnik do niego prowadziłby donikąd.
        var assigned = search.QueryAsync("SELECT EXISTS (SELECT FROM availability.visible_copies($1) WHERE instance_id = $2)", row => row.GetBoolean(0), cancellationToken, viewer, instanceId);
        var sync = SyncAsync(instanceId, cancellationToken);
        var first = firstImport.ReadAsync(instanceId, cancellationToken);
        var request = fullSync.ReadAsync(instanceId, cancellationToken);
        await Task.WhenAll(request, names, counts, gaps, covers, fields, assigned, sync, first);

        var byLibrary = (await counts).ToLookup(row => row.Library);
        var gapsByLibrary = (await gaps).ToLookup(row => row.Library);
        object Numbers(Guid? library)
        {
            // Biblioteka zwykle ma jeden rodzaj. Pusta pokazuje same zera przy filmach.
            var kinds = byLibrary[library].Where(kind => kind.Titles + kind.Files > 0).OrderBy(kind => kind.Kind).ToArray();
            return new
            {
                types = kinds.DefaultIfEmpty(new Counts(library, "movie", 0, 0, 0, 0, 0, null)).Select(kind =>
                {
                    var gap = gapsByLibrary[library].FirstOrDefault(gap => gap.Kind == kind.Kind);
                    return new { type = kind.Kind, titles = kind.Titles, files = kind.Files, withoutOverview = gap.Overview, withoutCover = gap.Cover };
                }),
                pending = byLibrary[library].Sum(kind => kind.Pending), ignored = byLibrary[library].Sum(kind => kind.Ignored),
                waitingForSeries = byLibrary[library].Sum(kind => kind.Waiting), changedAt = byLibrary[library].Max(kind => kind.ChangedAt),
            };
        }

        return new
        {
            libraries = (await names).Select(library => new { libraryId = library.Id, name = library.Name, numbers = Numbers(library.Id) }),
            total = Numbers(null),
            covers = (await covers).Single(),
            descriptions = (await fields).Single(),
            inCatalog = (await assigned).Single(),
            lastSync = await sync,
            fullSync = await request,
            firstImport = await FirstImportAsync(instanceId, await first, cancellationToken),
        };
    }

    /// <summary>Trwający pierwszy import z postępem najnowszego przebiegu albo data zakończenia. Null, gdy serwer nie jest aktywny lub daty nie znamy.</summary>
    private async Task<object?> FirstImportAsync(Guid instanceId, FirstImport.State state, CancellationToken cancellationToken)
    {
        if (state.IsComplete) return state.CompletedAt is { } completedAt ? new { completedAt = (DateTime?)completedAt, saved = 0L, received = 0L } : null;
        if (!state.IsActive) return null;
        return (await availability.QueryAsync(
            """
            SELECT coalesce(sum(item_count) FILTER (WHERE status = 'done'), 0)::bigint, coalesce(sum(item_count), 0)::bigint FROM availability.sync_jobs
            WHERE instance_id = $1 AND kind = 'batch' AND run_id = (SELECT run_id FROM availability.sync_runs WHERE instance_id = $1 ORDER BY created_at DESC LIMIT 1)
            """, row => new { completedAt = (DateTime?)null, saved = row.GetInt64(0), received = row.GetInt64(1) }, cancellationToken, instanceId)).Single();
    }

    /// <summary>Ostatni zakończony przebieg. Zadania są w bazie 30 dni, więc starszego szczegółów już nie ma.</summary>
    private async Task<object?> SyncAsync(Guid instanceId, CancellationToken cancellationToken)
    {
        var runs = await availability.QueryAsync(
            """
            (SELECT run_id, status, created_at FROM availability.sync_runs WHERE instance_id = $1 AND status IN ('completed', 'failed') ORDER BY created_at DESC LIMIT 1)
            UNION ALL
            (SELECT run_id, status, created_at FROM availability.sync_runs WHERE instance_id = $1 AND status IN ('open', 'closing') AND created_at > now() - interval '24 hours'
                ORDER BY created_at DESC LIMIT 1)
            """, row => (Id: row.GetGuid(0), Status: row.GetString(1), StartedAt: row.GetDateTime(2)), cancellationToken, instanceId);
        var running = runs.Where(run => run.Status is "open" or "closing").Select(run => (DateTime?)run.StartedAt).FirstOrDefault();
        var last = runs.FirstOrDefault(run => run.Status is "completed" or "failed");
        if (last.Id == default) return running is null ? null : new { runningSince = running };

        var jobs = await availability.QueryAsync(
            """
            SELECT kind, finished_at, coalesce(result, '{}')::text FROM availability.sync_jobs
            WHERE instance_id = $1 AND run_id = $2 AND kind IN ('batch', 'complete')
            """, row => (Kind: row.GetString(0), FinishedAt: row.Nullable<DateTime?>(1), Result: JsonDocument.Parse(row.GetString(2)).RootElement),
            cancellationToken, instanceId, last.Id);
        int Sum(string kind, string name) => jobs.Where(job => job.Kind == kind).Sum(job => job.Result.TryGetProperty(name, out var value) ? value.GetInt32() : 0);
        var complete = jobs.FirstOrDefault(job => job.Kind == "complete");
        var confirmedAt = (await availability.QueryAsync("SELECT last_sync_at FROM availability.instances WHERE instance_id = $1", row => row.Nullable<DateTime?>(0), cancellationToken, instanceId)).FirstOrDefault();
        bool Flag(string name) => complete.Kind is not null && complete.Result.TryGetProperty(name, out var value) && value.GetBoolean();
        return new
        {
            runningSince = running,
            startedAt = last.StartedAt,
            finishedAt = complete.FinishedAt,
            isComplete = last.Status == "completed",
            // Późniejsze porównanie potwierdziło całą listę, więc nieudany albo niepełny przebieg jest już nieważny.
            confirmedLater = confirmedAt > (complete.FinishedAt ?? last.StartedAt),
            hasDetails = complete.Kind is not null,
            received = Sum("batch", "items"),
            // Pozycje do moderacji też są zapisane, więc podajemy je osobno.
            accepted = Sum("batch", "applied") - Sum("batch", "pending"),
            pending = Sum("batch", "pending"),
            outdated = Sum("batch", "outdated"),
            removed = Sum("complete", "removed"),
            removalSkipped = Flag("removalSkipped"),
            // Plugin nie mógł odczytać części bibliotek, więc przysłał tylko resztę.
            partial = Flag("partial"),
            skipped = jobs.Where(job => job.Kind == "batch" && job.Result.TryGetProperty("skipped", out _))
                .SelectMany(job => job.Result.GetProperty("skipped").EnumerateObject()).GroupBy(item => item.Name)
                .ToDictionary(reason => reason.Key, reason => reason.Sum(item => item.Value.GetInt32())),
        };
    }
}
