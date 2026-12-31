using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Data;
using Filmodex.Images;
using Filmodex.Pictures;
using Npgsql;

namespace Filmodex.Api.Ratings;

/// <summary>
/// Obrazki źródeł ocen wgrane przez głównego administratora. Własne znaki rysuje strona, tu są tylko te, które je zastępują.
/// Strona pyta raz o wszystkie, a obrazek, tak jak ikona serwera, przychodzi w odpowiedzi.
/// </summary>
public sealed class RatingSigns([FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource database, PictureLibrary pictures, SmallPictures small)
{
    /// <summary>Logo bywa szerokie, więc nie wycinamy kwadratu, tylko zmniejszamy całość.</summary>
    private static readonly ImageLimits Limits = new(384, 128, 32, 10_000);

    /// <summary>Jellyfin nie jest źródłem rankingu, ale jego ocena też ma znak.</summary>
    public static readonly string[] Sources = [.. RatingSource.Names, "jellyfin"];

    private static ApiError Missing => new(404, "not_found", "Nie ma takiego źródła ocen.");

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/ratings/signs", async (HttpContext context, RatingSigns signs, CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(new { maxBytes = Avatars.MaxBytes, signs = await signs.AllAsync(cancellationToken) });
        });

        var admin = app.MapGroup("/api/admin/ratings/signs/{source}").RequireAuthorization(SessionAuthentication.MainAdmin);
        admin.MapPost("/file", SaveFileAsync);
        admin.MapDelete("", async Task<IResult> (string source, ClaimsPrincipal user, RatingSigns signs, AuditLog audit, CancellationToken cancellationToken) =>
        {
            if (!Sources.Contains(source)) return Missing;
            if (await signs.RemoveAsync(source, cancellationToken)) await audit.WriteAsync(user.Id(), "rating_sign_removed", cancellationToken, details: new { ratingSource = source });
            return Results.NoContent();
        });
    }

    private static async Task<IResult> SaveFileAsync(
        string source, HttpContext context, ClaimsPrincipal user, RatingSigns signs, AuditLog audit, RateLimiter limiter, CancellationToken cancellationToken)
    {
        if (!Sources.Contains(source)) return Missing;
        if (await limiter.HitAsync($"rating-sign:{user.Id()}", 60, TimeSpan.FromHours(1), cancellationToken) is { } wait) return ApiError.TooManyRequests(context, wait);
        var (body, error) = await RequestBody.ReadAsync(context, Avatars.MaxBytes);
        if (error is not null) return new ApiError(413, "avatar_too_large", "Zdjęcie jest za duże.");
        if (await SafeImage.ConvertAsync(body, Limits, cancellationToken) is not { } image) return new ApiError(422, "invalid_image", "To nie jest poprawny plik JPEG, PNG lub WebP.");
        await signs.SaveAsync(source, image, cancellationToken);
        await audit.WriteAsync(user.Id(), "rating_sign_changed", cancellationToken, details: new { ratingSource = source });
        return Results.NoContent();
    }

    private async Task<IEnumerable<RatingSign>> AllAsync(CancellationToken cancellationToken)
    {
        var signs = await database.QueryAsync("SELECT source, image FROM catalog.rating_signs WHERE image IS NOT NULL ORDER BY source", row => new RatingSign(row.GetString(0), row.GetString(1)), cancellationToken);
        var images = await small.AddressesAsync(signs.Select(sign => sign.Image), cancellationToken);
        // Bez obrazka strona pokazuje swój znak.
        return signs.Where(sign => images.ContainsKey(sign.Image)).Select(sign => sign with { Image = images[sign.Image] });
    }

    private async Task SaveAsync(string source, byte[] webp, CancellationToken cancellationToken) => await database.ExecuteAsync(
        "INSERT INTO catalog.rating_signs (source, image) VALUES ($1, $2) ON CONFLICT (source) DO UPDATE SET image = excluded.image, changed_at = now()", cancellationToken, source, await pictures.SaveAsync(webp, cancellationToken));

    private async Task<bool> RemoveAsync(string source, CancellationToken cancellationToken) =>
        await database.ExecuteAsync("DELETE FROM catalog.rating_signs WHERE source = $1", cancellationToken, source) > 0;
}

/// <param name="Image">Gotowy adres data: z małym WebP.</param>
public sealed record RatingSign(string Source, string Image);
