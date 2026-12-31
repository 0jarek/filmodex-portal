using System.Security.Cryptography;
using System.Text;

namespace Filmodex.Api.Plugin;

/// <summary>Podpis żądania z API pluginu.</summary>
public static class RequestSignature
{
    public static byte[] Compute(
        byte[] secret, string method, string rawTarget, string instanceId, string timestamp, string nonce, byte[] body)
    {
        var text = string.Join('\n', method, rawTarget, instanceId, timestamp, nonce,
            Convert.ToHexStringLower(SHA256.HashData(body)));
        return HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(text));
    }
}
