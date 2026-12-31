using System.Security.Cryptography;
using System.Text;
using Sodium;

namespace Filmodex.Data;

/// <summary>
/// Szyfrowanie w jedną stronę (sealed box z libsodium): API szyfruje kluczem publicznym workera,
/// a odczytać może tylko worker, bo tylko on ma plik worker_encryption_key.
/// </summary>
public static class WorkerSeal
{
    public const string PasswordContext = "smtp_password";

    /// <param name="context">Do czego należy treść. Przeniesiona gdzie indziej się nie odczyta.</param>
    public static byte[] Seal(byte[] value, byte[] publicKey, string context) =>
        SealedPublicKeyBox.Create([.. Prefix(context), .. value], publicKey);

    public static byte[] Open(byte[] sealedValue, KeyPair keys, string context)
    {
        var value = SealedPublicKeyBox.Open(sealedValue, keys);
        var prefix = Prefix(context);
        return value.AsSpan().StartsWith(prefix) ? value[prefix.Length..] : throw new CryptographicException("Treść należy do czegoś innego.");
    }

    public static string KeyVersion(byte[] publicKey) => Convert.ToHexStringLower(SHA256.HashData(publicKey))[..16];

    private static byte[] Prefix(string context) => Encoding.UTF8.GetBytes(context + "\0");
}

/// <summary>Zaszyfrowana część wiadomości. Rodzaj i odbiorca są w kolejce jawnie.</summary>
/// <param name="Stop">Tylko w powiadomieniach i newsletterze.</param>
/// <param name="Portal">Adres portalu, do linków przy tytułach w newsletterze.</param>
public sealed record MailPayload(string AppName, string Language, string? Link, StopLinks? Stop = null, string? Portal = null);

/// <summary>Wyłączenie maili jednym kliknięciem.</summary>
/// <param name="Page">Strona portalu. Token jest po znaku #.</param>
/// <param name="Address">Adres dla programu pocztowego, do nagłówka List-Unsubscribe.</param>
public sealed record StopLinks(string Page, string Address);
