namespace Filmodex.Data;

/// <summary>Ile pytań do TMDB kosztuje wyszukiwanie premier. Z tych samych reguł korzysta worker i strona ustawień, która podaje liczbę pytań na dobę.</summary>
public static class PremierePlan
{
    private const int PerPage = 20, MostPages = 5;

    /// <summary>Miesiące, które zaczynają się nie później niż za tyle dni, sprawdzamy codziennie, a dalsze raz w tygodniu.</summary>
    public const int DailyWithin = 31;

    /// <summary>Tyle stron listy, żeby kandydatów było o połowę więcej niż miejsc, bo część okaże się wznowieniem albo VOD po kinie.</summary>
    public static int Pages(int limit) => Math.Clamp((int)Math.Ceiling(limit * 1.5 / PerPage), 1, MostPages);

    /// <summary>Najwyżej tyle pytań na dobę kosztuje samo szukanie. Zwykle jest mniej, bo krótka lista kończy się na pierwszej stronie.</summary>
    public static int SearchesPerDay(int places, int networks, int months, int movies, int series)
    {
        // W ciągu 31 dni mieści się początek najwyżej dwóch miesięcy, a wszystkich razem z bieżącym jest o jeden więcej.
        var rounds = Math.Min(2, months + 1) + Math.Max(0, months - 1) / 7.0;
        return (int)Math.Ceiling(rounds * ((movies > 0 ? (1 + 2 * places) * Pages(movies) : 0) + (series > 0 ? 2 * networks * Pages(series) : 0)));
    }

    /// <summary>Odświeżanie znalezionych tytułów, gdy wszystkie miejsca są zajęte: najbliższy miesiąc co dwa dni, dalsze co tydzień.</summary>
    public static int RefreshesPerDay(int months, int movies, int series) => (int)Math.Ceiling((movies + series) * (1 / 2.0 + Math.Max(0, months - 1) / 7.0));
}
