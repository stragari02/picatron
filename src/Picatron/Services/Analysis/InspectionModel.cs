namespace Picatron.Services.Analysis;

public enum Severity { Info, Warning, Danger }

/// <summary>Something notable found while analyzing the image.</summary>
public record Finding(Severity Severity, string Title, string Detail);

/// <summary>Format header field (dimensions, color depth…).</summary>
public record HeaderField(string Name, string Value);

/// <summary>File block: PNG chunk, JPEG segment, GIF block…</summary>
public record StructureEntry(long Offset, long Length, string Type, string Note);

/// <summary>Metadata item (EXIF, PNG text, comment, XMP…).</summary>
public record MetadataEntry(string Group, string Name, string Value);

/// <summary>Signature of another file type found inside the image.</summary>
public record EmbeddedHit(long Offset, string Kind, bool AfterEnd, Severity Severity);

/// <summary>Result of extracting the least significant bits with a channel combination.</summary>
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
    public string Format { get; set; } = L.T("Unknown");
    public string ExtensionFormat { get; set; } = string.Empty;
    public long FileSize { get; set; }

    /// <summary>Byte where the image ends according to its format (-1 if it couldn't be determined).</summary>
    public long EndOfImage { get; set; } = -1;

    public long TrailingBytes => EndOfImage >= 0 && EndOfImage < FileSize ? FileSize - EndOfImage : 0;
    public string? TrailingHexDump { get; set; }
    public double TrailingEntropy { get; set; }

    /// <summary>Lossy format (JPEG, lossy WebP): pixel LSB analysis doesn't apply.</summary>
    public bool IsLossy { get; set; }

    public List<HeaderField> Header { get; } = new();
    public List<StructureEntry> Structure { get; } = new();
    public List<MetadataEntry> Metadata { get; } = new();
    public List<Finding> Findings { get; } = new();
    public List<EmbeddedHit> Embedded { get; } = new();
    public LsbReport? Lsb { get; set; }
    public DctReport? Dct { get; set; }
    public string? Error { get; set; }

    /// <summary>SHA-256 fingerprint of the file (for reports and to look it up in other tools).</summary>
    public string Sha256 { get; set; } = string.Empty;

    /// <summary>Readable strings inside the file (like the «strings» command): position and content.</summary>
    public List<(long Offset, string Text, string Encoding)> Strings { get; } = new();

    /// <summary>Entropy (0–8 bits/byte) of each slice of the file, from start to end.</summary>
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
