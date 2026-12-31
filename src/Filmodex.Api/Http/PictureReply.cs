using Filmodex.Pictures;
using Microsoft.Net.Http.Headers;

namespace Filmodex.Api.Http;

/// <summary>Jedyne miejsce, z którego obrazek wychodzi jako plik. Czy wolno go zobaczyć, sprawdza wcześniej ten, kto podaje skrót.</summary>
public static class PictureReply
{
    /// <param name="tag">Znacznik dla przeglądarki, gdy ma być inny niż skrót obrazka.</param>
    public static async Task<IResult> SendAsync(HttpContext context, PictureLibrary pictures, string? sha256, string missing, string? tag = null)
    {
        if (sha256 is null) return new ApiError(404, "not_found", missing);
        var entity = new EntityTagHeaderValue($"\"{tag ?? sha256}\"");
        // Obrazek pod tym samym znacznikiem jest zawsze taki sam, więc gdy przeglądarka już go ma, nie sięgamy do magazynu.
        if (context.Request.GetTypedHeaders().IfNoneMatch.Any(known => known.Compare(entity, false)))
        {
            Mark();
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        // Bez obrazka strona rysuje zastępczą grafikę. Tej odpowiedzi przeglądarka nie zapamięta, bo magazyn może zaraz wrócić.
        if (await pictures.ReadAsync(sha256, context.RequestAborted) is not { } data) return new ApiError(404, "not_found", missing);
        Mark();
        return Results.Bytes(data, "image/webp");

        // Przeglądarka może trzymać kopię, ale za każdym razem pyta portal, więc po wylogowaniu jej nie dostanie.
        void Mark() => (context.Response.Headers.CacheControl, context.Response.Headers.ETag) = ("private, no-cache", entity.ToString());
    }
}
