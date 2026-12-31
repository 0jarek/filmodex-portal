using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Personal;
using Filmodex.Api.Requests;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Movies;

public sealed record WatchlistRequest(Guid MediaId, bool Saved);

/// <summary>
/// Prywatna lista „Chcę obejrzeć”. Każde zapytanie dotyczy tylko zalogowanego. Nie zapisujemy jej zmian w dzienniku,
/// a film jest w treści żądania, a nie w adresie, żeby nie trafił do logów WWW.
/// </summary>
public sealed class Watchlist([FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database)
{
    private const int MaxEntries = 5000;

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/watchlist", async (
            MovieFilter filter, ClaimsPrincipal user, Watchlist list, TileMarks marks, MovieSearch search, CancellationToken cancellationToken) =>
        {
            var (total, movies) = await search.FindAsync(user.Id(), filter, await list.AllAsync(user.Id(), cancellationToken), cancellationToken);
            var mine = await marks.ReadAsync(user.Id(), movies.Select(movie => movie.MediaId), RequestEndpoints.Managed(user), cancellationToken);
            return new { total, page = filter.Page, pageSize = MovieSearch.PageSize, movies = movies.Select(movie => MovieEndpoints.Tile(movie, mine)) };
        }).AddEndpointFilter(MovieFilter.RefuseWrong);
        app.MapPut("/api/watchlist", async Task<IResult> (
            WatchlistRequest request, ClaimsPrincipal user, Watchlist list, MovieSearch search, CancellationToken cancellationToken) =>
        {
            if (!request.Saved)
            {
                await list.RemoveAsync(user.Id(), request.MediaId, cancellationToken);
                return Results.NoContent();
            }

            if (!await search.ExistsAsync(request.MediaId, cancellationToken)) return new ApiError(404, "not_found", "Nie ma takiego tytułu.");
            return await list.AddAsync(user.Id(), request.MediaId, cancellationToken)
                ? Results.NoContent() : new ApiError(409, "list_full", "Lista jest pełna.");
        });
    }

    /// <summary>Które z podanych filmów są na liście.</summary>
    public async Task<HashSet<Guid>> SavedAsync(Guid userId, IEnumerable<Guid> movies, CancellationToken cancellationToken) =>
        [.. await database.QueryAsync("SELECT media_id FROM user_data.watchlist WHERE user_id = $1 AND media_id = ANY ($2)",
            row => row.GetGuid(0), cancellationToken, userId, movies.ToArray())];

    /// <summary>Cała lista z datami dodania.</summary>
    public Task<List<(Guid MediaId, DateTime AddedAt)>> DatesAsync(Guid userId, CancellationToken cancellationToken) => database.QueryAsync(
        "SELECT media_id, added_at FROM user_data.watchlist WHERE user_id = $1", row => (row.GetGuid(0), row.GetDateTime(1)), cancellationToken, userId);

    private async Task<Guid[]> AllAsync(Guid userId, CancellationToken cancellationToken) =>
        [.. await database.QueryAsync("SELECT media_id FROM user_data.watchlist WHERE user_id = $1 ORDER BY added_at DESC, media_id",
            row => row.GetGuid(0), cancellationToken, userId)];

    private async Task<bool> AddAsync(Guid userId, Guid mediaId, CancellationToken cancellationToken) => await database.ExecuteAsync(
        $"""
        INSERT INTO user_data.watchlist (user_id, media_id)
        SELECT $1, $2 WHERE (SELECT count(*) FROM user_data.watchlist WHERE user_id = $1) < {MaxEntries} ON CONFLICT DO NOTHING
        """, cancellationToken, userId, mediaId) > 0 || (await SavedAsync(userId, [mediaId], cancellationToken)).Count > 0;

    private Task RemoveAsync(Guid userId, Guid mediaId, CancellationToken cancellationToken) =>
        database.ExecuteAsync("DELETE FROM user_data.watchlist WHERE user_id = $1 AND media_id = $2", cancellationToken, userId, mediaId);
}
