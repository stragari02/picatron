using System.Text;

namespace Picatron.Services;

/// <summary>
/// Copia o elimina metadatos manipulando los bloques del archivo, sin tocar los píxeles:
/// segmentos APPn/COM de JPEG, chunks de texto/EXIF de PNG y chunks EXIF/XMP de WebP.
/// </summary>
public static class MetadataTools
{
    private static readonly HashSet<string> PngMetadataChunks = ["tEXt", "zTXt", "iTXt", "eXIf", "tIME", "pHYs", "iCCP", "sRGB", "gAMA", "cHRM"];
    private static readonly HashSet<string> PngPrivateChunks = ["tEXt", "zTXt", "iTXt", "eXIf", "tIME"];

    // ── Conservar metadatos al volver a guardar los píxeles ──

    /// <summary>
    /// Pasa los metadatos del archivo original al recién codificado (JPEG: APP1–APP15 y COM; PNG: textos,
    /// EXIF, perfil de color…). <paramref name="dropOrientation"/> descarta el EXIF de PNG si ya se aplicó el giro.
    /// </summary>
    public static byte[] CarryOver(byte[] original, byte[] encoded, bool dropOrientation)
    {
        if (IsJpeg(original) && IsJpeg(encoded)) return CarryJpeg(original, encoded);
        if (IsPng(original) && IsPng(encoded)) return CarryPng(original, encoded, dropOrientation);
        return encoded;
    }

    private static byte[] CarryJpeg(byte[] original, byte[] encoded)
    {
        var meta = JpegSegments(original).Where(s => s.Marker is >= 0xE1 and <= 0xEF or 0xFE).ToList();
        if (meta.Count == 0) return encoded;
        var segs = JpegSegments(encoded);
        using var ms = new MemoryStream();
        ms.Write([0xFF, 0xD8]);
        long cursor = 2;
        // APP0 del archivo nuevo (JFIF) primero, luego los metadatos originales, luego el resto.
        foreach (var s in segs.Where(s => s.Marker == 0xE0)) ms.Write(encoded, (int)s.Start, (int)s.Length);
        foreach (var s in meta) ms.Write(original, (int)s.Start, (int)s.Length);
        foreach (var s in segs)
        {
            if (s.Marker is >= 0xE0 and <= 0xEF or 0xFE) { cursor = s.Start + s.Length; continue; }
            ms.Write(encoded, (int)s.Start, (int)s.Length);
            cursor = s.Start + s.Length;
        }
        ms.Write(encoded, (int)cursor, encoded.Length - (int)cursor); // datos comprimidos y EOI
        return ms.ToArray();
    }

    private static byte[] CarryPng(byte[] original, byte[] encoded, bool dropOrientation)
    {
        var have = PngChunks(encoded).Select(c => c.Type).ToHashSet();
        var meta = PngChunks(original)
            .Where(c => PngMetadataChunks.Contains(c.Type) && !have.Contains(c.Type) && !(dropOrientation && c.Type == "eXIf"))
            .ToList();
        if (meta.Count == 0) return encoded;
        var ihdr = PngChunks(encoded).First(c => c.Type == "IHDR");
        long after = ihdr.Start + ihdr.Length;
        using var ms = new MemoryStream();
        ms.Write(encoded, 0, (int)after);
        foreach (var c in meta) ms.Write(original, (int)c.Start, (int)c.Length);
        ms.Write(encoded, (int)after, encoded.Length - (int)after);
        return ms.ToArray();
    }

    // ── Quitar metadatos (privacidad) ──

    /// <summary>
    /// Devuelve el archivo sin metadatos personales (EXIF con GPS, fechas y cámara; XMP; comentarios; textos).
    /// Conserva lo necesario para ver bien la imagen: perfil de color y, en JPEG, la orientación.
    /// Devuelve null si el formato no se puede limpiar.
    /// </summary>
    /// <summary>
    /// ¿Se le pueden quitar los metadatos? Mira solo la firma (los primeros bytes), sin leer el archivo entero:
    /// así los vídeos y otros formatos se descartan sin cargarlos en memoria.
    /// </summary>
    public static bool CanStrip(string path)
    {
        try
        {
            var head = new byte[16];
            using var fs = File.OpenRead(path);
            int n = fs.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            if (n < head.Length) Array.Resize(ref head, n);
            return IsJpeg(head) || IsPng(head) || IsWebp(head);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public static byte[]? Strip(byte[] b, out int removedBytes)
    {
        removedBytes = 0;
        if (IsJpeg(b)) return StripJpeg(b, out removedBytes);
        if (IsPng(b)) return StripPng(b, out removedBytes);
        if (IsWebp(b)) return StripWebp(b, out removedBytes);
        return null;
    }

    private static byte[] StripJpeg(byte[] b, out int removed)
    {
        int orientation = 1;
        var segs = JpegSegments(b);
        foreach (var s in segs.Where(s => s.Marker == 0xE1))
            orientation = Math.Max(orientation, ReadJpegOrientation(b, s));
        removed = 0;
        using var ms = new MemoryStream();
        ms.Write([0xFF, 0xD8]);
        long cursor = 2;
        foreach (var s in segs)
        {
            cursor = s.Start + s.Length;
            bool icc = s.Marker == 0xE2 && Encoding.ASCII.GetString(b, (int)s.Start + 4, Math.Min(11, (int)s.Length - 4)) == "ICC_PROFILE";
            bool keep = s.Marker == 0xE0 || icc || s.Marker == 0xEE /* Adobe: transformación de color */ || s.Marker is < 0xE0 or > 0xEF and not 0xFE;
            if (keep) ms.Write(b, (int)s.Start, (int)s.Length);
            else removed += (int)s.Length;
        }
        ms.Write(b, (int)cursor, b.Length - (int)cursor);
        var result = ms.ToArray();
        // La orientación no es un dato personal y sin ella la foto se vería girada: se vuelve a poner.
        return orientation is > 1 and <= 8 ? JpegOrientation.WithOrientation(result, orientation) : result;
    }

    private static int ReadJpegOrientation(byte[] b, Segment s)
    {
        long data = s.Start + 4;
        if (s.Length < 20 || !b.AsSpan((int)data, 6).SequenceEqual("Exif\0\0"u8)) return 1;
        long tiff = data + 6;
        bool le = b[tiff] == 'I';
        int U16(long o) => le ? b[o] | b[o + 1] << 8 : b[o] << 8 | b[o + 1];
        uint U32(long o) => le ? (uint)(b[o] | b[o + 1] << 8 | b[o + 2] << 16 | b[o + 3] << 24) : (uint)(b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3]);
        long end = s.Start + s.Length;
        long ifd = tiff + U32(tiff + 4);
        if (ifd + 2 > end) return 1;
        int n = U16(ifd);
        for (int i = 0; i < n && ifd + 2 + i * 12 + 12 <= end; i++)
        {
            long e = ifd + 2 + i * 12;
            if (U16(e) == 0x0112) return U16(e + 8);
        }
        return 1;
    }

    private static byte[] StripPng(byte[] b, out int removed)
    {
        removed = 0;
        using var ms = new MemoryStream();
        ms.Write(b, 0, 8);
        foreach (var c in PngChunks(b))
        {
            if (PngPrivateChunks.Contains(c.Type)) { removed += (int)c.Length; continue; }
            ms.Write(b, (int)c.Start, (int)c.Length);
        }
        return ms.ToArray();
    }

    private static byte[] StripWebp(byte[] b, out int removed)
    {
        removed = 0;
        using var ms = new MemoryStream();
        ms.Write(b, 0, 12);
        long pos = 12, end = Math.Min(b.Length, 8 + (long)BitConverter.ToUInt32(b, 4));
        while (pos + 8 <= end)
        {
            string id = Encoding.ASCII.GetString(b, (int)pos, 4);
            long size = BitConverter.ToUInt32(b, (int)pos + 4);
            long total = 8 + size + (size & 1);
            if (pos + total > b.Length) total = b.Length - pos;
            if (id is "EXIF" or "XMP ") { removed += (int)total; pos += total; continue; }
            int at = (int)ms.Position;
            ms.Write(b, (int)pos, (int)total);
            if (id == "VP8X")
            {
                // Quita las banderas de EXIF (0x08) y XMP (0x04) del encabezado extendido.
                var bytes = ms.GetBuffer();
                bytes[at + 8] = (byte)(bytes[at + 8] & ~0x0C);
            }
            pos += total;
        }
        var result = ms.ToArray();
        BitConverter.GetBytes((uint)(result.Length - 8)).CopyTo(result, 4); // tamaño RIFF
        return result;
    }

    // ── Bloques ──

    private record Segment(byte Marker, long Start, long Length);
    private record Chunk(string Type, long Start, long Length);

    private static bool IsJpeg(byte[] b) => b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8;
    private static bool IsPng(byte[] b) => b.Length > 8 && b[0] == 0x89 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G';
    private static bool IsWebp(byte[] b) => b.Length > 12 && Encoding.ASCII.GetString(b, 0, 4) == "RIFF" && Encoding.ASCII.GetString(b, 8, 4) == "WEBP";

    /// <summary>Segmentos de cabecera de un JPEG hasta el inicio de los datos (SOS), sin incluirlo.</summary>
    private static List<Segment> JpegSegments(byte[] b)
    {
        var list = new List<Segment>();
        long pos = 2;
        while (pos + 4 <= b.Length && b[pos] == 0xFF)
        {
            byte marker = b[pos + 1];
            if (marker is 0xDA or 0xD9) break;
            int len = b[pos + 2] << 8 | b[pos + 3];
            if (len < 2 || pos + 2 + len > b.Length) break;
            list.Add(new Segment(marker, pos, len + 2));
            pos += 2 + len;
        }
        return list;
    }

    private static List<Chunk> PngChunks(byte[] b)
    {
        var list = new List<Chunk>();
        long pos = 8;
        while (pos + 12 <= b.Length)
        {
            long len = (uint)(b[pos] << 24 | b[pos + 1] << 16 | b[pos + 2] << 8 | b[pos + 3]);
            if (pos + 12 + len > b.Length) break;
            var type = Encoding.ASCII.GetString(b, (int)pos + 4, 4);
            list.Add(new Chunk(type, pos, len + 12));
            pos += len + 12;
            if (type == "IEND") break;
        }
        return list;
    }
}
