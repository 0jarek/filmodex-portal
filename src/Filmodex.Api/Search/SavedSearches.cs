using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Search;

/// <param name="Query">Adres wyników bez ścieżki, np. „genre=horror”.</param>
/// <param name="Phrase">To, co ktoś wpisał.</param>
/// <param name="Name">Własna nazwa albo null dla ostatnio szukanych.</param>
public sealed record SearchRequest(string? Query, string? Phrase, string? Name);

/// <summary>
/// Prywatne zapisane i ostatnie wyszukiwania. Każde zapytanie dotyczy tylko zalogowanego, a zmian nie ma w dzienniku.
/// Treść jest zawsze w ciele żądania, żeby nie trafiła do logów.
/// </summary>
public sealed class SavedSearches([FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database)
{
    private const int Recent = 10;
    private const int MaxSaved = 100;

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/searches");
        group.MapGet("/", (ClaimsPrincipal user, SavedSearches searches, CancellationToken cancellationToken) => searches.ListAsync(user.Id(), cancellationToken));
        group.MapPost("/", async Task<IResult> (SearchRequest request, ClaimsPrincipal user, SavedSearches searches, CancellationToken cancellationToken) =>
        {
            var (query, phrase, name) = (request.Query?.Trim() ?? "", request.Phrase?.Trim() ?? "", request.Name?.Trim());
            if (query.Length is 0 or > 4000 || phrase.Length > Phrase.MaxLength || name is { Length: 0 or > 60 } || (name ?? phrase) == "")
                return new ApiError(400, "invalid_search", "Podaj nazwę, najwyżej 60 znaków.");
            if (name is null) await searches.RememberAsync(user.Id(), query, phrase, cancellationToken);
            else if (!await searches.SaveAsync(user.Id(), query, phrase, name, cancellationToken)) return new ApiError(409, "searches_full", "Zapisanych wyszukiwań jest już 100.");
            return Results.NoContent();
        });
        group.MapDelete("/recent", async (ClaimsPrincipal user, SavedSearches searches, CancellationToken cancellationToken) =>
        {
            await searches.ClearAsync(user.Id(), cancellationToken);
            return Results.NoContent();
        });
        group.MapDelete("/{searchId:guid}", async (Guid searchId, ClaimsPrincipal user, SavedSearches searches, CancellationToken cancellationToken) =>
        {
            await searches.DeleteAsync(user.Id(), searchId, cancellationToken);
            return Results.NoContent();
        });
    }

    private async Task<object> ListAsync(Guid userId, CancellationToken cancellationToken)
    {
        var rows = await database.QueryAsync("SELECT search_id, name, query, phrase FROM user_data.searches WHERE user_id = $1 ORDER BY used_at DESC",
            row => new { id = row.GetGuid(0), name = row.Nullable<string>(1), query = row.GetString(2), phrase = row.GetString(3) }, cancellationToken, userId);
        return new { saved = rows.Where(row => row.name is not null).OrderBy(row => row.name, StringComparer.CurrentCultureIgnoreCase), recent = rows.Where(row => row.name is null) };
    }

    private async Task RememberAsync(Guid userId, string query, string phrase, CancellationToken cancellationToken)
    {
        await database.ExecuteAsync(
            """
            INSERT INTO user_data.searches (user_id, query, phrase) VALUES ($1, $2, $3)
            ON CONFLICT (user_id, phrase) WHERE name IS NULL DO UPDATE SET query = excluded.query, used_at = now()
            """, cancellationToken, userId, query, phrase);
        await database.ExecuteAsync(
            $"DELETE FROM user_data.searches WHERE user_id = $1 AND name IS NULL AND search_id NOT IN (SELECT search_id FROM user_data.searches WHERE user_id = $1 AND name IS NULL ORDER BY used_at DESC LIMIT {Recent})",
            cancellationToken, userId);
    }

    private async Task<bool> SaveAsync(Guid userId, string query, string phrase, string name, CancellationToken cancellationToken) => await database.ExecuteAsync(
        $"""
        INSERT INTO user_data.searches (user_id, query, phrase, name)
        SELECT $1, $2, $3, $4 WHERE (SELECT count(*) FROM user_data.searches WHERE user_id = $1 AND name IS NOT NULL AND name <> $4) < {MaxSaved}
        ON CONFLICT (user_id, name) WHERE name IS NOT NULL DO UPDATE SET query = excluded.query, phrase = excluded.phrase, used_at = now()
        """, cancellationToken, userId, query, phrase, name) > 0;

    private Task ClearAsync(Guid userId, CancellationToken cancellationToken) =>
        database.ExecuteAsync("DELETE FROM user_data.searches WHERE user_id = $1 AND name IS NULL", cancellationToken, userId);

    private Task DeleteAsync(Guid userId, Guid searchId, CancellationToken cancellationToken) =>
        database.ExecuteAsync("DELETE FROM user_data.searches WHERE user_id = $1 AND search_id = $2", cancellationToken, userId, searchId);
}
