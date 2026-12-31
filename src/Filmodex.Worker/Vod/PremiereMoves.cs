using Filmodex.Data;
using Npgsql;

namespace Filmodex.Worker.Vod;

/// <summary>Porównuje daty premier przed zapisem i po nim. Co się przesunęło, o tym portal raz powie śledzącym.</summary>
public static class PremiereMoves
{
    /// <returns>Null, gdy nikt nie śledzi tytułu albo to pierwsze daty z tego źródła.</returns>
    public static async Task<string?> ShownAsync(NpgsqlTransaction transaction, Guid mediaId, string source, CancellationToken cancellationToken) =>
        (await transaction.QueryAsync("SELECT catalog.shown_dates($1, $2)::text", row => row.Nullable<string>(0), cancellationToken, mediaId, source)).FirstOrDefault();

    public static async Task NoteAsync(NpgsqlTransaction transaction, Guid mediaId, string? shown, CancellationToken cancellationToken)
    {
        if (shown is not null) await transaction.ExecuteAsync("SELECT catalog.note_moves($1, $2::jsonb)", cancellationToken, mediaId, shown);
    }
}
