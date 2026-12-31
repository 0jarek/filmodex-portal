using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Movies;

/// <summary>Zwiastun to zwykły link do serwisu z filmami. Portal niczego stamtąd nie pobiera.</summary>
public static class Trailers
{
    /// <summary>Kolejność: oficjalny po polsku, w języku strony, po angielsku.</summary>
    public static async Task<object?> BestAsync(Guid mediaId, string? lang, NpgsqlDataSource database, CancellationToken cancellationToken) => (await database.QueryAsync(
        """
        SELECT service, key, language FROM catalog.title_trailers WHERE media_id = $1 AND language IN ('pl', 'en', $2)
        ORDER BY language = 'pl' AND official DESC, language = $2 DESC, language = 'en' DESC, official DESC LIMIT 1
        """, row => (Service: row.GetString(0), Key: row.GetString(1), Language: row.GetString(2)), cancellationToken, mediaId, lang ?? ""))
        .Select(best => Address(best.Service, best.Key) is { } url ? new { service = best.Service, url, language = best.Language } : null).FirstOrDefault();

    /// <summary>Tylko znane serwisy. Numer sprawdził worker, a drugi raz pilnuje go tabela.</summary>
    private static string? Address(string service, string key) => service switch
    {
        "youtube" => "https://www.youtube.com/watch?v=" + Uri.EscapeDataString(key),
        "vimeo" => "https://vimeo.com/" + Uri.EscapeDataString(key),
        _ => null,
    };
}
