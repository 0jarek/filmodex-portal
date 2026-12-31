namespace Filmodex.Data;

/// <summary>Zasady katalogu wspólne dla importu (worker) i ręcznych zmian (API).</summary>
public static class CatalogRules
{
    /// <summary>
    /// Blokada doradcza PostgreSQL: katalog zmienia jedna transakcja naraz. Kto potrzebuje też wiersza
    /// availability.sync_queues, blokuje go wcześniej. Stała kolejność wyklucza zakleszczenie.
    /// </summary>
    public const string Lock = "SELECT pg_advisory_xact_lock(7311592029)";

    public static readonly string[] Providers = ["imdb", "tmdb", "tvdb"];

    /// <summary>
    /// TMDB łączy w serialach dwa gatunki w jeden, a Jellyfin powtarza to po swojemu. W katalogu są zawsze osobno,
    /// żeby serial z TMDB i z serwera trafił pod te same gatunki.
    /// </summary>
    public static IEnumerable<string> Genres(IEnumerable<string> names) => names
        .SelectMany(name => (name.ToLowerInvariant() is "akcja i przygoda" or "sci-fi i fantasy" or "wojna i polityka" ? name.Replace(" i ", " & ", StringComparison.Ordinal) : name).Split(" & "))
        .Select(name => name.Trim()).Where(name => name != "").Distinct();

    /// <summary>Ujednolica zapis ID, żeby to samo ID zapisane inaczej dało to samo. Zły format to null.</summary>
    public static string? NormalizeId(string provider, string? value)
    {
        if (value is null) return null;
        var digits = provider == "imdb" ? (value.StartsWith("tt", StringComparison.OrdinalIgnoreCase) ? value[2..] : "") : value;
        if (digits.Length is 0 or > 12 || !digits.All(char.IsAsciiDigit)) return null;
        digits = digits.TrimStart('0');
        if (digits == "") return null;
        return provider == "imdb" ? "tt" + digits.PadLeft(7, '0') : digits;
    }
}
