using System.Security.Cryptography;
using Filmodex.Api.Http;
using Filmodex.Api.Plugin;
using Filmodex.Data;
using Filmodex.Pictures;
using Microsoft.AspNetCore.Http.Features;
using Npgsql;

namespace Filmodex.Api.Covers;

public static class CoverEndpoints
{
    public const int MaxBytes = 5 * 1024 * 1024;

    public static ApiError InvalidCover =>
        new(422, "invalid_cover", "To nie jest poprawny obraz JPEG, PNG lub WebP albo ma złe wymiary.");

    /// <summary>Wysyłka z pluginu, w grupie /api/plugin/v1.</summary>
    public static void MapCoverUpload(this RouteGroupBuilder api) =>
        api.MapPut("/covers/{sha256}", UploadAsync).WithMetadata(new RequiresSignature(MaxBody: MaxBytes));

    /// <summary>Wyświetlanie. Domyślna polityka wymaga zalogowania.</summary>
    public static void MapCovers(this IEndpointRouteBuilder app) => app.MapGet("/api/covers/{sha256}", GetAsync).WithMetadata(new LoadAttribute(Load.Cover));

    private static async Task<IResult> UploadAsync(HttpContext context, string sha256, CoverStore covers)
    {
        var instance = context.Features.GetRequiredFeature<SignedInstance>();
        if (Convert.ToHexStringLower(SHA256.HashData(instance.Body)) != sha256)
            return new ApiError(422, "cover_hash_mismatch", "Skrót nie zgadza się z treścią pliku.");
        var (requested, accepted) = await covers.FindAsync(instance.InstanceId, sha256, context.RequestAborted);
        if (!requested) return new ApiError(422, "cover_not_requested", "Portal nie prosi o tę okładkę.");
        if (accepted is null)
        {
            var image = await CoverImage.ConvertAsync(instance.Body, context.RequestAborted);
            await covers.SaveAsync(sha256, image, context.RequestAborted);
            accepted = image is not null;
        }

        return accepted.Value
            ? Results.NoContent()
            : InvalidCover;
    }

    private static async Task<IResult> GetAsync(
        HttpContext context, string sha256, [FromKeyedServices(DbRole.Search)] NpgsqlDataSource database, PictureLibrary pictures)
    {
        var rows = await database.QueryAsync("SELECT picture FROM catalog.covers WHERE sha256 = $1 AND picture IS NOT NULL", row => row.GetString(0), context.RequestAborted, sha256);
        return await PictureReply.SendAsync(context, pictures, rows.FirstOrDefault(), "Nie ma takiej okładki.", sha256);
    }
}
