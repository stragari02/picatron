using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Picatron.Services;
using Picatron.Services.Analysis;

namespace Picatron.ViewModels;

/// <summary>Thumbnail in the viewer strip.</summary>
public sealed record FilmItem(ImageItemViewModel Item, bool IsCurrent);

// Viewer: slideshow, EXIF panel and comparing two images.
public partial class MainWindowViewModel
{
    // ── Slideshow ──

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
            var first = FirstSelected() ?? Current ?? Images.FirstOrDefault();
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
        catch (Exception ex) { Status = L.F($"Couldn't open the video: {ex.Message}"); }
    }

    // ── Viewer EXIF info panel ──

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
        "Make", "Model", "Lens model", "Original date", "Exposure time", "F-number", "ISO",
        "Focal length", "Flash", "Software", "Artist", "Copyright", "Description", "Coordinates (decimal)", "Comment (COM)",
    ];

    private async Task LoadViewerInfoAsync(ImageItemViewModel? item)
    {
        if (item is null) { ViewerInfoRows = new(); return; }
        var r = await Task.Run(() => ImageInspector.Inspect(item.Path, devMode: false));
        if (Selected != item) return;
        var rows = new List<InspectorRow>
        {
            new(L.T("File"), item.Name),
            new(L.T("Folder"), item.Folder),
            new(L.T("Size"), item.SizeText),
        };
        if (ThumbnailLoader.ReadSize(item.Path) is { } size) rows.Add(new(L.T("Dimensions"), $"{size.Width} × {size.Height} px"));
        rows.Add(new(L.T("Format"), r.Format));
        rows.Add(new(L.T("Modified"), item.Modified.ToString(L.T("MMM d, yyyy, HH:mm"), L.Culture)));
        foreach (var tag in InfoTags)
            if (r.Metadata.FirstOrDefault(m => m.Name == L.T(tag)) is { } m && !string.IsNullOrWhiteSpace(m.Value))
                rows.Add(new(tag == L.T("Coordinates (decimal)") ? L.T("GPS location") : L.T(tag), Pretty(tag, m.Value)));
        if (rows.Count == 6) rows.Add(new("EXIF", L.T("This image has no camera data.")));
        ViewerInfoRows = rows;
    }

    /// <summary>EXIF values in readable form: 1/613 s, f/1.89, 5.89 mm, local date…</summary>
    private static string Pretty(string tag, string value)
    {
        double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.CurrentCulture, out var n);
        return tag switch
        {
            "Exposure time" when n is > 0 and < 1 => $"1/{Math.Round(1 / n)} s",
            "Exposure time" when n >= 1 => $"{n:0.#} s",
            "F-number" when n > 0 => $"f/{n:0.##}",
            "Focal length" when n > 0 => $"{n:0.##} mm",
            "Flash" when n >= 0 => ((int)n & 1) == 1 ? L.T("Fired") : L.T("Did not fire"),
            "Original date" when DateTime.TryParseExact(value, "yyyy:MM:dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) => d.ToString(L.T("MMM d, yyyy, HH:mm:ss"), L.Culture),
            _ => value.Length > 200 ? value[..200] + "…" : value,
        };
    }

    partial void OnSelectedChanged(ImageItemViewModel? oldValue, ImageItemViewModel? newValue)
    {
        if (IsViewerInfoOpen) _ = LoadViewerInfoAsync(newValue);
        if (newValue is null) IsSlideshow = false;
        UpdateFilmstrip();
        OnPropertyChanged(nameof(ViewerPosition));
        OnPropertyChanged(nameof(ViewerMeta));
        if (newValue is { Dimensions: null } item)
            _ = item.EnsureDimensionsAsync().ContinueWith(_ => Dispatcher.UIThread.Post(() =>
            {
                if (Selected == item) OnPropertyChanged(nameof(ViewerMeta));
            }));
    }

    // ── Viewer header and thumbnail strip ──


    /// <summary>«12 / 467»: position of the image in the gallery.</summary>
    public string ViewerPosition => Selected is { } s && Images.Count > 0
        ? $"{PositionInGallery(s, out _) + 1:N0} / {Images.Count:N0}"
        : string.Empty;

    /// <summary>Dimensions · size · date of the viewer image.</summary>
    public string ViewerMeta
    {
        get
        {
            if (Selected is not { } s) return string.Empty;
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(s.Dimensions) && s.Dimensions != L.T("Unknown")) parts.Add(s.Dimensions);
            parts.Add(s.SizeText);
            parts.Add(s.Modified.ToString(L.T("MMM d, yyyy · HH:mm"), L.Culture));
            return string.Join("   ·   ", parts);
        }
    }

    /// <summary>Neighboring thumbnails of the viewer image (5 on each side).</summary>
    [ObservableProperty] private List<FilmItem> _filmstrip = new();

    // Thumbnails loaded by the strip (not the gallery): released when they leave it.
    private readonly HashSet<ImageItemViewModel> _filmLoaded = new();
    private const int FilmRadius = 5;

    private void UpdateFilmstrip()
    {
        if (Selected is not { } sel || Images.Count == 0)
        {
            _filmLoaded.Clear();   // not released on close: the gallery shows that area again
            Filmstrip = new();
            return;
        }
        int i = PositionInGallery(sel, out _);
        var strip = new List<FilmItem>();
        for (int k = Math.Max(0, i - FilmRadius); k <= Math.Min(Images.Count - 1, i + FilmRadius); k++)
        {
            var it = Images[k];
            if (it.Thumbnail is null && !it.Failed && _filmLoaded.Add(it)) it.EnsureThumbnail(240);
            strip.Add(new FilmItem(it, it == sel || it.Path == sel.Path));
        }
        var inStrip = strip.Select(f => f.Item).ToHashSet();
        foreach (var gone in _filmLoaded.Where(x => !inStrip.Contains(x)).ToList())
        {
            _filmLoaded.Remove(gone);
            if (gone != Current && gone != Selected) gone.ReleaseThumbnail();
        }
        Filmstrip = strip;
    }

    [RelayCommand]
    private Task OpenFilm(ImageItemViewModel? item) => item is null ? Task.CompletedTask : Open(item);

    // ── Compare two images ──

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
        var pair = GetSelectedItems();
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
