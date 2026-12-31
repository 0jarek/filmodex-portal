using System.Globalization;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Filmodex.Api.Http;
using Filmodex.Data;
using Filmodex.Images;
using Filmodex.Pictures;
using Npgsql;

namespace Filmodex.Api.Accounts;

/// <param name="Ready">Nazwa obrazka z gotowej listy.</param>
/// <param name="Image">Gotowy adres data: z małym WebP. Obrazek nie ma własnego adresu w portalu, więc nie da się go zgadnąć, podać dalej ani znaleźć w logach.</param>
public sealed record Avatar(string? Ready, string? Image);

public sealed record AvatarRequest(string? Ready);
public sealed record AvatarVisibilityRequest(string? Visibility);
public sealed record AvatarsRequest(Guid[]? People);

/// <summary>
/// Avatary. Kto czyj widzi, decyduje funkcja user_data.visible_avatars, także dla administratorów. Osoby, której avatara nie wolno zobaczyć,
/// osoby bez avatara i osoby, której nie ma, po prostu nie ma w odpowiedzi, a strona rysuje wtedy domyślny.
/// </summary>
public sealed partial class Avatars([FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database, PictureLibrary pictures, SmallPictures small)
{
    /// <summary>Więcej niż okładka, bo zdjęcia z telefonu mają po kilka megabajtów. nginx ma ten sam limit z zapasem.</summary>
    public const int MaxBytes = 10 * 1024 * 1024;

    /// <summary>Największa lista osób na jednym ekranie ma 100 wpisów. Strona dzieli większe na części.</summary>
    private const int MaxPeople = 200;

    [GeneratedRegex(@"^[a-z][a-z0-9-]{0,29}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReadyName();

    [GeneratedRegex(@"^/[A-Za-z0-9_./=-]{1,1000}\z", RegexOptions.CultureInvariant)]
    private static partial Regex PicturePath();

    [GeneratedRegex(@"=s\d+(-c)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex PictureSize();

    private static ApiError Invalid(string field) => new(422, "invalid_data", "Brak pola albo ma złą wartość.", field);

    public static void Map(IEndpointRouteBuilder app)
    {
        var own = app.MapGroup("/api/account/avatar");
        own.MapGet("", ReadOwnAsync);
        own.MapPut("", async Task<IResult> (AvatarRequest request, ClaimsPrincipal user, HttpContext context, Avatars avatars, CancellationToken cancellationToken) =>
        {
            if (request.Ready is null || !ReadyName().IsMatch(request.Ready)) return Invalid("ready");
            await avatars.SaveAsync(user.Id(), "ready", request.Ready, null, cancellationToken);
            GoogleLogin.AskForPicture(context, false);
            return Results.NoContent();
        });
        own.MapPost("/file", SaveFileAsync);
        own.MapDelete("", async (ClaimsPrincipal user, HttpContext context, Avatars avatars, CancellationToken cancellationToken) =>
        {
            await avatars.RemoveAsync(user.Id(), cancellationToken);
            GoogleLogin.AskForPicture(context, false);
            return Results.NoContent();
        });
        own.MapPut("/visibility", async Task<IResult> (AvatarVisibilityRequest request, ClaimsPrincipal user, Avatars avatars, CancellationToken cancellationToken) =>
        {
            if (request.Visibility is not ("me" or "friends" or "everyone")) return Invalid("visibility");
            await avatars.SetVisibilityAsync(user.Id(), request.Visibility, cancellationToken);
            return Results.NoContent();
        });

        // Numery osób są w treści, żeby nie trafiły do logów WWW. Dlatego odczyt to POST.
        app.MapPost("/api/avatars", async Task<IResult> (AvatarsRequest request, ClaimsPrincipal user, HttpContext context, Avatars avatars, CancellationToken cancellationToken) =>
        {
            if (request.People is not { Length: > 0 and <= MaxPeople } people) return Invalid("people");
            context.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(new { avatars = (await avatars.VisibleAsync(user.Id(), people, cancellationToken)).Select(row => new { personId = row.Key, row.Value.Ready, row.Value.Image }) });
        });

        // Bez podglądu i bez mówienia, czy było co usuwać. Odpowiedź i dziennik są zawsze takie same.
        app.MapDelete("/api/admin/users/{userId:guid}/avatar", async Task<IResult> (
            Guid userId, ClaimsPrincipal user, Avatars avatars, AuditLog audit, [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource identity, CancellationToken cancellationToken) =>
        {
            if ((await identity.QueryAsync("SELECT 1 FROM identity.users WHERE user_id = $1", row => true, cancellationToken, userId)).Count == 0)
                return new ApiError(404, "not_found", "Nie ma takiego konta.");
            await avatars.RemoveAsync(userId, cancellationToken);
            await audit.WriteAsync(user.Id(), "avatar_removed", cancellationToken, userId);
            return Results.NoContent();
        }).RequireAuthorization(SessionAuthentication.MainAdmin);
    }

    private static async Task<IResult> ReadOwnAsync(ClaimsPrincipal user, Avatars avatars, GoogleLogin google, AccountStore accounts, CancellationToken cancellationToken)
    {
        var (kind, visibility, waiting, failed) = (await avatars.StateAsync(user.Id(), cancellationToken));
        return Results.Ok(new
        {
            kind, visibility, maxBytes = MaxBytes,
            google = await google.ActiveClientIdAsync(cancellationToken) is null ? "off" : await accounts.HasGoogleAsync(user.Id(), cancellationToken) ? "linked" : "unlinked",
            download = waiting ? "waiting" : failed ? "failed" : null,
        });
    }

    /// <summary>x i y to położenie wycinka od 0 do 1 w wolnym miejscu, a size to jego bok jako część krótszego boku obrazu.</summary>
    private static async Task<IResult> SaveFileAsync(
        HttpContext context, ClaimsPrincipal user, Avatars avatars, RateLimiter limiter, CancellationToken cancellationToken, string? x = null, string? y = null, string? size = null)
    {
        if (Cut(x, y, size) is not { } cut) return Invalid("size");
        if (await limiter.HitAsync($"avatar:{user.Id()}", 30, TimeSpan.FromHours(1), cancellationToken) is { } wait) return ApiError.TooManyRequests(context, wait);
        var (body, error) = await RequestBody.ReadAsync(context, MaxBytes);
        if (error is not null) return new ApiError(413, "avatar_too_large", "Zdjęcie jest za duże.");
        if (await SafeImage.ToAvatarAsync(body, cut, cancellationToken) is not { } image)
            return new ApiError(422, "invalid_image", "To nie jest poprawny plik JPEG, PNG lub WebP.");
        await avatars.SaveAsync(user.Id(), "file", null, image, cancellationToken);
        GoogleLogin.AskForPicture(context, false);
        return Results.NoContent();
    }

    /// <summary>Wycinek z adresu. Bez podanego: środek. Null, gdy liczba jest zła. Korzystają z tego także ikony serwerów.</summary>
    public static SquareCut? Cut(string? x, string? y, string? size)
    {
        return Share(x, 0, 0.5f) is { } left && Share(y, 0, 0.5f) is { } top && Share(size, 0.05f, 1) is { } side ? new SquareCut(left, top, side) : null;

        static float? Share(string? text, float least, float standard) => text is null ? standard
            : float.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) && value >= least && value <= 1 ? value : null;
    }

    public async Task<Dictionary<Guid, Avatar>> VisibleAsync(Guid viewer, Guid[] people, CancellationToken cancellationToken)
    {
        var visible = await database.QueryAsync("SELECT user_id, ready, image FROM user_data.visible_avatars($1, $2)",
            row => (Id: row.GetGuid(0), Ready: row.Nullable<string>(1), Picture: row.Nullable<string>(2)), cancellationToken, viewer, people);
        var images = await small.AddressesAsync(visible.Select(row => row.Picture), cancellationToken);
        // Bez obrazka tej osoby nie ma w odpowiedzi, tak jak bez avatara.
        return visible.Where(row => row.Ready is not null || images.ContainsKey(row.Picture!))
            .ToDictionary(row => row.Id, row => new Avatar(row.Ready, row.Picture is null ? null : images[row.Picture]));
    }

    /// <summary>Własny avatar przychodzi razem z sesją, więc ikona u góry nie potrzebuje osobnego zapytania.</summary>
    public async Task<Avatar?> OwnAsync(Guid user, CancellationToken cancellationToken) => (await VisibleAsync(user, [user], cancellationToken)).GetValueOrDefault(user);

    private async Task<(string? Kind, string Visibility, bool Waiting, bool Failed)> StateAsync(Guid user, CancellationToken cancellationToken) => (await database.QueryAsync(
        """
        SELECT (SELECT kind FROM user_data.avatars WHERE user_id = $1), coalesce((SELECT avatar_visibility FROM user_data.preferences WHERE user_id = $1), 'me'),
            EXISTS (SELECT FROM user_data.avatar_downloads WHERE user_id = $1 AND NOT refresh AND NOT failed), EXISTS (SELECT FROM user_data.avatar_downloads WHERE user_id = $1 AND failed)
        """, row => (row.Nullable<string>(0), row.GetString(1), row.GetBoolean(2), row.GetBoolean(3)), cancellationToken, user)).Single();

    private Task SetVisibilityAsync(Guid user, string visibility, CancellationToken cancellationToken) => database.ExecuteAsync(
        "INSERT INTO user_data.preferences (user_id, avatar_visibility) VALUES ($1, $2) ON CONFLICT (user_id) DO UPDATE SET avatar_visibility = excluded.avatar_visibility", cancellationToken, user, visibility);

    /// <summary>Czekające pobranie z Google przepada, bo ta osoba właśnie wybrała coś innego.</summary>
    private async Task SaveAsync(Guid user, string kind, string? ready, byte[]? webp, CancellationToken cancellationToken)
    {
        var image = webp is null ? null : await pictures.SaveAsync(webp, cancellationToken);
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await transaction.ExecuteAsync("DELETE FROM user_data.avatar_downloads WHERE user_id = $1", cancellationToken, user);
        await transaction.ExecuteAsync(
            """
            INSERT INTO user_data.avatars (user_id, kind, ready, image) VALUES ($1, $2, $3::text, $4::text)
            ON CONFLICT (user_id) DO UPDATE SET kind = excluded.kind, ready = excluded.ready, image = excluded.image, google_at = NULL, changed_at = now()
            """, cancellationToken, user, kind, ready, image);
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task RemoveAsync(Guid user, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await transaction.ExecuteAsync("DELETE FROM user_data.avatar_downloads WHERE user_id = $1", cancellationToken, user);
        await transaction.ExecuteAsync("DELETE FROM user_data.avatars WHERE user_id = $1", cancellationToken, user);
        await transaction.CommitAsync(cancellationToken);
    }

    // ---------- Google ----------

    /// <summary>Ścieżka zdjęcia na serwerze zdjęć Google albo null, gdy adres prowadzi gdzie indziej. Prosimy o rozmiar, którego potrzebujemy.</summary>
    public static string? PathOf(string? picture)
    {
        if (!Uri.TryCreate(picture, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps || address.Host != "lh3.googleusercontent.com"
            || !address.IsDefaultPort || address.UserInfo != "" || address.Query != "" || address.Fragment != "" || !PicturePath().IsMatch(address.AbsolutePath)) return null;
        return PictureSize().Replace(address.AbsolutePath, "=s256-c");
    }

    /// <summary>Ta osoba wybrała zdjęcie z Google. Do pobrania zostaje poprzedni avatar.</summary>
    public Task ChooseGoogleAsync(Guid user, string path, CancellationToken cancellationToken) => database.ExecuteAsync(
        """
        INSERT INTO user_data.avatar_downloads (user_id, path, refresh) VALUES ($1, $2, false)
        ON CONFLICT (user_id) DO UPDATE SET download_id = gen_random_uuid(), path = excluded.path, refresh = false, attempts = 0, next_at = now(), failed = false
        """, cancellationToken, user, path);

    /// <summary>Po zalogowaniu przez Google, najwyżej raz na dobę i tylko u osoby, która ma zdjęcie z Google.</summary>
    public Task RefreshGoogleAsync(Guid user, string path, CancellationToken cancellationToken) => database.ExecuteAsync(
        """
        INSERT INTO user_data.avatar_downloads (user_id, path, refresh)
        SELECT user_id, $2, true FROM user_data.avatars WHERE user_id = $1 AND kind = 'google' AND google_at < now() - interval '1 day' ON CONFLICT (user_id) DO NOTHING
        """, cancellationToken, user, path);
}
