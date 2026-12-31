using Filmodex.Pictures;
using Microsoft.Extensions.Caching.Memory;

namespace Filmodex.Api.Http;

/// <summary>
/// Avatary, ikony serwerów i obrazki źródeł ocen. Przychodzą w samej odpowiedzi, bo nie mają własnego adresu, i są na każdym ekranie,
/// dlatego zostają w pamięci. Dzięki temu widać je też wtedy, gdy magazyn na chwilę nie działa.
/// </summary>
public sealed class SmallPictures(PictureLibrary pictures) : IDisposable
{
    private readonly MemoryCache _known = new(new MemoryCacheOptions { SizeLimit = 1000 });

    /// <summary>Gotowe adresy data: dla podanych skrótów. Brakujących obrazków nie ma w odpowiedzi.</summary>
    public async Task<Dictionary<string, string>> AddressesAsync(IEnumerable<string?> hashes, CancellationToken cancellationToken) =>
        (await Task.WhenAll(hashes.OfType<string>().Distinct().Select(async sha256 => (Sha256: sha256, Address: await AddressAsync(sha256, cancellationToken)))))
        .Where(found => found.Address is not null).ToDictionary(found => found.Sha256, found => found.Address!);

    private async Task<string?> AddressAsync(string sha256, CancellationToken cancellationToken)
    {
        if (_known.TryGetValue(sha256, out string? known)) return known;
        if (await pictures.ReadAsync(sha256, cancellationToken) is not { } webp) return null;
        return _known.Set(sha256, "data:image/webp;base64," + Convert.ToBase64String(webp), new MemoryCacheEntryOptions { Size = 1, SlidingExpiration = TimeSpan.FromHours(1) });
    }

    public void Dispose() => _known.Dispose();
}
