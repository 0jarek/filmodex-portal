using System.Net;
using Filmodex.Images;

namespace Filmodex.Worker.Vod;

public enum ImageResult { Nothing, Saved, Rejected, Unavailable }

/// <summary>Pobiera z TMDB obrazy jednego rozmiaru i zapisuje je od nowa jako WebP. Nie używa klucza.</summary>
/// <param name="size">Rozmiar z listy TMDB, na przykład "w154".</param>
public sealed class ImageSource(IConfiguration configuration, TmdbLimiter limiter, string size, int maxBytes, ImageLimits limits) : IDisposable
{
    private readonly HttpClient _http = Create(configuration, size, maxBytes);

    private static HttpClient Create(IConfiguration configuration, string size, int maxBytes)
    {
        var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = new Uri($"{configuration["Tmdb:ImageUrl"] ?? "https://image.tmdb.org/t/p/"}{size}/"),
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = maxBytes,
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Filmodex");
        return http;
    }

    /// <summary>Najwyżej 2 pliki na sekundę, osobno od zapytań do API.</summary>
    public async Task<(ImageResult Result, string? Reason, byte[]? Image)> GetAsync(string path, CancellationToken cancellationToken)
    {
        var slot = await limiter.EnterAsync(TmdbLimiter.Images, cancellationToken);
        var success = false;
        try
        {
            var reply = await DownloadAsync(path, cancellationToken);
            success = reply.Image is not null;
            return reply;
        }
        finally
        {
            await limiter.LeaveAsync(slot, success);
        }
    }

    private async Task<(ImageResult Result, string? Reason, byte[]? Image)> DownloadAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.GetAsync(path[1..], cancellationToken);
            if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500)
                return (ImageResult.Unavailable, $"HTTP {(int)response.StatusCode}", null);
            if (response.StatusCode != HttpStatusCode.OK) return (ImageResult.Rejected, $"HTTP {(int)response.StatusCode}", null);
            var image = await SafeImage.ConvertAsync(await response.Content.ReadAsByteArrayAsync(cancellationToken), limits, cancellationToken);
            return image is null ? (ImageResult.Rejected, "to nie jest poprawny obraz", null) : (ImageResult.Saved, null, image);
        }
        catch (HttpRequestException exception) when (exception.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            return (ImageResult.Rejected, "za duży plik", null);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return (ImageResult.Unavailable, "brak połączenia", null);
        }
    }

    public void Dispose() => _http.Dispose();
}
