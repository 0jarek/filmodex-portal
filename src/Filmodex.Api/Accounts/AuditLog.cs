using System.Text.Json;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Accounts;

/// <summary>
/// Dziennik działań na kontach i ustawieniach. Zmiany filmów są osobno, w catalog.history.
/// Nie wolno tu zapisywać haseł, tokenów, linków ani kodów.
/// </summary>
public sealed class AuditLog([FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database)
{
    private const string Insert =
        "INSERT INTO identity.audit (actor_id, action, subject_id, instance_id, details) VALUES ($1, $2, $3, $4, $5::text::jsonb)";

    public Task WriteAsync(
        Guid? actor, string action, CancellationToken cancellationToken, Guid? subject = null, Guid? instance = null, object? details = null) =>
        database.ExecuteAsync(Insert, cancellationToken, actor, action, subject, instance, Json(details));

    /// <summary>W tej samej transakcji co zmiana, więc nie ma zmiany konta bez wpisu.</summary>
    public static Task WriteAsync(
        NpgsqlTransaction transaction, Guid? actor, string action, CancellationToken cancellationToken, Guid? subject = null, object? details = null) =>
        transaction.ExecuteAsync(Insert, cancellationToken, actor, action, subject, null, Json(details));

    private static string? Json(object? details) => details is null ? null : JsonSerializer.Serialize(details, JsonSerializerOptions.Web);
}
