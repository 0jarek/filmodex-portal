using System.Text.Json;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Tidy;

/// <summary>Zapisany widok: filtr, sortowanie i kolumny.</summary>
public sealed record FileView(JsonElement Filter, string? Area, string? Sort, bool Desc, string[]? Columns);

public sealed record SavedFilter(Guid Id, string Name, FileView View, bool Shared);

/// <summary>Własne filtry plików. Są prywatne, dopóki główny administrator nie udostępni swojego administratorom serwerów.</summary>
public sealed class FileFilters([FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database)
{
    public const int Max = 50;

    /// <summary>Ta sama nazwa jest już zajęta albo filtrów jest za dużo.</summary>
    public enum Outcome { Saved, Taken, Full, Missing }

    private static FileView View(string text) => JsonSerializer.Deserialize<FileView>(text, JsonSerializerOptions.Web)!;

    public async Task<(List<SavedFilter> Own, List<SavedFilter> Shared, List<string> Hidden)> ListAsync(Guid user, CancellationToken cancellationToken)
    {
        var own = database.QueryAsync("SELECT filter_id, name, body::text, shared FROM user_data.file_filters WHERE user_id = $1 ORDER BY position, name", row => new SavedFilter(row.GetGuid(0), row.GetString(1), View(row.GetString(2)), row.GetBoolean(3)), cancellationToken, user);
        var shared = database.QueryAsync("SELECT filter_id, name, body::text FROM user_data.shared_filters($1)", row => new SavedFilter(row.GetGuid(0), row.GetString(1), View(row.GetString(2)), true), cancellationToken, user);
        var hidden = database.QueryAsync("SELECT preset FROM user_data.hidden_filters WHERE user_id = $1", row => row.GetString(0), cancellationToken, user);
        await Task.WhenAll(own, shared, hidden);
        return (await own, await shared, await hidden);
    }

    /// <param name="id">Null: nowy filtr, na końcu listy.</param>
    public async Task<(Outcome Outcome, Guid Id)> SaveAsync(Guid user, Guid? id, string name, FileView view, bool shared, CancellationToken cancellationToken)
    {
        try
        {
            var body = JsonSerializer.Serialize(view, JsonSerializerOptions.Web);
            var saved = id is { } known
                ? await database.QueryAsync("UPDATE user_data.file_filters SET name = $3, body = $4::jsonb, shared = $5 WHERE user_id = $1 AND filter_id = $2 RETURNING filter_id", row => row.GetGuid(0), cancellationToken, user, known, name, body, shared)
                : await database.QueryAsync(
                    $"""
                    INSERT INTO user_data.file_filters (user_id, name, body, shared, position) SELECT $1, $2, $3::jsonb, $4, coalesce(max(position), 0) + 1 FROM user_data.file_filters WHERE user_id = $1 HAVING count(*) < {Max}
                    RETURNING filter_id
                    """, row => row.GetGuid(0), cancellationToken, user, name, body, shared);
            return saved is [var saves] ? (Outcome.Saved, saves) : (id is null ? Outcome.Full : Outcome.Missing, default);
        }
        catch (PostgresException problem) when (problem.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return (Outcome.Taken, default);
        }
    }

    public Task DeleteAsync(Guid user, Guid id, CancellationToken cancellationToken) => database.ExecuteAsync("DELETE FROM user_data.file_filters WHERE user_id = $1 AND filter_id = $2", cancellationToken, user, id);

    /// <summary>Nieznane numery pomija, a filtry spoza listy zostają na swoich miejscach.</summary>
    public Task OrderAsync(Guid user, Guid[] ids, CancellationToken cancellationToken) => database.ExecuteAsync(
        "UPDATE user_data.file_filters f SET position = n.place FROM unnest($2::uuid[]) WITH ORDINALITY n(id, place) WHERE f.user_id = $1 AND f.filter_id = n.id", cancellationToken, user, ids);

    public Task HideAsync(Guid user, string preset, bool hidden, CancellationToken cancellationToken) => database.ExecuteAsync(
        hidden ? "INSERT INTO user_data.hidden_filters (user_id, preset) VALUES ($1, $2) ON CONFLICT DO NOTHING" : "DELETE FROM user_data.hidden_filters WHERE user_id = $1 AND preset = $2", cancellationToken, user, preset);
}
