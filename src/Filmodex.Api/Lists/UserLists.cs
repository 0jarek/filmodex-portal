using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using Filmodex.Api.Calendar;
using Filmodex.Api.Http;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Lists;

public sealed record ListAuthor(Guid PersonId, string Name);

/// <param name="What">list: cała lista, text: nazwa, opis i notatki.</param>
public sealed record HiddenList(string What, string Reason, DateTime At);

/// <summary>Lista tak, jak widzi ją pytający.</summary>
/// <param name="Name">Null, gdy tekst ukrył moderator, a pytający nie jest autorem.</param>
/// <param name="Hidden">Tylko dla autora i moderatora. Pozostali widzą najwyżej brak nazwy.</param>
public sealed record ListHead(
    Guid ListId, string? Name, string? Description, string Visibility, bool IsMine, ListAuthor Author, bool Saved, DateTime ChangedAt, HiddenList? Hidden, int Titles, int Saves, string[] Covers)
{
    /// <summary>Notatki znikają razem z nazwą i opisem.</summary>
    [JsonIgnore]
    public bool ShowsText => Name is not null;
}

public sealed record ListEntry(Guid MediaId, int Place, string? Note, string Type, bool IsHidden);

/// <summary>
/// Własne listy filmów i seriali. Kto czyją widzi, decyduje funkcja user_data.readable_lists, także dla administratorów.
/// Lista, której nie wolno zobaczyć, i lista, której nie ma, dają tę samą odpowiedź.
/// </summary>
public sealed class UserLists([FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database, Tracking tracking)
{
    public const int MaxLists = 100, MaxTitles = 1000, MaxSaved = 500, MaxName = 80, MaxDescription = 1000, MaxNote = 300, MaxReason = 300, PageSize = 24;

    public static readonly ApiError NoList = new(404, "unknown_list", "Nie ma takiej listy.");
    private static readonly ApiError NoTitle = new(404, "not_found", "Nie ma takiego tytułu.");
    private static readonly ApiError Full = new(409, "list_titles_full", "Na liście jest już 1000 tytułów.");
    private static readonly ApiError TooMany = new(409, "too_many_lists", "Masz już 100 list.");

    // ---------- odczyt ----------

    /// <param name="source">Funkcja z regułą, kto widzi listę, razem z parametrami od $1 (pytający).</param>
    /// <param name="moderating">Moderator widzi też tekst, który już ukryto, bo decyduje, czy go przywrócić.</param>
    private async Task<List<ListHead>> HeadsAsync(string source, string rest, bool moderating, CancellationToken cancellationToken, params object?[] parameters) => await database.QueryAsync(
        $"""
        WITH chosen AS MATERIALIZED (
            SELECT o.*, row_number() OVER () AS position FROM (SELECT l.*, a.author FROM {source} a JOIN user_data.lists l USING (list_id) {rest}) o
        )
        SELECT l.list_id, l.name, l.description, l.visibility, l.user_id = $1, l.user_id, l.author, EXISTS (SELECT FROM user_data.list_saves s WHERE s.list_id = l.list_id AND s.user_id = $1),
            l.changed_at, l.hidden, l.hidden_why, l.hidden_at, f.titles, f.saves, f.covers
        FROM chosen l JOIN user_data.list_faces(ARRAY(SELECT list_id FROM chosen), $1) f USING (list_id) ORDER BY l.position
        """,
        row =>
        {
            var (mine, hidden) = (row.GetBoolean(4), row.Nullable<string>(9));
            var shows = mine || moderating || hidden is null;
            return new ListHead(row.GetGuid(0), shows ? row.GetString(1) : null, shows ? row.Nullable<string>(2) : null, row.GetString(3), mine, new ListAuthor(row.GetGuid(5), row.GetString(6)), row.GetBoolean(7), row.GetDateTime(8),
                (mine || moderating) && hidden is not null ? new HiddenList(hidden, row.GetString(10), row.GetDateTime(11)) : null, row.GetInt32(12), row.GetInt32(13), row.GetFieldValue<string[]>(14));
        }, cancellationToken, parameters);

    /// <summary>Null: takiej listy nie ma albo pytający nie może jej zobaczyć.</summary>
    /// <param name="moderating">Moderator otwiera listę ze zgłoszeń. Działa tylko dla list publicznych.</param>
    public async Task<ListHead?> FindAsync(Guid viewer, Guid listId, bool moderating, CancellationToken cancellationToken) =>
        (await HeadsAsync(moderating ? "user_data.moderated_lists($2)" : "user_data.readable_lists($1, $2)", "", moderating, cancellationToken, viewer, listId)).FirstOrDefault();

    public async Task<List<ListEntry>> EntriesAsync(ListHead list, CancellationToken cancellationToken) => await database.QueryAsync(
        "SELECT media_id, place, note, type, is_hidden FROM user_data.list_entries($1, $2)",
        row => new ListEntry(row.GetGuid(0), row.GetInt32(1), list.ShowsText ? row.Nullable<string>(2) : null, row.GetString(3), row.GetBoolean(4)), cancellationToken, list.ListId, list.IsMine);

    /// <summary>Własne listy i zapisane cudze. Zapisana lista, której już nie wolno zobaczyć, po prostu znika.</summary>
    public async Task<(List<ListHead> Own, List<ListHead> Saved)> MenuAsync(Guid viewer, CancellationToken cancellationToken)
    {
        var own = HeadsAsync("user_data.readable_lists($1, NULL)", "WHERE l.user_id = $1 ORDER BY l.changed_at DESC, l.list_id", false, cancellationToken, viewer);
        var saved = HeadsAsync("user_data.readable_lists($1, NULL)", "JOIN user_data.list_saves s ON s.list_id = l.list_id AND s.user_id = $1 WHERE l.user_id <> $1 ORDER BY s.saved_at DESC, l.list_id", false, cancellationToken, viewer);
        return (await own, await saved);
    }

    /// <summary>Cudze listy, które ta osoba może zobaczyć. Szuka w nazwie, opisie i nazwie autora, bez wielkości liter i polskich znaków.</summary>
    public async Task<(int Total, List<ListHead> Lists)> BrowseAsync(Guid viewer, string? typed, bool bySaves, int page, CancellationToken cancellationToken)
    {
        var all = await database.QueryAsync(
            $"""
            SELECT l.list_id, CASE WHEN l.hidden IS NULL THEN l.name END, CASE WHEN l.hidden IS NULL THEN l.description END, r.author
            FROM user_data.readable_lists($1, NULL) r JOIN user_data.lists l USING (list_id) WHERE l.user_id <> $1
            ORDER BY {(bySaves ? "(SELECT count(*) FROM user_data.list_saves s WHERE s.list_id = l.list_id) DESC," : "")} l.shared_at DESC, l.list_id
            """, row => (Id: row.GetGuid(0), Text: $"{row.Nullable<string>(1)}\n{row.Nullable<string>(2)}\n{row.GetString(3)}"), cancellationToken, viewer);
        var words = Plain(typed ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Guid[] found = [.. all.Where(list => words.Length == 0 || Plain(list.Text) is var text && words.All(word => text.Contains(word, StringComparison.Ordinal))).Select(list => list.Id)];
        Guid[] shown = [.. found.Skip((page - 1) * PageSize).Take(PageSize)];
        var heads = shown.Length == 0 ? [] : await HeadsAsync("user_data.readable_lists($1, NULL)", "WHERE l.list_id = ANY ($2) ORDER BY array_position($2, l.list_id)", false, cancellationToken, viewer, shown);
        return (found.Length, heads);
    }

    private static string Plain(string text) => string.Concat(text.ToLowerInvariant().Replace('ł', 'l').Normalize(NormalizationForm.FormD)
        .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark));

    /// <summary>Własne listy z odpowiedzią, czy jest na nich ten tytuł.</summary>
    public async Task<IEnumerable<object>> OfTitleAsync(Guid viewer, Guid mediaId, CancellationToken cancellationToken) => await database.QueryAsync<object>(
        """
        SELECT l.list_id, l.name, l.visibility, EXISTS (SELECT FROM user_data.list_titles t WHERE t.list_id = l.list_id AND t.media_id = $2)
        FROM user_data.lists l WHERE l.user_id = $1 ORDER BY l.changed_at DESC, l.list_id
        """, row => new { listId = row.GetGuid(0), name = row.GetString(1), visibility = row.GetString(2), has = row.GetBoolean(3) }, cancellationToken, viewer, mediaId);

    // ---------- własne zmiany ----------

    /// <summary>Blokada osoby na czas zmiany, żeby dwie karty nie ominęły limitu.</summary>
    private static Task LockAsync(NpgsqlTransaction transaction, Guid person, CancellationToken cancellationToken) =>
        transaction.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended($1::text, 7311592037))", cancellationToken, person);

    public async Task<(Guid ListId, ApiError? Error)> CreateAsync(Guid viewer, string name, string? description, string visibility, IReadOnlyCollection<Guid> titles, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await LockAsync(transaction, viewer, cancellationToken);
        var made = await transaction.QueryAsync(
            $"""
            INSERT INTO user_data.lists (user_id, name, description, visibility, shared_at) SELECT $1, $2, $3, $4, CASE WHEN $4 <> 'me' THEN now() END
            WHERE (SELECT count(*) FROM user_data.lists WHERE user_id = $1) < {MaxLists} RETURNING list_id
            """, row => row.GetGuid(0), cancellationToken, viewer, name, description, visibility);
        if (made is not [var id]) return (default, TooMany);
        await transaction.ExecuteAsync("INSERT INTO user_data.list_titles (list_id, media_id, place) SELECT $1, t.id, t.place FROM unnest($2::uuid[]) WITH ORDINALITY t(id, place)", cancellationToken, id, titles.ToArray());
        await transaction.CommitAsync(cancellationToken);
        return (id, null);
    }

    /// <summary>Własna kopia widocznej listy: nazwa, tytuły i kolejność. Opis i notatki napisał ktoś inny, więc ich nie ma.</summary>
    public async Task<(Guid ListId, ApiError? Error)> CopyAsync(Guid viewer, Guid listId, string fallback, CancellationToken cancellationToken) =>
        await FindAsync(viewer, listId, false, cancellationToken) is not { } list ? (default, NoList)
            : await CreateAsync(viewer, list.Name ?? fallback, null, "me", [.. (await EntriesAsync(list, cancellationToken)).Select(entry => entry.MediaId)], cancellationToken);

    public async Task<ApiError?> SaveAsync(Guid viewer, Guid listId, string name, string? description, string visibility, CancellationToken cancellationToken) => await database.ExecuteAsync(
        """
        UPDATE user_data.lists SET name = $3, description = $4, changed_at = CASE WHEN (name, description) IS DISTINCT FROM ($3, $4) THEN now() ELSE changed_at END,
            visibility = $5, shared_at = CASE WHEN $5 = 'me' THEN NULL ELSE coalesce(shared_at, now()) END
        WHERE user_id = $1 AND list_id = $2
        """, cancellationToken, viewer, listId, name, description, visibility) > 0 ? null : NoList;

    public async Task<ApiError?> DeleteAsync(Guid viewer, Guid listId, CancellationToken cancellationToken) =>
        await database.ExecuteAsync("DELETE FROM user_data.lists WHERE user_id = $1 AND list_id = $2", cancellationToken, viewer, listId) > 0 ? null : NoList;

    /// <summary>Zmiana we własnej liście. Blokada wiersza ustawia równoczesne zmiany po kolei.</summary>
    private async Task<ApiError?> ChangeAsync(Guid viewer, Guid listId, Func<NpgsqlTransaction, Task<ApiError?>> change, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if ((await transaction.QueryAsync("SELECT true FROM user_data.lists WHERE user_id = $1 AND list_id = $2 FOR UPDATE", row => true, cancellationToken, viewer, listId)).Count == 0) return NoList;
        if (await change(transaction) is { } error) return error;
        await transaction.ExecuteAsync("UPDATE user_data.lists SET changed_at = now() WHERE list_id = $1", cancellationToken, listId);
        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    /// <summary>Nowy tytuł idzie na koniec. Drugie dodanie niczego nie zmienia.</summary>
    public Task<ApiError?> AddAsync(Guid viewer, Guid listId, Guid mediaId, CancellationToken cancellationToken) => ChangeAsync(viewer, listId, async transaction =>
        await transaction.ExecuteAsync(
            $"""
            INSERT INTO user_data.list_titles (list_id, media_id, place) SELECT $1, $2, coalesce(max(place), 0) + 1 FROM user_data.list_titles WHERE list_id = $1 HAVING count(*) < {MaxTitles}
            ON CONFLICT DO NOTHING
            """, cancellationToken, listId, mediaId) > 0
        || (await transaction.QueryAsync("SELECT true FROM user_data.list_titles WHERE list_id = $1 AND media_id = $2", row => true, cancellationToken, listId, mediaId)).Count > 0 ? null : Full, cancellationToken);

    public Task<ApiError?> TakeOutAsync(Guid viewer, Guid listId, Guid mediaId, CancellationToken cancellationToken) => ChangeAsync(viewer, listId, async transaction =>
    {
        await transaction.ExecuteAsync("DELETE FROM user_data.list_titles WHERE list_id = $1 AND media_id = $2", cancellationToken, listId, mediaId);
        return null;
    }, cancellationToken);

    /// <param name="note">Null usuwa notatkę.</param>
    public Task<ApiError?> NoteAsync(Guid viewer, Guid listId, Guid mediaId, string? note, CancellationToken cancellationToken) => ChangeAsync(viewer, listId, async transaction =>
        await transaction.ExecuteAsync("UPDATE user_data.list_titles SET note = $3 WHERE list_id = $1 AND media_id = $2", cancellationToken, listId, mediaId, note) > 0 ? null : NoTitle, cancellationToken);

    /// <summary>Przenosi tytuł na podane miejsce, a resztę przesuwa. Za duży numer to koniec listy.</summary>
    public Task<ApiError?> MoveAsync(Guid viewer, Guid listId, Guid mediaId, int place, CancellationToken cancellationToken) => ChangeAsync(viewer, listId, async transaction =>
        await transaction.ExecuteAsync(
            """
            WITH others AS (SELECT media_id, row_number() OVER (ORDER BY place, media_id) AS n FROM user_data.list_titles WHERE list_id = $1 AND media_id <> $2),
            placed AS (
                SELECT media_id, n + CASE WHEN n >= $3 THEN 1 ELSE 0 END AS n FROM others
                UNION ALL SELECT media_id, least($3, (SELECT count(*) + 1 FROM others)) FROM user_data.list_titles WHERE list_id = $1 AND media_id = $2
            )
            UPDATE user_data.list_titles t SET place = p.n FROM placed p WHERE t.list_id = $1 AND t.media_id = p.media_id AND EXISTS (SELECT FROM user_data.list_titles WHERE list_id = $1 AND media_id = $2)
            """, cancellationToken, listId, mediaId, place) > 0 ? null : NoTitle, cancellationToken);

    /// <summary>Śledzi wszystkie tytuły listy z domyślnym wyborem tej osoby. Już śledzonych nie zmienia.</summary>
    /// <returns>Ile doszło i czy zabrakło miejsca.</returns>
    public async Task<(int Added, bool IsFull)> TrackAsync(Guid viewer, IReadOnlyCollection<ListEntry> entries, CancellationToken cancellationToken)
    {
        var usual = await tracking.DefaultsAsync(viewer, cancellationToken);
        // Ta sama reguła co przy jednym tytule: gdy domyślny wybór o niczym by nie powiedział, włącza się wszystko.
        (string[] Kinds, bool Server) Choose(string[] allowed) => usual.Kinds.Intersect(allowed).ToArray() is var chosen && (chosen.Length > 0 || usual.Server || usual.Subscribed) ? (chosen, usual.Server) : (allowed, true);
        var ids = entries.Where(entry => !entry.IsHidden).ToArray();
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await LockAsync(transaction, viewer, cancellationToken);
        var left = Tracking.MaxTracks - (await transaction.QueryAsync("SELECT count(*)::int FROM user_data.tracks WHERE user_id = $1", row => row.GetInt32(0), cancellationToken, viewer)).Single();
        var known = await transaction.QueryAsync("SELECT DISTINCT media_id FROM user_data.tracks WHERE user_id = $1 AND media_id = ANY ($2)", row => row.GetGuid(0), cancellationToken, viewer, ids.Select(entry => entry.MediaId).ToArray());
        var fresh = ids.Where(entry => !known.Contains(entry.MediaId)).ToArray();
        var added = fresh.Take(Math.Max(0, left)).ToArray();
        foreach (var kind in added.GroupBy(entry => entry.Type))
        {
            var (kinds, server) = Choose(kind.Key == "series" ? Tracking.SeriesKinds : Tracking.FilmKinds);
            await transaction.ExecuteAsync(
                "INSERT INTO user_data.tracks (user_id, media_id, season, kinds, server, whole, subscribed) SELECT $1, id, 0, $3, $4, $5, $6 FROM unnest($2::uuid[]) id ON CONFLICT DO NOTHING", cancellationToken,
                viewer, kind.Select(entry => entry.MediaId).ToArray(), kinds, server, kind.Key == "series" && usual.Whole, usual.Subscribed);
        }

        if (added.Length > 0) await transaction.ExecuteAsync("SELECT user_data.hurry($1)", cancellationToken, added.Select(entry => entry.MediaId).ToArray());
        await transaction.CommitAsync(cancellationToken);
        return (added.Length, added.Length < fresh.Length);
    }

    // ---------- cudze listy ----------

    public async Task<ApiError?> KeepAsync(Guid viewer, Guid listId, bool saved, CancellationToken cancellationToken)
    {
        // Zapis można cofnąć także wtedy, gdy listy już nie widać.
        if (!saved)
        {
            await database.ExecuteAsync("DELETE FROM user_data.list_saves WHERE user_id = $1 AND list_id = $2", cancellationToken, viewer, listId);
            return null;
        }

        if (await FindAsync(viewer, listId, false, cancellationToken) is not { } list) return NoList;
        if (list.IsMine) return new ApiError(409, "own_list", "To Twoja lista.");
        return await database.ExecuteAsync(
            $"INSERT INTO user_data.list_saves (list_id, user_id) SELECT $2, $1 WHERE (SELECT count(*) FROM user_data.list_saves WHERE user_id = $1) < {MaxSaved} ON CONFLICT DO NOTHING", cancellationToken, viewer, listId) > 0 || list.Saved
            ? null : new ApiError(409, "too_many_saved_lists", "Masz już 500 zapisanych list.");
    }

    /// <summary>Zgłosić można tylko listę publiczną, bo tylko taką zobaczy moderator.</summary>
    public async Task<ApiError?> ReportAsync(Guid viewer, Guid listId, string reason, CancellationToken cancellationToken)
    {
        if (await FindAsync(viewer, listId, false, cancellationToken) is not { } list) return NoList;
        if (list.IsMine || list.Visibility != "everyone") return new ApiError(409, "not_public_list", "Zgłosić można tylko cudzą publiczną listę.");
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await transaction.ExecuteAsync("INSERT INTO user_data.list_reports (list_id, user_id, reason) VALUES ($1, $2, $3) ON CONFLICT (list_id, user_id) DO UPDATE SET reason = excluded.reason", cancellationToken, listId, viewer, reason);
        await transaction.ExecuteAsync("SELECT user_data.notify_moderators($1)", cancellationToken, listId);
        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    // ---------- moderacja ----------

    /// <summary>Zgłoszone i ukryte listy publiczne. O zgłaszających jest tylko liczba i powody.</summary>
    public async Task<IEnumerable<object>> QueueAsync(Guid moderator, CancellationToken cancellationToken)
    {
        var lists = await HeadsAsync("user_data.moderated_lists(NULL)", "ORDER BY l.hidden IS NOT NULL, l.changed_at DESC LIMIT 200", true, cancellationToken, moderator);
        var reports = (await database.QueryAsync("SELECT list_id, reason, count(*)::int FROM user_data.list_reports WHERE list_id = ANY ($1) GROUP BY 1, 2 ORDER BY 3 DESC, 2",
            row => (Id: row.GetGuid(0), Reason: row.GetString(1), Count: row.GetInt32(2)), cancellationToken, lists.Select(list => list.ListId).ToArray())).ToLookup(row => row.Id);
        return lists.OrderBy(list => !reports.Contains(list.ListId)).Select(list => new
        {
            list, reports = reports[list.ListId].Select(row => new { reason = row.Reason, count = row.Count }),
            // Autor coś zmienił po decyzji, więc warto spojrzeć jeszcze raz.
            changed = list.Hidden is { } hidden && list.ChangedAt > hidden.At,
        });
    }

    /// <param name="hide">list, text albo null: pokaż z powrotem lub zostaw. Decyzja zamyka zgłoszenia.</param>
    /// <returns>Autor listy, do dziennika, i czy cokolwiek się zmieniło.</returns>
    public async Task<(Guid Author, bool Changed, ApiError? Error)> DecideAsync(Guid listId, string? hide, string? reason, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var found = await transaction.QueryAsync("SELECT l.user_id, l.hidden FROM user_data.lists l WHERE l.list_id = $1 AND l.list_id IN (SELECT m.list_id FROM user_data.moderated_lists($1) m) FOR UPDATE OF l",
            row => (Author: row.GetGuid(0), Hidden: row.Nullable<string>(1)), cancellationToken, listId);
        if (found is not [var list]) return (default, false, NoList);
        await transaction.ExecuteAsync("UPDATE user_data.lists SET hidden = $2, hidden_why = $3, hidden_at = CASE WHEN $2::text IS NOT NULL THEN now() END WHERE list_id = $1", cancellationToken, listId, hide, hide is null ? null : reason);
        await transaction.ExecuteAsync("DELETE FROM user_data.list_reports WHERE list_id = $1", cancellationToken, listId);
        // Odrzucone zgłoszenie nie obchodzi autora, bo nic się nie zmieniło.
        if (hide is not null || list.Hidden is not null) await transaction.ExecuteAsync("SELECT user_data.notify_list($1, $2, $3)", cancellationToken, list.Author, hide is null ? "list_shown" : "list_hidden", listId);
        await transaction.CommitAsync(cancellationToken);
        return (list.Author, hide is not null || list.Hidden is not null, null);
    }
}
