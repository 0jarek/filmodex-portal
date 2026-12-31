using System.Text.Json;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Worker.Vod;

/// <summary>
/// Tytuły, o które ktoś chce poprosić, osoby, których stronę ktoś otworzył, i części kolekcji. Pyta po jednym, w tym samym limicie co skany.
/// Kolekcje są ostatnie, bo na resztę ktoś czeka.
/// </summary>
public sealed class DetailProcessor(NpgsqlDataSource catalog, SourceKey keys, TmdbClient tmdb, TmdbLimiter limiter, SourceState state, ILogger<DetailProcessor> logger)
{
    /// <summary>Po tylu nieudanych próbach osoba czeka, aż ktoś znowu otworzy jej stronę.</summary>
    private const int MaxAttempts = 3;
    private readonly SourceGate _gate = new(keys, limiter, state, SourceTables.Tmdb.Service, TmdbLimiter.Api, logger);

    /// <returns>False, gdy teraz nie ma o co pytać.</returns>
    public async Task<bool> ProcessNextAsync(CancellationToken cancellationToken) =>
        await state.MayAskAsync(cancellationToken) && (await AskedAsync(cancellationToken) ?? await PersonAsync(cancellationToken) ?? await CollectionAsync(cancellationToken) ?? false);

    /// <summary>Null, gdy nikt na nic nie czeka. Próba jest zaliczana od razu, więc po awarii workera nic nie zawiśnie.</summary>
    private async Task<bool?> PersonAsync(CancellationToken cancellationToken)
    {
        var taken = await catalog.QueryAsync(
            """
            UPDATE catalog.person_details SET attempts = attempts + 1, next_try_at = now() + interval '1 minute' * power(5, least(attempts, 4))
            WHERE person_id = (SELECT person_id FROM catalog.person_details WHERE wanted_at IS NOT NULL AND next_try_at <= now() ORDER BY wanted_at LIMIT 1 FOR UPDATE SKIP LOCKED)
            RETURNING person_id
            """, row => row.GetInt32(0), cancellationToken);
        if (taken.Count == 0) return null;

        var id = taken[0];
        var asked = await _gate.AskAsync(async (key, turn) => await SavePersonAsync(id, await tmdb.PersonAsync(id, keys.Open(key), turn, cancellationToken), cancellationToken), null, cancellationToken);
        if (asked is Asked.Paused or Asked.Stopped)
            await catalog.ExecuteAsync("UPDATE catalog.person_details SET attempts = greatest(0, attempts - 1), next_try_at = now() WHERE person_id = $1", cancellationToken, id);
        if (asked == Asked.Unavailable)
            await catalog.ExecuteAsync("UPDATE catalog.person_details SET wanted_at = NULL WHERE person_id = $1 AND attempts >= $2", cancellationToken, id, MaxAttempts);
        return asked == Asked.Done;
    }

    private async Task<bool?> AskedAsync(CancellationToken cancellationToken)
    {
        var taken = await catalog.QueryAsync(
            """
            UPDATE catalog.asked_titles SET attempts = attempts + 1, next_try_at = now() + interval '1 minute' * power(5, least(attempts, 4))
            WHERE asked_id = (SELECT asked_id FROM catalog.asked_titles WHERE wanted_at IS NOT NULL AND next_try_at <= now() ORDER BY wanted_at LIMIT 1 FOR UPDATE SKIP LOCKED)
            RETURNING asked_id, type, tmdb_id, imdb_id
            """, row => (Id: row.GetGuid(0), Type: row.Nullable<string>(1), Tmdb: row.Nullable<int?>(2), Imdb: row.Nullable<string>(3)), cancellationToken);
        if (taken.Count == 0) return null;

        var (id, type, tmdbId, imdbId) = taken[0];
        var asked = await _gate.AskAsync(async (key, turn) => await SaveAskedAsync(id, await tmdb.AskedAsync(type, tmdbId, imdbId, keys.Open(key), turn, cancellationToken), cancellationToken), null, cancellationToken);
        if (asked is Asked.Paused or Asked.Stopped)
            await catalog.ExecuteAsync("UPDATE catalog.asked_titles SET attempts = greatest(0, attempts - 1), next_try_at = now() WHERE asked_id = $1", cancellationToken, id);
        if (asked == Asked.Unavailable)
            await catalog.ExecuteAsync("UPDATE catalog.asked_titles SET wanted_at = NULL WHERE asked_id = $1 AND attempts >= $2", cancellationToken, id, MaxAttempts);
        return asked == Asked.Done;
    }

    private async Task SaveAskedAsync(Guid id, AskedResult? title, CancellationToken cancellationToken)
    {
        await using var connection = await catalog.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (title is not null)
        {
            // Numer z IMDb mógł okazać się tytułem, który ktoś już podał linkiem do TMDB. Wtedy oba wpisy to jeden tytuł.
            var known = await transaction.QueryAsync("SELECT asked_id FROM catalog.asked_titles WHERE type = $1 AND tmdb_id = $2 AND asked_id <> $3 FOR UPDATE",
                row => row.GetGuid(0), cancellationToken, title.Type, title.TmdbId, id);
            if (known is [var same])
            {
                await transaction.ExecuteAsync("UPDATE catalog.asked_titles SET same_as = $2, wanted_at = NULL, attempts = 0, next_try_at = now(), checked_at = now(), found = true WHERE asked_id = $1", cancellationToken, id, same);
                id = same;
            }
        }

        await transaction.ExecuteAsync(
            """
            UPDATE catalog.asked_titles SET wanted_at = NULL, attempts = 0, next_try_at = now(), checked_at = now(), found = $2,
                type = coalesce(type, $3), tmdb_id = coalesce(tmdb_id, $4), imdb_id = coalesce($5, imdb_id), title_pl = $6, title_en = $7, year = $8, seasons = $9::jsonb, original_title = $11,
                poster_next_at = CASE WHEN $10::text IS NULL OR poster_path = $10 AND poster IS NOT NULL THEN NULL ELSE now() END, poster_tries = 0,
                poster = CASE WHEN poster_path = $10 THEN poster END, poster_at = CASE WHEN poster_path = $10 THEN poster_at END, poster_path = $10
            WHERE asked_id = $1
            """, cancellationToken, id, title is not null, title?.Type, title?.TmdbId, title?.ImdbId, title?.TitlePl, title?.TitleEn, title?.Year,
            JsonSerializer.Serialize(title?.Seasons ?? [], JsonSerializerOptions.Web), title?.Poster, title?.Original);
        await transaction.CommitAsync(cancellationToken);
        // Prośba mogła wyjść, zanim link był sprawdzony. Osobno, bo to zmienia katalog. Po awarii zrobi to sprzątanie.
        await catalog.ExecuteAsync("SELECT catalog.add_requested($1)", cancellationToken, id);
    }

    private async Task SavePersonAsync(int id, PersonResult? person, CancellationToken cancellationToken)
    {
        await using var connection = await catalog.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await transaction.ExecuteAsync("UPDATE catalog.person_details SET wanted_at = NULL, attempts = 0, next_try_at = now() WHERE person_id = $1", cancellationToken, id);
        // Osoby, której TMDB już nie zna, nie pytamy ponownie przez dobę, a tytuły na jej stronie zostają.
        await transaction.ExecuteAsync(
            """
            INSERT INTO catalog.person_biographies (person_id, fetched_at, text_pl, text_en) SELECT person_id, now(), $2, $3 FROM catalog.persons WHERE person_id = $1
            ON CONFLICT (person_id) DO UPDATE SET fetched_at = excluded.fetched_at, text_pl = excluded.text_pl, text_en = excluded.text_en
            """, cancellationToken, id, person?.BiographyPl, person?.BiographyEn);
        // Po samą biografię pytamy nawet codziennie. Daty odświeżamy przy tym najwyżej raz na miesiąc.
        await transaction.ExecuteAsync(
            """
            UPDATE catalog.person_details SET checked_at = now(), birthday = $2, deathday = $3, birthplace = $4
            WHERE person_id = $1 AND (checked_at IS NULL OR checked_at <= now() - interval '30 days')
            """, cancellationToken, id, person?.Birthday, person?.Deathday, person?.Birthplace);
        // Zdjęcie pobieramy raz. Nowe tylko wtedy, gdy nie ma żadnego albo to, które jest, oznaczono jako błędne.
        await transaction.ExecuteAsync(
            """
            UPDATE catalog.person_details d SET photo = NULL, photo_at = NULL, photo_path = $2, photo_next_at = now(), photo_tries = 0
            WHERE person_id = $1 AND $2::text IS NOT NULL AND NOT EXISTS (SELECT FROM catalog.wrong_photos w WHERE w.person_id = $1 AND w.path = $2)
                AND (photo IS NULL OR EXISTS (SELECT FROM catalog.wrong_photos w WHERE w.person_id = $1 AND w.path = d.photo_path))
            """, cancellationToken, id, person?.Photo);
        if (person is not null)
            await transaction.ExecuteAsync("UPDATE catalog.persons SET name = $2, department = $3, profile_path = $4, gender = $5 WHERE person_id = $1", cancellationToken, id, person.Name, person.Department, person.Photo, (short?)person.Gender);
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task<bool?> CollectionAsync(CancellationToken cancellationToken)
    {
        // Kolekcji, z której nic już nie ma w katalogu, nie odświeżamy.
        var taken = await catalog.QueryAsync(
            """
            UPDATE catalog.film_collections SET attempts = attempts + 1, next_check_at = now() + least(interval '1 day', interval '10 minutes' * power(3, least(attempts, 10)))
            WHERE collection_id = (
                SELECT collection_id FROM catalog.film_collections c WHERE next_check_at <= now() AND EXISTS (SELECT FROM catalog.vod_checks v WHERE v.collection_id = c.collection_id)
                ORDER BY next_check_at LIMIT 1 FOR UPDATE SKIP LOCKED)
            RETURNING collection_id
            """, row => row.GetInt32(0), cancellationToken);
        if (taken.Count == 0) return null;

        var id = taken[0];
        var asked = await _gate.AskAsync(async (key, turn) => await SaveCollectionAsync(id, await tmdb.CollectionAsync(id, keys.Open(key), turn, cancellationToken), cancellationToken), null, cancellationToken);
        if (asked is Asked.Paused or Asked.Stopped)
            await catalog.ExecuteAsync("UPDATE catalog.film_collections SET attempts = greatest(0, attempts - 1), next_check_at = now() WHERE collection_id = $1", cancellationToken, id);
        return asked == Asked.Done;
    }

    private async Task SaveCollectionAsync(int id, CollectionResult? collection, CancellationToken cancellationToken)
    {
        await using var connection = await catalog.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Losowy termin, żeby kolekcje z jednego dużego skanu nie wróciły jako fala.
        await transaction.ExecuteAsync(
            """
            UPDATE catalog.film_collections SET name_pl = $2, name_en = $3, attempts = 0, checked_at = now(), next_check_at = now() + interval '60 days' + random() * interval '20 days'
            WHERE collection_id = $1
            """, cancellationToken, id, collection?.NamePl, collection?.NameEn);
        await transaction.ExecuteAsync("DELETE FROM catalog.collection_parts WHERE collection_id = $1", cancellationToken, id);
        var parts = collection?.Parts ?? [];
        await transaction.ExecuteAsync(
            """
            INSERT INTO catalog.collection_parts (collection_id, tmdb_id, title_pl, title_en, original_title, released, position)
            SELECT $1, * FROM unnest($2::int[], $3::text[], $4::text[], $5::text[], $6::date[]) WITH ORDINALITY
            """, cancellationToken, id, parts.Select(part => part.TmdbId).ToArray(), parts.Select(part => part.TitlePl).ToArray(), parts.Select(part => part.TitleEn).ToArray(), parts.Select(part => part.Original).ToArray(), parts.Select(part => part.Released).ToArray());
        await transaction.CommitAsync(cancellationToken);
        // Bez dodatkowych zapytań. Dane każdej części pobierze zwykła kolejka tytułów.
        await catalog.ExecuteAsync("SELECT catalog.add_parts($1)", cancellationToken, id);
    }
}
