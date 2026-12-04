using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Picatron.Services.Analysis;

/// <summary>
/// Analiza un archivo de imagen byte a byte: detecta el formato real por su firma, lee la cabecera y la
/// estructura (chunks/segmentos/bloques), extrae metadatos y, en modo desarrollador, busca datos ocultos.
/// No ejecuta ni abre nada de lo que encuentra: solo lee bytes.
/// </summary>
public static partial class ImageInspector
{
    private const long MaxFileBytes = 256L * 1024 * 1024;

    public static InspectionResult Inspect(string path, bool devMode, CancellationToken ct = default)
    {
        var r = new InspectionResult { Path = path };
        byte[] b;
        try
        {
            var info = new FileInfo(path);
            r.FileSize = info.Length;
            r.ExtensionFormat = info.Extension.TrimStart('.').ToUpperInvariant();
            if (info.Length > MaxFileBytes)
            {
                r.Error = $"El archivo ocupa {Bytes.Size(info.Length)}; el análisis se limita a {Bytes.Size(MaxFileBytes)}.";
                return r;
            }
            b = File.ReadAllBytes(path); // nosemgrep: unbounded-file-read (tamaño comprobado arriba (MaxFileBytes))
        }
        catch (Exception ex)
        {
            r.Error = $"No se pudo leer el archivo: {ex.Message}";
            return r;
        }

        try
        {
            r.Format = Detect(b);
            r.Header.Add(new HeaderField("Formato real (firma)", r.Format));
            r.Header.Add(new HeaderField("Extensión", r.ExtensionFormat.Length > 0 ? "." + r.ExtensionFormat.ToLowerInvariant() : "(ninguna)"));
            r.Header.Add(new HeaderField("Tamaño del archivo", $"{Bytes.Size(b.Length)} ({b.Length:N0} bytes)"));
            r.Header.Add(new HeaderField("Primeros bytes", Bytes.Hex(b, 0, 16)));
            if (!ExtensionMatches(r.Format, r.ExtensionFormat))
                r.Findings.Add(new Finding(Severity.Warning, "La extensión no coincide con el contenido",
                    $"El archivo se llama .{r.ExtensionFormat.ToLowerInvariant()} pero sus bytes son de un {r.Format}."));

            switch (r.Format)
            {
                case "PNG": ParsePng(b, r); break;
                case "JPEG": ParseJpeg(b, r); break;
                case "GIF": ParseGif(b, r); break;
                case "BMP": ParseBmp(b, r); break;
                case "WebP": ParseWebp(b, r); break;
                case "ICO": case "CUR": ParseIco(b, r); break;
                case "TIFF" or "HEIF" or "AVIF" or "CR3" or "RAF" or "Vídeo MP4" or "Vídeo QuickTime" or "Vídeo AVI" or "Vídeo Matroska/WebM" or "Vídeo WMV":
                    r.IsLossy = r.Format.StartsWith("Vídeo") || r.Format is "HEIF" or "AVIF";
                    r.Header.Add(new HeaderField("Estructura", "Formato reconocido por su firma; Picatron no analiza su estructura interna."));
                    if (r.Format == "TIFF") ExifReader.Read(b, 0, b.Length, r); // TIFF y RAW basados en TIFF: mismo formato que EXIF
                    break;
                default:
                    r.Findings.Add(new Finding(Severity.Warning, "Formato no reconocido",
                        "La firma del archivo no corresponde a ningún formato de imagen soportado."));
                    break;
            }
            if (r.StructureOverflow > 0)
                r.Structure.Add(new StructureEntry(-1, 0, "…", $"{r.StructureOverflow:N0} bloques más no mostrados"));

            AnalyzeTrailing(b, r);
            CheckMetadata(b, r);
            EmbeddedScanner.Scan(b, r);
            r.Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b)).ToLowerInvariant();
            if (devMode)
            {
                ct.ThrowIfCancellationRequested();
                r.Lsb = LsbAnalyzer.Analyze(path, r, ct);
                if (r.Format == "JPEG")
                {
                    r.Dct = JpegDctAnalyzer.Analyze(b);
                    if (r.Dct is { Applicable: true, JstegP: > 0.95 })
                        r.Findings.Add(new Finding(Severity.Warning, "Indicio de esteganografía en los coeficientes DCT (JSteg)",
                            $"Las parejas de coeficientes están casi igualadas (p = {r.Dct.JstegP:F3}). Es lo que deja JSteg al insertar datos. " +
                            "Es un indicio, no una prueba."));
                }
                ExtractStrings(b, r);
                r.EntropyMap = EntropyMap(b, 160);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            r.Error = $"Error al analizar: {ex.Message}";
        }
        return r;
    }

    // ── Detección ────────────────────────────────────────────────

    private static string Detect(byte[] b)
    {
        if (Bytes.Matches(b, 0, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return "PNG";
        if (Bytes.Matches(b, 0, [0xFF, 0xD8, 0xFF])) return "JPEG";
        if (Bytes.Matches(b, 0, "GIF87a"u8) || Bytes.Matches(b, 0, "GIF89a"u8)) return "GIF";
        if (Bytes.Matches(b, 0, "BM"u8) && b.Length >= 26) return "BMP";
        if (Bytes.Matches(b, 0, "RIFF"u8) && Bytes.Matches(b, 8, "WEBP"u8)) return "WebP";
        if (Bytes.Matches(b, 0, [0, 0, 1, 0])) return "ICO";
        if (Bytes.Matches(b, 0, [0, 0, 2, 0])) return "CUR";
        if (Bytes.Matches(b, 0, "II*\0"u8) || Bytes.Matches(b, 0, "MM\0*"u8)) return "TIFF";
        if (Bytes.Matches(b, 4, "ftyp"u8))
        {
            var brand = Bytes.Ascii(b, 8, 4);
            return brand switch
            {
                "heic" or "heix" or "hevc" or "heim" or "heis" or "mif1" or "msf1" => "HEIF",
                "avif" or "avis" => "AVIF",
                "crx " => "CR3",
                "qt  " => "Vídeo QuickTime",
                _ => "Vídeo MP4",
            };
        }
        if (Bytes.Matches(b, 0, "RIFF"u8) && Bytes.Matches(b, 8, "AVI "u8)) return "Vídeo AVI";
        if (Bytes.Matches(b, 0, [0x1A, 0x45, 0xDF, 0xA3])) return "Vídeo Matroska/WebM";
        if (Bytes.Matches(b, 0, [0x30, 0x26, 0xB2, 0x75])) return "Vídeo WMV";
        if (Bytes.Matches(b, 0, "FUJIFILMCCD-RAW"u8)) return "RAF";
        if (Bytes.Matches(b, 0, "MZ"u8)) return "Ejecutable de Windows (MZ)";
        if (Bytes.Matches(b, 0, "PK\u0003\u0004"u8)) return "ZIP";
        if (Bytes.Matches(b, 0, "%PDF"u8)) return "PDF";
        return "Desconocido";
    }

    private static bool ExtensionMatches(string format, string ext) => (format, ext) switch
    {
        ("PNG", "PNG") or ("GIF", "GIF") or ("BMP", "BMP") or ("WebP", "WEBP") or ("ICO", "ICO") or ("CUR", "CUR") => true,
        ("JPEG", "JPG" or "JPEG" or "JPE" or "JFIF") => true,
        ("ICO", "CUR") or ("BMP", "WBMP") => true,
        // Muchos RAW de cámara son TIFF por dentro.
        ("TIFF", "TIF" or "TIFF" or "DNG" or "CR2" or "NEF" or "ARW" or "ORF" or "RW2" or "SRW" or "PEF") => true,
        ("HEIF", "HEIC" or "HEIF") or ("AVIF", "AVIF") or ("CR3", "CR3") or ("RAF", "RAF") => true,
        ("Vídeo MP4", "MP4" or "M4V" or "3GP" or "MOV") or ("Vídeo QuickTime", "MOV" or "MP4") => true,
        ("Vídeo AVI", "AVI") or ("Vídeo Matroska/WebM", "MKV" or "WEBM") or ("Vídeo WMV", "WMV") => true,
        _ => false,
    };

    // ── PNG ───────────────────────────────────────────────────────

    private static readonly HashSet<string> StandardPngChunks = new()
    {
        "IHDR", "PLTE", "IDAT", "IEND", "tRNS", "cHRM", "gAMA", "iCCP", "sBIT", "sRGB", "cICP", "mDCv", "cLLi",
        "tEXt", "zTXt", "iTXt", "bKGD", "hIST", "pHYs", "sPLT", "eXIf", "tIME", "acTL", "fcTL", "fdAT",
        "oFFs", "pCAL", "sCAL", "sTER", "gIFg", "gIFx", "gIFt", "dSIG", "vpAg", "caNv", "orNT", "iDOT",
    };

    private static void ParsePng(byte[] b, InspectionResult r)
    {
        r.AddStructure(0, 8, "Firma PNG");
        long pos = 8;
        int idat = 0, frames = 0;
        long idatBytes = 0;
        bool iend = false;

        while (pos + 12 <= b.Length)
        {
            long len = Bytes.BE32(b, pos);
            string type = Bytes.Ascii(b, pos + 4, 4);
            long data = pos + 8;
            if (len > b.Length - pos - 12)
            {
                r.Findings.Add(new Finding(Severity.Warning, "Chunk PNG truncado",
                    $"El chunk «{type}» en 0x{pos:X} declara {len:N0} bytes, más de lo que queda en el archivo."));
                r.AddStructure(pos, b.Length - pos, type, "truncado");
                pos = b.Length;
                break;
            }
            uint crc = Bytes.BE32(b, data + len);
            bool crcOk = crc == Bytes.Crc32(b, pos + 4, len + 4);
            string note = crcOk ? "" : "CRC incorrecto";

            switch (type)
            {
                case "IHDR":
                    r.Header.Add(new HeaderField("Dimensiones", $"{Bytes.BE32(b, data)} × {Bytes.BE32(b, data + 4)} px"));
                    r.Header.Add(new HeaderField("Profundidad de bits", b[data + 8].ToString()));
                    r.Header.Add(new HeaderField("Tipo de color", b[data + 9] switch
                    {
                        0 => "Escala de grises", 2 => "RGB", 3 => "Indexado (paleta)", 4 => "Gris + alfa", 6 => "RGBA",
                        _ => $"Desconocido ({b[data + 9]})",
                    }));
                    r.Header.Add(new HeaderField("Entrelazado", b[data + 12] == 1 ? "Adam7" : "No"));
                    break;
                case "PLTE":
                    note = $"{len / 3} colores";
                    break;
                case "IDAT":
                    idat++;
                    idatBytes += len;
                    break;
                case "tEXt":
                case "zTXt":
                case "iTXt":
                    ReadPngText(b, data, len, type, r);
                    break;
                case "eXIf":
                    ExifReader.Read(b, data, len, r);
                    break;
                case "tIME":
                    r.Metadata.Add(new MetadataEntry("PNG", "Última modificación (tIME)",
                        $"{Bytes.BE16(b, data):0000}-{b[data + 2]:00}-{b[data + 3]:00} {b[data + 4]:00}:{b[data + 5]:00}:{b[data + 6]:00} UTC"));
                    break;
                case "pHYs":
                    var unit = b[data + 8] == 1 ? "px/m" : "(sin unidad)";
                    r.Header.Add(new HeaderField("Densidad", $"{Bytes.BE32(b, data)} × {Bytes.BE32(b, data + 4)} {unit}"));
                    break;
                case "gAMA":
                    r.Header.Add(new HeaderField("Gamma", (Bytes.BE32(b, data) / 100000.0).ToString("0.#####")));
                    break;
                case "sRGB":
                    r.Header.Add(new HeaderField("Espacio de color", "sRGB"));
                    break;
                case "iCCP":
                    r.Header.Add(new HeaderField("Perfil ICC", NullTerminated(b, data, len)));
                    break;
                case "acTL":
                    r.Header.Add(new HeaderField("Animación (APNG)", $"{Bytes.BE32(b, data)} fotogramas"));
                    break;
                case "fcTL":
                    frames++;
                    break;
            }
            if (!crcOk)
                r.Findings.Add(new Finding(Severity.Warning, "CRC incorrecto en un chunk",
                    $"El chunk «{type}» en 0x{pos:X} no supera su comprobación CRC: el archivo está dañado o fue modificado a mano."));
            if (!StandardPngChunks.Contains(type))
                r.Findings.Add(new Finding(Severity.Warning, $"Chunk no estándar «{type}»",
                    $"{Bytes.Size(len)} en 0x{pos:X}. Los chunks desconocidos se ignoran al mostrar la imagen y pueden transportar datos."));

            if (type != "IDAT" || idat <= 3) r.AddStructure(pos, len + 12, type, note);
            pos = data + len + 4;
            if (type == "IEND")
            {
                iend = true;
                break;
            }
        }

        r.Header.Add(new HeaderField("Datos de imagen (IDAT)", $"{idat} chunks, {Bytes.Size(idatBytes)}"));
        if (idat > 3) r.AddStructure(-1, 0, "IDAT", $"… {idat - 3} chunks IDAT más");
        if (iend) r.EndOfImage = pos;
        else r.Findings.Add(new Finding(Severity.Warning, "Falta el final de la imagen (IEND)", "El PNG está truncado o mal formado."));
    }

    private static void ReadPngText(byte[] b, long data, long len, string type, InspectionResult r)
    {
        int keyEnd = IndexOfZero(b, data, len);
        if (keyEnd < 0) return;
        string keyword = Encoding.Latin1.GetString(b, (int)data, keyEnd - (int)data);
        long p = keyEnd + 1;
        long end = data + len;
        string text;
        if (type == "tEXt")
        {
            text = Bytes.Text(b, p, end - p, latin1: true);
        }
        else if (type == "zTXt")
        {
            text = Inflate(b, p + 1, end - p - 1, latin1: true);
        }
        else // iTXt
        {
            bool compressed = b[p] == 1;
            p += 2;
            int langEnd = IndexOfZero(b, p, end - p);
            if (langEnd < 0) return;
            int transEnd = IndexOfZero(b, langEnd + 1, end - langEnd - 1);
            if (transEnd < 0) return;
            p = transEnd + 1;
            text = compressed ? Inflate(b, p, end - p, latin1: false) : Bytes.Text(b, p, end - p);
        }
        var group = keyword == "XML:com.adobe.xmp" ? "XMP" : $"PNG · texto ({type})";
        r.Metadata.Add(new MetadataEntry(group, keyword, text));
    }

    private static string Inflate(byte[] b, long start, long count, bool latin1)
    {
        try
        {
            using var input = new MemoryStream(b, (int)start, (int)count);
            using var z = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            int n;
            // Límite de 2 MB: protege contra "bombas" de descompresión.
            while ((n = z.Read(buffer)) > 0 && output.Length < 2 * 1024 * 1024) output.Write(buffer, 0, n);
            var bytes = output.ToArray();
            return latin1 ? Encoding.Latin1.GetString(bytes) : Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            return "(texto comprimido ilegible)";
        }
    }

    private static int IndexOfZero(byte[] b, long start, long count)
    {
        if (!Bytes.Has(b, start, Math.Max(0, count))) count = Math.Max(0, b.Length - start);
        int i = Array.IndexOf(b, (byte)0, (int)start, (int)count);
        return i;
    }

    private static string NullTerminated(byte[] b, long start, long max)
    {
        int z = IndexOfZero(b, start, max);
        return z < 0 ? Bytes.Text(b, start, max, latin1: true) : Encoding.Latin1.GetString(b, (int)start, z - (int)start);
    }

    // ── JPEG ──────────────────────────────────────────────────────

    private static void ParseJpeg(byte[] b, InspectionResult r)
    {
        r.IsLossy = true;
        r.AddStructure(0, 2, "SOI", "inicio de imagen");
        long pos = 2;
        bool eoi = false;
        int scans = 0;

        while (pos + 2 <= b.Length)
        {
            if (b[pos] != 0xFF)
            {
                r.Findings.Add(new Finding(Severity.Warning, "Estructura JPEG inesperada",
                    $"Se esperaba un marcador en 0x{pos:X} y hay 0x{b[pos]:X2}."));
                break;
            }
            while (pos < b.Length && b[pos] == 0xFF) pos++;
            if (pos >= b.Length) break;
            byte marker = b[pos];
            long markerStart = pos - 1;
            pos++;

            if (marker == 0xD9)
            {
                r.AddStructure(markerStart, 2, "EOI", "fin de imagen");
                eoi = true;
                break;
            }
            if (marker is >= 0xD0 and <= 0xD7 or 0x01) continue;

            int segLen = Bytes.BE16(b, pos);
            if (segLen < 2 || pos + segLen > b.Length)
            {
                r.Findings.Add(new Finding(Severity.Warning, "Segmento JPEG truncado",
                    $"El marcador 0x{marker:X2} en 0x{markerStart:X} declara una longitud imposible."));
                break;
            }
            long data = pos + 2;
            long dataLen = segLen - 2;
            string name = JpegMarkerName(marker);
            string note = "";

            switch (marker)
            {
                case 0xE0 when Bytes.Matches(b, data, "JFIF\0"u8):
                    note = $"JFIF {b[data + 5]}.{b[data + 6]:00}";
                    r.Header.Add(new HeaderField("JFIF", $"versión {b[data + 5]}.{b[data + 6]:00}, densidad {Bytes.BE16(b, data + 8)}×{Bytes.BE16(b, data + 10)}"));
                    break;
                case 0xE1 when Bytes.Matches(b, data, "Exif\0\0"u8):
                    note = "EXIF";
                    ExifReader.Read(b, data + 6, dataLen - 6, r);
                    break;
                case 0xE1 when Bytes.Matches(b, data, "http://ns.adobe.com/xap/1.0/\0"u8):
                    note = "XMP";
                    r.Metadata.Add(new MetadataEntry("XMP", "Paquete XMP", Bytes.Text(b, data + 29, dataLen - 29)));
                    break;
                case 0xE2 when Bytes.Matches(b, data, "ICC_PROFILE\0"u8):
                    note = "perfil ICC";
                    break;
                case 0xED:
                    note = Bytes.Matches(b, data, "Photoshop 3.0\0"u8) ? "Photoshop (IPTC)" : "";
                    break;
                case 0xEE when Bytes.Matches(b, data, "Adobe"u8):
                    note = "Adobe";
                    break;
                case 0xFE:
                    note = "comentario";
                    r.Metadata.Add(new MetadataEntry("JPEG", "Comentario (COM)", ExifReader.Readable(b, data, dataLen)));
                    break;
                case >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC:
                    r.Header.Add(new HeaderField("Dimensiones", $"{Bytes.BE16(b, data + 3)} × {Bytes.BE16(b, data + 1)} px"));
                    r.Header.Add(new HeaderField("Codificación", name));
                    r.Header.Add(new HeaderField("Componentes de color", b[data + 5] switch
                    {
                        1 => "1 (escala de grises)", 3 => "3 (YCbCr)", 4 => "4 (CMYK)", _ => b[data + 5].ToString(),
                    }));
                    r.Header.Add(new HeaderField("Precisión", $"{b[data]} bits"));
                    break;
                case >= 0xE0 and <= 0xEF:
                    var id = NullTerminated(b, data, Math.Min(dataLen, 32));
                    note = id.Length > 0 && id.All(ch => ch is >= ' ' and < '\x7f') ? id : "";
                    break;
            }

            r.AddStructure(markerStart, segLen + 2, name, note);

            if (marker == 0xDA)
            {
                // Datos comprimidos de la exploración: hasta el siguiente marcador real.
                scans++;
                long p = data + dataLen;
                while (p + 1 < b.Length)
                {
                    if (b[p] == 0xFF)
                    {
                        byte n = b[p + 1];
                        if (n == 0x00 || n is >= 0xD0 and <= 0xD7 || n == 0xFF) { p += n == 0xFF ? 1 : 2; continue; }
                        break;
                    }
                    p++;
                }
                r.AddStructure(data + dataLen, p - (data + dataLen), "Datos comprimidos", $"exploración {scans}");
                pos = p;
                continue;
            }
            pos = data + dataLen;
        }

        if (scans > 1) r.Header.Add(new HeaderField("Exploraciones", $"{scans} (JPEG progresivo)"));
        if (eoi) r.EndOfImage = pos; // pos ya apunta justo después del marcador EOI
        else r.Findings.Add(new Finding(Severity.Warning, "Falta el final de la imagen (EOI)", "El JPEG está truncado o mal formado."));
    }

    private static string JpegMarkerName(byte m) => m switch
    {
        0xC0 => "SOF0 (base)", 0xC1 => "SOF1 (extendido)", 0xC2 => "SOF2 (progresivo)", 0xC3 => "SOF3 (sin pérdida)",
        0xC4 => "DHT (tablas Huffman)", 0xCC => "DAC", 0xDB => "DQT (tablas de cuantización)", 0xDD => "DRI",
        0xDA => "SOS (inicio de exploración)", 0xFE => "COM (comentario)",
        >= 0xC5 and <= 0xCF => $"SOF{m - 0xC0}",
        >= 0xE0 and <= 0xEF => $"APP{m - 0xE0}",
        _ => $"Marcador 0x{m:X2}",
    };

    // ── GIF ───────────────────────────────────────────────────────

    private static void ParseGif(byte[] b, InspectionResult r)
    {
        r.Header.Add(new HeaderField("Versión", Bytes.Ascii(b, 0, 6)));
        r.Header.Add(new HeaderField("Dimensiones", $"{Bytes.LE16(b, 6)} × {Bytes.LE16(b, 8)} px"));
        byte flags = b.Length > 10 ? b[10] : (byte)0;
        bool gct = (flags & 0x80) != 0;
        int gctSize = gct ? 3 * (1 << ((flags & 7) + 1)) : 0;
        r.Header.Add(new HeaderField("Paleta global", gct ? $"{gctSize / 3} colores" : "No"));
        r.AddStructure(0, 13, "Cabecera + pantalla lógica");
        if (gct) r.AddStructure(13, gctSize, "Paleta global");
        long pos = 13 + gctSize;
        int frames = 0;
        bool trailer = false;

        while (pos < b.Length)
        {
            byte t = b[pos];
            if (t == 0x3B)
            {
                r.AddStructure(pos, 1, "Fin (trailer)");
                r.EndOfImage = pos + 1;
                trailer = true;
                break;
            }
            if (t == 0x21 && pos + 1 < b.Length)
            {
                byte label = b[pos + 1];
                long start = pos;
                var payload = ReadSubBlocks(b, pos + 2, out long next);
                switch (label)
                {
                    case 0xFE:
                        r.Metadata.Add(new MetadataEntry("GIF", "Comentario", Encoding.Latin1.GetString(payload)));
                        r.AddStructure(start, next - start, "Extensión de comentario");
                        break;
                    case 0xFF:
                        var appId = payload.Length >= 11 ? Encoding.ASCII.GetString(payload, 0, 11) : "?";
                        r.AddStructure(start, next - start, "Extensión de aplicación", appId);
                        if (appId.StartsWith("NETSCAPE") && payload.Length >= 14)
                        {
                            // Segundo sub-bloque: 0x01 + número de repeticiones (little-endian).
                            int loops = payload[12] | payload[13] << 8;
                            r.Header.Add(new HeaderField("Repeticiones", loops == 0 ? "Infinitas" : loops.ToString()));
                        }
                        else if (appId.StartsWith("XMP Data"))
                            r.Metadata.Add(new MetadataEntry("XMP", "Paquete XMP", Encoding.UTF8.GetString(payload, 11, payload.Length - 11)));
                        else if (!appId.StartsWith("NETSCAPE") && !appId.StartsWith("ANIMEXTS") && !appId.StartsWith("ICCRGBG1"))
                            r.Findings.Add(new Finding(Severity.Warning, "Extensión de aplicación desconocida",
                                $"«{appId}» con {Bytes.Size(payload.Length)} de datos."));
                        break;
                    case 0xF9:
                        if (frames < 3) r.AddStructure(start, next - start, "Control de gráfico");
                        break;
                    default:
                        r.AddStructure(start, next - start, $"Extensión 0x{label:X2}");
                        break;
                }
                pos = next;
                continue;
            }
            if (t == 0x2C && pos + 10 <= b.Length)
            {
                frames++;
                byte f = b[pos + 9];
                long p = pos + 10 + ((f & 0x80) != 0 ? 3 * (1 << ((f & 7) + 1)) : 0) + 1; // + tamaño mínimo LZW
                ReadSubBlocks(b, p, out long next, collect: false);
                if (frames <= 3) r.AddStructure(pos, next - pos, "Imagen", $"fotograma {frames}");
                pos = next;
                continue;
            }
            r.Findings.Add(new Finding(Severity.Warning, "Bloque GIF desconocido", $"Byte 0x{t:X2} en 0x{pos:X}."));
            break;
        }
        r.Header.Add(new HeaderField("Fotogramas", frames.ToString()));
        if (frames > 3) r.AddStructure(-1, 0, "Imagen", $"… {frames - 3} fotogramas más");
        if (!trailer) r.Findings.Add(new Finding(Severity.Warning, "Falta el final del GIF (0x3B)", "El GIF está truncado o mal formado."));
    }

    private static byte[] ReadSubBlocks(byte[] b, long pos, out long next, bool collect = true)
    {
        using var ms = collect ? new MemoryStream() : null;
        while (pos < b.Length)
        {
            int size = b[pos];
            pos++;
            if (size == 0) break;
            if (pos + size > b.Length) { pos = b.Length; break; }
            ms?.Write(b, (int)pos, size);
            pos += size;
        }
        next = pos;
        return ms?.ToArray() ?? Array.Empty<byte>();
    }

    // ── BMP ───────────────────────────────────────────────────────

    private static void ParseBmp(byte[] b, InspectionResult r)
    {
        uint declared = Bytes.LE32(b, 2);
        ushort res1 = Bytes.LE16(b, 6), res2 = Bytes.LE16(b, 8);
        uint pixelOffset = Bytes.LE32(b, 10);
        uint dib = Bytes.LE32(b, 14);
        r.AddStructure(0, 14, "Cabecera de archivo");
        r.AddStructure(14, dib, $"Cabecera DIB ({dib} bytes)");
        r.Header.Add(new HeaderField("Tamaño declarado", $"{declared:N0} bytes"));
        r.Header.Add(new HeaderField("Inicio de los píxeles", $"0x{pixelOffset:X}"));

        if (dib >= 40)
        {
            int w = (int)Bytes.LE32(b, 18), h = (int)Bytes.LE32(b, 22);
            int bpp = Bytes.LE16(b, 28);
            uint compression = Bytes.LE32(b, 30), imageSize = Bytes.LE32(b, 34), colors = Bytes.LE32(b, 46);
            r.Header.Add(new HeaderField("Dimensiones", $"{w} × {Math.Abs(h)} px{(h < 0 ? " (de arriba abajo)" : "")}"));
            r.Header.Add(new HeaderField("Bits por píxel", bpp.ToString()));
            r.Header.Add(new HeaderField("Compresión", compression switch
            {
                0 => "Ninguna (BI_RGB)", 1 => "RLE8", 2 => "RLE4", 3 => "Campos de bits", 4 => "JPEG", 5 => "PNG", _ => compression.ToString(),
            }));

            long rowSize = ((bpp * (long)Math.Abs(w) + 31) / 32) * 4;
            long pixels = compression is 0 or 3 ? rowSize * Math.Abs(h) : imageSize;
            long paletteColors = colors > 0 ? colors : 1u << bpp;
            long palette = bpp <= 8 ? 4L * paletteColors : 0;
            long expectedStart = 14 + dib + palette + (compression == 3 && dib == 40 ? 12 : 0);
            r.EndOfImage = Math.Max(pixelOffset + pixels, declared);
            if (palette > 0) r.AddStructure(14 + dib, palette, "Paleta");
            r.AddStructure(pixelOffset, pixels, "Píxeles");

            // Huecos pequeños son normales (máscaras de color tras cabeceras V4/V5, alineación).
            if (pixelOffset > expectedStart + 16)
                r.Findings.Add(new Finding(Severity.Warning, "Hueco antes de los píxeles",
                    $"Hay {Bytes.Size(pixelOffset - expectedStart)} sin uso entre las cabeceras y los píxeles (0x{expectedStart:X}–0x{pixelOffset:X}). Ese espacio puede ocultar datos."));
        }
        if (res1 != 0 || res2 != 0)
            r.Findings.Add(new Finding(Severity.Warning, "Campos reservados del BMP no son cero",
                $"Valores 0x{res1:X4} y 0x{res2:X4}. Deberían ser 0; a veces se usan para marcar o esconder datos."));
        if (declared != b.Length)
            r.Findings.Add(new Finding(Severity.Info, "El tamaño declarado no coincide",
                $"La cabecera dice {declared:N0} bytes y el archivo tiene {b.Length:N0}."));
    }

    // ── WebP ──────────────────────────────────────────────────────

    private static void ParseWebp(byte[] b, InspectionResult r)
    {
        long riffSize = Bytes.LE32(b, 4);
        r.EndOfImage = Math.Min(8 + riffSize, b.Length + 1);
        r.AddStructure(0, 12, "RIFF/WEBP", $"tamaño declarado {riffSize:N0}");
        long pos = 12;
        long end = Math.Min(8 + riffSize, b.Length);
        bool lossy = false, lossless = false;
        int frames = 0;

        while (pos + 8 <= end)
        {
            string id = Bytes.Ascii(b, pos, 4);
            long size = Bytes.LE32(b, pos + 4);
            long data = pos + 8;
            if (data + size > b.Length)
            {
                r.Findings.Add(new Finding(Severity.Warning, "Chunk WebP truncado", $"«{id}» en 0x{pos:X}."));
                break;
            }
            string note = "";
            switch (id)
            {
                case "VP8 ":
                    lossy = true;
                    note = "con pérdida";
                    if (Bytes.Matches(b, data + 3, [0x9D, 0x01, 0x2A]))
                        r.Header.Add(new HeaderField("Dimensiones", $"{Bytes.LE16(b, data + 6) & 0x3FFF} × {Bytes.LE16(b, data + 8) & 0x3FFF} px"));
                    break;
                case "VP8L":
                    lossless = true;
                    note = "sin pérdida";
                    uint v = Bytes.LE32(b, data + 1);
                    r.Header.Add(new HeaderField("Dimensiones", $"{(v & 0x3FFF) + 1} × {((v >> 14) & 0x3FFF) + 1} px"));
                    break;
                case "VP8X":
                    byte f = b[data];
                    r.Header.Add(new HeaderField("Lienzo", $"{Bytes.LE24(b, data + 4) + 1} × {Bytes.LE24(b, data + 7) + 1} px"));
                    var flags = new List<string>();
                    if ((f & 0x20) != 0) flags.Add("ICC");
                    if ((f & 0x10) != 0) flags.Add("alfa");
                    if ((f & 0x08) != 0) flags.Add("EXIF");
                    if ((f & 0x04) != 0) flags.Add("XMP");
                    if ((f & 0x02) != 0) flags.Add("animación");
                    r.Header.Add(new HeaderField("Características", flags.Count > 0 ? string.Join(", ", flags) : "ninguna"));
                    break;
                case "EXIF":
                    ExifReader.Read(b, data, size, r);
                    break;
                case "XMP ":
                    r.Metadata.Add(new MetadataEntry("XMP", "Paquete XMP", Bytes.Text(b, data, size)));
                    break;
                case "ANMF":
                    frames++;
                    break;
                case "ICCP": case "ANIM": case "ALPH":
                    break;
                default:
                    r.Findings.Add(new Finding(Severity.Warning, $"Chunk WebP no estándar «{id.Trim()}»", $"{Bytes.Size(size)} en 0x{pos:X}."));
                    break;
            }
            if (id != "ANMF" || frames <= 3) r.AddStructure(pos, size + 8, id.Trim(), note);
            pos = data + size + (size & 1);
        }
        if (frames > 0) r.Header.Add(new HeaderField("Fotogramas", frames.ToString()));
        string compression = (lossless, lossy) switch
        {
            (true, false) => "Sin pérdida (VP8L)",
            (_, true) => "Con pérdida (VP8)",
            _ => "?",
        };
        r.Header.Add(new HeaderField("Compresión", compression));
        r.IsLossy = lossy;
        if (8 + riffSize > b.Length)
            r.Findings.Add(new Finding(Severity.Warning, "WebP truncado", $"El RIFF declara {8 + riffSize:N0} bytes y el archivo tiene {b.Length:N0}."));
    }

    // ── ICO / CUR ─────────────────────────────────────────────────

    private static void ParseIco(byte[] b, InspectionResult r)
    {
        int count = Bytes.LE16(b, 4);
        r.Header.Add(new HeaderField("Imágenes en el icono", count.ToString()));
        r.AddStructure(0, 6, "Cabecera ICO");
        long end = 6 + 16L * count;
        for (int i = 0; i < Math.Min(count, 64); i++)
        {
            long e = 6 + 16L * i;
            int w = b[e] == 0 ? 256 : b[e], h = b[e + 1] == 0 ? 256 : b[e + 1];
            long size = Bytes.LE32(b, e + 8), offset = Bytes.LE32(b, e + 12);
            bool png = Bytes.Matches(b, offset, [0x89, 0x50, 0x4E, 0x47]);
            r.AddStructure(offset, size, $"Imagen {i + 1}", $"{w}×{h}, {Bytes.LE16(b, e + 6)} bpp{(png ? ", PNG" : ", BMP")}");
            end = Math.Max(end, offset + size);
        }
        r.EndOfImage = end;
    }

    // ── Datos tras el final ───────────────────────────────────────

    private static void AnalyzeTrailing(byte[] b, InspectionResult r)
    {
        if (r.TrailingBytes <= 0) return;
        long start = r.EndOfImage;
        r.TrailingHexDump = Bytes.HexDump(b, start, 256);
        r.TrailingEntropy = Bytes.Entropy(b, start, r.TrailingBytes);
        var printable = Bytes.PrintableRatio(b.AsSpan((int)start, (int)Math.Min(r.TrailingBytes, 4096)));
        bool allZero = b.AsSpan((int)start, (int)r.TrailingBytes).IndexOfAnyExcept((byte)0) < 0;
        r.AddStructure(start, r.TrailingBytes, "Datos tras el final", allZero ? "relleno de ceros" : "");

        if (allZero)
        {
            r.Findings.Add(new Finding(Severity.Info, "Relleno tras el final de la imagen",
                $"{Bytes.Size(r.TrailingBytes)} de ceros después del final. Suele ser inofensivo."));
            return;
        }
        string kind;
        if (printable > 0.9) kind = "parecen texto";
        else if (r.TrailingEntropy > 7.5) kind = "parecen comprimidos o cifrados";
        else kind = "binarios";
        r.Findings.Add(new Finding(Severity.Warning, "Hay datos después del final de la imagen",
            $"{Bytes.Size(r.TrailingBytes)} a partir de 0x{start:X} ({kind}, entropía {r.TrailingEntropy:F2} bits/byte). " +
            "Los visores los ignoran, por eso es un escondite habitual de archivos y mensajes."));
    }

    // ── Textos y mapa de entropía (modo dev) ──────────────────────

    /// <summary>Como el comando «strings»: tramos legibles en ASCII (≥ 6) y UTF-16 (≥ 6 caracteres).</summary>
    private static void ExtractStrings(byte[] b, InspectionResult r)
    {
        const int max = 500, min = 6;
        int start = -1;
        for (int i = 0; i <= b.Length && r.Strings.Count < max; i++)
        {
            bool ok = i < b.Length && b[i] is >= 0x20 and < 0x7F;
            if (ok) { if (start < 0) start = i; continue; }
            if (start >= 0 && i - start >= min) r.Strings.Add((start, Encoding.ASCII.GetString(b, start, Math.Min(i - start, 200)), "ASCII"));
            start = -1;
        }
        // UTF-16 LE: carácter imprimible seguido de 0x00
        start = -1;
        for (int i = 0; i + 1 <= b.Length && r.Strings.Count < max; i += 2)
        {
            bool ok = i + 1 < b.Length && b[i] is >= 0x20 and < 0x7F && b[i + 1] == 0;
            if (ok) { if (start < 0) start = i; continue; }
            if (start >= 0 && (i - start) / 2 >= min)
                r.Strings.Add((start, Encoding.Unicode.GetString(b, start, Math.Min(i - start, 400)), "UTF-16"));
            start = -1;
        }
        r.Strings.Sort((a, c) => a.Offset.CompareTo(c.Offset));
    }

    private static double[] EntropyMap(byte[] b, int buckets)
    {
        if (b.Length == 0) return [];
        buckets = Math.Min(buckets, Math.Max(1, b.Length / 64));
        var map = new double[buckets];
        long size = (b.Length + buckets - 1) / buckets;
        for (int i = 0; i < buckets; i++) map[i] = Bytes.Entropy(b, i * size, size);
        return map;
    }

    // ── Metadatos raros ──────────────────────────────────────────

    private static readonly string[] ScriptTokens =
        ["<script", "javascript:", "<?php", "eval(", "powershell", "cmd.exe", "wscript", "/bin/sh", "/bin/bash", "base64_decode", "<iframe", "onerror="];

    private static readonly string[] StegoTools =
        ["steghide", "openstego", "outguess", "jphide", "silenteye", "stegosuite", "invisible secrets", "camouflage", "stegano", "openpuff", "snow.exe"];

    [GeneratedRegex(@"^[A-Za-z0-9+/=\s]{120,}$")]
    private static partial Regex Base64Like();

    [GeneratedRegex(@"^[0-9A-Fa-f\s]{96,}$")]
    private static partial Regex HexLike();

    [GeneratedRegex(@"https?://[^\s""'<>]+", RegexOptions.IgnoreCase)]
    private static partial Regex Url();

    private static void CheckMetadata(byte[] b, InspectionResult r)
    {
        foreach (var m in r.Metadata)
        {
            var v = m.Value;
            var where = $"{m.Group} · {m.Name}";
            bool xmp = m.Group == "XMP";

            foreach (var token in ScriptTokens)
                if (v.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    r.Findings.Add(new Finding(Severity.Danger, "Código o comandos en los metadatos",
                        $"{where} contiene «{token}». Los metadatos no deberían llevar código."));
                    break;
                }

            if (!xmp)
            {
                if (Url().Match(v) is { Success: true } url)
                    r.Findings.Add(new Finding(Severity.Warning, "Enlace en los metadatos", $"{where}: {Truncate(url.Value, 120)}"));
                if (v.Length > 300)
                    r.Findings.Add(new Finding(Severity.Warning, "Campo de metadatos muy largo",
                        $"{where} tiene {v.Length:N0} caracteres: «{Truncate(v, 80)}»"));
                var compact = v.Trim();
                if (Base64Like().IsMatch(compact))
                    r.Findings.Add(new Finding(Severity.Warning, "Metadatos que parecen Base64",
                        $"{where}: {compact.Length:N0} caracteres codificados. Puede ser un archivo o mensaje escondido."));
                else if (HexLike().IsMatch(compact) && !v.Contains("…"))
                    r.Findings.Add(new Finding(Severity.Warning, "Metadatos que parecen hexadecimal", $"{where}: {compact.Length:N0} caracteres."));
                if (v.Any(ch => char.IsControl(ch) && ch is not '\n' and not '\r' and not '\t'))
                    r.Findings.Add(new Finding(Severity.Warning, "Caracteres de control en los metadatos",
                        $"{where} contiene caracteres invisibles."));
            }
        }

        // Firmas de herramientas de esteganografía en cualquier parte del archivo
        var latin = Encoding.Latin1.GetString(b);
        foreach (var tool in StegoTools)
        {
            int i = latin.IndexOf(tool, StringComparison.OrdinalIgnoreCase);
            if (i >= 0)
                r.Findings.Add(new Finding(Severity.Warning, "Firma de una herramienta de esteganografía",
                    $"Aparece «{tool}» en 0x{i:X}."));
        }

        long metaBytes = r.Structure
            .Where(s => s.Type.StartsWith("APP") || s.Type is "tEXt" or "zTXt" or "iTXt" or "eXIf" or "EXIF" or "XMP" || s.Type.StartsWith("COM") || s.Type.StartsWith("Extensión de"))
            .Sum(s => s.Length);
        if (metaBytes > 100 * 1024 && metaBytes > b.Length * 0.3)
            r.Findings.Add(new Finding(Severity.Warning, "Metadatos desproporcionados",
                $"Los metadatos ocupan {Bytes.Size(metaBytes)} ({100.0 * metaBytes / b.Length:F0} % del archivo)."));
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
