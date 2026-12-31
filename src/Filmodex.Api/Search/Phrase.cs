using System.Globalization;
using System.Text.RegularExpressions;

namespace Filmodex.Api.Search;

/// <summary>Filtry z frazy. Nazwy i wartości są takie same jak w adresie strony, więc strona pokazuje je jak wybrane ręcznie.</summary>
public sealed class Understood
{
    public SortedDictionary<string, List<string>> Filters { get; } = new(StringComparer.Ordinal);

    /// <summary>Słowa, które zostały do szukania w tytułach, osobach i opisach.</summary>
    public string Text { get; set; } = "";

    /// <summary>Słowa pominięte, np. „film o” → „o”. Strona zawsze je pokazuje.</summary>
    public List<string> Ignored { get; } = [];

    /// <summary>Słowa z literówką, które portal poprawił na filtr.</summary>
    public List<string> Corrected { get; } = [];

    /// <summary>Fragment uznany za tytuł, choć brzmi jak filtr.</summary>
    public string? Title { get; set; }

    public void Add(string name, string value)
    {
        if (!Filters.TryGetValue(name, out var values)) Filters[name] = values = [];
        if (!values.Contains(value)) values.Add(value);
    }

    public void Set(string name, string value) => Filters[name] = [value];
}

/// <summary>Wartości filtrów z danych portalu, których nie ma w słownikach.</summary>
/// <param name="Genres">Uproszczona nazwa i klucz gatunku.</param>
/// <param name="Countries">Uproszczona nazwa i kod kraju obecnego w katalogu.</param>
/// <param name="Services">Uproszczona nazwa i pełna nazwa serwisu VOD.</param>
/// <param name="HasWorks">Czy portal wie o czymkolwiek, na podstawie czego powstało. Bez tego „na podstawie” to zwykłe słowa.</param>
public sealed record Known((string Name, string Key)[] Genres, (string Name, string Code)[] Countries, (string Name, string Service)[] Services, bool HasWorks = false)
{
    public static readonly Known Nothing = new([], [], []);
}

/// <summary>
/// Rozpoznaje w zdaniu filtry. Nie zna katalogu: o tytułach dowiaduje się z <see cref="Read"/> przez <c>titles</c>.
/// Reguła jest jedna: słowo zostaje filtrem, wyrazem do szukania albo trafia na listę pominiętych. Nic nie znika.
/// </summary>
public sealed partial class Phrase
{
    public const int MaxLength = 300;

    private enum Mark { Text, Ignored, Filter, Technical }

    /// <param name="Raw">Tak, jak ktoś wpisał.</param>
    private sealed record Token(string Raw, string Word, int Start, bool Quoted)
    {
        public bool IsWord => Word.Length > 0 && char.IsLetterOrDigit(Word[0]);
        public decimal? Number => decimal.TryParse(Word.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ? number : null;
    }

    private readonly string _text;
    private readonly Token[] _tokens;
    private readonly Words _words;
    private readonly Known _known;
    private readonly int _year;
    private readonly HashSet<string> _corrected = [];
    private Mark[] _marks = [];
    private Understood _result = new();
    private bool _negated, _anyGenre;
    private bool[] _title = [];

    public Phrase(string text, Words words, Known known, int year)
    {
        (_text, _words, _known, _year) = (text, words, known, year);
        _tokens = [.. Tokens(text)];
        _title = new bool[_tokens.Length];
    }

    /// <summary>
    /// Czyta frazę dwa razy: najpierw same filtry, a potem, gdy część okazuje się tytułem z katalogu, jeszcze raz bez tej części.
    /// </summary>
    /// <param name="Result">Obowiązujące znaczenie.</param>
    /// <param name="Other">Te same słowa odczytane jako filtry, gdy wygrał tytuł.</param>
    public sealed record Reading(Understood Result, Understood? Other);

    /// <summary>Fragmenty ze słowem z filtra, które mogą być tytułem, a wśród nich te, przy których wystarczy część tytułu albo nazwisko.</summary>
    public (string[] Titles, string[] Parts) Candidates()
    {
        Pass();
        var spans = Spans().ToArray();
        return ([.. spans.Select(span => Raw(span.From, span.To)).Distinct()], [.. spans.Where(span => span.Mixed && span.Alone).Select(span => Raw(span.From, span.To)).Distinct()]);
    }

    /// <summary>Kolejne słowa zawierające filtr, od najdłuższych. Mixed: jest tam też inne słowo. Alone: poza nimi są najwyżej cechy pliku, rodzaj albo słowa pomijane.</summary>
    private IEnumerable<(int From, int To, bool Mixed, bool Alone)> Spans()
    {
        const int longest = 12;
        var words = Enumerable.Range(0, _tokens.Length).Where(index => _tokens[index].IsWord).ToArray();
        for (var size = Math.Min(longest, words.Length); size > 0; size--)
            for (var first = 0; first + size <= words.Length; first++)
            {
                var inside = words[first..(first + size)];
                if (!inside.Any(index => _marks[index] >= Mark.Filter)) continue;
                yield return (inside[0], inside[^1], size > 1 && inside.Any(index => _marks[index] == Mark.Text), words.Except(inside).All(index => _marks[index] is Mark.Technical or Mark.Ignored));
            }
    }

    /// <summary>Słowa podobne do nazwy filtra. Poprawiamy je tylko wtedy, gdy nie ma ich w żadnym tytule ani nazwisku.</summary>
    public string[] Typos()
    {
        Pass();
        return [.. _tokens.Where((token, index) => _marks[index] == Mark.Text && !token.Quoted && Closest(token.Word) is not null).Select(token => token.Word).Distinct()];
    }

    public void Correct(IEnumerable<string> words)
    {
        foreach (var word in words)
            for (var index = 0; index < _tokens.Length; index++)
                if (_tokens[index].Word == word && Closest(word) is { } better)
                {
                    _corrected.Add(_tokens[index].Raw);
                    _tokens[index] = _tokens[index] with { Word = better };
                }
    }

    /// <param name="titles">Fragmenty z <see cref="Candidates"/>, które są dokładnie tytułem.</param>
    /// <param name="parts">Fragmenty, które są częścią tytułu albo nazwiskiem.</param>
    public Reading Read(IReadOnlySet<string> titles, IReadOnlySet<string> parts)
    {
        Array.Clear(_title);
        Pass();
        var plain = Finish();
        if (Best(titles, parts) is not var (from, to)) return new(plain, null);
        for (var index = from; index <= to; index++) _title[index] = true;
        Pass();
        var result = Finish();
        result.Title = Raw(from, to);
        return new(result, plain);
    }

    /// <summary>
    /// Kiedy tytuł wygrywa z filtrem:
    /// 1. Dokładny tytuł z co najmniej jednym słowem, które nie jest filtrem: „Francuski łącznik”.
    /// 2. Dokładny tytuł z samych słów filtrów („1917”, „Horror”), ale tylko gdy obok są najwyżej cechy pliku albo rodzaj: „1917 po polsku”.
    /// 3. Cała fraza bez cech pliku jest częścią tytułu albo nazwiskiem, i nie składa się z samych filtrów: „amerykański psych”.
    /// </summary>
    private (int From, int To)? Best(IReadOnlySet<string> titles, IReadOnlySet<string> parts)
    {
        foreach (var (from, to, mixed, alone) in Spans())
            if (titles.Contains(Raw(from, to)) && (mixed || alone) || parts.Contains(Raw(from, to)) && mixed && alone) return (from, to);
        return null;
    }

    private string Raw(int from, int to) => _text[_tokens[from].Start..(_tokens[to].Start + _tokens[to].Raw.Length)];

    /// <summary>Składa resztę słów i listę pominiętych.</summary>
    private Understood Finish()
    {
        var result = _result;
        // „Nowe” i „najlepsze” zmieniają tylko kolejność, a przy innych słowach zwykle należą do nich: „nowe szaty króla”.
        List<string> runs = [];
        for (var index = 0; index < _tokens.Length; index++)
        {
            if (_marks[index] >= Mark.Filter) continue;
            var from = index;
            while (index + 1 < _tokens.Length && _marks[index + 1] < Mark.Filter) index++;
            var (first, last) = (from, index);
            while (first <= last && _marks[first] == Mark.Ignored) first++;
            while (last >= first && _marks[last] == Mark.Ignored) last--;
            for (var place = from; place <= index; place++)
                if ((place < first || place > last) && _tokens[place].IsWord) result.Ignored.Add(_tokens[place].Raw);
            if (first <= last) runs.Add(Raw(first, last));
        }

        result.Text = string.Join(' ', runs);
        // Same „z”, „o” albo znaki specjalne: szukamy ich dosłownie.
        if (result.Filters.Count == 0) (result.Text, _) = (_text.Trim(), result.Ignored.RemoveAll(_ => true));
        result.Corrected.AddRange(_corrected);
        if (result.Filters.TryGetValue("genre", out var genres) && genres.Count > 1 && !_anyGenre) result.Set("genreMode", "all");
        Contradiction("genre", "noGenre");
        Contradiction("country", "noCountry");
        return result;

        // „Bez horrorów” jest wyraźniejsze niż „horror”.
        void Contradiction(string name, string without)
        {
            if (!result.Filters.TryGetValue(name, out var values) || !result.Filters.TryGetValue(without, out var excluded)) return;
            values.RemoveAll(excluded.Contains);
            if (values.Count == 0) result.Filters.Remove(name);
        }
    }

    private void Pass()
    {
        (_result, _marks, _negated, _anyGenre) = (new(), new Mark[_tokens.Length], false, false);
        for (var index = 0; index < _tokens.Length;) index += Math.Max(1, Step(index));
        // Kolejność rozpoznajemy na końcu, gdy wiadomo, że nie zostały inne słowa.
        var alone = !Enumerable.Range(0, _tokens.Length).Any(index => _marks[index] == Mark.Text && Match("sort", index) is null && !Inside("sort", index));
        for (var index = 0; index < _tokens.Length && alone; index++)
            if (_marks[index] < Mark.Filter && !_title[index] && Match("sort", index) is var (length, value))
            {
                _result.Set("sort", value);
                Take(index, length, Mark.Technical);
            }
    }

    /// <summary>Czy słowo jest dalszą częścią kilkuwyrazowego zapisu, np. „ostatnio dodane”.</summary>
    private bool Inside(string group, int index) => Enumerable.Range(1, 2).Any(back => index >= back && Match(group, index - back) is var (length, _) && length > back);

    private int Take(int index, int length, Mark mark)
    {
        for (var place = index; place < index + length; place++) _marks[place] = mark;
        return length;
    }

    /// <summary>Rozpoznaje coś od podanego miejsca i zwraca liczbę zużytych słów.</summary>
    private int Step(int index)
    {
        if (_title[index] || _tokens[index].Quoted)
        {
            _negated = false;
            return 1;
        }

        if (!_tokens[index].IsWord)
        {
            _marks[index] = Mark.Ignored;
            return 1;
        }

        if (BasedOn(index) is > 0 and var based) return Take(index, based, Mark.Filter);
        if (Numbers(index) is var (numbers, mark)) return Take(index, numbers, mark);
        if (Language(index) is > 0 and var language) return Take(index, language, Mark.Technical);

        // „Bez horrorów i dramatów”: wykluczenie obejmuje całą wyliczankę.
        if (Match("not", index) is var (not, _) && Skip(index + not) is var next && (TitleWord("genre", next) ?? TitleWord("country", next)) is not null)
        {
            _negated = true;
            return Take(index, next - index, Mark.Filter);
        }

        foreach (var name in (string[])["genre", "country"])
            if (TitleWord(name, index) is var (length, value))
            {
                _result.Add(!_negated ? name : name == "genre" ? "noGenre" : "noCountry", value);
                Take(index, length, Mark.Filter);
                if (Joined(index + length) is var joined && (TitleWord("genre", joined) ?? TitleWord("country", joined)) is not null && joined > index + length)
                {
                    _anyGenre |= name == "genre" && !_negated;
                    return length + Take(index + length, joined - index - length, Mark.Filter);
                }

                _negated = false;
                return length;
            }

        if ((Simple("quality", "resolution") ?? Simple("type", "type") ?? Simple("state", "state") ?? Simple("history", "history")) is { } simple) return simple;
        if (Match("flags", index) is var (flag, flagName))
        {
            _result.Set(flagName, "true");
            return Take(index, flag, Mark.Technical);
        }

        if (Service(index) is var (service, names))
        {
            foreach (var name in names) _result.Add("service", name);
            return Take(index, service, Mark.Technical);
        }

        if (Match("ignored", index) is var (ignored, _)) return Take(index, ignored, Mark.Ignored);
        return 1;

        int? Simple(string group, string filter)
        {
            if (Match(group, index) is not var (length, value)) return null;
            _result.Add(filter, value);
            if (filter == "type" && _result.Filters["type"].Count > 1) _result.Set("type", "all");
            if (filter == "state") _result.Set("type", "series");
            return Take(index, length, filter == "state" ? Mark.Filter : Mark.Technical);
        }
    }

    /// <summary>„Adaptacje Dickensa”, „na podstawie książki Opowieść wigilijna po polsku”: nazwa sięga do następnej cechy pliku, serwisu albo stanu.</summary>
    private int BasedOn(int index)
    {
        if (!_known.HasWorks || Match("basedOn", index) is not var (length, _)) return 0;
        var first = index + length;
        while (first < _tokens.Length && (Match("basedOnKind", first) ?? (_tokens[first].IsWord ? null : (1, ""))) is var (kind, _)) first += kind;
        // Pierwsze słowo zawsze należy do nazwy, więc „na podstawie 1984” nie jest rokiem.
        var end = first;
        while (end < _tokens.Length && !_title[end] && (end == first || _tokens[end].Quoted || !IsOther(end))) end++;
        while (end > first && !_tokens[end - 1].Quoted && (!_tokens[end - 1].IsWord || Match("ignored", end - 1) is not null)) end--;
        if (end == first || _result.Filters.ContainsKey("basedOn")) return 0;
        _result.Set("basedOn", Raw(first, end - 1).Trim('"', '„', '”', '“', '«', '»'));
        return end - index;

        bool IsOther(int at) => Match("inLanguage", at) is var (before, _) && Match("language", at + before) is not null || Match("audio", at) is not null || Match("subtitles", at) is not null
            || new[] { "quality", "type", "state", "history", "flags" }.Any(group => Match(group, at) is not null) || Service(at) is not null || Decade(at) is not null
            || new[] { "from", "after", "before", "until" }.Any(name => Match(name, at, "years") is { } word && Year(at + word) is not null);
    }

    /// <summary>Najdłuższy pasujący zapis z grupy słownika.</summary>
    private (int Length, string Value)? Match(string group, int index)
    {
        foreach (var (form, value) in _words[group])
            if (Fits(form, index)) return (form.Parts.Length, value);
        return null;
    }

    private bool Fits(Form form, int index)
    {
        if (index + form.Parts.Length > _tokens.Length) return false;
        for (var part = 0; part < form.Parts.Length; part++)
            if (_tokens[index + part].Quoted || _title[index + part] || !form.Fits(part, _tokens[index + part].Word)) return false;
        return true;
    }

    /// <summary>Gatunek albo kraj: ze słownika albo z danych portalu.</summary>
    private (int Length, string Value)? TitleWord(string group, int index)
    {
        if (index >= _tokens.Length) return null;
        if (Match(group, index) is { } match) return match;
        var known = group == "genre" ? _known.Genres : _known.Countries;
        foreach (var (name, value) in known)
            if (Form.Parse(name) is var form && Fits(form, index)) return (form.Parts.Length, value);
        return null;
    }

    private (int Length, List<string> Names)? Service(int index)
    {
        (int, List<string>)? best = null;
        foreach (var (name, service) in _known.Services)
        {
            var parts = name.Split(' ');
            if (index + parts.Length > _tokens.Length || Enumerable.Range(0, parts.Length).Any(part => _tokens[index + part].Quoted || _title[index + part])) continue;
            // „Na Netfliksie” i „na Netflixie”.
            bool Same(int part) => _tokens[index + part].Word is var word && (word == parts[part] || (parts[part].Length >= 4 && word.Length - parts[part].Length is > 0 and <= 3 && word.StartsWith(parts[part], StringComparison.Ordinal))
                || (parts[part] is [.. { Length: >= 4 } stem, 'x'] && word.StartsWith(stem + "ks", StringComparison.Ordinal)));
            if (!Enumerable.Range(0, parts.Length).All(Same) || best is var (length, _) && length > parts.Length) continue;
            if (best is var (known, list) && known == parts.Length) list.Add(service);
            else best = (parts.Length, [service]);
        }

        if (best is not null || Match("service", index) is not var (alias, target)) return best;
        var names = _known.Services.Where(service => $" {service.Name} ".Contains($" {target} ", StringComparison.Ordinal)).Select(service => service.Service).ToList();
        return names.Count == 0 ? null : (alias, names);
    }

    /// <summary>Pomija przyimki przed nazwą.</summary>
    private int Skip(int index)
    {
        while (index < _tokens.Length && TitleWord("genre", index) is null && TitleWord("country", index) is null && !_tokens[index].Quoted && Match("ignored", index) is var (length, _)) index += length;
        return index;
    }

    /// <summary>Miejsce za spójnikiem, przecinkiem albo myślnikiem łączącym wartości.</summary>
    private int Joined(int index)
    {
        var next = index;
        while (next < _tokens.Length && (_tokens[next].Word is "," or "/" or "-" or "&" or "+" || Match("and", next) is not null)) next++;
        return next == index ? index : Skip(next);
    }

    /// <summary>„Po polsku”, „z polskimi napisami”, „lektor”, „in French”.</summary>
    private int Language(int index)
    {
        if (Match("inLanguage", index) is var (before, _) && Match("language", index + before) is var (length, code))
        {
            var end = index + before + length;
            if (Sound(end) is var (after, kind)) return Several(kind, code, end + after);
            return Several("language", code, end);
        }

        if (Match("language", index) is var (own, spoken) && Sound(index + own) is var (noun, name)) return Several(name, spoken, index + own + noun);
        if (Sound(index) is not var (word, sound)) return 0;
        var place = index + word;
        if (Match("inLanguage", place) is var (preposition, _) && Match("language", place + preposition) is not null) place += preposition;
        if (Match("language", place) is var (size, value)) return Several(sound, value, place + size);
        // Bez nazwy języka: „z lektorem” i „with subtitles”.
        _result.Add(sound, Match(sound, index)!.Value.Value);
        return word;

        (int Length, string Name)? Sound(int at) => at >= _tokens.Length ? null : Match("audio", at) is var (audio, _) ? (audio, "audio") : Match("subtitles", at) is var (text, _) ? (text, "subtitles") : null;

        // „Po polsku i angielsku”. Przymiotnik w innej formie („i francuskie”) to już kraj.
        int Several(string filter, string first, int end)
        {
            _result.Add(filter, first);
            while (end + 1 < _tokens.Length && Match("and", end) is var (and, _) && Match("language", end + and) is var (size, next)
                && (_tokens[end + and].Word.EndsWith('u') || _tokens[index].Word == "in" || filter != "language" && end + and + size == _tokens.Length))
            {
                _result.Add(filter, next);
                end += and + size;
            }

            return end - index;
        }
    }

    /// <summary>Lata, czas trwania i ocena.</summary>
    private (int Length, Mark Mark)? Numbers(int index)
    {
        if (Match("this", index, "years") is { } current) return Years(current, _year, _year);
        if (Match("last", index, "years") is { } previous) return Years(previous, _year - 1, _year - 1);
        if (Decade(index) is { } decade) return decade;

        (int Length, bool Most) limit = Match("atMost", index) is var (most, _) ? (most, true) : Match("atLeast", index) is var (least, _) ? (least, false) : (0, true);
        var at = index + limit.Length;
        if (Minutes(at) is var (time, minutes))
        {
            _result.Set(limit.Most ? "runtime" : "runtimeFrom", minutes.ToString(CultureInfo.InvariantCulture));
            return (limit.Length + time, Mark.Filter);
        }

        if (Rating(index) is { } rating) return rating;

        if (Pair(index) is { } pair) return pair;
        if (Year(index) is { } first)
        {
            if (index + 2 < _tokens.Length && _tokens[index + 1].Word is "-" && Year(index + 2) is { } second) return Years(3, first, second);
            var length = 1 + (Match("year", index + 1, "years") ?? 0);
            // Dwa lata obok siebie to okres: „2019 i 2020”.
            var (from, to) = (Known("from"), Known("to"));
            return Years(length, from is null ? first : Math.Min(from.Value, first), to is null ? first : Math.Max(to.Value, first));
        }

        foreach (var (name, change) in (ReadOnlySpan<(string, int)>)[("from", 0), ("after", 1), ("before", -1), ("until", 0)])
            if (Match(name, index, "years") is { } word && Year(index + word) is { } year)
            {
                var length = word + 1 + (Match("year", index + word + 1, "years") ?? 0);
                if (name is "from" or "after")
                {
                    if (Match("until", index + length, "years") is { } until && Year(index + length + until) is { } end) return Years(length + until + 1, year + change, end);
                    return Years(length, year + change, Known("to"));
                }

                return Years(length, Known("from"), year + change);
            }

        return null;

        int? Known(string name) => _result.Filters.TryGetValue(name, out var values) ? int.Parse(values[0], CultureInfo.InvariantCulture) : null;
    }

    private (int, Mark)? Pair(int index)
    {
        if (Match("between", index, "years") is not { } between || Year(index + between) is not { } low || Match("betweenAnd", index + between + 1, "years") is not { } and) return null;
        var length = between + 2 + and;
        return Year(index + length - 1) is { } high ? Years(length + (Match("year", index + length, "years") ?? 0), low, high) : null;
    }

    private (int, Mark) Years(int length, int? from, int? to)
    {
        if (from > to) (from, to) = (to, from);
        if (from is { } least) _result.Set("from", least.ToString(CultureInfo.InvariantCulture));
        if (to is { } most) _result.Set("to", most.ToString(CultureInfo.InvariantCulture));
        return (length, Mark.Filter);
    }

    private int? Match(string value, int index, string group)
    {
        foreach (var (form, name) in _words[group])
            if (name == value && Fits(form, index)) return form.Parts.Length;
        return null;
    }

    private int? Year(int index) => index < _tokens.Length && !_title[index] && !_tokens[index].Quoted && _tokens[index].Word is { Length: 4 } word && int.TryParse(word, NumberStyles.None, CultureInfo.InvariantCulture, out var year) && year is >= 1880 and <= 2100 ? year : null;

    /// <summary>„Lata 90.”, „z lat dziewięćdziesiątych”, „the 90s”, „1980s”.</summary>
    private (int, Mark)? Decade(int index)
    {
        var word = Match("decade", index, "years") ?? 0;
        if (index + word >= _tokens.Length || _title[index + word] || _tokens[index + word].Quoted) return null;
        var text = _tokens[index + word].Word;
        int? start = null;
        if (Match("decades", index + word) is var (_, spelled) && (word > 0 || text.EndsWith('s'))) start = int.Parse(spelled, CultureInfo.InvariantCulture);
        else if (DecadeNumber().Match(text) is { Success: true } match && (word > 0 && _tokens[index].Word != "the" || match.Groups[2].Length > 0)) start = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
        if (start is not { } number) return null;
        // „Lata 20.” to dziś częściej obecna dekada niż ta sprzed wieku.
        var year = number >= 1000 ? number : number >= 30 ? 1900 + number : 2000 + number;
        return Years(word + 1, year, year + 9);
    }

    /// <summary>„100 minut”, „90min”, „2 godziny”, „1,5 h”.</summary>
    private (int Length, int Minutes)? Minutes(int index)
    {
        if (index >= _tokens.Length || _title[index] || _tokens[index].Quoted) return null;
        if (TimeWithUnit().Match(_tokens[index].Word) is { Success: true } match)
            return (1, match.Groups[2].Value[0] == 'h' ? 60 * int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) + (match.Groups[3].Success ? int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture) : 0) : int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture));
        if (_tokens[index].Number is not ({ } number and > 0 and < 1000)) return null;
        if (Match("minutes", index + 1) is not null) return (2, (int)number);
        return Match("hours", index + 1) is not null && number < 24 ? (2, (int)(number * 60)) : null;
    }

    /// <summary>„Powyżej 7”, „ocena 7,5”, „7+”, „8/10”. Sama liczba oceną nie jest.</summary>
    private (int, Mark)? Rating(int index)
    {
        var length = Match("rating", index) is var (word, _) ? word : 0;
        var named = length > 0;
        if (Match("atMost", index + length) is not null) return null;
        var least = Match("atLeast", index + length) is var (limit, _) ? limit : 0;
        length += least;
        if (index + length >= _tokens.Length || _title[index + length] || _tokens[index + length] is not { Quoted: false, Number: >= 1 and <= 10 and var value }) return null;
        length++;
        string Next(int offset) => index + length + offset < _tokens.Length ? _tokens[index + length + offset].Word : "";
        if (Next(0) == "+") (length, named) = (length + 1, true);
        else if (Next(0) == "/" && Next(1) == "10") (length, named) = (length + 2, true);
        if (Match("rating", index + length) is var (after, _)) (length, named) = (length + after, true);
        // „Od 7” i „min 7” bez słowa o ocenie też, bo nic innego nie ma takiej skali. „Od 7 do 10” zostaje słowami.
        if (!named && least == 0) return null;
        _result.Set("rating", value.ToString("0.#", CultureInfo.InvariantCulture));
        return (length, Mark.Filter);
    }

    /// <summary>Słowo ze słownika, od którego wpisane różni się jedną literą, z zachowaną końcówką.</summary>
    private string? Closest(string word)
    {
        if (word.Length < 5 || word.Any(char.IsAsciiDigit)) return null;
        foreach (var group in (string[])["genre", "country", "language", "type"])
            foreach (var (form, _) in _words[group])
            {
                if (form.Parts is not [var part] || part.Length < 5) continue;
                if (part[^1] != '*')
                {
                    if (Words.IsTypo(word, part)) return part;
                    continue;
                }

                var stem = part[..^1];
                foreach (var length in (int[])[stem.Length, stem.Length + 1, stem.Length - 1])
                    if (length <= word.Length && Words.IsTypo(word[..length], stem)) return stem + word[length..];
            }

        return null;
    }

    private static IEnumerable<Token> Tokens(string text)
    {
        var quotes = Quoted().Matches(text).Where(match => match.Length > 2).ToArray();
        foreach (Match match in TokenPattern().Matches(text))
        {
            var quoted = quotes.Any(quote => match.Index >= quote.Index && match.Index < quote.Index + quote.Length);
            yield return new Token(match.Value, match.Value is "–" or "—" ? "-" : Words.Simplify(match.Value), match.Index, quoted);
        }
    }

    [GeneratedRegex(@"\d+[.,]\d+(?![\p{L}\p{N}])|[\p{L}\p{M}\p{N}'’‘`]+|(?<![\p{L}\p{N}](?=-\p{L}))[-–—,/&+]")]
    private static partial Regex TokenPattern();

    [GeneratedRegex("""„[^”"]*[”"]|"[^"]*"|“[^”]*”""")]
    private static partial Regex Quoted();

    [GeneratedRegex(@"^((?:1[89]|20)?[0-9]0)(s?)$")]
    private static partial Regex DecadeNumber();

    [GeneratedRegex(@"^([0-9]{1,3})(min|h)([0-9]{2})?$")]
    private static partial Regex TimeWithUnit();
}
