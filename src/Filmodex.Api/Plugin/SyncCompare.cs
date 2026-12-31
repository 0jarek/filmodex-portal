using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Filmodex.Api.Http;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Plugin;

/// <summary>
/// Porównanie listy serwera sumami kontrolnymi. Różnice znajduje i wysyła plugin.
/// Portal podaje tylko swoje sumy i niczego na ich podstawie nie usuwa.
/// </summary>
public sealed class SyncCompare([FromKeyedServices(DbRole.Availability)] NpgsqlDataSource database, FirstImport firstImport)
{
    private const int GroupCount = 256;

    /// <summary>
    /// Wiersze sum. Pusta suma: portal nie ma całej treści albo prosi o nią ponownie. Prośba ustaje, gdy przyjdzie wyższa rewizja,
    /// więc sumy nie trzeba przy niej kasować.
    /// </summary>
    private const string Rows =
        """
        SELECT c.copy_id, CASE WHEN r.copy_id IS NULL THEN c.item_check END FROM availability.copies c
        LEFT JOIN availability.refresh_requests r ON r.instance_id = c.instance_id AND r.copy_id = c.copy_id AND c.revision <= r.revision
        WHERE c.instance_id = $1 AND c.removed_at IS NULL
        """;

    /// <param name="partial">Plugin nie mógł sprawdzić części bibliotek, więc nawet zgodność niczego nie potwierdza.</param>
    public async Task<IResult> CompareAsync(Guid instanceId, long revision, long count, string total, bool partial, CancellationToken cancellationToken)
    {
        if (!(await firstImport.ReadAsync(instanceId, cancellationToken)).IsComplete) return Busy();
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (await IsBusyAsync(transaction, instanceId, revision, cancellationToken)) return Busy();

        var rows = await transaction.QueryAsync(Rows, Row, cancellationToken, instanceId);
        var (sum, groups) = Sums(rows);
        var same = rows.Count == count && sum == total;
        await transaction.ExecuteAsync(
            """
            UPDATE availability.instances SET partial_at = CASE WHEN $2 THEN now() END,
                last_sync_at = CASE WHEN $3 THEN now() ELSE last_sync_at END, compared_at = CASE WHEN $3 THEN now() ELSE compared_at END
            WHERE instance_id = $1
            """, cancellationToken, instanceId, partial, same && !partial);
        if (same && !partial)
        {
            // Tak samo jak po pełnym przebiegu: pliki, które od teraz dojdą do tych bibliotek, są nowe.
            await transaction.ExecuteAsync(
                "UPDATE availability.libraries SET settled = true WHERE instance_id = $1 AND since_revision <= $2 AND NOT settled", cancellationToken, instanceId, revision);
        }

        await transaction.CommitAsync(cancellationToken);
        return same ? Results.Ok(new { same }) : Results.Ok(new { same, groups });
    }

    /// <param name="groups">Pierwsze dwa znaki copyId.</param>
    public async Task<IResult> ItemsAsync(Guid instanceId, long revision, string[] groups, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (await IsBusyAsync(transaction, instanceId, revision, cancellationToken)) return Busy();
        var rows = await transaction.QueryAsync(Rows + " AND left(c.copy_id, 2) = ANY ($2)", Row, cancellationToken, instanceId, groups);
        return Results.Ok(new { items = rows.OrderBy(row => row.CopyId, StringComparer.Ordinal).Select(row => new { copyId = row.CopyId, check = row.Check }) });
    }

    private static (string CopyId, string? Check) Row(DbDataReader row) => (row.GetString(0), row.Nullable<string>(1));

    /// <summary>Blokuje przyjmowanie zadań do końca transakcji, żeby zgodność dotyczyła stanu, który portal potwierdza.</summary>
    private static async Task<bool> IsBusyAsync(NpgsqlTransaction transaction, Guid instanceId, long revision, CancellationToken cancellationToken) =>
        (await transaction.QueryAsync("SELECT last_revision > $2 FROM availability.instances WHERE instance_id = $1 FOR NO KEY UPDATE",
            row => row.GetBoolean(0), cancellationToken, instanceId, revision)).Single()
        // Osobne zapytanie, bo na blokadę mogliśmy czekać, aż ktoś doda zadanie.
        || (await transaction.QueryAsync("SELECT EXISTS (SELECT FROM availability.sync_jobs WHERE instance_id = $1 AND status IN ('queued', 'processing'))",
            row => row.GetBoolean(0), cancellationToken, instanceId)).Single();

    private static ApiError Busy() => new(409, "busy", "Portal ma nowsze albo jeszcze nieprzetworzone dane. Ponów porównanie później.");

    /// <summary>SHA-256 z wierszy „copyId:suma” w kolejności copyId, razem i dla każdej grupy.</summary>
    private static (string Total, string[] Groups) Sums(List<(string CopyId, string? Check)> rows)
    {
        rows.Sort((left, right) => string.CompareOrdinal(left.CopyId, right.CopyId));
        using var total = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var groups = new string[GroupCount];
        var next = 0;
        for (var group = 0; group < GroupCount; group++)
        {
            var (prefix, text) = (group.ToString("x2"), new StringBuilder());
            for (; next < rows.Count && rows[next].CopyId.StartsWith(prefix, StringComparison.Ordinal); next++)
                text.Append(rows[next].CopyId).Append(':').Append(rows[next].Check).Append('\n');
            var bytes = Encoding.ASCII.GetBytes(text.ToString());
            total.AppendData(bytes);
            groups[group] = Convert.ToHexStringLower(SHA256.HashData(bytes));
        }

        return (Convert.ToHexStringLower(total.GetHashAndReset()), groups);
    }
}
