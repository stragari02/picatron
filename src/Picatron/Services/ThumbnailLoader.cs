using Avalonia.Media.Imaging;
using SkiaSharp;

namespace Picatron.Services;

public static class ThumbnailLoader
{
    // Limita las decodificaciones simultáneas para no saturar CPU ni disco.
    private static readonly SemaphoreSlim Gate = new(Math.Max(2, Environment.ProcessorCount - 1));

    public static async Task<Bitmap?> LoadAsync(string path, int width, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                using var stream = File.OpenRead(path);
                return Bitmap.DecodeToWidth(stream, width, BitmapInterpolationMode.MediumQuality);
            }, ct).ConfigureAwait(false);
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

    /// <summary>Lee solo la cabecera del archivo para obtener ancho y alto, sin decodificar la imagen.</summary>
    public static (int Width, int Height)? ReadSize(string path)
    {
        try
        {
            using var codec = SKCodec.Create(path);
            return codec is null ? null : (codec.Info.Width, codec.Info.Height);
        }
        catch { return null; }
    }

    /// <summary>
    /// Carga la imagen para el visor, reduciéndola si su lado mayor supera <paramref name="maxSide"/>.
    /// Una foto de 50 MP a tamaño completo ocupa ~200 MB; limitada a 4096 px, unos 50 MB.
    /// </summary>
    public static Task<Bitmap?> LoadFullAsync(string path, int maxSide) => Task.Run(() =>
    {
        try
        {
            int w = 0, h = 0;
            using (var codec = SKCodec.Create(path))
            {
                if (codec is not null)
                {
                    w = codec.Info.Width;
                    h = codec.Info.Height;
                }
            }

            using var stream = File.OpenRead(path);
            if (w >= h && w > maxSide)
                return (Bitmap?)Bitmap.DecodeToWidth(stream, maxSide, BitmapInterpolationMode.HighQuality);
            if (h > w && h > maxSide)
                return Bitmap.DecodeToHeight(stream, maxSide, BitmapInterpolationMode.HighQuality);
            return new Bitmap(stream);
        }
        catch { return null; }
    });
}
