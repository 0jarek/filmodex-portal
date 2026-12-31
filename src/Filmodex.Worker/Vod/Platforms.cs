using System.Text.RegularExpressions;

namespace Filmodex.Worker.Vod;

/// <summary>
/// Platformy, które umiemy rozpoznać w uwadze przy dacie i na liście wytwórni. TMDB nie ma dla nich osobnego pola, a w uwagach bywa wszystko,
/// na przykład nazwa festiwalu, więc nieznany tekst pomijamy.
/// </summary>
public static partial class Platforms
{
    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Netflix"] = "Netflix", ["Prime Video"] = "Prime Video", ["Amazon Prime Video"] = "Prime Video", ["Amazon Prime"] = "Prime Video", ["Amazon"] = "Prime Video", ["Amazon Video"] = "Prime Video",
        ["Disney+"] = "Disney+", ["Disney Plus"] = "Disney+", ["HBO Max"] = "HBO Max", ["Max"] = "HBO Max", ["HBO"] = "HBO Max", ["Apple TV+"] = "Apple TV", ["Apple TV"] = "Apple TV", ["Apple TV Plus"] = "Apple TV",
        ["Paramount+"] = "Paramount+", ["Paramount Plus"] = "Paramount+", ["Hulu"] = "Hulu", ["Peacock"] = "Peacock", ["SkyShowtime"] = "SkyShowtime", ["Canal+"] = "Canal+", ["MUBI"] = "MUBI", ["Shudder"] = "Shudder",
    };

    public static string? Known(string text) => Names.GetValueOrDefault(SuffixPattern().Replace(text.Trim(), ""));

    // „Netflix (worldwide)” i „Netflix release” to dalej Netflix.
    [GeneratedRegex(@"\s*(\(.*\)|release|premiere|original|worldwide)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex SuffixPattern();
}
