using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Accounts;

public sealed record Flow(Guid? UserId, Guid? Stamp, string Data)
{
    public T Read<T>() => JsonSerializer.Deserialize<T>(Data)!;
}

/// <summary>
/// Jednorazowe stany logowania: drugi krok, passkey i Google. Token jest w osobnym cookie, a stan w bazie,
/// więc działają przy wielu replikach i po restarcie, bez kluczy DataProtection.
/// </summary>
public sealed class LoginFlows([FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database)
{
    public const string SecondStep = "login";
    public const string Passkey = "passkey";
    public const string Google = "google";

    public async Task<string> StartAsync(HttpContext context, string kind, Guid? userId, Guid? stamp, object data, TimeSpan lifetime)
    {
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        await database.ExecuteAsync(
            "INSERT INTO identity.flows (token_hash, kind, user_id, security_stamp, data, expires_at) VALUES ($1, $2, $3, $4, $5, now() + $6)",
            context.RequestAborted, Hash(token), kind, userId, stamp, data as string ?? JsonSerializer.Serialize(data), lifetime);
        context.Response.Cookies.Append(Cookie(kind), token, SessionStore.Options(lifetime));
        return token;
    }

    /// <summary>Token z cookie. W logowaniu przez Google musi być równy parametrowi state.</summary>
    public static string? TokenOf(HttpContext context, string kind) => context.Request.Cookies[Cookie(kind)];

    public Task<Flow?> FindAsync(HttpContext context, string kind) => RunAsync(context, kind,
        "SELECT user_id, security_stamp, data FROM identity.flows WHERE token_hash = $1 AND kind = $2 AND expires_at > now()");

    /// <summary>Zużywa stan. Z dwóch równoczesnych żądań dostanie go tylko jedno.</summary>
    public Task<Flow?> TakeAsync(HttpContext context, string kind)
    {
        context.Response.Cookies.Delete(Cookie(kind), SessionStore.Options(null));
        return RunAsync(context, kind,
            "DELETE FROM identity.flows WHERE token_hash = $1 AND kind = $2 AND expires_at > now() RETURNING user_id, security_stamp, data");
    }

    private async Task<Flow?> RunAsync(HttpContext context, string kind, string sql) => TokenOf(context, kind) is not { Length: 64 } token ? null
        : (await database.QueryAsync(sql, row => new Flow(row.Nullable<Guid?>(0), row.Nullable<Guid?>(1), row.GetString(2)),
            context.RequestAborted, Hash(token), kind)).FirstOrDefault();

    private static string Cookie(string kind) => "__Host-" + kind;

    private static byte[] Hash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}
