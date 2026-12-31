using System.Security.Cryptography;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Calendar;

/// <param name="Kinds">cinema, digital, tv przy filmie i air przy serialu. Puste: bez premier publicznych.</param>
/// <param name="Server">Pojawienie się na serwerach tej osoby.</param>
/// <param name="Whole">Serial: dopiero cały sezon.</param>
/// <param name="Subscribed">Pojawienie się w serwisie, który ta osoba opłaca.</param>
public sealed record TrackChoice(string[] Kinds, bool Server, bool Whole, bool Subscribed = false);

/// <param name="Season">0: cały tytuł.</param>
public sealed record Track(Guid? MediaId, int Season, int? CollectionId, TrackChoice Choice);

/// <summary>Wszystko, co ktoś śledzi, razem z częściami kolekcji.</summary>
public sealed class Tracked(List<(Guid MediaId, int Season, string[] Kinds, int? Collection)> rows)
{
    private readonly ILookup<Guid, (int Season, string[] Kinds, int? Collection)> _titles = rows.ToLookup(row => row.MediaId, row => (row.Season, row.Kinds, row.Collection));

    public Guid[] Titles => [.. _titles.Select(title => title.Key)];

    /// <summary>Kto wybrał rodzaje premier, widzi jako śledzone tylko je. Kto śledzi samo pojawienie się na serwerze, widzi wszystkie.</summary>
    public bool Covers(Premiere entry) => _titles[entry.MediaId].Any(track => (track.Season == 0 || track.Season == entry.Season) && Wants(track.Kinds, entry.Kind));

    public bool Covers(CalendarEntry entry) => _titles[entry.MediaId].Any(track => (track.Season == 0 || track.Season == entry.Season) && entry.Kinds.Any(kind => Wants(track.Kinds, kind)));

    public Guid[] PartsOf(int collection) => [.. rows.Where(row => row.Collection == collection).Select(row => row.MediaId)];

    public static bool Wants(string[] kinds, string kind) => kinds.Length == 0 || kind == "release" || kinds.Contains(kind);
}

/// <summary>
/// Śledzenie premier. Każde zapytanie dotyczy tylko zalogowanego i nie ma tu wyjątku dla administratorów.
/// Nie zapisujemy go w dzienniku, a tytuł jest zawsze w treści żądania, żeby nie trafił do logów WWW.
/// </summary>
public sealed class Tracking([FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database, [FromKeyedServices(DbRole.Identity)] NpgsqlDataSource identity)
{
    public const int MaxTracks = 2000;
    public static readonly string[] FilmKinds = ["cinema", "digital", "tv"], SeriesKinds = ["air"];

    /// <summary>Dzisiejszy dzień tej osoby. Strefa jest ta sama co przy mailach.</summary>
    public async Task<DateOnly> TodayAsync(Guid viewer, CancellationToken cancellationToken) => (await database.QueryAsync(
        "SELECT (now() AT TIME ZONE coalesce((SELECT time_zone FROM user_data.mail_preferences WHERE user_id = $1), 'Europe/Warsaw'))::date", row => row.GetFieldValue<DateOnly>(0), cancellationToken, viewer)).Single();

    public async Task<Tracked> TrackedAsync(Guid viewer, CancellationToken cancellationToken) => new(await database.QueryAsync(
        "SELECT media_id, season, kinds, collection_id FROM user_data.tracked($1)", row => (row.GetGuid(0), row.GetInt32(1), row.GetFieldValue<string[]>(2), row.Nullable<int?>(3)), cancellationToken, viewer));

    /// <param name="mediaId">Tylko ten tytuł. Null: wszystkie.</param>
    public Task<List<Track>> ListAsync(Guid viewer, Guid? mediaId, CancellationToken cancellationToken) => database.QueryAsync(
        "SELECT media_id, season, collection_id, kinds, server, whole, subscribed FROM user_data.tracks WHERE user_id = $1 AND ($2::uuid IS NULL OR media_id = $2) ORDER BY created_at DESC, media_id, season",
        row => new Track(row.Nullable<Guid?>(0), row.GetInt32(1), row.Nullable<int?>(2), new TrackChoice(row.GetFieldValue<string[]>(3), row.GetBoolean(4), row.GetBoolean(5), row.GetBoolean(6))), cancellationToken, viewer, mediaId);

    public async Task<TrackChoice> DefaultsAsync(Guid viewer, CancellationToken cancellationToken) => (await database.QueryAsync(
        "SELECT track_kinds, track_server, track_whole, track_subscribed FROM user_data.preferences WHERE user_id = $1", row => new TrackChoice(row.GetFieldValue<string[]>(0), row.GetBoolean(1), row.GetBoolean(2), row.GetBoolean(3)), cancellationToken, viewer))
        .DefaultIfEmpty(new TrackChoice([.. FilmKinds, .. SeriesKinds], true, false)).Single();

    public Task SaveDefaultsAsync(Guid viewer, TrackChoice choice, CancellationToken cancellationToken) => database.ExecuteAsync(
        """
        INSERT INTO user_data.preferences (user_id, track_kinds, track_server, track_whole, track_subscribed) VALUES ($1, $2, $3, $4, $5)
        ON CONFLICT (user_id) DO UPDATE SET track_kinds = excluded.track_kinds, track_server = excluded.track_server, track_whole = excluded.track_whole, track_subscribed = excluded.track_subscribed
        """, cancellationToken, viewer, choice.Kinds, choice.Server, choice.Whole, choice.Subscribed);

    /// <returns>False, gdy lista jest pełna.</returns>
    public async Task<bool> SaveAsync(Guid viewer, Track track, CancellationToken cancellationToken)
    {
        // Rozszerzenie wyboru liczy się od teraz, żeby nie wróciły zdarzenia sprzed zmiany.
        var target = track.MediaId is null ? "(user_id, collection_id) WHERE collection_id IS NOT NULL" : "(user_id, media_id, season) WHERE media_id IS NOT NULL";
        var saved = await database.ExecuteAsync(
            $"""
            INSERT INTO user_data.tracks AS t (user_id, media_id, season, collection_id, kinds, server, whole, subscribed)
            SELECT $1, $2, $3, $4, $5, $6, $7, $8 WHERE (SELECT count(*) FROM user_data.tracks WHERE user_id = $1) < {MaxTracks}
                OR EXISTS (SELECT FROM user_data.tracks WHERE user_id = $1 AND media_id IS NOT DISTINCT FROM $2 AND season = $3 AND collection_id IS NOT DISTINCT FROM $4)
            ON CONFLICT {target} DO UPDATE SET kinds = excluded.kinds, server = excluded.server, whole = excluded.whole, subscribed = excluded.subscribed,
                created_at = CASE WHEN excluded.kinds <@ t.kinds AND excluded.server <= t.server AND excluded.subscribed <= t.subscribed AND excluded.whole = t.whole THEN t.created_at ELSE now() END
            """, cancellationToken, viewer, track.MediaId, track.Season, track.CollectionId, track.Choice.Kinds, track.Choice.Server, track.Choice.Whole, track.Choice.Subscribed);
        if (saved == 0) return false;
        var titles = track.CollectionId is { } collection ? (await TrackedAsync(viewer, cancellationToken)).PartsOf(collection) : [track.MediaId!.Value];
        await database.ExecuteAsync("SELECT user_data.hurry($1)", cancellationToken, titles);
        return true;
    }

    public Task StopAsync(Guid viewer, Guid? mediaId, int season, int? collectionId, CancellationToken cancellationToken) => database.ExecuteAsync(
        "DELETE FROM user_data.tracks WHERE user_id = $1 AND media_id IS NOT DISTINCT FROM $2 AND season = $3 AND collection_id IS NOT DISTINCT FROM $4", cancellationToken, viewer, mediaId, season, collectionId);

    /// <summary>Trwające seriale, które ta osoba ogląda, a ich nie śledzi.</summary>
    public Task<List<Guid>> WorthAsync(Guid viewer, CancellationToken cancellationToken) =>
        database.QueryAsync("SELECT user_data.worth_tracking($1)", row => row.GetGuid(0), cancellationToken, viewer);

    // ---------- prywatny adres kalendarza ----------

    public async Task<DateTime?> LinkSinceAsync(Guid viewer, CancellationToken cancellationToken) => (await database.QueryAsync(
        "SELECT created_at FROM user_data.calendar_links WHERE user_id = $1", row => (DateTime?)row.GetDateTime(0), cancellationToken, viewer)).FirstOrDefault();

    /// <summary>Nowy adres. Poprzedni od razu przestaje działać.</summary>
    public async Task<string> NewLinkAsync(Guid viewer, CancellationToken cancellationToken)
    {
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        await database.ExecuteAsync(
            "INSERT INTO user_data.calendar_links (user_id, token_hash) VALUES ($1, $2) ON CONFLICT (user_id) DO UPDATE SET token_hash = excluded.token_hash, created_at = now()", cancellationToken, viewer, Hash(token));
        return token;
    }

    public Task RevokeLinkAsync(Guid viewer, CancellationToken cancellationToken) => database.ExecuteAsync("DELETE FROM user_data.calendar_links WHERE user_id = $1", cancellationToken, viewer);

    /// <summary>Czyj to kalendarz i w jakim języku. Null, gdy adres nie działa albo konto jest zablokowane.</summary>
    public async Task<(Guid UserId, string Language)?> OwnerAsync(string token, CancellationToken cancellationToken)
    {
        if (token.Length != 64) return null;
        var found = await database.QueryAsync(
            "SELECT l.user_id, coalesce(p.language, 'pl') FROM user_data.calendar_links l LEFT JOIN user_data.mail_preferences p USING (user_id) WHERE l.token_hash = $1",
            row => (UserId: row.GetGuid(0), Language: row.GetString(1)), cancellationToken, Hash(token));
        if (found.Count == 0) return null;
        var active = await identity.QueryAsync("SELECT true FROM identity.users WHERE user_id = $1 AND blocked_at IS NULL", row => row.GetBoolean(0), cancellationToken, found[0].UserId);
        return active.Count == 0 ? null : found[0];
    }

    private static byte[] Hash(string token) => SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(token));
}
