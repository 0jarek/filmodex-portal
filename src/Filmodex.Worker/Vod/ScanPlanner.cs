using Filmodex.Data;
using Npgsql;

namespace Filmodex.Worker.Vod;

/// <summary>
/// Dopisuje do kolejki tytuły, o które portal jeszcze nie pytał. Kilka nowych idzie od razu, a duża paczka staje się skanem,
/// którego sposób wybiera administrator. Skan nowego serwera czeka na jego pierwszą pełną synchronizację.
/// </summary>
public sealed class ScanPlanner(NpgsqlDataSource catalog, NpgsqlDataSource availability, SourceTables tables)
{
    /// <summary>Tyle tytułów na podstawie tego samego dzieła zaczyna pobieranie w ciągu godziny.</summary>
    public int RelatedPerHour { get; init; } = 100;

    public async Task PlanAsync(CancellationToken cancellationToken)
    {
        await using var connection = await catalog.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Planuje jeden worker naraz. Drugi zrobi to przy następnej okazji.
        if (!(await transaction.QueryAsync($"SELECT pg_try_advisory_xact_lock(hashtextextended('{tables.Service}_plan', 0)) AND (SELECT enabled FROM {tables.Settings})",
            row => row.GetBoolean(0), cancellationToken)).Single()) return;

        await transaction.ExecuteAsync(
            $"DELETE FROM {tables.Queue} q USING {tables.Titles} v, catalog.media m WHERE v.media_id = q.media_id AND m.media_id = q.media_id AND (v.lookup IS NULL OR m.hidden_at IS NOT NULL AND NOT m.away)",
            cancellationToken);
        await PlanMissingAsync(transaction, cancellationToken);
        // Tytuł z nieudaną próbą ma już swój termin, więc nie jest nowy.
        var fresh = await transaction.QueryAsync(
            $"""
            SELECT v.media_id FROM {tables.Titles} v JOIN catalog.media m USING (media_id)
            WHERE v.lookup IS NOT NULL AND (m.hidden_at IS NULL OR m.away) AND v.next_check_at IS NULL AND NOT m.from_tmdb
                AND NOT EXISTS (SELECT FROM {tables.Queue} q WHERE q.media_id = v.media_id)
            """, row => row.GetGuid(0), cancellationToken);
        var waiting = await transaction.QueryAsync($"SELECT scan_id, instance_id, mode FROM {tables.Scans} WHERE state = 'waiting' ORDER BY created_at",
            row => (Id: row.GetGuid(0), Instance: row.GetGuid(1), Mode: row.GetString(2)), cancellationToken);
        if (fresh.Count + waiting.Count > 0)
        {
            // Dopiero po odczytaniu tytułów. Zadanie importu kończy się po zapisie katalogu, więc nie przeoczymy połowy paczki.
            var instances = (await availability.QueryAsync(
                """
                SELECT i.instance_id, i.last_run_at IS NOT NULL,
                    EXISTS (SELECT FROM availability.sync_jobs j WHERE j.instance_id = i.instance_id AND j.status IN ('queued', 'processing'))
                    OR EXISTS (SELECT FROM availability.sync_runs r WHERE r.instance_id = i.instance_id AND r.status IN ('open', 'closing') AND r.created_at > now() - interval '1 hour')
                FROM availability.instances i
                """, row => (Id: row.GetGuid(0), Synced: row.GetBoolean(1), Busy: row.GetBoolean(2)), cancellationToken)).ToDictionary(row => row.Id);
            var copies = (await availability.QueryAsync(
                "SELECT DISTINCT media_id, instance_id FROM availability.copies WHERE removed_at IS NULL AND media_id = ANY ($1)",
                row => (Media: row.GetGuid(0), Instance: row.GetGuid(1)), cancellationToken, [fresh.ToArray()])).ToLookup(row => row.Instance, row => row.Media);

            var left = fresh.ToHashSet();
            foreach (var scan in waiting)
            {
                var titles = copies[scan.Instance].Where(left.Contains).ToArray();
                left.ExceptWith(titles);
                if (!instances.TryGetValue(scan.Instance, out var instance) || !instance.Synced || instance.Busy) continue;
                await AddAsync(transaction, scan.Id, titles, cancellationToken);
                await transaction.ExecuteAsync($"UPDATE {tables.Scans} SET state = $2 WHERE scan_id = $1", cancellationToken, scan.Id, scan.Mode == "later" ? "idle" : "running");
            }

            if (left.Count > 0 && !instances.Values.Any(instance => instance.Busy))
            {
                var fits = (await transaction.QueryAsync(
                    $"SELECT (SELECT count(*) FROM {tables.Queue} WHERE priority = 2) + $1 <= batch_limit FROM {tables.Settings}",
                    row => row.GetBoolean(0), cancellationToken, (long)left.Count)).Single();
                if (fits)
                    await transaction.ExecuteAsync($"INSERT INTO {tables.Queue} (media_id, priority) SELECT unnest($1), 2 ON CONFLICT DO NOTHING", cancellationToken, [left.ToArray()]);
                else
                    await AddAsync(transaction, await ChoiceAsync(transaction, copies.Where(titles => titles.Any(left.Contains)).Select(titles => titles.Key).ToArray(), cancellationToken),
                        [.. left], cancellationToken);
            }
        }

        await transaction.ExecuteAsync(
            $"""
            UPDATE {tables.Scans} s SET state = 'done', reason = NULL, finished_at = now()
            WHERE state NOT IN ('waiting', 'done') AND NOT EXISTS (SELECT FROM {tables.Queue} q WHERE q.scan_id = s.scan_id)
            """, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    /// <summary>
    /// Tytuły, których nie ma na żadnym serwerze. Na ten z prośby ktoś czeka, więc idzie od razu. Części kolekcji idą na końcu, a gdy trwa skan,
    /// dołączają do niego, więc mają jego tempo, godziny i pauzę. Duża paczka bez skanu też czeka na wybór sposobu.
    /// </summary>
    private async Task PlanMissingAsync(NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        var missing = await transaction.QueryAsync(
            $"""
            SELECT v.media_id, m.added_by FROM {tables.Titles} v JOIN catalog.media m USING (media_id)
            WHERE m.from_tmdb AND v.lookup IS NOT NULL AND (m.hidden_at IS NULL OR m.away) AND v.next_check_at IS NULL
                AND NOT EXISTS (SELECT FROM {tables.Queue} q WHERE q.media_id = v.media_id) ORDER BY m.created_at, m.media_id
            """, row => (Id: row.GetGuid(0), Origin: row.GetString(1)), cancellationToken);
        if (missing.Count == 0) return;
        await transaction.ExecuteAsync($"INSERT INTO {tables.Queue} (media_id, priority) SELECT unnest($1), 2 ON CONFLICT DO NOTHING", cancellationToken,
            [missing.Where(title => title.Origin == "request").Select(title => title.Id).ToArray()]);
        // Znaleziona premiera czeka za wszystkimi, ale nie w skanie, bo jest ich najwyżej tyle, ile pozwala limit.
        await transaction.ExecuteAsync($"INSERT INTO {tables.Queue} (media_id, priority) SELECT unnest($1), 4 ON CONFLICT DO NOTHING", cancellationToken,
            [missing.Where(title => title.Origin == "premiere").Select(title => title.Id).ToArray()]);
        // Jeden film może otworzyć dzieło ze stoma tytułami. Nie pytamy o to administratora, tylko rozkładamy je w czasie, za wszystkimi innymi.
        var related = missing.Where(title => title.Origin == "work").Select(title => title.Id).ToArray();
        if (related.Length > 0)
            await transaction.ExecuteAsync(
                $"""
                INSERT INTO {tables.Queue} (media_id, priority) SELECT id, 4 FROM unnest($1::uuid[]) WITH ORDINALITY r(id, place) WHERE place <= $2 - (
                    SELECT count(*) FROM {tables.Titles} v JOIN catalog.media m USING (media_id) LEFT JOIN {tables.Queue} q USING (media_id)
                    WHERE m.added_by = 'work' AND (q.media_id IS NOT NULL OR v.checked_at > now() - interval '1 hour'))
                ORDER BY place ON CONFLICT DO NOTHING
                """, cancellationToken, related, RelatedPerHour);
        var parts = missing.Where(title => title.Origin == "collection").Select(title => title.Id).ToArray();
        if (parts.Length == 0) return;
        var scan = (await transaction.QueryAsync($"SELECT scan_id FROM {tables.Scans} WHERE state IN ('running', 'paused', 'stopped', 'choice') ORDER BY state = 'running' DESC, created_at DESC LIMIT 1",
            row => (Guid?)row.GetGuid(0), cancellationToken)).FirstOrDefault();
        if (scan is null && (await transaction.QueryAsync($"SELECT (SELECT count(*) FROM {tables.Queue} WHERE priority = 4) + $1 > batch_limit FROM {tables.Settings}",
            row => row.GetBoolean(0), cancellationToken, (long)parts.Length)).Single())
            scan = await ChoiceAsync(transaction, [], cancellationToken);
        if (scan is { } joined) await AddAsync(transaction, joined, parts, cancellationToken);
        else await transaction.ExecuteAsync($"INSERT INTO {tables.Queue} (media_id, priority) SELECT unnest($1), 4 ON CONFLICT DO NOTHING", cancellationToken, [parts]);
    }

    /// <summary>Jedna paczka czekająca na wybór. Kolejne duże importy dopisują się do niej.</summary>
    private async Task<Guid> ChoiceAsync(NpgsqlTransaction transaction, Guid[] instances, CancellationToken cancellationToken)
    {
        object? instance = instances.Length == 1 ? instances[0] : null;
        var open = await transaction.QueryAsync(
            $"UPDATE {tables.Scans} SET instance_id = CASE WHEN instance_id = $1::uuid THEN instance_id END WHERE state = 'choice' RETURNING scan_id",
            row => row.GetGuid(0), cancellationToken, instance);
        return open.Count > 0 ? open[0] : (await transaction.QueryAsync($"INSERT INTO {tables.Scans} (instance_id, state) VALUES ($1::uuid, 'choice') RETURNING scan_id",
            row => row.GetGuid(0), cancellationToken, instance)).Single();
    }

    private async Task AddAsync(NpgsqlTransaction transaction, Guid scan, Guid[] titles, CancellationToken cancellationToken)
    {
        await transaction.ExecuteAsync($"INSERT INTO {tables.Queue} (media_id, priority, scan_id) SELECT unnest($2), 3, $1 ON CONFLICT DO NOTHING", cancellationToken, scan, titles);
        await transaction.ExecuteAsync($"UPDATE {tables.Scans} SET total = total + $2 WHERE scan_id = $1", cancellationToken, scan, titles.Length);
    }
}
