using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace Picatron.Services;

/// <summary>
/// Decodifica imágenes para la galería y el visor con SkiaSharp, aplicando la orientación EXIF
/// (las fotos de móvil guardan los píxeles "acostados" y una etiqueta que dice cómo girarlos).
/// </summary>
public static class ThumbnailLoader
{
    // Limita las decodificaciones simultáneas para no saturar CPU ni disco.
    private static readonly SemaphoreSlim Gate = new(Math.Max(2, Environment.ProcessorCount - 1));

    /// <summary>Carga externa para formatos que Skia no decodifica (HEIC, RAW, TIFF, vídeo…). La pone el arranque.</summary>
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
            return null; // archivo dañado o formato no soportado
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Carga la imagen para el visor, reduciéndola si su lado mayor supera <paramref name="maxSide"/>.
    /// Una foto de 50 MP a tamaño completo ocupa ~200 MB; limitada a 4096 px, unos 50 MB.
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

    /// <summary>Ancho y alto tal como se ven (ya girados según EXIF), leyendo solo la cabecera.</summary>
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

    /// <summary>Orientación EXIF del archivo (1 = normal), o 1 si no se puede leer.</summary>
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
    /// Decodifica a un ancho visible (<paramref name="width"/>) o a un lado máximo, ya orientada.
    /// En JPEG usa la reducción nativa del códec (1/2, 1/4, 1/8), mucho más rápida que decodificar entero.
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

    /// <summary>Aplica la orientación EXIF a los píxeles. Libera el original si crea uno nuevo.</summary>
    public static SKBitmap Orient(SKBitmap src, SKEncodedOrigin origin)
    {
        if (origin == SKEncodedOrigin.TopLeft) return src;
        int w = src.Width, h = src.Height;
        bool swap = Swaps(origin);
        var dst = new SKBitmap(new SKImageInfo(swap ? h : w, swap ? w : h, src.ColorType, src.AlphaType));
        // Matriz que lleva cada píxel guardado (x, y) a su posición visible (x', y').
        var m = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),     // espejo horizontal
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1), // 180°
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),   // espejo vertical
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),       // trasponer
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),     // 90° horario
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1), // transversal
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),   // 90° antihorario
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

    /// <summary>Copia los píxeles de Skia a un Bitmap de Avalonia y libera el de Skia.</summary>
    public static Bitmap ToAvalonia(SKBitmap source)
    {
        using (source)
        {
            return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, source.GetPixels(),
                new PixelSize(source.Width, source.Height), new Vector(96, 96), source.RowBytes);
        }
    }
}
