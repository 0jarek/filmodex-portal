using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;

namespace Filmodex.Api.Http;

public static class RequestBody
{
    private static readonly ApiError TooLarge = new(413, "payload_too_large", "Treść żądania jest za duża.");

    /// <summary>Czyta treść do pamięci i przerywa, gdy tylko przekroczy limit.</summary>
    public static async Task<(byte[] Body, ApiError? Error)> ReadAsync(HttpContext context, int limit)
    {
        if (context.Request.ContentLength > limit) return ([], TooLarge);
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature)
            feature.MaxRequestBodySize = limit;

        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        try
        {
            int read;
            while ((read = await context.Request.Body.ReadAsync(chunk, context.RequestAborted)) > 0)
            {
                if (buffer.Length + read > limit) return ([], TooLarge);
                buffer.Write(chunk, 0, read);
            }
        }
        catch (BadHttpRequestException exception) when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return ([], TooLarge);
        }

        return (buffer.ToArray(), null);
    }

    public static async Task<(T? Value, ApiError? Error)> ReadJsonAsync<T>(HttpContext context, int limit)
        where T : class
    {
        var (body, error) = await ReadAsync(context, limit);
        if (error is not null) return (null, error);
        try
        {
            if (JsonSerializer.Deserialize<T>(body, JsonSerializerOptions.Web) is { } value) return (value, null);
        }
        catch (JsonException)
        {
        }

        return (null, new ApiError(400, "invalid_json", "Treść żądania nie jest poprawnym JSON-em."));
    }
}
