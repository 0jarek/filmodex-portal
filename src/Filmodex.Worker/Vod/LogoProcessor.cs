using Filmodex.Data;
using Filmodex.Images;
using Filmodex.Pictures;
using Npgsql;

namespace Filmodex.Worker.Vod;

/// <summary>
/// Pobiera logotypy serwisów, każde raz. Zmienione logo ma w TMDB nową nazwę pliku, więc starych nie odświeżamy. Nie używa klucza TMDB.
/// Nieudana próba zostawia poprzednie logo, a gdy go nie ma, portal pokazuje nazwę.
/// </summary>
public sealed class LogoProcessor : IDisposable
{
    private readonly NpgsqlDataSource _catalog;
    private readonly PictureLibrary _pictures;
    private readonly ILogger<LogoProcessor> _logger;
    // Rozmiar w154 wystarcza na 48 px także na ekranach o dużej gęstości.
    private readonly ImageSource _images;

    public LogoProcessor([FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, PictureLibrary pictures, TmdbLimiter limiter, IConfiguration configuration, ILogger<LogoProcessor> logger)
    {
        (_catalog, _pictures, _logger) = (catalog, pictures, logger);
        _images = new ImageSource(configuration, limiter, "w154", 512 * 1024, new ImageLimits(Width: 154, Height: 154, MinSide: 16, MaxSide: 1000));
    }

    public async Task<ImageResult> ProcessNextAsync(CancellationToken cancellationToken)
    {
        // Bez miejsca na obrazek nie ma po co pytać TMDB.
        if (_pictures.Problem is not null) return ImageResult.Nothing;
        // Próba jest zaliczana przed pobraniem. Kolejne po 10 i 30 minutach, a potem coraz rzadziej, najwyżej co tydzień.
        var path = (await _catalog.QueryAsync(
            """
            UPDATE catalog.vod_logos SET attempts = attempts + 1,
                next_fetch_at = now() + least(interval '7 days', interval '10 minutes' * power(3, least(attempts, 10)))
            WHERE path = (
                SELECT path FROM catalog.vod_logos l WHERE next_fetch_at <= now() AND (SELECT enabled AND NOT paused FROM catalog.vod_settings)
                    AND EXISTS (SELECT FROM catalog.vod_offers o WHERE o.logo = l.path)
                ORDER BY next_fetch_at LIMIT 1 FOR UPDATE SKIP LOCKED)
            RETURNING path
            """, row => row.GetString(0), cancellationToken)).FirstOrDefault();
        if (path is null) return ImageResult.Nothing;

        var (result, reason, image) = await _images.GetAsync(path, cancellationToken);
        if (image is null)
        {
            _logger.LogWarning("Nie udało się pobrać logo {Path}: {Reason}", path, reason);
            return result;
        }

        await _catalog.ExecuteAsync(
            """
            UPDATE catalog.vod_logos SET picture = $2, fetched_at = now(), attempts = 0, next_fetch_at = 'infinity' WHERE path = $1
            """, cancellationToken, path, await _pictures.SaveAsync(image, cancellationToken));
        return ImageResult.Saved;
    }

    public void Dispose() => _images.Dispose();
}
