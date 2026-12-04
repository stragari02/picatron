using System.Globalization;
using System.Text;

namespace Picatron.Services.Analysis;

/// <summary>
/// Lector EXIF mínimo (estructura TIFF): IFD0, Exif, GPS, interoperabilidad y miniatura.
/// Comprueba límites en cada lectura y evita bucles entre IFD, porque los metadatos pueden estar manipulados.
/// </summary>
internal static class ExifReader
{
    private static readonly Dictionary<int, string> MainTags = new()
    {
        [0x010E] = "Descripción", [0x010F] = "Fabricante", [0x0110] = "Modelo", [0x0112] = "Orientación",
        [0x011A] = "Resolución X", [0x011B] = "Resolución Y", [0x0128] = "Unidad de resolución",
        [0x0131] = "Software", [0x0132] = "Fecha de modificación", [0x013B] = "Artista", [0x013C] = "Equipo",
        [0x0213] = "Posición YCbCr", [0x8298] = "Copyright",
        [0x829A] = "Tiempo de exposición", [0x829D] = "Número f", [0x8822] = "Programa de exposición",
        [0x8827] = "ISO", [0x9000] = "Versión EXIF", [0x9003] = "Fecha original", [0x9004] = "Fecha de digitalización",
        [0x9010] = "Zona horaria", [0x9011] = "Zona horaria (original)", [0x9201] = "Velocidad de obturación",
        [0x9202] = "Apertura", [0x9204] = "Compensación de exposición", [0x9207] = "Modo de medición",
        [0x9209] = "Flash", [0x920A] = "Distancia focal", [0x927C] = "MakerNote", [0x9286] = "Comentario de usuario",
        [0x9290] = "Subsegundos", [0xA000] = "Versión FlashPix", [0xA001] = "Espacio de color",
        [0xA002] = "Ancho (px)", [0xA003] = "Alto (px)", [0xA402] = "Modo de exposición", [0xA403] = "Balance de blancos",
        [0xA405] = "Focal equivalente 35 mm", [0xA406] = "Tipo de escena", [0xA420] = "ID único de imagen",
        [0xA430] = "Propietario de la cámara", [0xA431] = "Número de serie", [0xA432] = "Objetivo (especificación)",
        [0xA433] = "Fabricante del objetivo", [0xA434] = "Modelo del objetivo",
        [0x9C9B] = "Título (Windows)", [0x9C9C] = "Comentario (Windows)", [0x9C9D] = "Autor (Windows)",
        [0x9C9E] = "Palabras clave (Windows)", [0x9C9F] = "Asunto (Windows)",
        [0x0201] = "Miniatura: offset", [0x0202] = "Miniatura: longitud", [0x0103] = "Compresión",
        [0x0100] = "Ancho", [0x0101] = "Alto", [0x4746] = "Valoración", [0x02BC] = "XMP",
    };

    private static readonly Dictionary<int, string> GpsTags = new()
    {
        [0] = "Versión GPS", [1] = "Ref. latitud", [2] = "Latitud", [3] = "Ref. longitud", [4] = "Longitud",
        [5] = "Ref. altitud", [6] = "Altitud", [7] = "Hora GPS (UTC)", [12] = "Unidad de velocidad", [13] = "Velocidad",
        [16] = "Ref. dirección", [17] = "Dirección de la imagen", [18] = "Datum", [29] = "Fecha GPS",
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

    /// <summary>Lee un bloque TIFF/EXIF que empieza en <paramref name="start"/>.</summary>
    public static void Read(byte[] b, long start, long length, InspectionResult result)
    {
        // Algunos contenedores (WebP, PNG eXIf) incluyen el prefijo "Exif\0\0".
        if (Bytes.Matches(b, start, "Exif\0\0"u8)) { start += 6; length -= 6; }
        if (length < 8 || !Bytes.Has(b, start, length))
        {
            result.Findings.Add(new Finding(Severity.Warning, "Bloque EXIF incompleto", "El bloque EXIF es más corto que su cabecera."));
            return;
        }

        bool le = b[start] == 'I' && b[start + 1] == 'I';
        bool be = b[start] == 'M' && b[start + 1] == 'M';
        if (!le && !be)
        {
            result.Findings.Add(new Finding(Severity.Warning, "Cabecera EXIF inválida", "No empieza por «II» ni «MM» (orden de bytes TIFF)."));
            return;
        }

        var ctx = new Ctx { B = b, Start = start, Length = length, LittleEndian = le };
        result.Metadata.Add(new MetadataEntry("EXIF", "Orden de bytes", le ? "Little-endian (Intel)" : "Big-endian (Motorola)"));
        uint ifd0 = ctx.U32(4);
        long next = ReadIfd(ctx, ifd0, "EXIF · Imagen", MainTags, 0);
        if (next > 0) ReadIfd(ctx, next, "EXIF · Miniatura", MainTags, 0);

        if (ctx.Gps.TryGetValue(2, out var lat) && ctx.Gps.TryGetValue(4, out var lon) && lat.Length >= 3 && lon.Length >= 3)
        {
            double la = lat[0] + lat[1] / 60 + lat[2] / 3600;
            double lo = lon[0] + lon[1] / 60 + lon[2] / 3600;
            if (ctx.GpsRefs.GetValueOrDefault(1, "N").StartsWith('S')) la = -la;
            if (ctx.GpsRefs.GetValueOrDefault(3, "E").StartsWith('W')) lo = -lo;
            var coords = string.Create(CultureInfo.InvariantCulture, $"{la:F6}, {lo:F6}");
            ctx.Out.Add(new MetadataEntry("EXIF · GPS", "Coordenadas (decimal)", coords));
            ctx.Findings.Add(new Finding(Severity.Warning, "Contiene ubicación GPS",
                $"La imagen revela dónde se tomó: {coords}. Quien la reciba puede ver esa ubicación."));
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
            ctx.Findings.Add(new Finding(Severity.Warning, "Directorio EXIF anómalo", $"{group} declara {count} entradas."));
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
                    0x8769 => ("EXIF · Cámara", MainTags),
                    0x8825 => ("EXIF · GPS", GpsTags),
                    _ => ("EXIF · Interoperabilidad", MainTags),
                };
                ReadIfd(ctx, ctx.U32(e + 8), subGroup, subNames, depth + 1);
                continue;
            }

            string name = names.TryGetValue(tag, out var known) ? known : $"Etiqueta 0x{tag:X4}";
            if (!ctx.In(data, size))
            {
                ctx.Out.Add(new MetadataEntry(group, name, "(apunta fuera del bloque EXIF)"));
                ctx.Findings.Add(new Finding(Severity.Warning, "Etiqueta EXIF fuera de rango",
                    $"{group} · {name}: el valor apunta fuera del bloque EXIF (posible archivo manipulado o dañado)."));
                continue;
            }

            string value = Format(ctx, tag, type, n, data, size, names == GpsTags);
            ctx.Out.Add(new MetadataEntry(group, name, value));
            if (tag == 0x927C) ctx.Out[^1] = new MetadataEntry(group, name, $"{Bytes.Size(size)} de datos del fabricante");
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
                if (tag == 0x9286 && size >= 8) // Comentario de usuario: 8 bytes de juego de caracteres + texto
                {
                    var charset = Bytes.Ascii(b, abs, 8).TrimEnd('\0');
                    var text = charset.StartsWith("UNICODE")
                        ? Encoding.Unicode.GetString(b, (int)abs + 8, (int)size - 8).TrimEnd('\0')
                        : Bytes.Text(b, abs + 8, size - 8);
                    return text.Trim();
                }
                if (tag is 0x9000 or 0xA000) return Bytes.Ascii(b, abs, (int)Math.Min(size, 4));
                return Readable(b, abs, size);
            case 1 when tag is >= 0x9C9B and <= 0x9C9F: // Campos XP de Windows: UTF-16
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
                1 => "Normal", 3 => "Girada 180°", 6 => "Girada 90° (horario)", 8 => "Girada 90° (antihorario)",
                2 => "Espejo horizontal", 4 => "Espejo vertical", 5 or 7 => "Espejo + giro", _ => values[0],
            };

        var joined = string.Join(", ", values);
        return n > shown ? $"{joined}, … ({n} valores)" : joined;
    }

    private static double Ratio(double num, double den) => den == 0 ? 0 : num / den;

    /// <summary>Muestra datos binarios como texto si son legibles, o como hexadecimal si no.</summary>
    internal static string Readable(byte[] b, long abs, long size)
    {
        var span = b.AsSpan((int)abs, (int)Math.Min(size, 4096));
        if (Bytes.PrintableRatio(span) > 0.9) return Bytes.Text(b, abs, Math.Min(size, 4096)).Trim();
        var hex = Bytes.Hex(b, abs, (int)Math.Min(size, 32));
        return size > 32 ? $"{hex}… ({Bytes.Size(size)})" : hex;
    }
}
