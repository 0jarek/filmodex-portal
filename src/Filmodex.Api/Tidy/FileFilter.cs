using System.Globalization;
using System.Text.Json;

namespace Filmodex.Api.Tidy;

/// <summary>Plik razem z tym, co wiadomo o jego tytule i pozostałych plikach tego samego filmu lub odcinka.</summary>
public sealed record FileFacts(TidyFile File, TitleFacts Title, int LowBelow, Doubt[] Doubts)
{
    /// <summary>Ile plików tego samego filmu albo odcinka jest na serwerze, razem z tym.</summary>
    public int Copies { get; init; } = 1;

    /// <summary>Żaden inny plik tego samego filmu albo odcinka nie ma lepszego obrazu.</summary>
    public bool IsBest { get; init; } = true;

    /// <summary>Języki ze wszystkich plików tego filmu albo odcinka razem.</summary>
    public Languages AnyAudio { get; init; } = AudioOf(File);
    public Languages AnySubtitles { get; init; } = SubtitlesOf(File);
    public bool Requested { get; init; }

    /// <summary>nobody albo someone, dla całego tytułu na tym serwerze. Null: serwer nie ma połączonego konta z historią, więc nic o tym nie wiemy.</summary>
    public string? Watched { get; init; }

    public static Languages AudioOf(TidyFile file) => new(file.Audio, file.AudioUnnamed || !file.HasAudioData && !file.IsRead);
    public static Languages SubtitlesOf(TidyFile file) => new(file.Subtitles, file.SubtitlesUnnamed || !file.HasData && !file.IsRead);
}

/// <param name="Unsure">Nie wszystko wiadomo: jest ścieżka bez języka albo w ogóle nie ma danych.</param>
public readonly record struct Languages(string[] Known, bool Unsure);

/// <summary>Jeden warunek: pole, porównanie i wartości.</summary>
public sealed record FileCondition(string Field, string Op, string[] Values);

/// <summary>Kilka warunków połączonych przez „wszystkie” albo „dowolny”.</summary>
/// <param name="Groups">Zagnieżdżone grupy. Jest tylko jeden taki poziom.</param>
public sealed record FileGroup(bool All, FileCondition[] Conditions, FileGroup[] Groups);

/// <summary>
/// Filtr plików. Pola i porównania są z zamkniętej listy, a wynik liczy ten kod, więc z tekstu użytkownika nigdy nie powstaje SQL.
/// Każdy warunek może być spełniony, niespełniony albo nieznany. Brak danych nigdy nie znaczy „nie ma”.
/// </summary>
public sealed class FileFilter
{
    public const int MaxConditions = 20, MaxValues = 20, MaxLength = 4000;

    public enum Kind { Languages, Choice, Quality, Number, Flag, Date }

    /// <param name="Allowed">Dozwolone wartości. Null: dowolne.</param>
    private sealed record Field(Kind Kind, Func<FileFacts, object?> Read, string[]? Allowed = null);

    private static readonly string[] Qualities = ["SD", "720p", "1080p", "1440p", "4K"];
    private static readonly Dictionary<Kind, string[]> Ops = new()
    {
        [Kind.Languages] = ["has", "lacks", "only", "unknown"], [Kind.Choice] = ["is", "not", "unknown"], [Kind.Quality] = ["is", "not", "below", "atLeast", "belowLimit", "unknown"],
        [Kind.Number] = ["below", "atLeast", "between", "unknown"], [Kind.Flag] = ["yes", "no", "unknown"], [Kind.Date] = ["before", "since", "lastDays", "unknown"],
    };

    // Wybór to lista tekstów, bo tytuł ma kilka gatunków, a plik kilka kodeków dźwięku. Null znaczy „nie wiadomo”.
    private static readonly Dictionary<string, Field> Fields = new()
    {
        ["audio"] = new(Kind.Languages, facts => FileFacts.AudioOf(facts.File)),
        ["subtitles"] = new(Kind.Languages, facts => FileFacts.SubtitlesOf(facts.File)),
        ["anyAudio"] = new(Kind.Languages, facts => facts.AnyAudio),
        ["anySubtitles"] = new(Kind.Languages, facts => facts.AnySubtitles),
        ["audioUnnamed"] = new(Kind.Flag, facts => facts.File.HasAudioData || facts.File.IsRead ? facts.File.AudioUnnamed : null),
        ["subtitlesUnnamed"] = new(Kind.Flag, facts => facts.File.HasData || facts.File.IsRead ? facts.File.SubtitlesUnnamed : null),
        ["noAudio"] = new(Kind.Flag, facts => facts.File.AudioCount > 0 ? false : facts.File.IsRead ? true : null),
        ["audioCount"] = new(Kind.Number, facts => facts.File.AudioCount > 0 || facts.File.IsRead ? (double)facts.File.AudioCount : null),
        ["subtitleCount"] = new(Kind.Number, facts => facts.File.SubtitleCount > 0 || facts.File.HasData || facts.File.IsRead ? (double)facts.File.SubtitleCount : null),
        ["channels"] = new(Kind.Number, facts => facts.File.Channels > 0 ? (double)facts.File.Channels : null),
        ["audioCodec"] = new(Kind.Choice, facts => Many(facts.File.AudioCodecs)),
        ["subtitleCodec"] = new(Kind.Choice, facts => Many(facts.File.SubtitleCodecs)),
        ["quality"] = new(Kind.Quality, facts => facts.File.Quality, Qualities),
        ["width"] = new(Kind.Number, facts => (double?)facts.File.Width),
        ["height"] = new(Kind.Number, facts => (double?)facts.File.Height),
        ["hdr"] = new(Kind.Flag, facts => facts.File.Range is null ? null : facts.File.IsHdr),
        ["range"] = new(Kind.Choice, facts => One(facts.File.Range)),
        ["videoCodec"] = new(Kind.Choice, facts => One(facts.File.Codec?.ToLowerInvariant())),
        ["frameRate"] = new(Kind.Number, facts => facts.File.FrameRate),
        ["bitDepth"] = new(Kind.Number, facts => (double?)facts.File.BitDepth),
        ["noVideo"] = new(Kind.Flag, facts => facts.File.HasVideo is { } has ? !has : facts.File.Quality is null ? null : false),
        ["size"] = new(Kind.Number, facts => facts.File.Size / 1e9),
        ["duration"] = new(Kind.Number, facts => facts.File.Duration / 60.0),
        ["bitrate"] = new(Kind.Number, facts => facts.File.Rate / 1e6),
        ["perMinute"] = new(Kind.Number, facts => facts.File.PerMinute),
        ["container"] = new(Kind.Choice, facts => One(facts.File.Container)),
        ["doubt"] = new(Kind.Choice, facts => One(facts.Doubts.Length == 0 ? "none" : facts.Doubts[0].Sure ? "sure" : "check"), ["sure", "check", "none"]),
        ["reason"] = new(Kind.Choice, facts => facts.Doubts.Select(doubt => doubt.Reason).ToArray(), Doubts.Reasons),
        ["best"] = new(Kind.Flag, facts => facts.IsBest),
        ["copies"] = new(Kind.Number, facts => (double)facts.Copies),
        ["type"] = new(Kind.Choice, facts => One(facts.File.IsEpisode ? "series" : "movie"), ["movie", "series"]),
        ["year"] = new(Kind.Number, facts => (double?)facts.Title.Year),
        ["genre"] = new(Kind.Choice, facts => Many(facts.Title.Genres)),
        ["country"] = new(Kind.Choice, facts => Many(facts.Title.Countries)),
        ["language"] = new(Kind.Choice, facts => One(facts.File.Language)),
        ["server"] = new(Kind.Choice, facts => One(facts.File.Server.ToString())),
        ["library"] = new(Kind.Choice, facts => One($"{facts.File.Server}.{facts.File.Library}")),
        ["added"] = new(Kind.Date, facts => facts.File.AddedAt),
        ["missingId"] = new(Kind.Choice, facts => facts.Title.MissingIds, ["imdb", "tmdb", "tvdb"]),
        ["requested"] = new(Kind.Flag, facts => facts.Requested),
        ["watched"] = new(Kind.Choice, facts => One(facts.Watched), ["nobody", "someone"]),
    };

    private static string[]? One(string? value) => value is null ? null : [value];
    private static string[]? Many(string[] values) => values.Length == 0 ? null : values;

    private readonly FileGroup _root;
    private readonly DateTime _now = DateTime.UtcNow;

    private FileFilter(FileGroup root) => _root = root;

    /// <summary>Serwery wymienione w filtrze, także przez bibliotekę.</summary>
    public IEnumerable<Guid> Servers => Conditions.Where(condition => condition.Field is "server" or "library").SelectMany(condition => condition.Values).Select(value => Guid.Parse(value.Split('.')[0]));
    public IEnumerable<FileCondition> Conditions => _root.Conditions.Concat(_root.Groups.SelectMany(group => group.Conditions));
    public bool Matches(FileFacts facts) => Judge(_root, facts) == true;

    /// <summary>Wartości wszystkich pól z wyborem, do podpowiedzi. Pole bez danych daje pustą listę.</summary>
    public static Dictionary<string, Dictionary<string, int>> Count(IReadOnlyCollection<FileFacts> files)
    {
        Dictionary<string, Dictionary<string, int>> counts = [];
        foreach (var (name, field) in Fields.Where(field => field.Value.Kind is Kind.Languages or Kind.Choice or Kind.Quality))
        {
            var values = counts[name] = [];
            foreach (var facts in files)
                foreach (var value in field.Read(facts) switch { Languages languages => languages.Known, string[] many => many, string one => [one], _ => [] })
                    values[value] = values.GetValueOrDefault(value) + 1;
        }

        return counts;
    }

    /// <summary>Null, gdy filtr ma coś, czego portal nie zna.</summary>
    public static FileFilter? Parse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return new FileFilter(new FileGroup(true, [], []));
        if (text.Length > MaxLength) return null;
        try
        {
            using var json = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 8 });
            return Parse(json.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static FileFilter? Parse(JsonElement json) =>
        Group(json, true) is { } root && root.Conditions.Length + root.Groups.Sum(group => group.Conditions.Length) <= MaxConditions ? new FileFilter(root) : null;

    private static FileGroup? Group(JsonElement json, bool outer)
    {
        if (json.ValueKind != JsonValueKind.Object || !json.TryGetProperty("match", out var match) || match.ValueKind != JsonValueKind.String || match.GetString() is not ("all" or "any")
            || !json.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > MaxConditions) return null;
        List<FileCondition> conditions = [];
        List<FileGroup> groups = [];
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("match", out _))
            {
                if (!outer || Group(item, false) is not { } group) return null;
                groups.Add(group);
            }
            else if (Condition(item) is { } condition) conditions.Add(condition);
            else return null;
        }

        return new FileGroup(match.GetString() == "all", [.. conditions], [.. groups]);
    }

    private static FileCondition? Condition(JsonElement json)
    {
        static string? Text(JsonElement parent, string name) => parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        if (Text(json, "field") is not { } name || !Fields.TryGetValue(name, out var field) || Text(json, "op") is not { } op || !Ops[field.Kind].Contains(op)) return null;
        string[] values = [];
        if (json.TryGetProperty("values", out var list))
        {
            if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > MaxValues || list.EnumerateArray().Any(value => value.ValueKind != JsonValueKind.String || value.GetString()!.Length is 0 or > 100)) return null;
            values = [.. list.EnumerateArray().Select(value => value.GetString()!)];
        }

        var valid = op switch
        {
            "unknown" or "yes" or "no" or "belowLimit" => values.Length == 0,
            "between" => values.Length == 2 && values.All(value => Number(value) is not null) && Number(values[0]) <= Number(values[1]),
            "before" or "since" => values.Length == 1 && Day(values[0]) is not null,
            "lastDays" => values.Length == 1 && int.TryParse(values[0], NumberStyles.None, CultureInfo.InvariantCulture, out var days) && days is > 0 and <= 36500,
            "below" or "atLeast" when field.Kind == Kind.Number => values.Length == 1 && Number(values[0]) is not null,
            "below" or "atLeast" => values.Length == 1 && Qualities.Contains(values[0]),
            _ => values.Length > 0 && values.All(value => (field.Allowed?.Contains(value) ?? true)
                && (name != "server" || Guid.TryParseExact(value, "D", out _)) && (name != "library" || value.Split('.') is [var server, var library] && Guid.TryParseExact(server, "D", out _) && Guid.TryParseExact(library, "D", out _))),
        };
        return valid ? new FileCondition(name, op, values) : null;
    }

    private static double? Number(string text) => double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) && number <= 1e6 ? number : null;
    private static DateTime? Day(string text) => DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var day) ? day : null;

    /// <summary>„Wszystkie”: jedno „nie” wystarcza na odmowę. „Dowolny”: jedno „tak” wystarcza na zgodę. W pozostałych przypadkach nieznane zostaje nieznane.</summary>
    private bool? Judge(FileGroup group, FileFacts facts)
    {
        var unknown = false;
        // Zwykłe pętle, bo ten kod wykonuje się setki tysięcy razy przy każdym wejściu na ekran.
        foreach (var condition in group.Conditions)
        {
            var part = Judge(condition, facts);
            if (part is null) unknown = true;
            else if (part != group.All) return part;
        }

        foreach (var inner in group.Groups)
        {
            var part = inner.Conditions.Length == 0 ? group.All : Judge(inner, facts);
            if (part is null) unknown = true;
            else if (part != group.All) return part;
        }

        // Pusty filtr pokazuje wszystko.
        return unknown ? null : group.All || group.Conditions.Length + group.Groups.Length == 0;
    }

    private bool? Judge(FileCondition condition, FileFacts facts)
    {
        var field = Fields[condition.Field];
        var values = condition.Values;
        var read = field.Read(facts);
        if (read is Languages languages)
        {
            if (condition.Op == "unknown") return languages.Unsure;
            if (condition.Op == "only") return Array.Exists(languages.Known, language => !values.Contains(language)) ? false : languages.Unsure ? null : languages.Known.Length > 0;
            var has = Shares(languages.Known, values) ? true : languages.Unsure ? null : (bool?)false;
            return condition.Op == "has" ? has : !has;
        }

        if (condition.Op == "unknown") return read is null;
        return (read, condition.Op) switch
        {
            (null, _) => null,
            (bool flag, "yes") => flag,
            (bool flag, _) => !flag,
            (string[] many, "is") => Shares(many, values),
            (string[] many, _) => !Shares(many, values),
            (string quality, "is") => values.Contains(quality),
            (string quality, "not") => !values.Contains(quality),
            (string quality, "below") => Array.IndexOf(Qualities, quality) < Array.IndexOf(Qualities, values[0]),
            (string quality, "atLeast") => Array.IndexOf(Qualities, quality) >= Array.IndexOf(Qualities, values[0]),
            (string quality, _) => Order(quality) < facts.LowBelow,
            (double number, "below") => number < Number(values[0]),
            (double number, "atLeast") => number >= Number(values[0]),
            (double number, _) => number >= Number(values[0]) && number <= Number(values[1]),
            (DateTime date, "before") => date < Day(values[0]),
            (DateTime date, "since") => date >= Day(values[0]),
            (DateTime date, _) => date >= _now.AddDays(-int.Parse(values[0], CultureInfo.InvariantCulture)),
            _ => throw new InvalidOperationException($"Pole {condition.Field} nie zna porównania {condition.Op}."),
        };
    }

    private static bool Shares(string[] one, string[] two)
    {
        foreach (var value in one)
            if (Array.IndexOf(two, value) >= 0) return true;
        return false;
    }

    private static int Order(string quality) => quality switch { "4K" => 2160, "1440p" => 1440, "1080p" => 1080, "720p" => 720, _ => 0 };
}

/// <summary>Gotowy filtr. Nazwę w dwóch językach ma strona.</summary>
/// <param name="Area">Wspólna grupa pominięć: quality, polish, doubt albo other.</param>
public sealed record FilePreset(string Key, string Area, string Filter, string Sort = "title", bool Desc = false)
{
    public static readonly string[] Areas = ["quality", "polish", "doubt", "other"];

    private static string All(params string[] conditions) => $$"""{"match":"all","items":[{{string.Join(',', conditions)}}]}""";
    private static string Is(string field, string op, params string[] values) => JsonSerializer.Serialize(new { field, op, values });

    // Brak polskiego i jakość dotyczą filmu albo odcinka, a nie pliku. Inaczej gorsza kopia obok dobrej udawałaby brak.
    public static readonly FilePreset[] Known =
    [
        new("doubt", "doubt", All(Is("doubt", "is", "sure", "check")), "doubt", true),
        new("broken", "doubt", All(Is("doubt", "is", "sure"))),
        new("noPolish", "polish", All(Is("anyAudio", "lacks", "pol"), Is("anySubtitles", "lacks", "pol"))),
        new("noPolishAudio", "polish", All(Is("anyAudio", "lacks", "pol"))),
        new("noPolishSubtitles", "polish", All(Is("anySubtitles", "lacks", "pol"))),
        new("low", "quality", All(Is("quality", "belowLimit"), Is("best", "yes"))),
        new("large", "other", All(Is("size", "atLeast", "20")), "size", true),
        new("oldCodec", "other", All(Is("videoCodec", "is", "mpeg2video", "mpeg4", "msmpeg4v3", "msmpeg4v2", "vc1", "wmv3", "wmv2", "h263", "mpeg1video"))),
        new("unnamed", "other", $$"""{"match":"any","items":[{{Is("audioUnnamed", "yes")}},{{Is("subtitlesUnnamed", "yes")}}]}"""),
        new("noData", "other", $$"""{"match":"any","items":[{{Is("quality", "unknown")}},{{Is("duration", "unknown")}}]}"""),
        new("unwatched", "other", All(Is("watched", "is", "nobody")), "size", true),
        new("recent", "other", All(Is("added", "lastDays", "30")), "added", true),
    ];
}
