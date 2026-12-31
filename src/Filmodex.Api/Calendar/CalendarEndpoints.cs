using System.Security.Claims;
using System.Text;
using Filmodex.Api.Accounts;
using Filmodex.Api.Adaptations;
using Filmodex.Api.Http;
using Filmodex.Api.Movies;
using Filmodex.Api.Personal;
using Filmodex.Data;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace Filmodex.Api.Calendar;

/// <param name="WorkItem">Tytuł spoza katalogu, z kolekcji „na podstawie”. Śledzenie dodaje go do katalogu.</param>
/// <param name="Kinds">Null: domyślny wybór tej osoby. To samo dotyczy następnych pól.</param>
public sealed record TrackRequest(Guid? MediaId, int? CollectionId, int Season, string[]? Kinds, bool? Server, bool? Whole, bool? Subscribed = null, int? WorkItem = null);
public sealed record TrackDefaultsRequest(string[]? Kinds, bool Server, bool Whole, bool Subscribed = false);

/// <summary>Kalendarz premier, śledzenie i prywatny adres kalendarza.</summary>
public static class CalendarEndpoints
{
    /// <summary>Miesiąc z pełnymi tygodniami to 42 dni.</summary>
    private const int MaxDays = 62;

    public static void MapCalendar(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/calendar", MonthAsync);
        app.MapGet("/api/calendar/feed/{file}", FeedAsync).AllowAnonymous();

        var tracking = app.MapGroup("/api/tracking");
        tracking.MapGet("", ListAsync);
        // Tytuł jest w treści, a nie w adresie. Dlatego odczyt to też POST.
        tracking.MapPost("/of", async (TrackRequest request, ClaimsPrincipal user, Tracking all, CancellationToken cancellationToken) =>
        {
            var own = await all.ListAsync(user.Id(), request.MediaId, cancellationToken);
            if (request.WorkItem is not null) own = [];
            else if (request.MediaId is null) own = [.. own.Where(track => track.CollectionId == request.CollectionId)];
            return new
            {
                tracks = own.Select(track => new { season = track.Season, choice = track.Choice }),
                // Śledzona jest kolekcja, do której należy ten film.
                byCollection = request.MediaId is { } mediaId && own.Count == 0 && (await all.TrackedAsync(user.Id(), cancellationToken)).Titles.Contains(mediaId),
                worth = request.MediaId is { } series && own.Count == 0 && (await all.WorthAsync(user.Id(), cancellationToken)).Contains(series),
                defaults = await all.DefaultsAsync(user.Id(), cancellationToken),
            };
        });
        tracking.MapPut("", SaveAsync);
        tracking.MapPost("/stop", async (TrackRequest request, ClaimsPrincipal user, Tracking all, CancellationToken cancellationToken) =>
        {
            await all.StopAsync(user.Id(), request.MediaId, request.Season, request.CollectionId, cancellationToken);
            return Results.NoContent();
        });
        tracking.MapPut("/defaults", async Task<IResult> (TrackDefaultsRequest request, ClaimsPrincipal user, Tracking all, CancellationToken cancellationToken) =>
        {
            if (request.Kinds is null || request.Kinds.Except([.. Tracking.FilmKinds, .. Tracking.SeriesKinds]).Any()) return Wrong("kinds");
            await all.SaveDefaultsAsync(user.Id(), new TrackChoice([.. request.Kinds.Distinct()], request.Server, request.Whole, request.Subscribed), cancellationToken);
            return Results.NoContent();
        });
        // Adres widać tylko w tej odpowiedzi. W bazie zostaje skrót.
        tracking.MapPost("/link", async (ClaimsPrincipal user, Tracking all, PublicUrl url, CancellationToken cancellationToken) =>
            new { url = $"{url.Value}/api/calendar/feed/{await all.NewLinkAsync(user.Id(), cancellationToken)}.ics" });
        tracking.MapDelete("/link", async (ClaimsPrincipal user, Tracking all, CancellationToken cancellationToken) =>
        {
            await all.RevokeLinkAsync(user.Id(), cancellationToken);
            return Results.NoContent();
        });
    }

    private static ApiError Wrong(string field) => new(422, "invalid_data", $"Nieprawidłowa wartość pola „{field}”.", field);

    private static async Task<IResult> MonthAsync(ClaimsPrincipal user, PremiereDates dates, Tracking tracking, Subscriptions subscriptions, CancellationToken cancellationToken, [FromQuery(Name = "from")] DateOnly? first = null, [FromQuery(Name = "to")] DateOnly? last = null, string? lang = null)
    {
        if (first is not { } from || last is not { } to || from.Year is < 1800 or > 2200 || to < from || to.DayNumber - from.DayNumber > MaxDays) return Wrong("from");
        var viewer = user.Id();
        // Śledzone idą przodem, bo filtr „Tylko śledzone” działa na tym, co tu zostanie.
        var tracked = await tracking.TrackedAsync(viewer, cancellationToken);
        var (searching, undated, today, place, own) = (dates.EntriesAsync(viewer, from, to, tracked, false, cancellationToken), dates.UndatedAsync(from.AddDays(10).Year, cancellationToken),
            tracking.TodayAsync(viewer, cancellationToken), dates.PlacesAsync(cancellationToken), subscriptions.OwnAsync(viewer, cancellationToken));
        await Task.WhenAll(searching, undated, today, place, own);
        var (shown, someday) = (await searching, await undated);
        var titles = await dates.TitlesAsync(viewer, [.. shown.Select(entry => entry.MediaId).Concat(someday.Select(entry => entry.MediaId)).Distinct()], lang, cancellationToken);
        return Results.Ok(new
        {
            today = await today,
            // Kraje, których premiery wybrał administrator. Pusta lista „missing” przy wpisie znaczy, że każdy ma datę.
            countries = (await place).Countries,
            subscriptions = (await own).Any,
            // Bez TMDB zostają tylko odcinki z TVDB i zapowiedzi z portalu.
            tmdb = (await place).Enabled,
            entries = shown.Select(entry => new
            {
                entry.MediaId, entry.Role, entry.Kinds, entry.Places, entry.Missing, entry.Season, entry.Day, entry.First, entry.Last, entry.Count, entry.Here, entry.Source, entry.Services, entry.Subscribed, entry.WorldOnly, tracked = tracked.Covers(entry),
            }),
            more = shown.Count == PremiereDates.MaxEntries,
            undated = someday.Select(entry => new { entry.MediaId, entry.Kind, entry.Month, entry.Year, entry.Source, tracked = tracked.Titles.Contains(entry.MediaId) }),
            titles = titles.Values,
        });
    }

    private static async Task<IResult> SaveAsync(
        TrackRequest request, ClaimsPrincipal user, Tracking tracking, Works works, [FromKeyedServices(DbRole.Search)] NpgsqlDataSource database, CancellationToken cancellationToken)
    {
        if (request.WorkItem is { } item && request is { MediaId: null, CollectionId: null })
        {
            // Zły wybór ma być odrzucony, zanim tytuł trafi do katalogu.
            if (request.Season != 0 || request.Kinds?.Except([.. Tracking.FilmKinds, .. Tracking.SeriesKinds]).Any() == true) return Wrong("kinds");
            var (added, error) = await works.AddAsync(user.Id(), item, cancellationToken);
            if (error is not null) return error;
            request = request with { MediaId = added };
        }

        if (request.MediaId is null == request.CollectionId is null) return Wrong("mediaId");
        var type = request.MediaId is { } mediaId
            ? (await database.QueryAsync("SELECT type FROM catalog.media WHERE media_id = $1 AND hidden_at IS NULL", row => row.GetString(0), cancellationToken, mediaId)).FirstOrDefault()
            : (await database.QueryAsync("SELECT 'movie' FROM catalog.collections WHERE collection_id = $1 LIMIT 1", row => row.GetString(0), cancellationToken, request.CollectionId)).FirstOrDefault();
        if (type is null) return new ApiError(404, "not_found", "Nie ma takiego tytułu.");
        if (request.Season is < 0 or > 10_000 || request.Season > 0 && type != "series") return Wrong("season");
        var allowed = type == "series" ? Tracking.SeriesKinds : Tracking.FilmKinds;
        if (request.Kinds is not null && request.Kinds.Except(allowed).Any()) return Wrong("kinds");

        var usual = await tracking.DefaultsAsync(user.Id(), cancellationToken);
        var choice = new TrackChoice([.. (request.Kinds ?? usual.Kinds).Intersect(allowed)], request.Server ?? usual.Server, type == "series" && (request.Whole ?? usual.Whole), request.Subscribed ?? usual.Subscribed);
        // Śledzenie, które o niczym nie powie, nie ma sensu. Gdy ktoś tak ustawił domyślne, jedno kliknięcie włącza wszystko.
        if (choice is { Kinds: [], Server: false, Subscribed: false })
        {
            if (request.Kinds is not null || request.Server is not null || request.Subscribed is not null) return new ApiError(422, "nothing_to_track", "Wybierz przynajmniej jedną rzecz do śledzenia.", "kinds");
            choice = choice with { Kinds = allowed, Server = true };
        }

        return await tracking.SaveAsync(user.Id(), new Track(request.MediaId, request.Season, request.CollectionId, choice), cancellationToken)
            ? Results.NoContent() : new ApiError(409, "too_many_tracks", "Lista śledzonych jest pełna.");
    }

    private static async Task<object> ListAsync(
        ClaimsPrincipal user, Tracking tracking, PremiereDates dates, PublicUrl url, [FromKeyedServices(DbRole.Search)] NpgsqlDataSource database, CancellationToken cancellationToken, string? lang = null)
    {
        var viewer = user.Id();
        var (own, tracked, worth, today) = (await tracking.ListAsync(viewer, null, cancellationToken), await tracking.TrackedAsync(viewer, cancellationToken), await tracking.WorthAsync(viewer, cancellationToken), await tracking.TodayAsync(viewer, cancellationToken));
        var naming = dates.TitlesAsync(viewer, [.. tracked.Titles.Union(worth)], lang, cancellationToken);
        var next = await dates.NextAsync(tracked.Titles, today, cancellationToken);
        var titles = await naming;
        int[] collections = [.. own.Select(track => track.CollectionId).OfType<int>()];
        var names = collections.Length == 0 ? [] : (await database.QueryAsync(
            "SELECT c.collection_id, coalesce(max(CASE WHEN $2 = 'en' THEN n.name_en ELSE n.name_pl END), min(c.name)) FROM catalog.collections c LEFT JOIN catalog.collection_names n USING (collection_id) WHERE c.collection_id = ANY ($1) GROUP BY 1",
            row => (row.GetInt32(0), row.GetString(1)), cancellationToken, collections, lang ?? "")).ToDictionary();

        var rows = own.Select(track =>
        {
            Guid[] parts = track.CollectionId is { } collection ? tracked.PartsOf(collection) : [track.MediaId!.Value];
            var date = parts.Where(titles.ContainsKey).SelectMany(part => next.Dated[part]).Where(entry => (track.Season == 0 || entry.Season == track.Season) && Tracked.Wants(track.Choice.Kinds, entry.Kind)).MinBy(entry => entry.Day);
            var someday = date is null ? parts.Where(titles.ContainsKey).SelectMany(part => next.Undated[part]).FirstOrDefault() : null;
            return new
            {
                track.MediaId, track.Season, track.CollectionId, track.Choice,
                // Null, gdy tytuł jest ukryty. Śledzenie zostaje i wróci razem z nim.
                title = track.MediaId is { } id ? titles.GetValueOrDefault(id) : null,
                name = track.CollectionId is { } named ? names.TryGetValue(named, out var known) ? Collections.ShortName(known) : null : null,
                next = date is null ? null : new { date.Day, date.Kind, date.Country, date.Season, date.First, date.Last, date.Count, date.Source, title = track.CollectionId is null ? null : titles[date.MediaId].Title },
                someday = someday is null ? null : new { someday.Year, someday.Month },
            };
        });
        return new
        {
            today,
            tracks = rows.OrderBy(row => row.next is null).ThenBy(row => row.next?.Day).ThenBy(row => row.title?.Title ?? row.name),
            worth = worth.Where(titles.ContainsKey).Select(id => titles[id]),
            defaults = await tracking.DefaultsAsync(viewer, cancellationToken),
            link = await tracking.LinkSinceAsync(viewer, cancellationToken) is { } since ? new { since } : null,
            // Bez adresu https portal jest tylko w tej sieci, więc kalendarz w internecie go nie odczyta.
            isLocal = !url.Value.StartsWith("https://", StringComparison.Ordinal),
        };
    }

    private static async Task<IResult> FeedAsync(string file, Tracking tracking, PremiereDates dates, PublicUrl url, IConfiguration configuration, TimeProvider time, CancellationToken cancellationToken)
    {
        if (await tracking.OwnerAsync(file.EndsWith(".ics", StringComparison.Ordinal) ? file[..^4] : file, cancellationToken) is not { } owner) return new ApiError(404, "not_found", "Ten adres już nie działa.");
        var (tracked, today) = (await tracking.TrackedAsync(owner.UserId, cancellationToken), await tracking.TodayAsync(owner.UserId, cancellationToken));
        // Miesiąc wstecz, żeby wpis nie znikał z telefonu zaraz po premierze.
        var entries = tracked.Titles.Length == 0 ? [] : (await dates.BetweenAsync(owner.UserId, today.AddDays(-31), today.AddYears(3), tracked.Titles, cancellationToken)).Where(tracked.Covers).ToList();
        var titles = await dates.TitlesAsync(owner.UserId, [.. entries.Select(entry => entry.MediaId).Distinct()], owner.Language, cancellationToken);
        return Results.Text(CalendarFeed.Write(configuration["App:Name"] ?? "", entries, titles, owner.Language != "en", url.Value, time.GetUtcNow().UtcDateTime), "text/calendar", Encoding.UTF8);
    }
}
