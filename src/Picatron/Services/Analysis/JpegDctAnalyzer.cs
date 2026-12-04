namespace Picatron.Services.Analysis;

/// <summary>Result of the DCT coefficient analysis of a JPEG.</summary>
public record DctReport(bool Applicable, string Note, int Blocks, long NonZeroAc, double JstegP, IReadOnlyDictionary<int, long> Histogram);

/// <summary>
/// In JPEG, steganography doesn't go in the pixels but in the DCT coefficients. This analyzer decodes
/// the Huffman entropy coding of a sequential (baseline) JPEG to get the AC coefficients and applies JSteg's
/// chi-square test (JSteg writes to the low bit of coefficients other than 0 and 1): when embedding
/// data, value pairs (2k, 2k+1) even out. It doesn't detect histogram-preserving methods
/// (OutGuess) or progressive JPEGs.
/// </summary>
internal static class JpegDctAnalyzer
{
    private sealed class Huffman
    {
        // Lookup by code length (1–16 bits): canonical codes.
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
                    if (n == 0x00) Pos++;           // stuffing byte
                    else { Marker = true; Pos--; return 0; } // marker: end of scan or RST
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
        throw new InvalidDataException(L.T("Invalid Huffman code"));
    }

    /// <summary>JPEG sign extension (F.12): values below half the range are negative.</summary>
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
                    return new DctReport(false, L.T("Progressive JPEG: the coefficient analysis only supports sequential (baseline) JPEG."), 0, 0, 0, empty);
                case >= 0xC9 and <= 0xCF and not 0xCC:
                    return new DctReport(false, L.T("JPEG with arithmetic coding: not supported."), 0, 0, 0, empty);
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
        return new DctReport(false, L.T("The start of the image data wasn't found."), 0, 0, 0, empty);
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
                return new DctReport(false, L.T("Incomplete Huffman tables."), 0, 0, 0, hist);
            scan.Add((index, d, a));
        }
        int hmax = comps.Max(c => c.H), vmax = comps.Max(c => c.V);
        // Dimensions from SOF0: searched again (it's before SOS).
        int width = 0, height = 0;
        for (long p = 2; p + 9 < data; )
        {
            if (b[p] != 0xFF) break;
            int l = b[p + 2] << 8 | b[p + 3];
            if (b[p + 1] is 0xC0 or 0xC1) { height = b[p + 5] << 8 | b[p + 6]; width = b[p + 7] << 8 | b[p + 8]; break; }
            p += 2 + l;
        }
        if (width == 0) return new DctReport(false, L.T("Dimensions not found."), 0, 0, 0, hist);

        int mcusX = (width + 8 * hmax - 1) / (8 * hmax), mcusY = (height + 8 * vmax - 1) / (8 * vmax);
        if (ns == 1) { var c = comps[scan[0].Index]; mcusX = (width * c.H / hmax + 7) / 8; mcusY = (height * c.V / vmax + 7) / 8; }
        var reader = new BitReader(b, (int)(data + len - 2), b.Length);
        var pred = new int[comps.Count];
        int blocks = 0, mcus = 0;
        long nonZero = 0;
        const long maxBlocks = 400_000; // time limit on very large images

        try
        {
            for (int my = 0; my < mcusY; my++)
            for (int mx = 0; mx < mcusX; mx++)
            {
                if (restart > 0 && mcus > 0 && mcus % restart == 0)
                {
                    // RST marker: skipped and the DC predictors are reset.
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
                                break; // end of block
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
            if (blocks < 100) return new DctReport(false, L.T("The coefficients couldn't be decoded (damaged data or non-standard format)."), blocks, nonZero, 0, hist);
        }
        catch (IndexOutOfRangeException)
        {
            if (blocks < 100) return new DctReport(false, L.T("Truncated compressed data."), blocks, nonZero, 0, hist);
        }
        done:
        return new DctReport(true, blocks > maxBlocks ? L.T("Analyzed the first 400,000 blocks.") : L.F($"{blocks:N0} 8×8 blocks analyzed."),
            blocks, nonZero, JstegChiSquare(hist), hist);
    }

    /// <summary>
    /// Chi-square over pairs of coefficient values that differ only in the low bit, excluding 0 and 1
    /// (JSteg doesn't use them). p close to 1 = evened-out pairs, as after a JSteg embedding.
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
