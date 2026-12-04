using SkiaSharp;

namespace Picatron.Services;

/// <summary>Ajustes del editor: brillo, contraste y saturación de −1 a 1, y recorte en fracciones (0–1).</summary>
public record EditSettings(double Brightness, double Contrast, double Saturation, SKRect? Crop);

/// <summary>
/// Editor básico no destructivo: aplica los ajustes sobre una copia de los píxeles y guarda el resultado
/// como un archivo nuevo, sin tocar el original.
/// </summary>
public static class ImageEditor
{
    /// <summary>Aplica recorte y ajustes de color. Devuelve un bitmap nuevo (el original no cambia).</summary>
    public static SKBitmap Apply(SKBitmap source, EditSettings s)
    {
        SKBitmap work;
        if (s.Crop is { } c && (c.Left > 0.001 || c.Top > 0.001 || c.Right < 0.999 || c.Bottom < 0.999))
        {
            var rect = SKRectI.Round(new SKRect(c.Left * source.Width, c.Top * source.Height, c.Right * source.Width, c.Bottom * source.Height));
            rect.Intersect(new SKRectI(0, 0, source.Width, source.Height));
            using var subset = new SKBitmap();
            source.ExtractSubset(subset, rect);
            work = subset.Copy(); // ExtractSubset comparte memoria con el original: se hace una copia propia
        }
        else work = source.Copy();

        if (Math.Abs(s.Brightness) < 0.001 && Math.Abs(s.Contrast) < 0.001 && Math.Abs(s.Saturation) < 0.001) return work;

        float sat = (float)(1 + s.Saturation);
        float k = (float)(1 + s.Contrast);
        float shift = 128 - 128 * k + (float)s.Brightness * 100;
        // Bgra8888: azul, verde, rojo, alfa.
        unsafe
        {
            {
                byte* p = (byte*)work.GetPixels();
                byte* end = p + work.ByteCount;
                for (; p < end; p += 4)
                {
                    float b = p[0], g = p[1], r = p[2];
                    float l = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                    r = l + (r - l) * sat; g = l + (g - l) * sat; b = l + (b - l) * sat;
                    r = r * k + shift; g = g * k + shift; b = b * k + shift;
                    // En píxeles semitransparentes (premultiplicados) el color no puede superar el alfa.
                    float max = p[3];
                    p[0] = (byte)Math.Clamp(b, 0, max);
                    p[1] = (byte)Math.Clamp(g, 0, max);
                    p[2] = (byte)Math.Clamp(r, 0, max);
                }
            }
        }
        work.NotifyPixelsChanged();
        return work;
    }

    /// <summary>
    /// Ajuste automático: estira el rango de luminosidad (percentiles 1 % y 99 %) al rango completo.
    /// Devuelve brillo y contraste en las unidades del editor.
    /// </summary>
    public static (double Brightness, double Contrast) Auto(SKBitmap bitmap)
    {
        Span<int> hist = stackalloc int[256];
        var px = bitmap.GetPixelSpan();
        int count = 0;
        for (int i = 0; i + 3 < px.Length; i += 16) // muestreo: uno de cada cuatro píxeles
        {
            hist[(int)(0.0722 * px[i] + 0.7152 * px[i + 1] + 0.2126 * px[i + 2])]++;
            count++;
        }
        int lo = 0, hi = 255, acc = 0;
        for (int v = 0; v < 256; v++) { acc += hist[v]; if (acc >= count * 0.01) { lo = v; break; } }
        acc = 0;
        for (int v = 255; v >= 0; v--) { acc += hist[v]; if (acc >= count * 0.01) { hi = v; break; } }
        if (hi - lo < 10) return (0, 0);
        double k = Math.Min(255.0 / (hi - lo), 2);
        // (v−128)·k + 128 + B lleva lo→0: B = −(lo−128)·k − 128
        double b = (-(lo - 128) * k - 128) / 100;
        return (Math.Clamp(b, -1, 1), Math.Clamp(k - 1, -1, 1));
    }

    /// <summary>Guarda la imagen editada como archivo nuevo junto al original: «nombre (editada).ext».</summary>
    public static string SaveCopy(string originalPath, EditSettings s)
    {
        using var full = ThumbnailLoader.DecodeOriented(originalPath) ?? throw new InvalidOperationException("No se pudo leer la imagen.");
        using var edited = Apply(full, s);
        var ext = FileOperations.CanReencode(originalPath) ? Path.GetExtension(originalPath) : ".png";
        var format = ext.ToLowerInvariant() switch { ".png" => SKEncodedImageFormat.Png, ".webp" => SKEncodedImageFormat.Webp, _ => SKEncodedImageFormat.Jpeg };
        using var image = SKImage.FromBitmap(edited);
        using var data = image.Encode(format, 92) ?? throw new InvalidOperationException("No se pudo codificar la imagen.");
        var bytes = data.ToArray();

        // Se conservan los metadatos del original, pero los píxeles ya están derechos: orientación = 1.
        var original = File.ReadAllBytes(originalPath); // nosemgrep: unbounded-file-read (solo imágenes (editor))
        bytes = MetadataTools.CarryOver(original, bytes, dropOrientation: true);
        JpegOrientation.ResetOrientation(bytes);

        var target = FileOperations.UniquePath(Path.Combine(Path.GetDirectoryName(originalPath)!,
            $"{Path.GetFileNameWithoutExtension(originalPath)} (editada){ext}"));
        File.WriteAllBytes(target, bytes);
        return target;
    }
}
