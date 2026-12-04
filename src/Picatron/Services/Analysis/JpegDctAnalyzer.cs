namespace Picatron.Services.Analysis;

/// <summary>Resultado del análisis de coeficientes DCT de un JPEG.</summary>
public record DctReport(bool Applicable, string Note, int Blocks, long NonZeroAc, double JstegP, IReadOnlyDictionary<int, long> Histogram);

/// <summary>
/// En JPEG la esteganografía no va en los píxeles sino en los coeficientes DCT. Este analizador decodifica
/// la entropía Huffman de un JPEG secuencial (base) para obtener los coeficientes AC y aplica la prueba
/// chi-cuadrado de JSteg (que escribe en el bit bajo de los coeficientes distintos de 0 y 1): al insertar
/// datos, las parejas de valores (2k, 2k+1) se igualan. No detecta métodos que conservan el histograma
/// (OutGuess) ni JPEG progresivos.
/// </summary>
internal static class JpegDctAnalyzer
{
    private sealed class Huffman
    {
        // Búsqueda por longitud de código (1–16 bits): códigos canónicos.
        public readonly int[] MinCode = new int[17], MaxCode = new int[18], ValPtr = new int[17];
        public byte[] Values = [];

        public Huffman(byte[] counts, byte[] values)
        {
            Values = values;
            int code = 0, k = 0;
            for (int len = 1; len <= 16; len++)
            {
                ValPtr[len] = k;
                MinCode[len] = code;
                code += counts[len - 1];
                k += counts[len - 1];
                MaxCode[len] = counts[len - 1] > 0 ? code - 1 : -1;
                code <<= 1;
            }
            MaxCode[17] = int.MaxValue;
        }
    }

    private sealed class BitReader(byte[] b, int pos, int end)
    {
        private int _bits, _count;
        public int Pos = pos;
        public bool Marker;

        public int Bit()
        {
            if (_count == 0)
            {
                if (Pos >= end) { Marker = true; return 0; }
                int c = b[Pos++];
                if (c == 0xFF)
                {
                    int n = Pos < end ? b[Pos] : 0;
                    if (n == 0x00) Pos++;           // byte de relleno
                    else { Marker = true; Pos--; return 0; } // marcador: fin de la exploración o RST
                }
                _bits = c;
                _count = 8;
            }
            _count--;
            return (_bits >> _count) & 1;
        }

        public int Bits(int n)
        {
            int v = 0;
            for (int i = 0; i < n; i++) v = v << 1 | Bit();
            return v;
        }

        public void Reset() { _count = 0; Marker = false; }
    }

    private static int Decode(BitReader r, Huffman h)
    {
        int code = 0;
        for (int len = 1; len <= 16; len++)
        {
            code = code << 1 | r.Bit();
            if (h.MaxCode[len] >= 0 && code <= h.MaxCode[len] && code >= h.MinCode[len])
                return h.Values[h.ValPtr[len] + code - h.MinCode[len]];
        }
        throw new InvalidDataException("Código Huffman no válido");
    }

    /// <summary>Extensión de signo de JPEG (F.12): los valores por debajo de la mitad del rango son negativos.</summary>
    private static int Extend(int v, int size)
    {
        if (size == 0) return 0;
        return v < 1 << (size - 1) ? v - (1 << size) + 1 : v;
    }

    public static DctReport Analyze(byte[] b)
    {
        var empty = new Dictionary<int, long>();
        var dc = new Huffman?[4];
        var ac = new Huffman?[4];
        var comps = new List<(int Id, int H, int V)>();
        int restart = 0;
        long pos = 2;
        while (pos + 4 <= b.Length && b[pos] == 0xFF)
        {
            byte m = b[pos + 1];
            int len = b[pos + 2] << 8 | b[pos + 3];
            long data = pos + 4;
            switch (m)
            {
                case 0xC2 or 0xC6 or 0xCA or 0xCE:
                    return new DctReport(false, "JPEG progresivo: el análisis de coeficientes solo admite JPEG secuencial (base).", 0, 0, 0, empty);
                case >= 0xC9 and <= 0xCF and not 0xCC:
                    return new DctReport(false, "JPEG con codificación aritmética: no admitido.", 0, 0, 0, empty);
                case 0xC0 or 0xC1:
                    int n = b[data + 5];
                    for (int i = 0; i < n; i++)
                    {
                        long c = data + 6 + i * 3;
                        comps.Add((b[c], b[c + 1] >> 4, b[c + 1] & 15));
                    }
                    break;
                case 0xC4:
                    long p = data, end = pos + 2 + len;
                    while (p < end)
                    {
                        int cls = b[p] >> 4, id = b[p] & 15;
                        var counts = b.AsSpan((int)p + 1, 16).ToArray();
                        int total = counts.Sum(x => x);
                        var values = b.AsSpan((int)p + 17, total).ToArray();
                        (cls == 0 ? dc : ac)[id & 3] = new Huffman(counts, values);
                        p += 17 + total;
                    }
                    break;
                case 0xDD:
                    restart = b[data] << 8 | b[data + 1];
                    break;
                case 0xDA:
                    return DecodeScan(b, data, len, comps, dc, ac, restart);
            }
            pos += 2 + len;
        }
        return new DctReport(false, "No se encontró el inicio de los datos de imagen.", 0, 0, 0, empty);
    }

    private static DctReport DecodeScan(byte[] b, long data, int len, List<(int Id, int H, int V)> comps,
        Huffman?[] dc, Huffman?[] ac, int restart)
    {
        var hist = new Dictionary<int, long>();
        int ns = b[data];
        var scan = new List<(int Index, Huffman Dc, Huffman Ac)>();
        for (int i = 0; i < ns; i++)
        {
            int id = b[data + 1 + i * 2], t = b[data + 2 + i * 2];
            int index = comps.FindIndex(c => c.Id == id);
            if (index < 0 || dc[t >> 4 & 3] is not { } d || ac[t & 3] is not { } a)
                return new DctReport(false, "Tablas Huffman incompletas.", 0, 0, 0, hist);
            scan.Add((index, d, a));
        }
        int hmax = comps.Max(c => c.H), vmax = comps.Max(c => c.V);
        // Dimensiones desde SOF0: se busca otra vez (está antes de SOS).
        int width = 0, height = 0;
        for (long p = 2; p + 9 < data; )
        {
            if (b[p] != 0xFF) break;
            int l = b[p + 2] << 8 | b[p + 3];
            if (b[p + 1] is 0xC0 or 0xC1) { height = b[p + 5] << 8 | b[p + 6]; width = b[p + 7] << 8 | b[p + 8]; break; }
            p += 2 + l;
        }
        if (width == 0) return new DctReport(false, "Dimensiones no encontradas.", 0, 0, 0, hist);

        int mcusX = (width + 8 * hmax - 1) / (8 * hmax), mcusY = (height + 8 * vmax - 1) / (8 * vmax);
        if (ns == 1) { var c = comps[scan[0].Index]; mcusX = (width * c.H / hmax + 7) / 8; mcusY = (height * c.V / vmax + 7) / 8; }
        var reader = new BitReader(b, (int)(data + len - 2), b.Length);
        var pred = new int[comps.Count];
        int blocks = 0, mcus = 0;
        long nonZero = 0;
        const long maxBlocks = 400_000; // límite de tiempo en imágenes muy grandes

        try
        {
            for (int my = 0; my < mcusY; my++)
            for (int mx = 0; mx < mcusX; mx++)
            {
                if (restart > 0 && mcus > 0 && mcus % restart == 0)
                {
                    // Marcador RST: se salta y se reinician los predictores DC.
                    reader.Reset();
                    while (reader.Pos + 1 < b.Length && !(b[reader.Pos] == 0xFF && b[reader.Pos + 1] is >= 0xD0 and <= 0xD7)) reader.Pos++;
                    reader.Pos += 2;
                    Array.Clear(pred);
                }
                foreach (var (index, dcTable, acTable) in scan)
                {
                    int count = ns == 1 ? 1 : comps[index].H * comps[index].V;
                    for (int k = 0; k < count; k++)
                    {
                        int s = Decode(reader, dcTable);
                        pred[index] += Extend(reader.Bits(s), s);
                        for (int z = 1; z < 64; )
                        {
                            int rs = Decode(reader, acTable);
                            int run = rs >> 4, size = rs & 15;
                            if (size == 0)
                            {
                                if (run == 15) { z += 16; continue; }
                                break; // fin de bloque
                            }
                            z += run;
                            int v = Extend(reader.Bits(size), size);
                            hist[v] = hist.GetValueOrDefault(v) + 1;
                            nonZero++;
                            z++;
                        }
                        blocks++;
                    }
                }
                mcus++;
                if (blocks > maxBlocks || reader.Marker && reader.Pos >= b.Length) goto done;
            }
        }
        catch (InvalidDataException)
        {
            if (blocks < 100) return new DctReport(false, "No se pudieron decodificar los coeficientes (datos dañados o formato no estándar).", blocks, nonZero, 0, hist);
        }
        catch (IndexOutOfRangeException)
        {
            if (blocks < 100) return new DctReport(false, "Datos comprimidos truncados.", blocks, nonZero, 0, hist);
        }
        done:
        return new DctReport(true, blocks > maxBlocks ? "Analizados los primeros 400 000 bloques." : $"{blocks:N0} bloques de 8×8 analizados.",
            blocks, nonZero, JstegChiSquare(hist), hist);
    }

    /// <summary>
    /// Chi-cuadrado sobre parejas de valores de coeficientes que solo difieren en el bit bajo, sin 0 ni 1
    /// (JSteg no los usa). p cercano a 1 = parejas igualadas, como tras una inserción JSteg.
    /// </summary>
    private static double JstegChiSquare(Dictionary<int, long> hist)
    {
        double chi = 0;
        int df = -1;
        for (int k = -64; k < 64; k++)
        {
            int a = 2 * k, b = 2 * k + 1;
            if (a is 0 or 1 || b is 0 or 1) continue;
            double expected = (hist.GetValueOrDefault(a) + hist.GetValueOrDefault(b)) / 2.0;
            if (expected < 5) continue;
            double d = hist.GetValueOrDefault(a) - expected;
            chi += d * d / expected;
            df++;
        }
        return df < 1 ? 0 : 1 - LsbAnalyzer.RegularizedGammaP(df / 2.0, chi / 2.0);
    }
}
