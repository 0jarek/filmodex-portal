using System.Security.Cryptography;
using System.Text;
using Filmodex.Api.Movies;
using Filmodex.Api.Requests;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Tidy;

/// <param name="Area">Których pominięć słucha lista: quality, polish, doubt albo other.</param>
/// <param name="Skipped">Zamiast wyników pokazuje pominięte pliki, które pasują do filtra.</param>
public sealed record FileQuery(Guid Viewer, FileFilter Filter, string Area, bool Skipped, string Sort, bool Desc, string Lang, int Page);

/// <summary>Jeden film albo wszystkie pasujące odcinki serialu z jednego serwera.</summary>
public sealed record FileItem(FileFacts[] Files, string Title, long Place)
{
    public FileFacts First => Files[0];
    public bool IsSeries => First.File.IsEpisode;
}

/// <summary>Pliki filmów i odcinków z filtrem administratora. Czyta wszystkie pliki jego serwerów i liczy w pamięci, bo te same dane są potrzebne do każdej liczby na ekranie.</summary>
public sealed class FileList(
    TidyService tidy, TitleRequests requests, [FromKeyedServices(DbRole.Search)] NpgsqlDataSource search, [FromKeyedServices(DbRole.Availability)] NpgsqlDataSource availability,
    [FromKeyedServices(DbRole.UserData)] NpgsqlDataSource personal)
{
    public const int PageSize = 50;

    /// <summary>Kolumny listy. Po każdej można sortować.</summary>
    public static readonly Dictionary<string, Func<FileFacts, IComparable?>> Columns = new()
    {
        ["title"] = _ => null, ["server"] = _ => null, ["library"] = _ => null,
        ["quality"] = facts => facts.File.Lines > 0 ? facts.File.Lines : null, ["range"] = facts => facts.File.Range, ["videoCodec"] = facts => facts.File.Codec,
        ["audio"] = facts => Joined(facts.File.Audio), ["subtitles"] = facts => Joined(facts.File.Subtitles), ["channels"] = facts => facts.File.Channels > 0 ? facts.File.Channels : null,
        ["size"] = facts => facts.File.Size, ["duration"] = facts => facts.File.Duration, ["bitrate"] = facts => facts.File.Rate, ["perMinute"] = facts => facts.File.PerMinute,
        ["container"] = facts => facts.File.Container, ["frameRate"] = facts => facts.File.FrameRate, ["bitDepth"] = facts => facts.File.BitDepth,
        ["added"] = facts => facts.File.AddedAt, ["year"] = facts => facts.Title.Year, ["copies"] = facts => facts.Copies, ["watched"] = facts => facts.Watched, ["doubt"] = facts => facts.Doubts.Length == 0 ? null : facts.Doubts[0].Sure ? 2 : 1,
    };

    private static string? Joined(string[] values) => values.Length == 0 ? null : string.Join(",", values);

    /// <param name="Accounts">Na ilu połączonych kontach opiera się słowo „nikt”. Puste, gdy nikt o to nie pytał.</param>
    public sealed record Loaded(TidyServer[] Servers, List<FileFacts> Files, TidySkips Skips, Dictionary<Guid, LinkedAccounts> Accounts);

    /// <param name="Reporting">Połączone konta, z których przyszła już historia.</param>
    public sealed record LinkedAccounts(int Linked, int Reporting);

    /// <summary>
    /// Tytuły, które ktoś zaczął na danym serwerze. Baza mówi tylko „ktoś”, bez osoby, liczby i daty, i nic o innych serwerach.
    /// Kto prowadzi serwer, widzi to samo dokładniej w swoim Jellyfinie.
    /// </summary>
    private async Task<(Dictionary<Guid, LinkedAccounts> Accounts, HashSet<(Guid, Guid)> Touched)> WatchedAsync(Guid[] servers, CancellationToken cancellationToken)
    {
        var accounts = personal.QueryAsync("SELECT instance_id, linked, reporting FROM user_data.linked_counts($1)", row => (row.GetGuid(0), new LinkedAccounts(row.GetInt32(1), row.GetInt32(2))), cancellationToken, servers);
        var touched = await personal.QueryAsync("SELECT instance_id, media_id FROM user_data.touched_titles($1)", row => (row.GetGuid(0), row.GetGuid(1)), cancellationToken, servers);
        return ((await accounts).ToDictionary(), [.. touched]);
    }

    /// <param name="managed">Serwery tej osoby. Null: wszystkie.</param>
    /// <param name="media">Tylko ten tytuł. Null: wszystkie.</param>
    /// <param name="needs">Pola filtrów, które trzeba doczytać osobno: requested i watched.</param>
    public async Task<Loaded> LoadAsync(Guid[]? managed, IReadOnlySet<string> needs, CancellationToken cancellationToken, Guid? media = null)
    {
        var servers = await tidy.ServersAsync(managed, cancellationToken);
        var ids = servers.Select(server => server.InstanceId).ToArray();
        // Szukanie identycznych plików wymaga całego serwera, więc tytuł zawężamy dopiero po ocenie.
        var known = tidy.FactsAsync(ids, cancellationToken);
        var (files, skips) = (tidy.FilesAsync(ids, null, cancellationToken), tidy.SkipsAsync(ids, cancellationToken));
        var watching = needs.Contains("watched") ? WatchedAsync(ids, cancellationToken) : Task.FromResult<(Dictionary<Guid, LinkedAccounts> Accounts, HashSet<(Guid, Guid)> Touched)>(([], []));
        var wanted = needs.Contains("requested") ? requests.WantedAsync(managed, null, cancellationToken) : Task.FromResult(new Dictionary<Guid, int>());
        await Task.WhenAll(files, skips, wanted, known, watching);
        var (accounts, touched) = await watching;
        var (titles, _) = await known;
        var doubts = TidyService.FindDoubts(servers, await files, await known);
        var asked = await wanted;
        var limits = servers.ToDictionary(server => server.InstanceId, server => server.LowBelow);
        var chosen = media is null ? await files : [.. (await files).Where(file => file.Media == media)];
        string? Watched(TidyFile file) => touched.Contains((file.Server, file.Media)) ? "someone" : accounts.GetValueOrDefault(file.Server) is { Reporting: > 0 } ? "nobody" : null;
        List<FileFacts> all = new(chosen.Count);
        foreach (var title in chosen.GroupBy(file => (file.Server, file.Media)))
        {
            FileFacts Facts(TidyFile file) => new(file, titles[file.Media], limits[file.Server], doubts.GetValueOrDefault(file, [])) { Requested = asked.ContainsKey(file.Media), Watched = Watched(file) };
            TidyFile[] own = [.. title];
            if (own.Length == 1)
            {
                all.Add(Facts(own[0]));
                continue;
            }

            var parts = TidyService.Parts(own).Select(part => part.ToArray()).SelectMany(part => part.Select(file => (File: file, Part: part))).ToLookup(pair => pair.File, pair => pair.Part, ReferenceEqualityComparer.Instance);
            foreach (var file in own)
            {
                var facts = Facts(file);
                var same = parts[file].MinBy(part => part.Length)!;
                all.Add(same.Length == 1 ? facts : facts with
                {
                    Copies = parts[file].Max(part => part.Length), IsBest = parts[file].Any(part => part.All(other => other.Lines <= file.Lines)),
                    AnyAudio = Merge(same.Select(FileFacts.AudioOf)), AnySubtitles = Merge(same.Select(FileFacts.SubtitlesOf)),
                });
            }
        }

        return new Loaded(servers, all, await skips, accounts);
    }

    private static Languages Merge(IEnumerable<Languages> all)
    {
        var list = all.ToList();
        return new Languages([.. list.SelectMany(one => one.Known).Distinct()], list.Any(one => one.Unsure));
    }

    /// <summary>Pasujące pliki zebrane w filmy i seriale, w kolejności listy.</summary>
    public async Task<List<FileItem>> FindAsync(Loaded loaded, FileQuery query, CancellationToken cancellationToken)
    {
        var chosen = loaded.Files.Where(facts => loaded.Skips.Of(facts.File, query.Area) is not null == query.Skipped && query.Filter.Matches(facts)).ToList();
        var names = await NamesAsync(chosen.Select(facts => facts.File.Media), query.Viewer, query.Lang, cancellationToken);
        // Tytuł mógł zniknąć między zapytaniami.
        var items = chosen.Where(facts => names.ContainsKey(facts.File.Media)).GroupBy(facts => (facts.File.Server, facts.File.Media, facts.File.IsEpisode ? null : facts.File.CopyId))
            .Select(group => new FileItem([.. group.OrderBy(facts => facts.File.Season is null).ThenBy(facts => facts.File.Season == 0).ThenBy(facts => facts.File.Season).ThenBy(facts => facts.File.Number is null).ThenBy(facts => facts.File.Number).ThenBy(facts => facts.File.Date)],
                names[group.Key.Media].Title, names[group.Key.Media].Place)).ToList();
        var servers = loaded.Servers.ToDictionary(server => server.InstanceId);
        Func<FileItem, IComparable?> key = query.Sort switch
        {
            "title" => item => item.Place,
            "server" => item => Array.IndexOf(loaded.Servers, servers[item.First.File.Server]),
            "library" => item => servers[item.First.File.Server].Libraries.FirstOrDefault(library => library.LibraryId == item.First.File.Library)?.Name,
            // Serial zajmuje tyle, ile wszystkie jego pasujące odcinki razem. W pozostałych kolumnach liczy się skrajny odcinek.
            "size" => item => item.Files.Any(facts => facts.File.Size is not null) ? item.Files.Sum(facts => facts.File.Size ?? 0) : null,
            "duration" => item => item.Files.Any(facts => facts.File.Duration is not null) ? item.Files.Sum(facts => (long)(facts.File.Duration ?? 0)) : null,
            _ => item =>
            {
                var values = item.Files.Select(Columns[query.Sort]).Where(value => value is not null);
                return query.Desc ? values.Max() : values.Min();
            },
        };
        var keyed = items.Select(item => (Item: item, Key: key(item))).ToList();
        // Nieznane zawsze na końcu.
        var ordered = keyed.OrderBy(pair => pair.Key is null);
        return [.. (query.Desc ? ordered.ThenByDescending(pair => pair.Key) : ordered.ThenBy(pair => pair.Key)).ThenBy(pair => pair.Item.Place).ThenBy(pair => pair.Item.First.File.Server).ThenBy(pair => pair.Item.First.File.CopyId, StringComparer.Ordinal).Select(pair => pair.Item)];
    }

    public async Task<Dictionary<Guid, (string Title, long Place)>> NamesAsync(IEnumerable<Guid> media, Guid viewer, string lang, CancellationToken cancellationToken)
    {
        var ids = media.Distinct().ToArray();
        return ids.Length == 0 ? [] : (await search.QueryAsync(
            $"""
            SELECT m.media_id, t.title, row_number() OVER (ORDER BY t.title COLLATE "{(lang == "pl" ? "pl-x-icu" : "en-x-icu")}", m.year, m.media_id)
            FROM catalog.media m {MovieSearch.BestTitle("$3", "$2")} WHERE m.media_id = ANY ($1)
            """, row => (Id: row.GetGuid(0), Title: row.GetString(1), Place: row.GetInt64(2)), cancellationToken, ids, lang, viewer)).ToDictionary(row => row.Id, row => (row.Title, row.Place));
    }

    public Task<Dictionary<Guid, string?>> CoversAsync(IEnumerable<Guid> media, CancellationToken cancellationToken) => tidy.CoversAsync(media, cancellationToken);

    /// <summary>Znak pliku dla strony. Samego identyfikatora kopii portal nie pokazuje.</summary>
    public static string Mark(string copyId) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(copyId)))[..32];

    /// <summary>False, gdy tego pliku nie ma na serwerze.</summary>
    public async Task<bool> SkipAsync(Guid server, Guid media, string mark, string area, bool skipped, CancellationToken cancellationToken)
    {
        const string chosen = "c.instance_id = $1 AND c.media_id = $2 AND left(encode(sha256(convert_to(c.copy_id, 'UTF8')), 'hex'), 32) = $3";
        return await availability.ExecuteAsync(
            skipped
                ? $"""
                  INSERT INTO availability.file_skips (instance_id, copy_id, area, content_mark, size_bytes, duration_seconds)
                  SELECT c.instance_id, c.copy_id, $4, c.content_mark, c.size_bytes, c.duration_seconds FROM availability.copies c WHERE {chosen} AND c.removed_at IS NULL AND c.type <> 'series'
                  ON CONFLICT (instance_id, copy_id, area) DO UPDATE SET content_mark = excluded.content_mark, size_bytes = excluded.size_bytes, duration_seconds = excluded.duration_seconds, created_at = now()
                  """
                : $"DELETE FROM availability.file_skips s USING availability.copies c WHERE {chosen} AND s.instance_id = c.instance_id AND s.copy_id = c.copy_id AND s.area = $4",
            cancellationToken, server, media, mark, area) > 0;
    }
}
