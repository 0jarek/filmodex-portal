using Filmodex.Data;
using Filmodex.Images;
using Filmodex.Pictures;
using Npgsql;

namespace Filmodex.Worker.Vod;

/// <summary>Kolumny jednej kolejki obrazów. Nazwy są stałe, dlatego wolno je wstawiać do zapytań.</summary>
/// <param name="Prefix">Początek nazw kolumn, na przykład "photo" przy photo_path i photo_next_at.</param>
/// <param name="Size">Rozmiar z listy TMDB.</param>
/// <param name="Save">Zapis obrazu, gdy nie trafia do kolumny tej tabeli. $1 to klucz, $2 adres, a $3 skrót obrazu w magazynie.</param>
/// <param name="First">Co ma pierwszeństwo przed kolejnością zgłoszeń.</param>
/// <param name="Unless">Kiedy ta kolejka czeka na inną.</param>
/// <param name="Later">Kiedy spróbować znowu po trzech nieudanych próbach.</param>
/// <param name="Done">Co zrobić, gdy obraz już jest albo na pewno go nie będzie. $1 to klucz.</param>
/// <param name="Larger">Ten sam obraz w większym rozmiarze, jeśli portal już go ma. $1 to klucz, a $2 adres.</param>
public sealed record PhotoTable(string Table, string Key, string Prefix, string Size, ImageLimits Limits, string? Save = null, string First = "", string Unless = "false", string? Larger = null, string Later = "NULL", string? Done = null)
{
    // Największy rozmiar zdjęć osób w TMDB poza oryginałem.
    public static readonly PhotoTable People = new("catalog.person_details", "person_id", "photo", "h632", new ImageLimits(Width: 480, Height: 632, MinSide: 45, MaxSide: 3000));

    /// <summary>Małe zdjęcia przy nazwiskach. Czekają za dużym zdjęciem osoby, której stronę ktoś właśnie otworzył.</summary>
    public static readonly PhotoTable Faces = new("catalog.person_faces", "person_id", "face", "w185", new ImageLimits(Width: 185, Height: 278, MinSide: 45, MaxSide: 3000),
        Unless: "EXISTS (SELECT FROM catalog.person_details WHERE photo_next_at <= now())", Larger: "SELECT photo FROM catalog.person_details WHERE person_id = $1 AND photo_path = $2 AND photo IS NOT NULL");

    public static readonly PhotoTable AskedPosters = new("catalog.asked_titles", "asked_id", "poster", "w342", new ImageLimits(Width: 342, Height: 513, MinSide: 45, MaxSide: 3000));

    /// <summary>Plakaty tytułów, których nie ma na żadnym serwerze. Są zapisane tak jak okładki z serwerów.</summary>
    public static readonly PhotoTable MissingPosters = new("catalog.media", "media_id", "poster", "w342", AskedPosters.Limits, Save: """
        WITH saved AS (INSERT INTO catalog.covers (sha256, picture) VALUES ($3, $3) ON CONFLICT DO NOTHING)
        UPDATE catalog.media SET cover_sha256 = $3, cover_instance_id = NULL, poster_at = now(), poster_next_at = NULL, poster_tries = 0
        WHERE media_id = $1 AND poster_path = $2 AND from_tmdb AND NOT 'cover' = ANY (manual_fields)
        """, First: "added_by <> 'request',",
        // Na ten plakat czeka tytuł, którego jeszcze nie widać.
        Later: "CASE WHEN incomplete THEN now() + interval '1 day' END", Done: "SELECT catalog.complete_titles(ARRAY[$1])");
}

/// <summary>Pobiera zdjęcia osób ze strony, którą ktoś otworzył, albo plakat tytułu, o który ktoś prosi. Niczego na zapas nie bierze.</summary>
public sealed class PhotoProcessor(PhotoTable table, NpgsqlDataSource catalog, PictureLibrary pictures, TmdbLimiter limiter, IConfiguration configuration, ILogger<PhotoProcessor> logger) : IDisposable
{
    private readonly ImageSource _images = new(configuration, limiter, table.Size, 4 * 1024 * 1024, table.Limits);

    public async Task<ImageResult> ProcessNextAsync(CancellationToken cancellationToken)
    {
        // Bez miejsca na obrazek nie ma po co pytać TMDB.
        if (pictures.Problem is not null) return ImageResult.Nothing;
        var (name, key, photo, _, limits, save, first, unless, larger, later, done) = table;
        // Trzy próby: od razu, po 10 i po 30 minutach. Potem dopiero wtedy, gdy ktoś znowu odświeży dane.
        var taken = await catalog.QueryAsync(
            $"""
            UPDATE {name} SET {photo}_tries = {photo}_tries + 1,
                {photo}_next_at = CASE WHEN {photo}_tries < 2 THEN now() + interval '10 minutes' * power(3, {photo}_tries) ELSE {later} END
            WHERE {key} = (
                SELECT {key} FROM {name} WHERE {photo}_next_at <= now() AND {photo}_path IS NOT NULL AND (SELECT enabled AND NOT paused FROM catalog.vod_settings) AND NOT {unless}
                ORDER BY {first} {photo}_next_at LIMIT 1 FOR UPDATE SKIP LOCKED)
            RETURNING {key}, {photo}_path
            """, row => (Id: row.GetValue(0), Path: row.GetString(1)), cancellationToken);
        if (taken.Count == 0) return ImageResult.Nothing;

        var (id, path) = taken[0];
        // Z większego obrazu zrobimy mały bez pytania Internetu.
        var known = larger is null ? null : (await catalog.QueryAsync(larger, row => row.GetString(0), cancellationToken, id, path)).FirstOrDefault() is { } sha256
            ? await pictures.ReadAsync(sha256, cancellationToken) : null;
        var small = known is null ? null : await SafeImage.ConvertAsync(known, limits, cancellationToken);
        var (result, reason, image) = small is null ? await _images.GetAsync(path, cancellationToken) : (ImageResult.Saved, null, small);
        if (image is null)
        {
            logger.LogWarning("Nie udało się pobrać obrazu {Path}: {Reason}", path, reason);
            if (result != ImageResult.Rejected) return result;
            await catalog.ExecuteAsync($"UPDATE {name} SET {photo}_next_at = NULL WHERE {key} = $1 AND {photo}_path = $2", cancellationToken, id, path);
            if (done is not null) await catalog.ExecuteAsync(done, cancellationToken, id);
            return result;
        }

        await catalog.ExecuteAsync(save ?? $"UPDATE {name} SET {photo} = $3, {photo}_at = now(), {photo}_next_at = NULL, {photo}_tries = 0 WHERE {key} = $1 AND {photo}_path = $2", cancellationToken, id, path, await pictures.SaveAsync(image, cancellationToken));
        if (done is not null) await catalog.ExecuteAsync(done, cancellationToken, id);
        return ImageResult.Saved;
    }

    public void Dispose() => _images.Dispose();
}
