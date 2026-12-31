using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Movies;
using Filmodex.Api.Personal;
using Filmodex.Api.Requests;

namespace Filmodex.Api.Lists;

/// <param name="MediaId">Tytuł, od którego zaczyna się nowa lista.</param>
public sealed record NewListRequest(string? Name, string? Description, string? Visibility, Guid? MediaId);
public sealed record ListChange(Guid ListId, string? Name, string? Description, string? Visibility);
/// <param name="Moderating">Moderator otwiera listę ze zgłoszeń.</param>
public sealed record ListRequest(Guid ListId, bool Moderating);
public sealed record ListTitleRequest(Guid MediaId);
public sealed record ListedRequest(Guid ListId, Guid MediaId, bool Listed);
public sealed record ListNoteRequest(Guid ListId, Guid MediaId, string? Note);
public sealed record ListMoveRequest(Guid ListId, Guid MediaId, int Place);
public sealed record KeepListRequest(Guid ListId, bool Saved);
public sealed record ListReportRequest(Guid ListId, string? Reason);
/// <param name="Hide">list, text albo null.</param>
public sealed record ListDecision(Guid ListId, string? Hide, string? Reason);

/// <summary>
/// Własne i cudze listy. Numer listy i tytułu jest zawsze w treści żądania, także przy odczycie, żeby nie trafił do logów WWW.
/// Zmian nie ma w dzienniku, bo lista jest prywatna, dopóki autor nie zdecyduje inaczej. Dziennik zna tylko decyzje moderatorów, bez treści.
/// </summary>
public static class ListEndpoints
{
    private static readonly string[] Reasons = ["offensive", "personal", "spam", "other"];

    public static void MapLists(this IEndpointRouteBuilder app)
    {
        var lists = app.MapGroup("/api/lists");
        lists.MapGet("", async (ClaimsPrincipal user, UserLists all, CancellationToken cancellationToken) =>
        {
            var (own, saved) = await all.MenuAsync(user.Id(), cancellationToken);
            return new { own, saved, limits = new { lists = UserLists.MaxLists, titles = UserLists.MaxTitles, name = UserLists.MaxName, description = UserLists.MaxDescription, note = UserLists.MaxNote } };
        });
        lists.MapGet("/browse", async Task<IResult> (ClaimsPrincipal user, UserLists all, CancellationToken cancellationToken, string? q = null, string? sort = null, int page = 1) =>
        {
            if (q?.Length > 100) return Invalid("q");
            if (sort is not (null or "" or "newest" or "saved")) return Invalid("sort");
            page = Math.Clamp(page, 1, 100_000);
            var (total, found) = await all.BrowseAsync(user.Id(), q, sort == "saved", page, cancellationToken);
            return Results.Ok(new { total, page, pageSize = UserLists.PageSize, lists = found });
        });
        lists.MapPost("", async Task<IResult> (NewListRequest request, ClaimsPrincipal user, UserLists all, MovieSearch search, CancellationToken cancellationToken) =>
        {
            if (Read(request.Name, request.Description, request.Visibility ?? "me", out var name, out var description) is { } wrong) return wrong;
            if (request.MediaId is { } first && !await search.ExistsAsync(first, cancellationToken)) return NoTitle;
            var (listId, error) = await all.CreateAsync(user.Id(), name, description, request.Visibility ?? "me", request.MediaId is { } title ? [title] : [], cancellationToken);
            return error is null ? Results.Ok(new { listId }) : error;
        });
        lists.MapPut("", async Task<IResult> (ListChange request, ClaimsPrincipal user, UserLists all, CancellationToken cancellationToken) =>
            Read(request.Name, request.Description, request.Visibility, out var name, out var description) ?? Reply(await all.SaveAsync(user.Id(), request.ListId, name, description, request.Visibility!, cancellationToken)));
        lists.MapPost("/delete", async (ListRequest request, ClaimsPrincipal user, UserLists all, CancellationToken cancellationToken) => Reply(await all.DeleteAsync(user.Id(), request.ListId, cancellationToken)));
        lists.MapPost("/read", ReadAsync).AddEndpointFilter(MovieFilter.RefuseWrong);
        lists.MapPost("/filters", async Task<IResult> (ListRequest request, MovieFilter filter, ClaimsPrincipal user, UserLists all, MovieSearch search, CancellationToken cancellationToken) =>
            await OpenAsync(request, user, all, cancellationToken) is not { } list ? UserLists.NoList
                : Results.Ok(await search.OptionsAsync(user.Id(), filter, true, cancellationToken, [.. (await all.EntriesAsync(list, cancellationToken)).Select(entry => entry.MediaId)]))).AddEndpointFilter(MovieFilter.RefuseWrong);
        lists.MapPost("/of", async (ListTitleRequest request, ClaimsPrincipal user, UserLists all, CancellationToken cancellationToken) => new { lists = await all.OfTitleAsync(user.Id(), request.MediaId, cancellationToken) });
        lists.MapPut("/titles", async Task<IResult> (ListedRequest request, ClaimsPrincipal user, UserLists all, MovieSearch search, CancellationToken cancellationToken) =>
        {
            if (!request.Listed) return Reply(await all.TakeOutAsync(user.Id(), request.ListId, request.MediaId, cancellationToken));
            return await search.ExistsAsync(request.MediaId, cancellationToken) ? Reply(await all.AddAsync(user.Id(), request.ListId, request.MediaId, cancellationToken)) : NoTitle;
        });
        lists.MapPut("/note", async Task<IResult> (ListNoteRequest request, ClaimsPrincipal user, UserLists all, CancellationToken cancellationToken) =>
            Clean(request.Note, UserLists.MaxNote, false, out var note) ? Reply(await all.NoteAsync(user.Id(), request.ListId, request.MediaId, note, cancellationToken)) : Invalid("note"));
        lists.MapPut("/order", async Task<IResult> (ListMoveRequest request, ClaimsPrincipal user, UserLists all, CancellationToken cancellationToken) =>
            request.Place < 1 ? Invalid("place") : Reply(await all.MoveAsync(user.Id(), request.ListId, request.MediaId, request.Place, cancellationToken)));
        lists.MapPut("/saved", async (KeepListRequest request, ClaimsPrincipal user, UserLists all, CancellationToken cancellationToken) => Reply(await all.KeepAsync(user.Id(), request.ListId, request.Saved, cancellationToken)));
        lists.MapPost("/copy", async Task<IResult> (ListRequest request, ClaimsPrincipal user, UserLists all, CancellationToken cancellationToken, string? lang = null) =>
        {
            var (listId, error) = await all.CopyAsync(user.Id(), request.ListId, lang == "en" ? "Copied list" : "Skopiowana lista", cancellationToken);
            return error is null ? Results.Ok(new { listId }) : error;
        });
        lists.MapPost("/track", async Task<IResult> (ListRequest request, ClaimsPrincipal user, UserLists all, CancellationToken cancellationToken) =>
        {
            if (await all.FindAsync(user.Id(), request.ListId, false, cancellationToken) is not { } list) return UserLists.NoList;
            var (added, isFull) = await all.TrackAsync(user.Id(), await all.EntriesAsync(list, cancellationToken), cancellationToken);
            return Results.Ok(new { added, isFull });
        });
        lists.MapPost("/report", async Task<IResult> (ListReportRequest request, HttpContext context, ClaimsPrincipal user, UserLists all, RateLimiter limiter, CancellationToken cancellationToken) =>
        {
            if (!Reasons.Contains(request.Reason)) return Invalid("reason");
            if (await limiter.HitAsync($"list-report:{user.Id()}", 20, TimeSpan.FromDays(1), cancellationToken) is { } wait) return ApiError.TooManyRequests(context, wait);
            return Reply(await all.ReportAsync(user.Id(), request.ListId, request.Reason!, cancellationToken));
        });

        var moderation = app.MapGroup("/api/admin/lists").RequireAuthorization(SessionAuthentication.ModerateCatalog);
        moderation.MapGet("", async (ClaimsPrincipal user, UserLists all, CancellationToken cancellationToken) => new { lists = await all.QueueAsync(user.Id(), cancellationToken) });
        moderation.MapPut("", async Task<IResult> (ListDecision request, ClaimsPrincipal user, UserLists all, AuditLog audit, CancellationToken cancellationToken) =>
        {
            if (request.Hide is not (null or "list" or "text")) return Invalid("hide");
            if (!Clean(request.Reason, UserLists.MaxReason, false, out var reason) || request.Hide is not null && reason is null) return Invalid("reason");
            var (author, changed, error) = await all.DecideAsync(request.ListId, request.Hide, reason, cancellationToken);
            if (error is not null) return error;
            // Bez nazwy, treści i powodu.
            await audit.WriteAsync(user.Id(), request.Hide is not null ? "list_hidden" : changed ? "list_shown" : "list_kept", cancellationToken, author, details: request.Hide is null ? null : new { what = request.Hide });
            return Results.NoContent();
        });
    }

    private static readonly ApiError NoTitle = new(404, "not_found", "Nie ma takiego tytułu.");
    private static ApiError Invalid(string field) => new(422, "invalid_data", "Brak pola albo ma złą wartość.", field);
    private static IResult Reply(ApiError? error) => error is null ? Results.NoContent() : error;

    /// <summary>Moderator widzi listę ze zgłoszeń, a jeśli jej tam nie ma, to tyle samo co każdy.</summary>
    private static async Task<ListHead?> OpenAsync(ListRequest request, ClaimsPrincipal user, UserLists all, CancellationToken cancellationToken) =>
        (request.Moderating && user.CanModerate() ? await all.FindAsync(user.Id(), request.ListId, true, cancellationToken) : null) ?? await all.FindAsync(user.Id(), request.ListId, false, cancellationToken);

    /// <summary>Lista z tytułami w kolejności autora. Stan „obejrzane”, serwery i prośby dotyczą oglądającego, a o autorze nie mówią nic.</summary>
    private static async Task<IResult> ReadAsync(
        ListRequest request, MovieFilter filter, ClaimsPrincipal user, UserLists all, MovieSearch search, TileMarks marks, CancellationToken cancellationToken)
    {
        if (await OpenAsync(request, user, all, cancellationToken) is not { } list) return UserLists.NoList;
        var entries = (await all.EntriesAsync(list, cancellationToken)).ToDictionary(entry => entry.MediaId);
        var (total, movies) = await search.FindAsync(user.Id(), filter, [.. entries.Values.OrderBy(entry => entry.Place).Select(entry => entry.MediaId)], cancellationToken);
        var mine = await marks.ReadAsync(user.Id(), movies.Select(movie => movie.MediaId), RequestEndpoints.Managed(user), cancellationToken);
        return Results.Ok(new
        {
            list, total, page = filter.Page, pageSize = MovieSearch.PageSize,
            titles = movies.Select(movie => new { entries[movie.MediaId].Place, entries[movie.MediaId].Note, movie = MovieEndpoints.Tile(movie, mine) }),
        });
    }

    private static IResult? Read(string? typedName, string? typedDescription, string? visibility, out string name, out string? description)
    {
        name = "";
        description = null;
        if (visibility is not ("me" or "friends" or "everyone")) return Invalid("visibility");
        if (!Clean(typedName, UserLists.MaxName, false, out var clean) || clean is null) return new ApiError(422, "invalid_list_name", "Podaj nazwę, najwyżej 80 znaków.", "name");
        name = clean;
        return Clean(typedDescription, UserLists.MaxDescription, true, out description) ? null : new ApiError(422, "list_text_too_long", "Opis może mieć najwyżej 1000 znaków.", "description");
    }

    /// <summary>Pusty tekst to brak tekstu. Znaki sterujące znikają, a nowe wiersze zostają tylko w opisie. False: za długi.</summary>
    private static bool Clean(string? typed, int longest, bool lines, out string? clean)
    {
        var text = string.Concat((typed ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Select(one => one == '\n' && !lines ? ' ' : one).Where(one => one == '\n' || !char.IsControl(one))).Trim();
        clean = text.Length == 0 ? null : text;
        return text.Length <= longest;
    }
}
