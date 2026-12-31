using System.Text.Json;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Worker.Import;

/// <summary>
/// Wykonuje zadania z kolejki. Jedno zadanie to jedna transakcja w schemacie availability, razem z oznaczeniem
/// go jako wykonane. Gdy worker padnie w trakcie, zadanie wraca do kolejki w całości.
/// </summary>
public sealed class SyncProcessor(
    [FromKeyedServices(DbRole.Availability)] NpgsqlDataSource database, CatalogMatcher matcher, ILogger<SyncProcessor> logger)
{
    private const int MaxAttempts = 8;

    private sealed record Job(
        Guid JobId, Guid InstanceId, string Kind, byte[] Body, long? Revision, Guid? RunId, int Attempts);

    /// <summary>Liczniki zwracane przez GET /sync/jobs/{jobId}.</summary>
    private sealed class Counts
    {
        public int Items { get; set; }
        public int Applied { get; set; }
        public int Pending { get; set; }

        /// <summary>Odcinki zapisane, ale niewidoczne, bo nie ma ich serialu.</summary>
        public int WaitingForSeries { get; set; }
        public int Outdated { get; set; }
        public int Removed { get; set; }
        public bool RemovalSkipped { get; set; }

        /// <summary>Plugin nie mógł odczytać części bibliotek.</summary>
        public bool Partial { get; set; }
        public SortedDictionary<string, int> Skipped { get; } = [];
    }

    /// <summary>Błąd danych, którego ponawianie nie naprawi.</summary>
    private sealed class RejectedException(string code) : Exception(code);

    /// <summary>Tylko dla testów: wywoływane po zapisie katalogu, a przed zapisem dostępności.</summary>
    public Action? AfterCatalogSaved { get; init; }

    /// <summary>Wykonuje jedno zadanie. Zwraca false, gdy nie ma nic do zrobienia.</summary>
    public async Task<bool> ProcessNextAsync(CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        // Blokada wiersza kolejki trwa do końca zadania, więc drugi worker weźmie inną instancję.
        // Gdy pierwsze zadanie instancji czeka na ponowienie, następne też czekają, żeby zachować kolejność.
        var queue = await transaction.QueryAsync(
            """
            SELECT q.instance_id FROM availability.sync_queues q
            CROSS JOIN LATERAL (
                SELECT position, next_attempt_at FROM availability.sync_jobs
                WHERE instance_id = q.instance_id AND status IN ('queued', 'processing') ORDER BY position LIMIT 1
            ) head
            WHERE head.next_attempt_at <= now() ORDER BY head.position LIMIT 1 FOR UPDATE OF q SKIP LOCKED
            """, row => row.GetGuid(0), cancellationToken);
        if (queue.Count == 0) return false;

        // Osobne zapytanie: przed uzyskaniem blokady inny worker mógł właśnie skończyć poprzednie zadanie.
        var job = (await transaction.QueryAsync(
            """
            SELECT job_id, instance_id, kind, body, revision, run_id, attempts FROM availability.sync_jobs
            WHERE instance_id = $1 AND status IN ('queued', 'processing') ORDER BY position LIMIT 1
            """,
            row => new Job(row.GetGuid(0), row.GetGuid(1), row.GetString(2), row.GetFieldValue<byte[]>(3),
                row.Nullable<long?>(4), row.Nullable<Guid?>(5), row.GetInt32(6)), cancellationToken, queue[0])).FirstOrDefault();
        if (job is null) return true;

        // Próbę liczymy przed pracą i poza transakcją. Inaczej zadanie, które zabija proces, wracałoby bez końca.
        if (job.Attempts >= MaxAttempts)
        {
            logger.LogError("Zadanie {JobId} ({Kind}) przerwało pracę {Attempts} razy, więc je pomijam", job.JobId, job.Kind, job.Attempts);
            await transaction.ExecuteAsync(
                """
                UPDATE availability.sync_jobs SET status = 'failed', error = 'internal_error', body = NULL, finished_at = now()
                WHERE job_id = $1
                """, cancellationToken, job.JobId);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }

        await database.ExecuteAsync(
            """
            UPDATE availability.sync_jobs SET status = 'processing', attempts = attempts + 1, next_attempt_at = now() + $2
            WHERE job_id = $1
            """, cancellationToken, job.JobId, TimeSpan.FromSeconds(Math.Min(300, 2 << job.Attempts)));
        try
        {
            using var body = JsonDocument.Parse(job.Body);
            var counts = new Counts();
            var error = job.Kind switch
            {
                "libraries" => await LibrariesAsync(transaction, job, body.RootElement, counts, cancellationToken),
                "run_start" => null,
                "batch" => await BatchAsync(transaction, job, body.RootElement, counts, cancellationToken),
                "changes" => await ChangesAsync(transaction, job, body.RootElement, counts, cancellationToken),
                "complete" => await CompleteAsync(transaction, job, body.RootElement, counts, cancellationToken),
                _ => throw new RejectedException("unknown_kind"),
            };
            await transaction.ExecuteAsync(
                """
                UPDATE availability.sync_jobs SET status = $2, error = $3, result = $4::jsonb, body = NULL, finished_at = now()
                WHERE job_id = $1
                """, cancellationToken, job.JobId, error is null ? "done" : "failed", error,
                JsonSerializer.Serialize(counts, JsonSerializerOptions.Web));
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            var final = exception is RejectedException || job.Attempts + 1 >= MaxAttempts;
            logger.LogError(exception, "Zadanie {JobId} ({Kind}) nie powiodło się, próba {Attempt}", job.JobId, job.Kind, job.Attempts + 1);
            await database.ExecuteAsync(
                """
                UPDATE availability.sync_jobs SET status = $2, error = $3, finished_at = CASE WHEN $2 = 'failed' THEN now() END
                WHERE job_id = $1 AND status = 'processing'
                """, cancellationToken, job.JobId, final ? "failed" : "queued",
                final ? (exception as RejectedException)?.Message ?? "internal_error" : null);
        }

        return true;
    }

    /// <summary>Usuwa ślady po kopiach, zakończone zadania i przebiegi starsze niż 30 dni oraz dawne prośby o odświeżenie.</summary>
    public async Task CleanUpAsync(CancellationToken cancellationToken)
    {
        await database.ExecuteAsync(
            "DELETE FROM availability.copies WHERE removed_at < now() - interval '30 days'", cancellationToken);
        // Kopia, o którą portal prosił na próżno, zostaje bez sumy, więc przyniesie ją najbliższe porównanie.
        await database.ExecuteAsync(
            """
            WITH gone AS (DELETE FROM availability.refresh_requests WHERE requested_at < now() - interval '14 days' RETURNING instance_id, copy_id, revision)
            UPDATE availability.copies c SET item_check = NULL FROM gone
            WHERE c.instance_id = gone.instance_id AND c.copy_id = gone.copy_id AND c.revision <= gone.revision AND c.item_check IS NOT NULL
            """, cancellationToken);
        await database.ExecuteAsync(
            "DELETE FROM availability.sync_jobs WHERE finished_at < now() - interval '30 days'", cancellationToken);
        await database.ExecuteAsync(
            """
            DELETE FROM availability.sync_runs r WHERE created_at < now() - interval '31 days' AND NOT EXISTS (
                SELECT FROM availability.sync_jobs j WHERE j.instance_id = r.instance_id AND j.run_id = r.run_id)
            """, cancellationToken);
    }

    private static async Task<string?> LibrariesAsync(
        NpgsqlTransaction transaction, Job job, JsonElement body, Counts counts, CancellationToken cancellationToken)
    {
        var newer = await transaction.ExecuteAsync(
            "UPDATE availability.sync_queues SET libraries_revision = $2 WHERE instance_id = $1 AND libraries_revision < $2",
            cancellationToken, job.InstanceId, job.Revision);
        if (newer == 0)
        {
            counts.Outdated = 1;
            return null;
        }

        var libraries = body.GetProperty("libraries").EnumerateArray().ToList();
        counts.Items = counts.Applied = libraries.Count;
        var ids = libraries.Select(library => library.GetProperty("libraryId").GetGuid()).ToArray();
        var names = libraries.Select(library => ImportItem.Text(library, "name", 200) ?? "?").ToArray();
        await transaction.ExecuteAsync(
            """
            INSERT INTO availability.libraries (instance_id, library_id, name, since_revision)
            SELECT $1, library_id, name, $4 FROM unnest($2, $3) AS n (library_id, name)
            ON CONFLICT (instance_id, library_id) DO UPDATE SET name = excluded.name
            """, cancellationToken, job.InstanceId, ids, names, job.Revision);
        await transaction.ExecuteAsync(
            "DELETE FROM availability.libraries WHERE instance_id = $1 AND library_id <> ALL ($2)",
            cancellationToken, job.InstanceId, ids);
        counts.Removed = await transaction.ExecuteAsync(
            """
            UPDATE availability.copies SET removed_at = now(), revision = greatest(revision, $3)
            WHERE instance_id = $1 AND removed_at IS NULL AND library_id <> ALL ($2)
            """, cancellationToken, job.InstanceId, ids, job.Revision);
        return null;
    }

    private async Task<string?> BatchAsync(
        NpgsqlTransaction transaction, Job job, JsonElement body, Counts counts, CancellationToken cancellationToken)
    {
        var revision = (await transaction.QueryAsync(
            "SELECT revision FROM availability.sync_runs WHERE instance_id = $1 AND run_id = $2",
            row => row.GetInt64(0), cancellationToken, job.InstanceId, job.RunId)).Single();
        var (present, invalidCopyId) = await ApplyAsync(
            transaction, job.InstanceId, revision, body.GetProperty("items"), counts, cancellationToken);
        if (invalidCopyId)
        {
            await transaction.ExecuteAsync(
                "UPDATE availability.sync_runs SET has_invalid_copy_id = true WHERE instance_id = $1 AND run_id = $2",
                cancellationToken, job.InstanceId, job.RunId);
        }

        await transaction.ExecuteAsync(
            "UPDATE availability.copies SET last_run_id = $3 WHERE instance_id = $1 AND copy_id = ANY ($2)",
            cancellationToken, job.InstanceId, present, job.RunId);
        return null;
    }

    private async Task<string?> ChangesAsync(
        NpgsqlTransaction transaction, Job job, JsonElement body, Counts counts, CancellationToken cancellationToken)
    {
        await ApplyAsync(transaction, job.InstanceId, job.Revision!.Value, body.GetProperty("upserts"), counts, cancellationToken);

        var listed = body.GetProperty("removedCopyIds").EnumerateArray().Select(ImportItem.ValidCopyId).ToList();
        counts.Items += listed.Count;
        if (listed.Count(id => id is null) is > 0 and var invalid)
            counts.Skipped["invalid_copy_id"] = counts.Skipped.GetValueOrDefault("invalid_copy_id") + invalid;
        var ids = listed.OfType<string>().Distinct().ToArray();
        counts.Removed = (await transaction.QueryAsync(
            """
            SELECT count(*)::int FROM availability.copies
            WHERE instance_id = $1 AND copy_id = ANY ($2) AND removed_at IS NULL AND revision <= $3
            """, row => row.GetInt32(0), cancellationToken, job.InstanceId, ids, job.Revision)).Single();
        // Ślad powstaje także po nieznanej kopii, bo mogła być w partii przebiegu, która dopiero nadejdzie.
        var written = await transaction.ExecuteAsync(
            """
            INSERT INTO availability.copies AS c (instance_id, copy_id, revision, removed_at)
            SELECT $1, copy_id, $3, now() FROM unnest($2) AS copy_id
            ON CONFLICT (instance_id, copy_id) DO UPDATE SET removed_at = now(), revision = excluded.revision
            WHERE c.revision <= excluded.revision
            """, cancellationToken, job.InstanceId, ids, job.Revision);
        counts.Outdated += ids.Length - written;
        return null;
    }

    /// <summary>Zapisuje pozycje o podanej rewizji. Zwraca copyId, które wystąpiły, i czy któreś było błędne.</summary>
    private async Task<(string[] Present, bool InvalidCopyId)> ApplyAsync(
        NpgsqlTransaction transaction, Guid instanceId, long revision, JsonElement source, Counts counts,
        CancellationToken cancellationToken)
    {
        var libraries = (await transaction.QueryAsync(
            "SELECT library_id FROM availability.libraries WHERE instance_id = $1",
            row => row.GetGuid(0), cancellationToken, instanceId)).ToHashSet();
        var fields = await matcher.FieldsAsync(cancellationToken);

        List<string> present = [];
        List<ImportItem> items = [];
        // Kopie, których najnowsza przysłana treść została pominięta.
        HashSet<string> refused = [];
        var invalidCopyId = false;
        foreach (var json in source.EnumerateArray())
        {
            counts.Items++;
            var copyId = ImportItem.ReadCopyId(json);
            if (copyId is not null) present.Add(copyId);
            else invalidCopyId = true;

            var (item, error) = ImportItem.Parse(json, libraries, fields);
            if (item is not null)
            {
                items.Add(item);
                refused.Remove(item.CopyId);
                continue;
            }

            counts.Skipped[error!] = counts.Skipped.GetValueOrDefault(error!) + 1;
            if (copyId is not null) refused.Add(copyId);
        }

        // Starszych danych nie stosujemy. Usuniętą kopię przywraca dopiero wyższa rewizja.
        var stored = (await transaction.QueryAsync(
            """
            SELECT copy_id, revision, removed_at IS NOT NULL FROM availability.copies
            WHERE instance_id = $1 AND copy_id = ANY ($2)
            """, row => (CopyId: row.GetString(0), Revision: row.GetInt64(1), Removed: row.GetBoolean(2)),
            cancellationToken, instanceId, present.ToArray())).ToDictionary(row => row.CopyId);
        counts.Outdated = items.RemoveAll(item => stored.TryGetValue(item.CopyId, out var copy)
            && (copy.Removed ? revision <= copy.Revision : revision < copy.Revision));

        // Najpierw filmy i seriale, bo odcinek bierze decyzję z zapisanego już serialu.
        var titles = items.Where(item => item.Type != "episode").ToList();
        var decisions = await DecisionsAsync(transaction, instanceId, titles, cancellationToken);
        var matches = await matcher.MatchAsync(instanceId, titles, decisions, cancellationToken);
        AfterCatalogSaved?.Invoke();
        await SaveAsync(transaction, instanceId, revision, [.. titles.Select((item, index) => (item, matches[index], decisions[index]))], cancellationToken);

        var episodes = items.Where(item => item.Type == "episode").ToList();
        if (episodes.Count > 0)
        {
            var series = (await transaction.QueryAsync(
                "SELECT copy_id, type, library_id FROM availability.copies WHERE instance_id = $1 AND copy_id = ANY ($2) AND library_id IS NOT NULL",
                row => (CopyId: row.GetString(0), IsSeries: row.GetString(1) == "series", LibraryId: row.GetGuid(2)), cancellationToken,
                instanceId, episodes.Select(item => item.SeriesCopyId!).Distinct().ToArray())).ToDictionary(row => row.CopyId);
            bool IsInvalid(ImportItem item) => series.TryGetValue(item.SeriesCopyId!, out var parent) && (!parent.IsSeries || parent.LibraryId != item.LibraryId);
            refused.UnionWith(episodes.Where(IsInvalid).Select(item => item.CopyId));
            var invalid = episodes.RemoveAll(IsInvalid);
            if (invalid > 0) counts.Skipped["invalid_series"] = counts.Skipped.GetValueOrDefault("invalid_series") + invalid;
            counts.WaitingForSeries = await SaveAsync(transaction, instanceId, revision, [.. episodes.Select(item => (item, default(MatchResult), (Decision?)null))], cancellationToken);
        }

        // Portal zostaje przy starszych danych, więc suma już do nich nie pasuje. Bez tego plugin widziałby niezgodność zamiast odrzucenia.
        if (refused.Count > 0)
        {
            await transaction.ExecuteAsync(
                "UPDATE availability.copies SET item_check = NULL WHERE instance_id = $1 AND copy_id = ANY ($2) AND revision <= $3 AND item_check IS NOT NULL",
                cancellationToken, instanceId, refused.ToArray(), revision);
        }

        counts.Applied = titles.Count + episodes.Count;
        counts.Pending = matches.Count(match => match.PendingReason is not (null or "ignored"));
        return ([.. present], invalidCopyId);
    }

    /// <summary>
    /// Decyzje moderatora dla pozycji. Moderator zmienia je pod tą samą blokadą kolejki instancji, którą trzyma
    /// worker, więc nie zmienią się w trakcie zadania. Gdy zmienił się sam tytuł, obowiązuje decyzja zapisana przy kopii.
    /// </summary>
    private static Task<List<Decision?>> DecisionsAsync(
        NpgsqlTransaction transaction, Guid instanceId, IReadOnlyList<ImportItem> items, CancellationToken cancellationToken) =>
        transaction.QueryAsync(
            """
            SELECT coalesce(d.decision_id, p.decision_id), CASE WHEN d.decision_id IS NULL THEN p.media_id ELSE d.media_id END
            FROM unnest($2, $3, $4, $5, $6, $7, $8) WITH ORDINALITY AS n (copy_id, type, title, year, imdb, tmdb, tvdb, position)
            LEFT JOIN availability.decisions d ON d.instance_id = $1
                AND d.match_key = availability.match_key(n.type, n.title, n.year, n.imdb, n.tmdb, n.tvdb)
            LEFT JOIN availability.copies c ON c.instance_id = $1 AND c.copy_id = n.copy_id AND c.type = n.type
                AND (c.source_imdb, c.source_tmdb, c.source_tvdb) IS NOT DISTINCT FROM (n.imdb, n.tmdb, n.tvdb)
            LEFT JOIN availability.decisions p ON p.decision_id = c.decision_id
            ORDER BY n.position
            """,
            row => row.IsDBNull(0) ? null : new Decision(row.GetGuid(0), row.Nullable<Guid?>(1)), cancellationToken, instanceId,
            items.Select(item => item.CopyId).ToArray(), items.Select(item => item.Type).ToArray(), items.Select(item => item.Title).ToArray(),
            items.Select(item => item.Year).ToArray(), items.Select(item => item.Ids.GetValueOrDefault("imdb")).ToArray(),
            items.Select(item => item.Ids.GetValueOrDefault("tmdb")).ToArray(), items.Select(item => item.Ids.GetValueOrDefault("tvdb")).ToArray());

    private static async Task<string?> CompleteAsync(
        NpgsqlTransaction transaction, Job job, JsonElement body, Counts counts, CancellationToken cancellationToken)
    {
        var received = (await transaction.QueryAsync(
            """
            SELECT count(*), coalesce(sum(item_count), 0)::bigint, coalesce(max(sequence), -1), coalesce(bool_and(status = 'done'), true)
            FROM availability.sync_jobs WHERE instance_id = $1 AND run_id = $2 AND kind = 'batch'
            """, row => (Batches: row.GetInt64(0), Items: row.GetInt64(1), Last: row.GetInt32(2), Done: row.GetBoolean(3)),
            cancellationToken, job.InstanceId, job.RunId)).Single();
        counts.Items = (int)received.Items;

        // Numery partii są unikalne, więc zgodna liczba i najwyższy numer oznaczają komplet od zera.
        var complete = received.Done && received.Batches == body.GetProperty("batchCount").GetInt64()
            && received.Last == received.Batches - 1 && received.Items == body.GetProperty("itemCount").GetInt64();
        var run = (await transaction.QueryAsync(
            """
            UPDATE availability.sync_runs SET status = $3 WHERE instance_id = $1 AND run_id = $2
            RETURNING revision, has_invalid_copy_id
            """, row => (Revision: row.GetInt64(0), HasInvalidCopyId: row.GetBoolean(1)),
            cancellationToken, job.InstanceId, job.RunId, complete ? "completed" : "failed")).Single();
        if (!complete)
        {
            counts.RemovalSkipped = true;
            return "incomplete_run";
        }

        // Kopii, których plugin nie mógł odczytać, nie wolno uznać za skasowane.
        counts.Partial = body.TryGetProperty("partial", out var partial) && partial.ValueKind == JsonValueKind.True;
        if (run.HasInvalidCopyId || counts.Partial)
        {
            counts.RemovalSkipped = true;
        }
        else
        {
            counts.Removed = await transaction.ExecuteAsync(
                """
                UPDATE availability.copies SET removed_at = now(), revision = $3
                WHERE instance_id = $1 AND removed_at IS NULL AND revision < $3 AND last_run_id IS DISTINCT FROM $2
                """, cancellationToken, job.InstanceId, job.RunId, run.Revision);
        }

        await transaction.ExecuteAsync(
            """
            UPDATE availability.instances SET last_run_at = now(), last_sync_at = CASE WHEN $2 THEN last_sync_at ELSE now() END, partial_at = CASE WHEN $2 THEN now() END
            WHERE instance_id = $1
            """, cancellationToken, job.InstanceId, counts.Partial);
        // Niepełny przebieg niczego nie potwierdza: reszta zastanych plików dopiero przyjdzie, a prośba o pełną listę czeka dalej.
        if (!counts.Partial)
        {
            // Pliki, które od teraz dojdą do tych bibliotek, są nowe.
            await transaction.ExecuteAsync(
                "UPDATE availability.libraries SET settled = true WHERE instance_id = $1 AND since_revision <= $2 AND NOT settled",
                cancellationToken, job.InstanceId, run.Revision);
            await transaction.ExecuteAsync(
                """
                UPDATE availability.full_sync_requests q SET finished_at = now(), received = $3, removed = $4, removal_skipped = $5
                FROM availability.sync_runs r WHERE q.instance_id = $1 AND q.finished_at IS NULL AND r.instance_id = $1 AND r.run_id = $2 AND r.created_at >= q.requested_at
                """, cancellationToken, job.InstanceId, job.RunId, counts.Items, counts.Removed, counts.RemovalSkipped);
        }

        return null;
    }

    /// <summary>Zapisuje całą partię jednym zapytaniem. Zwraca liczbę odcinków, które czekają na swój serial.</summary>
    private static async Task<int> SaveAsync(
        NpgsqlTransaction transaction, Guid instanceId, long revision, IReadOnlyList<(ImportItem Item, MatchResult Match, Decision? Decision)> rows,
        CancellationToken cancellationToken)
    {
        if (rows.Count == 0) return 0;
        // Powtórzone copyId: obowiązuje ostatnia pozycja.
        var values = rows.GroupBy(row => row.Item.CopyId).Select(group => group.Last()).Select(row => new
        {
            copy_id = row.Item.CopyId, type = row.Item.Type, library_id = row.Item.LibraryId, series_copy_id = row.Item.SeriesCopyId,
            media_id = row.Match.MediaId, pending_reason = row.Match.PendingReason, decision_id = row.Decision?.DecisionId,
            width = row.Item.Width, height = row.Item.Height, video_range = row.Item.VideoRange, video_codec = row.Item.VideoCodec,
            edition = row.Item.Edition, audio = row.Item.Audio, subtitles = row.Item.Subtitles, cover_sha256 = row.Item.CoverSha256,
            // Osobna kolumna, bo source_title filmu i serialu może być nazwą pliku i nikomu go nie pokazujemy.
            source_title = row.Item.Type == "episode" ? null : row.Item.Title, episode_title = row.Item.Type == "episode" ? row.Item.Title : null,
            source_original_title = row.Item.OriginalTitle, source_language = row.Item.Language, source_year = row.Item.Year,
            source_imdb = row.Item.Ids.GetValueOrDefault("imdb"), source_tmdb = row.Item.Ids.GetValueOrDefault("tmdb"), source_tvdb = row.Item.Ids.GetValueOrDefault("tvdb"),
            display_order = row.Item.DisplayOrder, season_number = row.Item.SeasonNumber, episode_number = row.Item.EpisodeNumber,
            episode_number_end = row.Item.EpisodeNumberEnd, air_date = row.Item.AirDate,
            // Przy filmie to długość tej wersji. Po niej widać, że wersja reżyserska to nie zwykły duplikat.
            runtime_minutes = row.Item.RuntimeMinutes, added_at = row.Item.AddedAt,
            file_sent = row.Item.FileSent, size_bytes = row.Item.SizeBytes, duration_seconds = row.Item.DurationSeconds, bitrate = row.Item.Bitrate, container = row.Item.Container,
            video_bitrate = row.Item.VideoBitrate, frame_rate = row.Item.FrameRate, bit_depth = row.Item.BitDepth, has_video = row.Item.HasVideo,
            item_check = row.Item.Check,
        });
        string[] columns =
        [
            "type", "library_id", "series_copy_id", "media_id", "pending_reason", "width", "height", "video_range", "video_codec", "edition", "audio", "subtitles",
            "source_title", "source_original_title", "source_language", "source_year", "source_imdb", "source_tmdb", "source_tvdb", "cover_sha256",
            "display_order", "season_number", "episode_number", "episode_number_end", "air_date", "episode_title", "runtime_minutes",
            "file_sent", "size_bytes", "duration_seconds", "bitrate", "container", "video_bitrate", "frame_rate", "bit_depth", "has_video",
        ];
        string List(string prefix) => string.Join(", ", columns.Select(column => prefix + column));
        return (await transaction.QueryAsync(
            $"""
            WITH n AS (
                SELECT r.*, s.copy_id IS NOT NULL AS has_series, s.media_id AS series_media_id, s.pending_reason AS series_reason,
                    coalesce(known.seen, now()) AS first_seen_at,
                    -- W zastanej bibliotece liczy się tylko data z Jellyfina. Później data pliku bywa stara, choć plik jest nowy,
                    -- a kolejny plik znanego tytułu (inna nazwa, lepsza jakość) dostaje datę pierwszego.
                    CASE WHEN l.settled THEN coalesce(known.arrived, greatest(r.added_at, now())) ELSE r.added_at END AS arrived_at
                FROM jsonb_to_recordset($3::jsonb) AS r (copy_id text, type text, library_id uuid, series_copy_id text, media_id uuid, pending_reason text, decision_id uuid,
                    width integer, height integer, video_range text, video_codec text, edition text, audio text, subtitles text, cover_sha256 text,
                    source_title text, source_original_title text, source_language text, source_year integer, source_imdb text, source_tmdb text, source_tvdb text,
                    display_order text, season_number integer, episode_number integer, episode_number_end integer, air_date date, episode_title text, runtime_minutes integer, added_at timestamptz,
                    file_sent boolean, size_bytes bigint, duration_seconds integer, bitrate bigint, container text, video_bitrate bigint, frame_rate double precision, bit_depth integer, has_video boolean, item_check text)
                LEFT JOIN availability.copies s ON s.instance_id = $1 AND s.copy_id = r.series_copy_id AND s.type = 'series' AND s.removed_at IS NULL
                LEFT JOIN availability.libraries l ON l.instance_id = $1 AND l.library_id = r.library_id
                CROSS JOIN LATERAL (
                    SELECT min(seen) AS seen, min(arrived) AS arrived FROM (
                        SELECT o.first_seen_at AS seen, coalesce(o.arrived_at, '-infinity') AS arrived FROM availability.copies o
                        WHERE r.type = 'movie' AND o.type = 'movie' AND o.instance_id = $1 AND o.copy_id <> r.copy_id AND o.media_id = r.media_id
                        UNION ALL
                        -- Pozycja przed decyzją moderatora nie ma jeszcze media_id.
                        SELECT o.first_seen_at, coalesce(o.arrived_at, '-infinity') FROM availability.copies o
                        WHERE r.type = 'movie' AND o.type = 'movie' AND o.instance_id = $1 AND o.copy_id <> r.copy_id AND o.library_id IS NOT NULL
                            AND o.match_key = availability.match_key(r.type, r.source_title, r.source_year, r.source_imdb, r.source_tmdb, r.source_tvdb)
                        UNION ALL
                        SELECT o.first_seen_at, coalesce(o.arrived_at, '-infinity') FROM availability.copies o
                        WHERE r.type = 'episode' AND o.type = 'episode' AND o.instance_id = $1 AND o.copy_id <> r.copy_id AND o.media_id = s.media_id
                            AND o.season_number IS NOT DISTINCT FROM r.season_number AND o.episode_number IS NOT DISTINCT FROM r.episode_number
                            AND (r.episode_number IS NOT NULL OR (o.air_date, o.episode_title) IS NOT DISTINCT FROM (r.air_date, r.episode_title))
                    ) earlier
                ) known
            ), saved AS (
                INSERT INTO availability.copies AS c (instance_id, revision, copy_id, decision_id, item_check, added_at, first_seen_at, arrived_at, {List("")})
                SELECT $1, $2, copy_id, decision_id, item_check, added_at, first_seen_at, arrived_at, type, library_id, series_copy_id,
                    CASE WHEN type = 'episode' THEN series_media_id ELSE media_id END,
                    CASE WHEN type <> 'episode' THEN pending_reason WHEN has_series THEN series_reason ELSE 'no_series' END,
                    width, height, video_range, video_codec, edition, audio::jsonb, subtitles::jsonb,
                    source_title, source_original_title, source_language, source_year, source_imdb, source_tmdb, source_tvdb, cover_sha256,
                    display_order, season_number, episode_number, episode_number_end, air_date, episode_title, runtime_minutes,
                    file_sent, size_bytes, duration_seconds, bitrate, container, video_bitrate, frame_rate, bit_depth, has_video
                FROM n
                ON CONFLICT (instance_id, copy_id) DO UPDATE SET revision = excluded.revision, removed_at = NULL, updated_at = now(), decision_id = excluded.decision_id, item_check = excluded.item_check,
                    changed_at = CASE WHEN c.removed_at IS NOT NULL OR ({List("c.")}) IS DISTINCT FROM ({List("excluded.")}) THEN now() ELSE c.changed_at END,
                    -- Bez library_id to sam ślad po usunięciu, czyli plik widzimy pierwszy raz. Poza tym data raz ustalona się nie zmienia.
                    added_at = coalesce(excluded.added_at, c.added_at),
                    first_seen_at = CASE WHEN c.library_id IS NULL THEN excluded.first_seen_at ELSE c.first_seen_at END,
                    arrived_at = CASE WHEN c.library_id IS NULL THEN excluded.arrived_at ELSE coalesce(c.arrived_at, excluded.added_at) END,
                    {string.Join(", ", columns.Select(column => $"{column} = excluded.{column}"))}
                RETURNING pending_reason)
            SELECT count(*) FILTER (WHERE pending_reason = 'no_series')::int FROM saved
            """, row => row.GetInt32(0), cancellationToken, instanceId, revision, JsonSerializer.Serialize(values))).Single();
    }
}
