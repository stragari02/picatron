namespace Picatron.Services.Analysis;

public enum Severity { Info, Warning, Danger }

/// <summary>Algo llamativo encontrado al analizar la imagen.</summary>
public record Finding(Severity Severity, string Title, string Detail);

/// <summary>Campo de la cabecera del formato (dimensiones, profundidad de color…).</summary>
public record HeaderField(string Name, string Value);

/// <summary>Bloque del archivo: chunk de PNG, segmento de JPEG, bloque de GIF…</summary>
public record StructureEntry(long Offset, long Length, string Type, string Note);

/// <summary>Dato de metadatos (EXIF, texto PNG, comentario, XMP…).</summary>
public record MetadataEntry(string Group, string Name, string Value);

/// <summary>Firma de otro tipo de archivo encontrada dentro de la imagen.</summary>
public record EmbeddedHit(long Offset, string Kind, bool AfterEnd, Severity Severity);

/// <summary>Resultado de extraer los bits menos significativos con una combinación de canales.</summary>
public record LsbVariant(string Name, double PrintableRatio, string? Signature, string? LengthPrefixedText, IReadOnlyList<string> Strings);

public record LsbReport(
    bool Applicable,
    string Note,
    int Width,
    int Height,
    IReadOnlyList<(string Channel, double PStart, double PFull)> ChiSquare,
    IReadOnlyList<LsbVariant> Variants);

public sealed class InspectionResult
{
    public required string Path { get; init; }
    public string Format { get; set; } = "Desconocido";
    public string ExtensionFormat { get; set; } = string.Empty;
    public long FileSize { get; set; }

    /// <summary>Byte donde termina la imagen según su formato (-1 si no se pudo determinar).</summary>
    public long EndOfImage { get; set; } = -1;

    public long TrailingBytes => EndOfImage >= 0 && EndOfImage < FileSize ? FileSize - EndOfImage : 0;
    public string? TrailingHexDump { get; set; }
    public double TrailingEntropy { get; set; }

    /// <summary>Formato con pérdida (JPEG, WebP con pérdida): el análisis LSB de píxeles no aplica.</summary>
    public bool IsLossy { get; set; }

    public List<HeaderField> Header { get; } = new();
    public List<StructureEntry> Structure { get; } = new();
    public List<MetadataEntry> Metadata { get; } = new();
    public List<Finding> Findings { get; } = new();
    public List<EmbeddedHit> Embedded { get; } = new();
    public LsbReport? Lsb { get; set; }
    public DctReport? Dct { get; set; }
    public string? Error { get; set; }

    /// <summary>Huella SHA-256 del archivo (para informes y para buscarlo en otras herramientas).</summary>
    public string Sha256 { get; set; } = string.Empty;

    /// <summary>Textos legibles dentro del archivo (como el comando «strings»): posición y contenido.</summary>
    public List<(long Offset, string Text, string Encoding)> Strings { get; } = new();

    /// <summary>Entropía (0–8 bits/byte) de cada tramo del archivo, de principio a fin.</summary>
    public double[] EntropyMap { get; set; } = [];

    public Severity Worst => Findings.Count == 0 ? Severity.Info : Findings.Max(f => f.Severity);

    internal const int MaxStructureEntries = 400;
    internal int StructureOverflow;

    internal void AddStructure(long offset, long length, string type, string note = "")
    {
        if (Structure.Count < MaxStructureEntries) Structure.Add(new StructureEntry(offset, length, type, note));
        else StructureOverflow++;
    }
}
