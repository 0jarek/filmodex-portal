using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace Filmodex.Pictures;

public sealed record S3Options(Uri Address, string Region, string Bucket, string AccessKey, string SecretKey);

/// <summary>Wybór magazynu przy wdrożeniu. Złe ustawienie zatrzymuje start z wyjaśnieniem, a sam brak połączenia już nie.</summary>
public static partial class PictureSettings
{
    [GeneratedRegex(@"^[a-z0-9][a-z0-9.-]{1,61}[a-z0-9]\z", RegexOptions.CultureInvariant)]
    private static partial Regex BucketName();

    /// <summary>"folder" albo "s3".</summary>
    public static string Kind(IConfiguration configuration) =>
        configuration["Pictures:Kind"] is not { Length: > 0 } kind ? "folder"
            : kind is "folder" or "s3" ? kind : throw Wrong($"FILMODEX_PICTURES ma wartość „{kind}”, a może być tylko folder albo s3.");

    /// <summary>Bez podanego rodzaju otwiera magazyn wybrany przy wdrożeniu. Drugi jest potrzebny tylko przy przenoszeniu.</summary>
    public static IPictureStore Open(IConfiguration configuration, string? kind = null) =>
        (kind ?? Kind(configuration)) == "s3" ? new S3Store(S3(configuration)) : new FolderStore(configuration["Pictures:Folder"] is { Length: > 0 } folder ? folder : "/pictures");

    /// <summary>Zdanie o złym ustawieniu albo null. Program wypisuje je przy starcie zamiast błędu z kodem.</summary>
    public static string? Mistake(IConfiguration configuration)
    {
        try
        {
            Open(configuration).Dispose();
            return null;
        }
        catch (InvalidOperationException exception)
        {
            return exception.Message;
        }
    }

    public static S3Options S3(IConfiguration configuration)
    {
        var s3 = configuration.GetSection("Pictures:S3");
        if (string.IsNullOrWhiteSpace(s3["Url"])) throw Wrong("brakuje FILMODEX_S3_URL, na przykład http://192.168.1.20:9000.");
        if (!Uri.TryCreate(s3["Url"], UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https") || address.PathAndQuery != "/" || address.UserInfo != "" || address.Fragment != "")
            throw Wrong("FILMODEX_S3_URL musi być samym adresem z http:// albo https://, bez nazwy bucketu, na przykład http://192.168.1.20:9000.");
        if (s3["Bucket"] is not { } bucket || !BucketName().IsMatch(bucket)) throw Wrong("FILMODEX_S3_BUCKET jest pusty albo nie jest poprawną nazwą bucketu.");
        // Bez tego S3 byłoby po cichu nieosiągalne, bo API i kopie nie wychodzą poza sieci kontenerów.
        if (s3.GetValue("Offline", false)) throw Wrong("magazyn S3 wymaga też FILMODEX_S3_OFFLINE=false. Bez tego API i kopie nie wyjdą poza sieci kontenerów.");
        return new S3Options(address, s3["Region"] is { Length: > 0 } region ? region : "us-east-1", bucket, Key(configuration, "s3_access_key"), Key(configuration, "s3_secret_key"));
    }

    private static string Key(IConfiguration configuration, string name) =>
        configuration[name]?.Trim() is { Length: > 0 } key ? key : throw Wrong($"plik secrets/{name} jest pusty. Wpisz w nim klucz do S3.");

    private static InvalidOperationException Wrong(string text) => new("Złe ustawienie magazynu obrazków: " + text);
}
