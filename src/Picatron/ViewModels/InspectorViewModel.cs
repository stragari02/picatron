using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Picatron.Services.Analysis;

namespace Picatron.ViewModels;

/// <summary>A text row in the analysis window (name/value, colored by severity).</summary>
public record InspectorRow(string Name, string Value, string Color = "#E4E6EB", string Icon = "")
{
    public Avalonia.Media.IBrush Brush => Avalonia.Media.Brush.Parse(Color);
}

public record StructureRow(string Offset, string Length, string Type, string Note);

/// <summary>Result of analyzing an image, ready to display.</summary>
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

    // ── Data for the tabs ──

    public List<InspectorRow> HeaderRows { get; private set; } = new();
    public List<StructureRow> StructureRows { get; private set; } = new();
    public List<InspectorRow> MetadataRows { get; private set; } = new();
    public List<InspectorRow> FindingRows { get; private set; } = new();
    public List<InspectorRow> LsbRows { get; private set; } = new();
    public List<InspectorRow> EmbeddedRows { get; private set; } = new();
    public string? Error => Result?.Error;
    public string LsbNote { get; private set; } = string.Empty;
    public string EmbeddedSummary { get; private set; } = string.Empty;
    public List<InspectorRow> StringRows { get; private set; } = new();
    public double[]? EntropyValues => Result?.EntropyMap;
    public double? EndFraction => Result is { EndOfImage: > 0, FileSize: > 0 } r ? (double)r.EndOfImage / r.FileSize : null;
    public string EntropySummary { get; private set; } = string.Empty;
    public string? TrailingHexDump => Result?.TrailingHexDump;
    public bool HasTrailing => Result?.TrailingHexDump is not null;
    public bool HasMetadata => MetadataRows.Count > 0;
    public bool HasNoMetadata => Result is not null && MetadataRows.Count == 0;

    public void Fill(InspectionResult r)
    {
        HeaderRows = r.Header.Select(h => new InspectorRow(h.Name, h.Value)).ToList();
        if (r.Sha256.Length > 0) HeaderRows.Add(new InspectorRow("SHA-256", r.Sha256));
        StructureRows = r.Structure.Select(s => new StructureRow(
            s.Offset < 0 ? "" : $"0x{s.Offset:X}", s.Offset < 0 ? "" : Bytes.Size(s.Length), s.Type, s.Note)).ToList();
        MetadataRows = r.Metadata.Select(m => new InspectorRow($"{m.Group} · {m.Name}", m.Value.Length > 4000 ? m.Value[..4000] + "…" : m.Value)).ToList();
        FindingRows = r.Findings
            .OrderByDescending(f => f.Severity)
            .Select(f => new InspectorRow(f.Title, f.Detail, SeverityColor(f.Severity), SeverityIcon(f.Severity)))
            .ToList();
        if (FindingRows.Count == 0)
            FindingRows.Add(new InspectorRow(L.T("No findings"), L.T("Nothing anomalous was found in the structure, the metadata or the embedded data."), "#6FCF97", "✓"));

        if (r.Lsb is { } lsb)
        {
            LsbNote = lsb.Note;
            var rows = new List<InspectorRow>();
            if (lsb.Applicable)
            {
                rows.Add(new InspectorRow(L.T("Analyzed image"), $"{lsb.Width} × {lsb.Height} px"));
                foreach (var (channel, pStart, pFull) in lsb.ChiSquare)
                {
                    var color = pStart > 0.95 ? "#F2C94C" : "#E4E6EB";
                    rows.Add(new InspectorRow(L.F($"Chi-square channel {channel}"),
                        L.F($"p = {pStart:F3} in the first 10 %, {pFull:F3} across the whole image"), color));
                }
                foreach (var v in lsb.Variants)
                {
                    var parts = new List<string> { L.F($"{v.PrintableRatio:P0} printable") };
                    if (v.Signature is { } sig) parts.Add(L.F($"starts like {sig}"));
                    if (v.LengthPrefixedText is { } t) parts.Add(L.F($"message: «{t}»"));
                    if (v.Strings.Count > 0) parts.Add(L.T("text: ") + string.Join(" · ", v.Strings.Select(s => $"«{s}»")));
                    bool alarm = v.Signature is not null || v.LengthPrefixedText is not null;
                    rows.Add(new InspectorRow($"LSB {v.Name}", string.Join("; ", parts), alarm ? "#FF6B6B" : "#E4E6EB"));
                }
            }
            LsbRows = rows;
        }
        else
        {
            LsbNote = L.T("Turn on dev mode to look for messages in the low bits.");
        }

        if (r.Dct is { } dct)
        {
            LsbRows.Add(new InspectorRow(L.T("DCT coefficients (JPEG)"), dct.Note));
            if (dct.Applicable)
            {
                LsbRows.Add(new InspectorRow(L.T("JSteg chi-square"),
                    L.F($"p = {dct.JstegP:F3}  (close to 1 = evened-out pairs, sign of JSteg)"),
                    dct.JstegP > 0.95 ? "#F2C94C" : "#E4E6EB"));
                var h = dct.Histogram;
                long one = h.GetValueOrDefault(1) + h.GetValueOrDefault(-1), two = h.GetValueOrDefault(2) + h.GetValueOrDefault(-2);
                LsbRows.Add(new InspectorRow(L.T("AC histogram (±1 to ±5)"),
                    string.Join("  ·  ", Enumerable.Range(1, 5).Select(v => $"±{v}: {h.GetValueOrDefault(v) + h.GetValueOrDefault(-v):N0}")) +
                    (two > 0 ? L.F($"   (±1/±2 = {(double)one / two:F2}; F5 tends to raise this ratio)") : "")));
            }
        }

        StringRows = r.Strings.Select(s => new InspectorRow($"0x{s.Offset:X}  {s.Encoding}", s.Text)).ToList();
        if (r.EntropyMap.Length > 0)
        {
            double avg = r.EntropyMap.Average(), high = r.EntropyMap.Count(e => e > 7.5) * 100.0 / r.EntropyMap.Length;
            EntropySummary = L.F($"Mean {avg:F2} bits/byte · {high:F0} % of the file above 7.5 (compressed or encrypted). ") +
                             (EndFraction is { } f ? L.F($"The yellow line marks the end of the image ({f:P0} of the file).") : "");
        }

        EmbeddedRows = r.Embedded.Select(h => new InspectorRow(
            h.Offset < 0 ? "" : $"0x{h.Offset:X}",
            h.Kind + EmbeddedWhere(h.Offset, h.AfterEnd),
            SeverityColor(h.Severity), SeverityIcon(h.Severity))).ToList();
        if (r.EndOfImage < 0)
            EmbeddedSummary = L.T("Couldn't determine where the image ends.");
        else if (r.TrailingBytes > 0)
            EmbeddedSummary = L.F($"The image ends at 0x{r.EndOfImage:X}; {Bytes.Size(r.TrailingBytes)} remain after it (entropy {r.TrailingEntropy:F2} bits/byte).");
        else
            EmbeddedSummary = L.F($"The image ends at 0x{r.EndOfImage:X}, right at the end of the file: no appended data.");
        if (EmbeddedRows.Count == 0)
            EmbeddedRows.Add(new InspectorRow("", L.T("No signatures of executables, archives, documents or scripts were found."), "#6FCF97", "✓"));

        Result = r;
        OnPropertyChanged(string.Empty); // refreshes all the tabs
    }

    private static string EmbeddedWhere(long offset, bool afterEnd)
    {
        if (offset < 0) return "";
        return afterEnd ? L.T(" · after the end") : L.T(" · inside the image");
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

/// <summary>Analysis window: list of analyzed images and the details of the selected one.</summary>
public partial class InspectorViewModel : ObservableObject
{
    private CancellationTokenSource? _cts;
    private List<ImageItemViewModel> _items = new();

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private bool _devMode;
    [ObservableProperty] private ObservableCollection<InspectionEntryViewModel> _entries = new();
    [ObservableProperty] private InspectionEntryViewModel? _selectedEntry;
    [ObservableProperty] private string _progress = string.Empty;

    public string Title => _items.Count == 1 ? L.F($"Analysis of «{_items[0].Name}»") : L.F($"Analysis of {_items.Count} images");

    public void Start(IReadOnlyList<ImageItemViewModel> items, bool devMode)
    {
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        _items = items.ToList();
        DevMode = devMode;
        Entries = new ObservableCollection<InspectionEntryViewModel>(_items.Select(i => new InspectionEntryViewModel(i) { DevMode = devMode }));
        SelectedEntry = Entries.FirstOrDefault();
        OnPropertyChanged(nameof(Title));
        IsOpen = true;
        _ = RunAndDisposeAsync(Entries.ToList(), devMode, cts);
    }

    /// <summary>The analysis owns its CancellationTokenSource: it disposes it when done (or cancelled).</summary>
    private async Task RunAndDisposeAsync(List<InspectionEntryViewModel> entries, bool devMode, CancellationTokenSource cts)
    {
        try { await RunAsync(entries, devMode, cts.Token); }
        finally
        {
            // It returns to the UI thread after every await, so it doesn't race with Start/Close.
            if (_cts == cts) _cts = null;
            cts.Dispose();
        }
    }

    /// <summary>When dev mode changes with the window open, the analysis is repeated (LSB is only computed in dev mode).</summary>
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
            Progress = L.F($"Analyzing {done + 1} of {entries.Count}…");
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
            ? L.F($"{done} analyzed · {flagged} with findings")
            : L.F($"{done} analyzed");
    }

    /// <summary>Set by the main window: folder picker.</summary>
    public Func<string, Task<string?>>? PickFolder { get; set; }

    /// <summary>Saves the analysis as an HTML report (to read) and JSON (for other tools).</summary>
    [RelayCommand]
    private async Task ExportReport()
    {
        var done = Entries.Where(e => e.Result is not null).ToList();
        if (done.Count == 0 || PickFolder is null) return;
        if (await PickFolder(L.T("Folder for the report")) is not { } folder) return;
        var stamp = DateTime.Now.ToString("yyyy-MM-dd HHmmss");
        var baseName = Path.Combine(folder, L.F($"Picatron - analysis {stamp}"));
        await Task.Run(() =>
        {
            var json = done.Select(e => e.Result!).Select(r => new
            {
                r.Path, r.Format, r.FileSize, r.Sha256, r.EndOfImage, r.TrailingBytes,
                Header = r.Header.Select(h => new { h.Name, h.Value }),
                Metadata = r.Metadata.Select(m => new { m.Group, m.Name, m.Value }),
                Findings = r.Findings.Select(f => new { Severity = f.Severity.ToString(), f.Title, f.Detail }),
                Embedded = r.Embedded.Select(h => new { h.Offset, h.Kind, h.AfterEnd }),
                Lsb = r.Lsb is { } l ? new { l.Applicable, l.Note, ChiSquare = l.ChiSquare.Select(c => new { c.Channel, c.PStart, c.PFull }), Variants = l.Variants } : null,
                Dct = r.Dct is { } d ? new { d.Applicable, d.Note, d.Blocks, d.JstegP } : null,
                r.Error,
            });
            File.WriteAllText(baseName + ".json", System.Text.Json.JsonSerializer.Serialize(json, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));

            static string E(string s) => System.Net.WebUtility.HtmlEncode(s);
            var html = new System.Text.StringBuilder();
            html.Append(L.T("<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><title>Image analysis · Picatron</title>"))
                .Append("<style>body{font-family:system-ui,sans-serif;max-width:1000px;margin:2rem auto;padding:0 1rem;color:#1d1f24}")
                .Append("h2{margin-top:2.5rem;border-bottom:1px solid #ddd;padding-bottom:.3rem}table{border-collapse:collapse;width:100%}")
                .Append("td{border-bottom:1px solid #eee;padding:.3rem .5rem;vertical-align:top}td:first-child{color:#666;width:30%}")
                .Append(".Danger{color:#b00020;font-weight:600}.Warning{color:#a66b00;font-weight:600}.Info{color:#2c5d8a}code{word-break:break-all}</style>")
                .Append(L.F($"<h1>Analysis of {done.Count} image(s)</h1><p>Generated by Picatron on {DateTime.Now:f}.</p>"));
            foreach (var r in done.Select(e => e.Result!))
            {
                html.Append($"<h2>{E(Path.GetFileName(r.Path))}</h2><p><code>{E(r.Path)}</code><br>SHA-256: <code>{r.Sha256}</code></p>");
                html.Append(L.T("<h3>Findings</h3><ul>"));
                if (r.Findings.Count == 0) html.Append(L.T("<li>None.</li>"));
                foreach (var f in r.Findings.OrderByDescending(f => f.Severity))
                    html.Append($"<li><span class=\"{f.Severity}\">{E(f.Title)}</span>: {E(f.Detail)}</li>");
                html.Append(L.T("</ul><h3>Header</h3><table>"));
                foreach (var h in r.Header) html.Append($"<tr><td>{E(h.Name)}</td><td>{E(h.Value)}</td></tr>");
                html.Append("</table>");
                if (r.Metadata.Count > 0)
                {
                    html.Append(L.T("<h3>Metadata</h3><table>"));
                    foreach (var m in r.Metadata) html.Append($"<tr><td>{E(m.Group)} · {E(m.Name)}</td><td>{E(m.Value.Length > 2000 ? m.Value[..2000] + "…" : m.Value)}</td></tr>");
                    html.Append("</table>");
                }
            }
            html.Append("</html>");
            File.WriteAllText(baseName + ".html", html.ToString());
        });
        Progress = L.F($"Report saved: {baseName}.html and .json");
    }

    [RelayCommand]
    private void Close()
    {
        _cts?.Cancel();
        _cts = null;
        IsOpen = false;
        Entries = new ObservableCollection<InspectionEntryViewModel>();
        SelectedEntry = null;
    }
}
