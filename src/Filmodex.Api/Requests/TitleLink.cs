using System.Text.RegularExpressions;

namespace Filmodex.Api.Requests;

/// <summary>Tytuł, na który wskazuje link do TMDB albo IMDb. Typu nie znamy, gdy to IMDb.</summary>
/// <param name="Season">Z linku do sezonu w TMDB.</param>
public sealed record TitleLink(string Provider, string Id, string? Type, int? Season = null)
{
    public static TitleLink Tmdb(string type, int id, int? season = null) => new("tmdb", $"{id}", type, season);

    /// <summary>Adres złożony od nowa z samego numeru. Wklejonego adresu portal nie zapisuje i nie otwiera.</summary>
    public static string? Address(string? type, int? tmdb, string? imdb) =>
        tmdb is not null && type is not null ? $"https://www.themoviedb.org/{(type == "series" ? "tv" : "movie")}/{tmdb}" : imdb is not null ? $"https://www.imdb.com/title/{imdb}/" : null;
}

/// <summary>Czyta wklejony link. Liczy się dokładna nazwa serwisu, więc podobne adresy odpadają.</summary>
public static partial class TitleLinks
{
    private const int MaxLength = 500;
    private static readonly string[] TmdbHosts = ["www.themoviedb.org", "themoviedb.org"];
    private static readonly string[] ImdbHosts = ["www.imdb.com", "imdb.com", "m.imdb.com"];

    public static TitleLink? Read(string? typed)
    {
        var text = typed?.Trim() ?? "";
        // Ukośnik wsteczny i znaki spoza ASCII różne programy czytają różnie.
        if (text.Length is 0 or > MaxLength || text.Any(character => character is <= ' ' or > '~' or '\\')) return null;
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var address) || address.Scheme is not ("https" or "http") || address.UserInfo != "" || !address.IsDefaultPort) return null;
        var path = address.AbsolutePath;
        if (TmdbHosts.Contains(address.Host) && TmdbPath().Match(path) is { Success: true } tmdb && int.TryParse(tmdb.Groups["id"].Value, out var id) && id > 0)
        {
            var type = tmdb.Groups["type"].Value == "tv" ? "series" : "movie";
            return TitleLink.Tmdb(type, id, type == "series" && int.TryParse(tmdb.Groups["season"].Value, out var season) && season > 0 ? season : null);
        }

        return ImdbHosts.Contains(address.Host) && ImdbPath().Match(path) is { Success: true } imdb ? new TitleLink("imdb", imdb.Groups["id"].Value, null) : null;
    }

    [GeneratedRegex(@"^/(?:[a-z]{2}(?:-[A-Za-z]{2})?/)?(?<type>movie|tv)/(?<id>[0-9]{1,9})(?:-[^/]*)?(?:/season/(?<season>[0-9]{1,3}))?(?:/.*)?\z")]
    private static partial Regex TmdbPath();

    [GeneratedRegex(@"^/(?:[a-z]{2}(?:-[A-Za-z]{2})?/)?title/(?<id>tt[0-9]{7,10})(?:/.*)?\z")]
    private static partial Regex ImdbPath();
}
