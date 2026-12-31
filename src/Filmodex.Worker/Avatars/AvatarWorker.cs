using System.Net;
using Filmodex.Data;
using Filmodex.Images;
using Filmodex.Pictures;
using Npgsql;

namespace Filmodex.Worker.Avatars;

/// <summary>
/// Pobiera zdjęcia kont Google, które ktoś sam wybrał jako avatar. Zna tylko ścieżkę i losowy numer, a nie osobę.
/// Serwer jest wpisany na stałe, a przekierowania są wyłączone, więc nie da się go wysłać gdzie indziej.
/// </summary>
public sealed class AvatarProcessor([FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource database, PictureLibrary pictures, IConfiguration configuration, ILogger<AvatarProcessor> logger) : IDisposable
{
    private readonly HttpClient _http = Create();

    // Inny adres jest tylko do testów z lokalną atrapą.
    private readonly string _server = (configuration["Google:PictureUrl"] ?? "https://lh3.googleusercontent.com").TrimEnd('/');

    private static HttpClient Create()
    {
        var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 2 * 1024 * 1024,
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Filmodex");
        return http;
    }

    /// <summary>Zwraca false, gdy nic nie czeka.</summary>
    public async Task<bool> ProcessNextAsync(CancellationToken cancellationToken)
    {
        if (pictures.Problem is not null) return false;
        if (await database.QueryAsync("SELECT download_id, path FROM catalog.next_avatar()", row => (Id: row.GetGuid(0), Path: row.GetString(1)), cancellationToken) is not [var next]) return false;
        var (image, final, reason) = await DownloadAsync(next.Path, cancellationToken);
        if (image is not null)
        {
            await database.ExecuteAsync("SELECT catalog.save_avatar($1, $2)", cancellationToken, next.Id, await pictures.SaveAsync(image, cancellationToken));
            return true;
        }

        logger.LogWarning("Nie udało się pobrać zdjęcia konta Google: {Reason}", reason);
        await database.ExecuteAsync("SELECT catalog.fail_avatar($1, $2)", cancellationToken, next.Id, final);
        return true;
    }

    private async Task<(byte[]? Image, bool Final, string? Reason)> DownloadAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _http.GetAsync(_server + path, cancellationToken);
            if (response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500) return (null, false, $"HTTP {(int)response.StatusCode}");
            if (response.StatusCode != HttpStatusCode.OK) return (null, true, $"HTTP {(int)response.StatusCode}");
            var image = await SafeImage.ToAvatarAsync(await response.Content.ReadAsByteArrayAsync(cancellationToken), SquareCut.Middle, cancellationToken);
            return (image, true, "to nie jest poprawny obraz");
        }
        catch (HttpRequestException exception) when (exception.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            return (null, true, "za duży plik");
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return (null, false, "brak połączenia");
        }
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>Osoba, która wybrała zdjęcie, czeka na nie na ekranie, więc pętla zagląda często. Bez czekających to jedno tanie pytanie do bazy.</summary>
public sealed class AvatarWorker(AvatarProcessor processor, ILogger<AvatarWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var pause = TimeSpan.FromSeconds(3);
            try
            {
                if (await processor.ProcessNextAsync(stoppingToken)) pause = TimeSpan.FromSeconds(1);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "Nie udało się zapisać zdjęcia konta Google");
                pause = TimeSpan.FromSeconds(30);
            }

            await Task.Delay(pause, stoppingToken);
        }
    }
}
