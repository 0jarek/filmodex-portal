using Filmodex.Api.Http;
using Filmodex.Api.Personal;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Together;

/// <summary>
/// Grupy i zgody na użycie historii. Kto nie jest członkiem, dostaje taką samą odpowiedź jak przy grupie, której nie ma, także administrator.
/// </summary>
public sealed class Groups([FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database, AccountLinks accounts)
{
    private const int MaxGroups = 20, MaxPeople = 30, MaxName = 60;

    public static readonly ApiError NoGroup = new(404, "unknown_group", "Nie ma takiej grupy.");
    private static readonly ApiError NotOwner = new(403, "not_group_owner", "To może zrobić tylko właściciel grupy.");
    private static readonly ApiError Full = new(409, "group_full", "Grupa albo Twoja lista grup jest pełna.");
    private static readonly ApiError WrongName = new(422, "invalid_group_name", "Nazwa grupy musi mieć od 1 do 60 znaków.");

    private static string? NameOf(string? typed) => typed?.Trim() is { Length: > 0 and <= MaxName } name && !name.Any(char.IsControl) ? name : null;

    /// <summary>Moje grupy i zaproszenia. Z grupy, do której ktoś zaprasza, widać tylko nazwę, liczbę osób i zapraszającego.</summary>
    public async Task<(object Groups, object Invitations)> ListAsync(Guid viewer, CancellationToken cancellationToken)
    {
        var rows = await database.QueryAsync(
            """
            SELECT g.group_id, g.name, m.is_owner, NULL::uuid, ARRAY(SELECT o.user_id FROM user_data.group_members o WHERE o.group_id = g.group_id), EXISTS (SELECT FROM user_data.votes v WHERE v.group_id = g.group_id AND v.ended_at IS NULL)
            FROM user_data.group_members m JOIN user_data.groups g USING (group_id) WHERE m.user_id = $1
            UNION ALL SELECT g.group_id, g.name, NULL, i.from_id, ARRAY(SELECT o.user_id FROM user_data.group_members o WHERE o.group_id = g.group_id), false
            FROM user_data.group_invitations i JOIN user_data.groups g USING (group_id) WHERE i.user_id = $1 AND i.refused_at IS NULL AND NOT i.withdrawn AND i.created_at > now() - interval '30 days'
            """, row => (Id: row.GetGuid(0), Name: row.GetString(1), IsOwner: row.Nullable<bool?>(2), From: row.Nullable<Guid?>(3), People: row.GetFieldValue<Guid[]>(4), Votes: row.GetBoolean(5)), cancellationToken, viewer);
        var names = await accounts.NamesAsync([.. rows.SelectMany(row => row.People).Distinct()], false, cancellationToken);
        var sorted = rows.OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(row => row.Id).ToList();
        return (sorted.Where(row => row.IsOwner is not null).Select(row => new { groupId = row.Id, name = row.Name, isOwner = row.IsOwner, people = row.People.Count(names.ContainsKey), voting = row.Votes }),
            sorted.Where(row => row.IsOwner is null).Select(row => new { groupId = row.Id, name = row.Name, people = row.People.Count(names.ContainsKey), from = row.From is { } from && row.People.Contains(from) ? names.GetValueOrDefault(from) : null,
                fromId = row.From is { } inviter && row.People.Contains(inviter) && names.ContainsKey(inviter) ? inviter : (Guid?)null }));
    }

    public async Task<(Guid? GroupId, ApiError? Error)> CreateAsync(Guid viewer, string? typed, CancellationToken cancellationToken)
    {
        if (NameOf(typed) is not { } name) return (null, WrongName);
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (!await HasRoomAsync(transaction, viewer, cancellationToken)) return (null, Full);
        var id = (await transaction.QueryAsync("INSERT INTO user_data.groups (name) VALUES ($1) RETURNING group_id", row => row.GetGuid(0), cancellationToken, name)).Single();
        await transaction.ExecuteAsync("INSERT INTO user_data.group_members (group_id, user_id, is_owner) VALUES ($1, $2, true)", cancellationToken, id, viewer);
        await transaction.CommitAsync(cancellationToken);
        return (id, null);
    }

    public async Task<object?> ReadAsync(Guid viewer, Guid groupId, CancellationToken cancellationToken)
    {
        var people = await database.QueryAsync(
            """
            SELECT g.name, o.user_id, o.is_owner, o.history_at IS NOT NULL AND o.history_at >= m.joined_at AND NOT user_data.apart(o.user_id, m.user_id),
                -- Czy moja zgoda obejmuje tę osobę.
                m.history_at IS NOT NULL AND m.history_at >= o.joined_at, m.history_at IS NOT NULL,
                (SELECT v.vote_id FROM user_data.votes v WHERE v.group_id = g.group_id ORDER BY v.ended_at IS NULL DESC, v.created_at DESC LIMIT 1)
            FROM user_data.group_members m JOIN user_data.groups g USING (group_id) JOIN user_data.group_members o USING (group_id) WHERE m.group_id = $1 AND m.user_id = $2 ORDER BY o.joined_at, o.user_id
            """, row => (Name: row.GetString(0), Id: row.GetGuid(1), IsOwner: row.GetBoolean(2), Shares: row.GetBoolean(3), Covered: row.GetBoolean(4), Agreed: row.GetBoolean(5), Vote: row.Nullable<Guid?>(6)), cancellationToken, groupId, viewer);
        if (people.Count == 0) return null;
        var isOwner = people.Exists(person => person.Id == viewer && person.IsOwner);
        // Zaproszonych widzi tylko właściciel. O odmowie się nie dowie.
        var invited = isOwner ? await database.QueryAsync("SELECT user_id FROM user_data.group_invitations WHERE group_id = $1 AND NOT withdrawn AND created_at > now() - interval '30 days'", row => row.GetGuid(0), cancellationToken, groupId) : [];
        var names = await accounts.NamesAsync([.. people.Select(person => person.Id), .. invited], false, cancellationToken);
        var shown = people.Where(person => names.ContainsKey(person.Id)).ToList();
        return new
        {
            groupId, name = people[0].Name, isOwner,
            members = shown.Select(person => new { personId = person.Id, name = names[person.Id], isOwner = person.IsOwner, isMe = person.Id == viewer, shares = person.Shares }),
            invited = invited.Where(names.ContainsKey).Select(id => new { personId = id, name = names[id] }).OrderBy(person => person.name, StringComparer.CurrentCultureIgnoreCase),
            // none: bez zgody, some: ktoś dołączył po zgodzie i jej nie ma, all: wszyscy.
            sharing = !people[0].Agreed ? "none" : shown.TrueForAll(person => person.Id == viewer || person.Covered) ? "all" : "some",
            voteId = people[0].Vote,
        };
    }

    /// <summary>Zgoda na użycie mojej historii w tej grupie. Ponowienie obejmuje też osoby, które dołączyły później.</summary>
    public async Task<ApiError?> ShareAsync(Guid viewer, Guid groupId, bool allowed, CancellationToken cancellationToken) => await database.ExecuteAsync(
        "UPDATE user_data.group_members SET history_at = CASE WHEN $3 THEN clock_timestamp() END WHERE group_id = $1 AND user_id = $2", cancellationToken, groupId, viewer, allowed) > 0 ? null : NoGroup;

    public Task<ApiError?> RenameAsync(Guid viewer, Guid groupId, string? typed, CancellationToken cancellationToken) => NameOf(typed) is not { } name ? Task.FromResult<ApiError?>(WrongName)
        : AsOwnerAsync(viewer, groupId, async transaction =>
        {
            await transaction.ExecuteAsync("UPDATE user_data.groups SET name = $2 WHERE group_id = $1", cancellationToken, groupId, name);
            return null;
        }, cancellationToken);

    /// <summary>Zaprosić można tylko własnego znajomego. Zaproszenie nikogo nie dodaje.</summary>
    public Task<ApiError?> InviteAsync(Guid viewer, Guid groupId, Guid person, CancellationToken cancellationToken) => AsOwnerAsync(viewer, groupId, async transaction =>
    {
        var (friend, member, people, known) = (await transaction.QueryAsync(
            """
            SELECT EXISTS (SELECT FROM user_data.friends WHERE user_id = $2 AND friend_id = $3), EXISTS (SELECT FROM user_data.group_members WHERE group_id = $1 AND user_id = $3),
                (SELECT count(*) FROM user_data.group_members WHERE group_id = $1) + (SELECT count(*) FROM user_data.group_invitations WHERE group_id = $1 AND user_id <> $3 AND created_at > now() - interval '30 days'),
                EXISTS (SELECT FROM user_data.group_invitations WHERE group_id = $1 AND user_id = $3 AND created_at > now() - interval '30 days')
            """, row => (row.GetBoolean(0), row.GetBoolean(1), row.GetInt64(2), row.GetBoolean(3)), cancellationToken, groupId, viewer, person)).Single();
        if (!friend || !(await accounts.NamesAsync([person], false, cancellationToken)).ContainsKey(person)) return Friends.Nobody;
        if (member) return null;
        if (people >= MaxPeople) return Full;
        if (known) await transaction.ExecuteAsync("UPDATE user_data.group_invitations SET withdrawn = false WHERE group_id = $1 AND user_id = $2", cancellationToken, groupId, person);
        else
        {
            await transaction.ExecuteAsync(
                "INSERT INTO user_data.group_invitations (group_id, user_id, from_id) VALUES ($1, $2, $3) ON CONFLICT (group_id, user_id) DO UPDATE SET from_id = excluded.from_id, created_at = now(), refused_at = NULL, withdrawn = false",
                cancellationToken, groupId, person, viewer);
            await transaction.ExecuteAsync("SELECT user_data.notify_circle($1, 'group_invited', $2, $3, NULL, NULL)", cancellationToken, person, viewer, groupId);
        }

        return null;
    }, cancellationToken);

    public Task<ApiError?> WithdrawAsync(Guid viewer, Guid groupId, Guid person, CancellationToken cancellationToken) => AsOwnerAsync(viewer, groupId, async transaction =>
    {
        await transaction.ExecuteAsync("UPDATE user_data.group_invitations SET withdrawn = true WHERE group_id = $1 AND user_id = $2", cancellationToken, groupId, person);
        await transaction.ExecuteAsync("DELETE FROM user_data.group_invitations WHERE group_id = $1 AND user_id = $2 AND refused_at IS NULL", cancellationToken, groupId, person);
        return null;
    }, cancellationToken);

    public async Task<ApiError?> AnswerAsync(Guid viewer, Guid groupId, bool accept, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        if (!await LockAsync(transaction, groupId, cancellationToken)) return NoGroup;
        var waiting = await transaction.ExecuteAsync(
            "UPDATE user_data.group_invitations SET refused_at = now() WHERE group_id = $1 AND user_id = $2 AND refused_at IS NULL AND NOT withdrawn AND created_at > now() - interval '30 days'", cancellationToken, groupId, viewer);
        if (waiting == 0) return NoGroup;
        if (accept)
        {
            if (!await HasRoomAsync(transaction, viewer, cancellationToken)) return Full;
            await transaction.ExecuteAsync("DELETE FROM user_data.group_invitations WHERE group_id = $1 AND user_id = $2", cancellationToken, groupId, viewer);
            await transaction.ExecuteAsync("INSERT INTO user_data.group_members (group_id, user_id) VALUES ($1, $2) ON CONFLICT DO NOTHING", cancellationToken, groupId, viewer);
        }

        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    public async Task<ApiError?> LeaveAsync(Guid viewer, Guid groupId, CancellationToken cancellationToken) =>
        (await database.QueryAsync("SELECT user_data.leave_group($1, $2)", row => row.GetBoolean(0), cancellationToken, groupId, viewer)).Single() ? null : NoGroup;

    public Task<ApiError?> RemoveAsync(Guid viewer, Guid groupId, Guid person, CancellationToken cancellationToken) => AsOwnerAsync(viewer, groupId, async transaction =>
        person != viewer && (await transaction.QueryAsync("SELECT user_data.leave_group($1, $2)", row => row.GetBoolean(0), cancellationToken, groupId, person)).Single() ? null : Friends.Nobody, cancellationToken);

    public Task<ApiError?> HandOverAsync(Guid viewer, Guid groupId, Guid person, CancellationToken cancellationToken) => AsOwnerAsync(viewer, groupId, async transaction =>
    {
        if (!(await accounts.NamesAsync([person], false, cancellationToken)).ContainsKey(person)) return Friends.Nobody;
        await transaction.ExecuteAsync("UPDATE user_data.group_members SET is_owner = false WHERE group_id = $1 AND is_owner", cancellationToken, groupId);
        // Bez takiej osoby zmiana nie zostanie zatwierdzona.
        return await transaction.ExecuteAsync("UPDATE user_data.group_members SET is_owner = true WHERE group_id = $1 AND user_id = $2", cancellationToken, groupId, person) > 0 ? null : Friends.Nobody;
    }, cancellationToken);

    private async Task<ApiError?> AsOwnerAsync(Guid viewer, Guid groupId, Func<NpgsqlTransaction, Task<ApiError?>> change, CancellationToken cancellationToken)
    {
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await LockAsync(transaction, groupId, cancellationToken);
        var mine = await transaction.QueryAsync("SELECT is_owner FROM user_data.group_members WHERE group_id = $1 AND user_id = $2", row => row.GetBoolean(0), cancellationToken, groupId, viewer);
        if (mine is not [var isOwner]) return NoGroup;
        if (!isOwner) return NotOwner;
        if (await change(transaction) is { } error) return error;
        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    public static async Task<bool> LockAsync(NpgsqlTransaction transaction, Guid groupId, CancellationToken cancellationToken) =>
        (await transaction.QueryAsync("SELECT 1 FROM user_data.groups WHERE group_id = $1 FOR UPDATE", row => row.GetInt32(0), cancellationToken, groupId)).Count > 0;

    private static async Task<bool> HasRoomAsync(NpgsqlTransaction transaction, Guid viewer, CancellationToken cancellationToken)
    {
        await transaction.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended('groups:' || $1::text, 0))", cancellationToken, viewer);
        return (await transaction.QueryAsync($"SELECT count(*) < {MaxGroups} FROM user_data.group_members WHERE user_id = $1", row => row.GetBoolean(0), cancellationToken, viewer)).Single();
    }
}
