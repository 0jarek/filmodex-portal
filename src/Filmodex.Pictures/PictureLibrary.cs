using Filmodex.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Filmodex.Pictures;

/// <summary>
/// Obrazki portalu. Plik jest w magazynie pod skrótem treści, a w catalog.pictures jest jego wpis. Tabele portalu wskazują na wpis, więc baza nie pozwoli usunąć
/// obrazka, którego coś używa. Kto może zobaczyć obrazek, decyduje dopiero ten, kto pyta o jego skrót.
/// </summary>
public sealed class PictureLibrary(IPictureStore store, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, ILogger<PictureLibrary> logger)
{
    // Dopóki nie sprawdzimy, zakładamy, że część obrazków może jeszcze być w bazie.
    private volatile bool _moving = true;
    private volatile string? _problem;
    private volatile bool _checked;
    private readonly SemaphoreSlim _checking = new(1);

    public IPictureStore Store => store;

    /// <summary>Dlaczego magazyn nie działa albo null. Kod jak w <see cref="PictureStoreException"/>.</summary>
    public string? Problem => _problem;

    /// <summary>Czy obrazki z wcześniejszej wersji portalu są jeszcze przenoszone z bazy.</summary>
    public bool IsMoving => _moving;

    /// <summary>
    /// Sprawdza, czy to magazyn tego portalu. Pusty dostaje jego numer, ale tylko wtedy, gdy portal nie ma jeszcze obrazków gdzie indziej.
    /// Inaczej nowe obrazki trafiałyby do pustego folderu po odłączonym udziale.
    /// </summary>
    public async Task<string?> CheckAsync(CancellationToken cancellationToken)
    {
        await _checking.WaitAsync(cancellationToken);
        try
        {
            var (id, any, moving) = (await catalog.QueryAsync(
                "SELECT catalog.install_id()::text, EXISTS (SELECT FROM catalog.pictures WHERE stored_at IS NOT NULL), (SELECT moved_at IS NULL FROM catalog.picture_state)",
                row => (row.GetString(0), row.GetBoolean(1), row.GetBoolean(2)), cancellationToken)).Single();
            _moving = moving;
            string? problem = null;
            try
            {
                var marker = await store.ReadAsync(PictureName.Marker, cancellationToken) is { } text ? System.Text.Encoding.UTF8.GetString(text).Trim() : null;
                if (marker is not null) problem = marker == id ? null : "changed";
                else if (any) problem = "missing";
                else if ((await store.ListAsync(cancellationToken)).Count > 0) problem = "changed";
                else await store.WriteAsync(PictureName.Marker, System.Text.Encoding.UTF8.GetBytes(id), cancellationToken);
                if (problem is not null && _problem != problem)
                    logger.LogError("Magazyn obrazków ({Kind}) jest dostępny, ale to nie jest magazyn tego portalu: {Problem}", store.Kind, problem);
            }
            catch (PictureStoreException exception)
            {
                problem = exception.Code;
                if (_problem != problem) logger.LogError("Magazyn obrazków nie działa: {Message}", exception.Message);
            }

            if (problem is null && _problem is not null) logger.LogInformation("Magazyn obrazków znowu działa");
            _checked = true;
            return _problem = problem;
        }
        finally
        {
            _checking.Release();
        }
    }

    /// <summary>Oznacza magazyn jako należący do tego portalu. Tylko na wyraźne polecenie: przy odtwarzaniu i przenoszeniu.</summary>
    public static async Task ClaimAsync(IPictureStore store, NpgsqlDataSource database, CancellationToken cancellationToken)
    {
        var id = (await database.QueryAsync("SELECT catalog.install_id()::text", row => row.GetString(0), cancellationToken)).Single();
        await store.WriteAsync(PictureName.Marker, System.Text.Encoding.UTF8.GetBytes(id), cancellationToken);
    }

    /// <summary>Obrazek albo null, gdy go nie ma lub magazyn nie działa. Uszkodzony plik jest jak brak pliku.</summary>
    public async Task<byte[]?> ReadAsync(string sha256, CancellationToken cancellationToken)
    {
        if (!_checked) await CheckAsync(cancellationToken);
        if (_problem is null)
        {
            try
            {
                var data = await store.ReadAsync(PictureName.Of(sha256), cancellationToken);
                if (data is not null && PictureName.Hash(data) == sha256) return data;
                if (data is not null) logger.LogError("Uszkodzony plik obrazka {Name}", PictureName.Of(sha256));
            }
            catch (PictureStoreException exception)
            {
                // Następne pytania nie czekają. Wraca samo po najbliższym sprawdzeniu.
                if (exception.Code == "unavailable") _problem = exception.Code;
                logger.LogError("Nie udało się odczytać obrazka: {Message}", exception.Message);
            }
        }

        return _moving ? (await catalog.QueryAsync("SELECT catalog.old_picture($1)", row => row.Nullable<byte[]>(0), cancellationToken, sha256)).Single() : null;
    }

    /// <summary>
    /// Zapisuje obrazek i zwraca jego skrót, na który wolno potem wskazać. Najpierw powstaje wpis: dopóki jest świeży, sprzątanie nie ruszy pliku.
    /// Gdy sprzątanie właśnie usuwa ten sam plik, zapis czeka na jego koniec i zapisuje go od nowa.
    /// </summary>
    public async Task<string> SaveAsync(byte[] webp, CancellationToken cancellationToken)
    {
        if (!_checked || _problem is not null) await CheckAsync(cancellationToken);
        if (_problem is { } problem) throw new PictureStoreException(problem, "Magazyn obrazków nie działa");
        var sha256 = PictureName.Hash(webp);
        var stored = (await catalog.QueryAsync(
            """
            INSERT INTO catalog.pictures (sha256, type, bytes) VALUES ($1, 'image/webp', $2)
            ON CONFLICT (sha256) DO UPDATE SET saved_at = now(), unused_since = NULL, bytes = excluded.bytes RETURNING stored_at IS NOT NULL
            """, row => row.GetBoolean(0), cancellationToken, sha256, webp.Length)).Single();
        if (stored) return sha256;
        await store.WriteAsync(PictureName.Of(sha256), webp, cancellationToken);
        await catalog.ExecuteAsync("UPDATE catalog.pictures SET stored_at = now() WHERE sha256 = $1", cancellationToken, sha256);
        return sha256;
    }
}

public static class PictureRegistration
{
    /// <summary>Złe ustawienie wychodzi od razu, a nie przy pierwszym obrazku.</summary>
    public static IServiceCollection AddPictures(this IServiceCollection services, Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        services.AddSingleton(PictureSettings.Open(configuration));
        services.AddSingleton<PictureLibrary>();
        return services.AddHostedService<PictureWatch>();
    }
}
