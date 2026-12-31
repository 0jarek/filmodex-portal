namespace Filmodex.Data;

/// <summary>
/// Tabele jednej usługi z danymi: ustawienia, kolejka, skany i widok tytułów. Mają te same kolumny, więc TMDB i TVDB obsługuje ten sam kod.
/// Nazwy są stałe i nigdy nie pochodzą od użytkownika, dlatego wolno je wstawiać do zapytań.
/// </summary>
/// <param name="Scans">Null, gdy usługa nie ma skanów.</param>
public sealed record SourceTables(string Service, string Settings, string? Queue, string? Scans, string? Titles)
{
    public static readonly SourceTables Tmdb = new("tmdb", "catalog.vod_settings", "catalog.tmdb_queue", "catalog.tmdb_scans", "catalog.vod");
    public static readonly SourceTables Tvdb = new("tvdb", "catalog.tvdb_settings", "catalog.tvdb_queue", "catalog.tvdb_scans", "catalog.tvdb");

    /// <summary>MDBList pyta o wiele tytułów naraz, więc ma własną kolejkę. Wspólne są przerwy i zatrzymania.</summary>
    public static readonly SourceTables Mdblist = new("mdblist", "catalog.mdblist_settings", null, null, null);

    /// <summary>Wikidata odpowiada o wielu tytułach naraz i nie wymaga klucza. Wspólne są przerwy i zatrzymania.</summary>
    public static readonly SourceTables Wikidata = new("wikidata", "catalog.wikidata_settings", null, null, null);
}
