namespace Picatron.Services;

/// <summary>
/// Lossless JPEG rotation: instead of recompressing the pixels, changes the EXIF
/// orientation tag (0x0112), which every modern viewer respects.
/// </summary>
public static class JpegOrientation
{
    // Resulting orientation when rotating 90° (index = current orientation, 1..8).
    private static readonly int[] Clockwise = [0, 6, 7, 8, 5, 2, 3, 4, 1];
    private static readonly int[] CounterClockwise = [0, 8, 5, 6, 7, 4, 1, 2, 3];

    public static int Rotate(int orientation, bool clockwise) =>
        (clockwise ? Clockwise : CounterClockwise)[orientation is >= 1 and <= 8 ? orientation : 1];

    /// <summary>
    /// Tries to rotate by changing only the tag. Returns false if the file has EXIF but no
    /// orientation tag (adding it would require rewriting the EXIF block); then it's rotated by pixels.
    /// </summary>
    public static bool TryRotate(string path, bool clockwise)
    {
        var b = File.ReadAllBytes(path); // nosemgrep: unbounded-file-read (JPEG only)
        if (b.Length < 4 || b[0] != 0xFF || b[1] != 0xD8) return false;

        long pos = 2;
        long insertAt = 2; // after SOI, or after APP0 (JFIF) if present
        while (pos + 4 <= b.Length && b[pos] == 0xFF)
        {
            byte marker = b[pos + 1];
            if (marker is 0xDA or 0xD9) break; // data starts: no more metadata
            int len = b[pos + 2] << 8 | b[pos + 3];
            if (len < 2 || pos + 2 + len > b.Length) return false;
            long data = pos + 4;

            if (marker == 0xE0) insertAt = pos + 2 + len;
            if (marker == 0xE1 && len >= 16 && b.AsSpan((int)data, 6).SequenceEqual("Exif\0\0"u8))
            {
                if (!TryFindOrientation(b, data + 6, len - 8, out long valueAt, out bool le)) return false;
                int current = le ? b[valueAt] | b[valueAt + 1] << 8 : b[valueAt] << 8 | b[valueAt + 1];
                int next = Rotate(current, clockwise);
                if (le) { b[valueAt] = (byte)next; b[valueAt + 1] = 0; }
                else { b[valueAt] = 0; b[valueAt + 1] = (byte)next; }
                WriteAtomically(path, b);
                return true;
            }
            pos += 2 + len;
        }

        // No EXIF: a minimal block with only the orientation is inserted.
        WriteAtomically(path, Insert(b, insertAt, MinimalExif(Rotate(1, clockwise))));
        return true;
    }

    /// <summary>Sets the EXIF orientation of an in-memory JPEG to 1 (normal), if it has one.</summary>
    public static void ResetOrientation(byte[] b)
    {
        if (b.Length < 4 || b[0] != 0xFF || b[1] != 0xD8) return;
        long pos = 2;
        while (pos + 4 <= b.Length && b[pos] == 0xFF)
        {
            byte marker = b[pos + 1];
            if (marker is 0xDA or 0xD9) return;
            int len = b[pos + 2] << 8 | b[pos + 3];
            if (len < 2 || pos + 2 + len > b.Length) return;
            if (marker == 0xE1 && len >= 16 && b.AsSpan((int)pos + 4, 6).SequenceEqual("Exif\0\0"u8)
                && TryFindOrientation(b, pos + 10, len - 8, out long at, out bool le))
            {
                if (le) { b[at] = 1; b[at + 1] = 0; } else { b[at] = 0; b[at + 1] = 1; }
                return;
            }
            pos += 2 + len;
        }
    }

    /// <summary>Adds to a JPEG without EXIF a minimal block with the given orientation (after APP0 if present).</summary>
    public static byte[] WithOrientation(byte[] jpegWithoutExif, int orientation)
    {
        long insertAt = 2;
        if (jpegWithoutExif.Length > 6 && jpegWithoutExif[2] == 0xFF && jpegWithoutExif[3] == 0xE0)
            insertAt = 4 + (jpegWithoutExif[4] << 8 | jpegWithoutExif[5]);
        return Insert(jpegWithoutExif, insertAt, MinimalExif(orientation));
    }

    private static byte[] Insert(byte[] b, long at, byte[] segment)
    {
        var output = new byte[b.Length + segment.Length];
        Buffer.BlockCopy(b, 0, output, 0, (int)at);
        Buffer.BlockCopy(segment, 0, output, (int)at, segment.Length);
        Buffer.BlockCopy(b, (int)at, output, (int)at + segment.Length, b.Length - (int)at);
        return output;
    }

    private static bool TryFindOrientation(byte[] b, long tiff, long length, out long valueAt, out bool le)
    {
        valueAt = 0;
        le = b[tiff] == 'I';
        if (length < 8 || (b[tiff] != 'I' && b[tiff] != 'M')) return false;
        bool little = le;
        uint U32(long o) => little ? (uint)(b[o] | b[o + 1] << 8 | b[o + 2] << 16 | b[o + 3] << 24) : (uint)(b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3]);
        int U16(long o) => little ? b[o] | b[o + 1] << 8 : b[o] << 8 | b[o + 1];

        long ifd = tiff + U32(tiff + 4);
        if (ifd + 2 > tiff + length) return false;
        int count = U16(ifd);
        for (int i = 0; i < count; i++)
        {
            long e = ifd + 2 + i * 12L;
            if (e + 12 > tiff + length) return false;
            if (U16(e) == 0x0112 && U16(e + 2) == 3) // SHORT
            {
                valueAt = e + 8;
                return true;
            }
        }
        return false;
    }

    /// <summary>APP1 "Exif" segment with a single-entry IFD: Orientation.</summary>
    private static byte[] MinimalExif(int orientation)
    {
        byte[] tiff =
        [
            (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8, // big-endian TIFF header, IFD0 at 8
            0, 1,                                    // 1 entry
            0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)orientation, 0, 0, // Orientation, SHORT, 1 value
            0, 0, 0, 0,                              // no more IFDs
        ];
        int len = 2 + 6 + tiff.Length;
        var seg = new byte[2 + len];
        seg[0] = 0xFF; seg[1] = 0xE1;
        seg[2] = (byte)(len >> 8); seg[3] = (byte)len;
        "Exif\0\0"u8.CopyTo(seg.AsSpan(4));
        tiff.CopyTo(seg, 10);
        return seg;
    }

    internal static void WriteAtomically(string path, byte[] bytes)
    {
        var tmp = path + ".picatron.tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, overwrite: true);
    }
}
