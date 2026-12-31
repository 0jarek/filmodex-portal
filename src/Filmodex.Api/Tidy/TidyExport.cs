using System.Globalization;
using System.Text;

namespace Filmodex.Api.Tidy;

/// <summary>Lista do arkusza kalkulacyjnego, w języku strony.</summary>
public static class TidyExport
{
    public static byte[] Write(TidyFilter filter, TidyService.Result result)
    {
        var pl = filter.Lang == "pl";
        string T(string polish, string english) => pl ? polish : english;
        var servers = result.Servers.ToDictionary(server => server.InstanceId);
        string Season(int? season) => season switch { null => T("bez numeru", "no number"), 0 => T("odcinki specjalne", "specials"), _ => $"{season}" };
        string Reason(string name) => name switch
        {
            "resolution" => T("wyższa rozdzielczość", "higher resolution"), "hdr" => "HDR", "polish" => T("polski dźwięk lub napisy", "Polish audio or subtitles"), "channels" => T("więcej kanałów dźwięku", "more audio channels"),
            "subtitles" => T("więcej napisów", "more subtitles"), _ => T("więcej linii obrazu", "more picture lines"),
        };
        string Difference(string name) => name switch
        {
            "episodes" => T("inny zakres odcinków", "different episodes"), "edition" => T("inna wersja", "different edition"), "runtime" => T("inna długość", "different length"), "resolution" => T("4K obok niższej jakości", "4K next to lower quality"),
            "audio" => T("inne języki dźwięku", "different audio languages"), "subtitles" => T("inne napisy", "different subtitles"), "library" => T("inna biblioteka, może ten sam plik", "different library, possibly the same file"), _ => T("brak danych technicznych", "no technical data"),
        };
        List<string[]> lines = [];
        void Add(TidyRow row, params string[] rest) => lines.Add([servers[row.Server].Name, row.Title ?? "", $"{row.Year}", row.IsSeries ? T("serial", "series") : T("film", "movie"), .. rest]);
        string[] header;
        switch (filter.Area)
        {
            case "gaps":
                header = [T("Sezon", "Season"), T("Stan", "State"), T("Brakuje", "Missing"), T("Odcinki", "Episodes"), T("Źródło", "Source")];
                foreach (var row in result.Rows)
                {
                    var gaps = row.Gaps!;
                    var basis = gaps.Basis?.ToUpperInvariant() ?? "";
                    foreach (var season in gaps.Seasons)
                        Add(row, Season(season.Season), season.Kind switch { "whole" => T("brak całego sezonu", "whole season missing"), "latest" => T("najnowszy sezon niedokończony", "latest season unfinished"), "specials" => T("odcinki specjalne", "specials"), _ => T("luka w sezonie", "gap in season") },
                            $"{season.Count}", Gaps.Text(season.Missing), basis);
                    if (gaps.Seasons.Length == 0)
                        Add(row, "", gaps.State switch { "complete" => T("komplet", "complete"), "different" => T("numeracja się nie zgadza", "numbering does not match"), _ => T("nie wiadomo", "unknown") }, "", "", basis);
                }

                break;
            default:
                header = [T("Sezon", "Season"), T("Odcinek", "Episode"), T("Plik", "File"), T("Uwagi", "Notes"), T("Jakość", "Quality"), "HDR", T("Kodek", "Codec"), T("Dźwięk", "Audio"), T("Napisy", "Subtitles"), T("Minuty", "Minutes"), T("Rozmiar (MB)", "Size (MB)"), T("Biblioteka", "Library")];
                foreach (var row in result.Rows)
                    foreach (var group in row.Groups!)
                        foreach (var (file, role, differences) in group.Files)
                            Add(row, row.IsSeries ? Season(file.Season) : "", file.Number is null ? file.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "" : Gaps.Text([[file.Number.Value, file.Last]]),
                                role switch { "best" => group.Reasons.Length == 0 ? T("równie dobry", "equally good") : T("najlepszy", "best"), "extra" => T("nadmiarowy", "spare"), _ => T("inna wersja", "different version") },
                                string.Join(", ", role == "best" ? group.Reasons.Select(Reason) : differences.Select(Difference)), file.Quality ?? "", file.Range ?? "", file.Codec ?? "", string.Join(" ", file.Audio), string.Join(" ", file.Subtitles),
                                $"{file.Runtime}", Number(pl, file.Size / 1e6, "0.#"), servers[row.Server].Libraries.FirstOrDefault(library => library.LibraryId == file.Library)?.Name ?? "");
                break;
        }

        return Csv(pl, lines.Prepend([T("Serwer", "Server"), T("Tytuł", "Title"), T("Rok", "Year"), T("Rodzaj", "Type"), .. header]));
    }

    /// <summary>Polski arkusz czeka na przecinek dziesiętny.</summary>
    public static string Number(bool pl, double? value, string format) => value?.ToString(format, CultureInfo.InvariantCulture).Replace('.', pl ? ',' : '.') ?? "";

    public static byte[] Csv(bool pl, IEnumerable<string[]> lines)
    {
        var text = new StringBuilder();
        // Polski arkusz rozdziela kolumny średnikiem, a angielski przecinkiem.
        var separator = pl ? ';' : ',';
        foreach (var line in lines) text.Append(string.Join(separator, line.Select(Cell))).Append("\r\n");
        // Bez znacznika BOM Excel psuje polskie litery.
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text.ToString())];
    }

    /// <summary>Komórka, której arkusz nie uzna za formułę. Tytuł filmu albo nazwa serwera mogą zaczynać się od „=”.</summary>
    public static string Cell(string value)
    {
        var start = value.TrimStart();
        var risky = value.Length > 0 && char.IsControl(value[0]) || start.Length > 0 && start[0] is '=' or '+' or '-' or '@' or '＝' or '＋' or '－' or '＠' or '−';
        return $"\"{(risky ? "'" : "")}{value.Replace("\"", "\"\"")}\"";
    }
}
