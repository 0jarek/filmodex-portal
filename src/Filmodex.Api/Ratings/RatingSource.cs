namespace Filmodex.Api.Ratings;

/// <param name="Scale">Najwyższa ocena w skali źródła. W bazie wszystkie są w skali 0-10.</param>
/// <param name="Weight">
/// Ile głosów daje ocenie tyle samo znaczenia, co średniej źródła. Zależy od tego, ile głosów mają tam zwykłe tytuły.
/// </param>
/// <param name="HasVotes">False, gdy źródło nigdy nie podaje liczby głosów. Wtedy najmniejsza liczba głosów go nie dotyczy.</param>
public sealed record RatingSource(string Name, int Scale, int Weight, bool HasVotes = true)
{
    /// <summary>Wszystkie znane źródła, w kolejności na ekranach. Te same nazwy zna strona WWW.</summary>
    public static readonly RatingSource[] All =
    [
        new("imdb", 10, 5000), new("tmdb", 10, 200), new("community", 10, 3), new("trakt", 100, 500), new("letterboxd", 5, 1000), new("tomatoes", 100, 20),
        new("popcorn", 100, 500), new("metacritic", 100, 10), new("metacriticuser", 10, 50), new("rogerebert", 4, 1, false), new("myanimelist", 10, 5000),
    ];

    public static readonly string[] Names = [.. All.Select(source => source.Name)];

    /// <summary>Mają je prawie wszystkie tytuły, więc ranking zaczyna od pierwszego z nich, które ma dane.</summary>
    public static readonly string[] Complete = ["imdb", "tmdb", "community"];

    /// <summary>Przy kilkunastu osobach jeden głos nie może ustawić rankingu.</summary>
    public const int CommunityVotes = 3;

    public static RatingSource Of(string name) => All.Single(source => source.Name == name);

    public decimal Native(decimal value) => value * Scale / 10;

    /// <summary>Adres budujemy sami z ID, które ma katalog. Adresu z odpowiedzi usługi nie używamy.</summary>
    public string? Link(string type, string? imdb, string? tmdb) => Name switch
    {
        "imdb" when imdb is not null => $"https://www.imdb.com/title/{imdb}/",
        "trakt" when imdb is not null => $"https://trakt.tv/search/imdb/{imdb}",
        "letterboxd" when imdb is not null && type == "movie" => $"https://letterboxd.com/imdb/{imdb}/",
        "tmdb" when tmdb is not null => $"https://www.themoviedb.org/{(type == "series" ? "tv" : "movie")}/{tmdb}",
        _ => null,
    };
}
