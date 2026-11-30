using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Picatron.Services.Analysis;

namespace Picatron.ViewModels;

/// <summary>Una fila de texto en la ventana de análisis (nombre/valor, con color según gravedad).</summary>
public record InspectorRow(string Name, string Value, string Color = "#E4E6EB", string Icon = "")
{
    public Avalonia.Media.IBrush Brush => Avalonia.Media.Brush.Parse(Color);
}

public record StructureRow(string Offset, string Length, string Type, string Note);

/// <summary>Resultado del análisis de una imagen, ya preparado para mostrarlo.</summary>
public partial class InspectionEntryViewModel : ObservableObject
{
    public InspectionEntryViewModel(ImageItemViewModel item) => Item = item;

    public ImageItemViewModel Item { get; }
    public string Name => Item.Name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusIcon), nameof(StatusColor), nameof(StatusBrush), nameof(IsDone))]
    private InspectionResult? _result;

    public bool IsDone => Result is not null;
    public bool DevMode { get; set; }

    public string StatusIcon => Result switch
    {
        null => "…",
        { Error: not null } => "✖",
        _ when !DevMode => "✓",
        { Worst: Severity.Danger } => "⛔",
        { Worst: Severity.Warning } => "⚠",
        _ => "✓",
    };

    public Avalonia.Media.IBrush StatusBrush => Avalonia.Media.Brush.Parse(StatusColor);

    public string StatusColor => Result switch
    {
        null => "#8A8F99",
        { Error: not null } => "#E08A8A",
        _ when !DevMode => "#6FCF97",
        { Worst: Severity.Danger } => "#FF6B6B",
        { Worst: Severity.Warning } => "#F2C94C",
        _ => "#6FCF97",
    };

    // ── Datos para las pestañas ──

    public List<InspectorRow> HeaderRows { get; private set; } = new();
    public List<StructureRow> StructureRows { get; private set; } = new();
    public List<InspectorRow> MetadataRows { get; private set; } = new();
    public List<InspectorRow> FindingRows { get; private set; } = new();
    public List<InspectorRow> LsbRows { get; private set; } = new();
    public List<InspectorRow> EmbeddedRows { get; private set; } = new();
    public string? Error => Result?.Error;
    public string LsbNote { get; private set; } = string.Empty;
    public string EmbeddedSummary { get; private set; } = string.Empty;
    public string? TrailingHexDump => Result?.TrailingHexDump;
    public bool HasTrailing => Result?.TrailingHexDump is not null;
    public bool HasMetadata => MetadataRows.Count > 0;
    public bool HasNoMetadata => Result is not null && MetadataRows.Count == 0;

    public void Fill(InspectionResult r)
    {
        HeaderRows = r.Header.Select(h => new InspectorRow(h.Name, h.Value)).ToList();
        StructureRows = r.Structure.Select(s => new StructureRow(
            s.Offset < 0 ? "" : $"0x{s.Offset:X}", s.Offset < 0 ? "" : Bytes.Size(s.Length), s.Type, s.Note)).ToList();
        MetadataRows = r.Metadata.Select(m => new InspectorRow($"{m.Group} · {m.Name}", m.Value.Length > 4000 ? m.Value[..4000] + "…" : m.Value)).ToList();
        FindingRows = r.Findings
            .OrderByDescending(f => f.Severity)
            .Select(f => new InspectorRow(f.Title, f.Detail, SeverityColor(f.Severity), SeverityIcon(f.Severity)))
            .ToList();
        if (FindingRows.Count == 0)
            FindingRows.Add(new InspectorRow("Sin hallazgos", "No se encontró nada anómalo en la estructura, los metadatos ni los datos incrustados.", "#6FCF97", "✓"));

        if (r.Lsb is { } lsb)
        {
            LsbNote = lsb.Note;
            var rows = new List<InspectorRow>();
            if (lsb.Applicable)
            {
                rows.Add(new InspectorRow("Imagen analizada", $"{lsb.Width} × {lsb.Height} px"));
                foreach (var (channel, pStart, pFull) in lsb.ChiSquare)
                {
                    var color = pStart > 0.95 ? "#F2C94C" : "#E4E6EB";
                    rows.Add(new InspectorRow($"Chi-cuadrado canal {channel}",
                        string.Create(CultureInfo.CurrentCulture, $"p = {pStart:F3} en el primer 10 %, {pFull:F3} en toda la imagen"), color));
                }
                foreach (var v in lsb.Variants)
                {
                    var parts = new List<string> { $"{v.PrintableRatio:P0} imprimible" };
                    if (v.Signature is { } sig) parts.Add($"empieza como {sig}");
                    if (v.LengthPrefixedText is { } t) parts.Add($"mensaje: «{t}»");
                    if (v.Strings.Count > 0) parts.Add("texto: " + string.Join(" · ", v.Strings.Select(s => $"«{s}»")));
                    bool alarm = v.Signature is not null || v.LengthPrefixedText is not null;
                    rows.Add(new InspectorRow($"LSB {v.Name}", string.Join("; ", parts), alarm ? "#FF6B6B" : "#E4E6EB"));
                }
            }
            LsbRows = rows;
        }
        else
        {
            LsbNote = "Activa el modo dev para buscar mensajes en los bits bajos.";
        }

        EmbeddedRows = r.Embedded.Select(h => new InspectorRow(
            h.Offset < 0 ? "" : $"0x{h.Offset:X}",
            h.Kind + (h.Offset < 0 ? "" : h.AfterEnd ? " · después del final" : " · dentro de la imagen"),
            SeverityColor(h.Severity), SeverityIcon(h.Severity))).ToList();
        EmbeddedSummary = r.EndOfImage < 0
            ? "No se pudo determinar dónde termina la imagen."
            : r.TrailingBytes > 0
                ? $"La imagen termina en 0x{r.EndOfImage:X}; quedan {Bytes.Size(r.TrailingBytes)} después (entropía {r.TrailingEntropy:F2} bits/byte)."
                : $"La imagen termina en 0x{r.EndOfImage:X}, justo al final del archivo: no hay datos añadidos.";
        if (EmbeddedRows.Count == 0)
            EmbeddedRows.Add(new InspectorRow("", "No se encontraron firmas de ejecutables, comprimidos, documentos ni scripts.", "#6FCF97", "✓"));

        Result = r;
        OnPropertyChanged(string.Empty); // refresca todas las pestañas
    }

    private static string SeverityColor(Severity s) => s switch
    {
        Severity.Danger => "#FF6B6B", Severity.Warning => "#F2C94C", _ => "#9BB4D6",
    };

    private static string SeverityIcon(Severity s) => s switch
    {
        Severity.Danger => "⛔", Severity.Warning => "⚠", _ => "ℹ",
    };
}

/// <summary>Ventana de análisis: lista de imágenes analizadas y el detalle de la seleccionada.</summary>
public partial class InspectorViewModel : ObservableObject
{
    private CancellationTokenSource? _cts;
    private List<ImageItemViewModel> _items = new();

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private bool _devMode;
    [ObservableProperty] private ObservableCollection<InspectionEntryViewModel> _entries = new();
    [ObservableProperty] private InspectionEntryViewModel? _selectedEntry;
    [ObservableProperty] private string _progress = string.Empty;

    public string Title => _items.Count == 1 ? $"Análisis de «{_items[0].Name}»" : $"Análisis de {_items.Count} imágenes";

    public void Start(IReadOnlyList<ImageItemViewModel> items, bool devMode)
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _items = items.ToList();
        DevMode = devMode;
        Entries = new ObservableCollection<InspectionEntryViewModel>(_items.Select(i => new InspectionEntryViewModel(i) { DevMode = devMode }));
        SelectedEntry = Entries.FirstOrDefault();
        OnPropertyChanged(nameof(Title));
        IsOpen = true;
        _ = RunAsync(Entries.ToList(), devMode, ct);
    }

    /// <summary>Al cambiar el modo dev con la ventana abierta, se repite el análisis (el LSB solo se calcula en modo dev).</summary>
    public void Rerun(bool devMode)
    {
        if (IsOpen) Start(_items, devMode);
    }

    private async Task RunAsync(List<InspectionEntryViewModel> entries, bool devMode, CancellationToken ct)
    {
        int done = 0, flagged = 0;
        foreach (var entry in entries)
        {
            if (ct.IsCancellationRequested) return;
            Progress = $"Analizando {done + 1} de {entries.Count}…";
            InspectionResult result;
            try
            {
                result = await Task.Run(() => ImageInspector.Inspect(entry.Item.Path, devMode, ct), ct);
            }
            catch (OperationCanceledException) { return; }
            if (ct.IsCancellationRequested) return;
            await Dispatcher.UIThread.InvokeAsync(() => entry.Fill(result));
            done++;
            if (result.Worst >= Severity.Warning) flagged++;
        }
        Progress = devMode
            ? $"{done} analizadas · {flagged} con hallazgos"
            : $"{done} analizadas";
    }

    [RelayCommand]
    private void Close()
    {
        _cts?.Cancel();
        IsOpen = false;
        Entries = new ObservableCollection<InspectionEntryViewModel>();
        SelectedEntry = null;
    }
}
