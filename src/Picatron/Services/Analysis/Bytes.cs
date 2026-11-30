using System.Text;

namespace Picatron.Services.Analysis;

/// <summary>Lectura segura de enteros y texto en un búfer (devuelve 0 fuera de rango en lugar de fallar).</summary>
internal static class Bytes
{
    public static bool Has(byte[] b, long offset, long count) => offset >= 0 && count >= 0 && offset + count <= b.Length;

    public static ushort BE16(byte[] b, long o) => Has(b, o, 2) ? (ushort)(b[o] << 8 | b[o + 1]) : (ushort)0;
    public static uint BE32(byte[] b, long o) => Has(b, o, 4) ? (uint)(b[o] << 24 | b[o + 1] << 16 | b[o + 2] << 8 | b[o + 3]) : 0;
    public static ushort LE16(byte[] b, long o) => Has(b, o, 2) ? (ushort)(b[o] | b[o + 1] << 8) : (ushort)0;
    public static uint LE24(byte[] b, long o) => Has(b, o, 3) ? (uint)(b[o] | b[o + 1] << 8 | b[o + 2] << 16) : 0;
    public static uint LE32(byte[] b, long o) => Has(b, o, 4) ? (uint)(b[o] | b[o + 1] << 8 | b[o + 2] << 16 | b[o + 3] << 24) : 0;

    public static bool Matches(byte[] b, long o, ReadOnlySpan<byte> sig) =>
        Has(b, o, sig.Length) && b.AsSpan((int)o, sig.Length).SequenceEqual(sig);

    public static string Ascii(byte[] b, long o, int count) =>
        Has(b, o, count) ? Encoding.ASCII.GetString(b, (int)o, count) : string.Empty;

    public static bool IsPrintable(byte c) => c is >= 0x20 and < 0x7F or (byte)'\t' or (byte)'\n' or (byte)'\r';

    public static double PrintableRatio(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return 0;
        int n = 0;
        foreach (var c in data) if (IsPrintable(c)) n++;
        return (double)n / data.Length;
    }

    /// <summary>Texto legible: decodifica como UTF-8 (o Latin-1) y quita nulos finales.</summary>
    public static string Text(byte[] b, long o, long count, bool latin1 = false)
    {
        if (!Has(b, o, count) || count == 0) return string.Empty;
        var s = latin1 ? Encoding.Latin1.GetString(b, (int)o, (int)count) : Encoding.UTF8.GetString(b, (int)o, (int)count);
        return s.TrimEnd('\0');
    }

    public static string Hex(byte[] b, long o, int count)
    {
        count = (int)Math.Min(count, Math.Max(0, b.Length - o));
        if (count <= 0) return string.Empty;
        return Convert.ToHexString(b, (int)o, count);
    }

    /// <summary>Volcado hexadecimal con columna de texto, 16 bytes por línea.</summary>
    public static string HexDump(byte[] b, long start, int count)
    {
        count = (int)Math.Min(count, Math.Max(0, b.Length - start));
        var sb = new StringBuilder();
        for (int line = 0; line < count; line += 16)
        {
            long o = start + line;
            sb.Append(o.ToString("X8")).Append("  ");
            var ascii = new StringBuilder(16);
            for (int i = 0; i < 16; i++)
            {
                if (line + i < count)
                {
                    byte c = b[o + i];
                    sb.Append(c.ToString("X2")).Append(' ');
                    ascii.Append(c is >= 0x20 and < 0x7F ? (char)c : '.');
                }
                else sb.Append("   ");
                if (i == 7) sb.Append(' ');
            }
            sb.Append(' ').Append(ascii).Append('\n');
        }
        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>Entropía de Shannon en bits por byte (0 = constante, 8 = aleatorio/comprimido/cifrado).</summary>
    public static double Entropy(byte[] b, long start, long count)
    {
        count = Math.Min(count, b.Length - start);
        if (count <= 0) return 0;
        Span<long> hist = stackalloc long[256];
        for (long i = start; i < start + count; i++) hist[b[i]]++;
        double h = 0;
        foreach (var n in hist)
        {
            if (n == 0) continue;
            double p = (double)n / count;
            h -= p * Math.Log2(p);
        }
        return h;
    }

    public static string Size(long bytes) => bytes switch
    {
        >= 1024 * 1024 => $"{bytes / 1048576.0:N1} MB",
        >= 1024 => $"{bytes / 1024.0:N1} KB",
        _ => $"{bytes} bytes",
    };

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[n] = c;
        }
        return t;
    }

    /// <summary>CRC-32 (el de PNG).</summary>
    public static uint Crc32(byte[] b, long start, long count)
    {
        uint c = 0xFFFFFFFFu;
        for (long i = start; i < start + count; i++) c = CrcTable[(c ^ b[i]) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
}
