using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Personal;

/// <summary>
/// Głosy 1-10. Kto jak ocenił, wie tylko sam głosujący: nikt, także administrator, nie dostaje niczego poza średnią i liczbą głosów,
/// które wyszukiwarka czyta z widoku catalog.community_ratings.
/// </summary>
public sealed class CommunityRatings([FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database)
{
    /// <summary>Oceny tej jednej osoby.</summary>
    public async Task<Dictionary<Guid, int>> MineAsync(Guid userId, Guid[] titles, CancellationToken cancellationToken) => (await database.QueryAsync(
        "SELECT media_id, value::int FROM user_data.ratings WHERE user_id = $1 AND media_id = ANY($2)", row => (Title: row.GetGuid(0), Value: row.GetInt32(1)), cancellationToken, userId, titles))
        .ToDictionary(row => row.Title, row => row.Value);

    /// <param name="value">Null cofa głos.</param>
    public Task SaveAsync(Guid userId, Guid mediaId, int? value, CancellationToken cancellationToken) => value is null
        ? database.ExecuteAsync("DELETE FROM user_data.ratings WHERE media_id = $1 AND user_id = $2", cancellationToken, mediaId, userId)
        : database.ExecuteAsync(
            "INSERT INTO user_data.ratings (media_id, user_id, value) VALUES ($1, $2, $3::int) ON CONFLICT (media_id, user_id) DO UPDATE SET value = excluded.value, updated_at = now()",
            cancellationToken, mediaId, userId, value);
}
