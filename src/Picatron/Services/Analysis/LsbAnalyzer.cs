using SkiaSharp;

namespace Picatron.Services.Analysis;

/// <summary>
/// Busca mensajes ocultos en el bit menos significativo (LSB) de los píxeles.
/// 1) Extrae los LSB con varias combinaciones de canales y busca texto legible o firmas de archivo.
/// 2) Prueba chi-cuadrado (ataque de Westfeld y Pfitzmann): al escribir datos en los LSB, las parejas de
///    valores (2k, 2k+1) tienden a igualarse; una probabilidad cercana a 1 es un indicio de inserción.
/// Solo tiene sentido en formatos sin pérdida (PNG, BMP, GIF, WebP sin pérdida).
/// </summary>
internal static class LsbAnalyzer
{
    private const long MaxPixels = 60_000_000;
    private const int ExtractBytes = 64 * 1024;
    private const int MinStringLength = 8;

    public static LsbReport Analyze(string path, InspectionResult r, CancellationToken ct)
    {
        var empty = Array.Empty<(string, double, double)>();
        if (r.IsLossy)
            return new LsbReport(false,
                "No aplica a los píxeles: es un formato con pérdida. La compresión altera los bits bajos, así que la " +
                "esteganografía en JPEG se hace en los coeficientes DCT; ese análisis aparece más abajo.",
                0, 0, empty, Array.Empty<LsbVariant>());

        using var codec = SKCodec.Create(path);
        if (codec is null)
            return new LsbReport(false, "No se pudo decodificar la imagen.", 0, 0, empty, Array.Empty<LsbVariant>());

        int w = codec.Info.Width, h = codec.Info.Height;
        if ((long)w * h > MaxPixels)
            return new LsbReport(false, $"Imagen demasiado grande para el análisis ({w}×{h}).", w, h, empty, Array.Empty<LsbVariant>());

        // Sin premultiplicar: el alfa premultiplicado cambiaría los valores RGB de los píxeles semitransparentes.
        var info = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        var result = codec.GetPixels(info, bitmap.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            return new LsbReport(false, $"No se pudo decodificar la imagen ({result}).", w, h, empty, Array.Empty<LsbVariant>());

        var px = bitmap.GetPixelSpan(); // sin copiar: puede ocupar cientos de MB
        ct.ThrowIfCancellationRequested();

        bool hasAlpha = false;
        for (int i = 3; i < px.Length; i += 4)
            if (px[i] != 255) { hasAlpha = true; break; }

        var variants = new List<LsbVariant>
        {
            Extract("RGB", px, [0, 1, 2], msbFirst: true),
            Extract("RGB (bit bajo primero)", px, [0, 1, 2], msbFirst: false),
            Extract("Solo R", px, [0], msbFirst: true),
            Extract("Solo G", px, [1], msbFirst: true),
            Extract("Solo B", px, [2], msbFirst: true),
            Extract("BGR", px, [2, 1, 0], msbFirst: true),
        };
        if (hasAlpha) variants.Add(Extract("RGBA", px, [0, 1, 2, 3], msbFirst: true));
        ct.ThrowIfCancellationRequested();

        int pixels = px.Length / 4;
        int startPixels = Math.Max(1, pixels / 10);
        var chi = new List<(string, double, double)>();
        foreach (var (name, c) in new[] { ("R", 0), ("G", 1), ("B", 2) })
            chi.Add((name, ChiSquareP(px, c, startPixels), ChiSquareP(px, c, pixels)));

        AddFindings(r, variants, chi);
        var note = r.Format == "GIF"
            ? "GIF usa paleta: los mensajes suelen ir en los índices de color o en la paleta, no solo en los píxeles RGB."
            : "Se analizan los primeros 64 KB que se pueden extraer de los bits bajos, recorriendo los píxeles por filas.";
        return new LsbReport(true, note, w, h, chi, variants);
    }

    private static LsbVariant Extract(string name, ReadOnlySpan<byte> px, int[] channels, bool msbFirst)
    {
        var bytes = new byte[ExtractBytes];
        int count = 0, bit = 0, acc = 0;
        for (int p = 0; p + 3 < px.Length && count < ExtractBytes; p += 4)
        {
            foreach (var c in channels)
            {
                int v = px[p + c] & 1;
                acc = msbFirst ? acc << 1 | v : acc | v << bit;
                if (++bit == 8)
                {
                    bytes[count++] = (byte)acc;
                    acc = bit = 0;
                    if (count == ExtractBytes) break;
                }
            }
        }
        var data = bytes.AsSpan(0, count);
        var head = data[..Math.Min(1024, count)];
        double ratio = Bytes.PrintableRatio(head);
        // Mucho imprimible pero sin variedad (zonas planas) no cuenta como texto.
        if (head.Length > 0 && (DistinctBytes(head) < 24 || MostCommonShare(head) > 0.2)) ratio = Math.Min(ratio, 0.5);
        string? signature = SignatureAt(data);

        // Mensaje con longitud delante (formato habitual de muchas herramientas): 4 bytes big-endian + texto.
        string? prefixed = null;
        if (count > 8)
        {
            uint len = (uint)(data[0] << 24 | data[1] << 16 | data[2] << 8 | data[3]);
            if (len is >= 4 and < 100_000 && len + 4 <= count)
            {
                var body = data.Slice(4, (int)Math.Min(len, 512));
                if (Bytes.PrintableRatio(body) > 0.95 && LooksLikeText(body))
                    prefixed = System.Text.Encoding.UTF8.GetString(body);
            }
        }

        return new LsbVariant(name, ratio, signature, prefixed, FindStrings(data));
    }

    private static int DistinctBytes(ReadOnlySpan<byte> d)
    {
        Span<bool> seen = stackalloc bool[256];
        int n = 0;
        foreach (var c in d) if (!seen[c]) { seen[c] = true; n++; }
        return n;
    }

    private static double MostCommonShare(ReadOnlySpan<byte> d)
    {
        Span<int> hist = stackalloc int[256];
        int max = 0;
        foreach (var c in d) max = Math.Max(max, ++hist[c]);
        return (double)max / d.Length;
    }

    private static string? SignatureAt(ReadOnlySpan<byte> d)
    {
        if (d.Length < 8) return null;
        if (d.StartsWith("PK\u0003\u0004"u8)) return "ZIP";
        if (d.StartsWith("MZ"u8)) return "Ejecutable de Windows (MZ)";
        if (d.StartsWith("%PDF"u8)) return "PDF";
        if (d.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47 })) return "PNG";
        if (d.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF })) return "JPEG";
        if (d.StartsWith("GIF8"u8)) return "GIF";
        if (d.StartsWith("Rar!"u8)) return "RAR";
        if (d.StartsWith(new byte[] { 0x37, 0x7A, 0xBC, 0xAF })) return "7-Zip";
        if (d.StartsWith(new byte[] { 0x7F, 0x45, 0x4C, 0x46 })) return "ELF";
        if (d.StartsWith(new byte[] { 0x1F, 0x8B, 0x08 })) return "GZIP";
        return null;
    }

    /// <summary>
    /// Fragmentos de texto legibles. Descarta repeticiones (zonas de color plano producen cosas como
    /// «UUUUUUUU») exigiendo variedad de caracteres.
    /// </summary>
    private static List<string> FindStrings(ReadOnlySpan<byte> d)
    {
        var found = new List<string>();
        int start = -1;
        for (int i = 0; i <= d.Length; i++)
        {
            bool printable = i < d.Length && d[i] is >= 0x20 and < 0x7F;
            if (printable)
            {
                if (start < 0) start = i;
                continue;
            }
            if (start >= 0 && i - start >= MinStringLength)
            {
                var run = d[start..i];
                if (LooksLikeText(run)) found.Add(System.Text.Encoding.ASCII.GetString(run[..Math.Min(run.Length, 160)]));
            }
            start = -1;
        }
        return found.OrderByDescending(s => s.Length).Take(6).ToList();
    }

    /// <summary>
    /// ¿Parece texto escrito? Las zonas de color plano o transparentes generan patrones repetitivos que son
    /// imprimibles («DDDDDDDD», «fffhwwww»), así que se exige variedad y ninguna letra repetida más de 3 veces seguidas.
    /// </summary>
    private static bool LooksLikeText(ReadOnlySpan<byte> run)
    {
        Span<int> seen = stackalloc int[128];
        int distinct = 0, letters = 0, max = 0, repeat = 1;
        for (int i = 0; i < run.Length; i++)
        {
            byte c = run[i];
            if (c >= 128) return false;
            if (seen[c]++ == 0) distinct++;
            max = Math.Max(max, seen[c]);
            if (c is >= (byte)'a' and <= (byte)'z' or >= (byte)'A' and <= (byte)'Z' or (byte)' ') letters++;
            repeat = i > 0 && run[i - 1] == c ? repeat + 1 : 1;
            if (repeat > 3) return false;
        }
        if (distinct < Math.Max(6, run.Length / 4) || max > run.Length / 4 + 2 || letters < run.Length * 0.6) return false;

        // Patrones periódicos («TEUTEUTEUT»): una misma pareja de letras se repite demasiado.
        var pairs = new Dictionary<int, int>();
        int maxPair = 0;
        for (int i = 1; i < run.Length; i++)
            maxPair = Math.Max(maxPair, pairs[run[i - 1] << 8 | run[i]] = pairs.GetValueOrDefault(run[i - 1] << 8 | run[i]) + 1);
        return maxPair <= Math.Max(2, run.Length / 8);
    }

    /// <summary>Probabilidad (0–1) de que el canal tenga datos insertados en el LSB según chi-cuadrado.</summary>
    private static double ChiSquareP(ReadOnlySpan<byte> px, int channel, int pixels)
    {
        Span<long> hist = stackalloc long[256];
        int limit = Math.Min(pixels, px.Length / 4);
        for (int p = 0; p < limit; p++) hist[px[p * 4 + channel]]++;

        double chi = 0;
        int df = -1;
        for (int k = 0; k < 128; k++)
        {
            double expected = (hist[2 * k] + hist[2 * k + 1]) / 2.0;
            if (expected < 5) continue; // categorías demasiado pequeñas distorsionan la prueba
            double d = hist[2 * k] - expected;
            chi += d * d / expected;
            df++;
        }
        if (df < 1) return 0;
        return 1 - RegularizedGammaP(df / 2.0, chi / 2.0);
    }

    private static void AddFindings(InspectionResult r, List<LsbVariant> variants, List<(string Channel, double PStart, double PFull)> chi)
    {
        foreach (var v in variants)
        {
            if (v.Signature is { } sig)
                r.Findings.Add(new Finding(Severity.Danger, "Archivo oculto en los bits bajos (LSB)",
                    $"Los LSB ({v.Name}) empiezan con la firma de un {sig}."));
            if (v.LengthPrefixedText is { } text)
                r.Findings.Add(new Finding(Severity.Danger, "Mensaje oculto en los bits bajos (LSB)",
                    $"Variante {v.Name}, con longitud al inicio: «{Shorten(text)}»"));
            else if (v.Strings.FirstOrDefault(s => s.Length >= 16) is { } s)
                r.Findings.Add(new Finding(Severity.Danger, "Texto legible en los bits bajos (LSB)",
                    $"Variante {v.Name}: «{Shorten(s)}»"));
            else if (v.PrintableRatio > 0.85)
                r.Findings.Add(new Finding(Severity.Warning, "Bits bajos con aspecto de texto",
                    $"Variante {v.Name}: el {v.PrintableRatio:P0} de los primeros bytes extraídos son caracteres imprimibles."));
        }

        int suspicious = chi.Count(c => c.PStart > 0.95);
        if (suspicious >= 2)
            r.Findings.Add(new Finding(Severity.Warning, "Indicio estadístico de LSB (chi-cuadrado)",
                $"En {suspicious} canales, el inicio de la imagen tiene parejas de valores casi igualadas (p > 0,95). " +
                "Es lo que ocurre al insertar datos en los LSB. Es un indicio, no una prueba: algunas imágenes lo dan sin tener nada."));
    }

    private static string Shorten(string s) => s.Length <= 100 ? s : s[..100] + "…";

    // ── Función gamma incompleta regularizada P(a, x) (Numerical Recipes) ──

    internal static double RegularizedGammaP(double a, double x)
    {
        if (x <= 0) return 0;
        if (x < a + 1)
        {
            double sum = 1 / a, term = sum, ap = a;
            for (int n = 0; n < 1000; n++)
            {
                ap++;
                term *= x / ap;
                sum += term;
                if (Math.Abs(term) < Math.Abs(sum) * 1e-14) break;
            }
            return Math.Clamp(sum * Math.Exp(-x + a * Math.Log(x) - LogGamma(a)), 0, 1);
        }

        // Fracción continua para Q(a, x) = 1 − P(a, x)
        double b = x + 1 - a, c = 1 / 1e-300, d = 1 / b, h = d;
        for (int i = 1; i < 1000; i++)
        {
            double an = -i * (i - a);
            b += 2;
            d = an * d + b;
            if (Math.Abs(d) < 1e-300) d = 1e-300;
            c = b + an / c;
            if (Math.Abs(c) < 1e-300) c = 1e-300;
            d = 1 / d;
            double delta = d * c;
            h *= delta;
            if (Math.Abs(delta - 1) < 1e-14) break;
        }
        double q = Math.Exp(-x + a * Math.Log(x) - LogGamma(a)) * h;
        return Math.Clamp(1 - q, 0, 1);
    }

    private static double LogGamma(double x)
    {
        double[] g = [76.18009172947146, -86.50532032941677, 24.01409824083091, -1.231739572450155, 0.1208650973866179e-2, -0.5395239384953e-5];
        double y = x, tmp = x + 5.5;
        tmp -= (x + 0.5) * Math.Log(tmp);
        double ser = 1.000000000190015;
        foreach (var c in g) ser += c / ++y;
        return -tmp + Math.Log(2.5066282746310005 * ser / x);
    }
}
