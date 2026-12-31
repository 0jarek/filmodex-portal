using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Movies;
using Filmodex.Api.Requests;

namespace Filmodex.Api.Tidy;

public sealed record FileSkipRequest(Guid InstanceId, Guid MediaId, string? File, string? Area, bool Skipped);

public sealed record FileFilterRequest(string? Name, FileView? View, bool Shared);

public sealed record HidePresetRequest(string? Preset, bool Hidden);

/// <summary>Lista plików z dowolnym filtrem. Administrator serwera widzi swoje serwery, a główny administrator wszystkie.</summary>
public static class FileEndpoints
{
    public static void MapFiles(this IEndpointRouteBuilder app)
    {
        var files = app.MapGroup("/api/admin/files").RequireAuthorization(SessionAuthentication.ManageInstances);

        // Filtry z liczbami, serwery z progami i to, czy plugin przysyła dane o plikach.
        files.MapGet("/overview", async (ClaimsPrincipal user, FileList list, FileFilters filters, CancellationToken cancellationToken) =>
        {
            var saved = await filters.ListAsync(user.Id(), cancellationToken);
            var views = saved.Own.Concat(saved.Shared).ToDictionary(one => one.Id, one => FileFilter.Parse(one.View.Filter));
            var loaded = await list.LoadAsync(RequestEndpoints.Managed(user), Needs([.. views.Values, .. FilePreset.Known.Select(preset => FileFilter.Parse(preset.Filter))]), cancellationToken);
            // Kilkanaście filtrów pyta o te same pliki, więc pominięte odpadają raz na dział.
            Dictionary<string, FileFacts[]> shown = [];
            FileFacts[] Shown(string area) => shown.TryGetValue(area, out var known) ? known : shown[area] = [.. loaded.Files.Where(facts => loaded.Skips.Of(facts.File, area) is null)];
            int Count(FileFilter filter, string area) => Shown(area).Count(filter.Matches);
            // Filtr z serwerem, którego ta osoba już nie prowadzi, zostaje na liście, ale nic nie pokazuje.
            object Saved(SavedFilter one) => new { one.Id, one.Name, one.Shared, view = one.View, count = views[one.Id] is { } filter && filter.Servers.All(user.Manages) ? Count(filter, Area(one.View.Area)) : (int?)null };
            var sent = loaded.Files.GroupBy(facts => facts.File.Server).ToDictionary(group => group.Key, group => group.Any(facts => facts.File.FileSent));
            return Results.Ok(new
            {
                total = loaded.Files.Count, max = FileFilters.Max, maxConditions = FileFilter.MaxConditions,
                presets = FilePreset.Known.Select(preset => new
                {
                    preset.Key, hidden = saved.Hidden.Contains(preset.Key), count = Count(FileFilter.Parse(preset.Filter)!, preset.Area),
                    view = new { filter = JsonElement.Parse(preset.Filter), area = preset.Area, sort = preset.Sort, desc = preset.Desc },
                }),
                own = saved.Own.Select(Saved), shared = saved.Shared.Select(Saved), defaults = new DoubtLimits(),
                servers = loaded.Servers.Select(server => new
                {
                    server.InstanceId, server.Name, server.Importing, server.LowBelow, server.Limits, server.Libraries, server.PluginVersion, hasFiles = sent.ContainsKey(server.InstanceId), fileData = sent.GetValueOrDefault(server.InstanceId),
                    // Na ilu kontach opiera się „nikt nie obejrzał”.
                    linked = loaded.Accounts[server.InstanceId].Linked, reporting = loaded.Accounts[server.InstanceId].Reporting,
                }),
            });
        });

        // Wartości do wyboru w edytorze, z liczbą plików.
        files.MapGet("/values", async (ClaimsPrincipal user, FileList list, MovieSearch search, CancellationToken cancellationToken) =>
        {
            var loaded = await list.LoadAsync(RequestEndpoints.Managed(user), new HashSet<string>(), cancellationToken);
            // Te same nazwy co w filtrach katalogu.
            var genres = await search.GenreNamesAsync(cancellationToken);
            return Results.Ok(FileFilter.Count(loaded.Files).ToDictionary(field => field.Key, field => field.Value.OrderByDescending(value => value.Value).ThenBy(value => value.Key, StringComparer.Ordinal).Take(300)
                .Select(value => new { value = value.Key, name = field.Key == "genre" ? genres.GetValueOrDefault(value.Key) : null, count = value.Value })));
        });

        files.MapGet("", async Task<IResult> (HttpContext context, ClaimsPrincipal user, FileList list, CancellationToken cancellationToken) =>
        {
            if (Read(context.Request.Query, user, out var problem) is not { } query) return problem!;
            var loaded = await list.LoadAsync(RequestEndpoints.Managed(user), Needs(query, [.. context.Request.Query["column"].OfType<string>()]), cancellationToken);
            var items = await list.FindAsync(loaded, query, cancellationToken);
            FileItem[] page = [.. items.Skip((query.Page - 1) * FileList.PageSize).Take(FileList.PageSize)];
            var twins = await TwinsAsync(list, page.Where(item => !item.IsSeries).SelectMany(item => item.Files), query, cancellationToken);
            var covers = await list.CoversAsync(page.Select(item => item.First.File.Media), cancellationToken);
            return Results.Ok(new
            {
                total = items.Count, page = query.Page, pageSize = FileList.PageSize, skipped = query.Skipped, files = items.Sum(item => item.Files.Length), bytes = items.Sum(item => item.Files.Sum(facts => facts.File.Size ?? 0)),
                rows = page.Select(item => new
                {
                    instanceId = item.First.File.Server, mediaId = item.First.File.Media, type = item.IsSeries ? "series" : "movie", title = item.Title, year = item.First.Title.Year, coverUrl = covers.GetValueOrDefault(item.First.File.Media),
                    file = item.IsSeries ? null : File(item.First, loaded, query.Area, twins),
                    series = !item.IsSeries ? null : new
                    {
                        files = item.Files.Length, size = Sum(item.Files, file => file.Size), duration = Sum(item.Files, file => file.Duration), qualities = item.Files.Select(facts => facts.File.Quality).OfType<string>().Distinct(),
                        sure = item.Files.Count(facts => facts.Doubts is [{ Sure: true }, ..]), check = item.Files.Count(facts => facts.Doubts is [{ Sure: false }, ..]),
                        skip = loaded.Skips.OfTitle(item.First.File, query.Area) ? "title" : null, watched = item.First.Watched,
                        seasons = item.Files.GroupBy(facts => facts.File.Season).Select(season => new { season = season.Key, files = season.Count(), size = Sum(season, file => file.Size), skipped = loaded.Skips.OfSeason(season.First().File, query.Area) }),
                    },
                }),
            });
        });

        // Odcinki jednego sezonu, po rozwinięciu.
        files.MapGet("/season/{instanceId:guid}/{mediaId:guid}", async Task<IResult> (Guid instanceId, Guid mediaId, int? season, HttpContext context, ClaimsPrincipal user, FileList list, CancellationToken cancellationToken) =>
        {
            if (Read(context.Request.Query, user, out var problem) is not { } query) return problem!;
            if (!user.Manages(instanceId)) return NotFound;
            var loaded = await list.LoadAsync([instanceId], Needs(query, [.. context.Request.Query["column"].OfType<string>()]), cancellationToken, mediaId);
            var found = (await list.FindAsync(loaded, query, cancellationToken)).SelectMany(item => item.Files).Where(facts => facts.File.IsEpisode && facts.File.Season == season).Take(1000).ToList();
            var twins = await TwinsAsync(list, found, query, cancellationToken);
            return Results.Ok(found.Select(facts => File(facts, loaded, query.Area, twins)));
        });

        files.MapGet("/export", async Task<IResult> (HttpContext context, ClaimsPrincipal user, FileList list, CancellationToken cancellationToken) =>
        {
            if (Read(context.Request.Query, user, out var problem) is not { } query) return problem!;
            string[] columns = [.. context.Request.Query["column"].OfType<string>()];
            if (columns.Any(column => !FileList.Columns.ContainsKey(column))) return Invalid;
            // Arkusz krąży bez ekranu, więc sam musi mówić, na czym opiera się „nikt”.
            if (query.Filter.Conditions.Any(condition => condition.Field == "watched") && !columns.Contains("watched")) columns = [.. columns, "watched"];
            var loaded = await list.LoadAsync(RequestEndpoints.Managed(user), Needs(query, columns), cancellationToken);
            var items = await list.FindAsync(loaded, query, cancellationToken);
            return Results.File(FileExport.Write(query.Lang == "pl", loaded, items, columns), "text/csv; charset=utf-8", $"filmodex-pliki-{DateTime.UtcNow:yyyy-MM-dd}.csv");
        });

        files.MapPut("/skips", async Task<IResult> (FileSkipRequest request, ClaimsPrincipal user, FileList list, CancellationToken cancellationToken) =>
        {
            if (!FilePreset.Areas.Contains(request.Area) || request.File is not { Length: 32 }) return Invalid;
            return user.Manages(request.InstanceId) && await list.SkipAsync(request.InstanceId, request.MediaId, request.File, request.Area!, request.Skipped, cancellationToken) ? Results.NoContent() : NotFound;
        });

        files.MapPut("/limits/{instanceId:guid}", async Task<IResult> (Guid instanceId, DoubtLimits limits, ClaimsPrincipal user, TidyService tidy, CancellationToken cancellationToken) =>
        {
            if (!limits.IsValid) return new ApiError(400, "invalid_limits", "Próg jest poza dozwolonym zakresem.");
            return user.Manages(instanceId) && await tidy.SetLimitsAsync(instanceId, limits, cancellationToken) ? Results.NoContent() : NotFound;
        });

        files.MapPost("/filters", (FileFilterRequest request, ClaimsPrincipal user, FileFilters filters, CancellationToken cancellationToken) => SaveAsync(null, request, user, filters, cancellationToken));
        files.MapPut("/filters/{filterId:guid}", (Guid filterId, FileFilterRequest request, ClaimsPrincipal user, FileFilters filters, CancellationToken cancellationToken) => SaveAsync(filterId, request, user, filters, cancellationToken));
        files.MapDelete("/filters/{filterId:guid}", async (Guid filterId, ClaimsPrincipal user, FileFilters filters, CancellationToken cancellationToken) =>
        {
            await filters.DeleteAsync(user.Id(), filterId, cancellationToken);
            return Results.NoContent();
        });
        files.MapPut("/filters/order", async Task<IResult> (Guid[] ids, ClaimsPrincipal user, FileFilters filters, CancellationToken cancellationToken) =>
        {
            if (ids.Length > FileFilters.Max || ids.Distinct().Count() != ids.Length) return Invalid;
            await filters.OrderAsync(user.Id(), ids, cancellationToken);
            return Results.NoContent();
        });
        files.MapPut("/presets", async Task<IResult> (HidePresetRequest request, ClaimsPrincipal user, FileFilters filters, CancellationToken cancellationToken) =>
        {
            if (FilePreset.Known.All(preset => preset.Key != request.Preset)) return Invalid;
            await filters.HideAsync(user.Id(), request.Preset!, request.Hidden, cancellationToken);
            return Results.NoContent();
        });
    }

    private static ApiError Invalid => new(400, "invalid_filter", "Nieznany filtr.");
    private static ApiError Forbidden => new(403, "forbidden", "Filtr dotyczy serwera, którym nie zarządzasz.");
    private static ApiError NotFound => new(404, "not_found", "Nie ma takiego serwera lub pliku.");

    /// <summary>Pola, które kosztują dodatkowe zapytanie, więc czytamy je tylko wtedy, gdy filtr, sortowanie albo kolumna ich używa.</summary>
    private static HashSet<string> Needs(params FileFilter?[] filters) => [.. filters.SelectMany(filter => filter?.Conditions ?? []).Select(condition => condition.Field)];
    private static HashSet<string> Needs(FileQuery query, params string[] columns) => [.. Needs(query.Filter), query.Sort, .. columns];
    private static string Area(string? area) => FilePreset.Areas.Contains(area) ? area! : "other";

    private static FileQuery? Read(IQueryCollection query, ClaimsPrincipal user, out ApiError? problem)
    {
        string? One(string name) => query[name].LastOrDefault() is { Length: > 0 } value ? value : null;
        problem = Invalid;
        if (FileFilter.Parse(One("filter")) is not { } filter || !FileList.Columns.ContainsKey(One("sort") ?? "title") || One("area") is { } area && !FilePreset.Areas.Contains(area)) return null;
        // Cudzy i nieistniejący serwer dają tę samą odpowiedź.
        problem = Forbidden;
        if (!user.IsMainAdmin() && !filter.Servers.All(user.Manages)) return null;
        problem = null;
        return new FileQuery(user.Id(), filter, Area(One("area")), One("skipped") == "true", One("sort") ?? "title", One("desc") == "true", One("lang") == "en" ? "en" : "pl", int.TryParse(One("page"), NumberStyles.None, CultureInfo.InvariantCulture, out var page) ? Math.Clamp(page, 1, 100_000) : 1);
    }

    private static async Task<IResult> SaveAsync(Guid? id, FileFilterRequest request, ClaimsPrincipal user, FileFilters filters, CancellationToken cancellationToken)
    {
        if (request.Name?.Trim() is not { Length: > 0 and <= 60 } name) return new ApiError(400, "invalid_name", "Podaj nazwę, najwyżej 60 znaków.");
        if (request.View is not { } view || view.Filter.ValueKind != JsonValueKind.Object || view.Filter.GetRawText().Length > FileFilter.MaxLength || FileFilter.Parse(view.Filter) is not { } filter || !FilePreset.Areas.Contains(view.Area)
            || !FileList.Columns.ContainsKey(view.Sort ?? "title") || view.Columns is { } columns && (columns.Length > FileList.Columns.Count || !columns.All(FileList.Columns.ContainsKey))) return Invalid;
        if (!user.IsMainAdmin() && (request.Shared || !filter.Servers.All(user.Manages))) return Forbidden;
        // Udostępniony filtr z wybranym serwerem zdradzałby jego identyfikator, a innym i tak nic by nie pokazał.
        if (request.Shared && filter.Servers.Any()) return new ApiError(400, "shared_with_server", "Filtra z wybranym serwerem lub biblioteką nie da się udostępnić.");
        var (outcome, saved) = await filters.SaveAsync(user.Id(), id, name, view, request.Shared, cancellationToken);
        return outcome switch
        {
            FileFilters.Outcome.Saved => Results.Ok(new { id = saved }),
            FileFilters.Outcome.Taken => new ApiError(409, "name_taken", "Masz już filtr o tej nazwie."),
            FileFilters.Outcome.Full => new ApiError(409, "filters_full", "Zapisanych filtrów jest już 50."),
            _ => new ApiError(404, "not_found", "Nie ma takiego filtra."),
        };
    }

    private static long? Sum(IEnumerable<FileFacts> files, Func<TidyFile, long?> value)
    {
        var known = files.Select(facts => value(facts.File)).Where(one => one is not null).ToList();
        return known.Count == 0 ? null : known.Sum();
    }

    /// <summary>Tytuły drugich plików z pary o tym samym rozmiarze i długości.</summary>
    private static Task<Dictionary<Guid, (string Title, long Place)>> TwinsAsync(FileList list, IEnumerable<FileFacts> files, FileQuery query, CancellationToken cancellationToken) =>
        list.NamesAsync(files.SelectMany(facts => facts.Doubts).Select(doubt => doubt.Twin?.Media).OfType<Guid>(), query.Viewer, query.Lang, cancellationToken);

    private static object File(FileFacts facts, FileList.Loaded loaded, string area, Dictionary<Guid, (string Title, long Place)> twins)
    {
        var file = facts.File;
        return new
        {
            mark = FileList.Mark(file.CopyId), libraryId = file.Library, season = file.Season, number = file.Number, numberEnd = file.Last > file.Number ? file.Last : (int?)null, airDate = file.Date, name = file.Title,
            width = file.Width, height = file.Height, quality = file.Quality, range = file.Range, videoCodec = file.Codec, audio = file.Audio, audioUnnamed = file.AudioUnnamed, audioCount = file.AudioCount, isRead = file.IsRead || file.HasData,
            subtitles = file.Subtitles, subtitlesUnnamed = file.SubtitlesUnnamed, subtitleCount = file.SubtitleCount, channels = file.Channels > 0 ? file.Channels : (int?)null, size = file.Size, duration = file.Duration,
            bitrate = file.Rate, perMinute = file.PerMinute, container = file.Container, frameRate = file.FrameRate, bitDepth = file.BitDepth, added = file.AddedAt, copies = facts.Copies, watched = facts.Watched, skip = loaded.Skips.Of(file, area),
            doubts = facts.Doubts.Select(doubt => new
            {
                doubt.Reason, doubt.Sure, doubt.Value, doubt.Other, doubt.Basis,
                twin = doubt.Twin is { } twin && twins.TryGetValue(twin.Media, out var name) ? new { mediaId = twin.Media, title = name.Title, season = twin.Season, number = twin.Number } : null,
            }),
        };
    }
}
