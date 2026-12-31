using SkiaSharp;

namespace Filmodex.Images;

/// <param name="Width">Największy rozmiar zapisanego obrazu.</param>
/// <param name="Height">Największy rozmiar zapisanego obrazu.</param>
/// <param name="MinSide">Mniejsze pliki odrzucamy.</param>
/// <param name="MaxSide">Większe pliki odrzucamy.</param>
public sealed record ImageLimits(int Width, int Height, int MinSide, int MaxSide);

/// <summary>Kwadratowy wycinek. Left i Top od 0 do 1 mówią, gdzie leży w wolnym miejscu, a Size to bok jako część krótszego boku obrazu.</summary>
public sealed record SquareCut(float Left, float Top, float Size)
{
    public static readonly SquareCut Middle = new(0.5f, 0.5f, 1);
}

/// <summary>
/// Sprawdza obraz przez pełne odczytanie obrazu i zapisuje go od nowa jako mały WebP.
/// Do przeglądarki nigdy nie trafiają więc bajty przysłane z zewnątrz ani metadane pliku.
/// </summary>
public static class SafeImage
{
    private const long MaxPixels = 40_000_000;

    // Duży PNG zajmuje po rozpakowaniu do 160 MB, więc naraz przetwarzamy najwyżej dwa obrazy.
    private static readonly SemaphoreSlim Slots = new(2);

    /// <summary>Zwraca gotowy WebP albo null, gdy plik nie jest poprawnym JPEG, PNG lub WebP.</summary>
    public static Task<byte[]?> ConvertAsync(byte[] source, ImageLimits limits, CancellationToken cancellationToken) =>
        RunAsync(() => Convert(source, limits), cancellationToken);

    /// <summary>Kwadrat 192 na 192, obrócony tak, jak każe zdjęcie z telefonu. Z animacji zostaje pierwsza klatka. Null, gdy to nie obraz.</summary>
    public static Task<byte[]?> ToAvatarAsync(byte[] source, SquareCut cut, CancellationToken cancellationToken) =>
        RunAsync(() => Avatar(source, cut), cancellationToken);

    private static async Task<byte[]?> RunAsync(Func<byte[]?> work, CancellationToken cancellationToken)
    {
        await Slots.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(work, cancellationToken);
        }
        finally
        {
            Slots.Release();
        }
    }

    /// <summary>Mały JPEG do maila, bo części programów pocztowych nie pokazuje WebP. Null, gdy to nie obraz.</summary>
    public static byte[]? ToMail(byte[] webp, int width, int height)
    {
        using var full = SKBitmap.Decode(webp);
        if (full is null) return null;
        var scale = Math.Min(1f, Math.Min((float)width / full.Width, (float)height / full.Height));
        using var small = full.Resize(new SKImageInfo(Math.Max(1, (int)(full.Width * scale)), Math.Max(1, (int)(full.Height * scale))), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        using var encoded = small?.Encode(SKEncodedImageFormat.Jpeg, 78);
        return encoded?.ToArray();
    }

    private static byte[]? Convert(byte[] source, ImageLimits limits)
    {
        using var data = SKData.CreateCopy(source);
        using var codec = SKCodec.Create(data);
        if (codec is null || !IsAllowed(codec, limits.MinSide, limits.MaxSide)) return null;
        var (width, height) = (codec.Info.Width, codec.Info.Height);

        // JPEG i WebP umieją od razu odczytać mniejszy obraz. Zapas daje ładniejsze końcowe zmniejszenie.
        var scale = Math.Min(1f, Math.Min((float)limits.Width / width, (float)limits.Height / height));
        var decoded = codec.GetScaledDimensions(Math.Min(1f, scale * 1.5f));
        using var full = new SKBitmap(new SKImageInfo(decoded.Width, decoded.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (codec.GetPixels(full.Info, full.GetPixels()) != SKCodecResult.Success) return null;

        var size = new SKImageInfo(Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
        using var small = full.Resize(size, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        using var encoded = small?.Encode(SKEncodedImageFormat.Webp, 80);
        return encoded?.ToArray();
    }

    private static bool IsAllowed(SKCodec codec, int minSide, int maxSide)
    {
        var (width, height) = (codec.Info.Width, codec.Info.Height);
        return codec.EncodedFormat is SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png or SKEncodedImageFormat.Webp
            && Math.Min(width, height) >= minSide && Math.Max(width, height) <= maxSide && (long)width * height <= MaxPixels;
    }

    private static byte[]? Avatar(byte[] source, SquareCut cut)
    {
        const int side = 192;
        using var data = SKData.CreateCopy(source);
        using var codec = SKCodec.Create(data);
        if (codec is null || !IsAllowed(codec, 32, 10_000)) return null;

        var wanted = Math.Min(codec.Info.Width, codec.Info.Height) * cut.Size;
        var decoded = codec.GetScaledDimensions(Math.Min(1f, side * 1.5f / wanted));
        using var full = new SKBitmap(new SKImageInfo(decoded.Width, decoded.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (codec.GetPixels(full.Info, full.GetPixels()) != SKCodecResult.Success) return null;

        // Telefon zapisuje zdjęcie bokiem i dopisuje, jak je obrócić. Przeglądarka pokazała je już obrócone, więc wycinek liczymy na obróconym.
        var (w, h) = ((float)full.Width, (float)full.Height);
        var turn = codec.EncodedOrigin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
            _ => SKMatrix.Identity,
        };
        if (codec.EncodedOrigin >= SKEncodedOrigin.LeftTop) (w, h) = (h, w);
        var square = Math.Min(w, h) * cut.Size;

        using var small = new SKBitmap(new SKImageInfo(side, side, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(small))
        using (var picture = SKImage.FromBitmap(full))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(side / square);
            canvas.Translate(-(w - square) * cut.Left, -(h - square) * cut.Top);
            canvas.Concat(turn);
            canvas.DrawImage(picture, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }

        using var encoded = small.Encode(SKEncodedImageFormat.Webp, 80);
        return encoded?.ToArray();
    }
}
