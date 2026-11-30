using System.IO.Compression;
using System.Text;
using SkiaSharp;

namespace Picatron.Tests;

/// <summary>Genera imágenes de prueba en una carpeta temporal (se borra al terminar).</summary>
public static class TestFiles
{
    private static readonly string Dir = Path.Combine(Path.GetTempPath(), "picatron-tests-" + Environment.ProcessId);

    public static string NewPath(string name)
    {
        Directory.CreateDirectory(Dir);
        return Path.Combine(Dir, $"{Guid.NewGuid():N}-{name}");
    }

    public static void Cleanup()
    {
        try { if (Directory.Exists(Dir)) Directory.Delete(Dir, true); } catch { }
    }

    /// <summary>Degradado con ruido (como una foto): no tiene nada oculto.</summary>
    public static SKBitmap Natural(int w = 400, int h = 300, int seed = 1)
    {
        var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        var rnd = new Random(seed);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                bmp.SetPixel(x, y, new SKColor((byte)Math.Clamp(x * 255 / w + rnd.Next(-6, 7), 0, 255),
                    (byte)Math.Clamp(y * 255 / h + rnd.Next(-6, 7), 0, 255), (byte)(128 + rnd.Next(-20, 21))));
        return bmp;
    }

    public static string Save(SKBitmap bmp, string name, SKEncodedImageFormat format, int quality = 92)
    {
        var path = NewPath(name);
        using var data = SKImage.FromBitmap(bmp).Encode(format, quality);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    /// <summary>Esconde un mensaje en los bits bajos (RGB, bit alto primero, 4 bytes de longitud delante).</summary>
    public static SKBitmap WithLsbMessage(SKBitmap source, string message)
    {
        var bmp = source.Copy();
        var text = Encoding.UTF8.GetBytes(message);
        var payload = new byte[4 + text.Length];
        payload[0] = (byte)(text.Length >> 24); payload[1] = (byte)(text.Length >> 16);
        payload[2] = (byte)(text.Length >> 8); payload[3] = (byte)text.Length;
        text.CopyTo(payload, 4);
        int bit = 0, total = payload.Length * 8;
        for (int y = 0; y < bmp.Height && bit < total; y++)
            for (int x = 0; x < bmp.Width && bit < total; x++)
            {
                var c = bmp.GetPixel(x, y);
                byte[] ch = [c.Red, c.Green, c.Blue];
                for (int k = 0; k < 3 && bit < total; k++, bit++)
                    ch[k] = (byte)(ch[k] & 0xFE | payload[bit / 8] >> (7 - bit % 8) & 1);
                bmp.SetPixel(x, y, new SKColor(ch[0], ch[1], ch[2]));
            }
        return bmp;
    }

    public static byte[] ZipWithOneFile()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        using (var w = new StreamWriter(zip.CreateEntry("secreto.txt").Open())) w.Write("contenido oculto");
        return ms.ToArray();
    }

    /// <summary>Inserta un chunk de PNG justo antes de IEND.</summary>
    public static byte[] InsertPngChunk(byte[] png, string type, byte[] data)
    {
        var chunk = new MemoryStream();
        void BE(uint v) { chunk.WriteByte((byte)(v >> 24)); chunk.WriteByte((byte)(v >> 16)); chunk.WriteByte((byte)(v >> 8)); chunk.WriteByte((byte)v); }
        BE((uint)data.Length);
        var typed = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
        chunk.Write(typed);
        BE(Crc(typed));
        int iend = png.Length - 12;
        return [.. png[..iend], .. chunk.ToArray(), .. png[iend..]];
    }

    public static uint Crc(byte[] b)
    {
        uint c = 0xFFFFFFFF;
        foreach (var x in b) { c ^= x; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; }
        return c ^ 0xFFFFFFFF;
    }
}
