using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Filmodex.Api.Accounts;
using Filmodex.Api.Http;
using Filmodex.Api.Personal;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Together;

/// <summary>
/// Znajomi, zaproszenia, kody i blokady. Osoba, której nie wolno znaleźć, daje taką samą odpowiedź jak nieistniejąca.
/// Niczego stąd nie ma w dzienniku ani w logach.
/// </summary>
public sealed class Friends([FromKeyedServices(DbRole.UserData)] NpgsqlDataSource database, AccountLinks accounts)
{
    private const string Alphabet = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";
    private const int CodeLength = 12, MaxCodes = 10, MaxInvitations = 30, MaxFriends = 300, MaxBlocked = 500, MaxFound = 10;

    public static readonly ApiError Nobody = new(404, "unknown_person", "Nie ma takiej osoby.");
    private static readonly ApiError Full = new(409, "too_many_friends", "Lista znajomych albo zaproszeń jest pełna.");
    private static readonly ApiError Already = new(409, "already_friends", "Ta osoba jest już wśród Twoich znajomych.");
    public static readonly ApiError WrongCode = new(422, "invalid_friend_code", "Kod jest nieprawidłowy, zużyty albo wygasł.");
    private static readonly ApiError OwnCode = new(422, "own_code", "To Twój własny kod.");

    // ---------- kto mnie widzi ----------

    public Task SetFindableAsync(Guid viewer, bool enabled, CancellationToken cancellationToken) => database.ExecuteAsync(
        "INSERT INTO user_data.preferences (user_id, findable) VALUES ($1, $2) ON CONFLICT (user_id) DO UPDATE SET findable = excluded.findable", cancellationToken, viewer, enabled);

    /// <summary>Tylko osoby, które się na to zgodziły. Wielkość liter i polskie znaki nie mają znaczenia.</summary>
    public async Task<IEnumerable<object>> SearchAsync(Guid viewer, string text, CancellationToken cancellationToken)
    {
        var found = await database.QueryAsync(
            """
            SELECT p.user_id, CASE WHEN EXISTS (SELECT FROM user_data.friends f WHERE f.user_id = $1 AND f.friend_id = p.user_id) THEN 'friend'
                WHEN EXISTS (SELECT FROM user_data.friend_invitations i WHERE i.from_id = p.user_id AND i.to_id = $1 AND i.refused_at IS NULL AND NOT i.withdrawn AND i.created_at > now() - interval '30 days') THEN 'invites'
                WHEN EXISTS (SELECT FROM user_data.friend_invitations i WHERE i.from_id = $1 AND i.to_id = p.user_id AND NOT i.withdrawn AND i.created_at > now() - interval '30 days') THEN 'invited' ELSE 'none' END
            FROM user_data.preferences p WHERE p.findable AND p.user_id <> $1 AND NOT user_data.apart($1, p.user_id)
            """, row => (Id: row.GetGuid(0), State: row.GetString(1)), cancellationToken, viewer);
        var names = await accounts.NamesAsync([.. found.Select(person => person.Id)], false, cancellationToken);
        var typed = Plain(text);
        return [.. found.Where(person => names.TryGetValue(person.Id, out var name) && Plain(name).Contains(typed, StringComparison.Ordinal))
            .OrderBy(person => !Plain(names[person.Id]).StartsWith(typed, StringComparison.Ordinal)).ThenBy(person => names[person.Id], StringComparer.CurrentCultureIgnoreCase).ThenBy(person => person.Id)
            .Take(MaxFound).Select(person => new { personId = person.Id, name = names[person.Id], state = person.State })];
    }

    private static string Plain(string text) => string.Concat(text.Trim().ToLowerInvariant().Replace('ł', 'l').Normalize(NormalizationForm.FormD)
        .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark));

    /// <summary>Wszystko, co ta osoba ma na ekranie „Razem”, oprócz grup. Zablokowanych i usuniętych kont nie ma, bo nie ma ich nazw.</summary>
    public async Task<object> ReadAsync(Guid viewer, CancellationToken cancellationToken)
    {
        var rows = await database.QueryAsync(
            """
            SELECT 'friend', f.friend_id, f.history_at IS NOT NULL, coalesce((SELECT o.history_at IS NOT NULL FROM user_data.friends o WHERE o.user_id = f.friend_id AND o.friend_id = $1), false) FROM user_data.friends f WHERE f.user_id = $1
            UNION ALL SELECT 'received', from_id, false, false FROM user_data.friend_invitations WHERE to_id = $1 AND refused_at IS NULL AND NOT withdrawn AND created_at > now() - interval '30 days'
            -- Kto się w międzyczasie ukrył, znika też stąd. Odmowy tu nie widać.
            UNION ALL SELECT 'sent', i.to_id, false, false FROM user_data.friend_invitations i JOIN user_data.preferences p ON p.user_id = i.to_id AND p.findable
                WHERE i.from_id = $1 AND NOT i.withdrawn AND i.created_at > now() - interval '30 days'
            UNION ALL SELECT 'blocked', blocked_id, false, false FROM user_data.person_blocks WHERE user_id = $1
            """, row => (Kind: row.GetString(0), Id: row.GetGuid(1), Mine: row.GetBoolean(2), Theirs: row.GetBoolean(3)), cancellationToken, viewer);
        var (findable, codes) = (await database.QueryAsync(
            "SELECT coalesce((SELECT findable FROM user_data.preferences WHERE user_id = $1), false), (SELECT count(*)::integer FROM user_data.friend_codes WHERE user_id = $1 AND expires_at > now())",
            row => (row.GetBoolean(0), row.GetInt32(1)), cancellationToken, viewer)).Single();
        var names = await accounts.NamesAsync([.. rows.Select(row => row.Id).Append(viewer)], false, cancellationToken);
        object[] Of(string kind) => [.. rows.Where(row => row.Kind == kind && names.ContainsKey(row.Id)).OrderBy(row => names[row.Id], StringComparer.CurrentCultureIgnoreCase).ThenBy(row => row.Id)
            .Select(row => kind == "friend" ? (object)new { personId = row.Id, name = names[row.Id], iShare = row.Mine, shares = row.Theirs } : new { personId = row.Id, name = names[row.Id] })];
        return new { name = names.GetValueOrDefault(viewer, ""), findable, codes, friends = Of("friend"), received = Of("received"), sent = Of("sent"), blocked = Of("blocked") };
    }

    // ---------- zaproszenia ----------

    /// <summary>Zaproszenie osoby, którą można znaleźć. Gdy ona zaprosiła wcześniej, od razu są znajomymi.</summary>
    public async Task<ApiError?> InviteAsync(Guid viewer, Guid person, CancellationToken cancellationToken)
    {
        if (viewer == person || !(await accounts.NamesAsync([person], false, cancellationToken)).ContainsKey(person)) return Nobody;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await LockAsync(transaction, viewer, person, cancellationToken);
        var (apart, friends, invites, findable, known) = (await transaction.QueryAsync(
            """
            SELECT user_data.apart($1, $2), EXISTS (SELECT FROM user_data.friends WHERE user_id = $1 AND friend_id = $2),
                EXISTS (SELECT FROM user_data.friend_invitations WHERE from_id = $2 AND to_id = $1 AND NOT withdrawn AND created_at > now() - interval '30 days'),
                EXISTS (SELECT FROM user_data.preferences WHERE user_id = $2 AND findable),
                EXISTS (SELECT FROM user_data.friend_invitations WHERE from_id = $1 AND to_id = $2 AND created_at > now() - interval '30 days')
            """, row => (row.GetBoolean(0), row.GetBoolean(1), row.GetBoolean(2), row.GetBoolean(3), row.GetBoolean(4)), cancellationToken, viewer, person)).Single();
        if (friends) return Already;
        if (apart || !findable && !invites) return Nobody;
        if (await IsFullAsync(transaction, viewer, person, cancellationToken)) return Full;
        if (invites) await JoinAsync(transaction, viewer, person, cancellationToken);
        // Powtórka niczego nie zmienia, także po odmowie: nadawca dostaje tę samą odpowiedź, a druga osoba nie dostaje nic.
        else if (known) await transaction.ExecuteAsync("UPDATE user_data.friend_invitations SET withdrawn = false WHERE from_id = $1 AND to_id = $2", cancellationToken, viewer, person);
        else
        {
            await transaction.ExecuteAsync(
                "INSERT INTO user_data.friend_invitations (from_id, to_id) VALUES ($1, $2) ON CONFLICT (from_id, to_id) DO UPDATE SET created_at = now(), refused_at = NULL, withdrawn = false", cancellationToken, viewer, person);
            await transaction.ExecuteAsync("SELECT user_data.notify_circle($1, 'friend_invited', $2, NULL, NULL, NULL)", cancellationToken, person, viewer);
        }

        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    public async Task<ApiError?> AnswerAsync(Guid viewer, Guid person, bool accept, CancellationToken cancellationToken)
    {
        if (!(await accounts.NamesAsync([person], false, cancellationToken)).ContainsKey(person)) return Nobody;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await LockAsync(transaction, viewer, person, cancellationToken);
        var waiting = await transaction.ExecuteAsync(
            "UPDATE user_data.friend_invitations SET refused_at = now() WHERE from_id = $2 AND to_id = $1 AND refused_at IS NULL AND NOT withdrawn AND created_at > now() - interval '30 days'", cancellationToken, viewer, person);
        if (waiting == 0) return Nobody;
        if (accept)
        {
            if (await IsFullAsync(transaction, viewer, person, cancellationToken)) return Full;
            await JoinAsync(transaction, viewer, person, cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    /// <summary>Wycofanie odrzuconego zaproszenia tylko je chowa, żeby nie dało się od razu zaprosić jeszcze raz.</summary>
    public async Task WithdrawAsync(Guid viewer, Guid person, CancellationToken cancellationToken)
    {
        await database.ExecuteAsync("UPDATE user_data.friend_invitations SET withdrawn = true WHERE from_id = $1 AND to_id = $2", cancellationToken, viewer, person);
        await database.ExecuteAsync("DELETE FROM user_data.friend_invitations WHERE from_id = $1 AND to_id = $2 AND withdrawn AND refused_at IS NULL", cancellationToken, viewer, person);
    }

    public Task RemoveAsync(Guid viewer, Guid person, CancellationToken cancellationToken) => database.ExecuteAsync(
        "DELETE FROM user_data.friends WHERE user_id = $1 AND friend_id = $2 OR user_id = $2 AND friend_id = $1", cancellationToken, viewer, person);

    /// <summary>Zgoda, żeby ta jedna osoba użyła mojej historii przy wspólnym wyborze.</summary>
    public async Task<ApiError?> ShareAsync(Guid viewer, Guid person, bool allowed, CancellationToken cancellationToken) => await database.ExecuteAsync(
        "UPDATE user_data.friends SET history_at = CASE WHEN $3 THEN now() END WHERE user_id = $1 AND friend_id = $2", cancellationToken, viewer, person, allowed) > 0 ? null : Nobody;

    // ---------- blokady ----------

    /// <summary>Kończy znajomość i zaproszenia w obie strony. Druga strona widzi najwyżej to, że kogoś nie ma już na liście.</summary>
    public async Task<ApiError?> BlockAsync(Guid viewer, Guid person, CancellationToken cancellationToken)
    {
        if (viewer == person || !(await accounts.NamesAsync([person], false, cancellationToken)).ContainsKey(person)) return Nobody;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await LockAsync(transaction, viewer, person, cancellationToken);
        // Zablokować można tylko kogoś, kogo i tak się widzi. Inaczej odpowiedź mówiłaby, że ukryta osoba istnieje.
        var visible = (await transaction.QueryAsync(
            """
            SELECT ($2 IN (SELECT user_data.circle($1)) OR EXISTS (SELECT FROM user_data.preferences WHERE user_id = $2 AND findable) OR EXISTS (SELECT FROM user_data.friend_invitations WHERE from_id = $2 AND to_id = $1 AND NOT withdrawn)
                    OR EXISTS (SELECT FROM user_data.person_blocks WHERE user_id = $1 AND blocked_id = $2))
                AND (NOT user_data.apart($1, $2) OR EXISTS (SELECT FROM user_data.person_blocks WHERE user_id = $1 AND blocked_id = $2)), (SELECT count(*) FROM user_data.person_blocks WHERE user_id = $1)
            """, row => row.GetBoolean(0) && row.GetInt64(1) < MaxBlocked, cancellationToken, viewer, person)).Single();
        if (!visible) return Nobody;
        await transaction.ExecuteAsync("INSERT INTO user_data.person_blocks (user_id, blocked_id) VALUES ($1, $2) ON CONFLICT DO NOTHING", cancellationToken, viewer, person);
        await transaction.ExecuteAsync("DELETE FROM user_data.friends WHERE user_id = $1 AND friend_id = $2 OR user_id = $2 AND friend_id = $1", cancellationToken, viewer, person);
        await transaction.ExecuteAsync("DELETE FROM user_data.friend_invitations WHERE from_id = $1 AND to_id = $2", cancellationToken, viewer, person);
        await transaction.ExecuteAsync("UPDATE user_data.friend_invitations SET refused_at = coalesce(refused_at, now()) WHERE from_id = $2 AND to_id = $1", cancellationToken, viewer, person);
        await transaction.ExecuteAsync("DELETE FROM user_data.group_invitations WHERE from_id = $1 AND user_id = $2", cancellationToken, viewer, person);
        await transaction.ExecuteAsync("UPDATE user_data.group_invitations SET refused_at = coalesce(refused_at, now()) WHERE from_id = $2 AND user_id = $1", cancellationToken, viewer, person);
        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    public Task UnblockAsync(Guid viewer, Guid person, CancellationToken cancellationToken) =>
        database.ExecuteAsync("DELETE FROM user_data.person_blocks WHERE user_id = $1 AND blocked_id = $2", cancellationToken, viewer, person);

    // ---------- kody ----------

    /// <summary>Kod dla jednej osoby, ważny dobę. Działa także wtedy, gdy jego właściciela nie da się znaleźć. Null, gdy czeka już za dużo kodów.</summary>
    public async Task<(string Code, DateTime ExpiresAt)?> CreateCodeAsync(Guid viewer, CancellationToken cancellationToken)
    {
        var code = RandomNumberGenerator.GetString(Alphabet, CodeLength);
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await transaction.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended('friend-codes:' || $1::text, 0))", cancellationToken, viewer);
        var expires = await transaction.QueryAsync(
            $"""
            INSERT INTO user_data.friend_codes (code_hash, user_id, expires_at) SELECT $1, $2, now() + interval '1 day'
            WHERE (SELECT count(*) FROM user_data.friend_codes WHERE user_id = $2 AND expires_at > now()) < {MaxCodes} RETURNING expires_at
            """, row => row.GetDateTime(0), cancellationToken, Hash(code), viewer);
        await transaction.CommitAsync(cancellationToken);
        return expires is [var at] ? ($"{code[..4]}-{code[4..8]}-{code[8..]}", at) : null;
    }

    public Task CancelCodesAsync(Guid viewer, CancellationToken cancellationToken) => database.ExecuteAsync("DELETE FROM user_data.friend_codes WHERE user_id = $1", cancellationToken, viewer);

    /// <summary>Czyj to kod, do potwierdzenia. Kod osoby, która jest z pytającym w blokadzie, wygląda jak zły.</summary>
    public async Task<(string? Name, ApiError? Error)> CheckCodeAsync(Guid viewer, string? typed, CancellationToken cancellationToken)
    {
        if (Normalize(typed) is not { } code) return (null, WrongCode);
        var owners = await database.QueryAsync("SELECT user_id FROM user_data.friend_codes WHERE code_hash = $1 AND expires_at > now() AND NOT user_data.apart($2, user_id)", row => row.GetGuid(0), cancellationToken, Hash(code), viewer);
        if (owners is not [var owner]) return (null, WrongCode);
        if (owner == viewer) return (null, OwnCode);
        return (await accounts.NamesAsync([owner], false, cancellationToken)).TryGetValue(owner, out var name) ? (name, null) : (null, WrongCode);
    }

    /// <summary>Kto podał kod, ten już zaprosił, więc jego użycie od razu łączy. Kod działa raz.</summary>
    public async Task<ApiError?> UseCodeAsync(Guid viewer, string? typed, CancellationToken cancellationToken)
    {
        if (await CheckCodeAsync(viewer, typed, cancellationToken) is { Error: { } error }) return error;
        await using var connection = await database.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var owners = await transaction.QueryAsync("DELETE FROM user_data.friend_codes WHERE code_hash = $1 AND expires_at > now() RETURNING user_id", row => row.GetGuid(0), cancellationToken, Hash(Normalize(typed)!));
        if (owners is not [var owner]) return WrongCode;
        await LockAsync(transaction, viewer, owner, cancellationToken);
        var (apart, friends) = (await transaction.QueryAsync("SELECT user_data.apart($1, $2), EXISTS (SELECT FROM user_data.friends WHERE user_id = $1 AND friend_id = $2)",
            row => (row.GetBoolean(0), row.GetBoolean(1)), cancellationToken, viewer, owner)).Single();
        // Bez zatwierdzenia kod zostaje ważny.
        if (apart) return WrongCode;
        if (friends) return Already;
        if (await IsFullAsync(transaction, viewer, owner, cancellationToken)) return Full;
        await JoinAsync(transaction, viewer, owner, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return null;
    }

    // ---------- wspólne ----------

    private static async Task JoinAsync(NpgsqlTransaction transaction, Guid one, Guid other, CancellationToken cancellationToken)
    {
        await transaction.ExecuteAsync("INSERT INTO user_data.friends (user_id, friend_id) VALUES ($1, $2), ($2, $1) ON CONFLICT DO NOTHING", cancellationToken, one, other);
        await transaction.ExecuteAsync("DELETE FROM user_data.friend_invitations WHERE from_id = $1 AND to_id = $2 OR from_id = $2 AND to_id = $1", cancellationToken, one, other);
    }

    private static async Task<bool> IsFullAsync(NpgsqlTransaction transaction, Guid viewer, Guid other, CancellationToken cancellationToken) => (await transaction.QueryAsync(
        $"""
        SELECT (SELECT count(*) FROM user_data.friends WHERE user_id = $1) >= {MaxFriends} OR (SELECT count(*) FROM user_data.friends WHERE user_id = $2) >= {MaxFriends}
            OR (SELECT count(*) FROM user_data.friend_invitations WHERE from_id = $1 AND to_id <> $2 AND created_at > now() - interval '30 days') >= {MaxInvitations}
        """, row => row.GetBoolean(0), cancellationToken, viewer, other)).Single();

    /// <summary>Jedna para po kolei. Bez tego zaproszenie i blokada w tej samej chwili mogłyby się rozminąć.</summary>
    private static Task LockAsync(NpgsqlTransaction transaction, Guid one, Guid other, CancellationToken cancellationToken) => transaction.ExecuteAsync(
        "SELECT pg_advisory_xact_lock(hashtextextended('pair:' || least($1, $2)::text || greatest($1, $2)::text, 0))", cancellationToken, one, other);

    private static string? Normalize(string? typed)
    {
        if (typed is null || typed.Length > 40) return null;
        var code = string.Concat(typed.Where(character => character != '-' && !char.IsWhiteSpace(character))).ToUpperInvariant();
        return code.Length == CodeLength && code.All(Alphabet.Contains) ? code : null;
    }

    /// <summary>Kod ma prawie 60 losowych bitów i dobę życia, więc zwykły skrót wystarcza.</summary>
    private static byte[] Hash(string code) => SHA256.HashData(Encoding.UTF8.GetBytes("friend:" + code));
}
