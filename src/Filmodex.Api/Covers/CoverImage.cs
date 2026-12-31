using Filmodex.Images;

namespace Filmodex.Api.Covers;

public static class CoverImage
{
    private static readonly ImageLimits Limits = new(Width: 600, Height: 900, MinSide: 50, MaxSide: 10_000);

    /// <summary>Zwraca gotowy WebP albo null, gdy plik nie jest poprawnym JPEG, PNG lub WebP.</summary>
    public static Task<byte[]?> ConvertAsync(byte[] source, CancellationToken cancellationToken) =>
        SafeImage.ConvertAsync(source, Limits, cancellationToken);
}
