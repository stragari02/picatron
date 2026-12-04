using System.Globalization;
using System.Text;

namespace Picatron.Services.Analysis;

/// <summary>
/// Minimal EXIF reader (TIFF structure): IFD0, Exif, GPS, interoperability and thumbnail.
/// Checks bounds on every read and avoids loops between IFDs, because metadata may be tampered with.
/// </summary>
internal static class ExifReader
{
    private static readonly Dictionary<int, string> MainTags = new()
    {
        [0x010E] = L.T("Description"), [0x010F] = L.T("Make"), [0x0110] = L.T("Model"), [0x0112] = L.T("Orientation"),
        [0x011A] = L.T("X resolution"), [0x011B] = L.T("Y resolution"), [0x0128] = L.T("Resolution unit"),
        [0x0131] = "Software", [0x0132] = L.T("Modification date"), [0x013B] = L.T("Artist"), [0x013C] = L.T("Host computer"),
        [0x0213] = L.T("YCbCr positioning"), [0x8298] = "Copyright",
        [0x829A] = L.T("Exposure time"), [0x829D] = L.T("F-number"), [0x8822] = L.T("Exposure program"),
        [0x8827] = "ISO", [0x9000] = L.T("EXIF version"), [0x9003] = L.T("Original date"), [0x9004] = L.T("Digitized date"),
        [0x9010] = L.T("Time zone"), [0x9011] = L.T("Time zone (original)"), [0x9201] = L.T("Shutter speed"),
        [0x9202] = L.T("Aperture"), [0x9204] = L.T("Exposure compensation"), [0x9207] = L.T("Metering mode"),
        [0x9209] = "Flash", [0x920A] = L.T("Focal length"), [0x927C] = "MakerNote", [0x9286] = L.T("User comment"),
        [0x9290] = L.T("Subseconds"), [0xA000] = L.T("FlashPix version"), [0xA001] = L.T("Color space"),
        [0xA002] = L.T("Width (px)"), [0xA003] = L.T("Height (px)"), [0xA402] = L.T("Exposure mode"), [0xA403] = L.T("White balance"),
        [0xA405] = L.T("35 mm equivalent focal length"), [0xA406] = L.T("Scene type"), [0xA420] = L.T("Unique image ID"),
        [0xA430] = L.T("Camera owner"), [0xA431] = L.T("Serial number"), [0xA432] = L.T("Lens (specification)"),
        [0xA433] = L.T("Lens make"), [0xA434] = L.T("Lens model"),
        [0x9C9B] = L.T("Title (Windows)"), [0x9C9C] = L.T("Comment (Windows)"), [0x9C9D] = L.T("Author (Windows)"),
        [0x9C9E] = L.T("Keywords (Windows)"), [0x9C9F] = L.T("Subject (Windows)"),
        [0x0201] = L.T("Thumbnail: offset"), [0x0202] = L.T("Thumbnail: length"), [0x0103] = L.T("Compression"),
        [0x0100] = L.T("Width"), [0x0101] = L.T("Height"), [0x4746] = L.T("Rating"), [0x02BC] = "XMP",
    };

    private static readonly Dictionary<int, string> GpsTags = new()
    {
        [0] = L.T("GPS version"), [1] = L.T("Latitude ref."), [2] = L.T("Latitude"), [3] = L.T("Longitude ref."), [4] = L.T("Longitude"),
        [5] = L.T("Altitude ref."), [6] = L.T("Altitude"), [7] = L.T("GPS time (UTC)"), [12] = L.T("Speed unit"), [13] = L.T("Speed"),
        [16] = L.T("Direction ref."), [17] = L.T("Image direction"), [18] = "Datum", [29] = L.T("GPS date"),
    };

    private sealed class Ctx
    {
        public required byte[] B;
        public required long Start;
        public required long Length;
        public required bool LittleEndian;
        public readonly HashSet<long> Visited = new();
        public readonly List<MetadataEntry> Out = new();
        public readonly List<Finding> Findings = new();
        public readonly Dictionary<int, double[]> Gps = new();
        public readonly Dictionary<int, string> GpsRefs = new();

        public bool In(long rel, long count) => rel >= 0 && count >= 0 && rel + count <= Length;
        public ushort U16(long rel)
        {
            if (!In(rel, 2)) return 0;
            return LittleEndian ? Bytes.LE16(B, Start + rel) : Bytes.BE16(B, Start + rel);
        }

        public uint U32(long rel)
        {
            if (!In(rel, 4)) return 0;
            return LittleEndian ? Bytes.LE32(B, Start + rel) : Bytes.BE32(B, Start + rel);
        }
    }

    /// <summary>Reads a TIFF/EXIF block starting at <paramref name="start"/>.</summary>
    public static void Read(byte[] b, long start, long length, InspectionResult result)
    {
        // Some containers (WebP, PNG eXIf) include the "Exif\0\0" prefix.
        if (Bytes.Matches(b, start, "Exif\0\0"u8)) { start += 6; length -= 6; }
        if (length < 8 || !Bytes.Has(b, start, length))
        {
            result.Findings.Add(new Finding(Severity.Warning, L.T("Incomplete EXIF block"), L.T("The EXIF block is shorter than its header.")));
            return;
        }

        bool le = b[start] == 'I' && b[start + 1] == 'I';
        bool be = b[start] == 'M' && b[start + 1] == 'M';
        if (!le && !be)
        {
            result.Findings.Add(new Finding(Severity.Warning, L.T("Invalid EXIF header"), L.T("It doesn't start with «II» or «MM» (TIFF byte order).")));
            return;
        }

        var ctx = new Ctx { B = b, Start = start, Length = length, LittleEndian = le };
        result.Metadata.Add(new MetadataEntry("EXIF", L.T("Byte order"), le ? "Little-endian (Intel)" : "Big-endian (Motorola)"));
        uint ifd0 = ctx.U32(4);
        long next = ReadIfd(ctx, ifd0, L.T("EXIF · Image"), MainTags, 0);
        if (next > 0) ReadIfd(ctx, next, L.T("EXIF · Thumbnail"), MainTags, 0);

        if (ctx.Gps.TryGetValue(2, out var lat) && ctx.Gps.TryGetValue(4, out var lon) && lat.Length >= 3 && lon.Length >= 3)
        {
            double la = lat[0] + lat[1] / 60 + lat[2] / 3600;
            double lo = lon[0] + lon[1] / 60 + lon[2] / 3600;
            if (ctx.GpsRefs.GetValueOrDefault(1, "N").StartsWith('S')) la = -la;
            if (ctx.GpsRefs.GetValueOrDefault(3, "E").StartsWith('W')) lo = -lo;
            var coords = string.Create(CultureInfo.InvariantCulture, $"{la:F6}, {lo:F6}");
            ctx.Out.Add(new MetadataEntry("EXIF · GPS", L.T("Coordinates (decimal)"), coords));
            ctx.Findings.Add(new Finding(Severity.Warning, L.T("Contains GPS location"),
                L.F($"The image reveals where it was taken: {coords}. Whoever receives it can see that location.")));
        }

        result.Metadata.AddRange(ctx.Out);
        result.Findings.AddRange(ctx.Findings);
    }

    private static long ReadIfd(Ctx ctx, long offset, string group, Dictionary<int, string> names, int depth)
    {
        if (depth > 4 || offset < 8 || !ctx.In(offset, 2) || !ctx.Visited.Add(offset)) return 0;
        int count = ctx.U16(offset);
        if (count > 1000)
        {
            ctx.Findings.Add(new Finding(Severity.Warning, L.T("Anomalous EXIF directory"), L.F($"{group} declares {count} entries.")));
            count = 1000;
        }

        for (int i = 0; i < count; i++)
        {
            long e = offset + 2 + i * 12L;
            if (!ctx.In(e, 12)) break;
            int tag = ctx.U16(e);
            int type = ctx.U16(e + 2);
            long n = ctx.U32(e + 4);
            int unit = type switch { 1 or 2 or 6 or 7 => 1, 3 or 8 => 2, 4 or 9 or 11 => 4, 5 or 10 or 12 => 8, _ => 0 };
            if (unit == 0) continue;
            long size = unit * n;
            long data = size <= 4 ? e + 8 : ctx.U32(e + 8);

            // Punteros a otros directorios
            if (tag is 0x8769 or 0x8825 or 0xA005)
            {
                var (subGroup, subNames) = tag switch
                {
                    0x8769 => (L.T("EXIF · Camera"), MainTags),
                    0x8825 => ("EXIF · GPS", GpsTags),
                    _ => (L.T("EXIF · Interoperability"), MainTags),
                };
                ReadIfd(ctx, ctx.U32(e + 8), subGroup, subNames, depth + 1);
                continue;
            }

            string name = names.TryGetValue(tag, out var known) ? known : L.F($"Tag 0x{tag:X4}");
            if (!ctx.In(data, size))
            {
                ctx.Out.Add(new MetadataEntry(group, name, L.T("(points outside the EXIF block)")));
                ctx.Findings.Add(new Finding(Severity.Warning, L.T("EXIF tag out of range"),
                    L.F($"{group} · {name}: the value points outside the EXIF block (possibly a tampered or damaged file).")));
                continue;
            }

            string value = Format(ctx, tag, type, n, data, size, names == GpsTags);
            ctx.Out.Add(new MetadataEntry(group, name, value));
            if (tag == 0x927C) ctx.Out[^1] = new MetadataEntry(group, name, L.F($"{Bytes.Size(size)} of maker data"));
        }

        return ctx.U32(offset + 2 + count * 12L);
    }

    private static string Format(Ctx ctx, int tag, int type, long n, long rel, long size, bool gps)
    {
        var b = ctx.B;
        long abs = ctx.Start + rel;
        switch (type)
        {
            case 2: // ASCII
                return Bytes.Text(b, abs, size, latin1: false).Trim();
            case 7: // UNDEFINED
                if (tag == 0x9286 && size >= 8) // User comment: 8 bytes of character set + text
                {
                    var charset = Bytes.Ascii(b, abs, 8).TrimEnd('\0');
                    var text = charset.StartsWith("UNICODE")
                        ? Encoding.Unicode.GetString(b, (int)abs + 8, (int)size - 8).TrimEnd('\0')
                        : Bytes.Text(b, abs + 8, size - 8);
                    return text.Trim();
                }
                if (tag is 0x9000 or 0xA000) return Bytes.Ascii(b, abs, (int)Math.Min(size, 4));
                return Readable(b, abs, size);
            case 1 when tag is >= 0x9C9B and <= 0x9C9F: // Windows XP fields: UTF-16
                return Encoding.Unicode.GetString(b, (int)abs, (int)size).TrimEnd('\0');
            case 1 when tag == 0x02BC:
                return Bytes.Text(b, abs, size);
        }

        int shown = (int)Math.Min(n, 16);
        var values = new List<string>(shown);
        var numbers = new List<double>(shown);
        for (int i = 0; i < shown; i++)
        {
            double v = type switch
            {
                1 => b[abs + i],
                6 => (sbyte)b[abs + i],
                3 => ctx.U16(rel + i * 2),
                8 => (short)ctx.U16(rel + i * 2),
                4 => ctx.U32(rel + i * 4),
                9 => (int)ctx.U32(rel + i * 4),
                5 => Ratio(ctx.U32(rel + i * 8), ctx.U32(rel + i * 8 + 4)),
                10 => Ratio((int)ctx.U32(rel + i * 8), (int)ctx.U32(rel + i * 8 + 4)),
                11 => BitConverter.Int32BitsToSingle((int)ctx.U32(rel + i * 4)),
                12 => BitConverter.Int64BitsToDouble((long)ctx.U32(rel + i * 8) << 32 | ctx.U32(rel + i * 8 + 4)),
                _ => 0,
            };
            numbers.Add(v);
            values.Add(v.ToString("0.######", CultureInfo.CurrentCulture));
        }

        if (gps)
        {
            if (tag is 2 or 4) ctx.Gps[tag] = numbers.ToArray();
            if (tag is 1 or 3 or 5) ctx.GpsRefs[tag] = Bytes.Text(b, abs, size);
        }
        if (tag == 0x0112 && numbers.Count == 1 && !gps)
            return numbers[0] switch
            {
                1 => "Normal", 3 => L.T("Rotated 180°"), 6 => L.T("Rotated 90° (clockwise)"), 8 => L.T("Rotated 90° (counterclockwise)"),
                2 => L.T("Mirrored horizontally"), 4 => L.T("Mirrored vertically"), 5 or 7 => L.T("Mirror + rotation"), _ => values[0],
            };

        var joined = string.Join(", ", values);
        return n > shown ? L.F($"{joined}, … ({n} values)") : joined;
    }

    private static double Ratio(double num, double den) => den == 0 ? 0 : num / den;

    /// <summary>Shows binary data as text if readable, or as hex if not.</summary>
    internal static string Readable(byte[] b, long abs, long size)
    {
        var span = b.AsSpan((int)abs, (int)Math.Min(size, 4096));
        if (Bytes.PrintableRatio(span) > 0.9) return Bytes.Text(b, abs, Math.Min(size, 4096)).Trim();
        var hex = Bytes.Hex(b, abs, (int)Math.Min(size, 32));
        return size > 32 ? $"{hex}… ({Bytes.Size(size)})" : hex;
    }
}
