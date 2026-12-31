using System.Net;
using System.Net.Sockets;
using Filmodex.Data;
using Npgsql;

namespace Filmodex.Api.Http;

/// <summary>Licznik prób w bazie, wspólny dla wszystkich replik.</summary>
public sealed class RateLimiter([FromKeyedServices(DbRole.Identity)] NpgsqlDataSource database)
{
    /// <summary>Zalicza próbę. Zwraca czas do odczekania, gdy limit jest przekroczony, a inaczej null.</summary>
    public async Task<TimeSpan?> HitAsync(string key, int limit, TimeSpan window, CancellationToken cancellationToken)
    {
        // Jedno polecenie, więc równoczesne próby nie ominą licznika.
        var (hits, wait) = (await database.QueryAsync(
            """
            INSERT INTO identity.rate_limits AS r (key, hits, expires_at) VALUES ($1, 1, now() + $2)
            ON CONFLICT (key) DO UPDATE SET
                hits = CASE WHEN r.expires_at <= now() THEN 1 ELSE least(r.hits, 1000000) + 1 END,
                expires_at = CASE WHEN r.expires_at <= now() THEN excluded.expires_at ELSE r.expires_at END
            RETURNING hits, expires_at - now()
            """,
            row => (row.GetInt32(0), row.GetFieldValue<TimeSpan>(1)), cancellationToken, key, window)).Single();
        return hits > limit ? wait : null;
    }

    /// <summary>Oddaje jedną próbę, gdy limit ma liczyć tylko nieudane.</summary>
    public Task ReturnAsync(string key, CancellationToken cancellationToken) =>
        database.ExecuteAsync("UPDATE identity.rate_limits SET hits = greatest(hits - 1, 0) WHERE key = $1", cancellationToken, key);

    public Task ResetAsync(string key, CancellationToken cancellationToken) =>
        database.ExecuteAsync("DELETE FROM identity.rate_limits WHERE key = $1", cancellationToken, key);

    /// <summary>Adres klienta do limitów. Dla IPv6 cała sieć /64, bo zwykle należy do jednej osoby.</summary>
    public static string ClientKey(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress ?? IPAddress.None;
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return address.ToString();
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }
}
