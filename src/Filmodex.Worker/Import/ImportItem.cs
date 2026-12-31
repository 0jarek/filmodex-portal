using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Filmodex.Data;

namespace Filmodex.Worker.Import;

/// <summary>Sprawdzona i oczyszczona pozycja importu.</summary>
public sealed partial record ImportItem
{
    private const int MaxText = 500;
    private const int MaxTracks = 100;

    private static readonly HashSet<string> VideoRanges =
    [
        "SDR", "HDR10", "HDR10Plus", "HLG", "DOVI", "DOVIWithHDR10", "DOVIWithHLG", "DOVIWithSDR", "DOVIWithEL",
        "DOVIWithHDR10Plus", "DOVIWithELHDR10Plus", "DOVIInvalid",
    ];

    /// <summary>Pola z zakresu importu i ich nazwy w extended.</summary>
    private static readonly Dictionary<string, string> ExtendedNames = new()
    {
        ["descriptions"] = "overview", ["genres"] = "genres", ["countries"] = "countries", ["people"] = "people",
        ["runtime"] = "runtimeMinutes", ["ageRating"] = "ageRating", ["ratings"] = "communityRating",
    };

    public required string CopyId { get; init; }
    public required Guid LibraryId { get; init; }

    /// <summary>movie, series albo episode.</summary>
    public required string Type { get; init; }

    /// <summary>Pusty tylko dla odcinka.</summary>
    public string? Title { get; init; }
    public string? OriginalTitle { get; init; }
    public string? Language { get; init; }
    public int? Year { get; init; }
    public int? EndYear { get; init; }
    public string? SeriesStatus { get; init; }
    public string? DisplayOrder { get; init; }

    /// <summary>Tylko odcinek: copyId serialu z tej samej biblioteki.</summary>
    public string? SeriesCopyId { get; init; }
    public int? SeasonNumber { get; init; }
    public int? EpisodeNumber { get; init; }

    /// <summary>Ostatni odcinek w pliku, gdy jest ich kilka.</summary>
    public int? EpisodeNumberEnd { get; init; }
    public DateOnly? AirDate { get; init; }

    /// <summary>Data dodania według Jellyfina. Null także wtedy, gdy jest z przyszłości albo sprzed ery plików.</summary>
    public DateTime? AddedAt { get; init; }

    /// <summary>Poprawne ID w ujednoliconym zapisie. Klucz: imdb, tmdb lub tvdb.</summary>
    public required IReadOnlyDictionary<string, string> Ids { get; init; }

    /// <summary>Suma całej treści, policzona przez plugin. Null także wtedy, gdy portal pomija jakieś przysłane pole.</summary>
    public string? Check { get; init; }

    public string? CoverSha256 { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public string? VideoRange { get; init; }
    public string? VideoCodec { get; init; }
    public string? Edition { get; init; }
    public required string Audio { get; init; }
    public required string Subtitles { get; init; }

    // Dane o samym pliku. Null: nie wiadomo.
    /// <summary>Plugin przysłał dane o pliku, choćby puste. Starszy niż 0.7.0 tego nie robi.</summary>
    public bool FileSent { get; init; }
    public long? SizeBytes { get; init; }
    public int? DurationSeconds { get; init; }
    public long? Bitrate { get; init; }
    public string? Container { get; init; }
    public long? VideoBitrate { get; init; }
    public double? FrameRate { get; init; }
    public int? BitDepth { get; init; }
    public bool? HasVideo { get; init; }

    // Pola rozszerzone. Null oznacza brak danych albo pole wyłączone w ustawieniach. Listy są zapisane jako JSON.
    public string? Overview { get; init; }
    public JsonArray? Genres { get; init; }
    public JsonArray? Countries { get; init; }
    public JsonArray? People { get; init; }
    public int? RuntimeMinutes { get; init; }
    public string? AgeRating { get; init; }
    public decimal? CommunityRating { get; init; }

    /// <summary>Samo copyId, bo pozycja z innym błędem i tak liczy się jako obecna w przebiegu.</summary>
    public static string? ReadCopyId(JsonElement json) =>
        json.ValueKind == JsonValueKind.Object && Text(json, "copyId", 64) is { } id && Sha256Pattern().IsMatch(id) ? id : null;

    /// <summary>Sam identyfikator z listy usuniętych kopii.</summary>
    public static string? ValidCopyId(JsonElement json) =>
        json.ValueKind == JsonValueKind.String && Clean(json, 64) is { } id && Sha256Pattern().IsMatch(id) ? id : null;

    /// <summary>Zwraca pozycję albo kod przyczyny pominięcia.</summary>
    public static (ImportItem? Item, string? Error) Parse(
        JsonElement json, IReadOnlySet<Guid> libraries, IReadOnlySet<string> fields)
    {
        if (ReadCopyId(json) is not { } copyId) return (null, "invalid_copy_id");
        var type = Text(json, "type", 20);
        if (type is not ("movie" or "series" or "episode")) return (null, "unsupported_type");
        if (!Guid.TryParse(Text(json, "libraryId", 36), out var libraryId) || !libraries.Contains(libraryId))
            return (null, "unknown_library");
        var (isSeries, isEpisode) = (type == "series", type == "episode");
        var title = Text(json, "title", MaxText);
        if (title is null && !isEpisode) return (null, "missing_title");
        var series = isEpisode ? Text(json, "seriesCopyId", 64) : null;
        if (isEpisode && (series is null || !Sha256Pattern().IsMatch(series))) return (null, "invalid_series");

        var technical = isSeries ? default : Child(json, "technical");
        var file = Child(technical, "file");
        var first = isEpisode ? Number(json, "episodeNumber", 0, 99_999) : null;
        var ids = Child(json, "providerIds");
        Dictionary<string, string> validIds = [];
        foreach (var provider in CatalogRules.Providers)
        {
            if (CatalogRules.NormalizeId(provider, Text(ids, provider, 30)) is { } value) validIds[provider] = value;
        }

        var extended = Child(json, "extended");
        // Odcinek ma najwyżej czas trwania, a serial wszystko oprócz niego.
        JsonElement Enabled(string field) => fields.Contains(field) && (type == "movie" || isEpisode == (field == "runtime")) ? extended : default;
        // Pole wyłączone w ustawieniach nie zostanie zapisane, a po ponownym włączeniu porównanie ma je znaleźć.
        var holdsAll = ExtendedNames.All(field => fields.Contains(field.Key) || Property(extended, field.Value) is not { } value || value.ValueKind is JsonValueKind.Null);
        var cover = Text(json, "coverSha256", 64);
        return (new ImportItem
        {
            CopyId = copyId,
            LibraryId = libraryId,
            Type = type,
            Title = title,
            OriginalTitle = Text(json, "originalTitle", MaxText),
            Language = Language2(Text(json, "metadataLanguage", 20)),
            Year = Number(json, "year", 1870, 2200),
            EndYear = isSeries ? Number(json, "endYear", 1870, 2200) : null,
            SeriesStatus = isSeries && Text(json, "status", 20) is ("continuing" or "ended" or "unreleased") and var status ? status : null,
            DisplayOrder = isSeries && Text(json, "displayOrder", 20) is ("dvd" or "absolute") and var order ? order : null,
            SeriesCopyId = series,
            SeasonNumber = isEpisode ? Number(json, "seasonNumber", 0, 9_999) : null,
            EpisodeNumber = first,
            EpisodeNumberEnd = first is { } start ? Number(json, "episodeNumberEnd", start + 1, 99_999) : null,
            AirDate = isEpisode && DateOnly.TryParseExact(Text(json, "airDate", 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null,
            AddedAt = isSeries ? null : Moment(Text(json, "addedAt", 40)),
            Ids = validIds,
            Check = holdsAll && Text(json, "check", 32) is { } check && CheckPattern().IsMatch(check) ? check : null,
            CoverSha256 = cover is not null && Sha256Pattern().IsMatch(cover) ? cover : null,
            Width = Number(technical, "width", 1, 100_000),
            Height = Number(technical, "height", 1, 100_000),
            VideoRange = Text(technical, "videoRange", 30) is { } range && VideoRanges.Contains(range) ? range : null,
            VideoCodec = Text(technical, "videoCodec", 30),
            Edition = Text(technical, "edition", 100),
            Audio = Tracks(technical, "audio"),
            Subtitles = Tracks(technical, "subtitles"),
            FileSent = file.ValueKind == JsonValueKind.Object,
            SizeBytes = Real(file, "sizeBytes", 0, 1e15) is { } size ? (long)size : null,
            DurationSeconds = Real(file, "durationSeconds", 0, 1_000_000) is { } duration ? (int)Math.Round(duration) : null,
            Bitrate = Real(file, "bitrate", 1, 1e10) is { } bitrate ? (long)bitrate : null,
            Container = Text(file, "container", 30)?.ToLowerInvariant(),
            VideoBitrate = Real(file, "videoBitrate", 1, 1e10) is { } video ? (long)video : null,
            FrameRate = Real(file, "frameRate", 1, 1000) is { } rate ? Math.Round(rate, 3) : null,
            BitDepth = Number(file, "bitDepth", 1, 64),
            HasVideo = Property(file, "hasVideo") switch { { ValueKind: JsonValueKind.True } => true, { ValueKind: JsonValueKind.False } => false, _ => null },
            Overview = Text(Enabled("descriptions"), "overview", 10_000, keepLines: true),
            Genres = Texts(Enabled("genres"), "genres"),
            Countries = Texts(Enabled("countries"), "countries"),
            People = PeopleFrom(Enabled("people")),
            RuntimeMinutes = Number(Enabled("runtime"), "runtimeMinutes", 1, 10_000),
            AgeRating = Text(Enabled("ageRating"), "ageRating", 30),
            CommunityRating = Rating(Enabled("ratings")),
        }, null);
    }

    private static DateTime? Moment(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var moment)
        && moment.UtcDateTime is { Year: > 1980 } date && date <= DateTime.UtcNow ? date : null;

    private static string Tracks(JsonElement technical, string name)
    {
        var tracks = new JsonArray();
        if (Property(technical, name) is { ValueKind: JsonValueKind.Array } source)
        {
            foreach (var track in source.EnumerateArray().Take(MaxTracks).Where(track => track.ValueKind == JsonValueKind.Object))
            {
                tracks.Add(new JsonObject
                {
                    ["language"] = Text(track, "language", 20),
                    ["codec"] = Text(track, "codec", 30),
                    ["channels"] = Number(track, "channels", 1, 64),
                });
            }
        }

        return tracks.ToJsonString();
    }

    private static JsonArray? Texts(JsonElement parent, string name)
    {
        if (Property(parent, name) is not { ValueKind: JsonValueKind.Array } source) return null;
        var texts = source.EnumerateArray().Select(value => Clean(value, 100)).OfType<string>().Distinct();
        if (name == "genres") texts = CatalogRules.Genres(texts);
        return NotEmpty([.. texts.Take(50).Select(text => (JsonNode)text)]);
    }

    private static JsonArray? PeopleFrom(JsonElement extended)
    {
        if (Property(extended, "people") is not { ValueKind: JsonValueKind.Array } source) return null;
        var people = new JsonArray();
        foreach (var person in source.EnumerateArray())
        {
            if (people.Count == 100) break;
            if (Text(person, "name", 200) is not { } name || Text(person, "role", 20) is not ("actor" or "director")) continue;
            people.Add(new JsonObject
            {
                ["name"] = name,
                ["role"] = Text(person, "role", 20),
                ["character"] = Text(person, "character", 200),
            });
        }

        return NotEmpty(people);
    }

    private static JsonArray? NotEmpty(JsonArray array) => array.Count > 0 ? array : null;

    private static decimal? Rating(JsonElement extended) =>
        Property(extended, "communityRating") is { ValueKind: JsonValueKind.Number } value && value.TryGetDecimal(out var rating)
        && rating is > 0 and <= 10 ? Math.Round(rating, 1) : null;

    private static string? Language2(string? tag) =>
        tag?.Split('-', '_')[0].ToLowerInvariant() is { } language && LanguagePattern().IsMatch(language) ? language : null;

    private static JsonElement Child(JsonElement parent, string name) =>
        Property(parent, name) is { ValueKind: JsonValueKind.Object } child ? child : default;

    private static JsonElement? Property(JsonElement parent, string name) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var value) ? value : null;

    private static int? Number(JsonElement parent, string name, int min, int max) =>
        Property(parent, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var number)
        && number >= min && number <= max ? number : null;

    private static double? Real(JsonElement parent, string name, double min, double max) =>
        Property(parent, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetDouble(out var number) && number >= min && number <= max ? number : null;

    /// <summary>Tekst bez znaków sterujących (PostgreSQL nie przyjmie znaku zero), przycięty do limitu.</summary>
    public static string? Text(JsonElement parent, string name, int maxLength, bool keepLines = false) =>
        Property(parent, name) is { } value ? Clean(value, maxLength, keepLines) : null;

    private static string? Clean(JsonElement value, int maxLength, bool keepLines = false)
    {
        if (value.ValueKind != JsonValueKind.String) return null;
        string text;
        try
        {
            text = value.GetString()!;
        }
        catch (InvalidOperationException)
        {
            return null; // Uszkodzony Unicode w zapisie \uXXXX.
        }

        text = string.Concat(text.Where(character => !char.IsControl(character) || (keepLines && character == '\n'))).Trim();
        if (text.Length > maxLength)
            text = text[..(char.IsHighSurrogate(text[maxLength - 1]) ? maxLength - 1 : maxLength)];
        return text == "" ? null : text;
    }

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha256Pattern();

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex CheckPattern();

    [GeneratedRegex("^[a-z]{2,3}$")]
    private static partial Regex LanguagePattern();
}
