using System.Net;

namespace Filmodex.Api.Http;

/// <summary>Adres portalu (App:PublicUrl). Od niego zależą linki w poczcie, powrót z Google i passkeys.</summary>
public sealed class PublicUrl
{
    public PublicUrl(IConfiguration configuration)
    {
        var value = configuration["App:PublicUrl"]?.Trim() is { Length: > 0 } url ? url : "http://localhost:8090";
        var uri = new Uri(value);
        (Value, Host) = (uri.GetLeftPart(UriPartial.Authority), uri.Host);
    }

    public string Value { get; }
    public string Host { get; }

    /// <summary>Przeglądarki nie pozwalają na passkeys, gdy adresem jest numer IP.</summary>
    public bool AllowsPasskeys => !IPAddress.TryParse(Host.Trim('[', ']'), out _);
}
