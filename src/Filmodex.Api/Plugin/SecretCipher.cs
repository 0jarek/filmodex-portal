using System.Security.Cryptography;
using System.Text;
using Filmodex.Data;
using Sodium;

namespace Filmodex.Api.Plugin;

/// <summary>
/// Szyfruje sekrety czytane przez API (XChaCha20-Poly1305 z libsodium). Klucze są w pliku
/// api_encryption_keys, po jednym w linii: "wersja:base64". Szyfruje ostatni, odszyfrować może każdy.
/// </summary>
public sealed class SecretCipher
{
    private const int NonceLength = 24;
    private readonly Dictionary<string, byte[]> _keys = [];
    private readonly string _current;

    /// <summary>Skróty linii z pliku kluczy, w tej samej kolejności.</summary>
    public IReadOnlyList<string> Marks { get; }

    public SecretCipher(IConfiguration configuration)
    {
        const string name = "api_encryption_keys";
        var version = "";
        foreach (var line in (configuration[name] ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = line.IndexOf(':');
            var key = new byte[32];
            if (separator < 1 || !Convert.TryFromBase64String(line[(separator + 1)..], key, out var length) || length != 32
                || !_keys.TryAdd(version = line[..separator], key))
                throw new InvalidOperationException($"Sekret '{name}' ma nieprawidłową lub powtórzoną linię.");
        }

        Marks = [.. (configuration[name] ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(KeyMarks.Of)];
        _current = version != "" ? version : throw new InvalidOperationException($"Brak sekretu '{name}'.");
    }

    /// <param name="context">Do czego należy sekret. Szyfrogram przeniesiony gdzie indziej się nie odczyta.</param>
    public (byte[] Ciphertext, string KeyVersion) Encrypt(byte[] plaintext, string context)
    {
        var nonce = SecretAeadXChaCha20Poly1305.GenerateNonce();
        return ([.. nonce, .. SecretAeadXChaCha20Poly1305.Encrypt(plaintext, nonce, _keys[_current], AdditionalData(context, _current))],
            _current);
    }

    public byte[] Decrypt(byte[] ciphertext, string keyVersion, string context)
    {
        if (!_keys.TryGetValue(keyVersion, out var key))
            throw new CryptographicException($"Brak klucza szyfrującego w wersji '{keyVersion}'.");
        return SecretAeadXChaCha20Poly1305.Decrypt(
            ciphertext[NonceLength..], ciphertext[..NonceLength], key, AdditionalData(context, keyVersion));
    }

    private static byte[] AdditionalData(string context, string keyVersion) =>
        Encoding.UTF8.GetBytes($"{context}|{keyVersion}");
}
