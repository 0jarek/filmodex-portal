using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Filmodex.Api.Search;

/// <summary>Zapis słowa lub kilku słów z pliku słownika. Gwiazdka na końcu słowa zastępuje dowolną końcówkę.</summary>
public sealed record Form(string[] Parts)
{
    public static Form Parse(string text) => new(text.Split(' '));

    public bool Fits(int index, string word) => Parts[index] is [.. var stem, '*'] ? word.StartsWith(stem, StringComparison.Ordinal) : Parts[index] == word;
}

/// <summary>
/// Słowa, które wyszukiwarka zamienia na filtry: po jednym pliku na język. Oba języki działają zawsze, bo ta sama osoba
/// bywa w obu. Gatunki, kraje i serwisy spoza pliku pochodzą z danych portalu.
/// </summary>
public sealed class Words
{
    public static readonly Words Default = Load("slowa.pl.json", "slowa.en.json");

    private readonly Dictionary<string, List<(Form Form, string Value)>> _groups = [];

    /// <summary>Końcówki do odcięcia przy szukaniu odmienionych słów, od najdłuższej.</summary>
    public string[] Endings { get; private init; } = [];

    /// <summary>Słowa bez znaczenia dla wyszukiwania: „z”, „o”, „the”.</summary>
    public HashSet<string> Ignored { get; private init; } = [];

    private static Words Load(params string[] files)
    {
        List<string> endings = [];
        Dictionary<string, List<(Form, string)>> groups = [];
        void Add(string group, string form, string value)
        {
            if (!groups.TryGetValue(group, out var list)) groups[group] = list = [];
            list.Add((Form.Parse(form), value));
        }

        foreach (var file in files)
        {
            using var stream = typeof(Words).Assembly.GetManifestResourceStream(file) ?? throw new InvalidOperationException($"Brak słownika {file}.");
            using var json = JsonDocument.Parse(stream);
            var speech = json.RootElement.GetProperty("speech").GetString()!;
            foreach (var group in json.RootElement.EnumerateObject())
                if (group.Value.ValueKind == JsonValueKind.Object)
                    foreach (var value in group.Value.EnumerateObject())
                        foreach (var form in value.Value.EnumerateArray()) Add(group.Name, form.GetString()!, value.Name);
                else if (group.Name == "endings") endings.AddRange(group.Value.EnumerateArray().Select(form => form.GetString()!));
                // „Z napisami” bez nazwy języka oznacza język, w którym ktoś to napisał.
                else if (group.Value.ValueKind == JsonValueKind.Array) foreach (var form in group.Value.EnumerateArray()) Add(group.Name, form.GetString()!, speech);
        }

        foreach (var list in groups.Values) list.Sort((a, b) => b.Item1.Parts.Length.CompareTo(a.Item1.Parts.Length));
        var words = new Words { Endings = [.. endings.Distinct().OrderByDescending(ending => ending.Length)], Ignored = [.. groups["ignored"].Select(item => item.Item1.Parts).Where(parts => parts is [not [.., '*']]).Select(parts => parts[0])] };
        foreach (var (name, list) in groups) words._groups[name] = list;
        return words;
    }

    public IReadOnlyList<(Form Form, string Value)> this[string group] => _groups.GetValueOrDefault(group) ?? [];

    /// <summary>Małe litery bez znaków diakrytycznych i apostrofów, tak jak robi to catalog.search_text.</summary>
    public static string Simplify(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var character in text.Normalize(NormalizationForm.FormKD))
            if (char.GetUnicodeCategory(character) is not UnicodeCategory.NonSpacingMark && character is not ('\'' or '’' or '‘' or '`'))
                result.Append(char.ToLowerInvariant(character) switch { 'ł' => "l", 'ø' => "o", 'đ' => "d", 'ß' => "ss", 'æ' => "ae", 'œ' => "oe", var other => other.ToString() });
        return result.ToString();
    }

    /// <summary>Słowo bez odmiany, np. „Nolana” → „nolan”. Zostają co najmniej 4 litery, a przy jednoliterowej końcówce 3.</summary>
    public string Stem(string word, int least = 3)
    {
        if (word.Any(char.IsAsciiDigit)) return word;
        foreach (var ending in Endings)
            if (word.Length - ending.Length >= (ending.Length == 1 ? least : 4) && word.EndsWith(ending, StringComparison.Ordinal)) return word[..^ending.Length];
        return word;
    }

    /// <summary>Słowa nazwy bez końcówek, do szukania po początku słowa. Zostają w nich tylko litery i cyfry.</summary>
    public string[] Roots(string text)
    {
        string[] words = [.. string.Concat(Simplify(text).Select(character => char.IsLetterOrDigit(character) ? character : ' ')).Split(' ', StringSplitOptions.RemoveEmptyEntries)];
        return [.. words.Where(word => !Ignored.Contains(word)).DefaultIfEmpty(words.FirstOrDefault() ?? "").Where(word => word != "").Select(word => Stem(word)).Distinct().Take(10)];
    }

    /// <summary>Czy to najwyżej jedna pomyłka: zła, brakująca, dodatkowa albo zamieniona z sąsiednią litera.</summary>
    public static bool IsTypo(string a, string b)
    {
        if (a == b) return true;
        if (Math.Abs(a.Length - b.Length) > 1) return false;
        var start = 0;
        while (start < a.Length && start < b.Length && a[start] == b[start]) start++;
        var (x, y) = (a[start..], b[start..]);
        return x.Length == y.Length
            ? x[1..] == y[1..] || (x.Length > 1 && x[0] == y[1] && x[1] == y[0] && x[2..] == y[2..])
            : x.Length > y.Length ? x[1..] == y : y[1..] == x;
    }
}
