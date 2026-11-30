using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Picatron.Services;
using Picatron.Services.Analysis;

namespace Picatron.ViewModels;

// Visor: presentación, panel EXIF y comparación de dos imágenes.
public partial class MainWindowViewModel
{
    // ── Presentación ──

    private DispatcherTimer? _slideshow;

    [ObservableProperty] private bool _isSlideshow;

    partial void OnIsSlideshowChanged(bool value)
    {
        _slideshow?.Stop();
        if (!value) return;
        _slideshow = new DispatcherTimer { Interval = TimeSpan.FromSeconds(Math.Clamp(Settings.SlideshowSeconds, 1, 60)) };
        _slideshow.Tick += async (_, _) =>
        {
            if (!IsViewerOpen) { IsSlideshow = false; return; }
            await Next();
        };
        _slideshow.Start();
    }

    [RelayCommand]
    private async Task StartSlideshow()
    {
        if (!IsViewerOpen)
        {
            var first = SelectedItems.FirstOrDefault() ?? Current ?? Images.FirstOrDefault();
            if (first is null) return;
            await Open(first);
        }
        IsSlideshow = true;
    }

    [RelayCommand]
    private void ToggleSlideshow() => IsSlideshow = !IsSlideshow;

    [RelayCommand]
    private void PlaySelected()
    {
        if (Selected is not { } item) return;
        IsSlideshow = false;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(item.Path) { UseShellExecute = true }); }
        catch (Exception ex) { Status = $"No se pudo abrir el vídeo: {ex.Message}"; }
    }

    // ── Panel de información EXIF del visor ──

    [ObservableProperty] private bool _isViewerInfoOpen;
    [ObservableProperty] private List<InspectorRow> _viewerInfoRows = new();

    partial void OnIsViewerInfoOpenChanged(bool value)
    {
        if (value) _ = LoadViewerInfoAsync(Selected);
    }

    [RelayCommand]
    private void ToggleViewerInfo() => IsViewerInfoOpen = !IsViewerInfoOpen;

    private static readonly string[] InfoTags =
    [
        "Fabricante", "Modelo", "Modelo del objetivo", "Fecha original", "Tiempo de exposición", "Número f", "ISO",
        "Distancia focal", "Flash", "Software", "Artista", "Copyright", "Descripción", "Coordenadas (decimal)", "Comentario (COM)",
    ];

    private async Task LoadViewerInfoAsync(ImageItemViewModel? item)
    {
        if (item is null) { ViewerInfoRows = new(); return; }
        var r = await Task.Run(() => ImageInspector.Inspect(item.Path, devMode: false));
        if (Selected != item) return;
        var rows = new List<InspectorRow>
        {
            new("Archivo", item.Name),
            new("Carpeta", item.Folder),
            new("Tamaño", item.SizeText),
        };
        if (ThumbnailLoader.ReadSize(item.Path) is { } size) rows.Add(new("Dimensiones", $"{size.Width} × {size.Height} px"));
        rows.Add(new("Formato", r.Format));
        rows.Add(new("Modificada", item.Modified.ToString("g")));
        foreach (var tag in InfoTags)
            if (r.Metadata.FirstOrDefault(m => m.Name == tag) is { } m && !string.IsNullOrWhiteSpace(m.Value))
                rows.Add(new(tag == "Coordenadas (decimal)" ? "Ubicación GPS" : tag, Pretty(tag, m.Value)));
        if (rows.Count == 6) rows.Add(new("EXIF", "Esta imagen no tiene datos de cámara."));
        ViewerInfoRows = rows;
    }

    /// <summary>Valores EXIF en forma legible: 1/613 s, f/1.89, 5.89 mm, fecha local…</summary>
    private static string Pretty(string tag, string value)
    {
        double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out var n);
        return tag switch
        {
            "Tiempo de exposición" when n is > 0 and < 1 => $"1/{Math.Round(1 / n)} s",
            "Tiempo de exposición" when n >= 1 => $"{n:0.#} s",
            "Número f" when n > 0 => $"f/{n:0.##}",
            "Distancia focal" when n > 0 => $"{n:0.##} mm",
            "Flash" when n >= 0 => ((int)n & 1) == 1 ? "Disparó" : "No disparó",
            "Fecha original" when DateTime.TryParseExact(value, "yyyy:MM:dd HH:mm:ss", null, System.Globalization.DateTimeStyles.None, out var d) => d.ToString("f"),
            _ => value.Length > 200 ? value[..200] + "…" : value,
        };
    }

    partial void OnSelectedChanged(ImageItemViewModel? oldValue, ImageItemViewModel? newValue)
    {
        if (IsViewerInfoOpen) _ = LoadViewerInfoAsync(newValue);
        if (newValue is null) IsSlideshow = false;
    }

    // ── Comparar dos imágenes ──

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCompareOpen))]
    private ImageItemViewModel? _compareLeft;

    [ObservableProperty] private ImageItemViewModel? _compareRight;
    [ObservableProperty] private Bitmap? _compareLeftImage;
    [ObservableProperty] private Bitmap? _compareRightImage;

    public bool IsCompareOpen => CompareLeft is not null;

    private bool CanCompare() => SelectionCount == 2 && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanCompare))]
    private async Task Compare()
    {
        var pair = SelectedItems;
        CompareLeft = pair[0];
        CompareRight = pair[1];
        CompareLeftImage = pair[0].Thumbnail;
        CompareRightImage = pair[1].Thumbnail;
        var left = ThumbnailLoader.LoadFullAsync(pair[0].Path, 3000);
        var right = ThumbnailLoader.LoadFullAsync(pair[1].Path, 3000);
        await Task.WhenAll(left, right);
        if (CompareLeft != pair[0]) { left.Result?.Dispose(); right.Result?.Dispose(); return; }
        _compareOwned = [left.Result, right.Result];
        CompareLeftImage = left.Result ?? pair[0].Thumbnail;
        CompareRightImage = right.Result ?? pair[1].Thumbnail;
    }

    private Bitmap?[] _compareOwned = [];

    [RelayCommand]
    private void CloseCompare()
    {
        CompareLeft = CompareRight = null;
        CompareLeftImage = CompareRightImage = null;
        foreach (var b in _compareOwned) b?.Dispose();
        _compareOwned = [];
    }

    public string CompareLeftInfo => CompareLeft is { } a ? $"{a.Name} · {a.Dimensions ?? ""} · {a.SizeText}" : "";
    public string CompareRightInfo => CompareRight is { } b ? $"{b.Name} · {b.Dimensions ?? ""} · {b.SizeText}" : "";

    partial void OnCompareLeftChanged(ImageItemViewModel? value)
    {
        if (value is not null) _ = value.EnsureDimensionsAsync().ContinueWith(_ => Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(CompareLeftInfo))));
        OnPropertyChanged(nameof(CompareLeftInfo));
    }

    partial void OnCompareRightChanged(ImageItemViewModel? value)
    {
        if (value is not null) _ = value.EnsureDimensionsAsync().ContinueWith(_ => Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(CompareRightInfo))));
        OnPropertyChanged(nameof(CompareRightInfo));
    }
}
