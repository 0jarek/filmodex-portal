using System.Text.Json;
using Filmodex.Api.Movies;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Tidy;

/// <param name="Servers">Serwery, którymi zarządza ta osoba. Null: wszystkie.</param>
/// <param name="Kind">Zawężenie listy, inne w każdym dziale. Null: domyślne.</param>
/// <param name="Skipped">Zamiast listy pokazuje to, co pominięto.</param>
/// <param name="Viewer">Od tej osoby zależy, którą wersję tytułów widać. Null: domyślną.</param>
public sealed record TidyFilter(Guid? Viewer, Guid[]? Servers, string Area, Guid? Server, Guid? Library, string? Kind, string Sort, bool Skipped, bool Specials, string Lang, int Page);

public sealed record TidyLibrary(Guid LibraryId, string Name);

/// <param name="Importing">Pierwszy import jeszcze trwa, więc braki mogą być pozorne.</param>
/// <param name="LowBelow">Od ilu linii obrazu jakość jest w porządku.</param>
public sealed record TidyServer(Guid InstanceId, string Name, bool Importing, int LowBelow, TidyLibrary[] Libraries, DoubtLimits Limits, string? PluginVersion);

public sealed record TidyFacts(Dictionary<Guid, TitleFacts> Titles, Dictionary<(Guid Media, int Season, int Number), int> Episodes);

/// <summary>Co administratorzy pominęli. Pominięcie tytułu i sezonu trwa, aż ktoś je cofnie, a pominięcie pliku znika, gdy plik się zmieni.</summary>
public sealed record TidySkips(HashSet<(Guid, Guid, string, int)> Titles, HashSet<(Guid, string, string)> Files)
{
    public bool OfTitle(TidyFile file, string area) => Titles.Contains((file.Server, file.Media, area, -1));
    public bool OfSeason(TidyFile file, string area) => file.Season is { } season && Titles.Contains((file.Server, file.Media, area, season));

    /// <summary>title, season albo file. Null: plik nie jest pominięty.</summary>
    public string? Of(TidyFile file, string area) => OfTitle(file, area) ? "title" : OfSeason(file, area) ? "season" : Files.Contains((file.Server, file.CopyId, area)) ? "file" : null;
}

/// <summary>Tytuł z jednego serwera na liście. Zależnie od działu ma wypełnione inne pola.</summary>
/// <param name="Count">Brakujące odcinki albo nadmiarowe pliki.</param>
/// <param name="SkippedSeasons">Na liście pominiętych: sezony pominięte osobno. Null: cały tytuł.</param>
public sealed record TidyRow(Guid Server, Guid Media, bool IsSeries, int Count)
{
    public string? Title { get; init; }
    public int? Year { get; init; }
    public string? Cover { get; init; }
    /// <summary>Ile miejsca zajmują nadmiarowe pliki, których rozmiar jest znany.</summary>
    public long Bytes { get; init; }
    public SeriesGaps? Gaps { get; init; }
    public DuplicateGroup[]? Groups { get; init; }
    public int[]? SkippedSeasons { get; init; }
}

/// <summary>
/// Braki w serialach i porządki w bibliotekach. Portal tylko pokazuje: niczego nie kasuje ani nie zmienia w Jellyfinie.
/// Czyta wszystkie pliki wybranych serwerów jednym zapytaniem i liczy w pamięci, bo te same dane są potrzebne do każdej liczby na ekranie.
/// </summary>
public sealed class TidyService([FromKeyedServices(DbRole.Search)] NpgsqlDataSource search, [FromKeyedServices(DbRole.Availability)] NpgsqlDataSource availability)
{
    public const int PageSize = 20;
    public const int DefaultLowBelow = 720;
    public static readonly string[] Areas = ["gaps", "duplicates"];
    public static readonly Dictionary<string, string[]> Kinds = new()
    {
        ["gaps"] = ["missing", "gap", "whole", "latest", "different", "unknown", "complete"],
        ["duplicates"] = ["plain", "versions"],
    };

    private sealed record Library(TidyServer[] Servers, ILookup<(Guid Server, Guid Media), TidyFile> Titles, ILookup<Guid, KnownEpisode> Known, Dictionary<Guid, (TmdbSeason[]? Seasons, int? Total)> Tmdb,
        TidySkips Skips);

    public sealed record Result(TidyServer[] Servers, Dictionary<string, Dictionary<string, int>> Counts, long ExtraBytes, List<TidyRow> Rows);

    /// <summary>Wszystkie pasujące wiersze jednego działu i liczby dla pozostałych.</summary>
    public async Task<Result> ReadAsync(TidyFilter filter, CancellationToken cancellationToken)
    {
        var facts = FactsAsync(filter.Server is { } only ? [only] : filter.Servers, cancellationToken);
        var library = await LoadAsync(filter, null, cancellationToken);
        Dictionary<string, Dictionary<string, int>> counts = [];
        List<TidyRow> chosen = [];
        long bytes = 0;
        foreach (var area in Areas)
        {
            var all = library.Titles.Where(title => filter.Library is null || title.Any(file => file.Library == filter.Library))
                .SelectMany(title => Rows(area, [.. title], library, filter.Specials)).ToList();
            var (open, skipped) = Split(area, all.Where(row => row.Kind is not "complete"), library.Skips.Titles);
            var numbers = Kinds[area].ToDictionary(kind => kind, kind => (kind == "complete" ? all : open).Count(row => Matches(row, kind)));
            // Pierwszy widok działu jest domyślny, więc jego liczba stoi przy nazwie działu.
            numbers["items"] = open.Where(row => Matches(row, Kinds[area][0])).Sum(row => row.Row.Count);
            numbers["skipped"] = skipped.Count;
            if (area == "duplicates") bytes = open.Sum(row => row.Row.Bytes);
            counts[area] = numbers;
            if (area != filter.Area) continue;
            var kind = filter.Kind ?? Kinds[area][0];
            chosen = filter.Skipped ? skipped : [.. (kind == "complete" ? all : open).Where(row => Matches(row, kind)).Select(row => row.Row)];
        }

        // Ile plików wygląda podejrzanie. Lista jest w osobnym dziale, z własnym filtrem.
        var doubts = FindDoubts(library.Servers, [.. library.Titles.SelectMany(title => title)], await facts);
        var doubtful = doubts.Keys.Where(file => (filter.Library is null || file.Library == filter.Library) && library.Skips.Of(file, "doubt") is null).ToList();
        counts["files"] = new() { ["doubt"] = doubtful.Count, ["sure"] = doubtful.Count(file => doubts[file][0].Sure) };
        return new Result(library.Servers, counts, bytes, await NameAsync(chosen, filter, cancellationToken));
    }

    /// <summary>Wiersz razem z tym, do których list pasuje.</summary>
    private readonly record struct Found(TidyRow Row, string Kind);

    private static bool Matches(Found found, string kind) => found.Kind == kind
        || kind is "gap" or "whole" or "latest" && found is { Kind: "missing", Row.Gaps: { } gaps } && gaps.Seasons.Any(season => season.Kind == kind);

    private static IEnumerable<Found> Rows(string area, TidyFile[] files, Library library, bool specials)
    {
        var (server, media, isSeries) = (files[0].Server, files[0].Media, files[0].IsEpisode);
        switch (area)
        {
            case "gaps" when isSeries:
                var tmdb = library.Tmdb.GetValueOrDefault(media);
                var gaps = Tidy.Gaps.Judge([.. files.Select(file => file.Numbers)], [.. library.Known[media]], tmdb.Seasons, tmdb.Total, DateOnly.FromDateTime(DateTime.UtcNow), specials);
                yield return new Found(new TidyRow(server, media, true, gaps.Count) { Gaps = gaps }, gaps.State);
                break;
            case "duplicates" when Duplicates.Find(files) is { Length: > 0 } groups:
                var extra = groups.Sum(group => group.Extra);
                yield return new Found(new TidyRow(server, media, isSeries, extra) { Groups = groups, Bytes = groups.Sum(group => group.ExtraBytes) }, extra > 0 ? "plain" : "versions");
                break;
        }
    }

    /// <summary>Film albo jeden odcinek. Bez numeru odcinek wskazuje data, a bez niej sam plik.</summary>
    public readonly record struct PartKey(int? Season, int? Number, string? Other);

    public static IEnumerable<IGrouping<PartKey, TidyFile>> Parts(TidyFile[] files) => files.SelectMany(file => file switch
    {
        { IsEpisode: false } => [(Key: new PartKey(null, null, null), File: file)],
        { Number: { } first } => Enumerable.Range(first, file.Last - first + 1).Select(number => (Key: new PartKey(file.Season, number, null), File: file)),
        _ => [(Key: new PartKey(file.Season, null, file.Date is { } date ? $"{date} {file.Title}" : file.CopyId), File: file)],
    }).GroupBy(part => part.Key, part => part.File);

    /// <summary>Oddziela pominięte tytuły i sezony od reszty.</summary>
    private static (List<Found> Open, List<TidyRow> Skipped) Split(string area, IEnumerable<Found> rows, HashSet<(Guid, Guid, string, int)> skips)
    {
        List<Found> open = [];
        List<TidyRow> skipped = [];
        foreach (var found in rows)
        {
            var row = found.Row;
            bool Skips(int? season) => season is not null && skips.Contains((row.Server, row.Media, area, season.Value));
            if (Skips(-1))
            {
                skipped.Add(row);
                continue;
            }

            int[] seasons = [.. (row.Gaps?.Seasons.Select(season => (int?)season.Season) ?? []).Concat(row.Groups?.Select(group => group.Season) ?? []).Where(Skips).Select(season => season!.Value).Distinct()];
            if (seasons.Length == 0)
            {
                open.Add(found);
                continue;
            }

            if (Only(row, season => Skips(season)) is { } hidden) skipped.Add(hidden with { SkippedSeasons = seasons });
            if (Only(row, season => !Skips(season)) is { } rest) open.Add(new Found(rest, found.Kind == "plain" && rest.Count == 0 ? "versions" : found.Kind));
        }

        // Ten sam tytuł bywa na kilku listach działu, a pominięty jest raz.
        return (open, [.. skipped.DistinctBy(row => (row.Server, row.Media))]);
    }

    private static TidyRow? Only(TidyRow row, Func<int?, bool> keep)
    {
        if (row.Gaps is { } gaps)
        {
            SeasonGap[] left = [.. gaps.Seasons.Where(season => keep(season.Season))];
            return left.Length == 0 ? null : row with { Gaps = gaps with { Seasons = left }, Count = left.Sum(season => season.Count) };
        }

        if (row.Groups is { } groups)
        {
            DuplicateGroup[] left = [.. groups.Where(group => keep(group.Season))];
            return left.Length == 0 ? null : row with { Groups = left, Count = left.Sum(group => group.Extra), Bytes = left.Sum(group => group.ExtraBytes) };
        }

        return null;
    }

    /// <summary>Tytuły w wybranym języku i kolejność listy.</summary>
    private async Task<List<TidyRow>> NameAsync(List<TidyRow> rows, TidyFilter filter, CancellationToken cancellationToken)
    {
        if (rows.Count == 0) return rows;
        var names = (await search.QueryAsync(
            $"""
            SELECT m.media_id, t.title, m.year, row_number() OVER (ORDER BY t.title COLLATE "{(filter.Lang == "pl" ? "pl-x-icu" : "en-x-icu")}", m.year, m.media_id)
            FROM catalog.media m {MovieSearch.BestTitle("$3", "$2")} WHERE m.media_id = ANY ($1)
            """, row => (Id: row.GetGuid(0), Title: row.GetString(1), Year: row.Nullable<int?>(2), Place: row.GetInt64(3)), cancellationToken, rows.Select(row => row.Media).Distinct().ToArray(), filter.Lang, filter.Viewer))
            .ToDictionary(row => row.Id);
        // Tytuł mógł zniknąć między zapytaniami.
        var named = rows.Where(row => names.ContainsKey(row.Media)).Select(row => row with { Title = names[row.Media].Title, Year = names[row.Media].Year });
        var ordered = filter.Sort switch
        {
            "count" => named.OrderByDescending(row => row.Count),
            "size" => named.OrderByDescending(row => row.Bytes),
            "newest" => named.OrderByDescending(row => row.Year),
            _ => named.OrderBy(_ => 0),
        };
        return [.. ordered.ThenBy(row => names[row.Media].Place).ThenBy(row => row.Server)];
    }

    public async Task<List<TidyRow>> CoversAsync(IReadOnlyList<TidyRow> rows, CancellationToken cancellationToken)
    {
        var covers = await CoversAsync(rows.Select(row => row.Media), cancellationToken);
        return [.. rows.Select(row => row with { Cover = covers.GetValueOrDefault(row.Media) })];
    }

    public async Task<Dictionary<Guid, string?>> CoversAsync(IEnumerable<Guid> media, CancellationToken cancellationToken) =>
        (await search.QueryAsync($"SELECT m.media_id, {MovieSearch.Cover} FROM catalog.media m WHERE m.media_id = ANY ($1)", row => (row.GetGuid(0), row.Nullable<string>(1)), cancellationToken, media.Distinct().ToArray())).ToDictionary(row => row.Item1, row => row.Item2);

    /// <summary>Duplikaty jednego tytułu, z podziałem na odcinki.</summary>
    public async Task<DuplicateGroup[]> GroupsAsync(Guid server, Guid media, CancellationToken cancellationToken)
    {
        var library = await LoadAsync(new TidyFilter(null, [server], "duplicates", server, null, null, "title", false, false, "", 1), media, cancellationToken);
        return Duplicates.Find([.. library.Titles[(server, media)]]);
    }

    /// <summary>Pełne ścieżki dźwięku i napisów tych plików.</summary>
    public async Task<Dictionary<(Guid, string), (JsonElement Audio, JsonElement Subtitles, int? Width, int? Height)>> TracksAsync(IEnumerable<TidyFile> files, CancellationToken cancellationToken)
    {
        var keys = files.Select(file => (file.Server, file.CopyId)).Distinct().ToList();
        if (keys.Count == 0) return [];
        return (await search.QueryAsync(
            "SELECT c.instance_id, c.copy_id, c.audio::text, c.subtitles::text, c.width, c.height FROM unnest($1::uuid[], $2::text[]) k(server, copy) JOIN availability.copies c ON c.instance_id = k.server AND c.copy_id = k.copy",
            row => (Key: (row.GetGuid(0), row.GetString(1)), Value: (Json(row.GetString(2)), Json(row.GetString(3)), row.Nullable<int?>(4), row.Nullable<int?>(5))), cancellationToken,
            keys.Select(key => key.Server).ToArray(), keys.Select(key => key.CopyId).ToArray())).ToDictionary(row => row.Key, row => row.Value);
    }

    /// <summary>False, gdy tego tytułu nie ma na serwerze.</summary>
    public async Task<bool> SkipAsync(Guid server, Guid media, string area, int? season, bool skipped, CancellationToken cancellationToken)
    {
        if (!skipped)
        {
            await availability.ExecuteAsync("DELETE FROM availability.tidy_skips WHERE instance_id = $1 AND media_id = $2 AND area = $3 AND season = $4", cancellationToken, server, media, area, season ?? -1);
            return true;
        }

        return await availability.ExecuteAsync(
            """
            INSERT INTO availability.tidy_skips AS s (instance_id, media_id, area, season)
            SELECT $1, $2, $3, $4 WHERE EXISTS (SELECT FROM availability.copies WHERE instance_id = $1 AND media_id = $2 AND removed_at IS NULL)
            ON CONFLICT (instance_id, media_id, area, season) DO UPDATE SET created_at = s.created_at
            """, cancellationToken, server, media, area, season ?? -1) > 0;
    }

    public async Task<bool> SetLowBelowAsync(Guid server, int lowBelow, CancellationToken cancellationToken) => await availability.ExecuteAsync(
        """
        INSERT INTO availability.tidy_settings (instance_id, low_below) SELECT instance_id, $2 FROM availability.instances WHERE instance_id = $1
        ON CONFLICT (instance_id) DO UPDATE SET low_below = excluded.low_below
        """, cancellationToken, server, lowBelow) > 0;

    public async Task<bool> SetLimitsAsync(Guid server, DoubtLimits limits, CancellationToken cancellationToken) => await availability.ExecuteAsync(
        """
        INSERT INTO availability.tidy_settings (instance_id, short_percent, long_percent, low_percent, high_percent, short_movie) SELECT instance_id, $2, $3, $4, $5, $6 FROM availability.instances WHERE instance_id = $1
        ON CONFLICT (instance_id) DO UPDATE SET short_percent = excluded.short_percent, long_percent = excluded.long_percent, low_percent = excluded.low_percent, high_percent = excluded.high_percent, short_movie = excluded.short_movie
        """, cancellationToken, server, limits.ShortPercent, limits.LongPercent, limits.LowPercent, limits.HighPercent, limits.ShortMovie) > 0;

    /// <param name="managed">Null: wszystkie.</param>
    public async Task<TidyServer[]> ServersAsync(Guid[]? managed, CancellationToken cancellationToken)
    {
        var usual = new DoubtLimits();
        return [.. await search.QueryAsync(
            """
            SELECT i.instance_id, i.name, NOT i.is_initialized, coalesce(s.low_below, $2),
                (SELECT coalesce(array_agg(l.library_id ORDER BY l.name, l.library_id), '{}') FROM availability.libraries l WHERE l.instance_id = i.instance_id),
                (SELECT coalesce(array_agg(l.name ORDER BY l.name, l.library_id), '{}') FROM availability.libraries l WHERE l.instance_id = i.instance_id),
                s.short_percent, s.long_percent, s.low_percent, s.high_percent, s.short_movie, i.plugin_version
            FROM availability.instances i LEFT JOIN availability.tidy_settings s USING (instance_id)
            WHERE i.is_active AND ($1::uuid[] IS NULL OR i.instance_id = ANY ($1)) ORDER BY i.name, i.instance_id
            """, row => new TidyServer(row.GetGuid(0), row.GetString(1), row.GetBoolean(2), row.GetInt32(3), [.. row.GetFieldValue<Guid[]>(4).Zip(row.GetFieldValue<string[]>(5), (id, name) => new TidyLibrary(id, name))],
                row.IsDBNull(6) ? usual : new DoubtLimits(row.GetInt32(6), row.GetInt32(7), row.GetInt32(8), row.GetInt32(9), row.GetInt32(10)), row.Nullable<string>(11)),
            cancellationToken, managed, DefaultLowBelow)];
    }

    /// <summary>Widoczne w katalogu pliki filmów i odcinków z tych serwerów.</summary>
    /// <param name="media">Tylko ten tytuł. Null: wszystkie.</param>
    public async Task<List<TidyFile>> FilesAsync(Guid[] servers, Guid? media, CancellationToken cancellationToken)
    {
        // Samo przeczytanie 30 000 wierszy trwa najdłużej z całego ekranu, więc cały serwer przychodzi dwoma połączeniami naraz.
        if (media is not null) return await FilesAsync(servers, media, null, cancellationToken);
        var halves = await Task.WhenAll(FilesAsync(servers, null, 0, cancellationToken), FilesAsync(servers, null, 1, cancellationToken));
        return [.. halves[0], .. halves[1]];
    }

    /// <param name="half">0 albo 1: tylko ta połowa plików.</param>
    private async Task<List<TidyFile>> FilesAsync(Guid[] servers, Guid? media, int? half, CancellationToken cancellationToken)
    {
        // Te same zestawy języków i kodeków powtarzają się w tysiącach plików, więc przychodzą jako tekst i dzielimy je raz.
        Dictionary<string, string[]> lists = [];
        string[] Split(string text) => lists.TryGetValue(text, out var known) ? known : lists[text] = text == "" ? [] : text.Split(',');
        return await search.QueryAsync(
            """
            SELECT c.instance_id, c.copy_id, c.library_id, c.media_id, c.type = 'episode', c.season_number, c.episode_number, c.episode_number_end, c.air_date, c.episode_title,
                greatest(coalesce(c.height, 0), coalesce(c.width, 0) * 9 / 16.0)::float8, c.quality, c.video_range, c.video_codec, c.edition,
                array_to_string(c.audio_languages, ','), array_to_string(c.subtitle_languages, ','), c.audio_unnamed, c.subtitles_unnamed, coalesce(c.channels, 0),
                coalesce(round(nullif(c.duration_seconds, 0) / 60.0)::integer, c.runtime_minutes),
                c.width, c.height, c.audio_count, c.subtitle_count, array_to_string(c.audio_codecs, ','), array_to_string(c.subtitle_codecs, ','), c.size_bytes, c.duration_seconds, c.bitrate, c.video_bitrate, c.container,
                c.frame_rate, c.bit_depth, c.has_video, c.file_sent, c.source_language, coalesce(c.arrived_at, c.first_seen_at), c.changed_at
            FROM availability.copies c JOIN availability.libraries l USING (instance_id, library_id) JOIN catalog.media m USING (media_id)
            WHERE c.instance_id = ANY ($1) AND ($2::uuid IS NULL OR c.media_id = $2) AND c.removed_at IS NULL AND c.type <> 'series' AND m.hidden_at IS NULL
                AND ($3::int IS NULL OR hashtext(c.copy_id) & 1 = $3)
            """, row => new TidyFile(row.GetGuid(0), row.GetString(1), row.GetGuid(2), row.GetGuid(3), row.GetBoolean(4), row.Nullable<int?>(5), row.Nullable<int?>(6), row.Nullable<int?>(7), row.Nullable<DateOnly?>(8), row.Nullable<string>(9), null,
                row.GetDouble(10), row.Nullable<string>(11), row.Nullable<string>(12), row.Nullable<string>(13), row.Nullable<string>(14), Split(row.GetString(15)), Split(row.GetString(16)), row.GetBoolean(17), row.GetBoolean(18), row.GetInt32(19), row.Nullable<int?>(20))
            {
                Width = row.Nullable<int?>(21), Height = row.Nullable<int?>(22), AudioCount = row.GetInt32(23), SubtitleCount = row.GetInt32(24), AudioCodecs = Split(row.GetString(25)), SubtitleCodecs = Split(row.GetString(26)),
                Size = row.Nullable<long?>(27), Duration = row.Nullable<int?>(28), Bitrate = row.Nullable<long?>(29), VideoBitrate = row.Nullable<long?>(30), Container = row.Nullable<string>(31),
                FrameRate = row.Nullable<double?>(32), BitDepth = row.Nullable<int?>(33), HasVideo = row.Nullable<bool?>(34), FileSent = row.GetBoolean(35), Language = row.Nullable<string>(36), AddedAt = row.Nullable<DateTime?>(37), ChangedAt = row.GetDateTime(38),
            },
            cancellationToken, servers, media, half);
    }

    public async Task<TidySkips> SkipsAsync(Guid[] servers, CancellationToken cancellationToken)
    {
        var titles = search.QueryAsync("SELECT instance_id, media_id, area, season FROM availability.tidy_skips WHERE instance_id = ANY ($1)", row => (row.GetGuid(0), row.GetGuid(1), row.GetString(2), row.GetInt32(3)), cancellationToken, servers);
        // Dane, które przyszły dopiero z nowszego pluginu, to jeszcze nie zmiana pliku.
        var files = search.QueryAsync(
            """
            SELECT s.instance_id, s.copy_id, s.area FROM availability.file_skips s JOIN availability.copies c USING (instance_id, copy_id)
            WHERE s.instance_id = ANY ($1) AND s.content_mark = c.content_mark AND (s.size_bytes = c.size_bytes OR s.size_bytes IS NULL OR c.size_bytes IS NULL)
                AND (s.duration_seconds = c.duration_seconds OR s.duration_seconds IS NULL OR c.duration_seconds IS NULL)
            """, row => (row.GetGuid(0), row.GetString(1), row.GetString(2)), cancellationToken, servers);
        await Task.WhenAll(titles, files);
        return new TidySkips([.. await titles], [.. await files]);
    }

    /// <param name="servers">Null: wszystkie.</param>
    /// <summary>Z czym porównać pliki tych serwerów: czas z TMDB i TVDB oraz gatunki. Nie czeka na listę plików, bo oba zapytania trwają podobnie długo.</summary>
    public async Task<TidyFacts> FactsAsync(Guid[]? servers, CancellationToken cancellationToken)
    {
        var titles = search.QueryAsync(
            """
            SELECT m.media_id, m.type = 'series', m.year, coalesce(m.country_codes, '{}'), v.runtime_minutes, d.genre_keys,
                (SELECT coalesce(array_agg(e.provider), '{}') FROM catalog.external_ids e WHERE e.media_id = m.media_id)
            FROM catalog.media m LEFT JOIN catalog.vod v ON v.media_id = m.media_id AND v.enabled AND m.type = 'movie'
            LEFT JOIN LATERAL (SELECT d.genre_keys FROM catalog.media_details d
                WHERE d.media_id = m.media_id AND d.genre_keys IS NOT NULL ORDER BY d.language LIMIT 1) d ON true
            WHERE m.media_id IN (SELECT c.media_id FROM availability.copies c WHERE ($1::uuid[] IS NULL OR c.instance_id = ANY ($1)) AND c.removed_at IS NULL)
            """, row =>
            {
                var (isSeries, keys, ids) = (row.GetBoolean(1), row.Nullable<string[]>(5) ?? [], row.GetFieldValue<string[]>(6));
                string[] needed = isSeries ? ["imdb", "tmdb", "tvdb"] : ["imdb", "tmdb"];
                return (Id: row.GetGuid(0), Facts: new TitleFacts(row.Nullable<int?>(2), keys, row.GetFieldValue<string[]>(3), [.. needed.Except(ids)], row.Nullable<int?>(4)));
            }, cancellationToken, servers);
        var episodes = search.QueryAsync(
            """
            SELECT media_id, season_number, episode_number, runtime_minutes FROM catalog.known_episodes
            WHERE runtime_minutes IS NOT NULL AND media_id IN (SELECT c.media_id FROM availability.copies c WHERE ($1::uuid[] IS NULL OR c.instance_id = ANY ($1)) AND c.type = 'series' AND c.removed_at IS NULL)
            """, row => (Key: (row.GetGuid(0), row.GetInt32(1), row.GetInt32(2)), Minutes: row.GetInt32(3)), cancellationToken, servers);
        await Task.WhenAll(titles, episodes);
        return new TidyFacts((await titles).ToDictionary(row => row.Id, row => row.Facts), (await episodes).ToDictionary(row => row.Key, row => row.Minutes));
    }

    public static Dictionary<TidyFile, Doubt[]> FindDoubts(TidyServer[] servers, List<TidyFile> files, TidyFacts facts)
    {
        // Tytuł mógł zniknąć między zapytaniami.
        files.RemoveAll(file => !facts.Titles.ContainsKey(file.Media));
        var limits = servers.ToDictionary(server => server.InstanceId, server => server.Limits);
        return Doubts.Find(files, facts.Titles, facts.Episodes, server => limits[server], DateTime.UtcNow);
    }

    private async Task<Library> LoadAsync(TidyFilter filter, Guid? media, CancellationToken cancellationToken)
    {
        // Lista serwerów do wyboru jest pełna, a pliki czytamy tylko z wybranego.
        var servers = await ServersAsync(filter.Servers, cancellationToken);
        var ids = servers.Select(server => server.InstanceId).Where(id => filter.Server is null || id == filter.Server).ToArray();
        var orders = search.QueryAsync("SELECT instance_id, media_id, max(display_order) FROM availability.copies WHERE instance_id = ANY ($1) AND type = 'series' AND removed_at IS NULL AND display_order IS NOT NULL AND media_id IS NOT NULL GROUP BY 1, 2",
            row => (Key: (row.GetGuid(0), row.GetGuid(1)), Order: row.GetString(2)), cancellationToken, ids);
        var files = await FilesAsync(ids, media, cancellationToken);
        var order = (await orders).ToDictionary(row => row.Key, row => row.Order);
        if (order.Count > 0) files = [.. files.Select(file => order.TryGetValue((file.Server, file.Media), out var own) ? file with { Order = own } : file)];

        var series = files.Where(file => file.IsEpisode).Select(file => file.Media).Distinct().ToArray();
        var known = search.QueryAsync("SELECT media_id, season_number, episode_number, air_date FROM catalog.known_episodes WHERE media_id = ANY ($1)",
            row => (Media: row.GetGuid(0), Episode: new KnownEpisode(row.GetInt32(1), row.GetInt32(2), row.Nullable<DateOnly?>(3), null)), cancellationToken, series);
        var tmdb = search.QueryAsync("SELECT media_id, season_list::text, episode_count FROM catalog.vod WHERE media_id = ANY ($1) AND status <> 'disabled' AND (season_list IS NOT NULL OR episode_count IS NOT NULL)",
            row => (Media: row.GetGuid(0), Seasons: row.Nullable<string>(1) is { } text ? JsonSerializer.Deserialize<TmdbSeason[]>(text, JsonSerializerOptions.Web) : null, Total: row.Nullable<int?>(2)), cancellationToken, series);
        var skips = SkipsAsync(ids, cancellationToken);
        await Task.WhenAll(known, tmdb, skips);
        return new Library(servers, files.ToLookup(file => (file.Server, file.Media)), (await known).ToLookup(row => row.Media, row => row.Episode), (await tmdb).ToDictionary(row => row.Media, row => (row.Seasons, row.Total)), await skips);
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;
}
