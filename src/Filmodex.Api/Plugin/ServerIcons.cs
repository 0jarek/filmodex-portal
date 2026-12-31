using System.Globalization;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Data;
using Filmodex.Images;
using Filmodex.Pictures;
using Npgsql;

namespace Filmodex.Api.Plugin;

public sealed record ServerIconRequest(string? Icon, string? Color);

/// <summary>
/// Ikony serwerów. Kto czyją widzi, decyduje funkcja availability.visible_server_icons. Strona pyta raz o wszystkie, które ta osoba może zobaczyć,
/// i nie podaje żadnego numeru, więc z odpowiedzi nie da się poznać, że istnieje inny serwer. Obrazek, tak jak avatar, nie ma własnego adresu.
/// </summary>
public sealed partial class ServerIcons([FromKeyedServices(DbRole.Availability)] NpgsqlDataSource database, PictureLibrary pictures, SmallPictures small)
{
    [GeneratedRegex(@"^[a-z][a-z0-9-]{0,29}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Name();

    private static ApiError Invalid(string field) => new(422, "invalid_data", "Brak pola albo ma złą wartość.", field);
    private static ApiError Missing => new(404, "not_found", "Nie ma takiego serwera.");

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/servers/icons", async (ClaimsPrincipal user, HttpContext context, ServerIcons icons, CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(new { maxBytes = Avatars.MaxBytes, servers = await icons.VisibleAsync(user, cancellationToken) });
        });

        var own = app.MapGroup("/api/admin/instances/{instanceId:guid}/icon").RequireOwnInstance();
        own.MapPut("", async Task<IResult> (Guid instanceId, ServerIconRequest request, ClaimsPrincipal user, ServerIcons icons, AuditLog audit, CancellationToken cancellationToken) =>
            request.Icon is null || !Name().IsMatch(request.Icon) ? Invalid("icon")
            : request.Color is null || !Name().IsMatch(request.Color) ? Invalid("color")
            : await icons.SaveAsync(user, audit, instanceId, request.Icon, request.Color, null, cancellationToken));
        own.MapDelete("", (Guid instanceId, ClaimsPrincipal user, ServerIcons icons, AuditLog audit, CancellationToken cancellationToken) =>
            icons.SaveAsync(user, audit, instanceId, null, null, null, cancellationToken));
        own.MapPost("/file", SaveFileAsync);
    }

    /// <summary>x, y i size jak przy avatarze: położenie wycinka i jego bok jako część krótszego boku obrazu.</summary>
    private static async Task<IResult> SaveFileAsync(
        Guid instanceId, HttpContext context, ClaimsPrincipal user, ServerIcons icons, AuditLog audit, RateLimiter limiter, CancellationToken cancellationToken,
        string? x = null, string? y = null, string? size = null)
    {
        if (Avatars.Cut(x, y, size) is not { } cut) return Invalid("size");
        if (await limiter.HitAsync($"server-icon:{user.Id()}", 30, TimeSpan.FromHours(1), cancellationToken) is { } wait) return ApiError.TooManyRequests(context, wait);
        var (body, error) = await RequestBody.ReadAsync(context, Avatars.MaxBytes);
        if (error is not null) return new ApiError(413, "avatar_too_large", "Zdjęcie jest za duże.");
        return await SafeImage.ToAvatarAsync(body, cut, cancellationToken) is { } image
            ? await icons.SaveAsync(user, audit, instanceId, null, null, image, cancellationToken)
            : new ApiError(422, "invalid_image", "To nie jest poprawny plik JPEG, PNG lub WebP.");
    }

    private async Task<IEnumerable<ServerIcon>> VisibleAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var icons = await database.QueryAsync("SELECT instance_id, name, icon, color, image, own FROM availability.visible_server_icons($1, $2::uuid[]) ORDER BY lower(name), instance_id",
            row => new ServerIcon(row.GetGuid(0), row.GetString(1), row.GetString(2), row.GetString(3), row.Nullable<string>(4), row.GetBoolean(5)),
            cancellationToken, user.Id(), user.IsMainAdmin() ? null : user.OwnInstances());
        var images = await small.AddressesAsync(icons.Select(icon => icon.Image), cancellationToken);
        return icons.Select(icon => icon with { Image = icon.Image is null ? null : images.GetValueOrDefault(icon.Image) });
    }

    /// <summary>Same puste wartości wracają do ikony domyślnej. W dzienniku jest tylko to, że ikona się zmieniła.</summary>
    private async Task<IResult> SaveAsync(ClaimsPrincipal user, AuditLog audit, Guid instance, string? icon, string? color, byte[]? webp, CancellationToken cancellationToken)
    {
        var image = webp is null ? null : await pictures.SaveAsync(webp, cancellationToken);
        if (await database.ExecuteAsync("UPDATE availability.server_icons SET icon = $2::text, color = $3::text, image = $4::text, changed_at = now() WHERE instance_id = $1",
            cancellationToken, instance, icon, color, image) == 0) return Missing;
        await audit.WriteAsync(user.Id(), "server_icon_changed", cancellationToken, instance: instance);
        return Results.NoContent();
    }
}

/// <param name="Image">Gotowy adres data: z małym WebP. Gdy jest, zastępuje ikonę i kolor.</param>
/// <param name="Own">Wybrana przez administratora, a nie domyślna.</param>
public sealed record ServerIcon(Guid InstanceId, string Name, string Icon, string Color, string? Image, bool Own);
