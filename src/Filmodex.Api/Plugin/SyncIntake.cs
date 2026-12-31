using System.Security.Cryptography;
using System.Text.Json;
using Filmodex.Api.Http;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Plugin;

/// <summary>Żądanie synchronizacji po sprawdzeniu struktury. Key to identyfikator operacji z API pluginu.</summary>
public sealed record SyncRequest(
    string Kind, string Key, byte[] Body, long? Revision = null, Guid? RunId = null, int? Sequence = null, int? ItemCount = null);

public sealed record SyncJobRow(Guid JobId, string Status, string? Error, JsonElement? Result);

/// <summary>Trwale zapisuje zadania synchronizacji. Wykonuje je worker.</summary>
public sealed class SyncIntake([FromKeyedServices(DbRole.Availability)] NpgsqlDataSource database)
{
    public async Task<IResult> AcceptAsync(Guid instanceId, SyncRequest request, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Blokada ustala kolejność zadań instancji. NO KEY, żeby nie czekać na workera, który zapisuje kopie.
        await transaction.ExecuteAsync(
            "SELECT FROM availability.instances WHERE instance_id = $1 FOR NO KEY UPDATE", cancellationToken, instanceId);

        var hash = SHA256.HashData(request.Body);
        var existing = await transaction.QueryAsync(
            "SELECT job_id, body_hash FROM availability.sync_jobs WHERE instance_id = $1 AND operation_key = $2",
            row => (JobId: row.GetGuid(0), Hash: row.GetFieldValue<byte[]>(1)), cancellationToken, instanceId, request.Key);
        if (existing.Count > 0)
        {
            return existing[0].Hash.AsSpan().SequenceEqual(hash)
                ? Accepted(existing[0].JobId)
                : new ApiError(409, "content_mismatch", "Ta operacja została już przyjęta z inną treścią.");
        }

        if (request.Kind == "run_start")
        {
            await transaction.ExecuteAsync(
                "UPDATE availability.sync_runs SET status = 'superseded' WHERE instance_id = $1 AND status = 'open'",
                cancellationToken, instanceId);
            await transaction.ExecuteAsync(
                "INSERT INTO availability.sync_runs (instance_id, run_id, revision, status) VALUES ($1, $2, $3, 'open')",
                cancellationToken, instanceId, request.RunId, request.Revision);
        }
        else if (request.RunId is not null)
        {
            var run = await transaction.QueryAsync(
                """
                SELECT status, created_at < now() - interval '24 hours' FROM availability.sync_runs
                WHERE instance_id = $1 AND run_id = $2
                """, row => (Status: row.GetString(0), Expired: row.GetBoolean(1)), cancellationToken, instanceId, request.RunId);
            if (run.Count == 0) return new ApiError(404, "unknown_run", "Nie ma takiego przebiegu.");
            if (run[0].Status != "open") return new ApiError(409, "run_closed", "Ten przebieg jest już zakończony lub unieważniony.");
            if (run[0].Expired) return new ApiError(409, "run_expired", "Ten przebieg wygasł po 24 godzinach.");
            if (request.Kind == "complete")
            {
                await transaction.ExecuteAsync(
                    "UPDATE availability.sync_runs SET status = 'closing' WHERE instance_id = $1 AND run_id = $2",
                    cancellationToken, instanceId, request.RunId);
            }
        }

        var jobId = Guid.CreateVersion7();
        await transaction.ExecuteAsync(
            "INSERT INTO availability.sync_queues (instance_id) VALUES ($1) ON CONFLICT DO NOTHING", cancellationToken, instanceId);
        await transaction.ExecuteAsync(
            """
            INSERT INTO availability.sync_jobs
                (job_id, instance_id, kind, operation_key, body_hash, body, revision, run_id, sequence, item_count)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10)
            """, cancellationToken, jobId, instanceId, request.Kind, request.Key, hash, request.Body,
            request.Revision, request.RunId, request.Sequence, request.ItemCount);
        if (request.Revision is not null)
        {
            await transaction.ExecuteAsync(
                "UPDATE availability.instances SET last_revision = greatest(last_revision, $2) WHERE instance_id = $1",
                cancellationToken, instanceId, request.Revision);
        }

        await transaction.CommitAsync(cancellationToken);
        return Accepted(jobId);
    }

    public async Task<SyncJobRow?> FindJobAsync(Guid instanceId, Guid jobId, CancellationToken cancellationToken) =>
        (await database.QueryAsync(
            "SELECT status, error, result FROM availability.sync_jobs WHERE instance_id = $1 AND job_id = $2",
            row => new SyncJobRow(jobId, row.GetString(0), row.Nullable<string>(1),
                row.IsDBNull(2) ? null : JsonDocument.Parse(row.GetString(2)).RootElement),
            cancellationToken, instanceId, jobId)).FirstOrDefault();

    public async Task<long> LastRevisionAsync(Guid instanceId, CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT last_revision FROM availability.instances WHERE instance_id = $1",
            row => row.GetInt64(0), cancellationToken, instanceId)).FirstOrDefault();

    private static IResult Accepted(Guid jobId) =>
        Results.Json(new { jobId }, statusCode: StatusCodes.Status202Accepted);
}
