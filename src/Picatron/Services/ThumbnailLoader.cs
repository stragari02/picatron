using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace Picatron.Services;

/// <summary>
/// Decodes images for the gallery and the viewer with SkiaSharp, applying the EXIF orientation
/// (phone photos store the pixels "lying down" plus a tag that says how to rotate them).
/// </summary>
public static class ThumbnailLoader
{
    // Limits simultaneous decodes so CPU and disk aren't saturated.
    private static readonly SemaphoreSlim Gate = new(Math.Max(2, Environment.ProcessorCount - 1));

    /// <summary>External loader for formats Skia doesn't decode (HEIC, RAW, TIFF, video…). Set at startup.</summary>
    public static Func<string, int, Bitmap?>? ExternalThumbnail { get; set; }

    public static async Task<Bitmap?> LoadAsync(string path, int width, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Load(path, width, null), ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null; // damaged file or unsupported format
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Loads the image for the viewer, downscaling it if its longest side exceeds <paramref name="maxSide"/>.
    /// A 50 MP photo at full size takes ~200 MB; limited to 4096 px, about 50 MB.
    /// </summary>
    public static Task<Bitmap?> LoadFullAsync(string path, int maxSide) => Task.Run(() =>
    {
        try { return Load(path, null, maxSide); }
        catch { return null; }
    });

    private static Bitmap? Load(string path, int? width, int? maxSide)
    {
        var decoded = DecodeOriented(path, width, maxSide);
        if (decoded is not null) return ToAvalonia(decoded);
        return ExternalThumbnail?.Invoke(path, width ?? maxSide ?? 1024);
    }

    /// <summary>Width and height as displayed (already rotated per EXIF), reading only the header.</summary>
    public static (int Width, int Height)? ReadSize(string path)
    {
        try
        {
            using var codec = SKCodec.Create(path);
            if (codec is null) return null;
            return Swaps(codec.EncodedOrigin) ? (codec.Info.Height, codec.Info.Width) : (codec.Info.Width, codec.Info.Height);
        }
        catch { return null; }
    }

    /// <summary>EXIF orientation of the file (1 = normal), or 1 if it can't be read.</summary>
    public static SKEncodedOrigin ReadOrigin(string path)
    {
        try
        {
            using var codec = SKCodec.Create(path);
            return codec?.EncodedOrigin ?? SKEncodedOrigin.TopLeft;
        }
        catch { return SKEncodedOrigin.TopLeft; }
    }

    public static bool Swaps(SKEncodedOrigin o) =>
        o is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;

    /// <summary>
    /// Decodes to a visible width (<paramref name="width"/>) or to a maximum side, already oriented.
    /// For JPEG it uses the codec's native downscaling (1/2, 1/4, 1/8), much faster than a full decode.
    /// </summary>
    public static SKBitmap? DecodeOriented(string path, int? width = null, int? maxSide = null)
    {
        using var codec = SKCodec.Create(path);
        if (codec is null) return null;
        var origin = codec.EncodedOrigin;
        int sw = codec.Info.Width, sh = codec.Info.Height;
        bool swap = Swaps(origin);
        int dw = swap ? sh : sw, dh = swap ? sw : sh;

        double scale = 1;
        if (width is int w && w < dw) scale = (double)w / dw;
        if (maxSide is int m && Math.Max(dw, dh) * scale > m) scale = (double)m / Math.Max(dw, dh);

        int tw = Math.Max(1, (int)Math.Round(sw * scale)), th = Math.Max(1, (int)Math.Round(sh * scale));
        var native = scale < 1 ? codec.GetScaledDimensions((float)scale) : codec.Info.Size;
        if (native.Width < tw || native.Height < th) native = codec.Info.Size;

        var info = new SKImageInfo(native.Width, native.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var bitmap = new SKBitmap(info);
        var result = codec.GetPixels(info, bitmap.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            bitmap.Dispose();
            if (native == codec.Info.Size) return null;
            info = new SKImageInfo(sw, sh, SKColorType.Bgra8888, SKAlphaType.Premul);
            bitmap = new SKBitmap(info);
            result = codec.GetPixels(info, bitmap.GetPixels());
            if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) { bitmap.Dispose(); return null; }
        }

        if (bitmap.Width != tw || bitmap.Height != th)
        {
            var resized = bitmap.Resize(new SKImageInfo(tw, th, SKColorType.Bgra8888, SKAlphaType.Premul), SKFilterQuality.Medium);
            bitmap.Dispose();
            if (resized is null) return null;
            bitmap = resized;
        }
        return Orient(bitmap, origin);
    }

    /// <summary>Applies the EXIF orientation to the pixels. Releases the original if it creates a new one.</summary>
    public static SKBitmap Orient(SKBitmap src, SKEncodedOrigin origin)
    {
        if (origin == SKEncodedOrigin.TopLeft) return src;
        int w = src.Width, h = src.Height;
        bool swap = Swaps(origin);
        var dst = new SKBitmap(new SKImageInfo(swap ? h : w, swap ? w : h, src.ColorType, src.AlphaType));
        // Matrix that maps each stored pixel (x, y) to its visible position (x', y').
        var m = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),     // mirror horizontal
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1), // 180°
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),   // mirror vertical
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),       // transpose
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),     // 90° clockwise
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1), // transversal
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),   // 90° counterclockwise
            _ => SKMatrix.Identity,
        };
        using (var canvas = new SKCanvas(dst))
        {
            canvas.SetMatrix(m);
            canvas.DrawBitmap(src, 0, 0);
        }
        src.Dispose();
        return dst;
    }

    /// <summary>Copies the Skia pixels into an Avalonia Bitmap and releases the Skia one.</summary>
    public static Bitmap ToAvalonia(SKBitmap source)
    {
        using (source)
        {
            return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, source.GetPixels(),
                new PixelSize(source.Width, source.Height), new Vector(96, 96), source.RowBytes);
        }
    }
}
