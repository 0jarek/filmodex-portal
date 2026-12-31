using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Filmodex.Pictures;

/// <summary>Plik w magazynie. Nazwą jest skrót treści, więc raz zapisany nigdy się nie zmienia.</summary>
public sealed record StoredPicture(string Sha256, long Bytes);

/// <summary>Miejsce na obrazki: folder albo S3. Tylko przez nie portal zapisuje, czyta i usuwa pliki obrazków.</summary>
public interface IPictureStore : IDisposable
{
    /// <summary>"folder" albo "s3".</summary>
    string Kind { get; }

    /// <summary>Null, gdy magazyn działa, a pliku na pewno nie ma. Brak dostępu to <see cref="PictureStoreException"/>.</summary>
    Task<byte[]?> ReadAsync(string name, CancellationToken cancellationToken);

    /// <summary>Plik pojawia się pod swoją nazwą dopiero cały.</summary>
    Task WriteAsync(string name, byte[] data, CancellationToken cancellationToken);

    /// <summary>Brak pliku nie jest błędem.</summary>
    Task DeleteAsync(string name, CancellationToken cancellationToken);

    /// <summary>Wszystkie obrazki. Obcych plików tu nie ma.</summary>
    Task<List<StoredPicture>> ListAsync(CancellationToken cancellationToken);
}

/// <param name="code">Kod, który panel zamienia na zdanie: unavailable, denied, no_bucket, full, missing albo changed.</param>
public sealed class PictureStoreException(string code, string message, Exception? inner = null) : Exception(message, inner)
{
    public string Code => code;
}

public static partial class PictureName
{
    /// <summary>Numer portalu, do którego należy magazyn. Odróżnia właściwe miejsce od pustego punktu montowania i od magazynu innego portalu.</summary>
    public const string Marker = "filmodex.txt";

    [GeneratedRegex(@"^([0-9a-f]{2})/(\1[0-9a-f]{62})\.webp\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    /// <summary>Podfolder z dwóch znaków, żeby w jednym folderze nie było kilkunastu tysięcy plików.</summary>
    public static string Of(string sha256) => $"{sha256[..2]}/{sha256}.webp";

    /// <summary>Skrót z nazwy albo null, gdy to nie jest plik portalu.</summary>
    public static string? Sha256Of(string name) => Pattern().Match(name) is { Success: true } match ? match.Groups[2].Value : null;

    public static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
}
