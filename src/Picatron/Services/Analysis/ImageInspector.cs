using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Picatron.Services.Analysis;

/// <summary>
/// Analyzes an image file byte by byte: detects the real format from its signature, reads the header and the
/// structure (chunks/segments/blocks), extracts metadata and, in developer mode, looks for hidden data.
/// It doesn't run or open anything it finds: it only reads bytes.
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
                r.Error = L.F($"The file is {Bytes.Size(info.Length)}; the analysis is limited to {Bytes.Size(MaxFileBytes)}.");
                return r;
            }
            b = File.ReadAllBytes(path); // nosemgrep: unbounded-file-read (size checked above (MaxFileBytes))
        }
        catch (Exception ex)
        {
            r.Error = L.F($"Couldn't read the file: {ex.Message}");
            return r;
        }

        try
        {
            r.Format = Detect(b);
            r.Header.Add(new HeaderField(L.T("Actual format (signature)"), r.Format));
            r.Header.Add(new HeaderField(L.T("Extension"), r.ExtensionFormat.Length > 0 ? "." + r.ExtensionFormat.ToLowerInvariant() : L.T("(none)")));
            r.Header.Add(new HeaderField(L.T("File size"), $"{Bytes.Size(b.Length)} ({b.Length:N0} bytes)"));
            r.Header.Add(new HeaderField(L.T("First bytes"), Bytes.Hex(b, 0, 16)));
            if (!ExtensionMatches(r.Format, r.ExtensionFormat))
                r.Findings.Add(new Finding(Severity.Warning, L.T("The extension doesn't match the content"),
                    L.F($"The file is named .{r.ExtensionFormat.ToLowerInvariant()} but its bytes are a {r.Format}.")));

            switch (r.Format)
            {
                case "PNG": ParsePng(b, r); break;
                case "JPEG": ParseJpeg(b, r); break;
                case "GIF": ParseGif(b, r); break;
                case "BMP": ParseBmp(b, r); break;
                case "WebP": ParseWebp(b, r); break;
                case "ICO": case "CUR": ParseIco(b, r); break;
                case "TIFF" or "HEIF" or "AVIF" or "CR3" or "RAF":
                case not null when IsVideo(r.Format):
                    r.IsLossy = IsVideo(r.Format) || r.Format is "HEIF" or "AVIF";
                    r.Header.Add(new HeaderField(L.T("Structure"), L.T("Format recognized by its signature; Picatron doesn't analyze its internal structure.")));
                    if (r.Format == "TIFF") ExifReader.Read(b, 0, b.Length, r); // TIFF and TIFF-based RAW: same format as EXIF
                    break;
                default:
                    r.Findings.Add(new Finding(Severity.Warning, L.T("Unrecognized format"),
                        L.T("The file signature doesn't match any supported image format.")));
                    break;
            }
            if (r.StructureOverflow > 0)
                r.Structure.Add(new StructureEntry(-1, 0, "…", L.F($"{r.StructureOverflow:N0} more blocks not shown")));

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
                        r.Findings.Add(new Finding(Severity.Warning, L.T("Sign of steganography in the DCT coefficients (JSteg)"),
                            L.F($"The coefficient pairs are almost equal (p = {r.Dct.JstegP:F3}). That's what JSteg leaves when embedding data. ") +
                            L.T("It's a sign, not proof.")));
                }
                ExtractStrings(b, r);
                r.EntropyMap = EntropyMap(b, 160);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            r.Error = L.F($"Error while analyzing: {ex.Message}");
        }
        return r;
    }

    // ── Detection ────────────────────────────────────────────────

    private static bool IsVideo(string format) =>
        format == L.T("MP4 video") || format == L.T("QuickTime video") || format == L.T("AVI video")
        || format == L.T("Matroska/WebM video") || format == L.T("WMV video");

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
                "qt  " => L.T("QuickTime video"),
                _ => L.T("MP4 video"),
            };
        }
        if (Bytes.Matches(b, 0, "RIFF"u8) && Bytes.Matches(b, 8, "AVI "u8)) return L.T("AVI video");
        if (Bytes.Matches(b, 0, [0x1A, 0x45, 0xDF, 0xA3])) return L.T("Matroska/WebM video");
        if (Bytes.Matches(b, 0, [0x30, 0x26, 0xB2, 0x75])) return L.T("WMV video");
        if (Bytes.Matches(b, 0, "FUJIFILMCCD-RAW"u8)) return "RAF";
        if (Bytes.Matches(b, 0, "MZ"u8)) return L.T("Windows executable (MZ)");
        if (Bytes.Matches(b, 0, "PK\u0003\u0004"u8)) return "ZIP";
        if (Bytes.Matches(b, 0, "%PDF"u8)) return "PDF";
        return L.T("Unknown");
    }

    private static bool ExtensionMatches(string format, string ext) => (format, ext) switch
    {
        ("PNG", "PNG") or ("GIF", "GIF") or ("BMP", "BMP") or ("WebP", "WEBP") or ("ICO", "ICO") or ("CUR", "CUR") => true,
        ("JPEG", "JPG" or "JPEG" or "JPE" or "JFIF") => true,
        ("ICO", "CUR") or ("BMP", "WBMP") => true,
        // Many camera RAW files are TIFF inside.
        ("TIFF", "TIF" or "TIFF" or "DNG" or "CR2" or "NEF" or "ARW" or "ORF" or "RW2" or "SRW" or "PEF") => true,
        ("HEIF", "HEIC" or "HEIF") or ("AVIF", "AVIF") or ("CR3", "CR3") or ("RAF", "RAF") => true,
        // Video format names are translated, so they're compared as values, not as patterns.
        (_, "MP4" or "M4V" or "3GP" or "MOV") when format == L.T("MP4 video") => true,
        (_, "MOV" or "MP4") when format == L.T("QuickTime video") => true,
        (_, "AVI") when format == L.T("AVI video") => true,
        (_, "MKV" or "WEBM") when format == L.T("Matroska/WebM video") => true,
        (_, "WMV") when format == L.T("WMV video") => true,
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
        r.AddStructure(0, 8, L.T("PNG signature"));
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
                r.Findings.Add(new Finding(Severity.Warning, L.T("Truncated PNG chunk"),
                    L.F($"The «{type}» chunk at 0x{pos:X} declares {len:N0} bytes, more than what's left in the file.")));
                r.AddStructure(pos, b.Length - pos, type, L.T("truncated"));
                pos = b.Length;
                break;
            }
            uint crc = Bytes.BE32(b, data + len);
            bool crcOk = crc == Bytes.Crc32(b, pos + 4, len + 4);
            string note = crcOk ? "" : L.T("Bad CRC");

            switch (type)
            {
                case "IHDR":
                    r.Header.Add(new HeaderField(L.T("Dimensions"), $"{Bytes.BE32(b, data)} × {Bytes.BE32(b, data + 4)} px"));
                    r.Header.Add(new HeaderField(L.T("Bit depth"), b[data + 8].ToString()));
                    r.Header.Add(new HeaderField(L.T("Color type"), b[data + 9] switch
                    {
                        0 => L.T("Grayscale"), 2 => "RGB", 3 => L.T("Indexed (palette)"), 4 => L.T("Gray + alpha"), 6 => "RGBA",
                        _ => L.F($"Unknown ({b[data + 9]})"),
                    }));
                    r.Header.Add(new HeaderField(L.T("Interlaced"), b[data + 12] == 1 ? "Adam7" : "No"));
                    break;
                case "PLTE":
                    note = L.F($"{len / 3} colors");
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
                    r.Metadata.Add(new MetadataEntry("PNG", L.T("Last modified (tIME)"),
                        $"{Bytes.BE16(b, data):0000}-{b[data + 2]:00}-{b[data + 3]:00} {b[data + 4]:00}:{b[data + 5]:00}:{b[data + 6]:00} UTC"));
                    break;
                case "pHYs":
                    var unit = b[data + 8] == 1 ? "px/m" : L.T("(no unit)");
                    r.Header.Add(new HeaderField(L.T("Density"), $"{Bytes.BE32(b, data)} × {Bytes.BE32(b, data + 4)} {unit}"));
                    break;
                case "gAMA":
                    r.Header.Add(new HeaderField("Gamma", (Bytes.BE32(b, data) / 100000.0).ToString("0.#####")));
                    break;
                case "sRGB":
                    r.Header.Add(new HeaderField(L.T("Color space"), "sRGB"));
                    break;
                case "iCCP":
                    r.Header.Add(new HeaderField(L.T("ICC profile"), NullTerminated(b, data, len)));
                    break;
                case "acTL":
                    r.Header.Add(new HeaderField(L.T("Animation (APNG)"), L.F($"{Bytes.BE32(b, data)} frames")));
                    break;
                case "fcTL":
                    frames++;
                    break;
            }
            if (!crcOk)
                r.Findings.Add(new Finding(Severity.Warning, L.T("Bad CRC in a chunk"),
                    L.F($"The «{type}» chunk at 0x{pos:X} fails its CRC check: the file is damaged or was modified by hand.")));
            if (!StandardPngChunks.Contains(type))
                r.Findings.Add(new Finding(Severity.Warning, L.F($"Non-standard chunk «{type}»"),
                    L.F($"{Bytes.Size(len)} at 0x{pos:X}. Unknown chunks are ignored when displaying the image and can carry data.")));

            if (type != "IDAT" || idat <= 3) r.AddStructure(pos, len + 12, type, note);
            pos = data + len + 4;
            if (type == "IEND")
            {
                iend = true;
                break;
            }
        }

        r.Header.Add(new HeaderField(L.T("Image data (IDAT)"), $"{idat} chunks, {Bytes.Size(idatBytes)}"));
        if (idat > 3) r.AddStructure(-1, 0, "IDAT", L.F($"… {idat - 3} more IDAT chunks"));
        if (iend) r.EndOfImage = pos;
        else r.Findings.Add(new Finding(Severity.Warning, L.T("Missing image end (IEND)"), L.T("The PNG is truncated or malformed.")));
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
        var group = keyword == "XML:com.adobe.xmp" ? "XMP" : L.F($"PNG · text ({type})");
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
            // 2 MB limit: protects against decompression "bombs".
            while ((n = z.Read(buffer)) > 0 && output.Length < 2 * 1024 * 1024) output.Write(buffer, 0, n);
            var bytes = output.ToArray();
            return latin1 ? Encoding.Latin1.GetString(bytes) : Encoding.UTF8.GetString(bytes);
        }
        catch
        {
            return L.T("(unreadable compressed text)");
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
        r.AddStructure(0, 2, "SOI", L.T("start of image"));
        long pos = 2;
        bool eoi = false;
        int scans = 0;

        while (pos + 2 <= b.Length)
        {
            if (b[pos] != 0xFF)
            {
                r.Findings.Add(new Finding(Severity.Warning, L.T("Unexpected JPEG structure"),
                    L.F($"A marker was expected at 0x{pos:X} and there's 0x{b[pos]:X2}.")));
                break;
            }
            while (pos < b.Length && b[pos] == 0xFF) pos++;
            if (pos >= b.Length) break;
            byte marker = b[pos];
            long markerStart = pos - 1;
            pos++;

            if (marker == 0xD9)
            {
                r.AddStructure(markerStart, 2, "EOI", L.T("end of image"));
                eoi = true;
                break;
            }
            if (marker is >= 0xD0 and <= 0xD7 or 0x01) continue;

            int segLen = Bytes.BE16(b, pos);
            if (segLen < 2 || pos + segLen > b.Length)
            {
                r.Findings.Add(new Finding(Severity.Warning, L.T("Truncated JPEG segment"),
                    L.F($"Marker 0x{marker:X2} at 0x{markerStart:X} declares an impossible length.")));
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
                    r.Header.Add(new HeaderField("JFIF", L.F($"version {b[data + 5]}.{b[data + 6]:00}, density {Bytes.BE16(b, data + 8)}×{Bytes.BE16(b, data + 10)}")));
                    break;
                case 0xE1 when Bytes.Matches(b, data, "Exif\0\0"u8):
                    note = "EXIF";
                    ExifReader.Read(b, data + 6, dataLen - 6, r);
                    break;
                case 0xE1 when Bytes.Matches(b, data, "http://ns.adobe.com/xap/1.0/\0"u8):
                    note = "XMP";
                    r.Metadata.Add(new MetadataEntry("XMP", L.T("XMP packet"), Bytes.Text(b, data + 29, dataLen - 29)));
                    break;
                case 0xE2 when Bytes.Matches(b, data, "ICC_PROFILE\0"u8):
                    note = L.T("ICC profile");
                    break;
                case 0xED:
                    note = Bytes.Matches(b, data, "Photoshop 3.0\0"u8) ? "Photoshop (IPTC)" : "";
                    break;
                case 0xEE when Bytes.Matches(b, data, "Adobe"u8):
                    note = "Adobe";
                    break;
                case 0xFE:
                    note = L.T("comment");
                    r.Metadata.Add(new MetadataEntry("JPEG", L.T("Comment (COM)"), ExifReader.Readable(b, data, dataLen)));
                    break;
                case >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC:
                    r.Header.Add(new HeaderField(L.T("Dimensions"), $"{Bytes.BE16(b, data + 3)} × {Bytes.BE16(b, data + 1)} px"));
                    r.Header.Add(new HeaderField(L.T("Encoding"), name));
                    r.Header.Add(new HeaderField(L.T("Color components"), b[data + 5] switch
                    {
                        1 => L.T("1 (grayscale)"), 3 => "3 (YCbCr)", 4 => "4 (CMYK)", _ => b[data + 5].ToString(),
                    }));
                    r.Header.Add(new HeaderField(L.T("Precision"), $"{b[data]} bits"));
                    break;
                case >= 0xE0 and <= 0xEF:
                    var id = NullTerminated(b, data, Math.Min(dataLen, 32));
                    note = id.Length > 0 && id.All(ch => ch is >= ' ' and < '\x7f') ? id : "";
                    break;
            }

            r.AddStructure(markerStart, segLen + 2, name, note);

            if (marker == 0xDA)
            {
                // Compressed scan data: up to the next real marker.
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
                r.AddStructure(data + dataLen, p - (data + dataLen), L.T("Compressed data"), L.F($"scan {scans}"));
                pos = p;
                continue;
            }
            pos = data + dataLen;
        }

        if (scans > 1) r.Header.Add(new HeaderField(L.T("Scans"), L.F($"{scans} (progressive JPEG)")));
        if (eoi) r.EndOfImage = pos; // pos already points right after the EOI marker
        else r.Findings.Add(new Finding(Severity.Warning, L.T("Missing image end (EOI)"), L.T("The JPEG is truncated or malformed.")));
    }

    private static string JpegMarkerName(byte m) => m switch
    {
        0xC0 => L.T("SOF0 (baseline)"), 0xC1 => L.T("SOF1 (extended)"), 0xC2 => L.T("SOF2 (progressive)"), 0xC3 => L.T("SOF3 (lossless)"),
        0xC4 => L.T("DHT (Huffman tables)"), 0xCC => "DAC", 0xDB => L.T("DQT (quantization tables)"), 0xDD => "DRI",
        0xDA => L.T("SOS (start of scan)"), 0xFE => L.T("COM (comment)"),
        >= 0xC5 and <= 0xCF => $"SOF{m - 0xC0}",
        >= 0xE0 and <= 0xEF => $"APP{m - 0xE0}",
        _ => L.F($"Marker 0x{m:X2}"),
    };

    // ── GIF ───────────────────────────────────────────────────────

    private static void ParseGif(byte[] b, InspectionResult r)
    {
        r.Header.Add(new HeaderField(L.T("Version"), Bytes.Ascii(b, 0, 6)));
        r.Header.Add(new HeaderField(L.T("Dimensions"), $"{Bytes.LE16(b, 6)} × {Bytes.LE16(b, 8)} px"));
        byte flags = b.Length > 10 ? b[10] : (byte)0;
        bool gct = (flags & 0x80) != 0;
        int gctSize = gct ? 3 * (1 << ((flags & 7) + 1)) : 0;
        r.Header.Add(new HeaderField(L.T("Global palette"), gct ? L.F($"{gctSize / 3} colors") : "No"));
        r.AddStructure(0, 13, L.T("Header + logical screen"));
        if (gct) r.AddStructure(13, gctSize, L.T("Global palette"));
        long pos = 13 + gctSize;
        int frames = 0;
        bool trailer = false;

        while (pos < b.Length)
        {
            byte t = b[pos];
            if (t == 0x3B)
            {
                r.AddStructure(pos, 1, L.T("End (trailer)"));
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
                        r.Metadata.Add(new MetadataEntry("GIF", L.T("Comment"), Encoding.Latin1.GetString(payload)));
                        r.AddStructure(start, next - start, L.T("Comment extension"));
                        break;
                    case 0xFF:
                        var appId = payload.Length >= 11 ? Encoding.ASCII.GetString(payload, 0, 11) : "?";
                        r.AddStructure(start, next - start, L.T("Application extension"), appId);
                        if (appId.StartsWith("NETSCAPE") && payload.Length >= 14)
                        {
                            // Second sub-block: 0x01 + repeat count (little-endian).
                            int loops = payload[12] | payload[13] << 8;
                            r.Header.Add(new HeaderField(L.T("Repetitions"), loops == 0 ? L.T("Infinite") : loops.ToString()));
                        }
                        else if (appId.StartsWith("XMP Data"))
                            r.Metadata.Add(new MetadataEntry("XMP", L.T("XMP packet"), Encoding.UTF8.GetString(payload, 11, payload.Length - 11)));
                        else if (!appId.StartsWith("NETSCAPE") && !appId.StartsWith("ANIMEXTS") && !appId.StartsWith("ICCRGBG1"))
                            r.Findings.Add(new Finding(Severity.Warning, L.T("Unknown application extension"),
                                L.F($"«{appId}» with {Bytes.Size(payload.Length)} of data.")));
                        break;
                    case 0xF9:
                        if (frames < 3) r.AddStructure(start, next - start, L.T("Graphic control"));
                        break;
                    default:
                        r.AddStructure(start, next - start, L.F($"Extension 0x{label:X2}"));
                        break;
                }
                pos = next;
                continue;
            }
            if (t == 0x2C && pos + 10 <= b.Length)
            {
                frames++;
                byte f = b[pos + 9];
                long p = pos + 10 + ((f & 0x80) != 0 ? 3 * (1 << ((f & 7) + 1)) : 0) + 1; // + minimum LZW size
                ReadSubBlocks(b, p, out long next, collect: false);
                if (frames <= 3) r.AddStructure(pos, next - pos, L.T("Image"), L.F($"frame {frames}"));
                pos = next;
                continue;
            }
            r.Findings.Add(new Finding(Severity.Warning, L.T("Unknown GIF block"), L.F($"Byte 0x{t:X2} at 0x{pos:X}.")));
            break;
        }
        r.Header.Add(new HeaderField(L.T("Frames"), frames.ToString()));
        if (frames > 3) r.AddStructure(-1, 0, L.T("Image"), L.F($"… {frames - 3} more frames"));
        if (!trailer) r.Findings.Add(new Finding(Severity.Warning, L.T("Missing GIF end (0x3B)"), L.T("The GIF is truncated or malformed.")));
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
        r.AddStructure(0, 14, L.T("File header"));
        r.AddStructure(14, dib, L.F($"DIB header ({dib} bytes)"));
        r.Header.Add(new HeaderField(L.T("Declared size"), $"{declared:N0} bytes"));
        r.Header.Add(new HeaderField(L.T("Pixel data start"), $"0x{pixelOffset:X}"));

        if (dib >= 40)
        {
            int w = (int)Bytes.LE32(b, 18), h = (int)Bytes.LE32(b, 22);
            int bpp = Bytes.LE16(b, 28);
            uint compression = Bytes.LE32(b, 30), imageSize = Bytes.LE32(b, 34), colors = Bytes.LE32(b, 46);
            r.Header.Add(new HeaderField(L.T("Dimensions"), $"{w} × {Math.Abs(h)} px{(h < 0 ? " (top-down)" : "")}"));
            r.Header.Add(new HeaderField(L.T("Bits per pixel"), bpp.ToString()));
            r.Header.Add(new HeaderField(L.T("Compression"), compression switch
            {
                0 => L.T("None (BI_RGB)"), 1 => "RLE8", 2 => "RLE4", 3 => L.T("Bit fields"), 4 => "JPEG", 5 => "PNG", _ => compression.ToString(),
            }));

            long rowSize = ((bpp * (long)Math.Abs(w) + 31) / 32) * 4;
            long pixels = compression is 0 or 3 ? rowSize * Math.Abs(h) : imageSize;
            long paletteColors = colors > 0 ? colors : 1u << bpp;
            long palette = bpp <= 8 ? 4L * paletteColors : 0;
            long expectedStart = 14 + dib + palette + (compression == 3 && dib == 40 ? 12 : 0);
            r.EndOfImage = Math.Max(pixelOffset + pixels, declared);
            if (palette > 0) r.AddStructure(14 + dib, palette, L.T("Palette"));
            r.AddStructure(pixelOffset, pixels, L.T("Pixels"));

            // Small gaps are normal (color masks after V4/V5 headers, alignment).
            if (pixelOffset > expectedStart + 16)
                r.Findings.Add(new Finding(Severity.Warning, L.T("Gap before the pixels"),
                    L.F($"There are {Bytes.Size(pixelOffset - expectedStart)} unused between the headers and the pixels (0x{expectedStart:X}–0x{pixelOffset:X}). That space can hide data.")));
        }
        if (res1 != 0 || res2 != 0)
            r.Findings.Add(new Finding(Severity.Warning, L.T("BMP reserved fields are not zero"),
                L.F($"Values 0x{res1:X4} and 0x{res2:X4}. They should be 0; sometimes they're used to mark or hide data.")));
        if (declared != b.Length)
            r.Findings.Add(new Finding(Severity.Info, L.T("The declared size doesn't match"),
                L.F($"The header says {declared:N0} bytes and the file has {b.Length:N0}.")));
    }

    // ── WebP ──────────────────────────────────────────────────────

    private static void ParseWebp(byte[] b, InspectionResult r)
    {
        long riffSize = Bytes.LE32(b, 4);
        r.EndOfImage = Math.Min(8 + riffSize, b.Length + 1);
        r.AddStructure(0, 12, "RIFF/WEBP", L.F($"declared size {riffSize:N0}"));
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
                r.Findings.Add(new Finding(Severity.Warning, L.T("Truncated WebP chunk"), L.F($"«{id}» at 0x{pos:X}.")));
                break;
            }
            string note = "";
            switch (id)
            {
                case "VP8 ":
                    lossy = true;
                    note = L.T("lossy");
                    if (Bytes.Matches(b, data + 3, [0x9D, 0x01, 0x2A]))
                        r.Header.Add(new HeaderField(L.T("Dimensions"), $"{Bytes.LE16(b, data + 6) & 0x3FFF} × {Bytes.LE16(b, data + 8) & 0x3FFF} px"));
                    break;
                case "VP8L":
                    lossless = true;
                    note = L.T("lossless");
                    uint v = Bytes.LE32(b, data + 1);
                    r.Header.Add(new HeaderField(L.T("Dimensions"), $"{(v & 0x3FFF) + 1} × {((v >> 14) & 0x3FFF) + 1} px"));
                    break;
                case "VP8X":
                    byte f = b[data];
                    r.Header.Add(new HeaderField(L.T("Canvas"), $"{Bytes.LE24(b, data + 4) + 1} × {Bytes.LE24(b, data + 7) + 1} px"));
                    var flags = new List<string>();
                    if ((f & 0x20) != 0) flags.Add("ICC");
                    if ((f & 0x10) != 0) flags.Add(L.T("alpha"));
                    if ((f & 0x08) != 0) flags.Add("EXIF");
                    if ((f & 0x04) != 0) flags.Add("XMP");
                    if ((f & 0x02) != 0) flags.Add(L.T("animation"));
                    r.Header.Add(new HeaderField(L.T("Features"), flags.Count > 0 ? string.Join(", ", flags) : L.T("none")));
                    break;
                case "EXIF":
                    ExifReader.Read(b, data, size, r);
                    break;
                case "XMP ":
                    r.Metadata.Add(new MetadataEntry("XMP", L.T("XMP packet"), Bytes.Text(b, data, size)));
                    break;
                case "ANMF":
                    frames++;
                    break;
                case "ICCP": case "ANIM": case "ALPH":
                    break;
                default:
                    r.Findings.Add(new Finding(Severity.Warning, L.F($"Non-standard WebP chunk «{id.Trim()}»"), L.F($"{Bytes.Size(size)} at 0x{pos:X}.")));
                    break;
            }
            if (id != "ANMF" || frames <= 3) r.AddStructure(pos, size + 8, id.Trim(), note);
            pos = data + size + (size & 1);
        }
        if (frames > 0) r.Header.Add(new HeaderField(L.T("Frames"), frames.ToString()));
        string compression = (lossless, lossy) switch
        {
            (true, false) => L.T("Lossless (VP8L)"),
            (_, true) => L.T("Lossy (VP8)"),
            _ => "?",
        };
        r.Header.Add(new HeaderField(L.T("Compression"), compression));
        r.IsLossy = lossy;
        if (8 + riffSize > b.Length)
            r.Findings.Add(new Finding(Severity.Warning, L.T("Truncated WebP"), L.F($"The RIFF declares {8 + riffSize:N0} bytes and the file has {b.Length:N0}.")));
    }

    // ── ICO / CUR ─────────────────────────────────────────────────

    private static void ParseIco(byte[] b, InspectionResult r)
    {
        int count = Bytes.LE16(b, 4);
        r.Header.Add(new HeaderField(L.T("Images in the icon"), count.ToString()));
        r.AddStructure(0, 6, L.T("ICO header"));
        long end = 6 + 16L * count;
        for (int i = 0; i < Math.Min(count, 64); i++)
        {
            long e = 6 + 16L * i;
            int w = b[e] == 0 ? 256 : b[e], h = b[e + 1] == 0 ? 256 : b[e + 1];
            long size = Bytes.LE32(b, e + 8), offset = Bytes.LE32(b, e + 12);
            bool png = Bytes.Matches(b, offset, [0x89, 0x50, 0x4E, 0x47]);
            r.AddStructure(offset, size, L.F($"Image {i + 1}"), $"{w}×{h}, {Bytes.LE16(b, e + 6)} bpp{(png ? ", PNG" : ", BMP")}");
            end = Math.Max(end, offset + size);
        }
        r.EndOfImage = end;
    }

    // ── Data after the end ───────────────────────────────────────

    private static void AnalyzeTrailing(byte[] b, InspectionResult r)
    {
        if (r.TrailingBytes <= 0) return;
        long start = r.EndOfImage;
        r.TrailingHexDump = Bytes.HexDump(b, start, 256);
        r.TrailingEntropy = Bytes.Entropy(b, start, r.TrailingBytes);
        var printable = Bytes.PrintableRatio(b.AsSpan((int)start, (int)Math.Min(r.TrailingBytes, 4096)));
        bool allZero = b.AsSpan((int)start, (int)r.TrailingBytes).IndexOfAnyExcept((byte)0) < 0;
        r.AddStructure(start, r.TrailingBytes, L.T("Data after the end"), allZero ? L.T("zero padding") : "");

        if (allZero)
        {
            r.Findings.Add(new Finding(Severity.Info, L.T("Padding after the end of the image"),
                L.F($"{Bytes.Size(r.TrailingBytes)} of zeros after the end. Usually harmless.")));
            return;
        }
        string kind;
        if (printable > 0.9) kind = L.T("look like text");
        else if (r.TrailingEntropy > 7.5) kind = L.T("look compressed or encrypted");
        else kind = L.T("binary");
        r.Findings.Add(new Finding(Severity.Warning, L.T("There's data after the end of the image"),
            L.F($"{Bytes.Size(r.TrailingBytes)} starting at 0x{start:X} ({kind}, entropy {r.TrailingEntropy:F2} bits/byte). ") +
            L.T("Viewers ignore it, which is why it's a common hiding place for files and messages.")));
    }

    // ── Strings and entropy map (dev mode) ──────────────────────

    /// <summary>Like the «strings» command: readable runs in ASCII (≥ 6) and UTF-16 (≥ 6 characters).</summary>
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
        // UTF-16 LE: printable character followed by 0x00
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

    // ── Odd metadata ──────────────────────────────────────────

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
                    r.Findings.Add(new Finding(Severity.Danger, L.T("Code or commands in the metadata"),
                        L.F($"{where} contains «{token}». Metadata shouldn't carry code.")));
                    break;
                }

            if (!xmp)
            {
                if (Url().Match(v) is { Success: true } url)
                    r.Findings.Add(new Finding(Severity.Warning, L.T("Link in the metadata"), $"{where}: {Truncate(url.Value, 120)}"));
                if (v.Length > 300)
                    r.Findings.Add(new Finding(Severity.Warning, L.T("Very long metadata field"),
                        L.F($"{where} has {v.Length:N0} characters: «{Truncate(v, 80)}»")));
                var compact = v.Trim();
                if (Base64Like().IsMatch(compact))
                    r.Findings.Add(new Finding(Severity.Warning, L.T("Metadata that looks like Base64"),
                        L.F($"{where}: {compact.Length:N0} encoded characters. It may be a hidden file or message.")));
                else if (HexLike().IsMatch(compact) && !v.Contains("…"))
                    r.Findings.Add(new Finding(Severity.Warning, L.T("Metadata that looks like hexadecimal"), L.F($"{where}: {compact.Length:N0} characters.")));
                if (v.Any(ch => char.IsControl(ch) && ch is not '\n' and not '\r' and not '\t'))
                    r.Findings.Add(new Finding(Severity.Warning, L.T("Control characters in the metadata"),
                        L.F($"{where} contains invisible characters.")));
            }
        }

        // Steganography tool signatures anywhere in the file
        var latin = Encoding.Latin1.GetString(b);
        foreach (var tool in StegoTools)
        {
            int i = latin.IndexOf(tool, StringComparison.OrdinalIgnoreCase);
            if (i >= 0)
                r.Findings.Add(new Finding(Severity.Warning, L.T("Steganography tool signature"),
                    L.F($"«{tool}» appears at 0x{i:X}.")));
        }

        long metaBytes = r.Structure
            .Where(s => s.Type.StartsWith("APP") || s.Type is "tEXt" or "zTXt" or "iTXt" or "eXIf" or "EXIF" or "XMP" || s.Type.StartsWith("COM") || s.Type == L.T("Comment extension") || s.Type == L.T("Application extension"))
            .Sum(s => s.Length);
        if (metaBytes > 100 * 1024 && metaBytes > b.Length * 0.3)
            r.Findings.Add(new Finding(Severity.Warning, L.T("Disproportionate metadata"),
                L.F($"Metadata takes up {Bytes.Size(metaBytes)} ({100.0 * metaBytes / b.Length:F0} % of the file).")));
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
