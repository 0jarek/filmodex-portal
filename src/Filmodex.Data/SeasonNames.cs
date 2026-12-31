namespace Filmodex.Data;

/// <summary>Sezony słowami w mailach. Sezon 0 to odcinki specjalne.</summary>
public static class SeasonNames
{
    public static string Text(IEnumerable<int> seasons, bool polish)
    {
        var all = seasons.Distinct().Order().ToList();
        var numbers = all.Where(season => season > 0).ToList();
        var specials = polish ? "odcinki specjalne" : "specials";
        if (numbers.Count == 0) return all.Count > 0 ? specials : "";
        var text = (polish, numbers.Count) switch { (true, 1) => "sezon", (true, _) => "sezony", (_, 1) => "season", _ => "seasons" } + $" {string.Join(", ", numbers)}";
        return numbers.Count == all.Count ? text : $"{text} {(polish ? "i" : "and")} {specials}";
    }
}
