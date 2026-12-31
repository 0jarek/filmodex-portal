using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Requests;

namespace Filmodex.Api.Tidy;

/// <param name="Season">Null: cały tytuł.</param>
public sealed record SkipRequest(Guid InstanceId, Guid MediaId, string? Area, int? Season, bool Skipped);

public sealed record LowBelowRequest(int LowBelow);

/// <summary>Braki w serialach i porządki. Administrator serwera widzi swoje serwery, a główny administrator wszystkie.</summary>
public static class TidyEndpoints
{
    public static void MapTidy(this IEndpointRouteBuilder app)
    {
        var tidy = app.MapGroup("/api/admin/tidy").RequireAuthorization(SessionAuthentication.ManageInstances);
        tidy.MapGet("", async Task<IResult> (HttpContext context, ClaimsPrincipal user, TidyService service, CancellationToken cancellationToken) =>
        {
            if (Read(context.Request.Query, user) is not { } filter) return Invalid;
            var (servers, counts, extraBytes, rows) = await service.ReadAsync(filter, cancellationToken);
            var page = await service.CoversAsync([.. rows.Skip((filter.Page - 1) * TidyService.PageSize).Take(TidyService.PageSize)], cancellationToken);
            // Film ma najwyżej kilka plików, więc są od razu. Odcinki serialu przychodzą po rozwinięciu.
            var tracks = await service.TracksAsync(page.Where(row => !row.IsSeries).SelectMany(row => row.Groups ?? []).SelectMany(group => group.Files).Select(file => file.File), cancellationToken);
            return Results.Ok(new
            {
                // Ekran nie pomyli wierszy poprzedniego działu z nowym.
                area = filter.Area, skipped = filter.Skipped, servers, counts, extraBytes, total = rows.Count, page = filter.Page, pageSize = TidyService.PageSize,
                rows = page.Select(row => new
                {
                    instanceId = row.Server, mediaId = row.Media, type = row.IsSeries ? "series" : "movie", title = row.Title, year = row.Year, coverUrl = row.Cover, count = row.Count,
                    bytes = row.Bytes, gaps = row.Gaps, skippedSeasons = row.SkippedSeasons,
                    duplicates = row.Groups is null ? null : new
                    {
                        episodes = row.Groups.Length, files = row.Groups.Sum(group => group.Files.Length),
                        seasons = row.Groups.Select(group => group.Season).Distinct(), groups = row.IsSeries ? null : row.Groups.Select(group => Group(group, tracks)),
                    },
                }),
            });
        });
        tidy.MapGet("/duplicates/{instanceId:guid}/{mediaId:guid}", async Task<IResult> (Guid instanceId, Guid mediaId, ClaimsPrincipal user, TidyService service, CancellationToken cancellationToken) =>
        {
            if (!user.Manages(instanceId)) return NotFound;
            var groups = await service.GroupsAsync(instanceId, mediaId, cancellationToken);
            var tracks = await service.TracksAsync(groups.SelectMany(group => group.Files).Select(file => file.File), cancellationToken);
            return Results.Ok(groups.Select(group => Group(group, tracks)));
        });
        tidy.MapGet("/export", async Task<IResult> (HttpContext context, ClaimsPrincipal user, TidyService service, CancellationToken cancellationToken) =>
        {
            if (Read(context.Request.Query, user) is not { } filter) return Invalid;
            var result = await service.ReadAsync(filter, cancellationToken);
            return Results.File(TidyExport.Write(filter, result), "text/csv; charset=utf-8", $"filmodex-{filter.Area}-{DateTime.UtcNow:yyyy-MM-dd}.csv");
        });
        tidy.MapPut("/skips", async Task<IResult> (SkipRequest request, ClaimsPrincipal user, TidyService service, CancellationToken cancellationToken) =>
        {
            if (!TidyService.Areas.Contains(request.Area) && !FilePreset.Areas.Contains(request.Area) || request.Season is < 0 or > 9999) return Invalid;
            return user.Manages(request.InstanceId) && await service.SkipAsync(request.InstanceId, request.MediaId, request.Area!, request.Season, request.Skipped, cancellationToken) ? Results.NoContent() : NotFound;
        });
        tidy.MapPut("/settings/{instanceId:guid}", async Task<IResult> (Guid instanceId, LowBelowRequest request, ClaimsPrincipal user, TidyService service, CancellationToken cancellationToken) =>
        {
            if (request.LowBelow is not (720 or 1080 or 1440 or 2160)) return Invalid;
            return user.Manages(instanceId) && await service.SetLowBelowAsync(instanceId, request.LowBelow, cancellationToken) ? Results.NoContent() : NotFound;
        });
    }

    private static ApiError Invalid => new(400, "invalid_filter", "Nieznany filtr.");
    private static ApiError NotFound => new(404, "not_found", "Nie ma takiego serwera lub tytułu.");

    private static TidyFilter? Read(IQueryCollection query, ClaimsPrincipal user)
    {
        string? One(string name) => query[name].LastOrDefault() is { Length: > 0 } value ? value : null;
        var (area, kind, sort) = (One("area") ?? "gaps", One("kind"), One("sort") ?? "title");
        if (!TidyService.Kinds.TryGetValue(area, out var kinds) || kind is not null && !kinds.Contains(kind) || sort is not ("title" or "count" or "newest" or "size")) return null;
        Guid? server = null, library = null;
        if (One("server") is { } one) if (Guid.TryParse(one, out var id)) server = id; else return null;
        if (One("library") is { } two) if (Guid.TryParse(two, out var id)) library = id; else return null;
        // Cudzy serwer wygląda tak samo jak pusty.
        return new TidyFilter(user.Id(), RequestEndpoints.Managed(user), area, server, library, kind, sort, One("skipped") == "true", One("specials") == "true", One("lang") == "en" ? "en" : "pl",
            int.TryParse(One("page"), out var page) ? Math.Clamp(page, 1, 100_000) : 1);
    }

    private static object Group(DuplicateGroup group, Dictionary<(Guid, string), (System.Text.Json.JsonElement Audio, System.Text.Json.JsonElement Subtitles, int? Width, int? Height)> tracks) => new
    {
        season = group.Season, number = group.From, numberEnd = group.To > group.From ? group.To : null, airDate = group.Date, title = group.Title, reasons = group.Reasons,
        files = group.Files.Select(ranked =>
        {
            var file = ranked.File;
            var found = tracks.GetValueOrDefault((file.Server, file.CopyId));
            return new
            {
                role = ranked.Role, differences = ranked.Differences, libraryId = file.Library, number = file.Number, numberEnd = file.Last > file.Number ? file.Last : (int?)null,
                width = found.Width, height = found.Height, videoRange = file.Range, videoCodec = file.Codec, edition = file.Edition, runtimeMinutes = file.Runtime, size = file.Size,
                audio = found.Audio.ValueKind == System.Text.Json.JsonValueKind.Array ? found.Audio : (object)Array.Empty<object>(), subtitles = found.Subtitles.ValueKind == System.Text.Json.JsonValueKind.Array ? found.Subtitles : (object)Array.Empty<object>(),
            };
        }),
    };
}
