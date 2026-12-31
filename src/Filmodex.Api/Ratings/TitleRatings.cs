using System.Security.Claims;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Ratings;

public sealed record RankingRequest(string[]? By, int? MinVotes);

/// <summary>Oceny z zewnątrz na stronie tytułu i zapamiętany wybór rankingu.</summary>
public sealed class TitleRatings(
    [FromKeyedServices(DbRole.Search)] NpgsqlDataSource search, [FromKeyedServices(DbRole.Catalog)] NpgsqlDataSource catalog, [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource identity)
{
    /// <summary>Po tylu godzinach otwarcie strony odświeża znalezione oceny. Tytuł bez ocen czeka tylko najkrótszy odstęp z ustawień.</summary>
    private const int OldHours = 72;

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/movies/{mediaId:guid}/ratings", async Task<IResult> (Guid mediaId, TitleRatings ratings, CancellationToken cancellationToken) =>
            await ratings.FindAsync(mediaId, cancellationToken) is { } found ? Results.Ok(found) : new ApiError(404, "not_found", "Nie ma takiego tytułu."));
        app.MapGet("/api/ranking", (ClaimsPrincipal user, TitleRatings ratings, CancellationToken cancellationToken) => ratings.ChoiceAsync(user.Id(), cancellationToken));
        app.MapPut("/api/ranking", async Task<IResult> (RankingRequest request, ClaimsPrincipal user, TitleRatings ratings, CancellationToken cancellationToken) =>
        {
            if (request.By is not { Length: > 0 } by || by.Except(RatingSource.Names).Any() || by.Distinct().Count() != by.Length) return new ApiError(422, "invalid_data", "Nieznane źródło ocen.", "by");
            if (request.MinVotes is < 0) return new ApiError(422, "invalid_data", "Liczba głosów nie może być ujemna.", "minVotes");
            await ratings.SaveChoiceAsync(user.Id(), by, request.MinVotes, cancellationToken);
            return Results.NoContent();
        });
    }

    private async Task<object?> FindAsync(Guid mediaId, CancellationToken cancellationToken)
    {
        var title = (await search.QueryAsync(
            """
            SELECT type, (SELECT value FROM catalog.external_ids WHERE media_id = m.media_id AND provider = 'imdb'), (SELECT value FROM catalog.external_ids WHERE media_id = m.media_id AND provider = 'tmdb')
            FROM catalog.media m WHERE media_id = $1 AND hidden_at IS NULL
            """, row => (Type: row.GetString(0), Imdb: row.Nullable<string>(1), Tmdb: row.Nullable<string>(2)), cancellationToken, mediaId)).FirstOrDefault();
        if (title.Type is null) return null;

        // Sama strona niczego nie pobiera. Zapisuje tylko, że ktoś czeka, a o resztę dba worker.
        await catalog.ExecuteAsync(
            $"""
            INSERT INTO catalog.mdblist_checks AS c (media_id, wanted_at)
            SELECT t.media_id, now() FROM catalog.mdblist_titles t CROSS JOIN catalog.mdblist_settings s
            WHERE t.media_id = $1 AND s.enabled AND NOT s.paused AND NOT EXISTS (
                SELECT FROM catalog.mdblist_checks k WHERE k.media_id = t.media_id AND (k.wanted_at IS NOT NULL OR k.claimed_until > now()
                    OR k.lookup = t.lookup AND k.checked_at > now() - make_interval(hours => greatest(s.min_hours, CASE WHEN k.found THEN {OldHours} ELSE 0 END))))
            ON CONFLICT (media_id) DO UPDATE SET wanted_at = now(), attempts = 0 WHERE c.wanted_at IS NULL
            """, cancellationToken, mediaId);
        var waiting = (await catalog.QueryAsync(
            """
            SELECT EXISTS (SELECT FROM catalog.mdblist_checks c CROSS JOIN catalog.mdblist_settings s WHERE c.media_id = $1 AND (c.wanted_at IS NOT NULL OR c.claimed_until > now())
                AND s.enabled AND NOT s.paused AND (s.paused_until IS NULL OR s.paused_until <= now()) AND (s.resets_at <= now() OR s.reserve_used < s.reserve_limit AND coalesce(s.account_left, 1) > 0))
            """, row => row.GetBoolean(0), cancellationToken, mediaId)).Single();
        var rows = await search.QueryAsync("SELECT source, value, votes, origin FROM catalog.source_ratings WHERE media_id = $1 AND origin IN ('imdb', 'mdblist')",
            row => (Source: RatingSource.Of(row.GetString(0)), Value: row.GetDecimal(1), Votes: row.Nullable<int?>(2), Origin: row.GetString(3)), cancellationToken, mediaId);
        return new
        {
            ratings = rows.OrderBy(row => Array.IndexOf(RatingSource.All, row.Source)).Select(row => new
            {
                source = row.Source.Name, value = row.Source.Native(row.Value), scale = row.Source.Scale, votes = row.Votes, url = row.Source.Link(title.Type, title.Imdb, title.Tmdb),
                // imdb albo mdblist: od tego zależy wymagany podpis.
                origin = row.Origin,
            }),
            // Worker właśnie ma je dosłać, więc strona może za chwilę zapytać ponownie.
            waiting,
        };
    }

    /// <summary>Jakie źródła są, ile tytułów mają i co ta osoba ostatnio wybrała.</summary>
    private async Task<object> ChoiceAsync(Guid userId, CancellationToken cancellationToken)
    {
        var counts = (await search.QueryAsync(
            """
            SELECT r.source, count(*) FILTER (WHERE m.type = 'movie')::int, count(*) FILTER (WHERE m.type = 'series')::int,
                bool_or(r.origin = 'mdblist' AND m.type = 'movie'), bool_or(r.origin = 'mdblist' AND m.type = 'series')
            FROM catalog.ratings_of(NULL) r JOIN catalog.media m USING (media_id) WHERE m.hidden_at IS NULL GROUP BY r.source
            """, row => (Source: row.GetString(0), Movies: row.GetInt32(1), Series: row.GetInt32(2), Mdblist: new { movie = row.GetBoolean(3), series = row.GetBoolean(4) }), cancellationToken)).ToDictionary(row => row.Source);
        var total = (await search.QueryAsync("SELECT count(*) FILTER (WHERE type = 'movie')::int, count(*) FILTER (WHERE type = 'series')::int FROM catalog.media WHERE hidden_at IS NULL",
            row => new { movie = row.GetInt32(0), series = row.GetInt32(1) }, cancellationToken)).Single();
        var (by, votes) = (await identity.QueryAsync("SELECT ranking_by, ranking_votes FROM identity.users WHERE user_id = $1", row => (row.Nullable<string[]>(0), row.Nullable<int?>(1)), cancellationToken, userId)).Single();
        // Źródło mogło od tego czasu zniknąć, na przykład razem z kluczem.
        string[] chosen = [.. (by ?? []).Where(counts.ContainsKey)];
        return new
        {
            sources = RatingSource.Names.Where(counts.ContainsKey).Select(name => new { source = name, movie = counts[name].Movies, series = counts[name].Series, fromMdblist = counts[name].Mdblist }),
            total,
            by = chosen.Length > 0 ? chosen : [RatingSource.Complete.FirstOrDefault(counts.ContainsKey) ?? "community"],
            minVotes = chosen.Length > 0 ? votes : null,
            communityVotes = RatingSource.CommunityVotes,
        };
    }

    private Task SaveChoiceAsync(Guid userId, string[] by, int? minVotes, CancellationToken cancellationToken) =>
        identity.ExecuteAsync("UPDATE identity.users SET ranking_by = $2, ranking_votes = $3::int WHERE user_id = $1", cancellationToken, userId, by, minVotes);
}
