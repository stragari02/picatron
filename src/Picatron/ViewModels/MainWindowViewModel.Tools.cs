using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Picatron.Services;
using Picatron.Services.Analysis;
using SkiaSharp;

namespace Picatron.ViewModels;

// Duplicates, basic editor and map.
public partial class MainWindowViewModel
{
    // ── Duplicates ──

    [ObservableProperty] private bool _isDuplicatesMode;
    [ObservableProperty] private string _duplicatesSummary = string.Empty;
    private Dictionary<ImageItemViewModel, int>? _duplicateGroup;
    private List<List<ImageItemViewModel>> _duplicateGroups = new();

    [RelayCommand]
    private async Task FindDuplicates()
    {
        var scope = SelectionCount >= 2 ? GetSelectedItems() : Images.ToList();
        if (scope.Count < 2) { Status = L.T("At least 2 images are needed to look for duplicates."); return; }
        if (scope.Count > 25_000) { Status = L.T("Too many images: choose a folder or a smaller selection."); return; }

        await RunBusy(L.F($"Looking for duplicates among {Count(scope.Count)}…"), async () =>
        {
            var missing = scope.Where(i => i.Hash == 0).ToList();
            int done = 0;
            await Task.Run(() => Parallel.ForEach(missing, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2) }, item =>
            {
                item.Hash = DuplicateFinder.Hash(item.Path);
                int n = Interlocked.Increment(ref done);
                if (n % 50 == 0) Dispatcher.UIThread.Post(() => Status = L.F($"Computing fingerprints: {n:N0} of {missing.Count:N0}…"));
            }));
            if (missing.Count > 0) _indexDirty = true;

            var groups = await Task.Run(() => DuplicateFinder.Group(scope, i => i.Hash));
            if (groups.Count == 0)
            {
                Status = L.F($"No duplicates among {Count(scope.Count)}.");
                return;
            }
            // In each group, the "best" copy first: higher resolution, then larger size.
            _duplicateGroups = groups
                .Select(g => g.OrderByDescending(i => (long)i.PixelWidth * i.PixelHeight).ThenByDescending(i => i.Size).ToList())
                .OrderByDescending(g => g.Count).ToList();
            _duplicateGroup = new Dictionary<ImageItemViewModel, int>();
            for (int i = 0; i < _duplicateGroups.Count; i++)
                foreach (var item in _duplicateGroups[i]) _duplicateGroup[item] = i;

            int copies = _duplicateGroups.Sum(g => g.Count - 1);
            long wasted = _duplicateGroups.Sum(g => g.Skip(1).Sum(i => i.Size));
            var groupsText = _duplicateGroups.Count == 1 ? L.T("1 group") : L.F($"{_duplicateGroups.Count:N0} groups");
            var copiesText = copies == 1 ? L.T("1 extra copy") : L.F($"{copies:N0} extra copies");
            DuplicatesSummary = L.F($"{groupsText} of identical or nearly identical images · {copiesText} ({Bytes.Size(wasted)})");
            IsDuplicatesMode = true;
            SetSelection([], null);
            Images = new ObservableCollection<ImageItemViewModel>(_duplicateGroups.SelectMany(g => g));
            GalleryLayoutChanged?.Invoke();
            Status = DuplicatesSummary;
        });
    }

    /// <summary>Group header in duplicates mode.</summary>
    private string? DuplicateGroupName(object o)
    {
        if (_duplicateGroup is null || o is not ImageItemViewModel i || !_duplicateGroup.TryGetValue(i, out var g)) return null;
        bool identical = _duplicateGroups[g].Select(x => x.Hash).Distinct().Count() == 1;
        return L.F($"Group {g + 1}") + (identical ? L.T(" · visually identical") : L.T(" · very similar"));
    }

    /// <summary>Selects every copy except the best one in each group (to review or delete them).</summary>
    [RelayCommand]
    private void SelectDuplicateCopies()
    {
        var visible = Images.ToHashSet();
        var copies = _duplicateGroups.SelectMany(g => g.Where(visible.Contains).Skip(1)).ToList();
        SetSelection(copies, copies.FirstOrDefault());
        Status = L.F($"{Count(copies.Count)} selected: all except the highest resolution one in each group. Review and press Delete if you want.");
    }

    [RelayCommand]
    private void ExitDuplicates()
    {
        IsDuplicatesMode = false;
        _duplicateGroup = null;
        _duplicateGroups = new();
        ApplyFilter();
        GalleryLayoutChanged?.Invoke();
    }

    // ── Find copies of one image (special search window) ──

    public SimilarSearchViewModel SimilarSearch { get; } = new();

    private bool CanFindCopies() => SelectionCount == 1 && !IsBusy && !IsRecycleMode;

    [RelayCommand(CanExecute = nameof(CanFindCopies))]
    private void FindCopies() => OpenSimilarSearch(faces: false);

    // Faces need a still image (videos aren't analysed).
    private bool CanFindFaces() => CanFindCopies() && FirstSelected() is { IsVideo: false };

    /// <summary>Same window, looking for other photos of the people in this one (face recognition).</summary>
    [RelayCommand(CanExecute = nameof(CanFindFaces))]
    private void FindFaces() => OpenSimilarSearch(faces: true);

    private void OpenSimilarSearch(bool faces)
    {
        if (FirstSelected() is not { } item) return;
        // The gallery selection is put aside while the window is open (results are selected instead) and given back on close.
        if (!SimilarSearch.IsOpen)
        {
            _beforeSearchSelection = GetSelectedItems();
            _beforeSearchCurrent = Current;
            SimilarSearch.Closed -= OnSimilarSearchClosed;
            SimilarSearch.Closed += OnSimilarSearchClosed;
        }
        SimilarSearch.PickFolder = PickFolder;
        SimilarSearch.Start(item, _excluded,
            // Fingerprints already in the index aren't computed again…
            root => _all.Where(i => i.Hash != 0 && IsUnder(i.Path, root))
                        .GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.First().Hash, StringComparer.OrdinalIgnoreCase),
            // …and the new ones are kept for next time.
            computed =>
            {
                foreach (var (path, hash) in computed)
                    if (_byPath.TryGetValue(path, out var known) && known.Hash == 0) { known.Hash = hash; _indexDirty = true; }
            },
            // Results are the indexed images when they are (ratings, tags…), or ones made just for the search.
            path =>
            {
                if (_byPath.TryGetValue(path, out var known)) return known;
                var transient = new ImageItemViewModel(new FileInfo(path));
                ApplyNotes(transient);
                return transient;
            },
            faces);
        SetSelection([], null);
    }

    private List<ImageItemViewModel>? _beforeSearchSelection;
    private ImageItemViewModel? _beforeSearchCurrent;

    private void OnSimilarSearchClosed()
    {
        var visible = Images.ToHashSet();
        var previous = (_beforeSearchSelection ?? []).Where(visible.Contains).ToList();
        var current = _beforeSearchCurrent is { } c && visible.Contains(c) ? c : previous.LastOrDefault();
        _beforeSearchSelection = null;
        _beforeSearchCurrent = null;
        SetSelection(previous, current);
    }

    /// <summary>Click on a result card: same rules as the gallery (Ctrl toggles, Shift selects a range), in results order.</summary>
    public void ClickSearchResult(SimilarResultViewModel result, bool ctrl, bool shift)
    {
        var order = SimilarSearch.Results.Select(r => r.Item).ToList();
        var item = result.Item;
        int a = shift && _anchor is not null ? order.IndexOf(_anchor) : -1;
        if (a >= 0)
        {
            int b = order.IndexOf(item);
            var range = order.Skip(Math.Min(a, b)).Take(Math.Abs(a - b) + 1);
            SetSelection(ctrl ? _selection.Concat(range) : range, item, keepAnchor: true);
            return;
        }
        if (ctrl)
        {
            SetSelection(_selection.Contains(item) ? _selection.Where(i => i != item) : _selection.Append(item), item);
            return;
        }
        SetSelection([item], item);
    }

    /// <summary>After an action, results whose file is gone leave the list and the selection.</summary>
    private void RevalidateSearchResults()
    {
        if (!SimilarSearch.IsOpen) return;
        var gone = SimilarSearch.Revalidate().ToHashSet();
        if (gone.Count == 0 || !_selection.Any(gone.Contains)) return;
        var keep = _selection.Where(i => !gone.Contains(i)).ToList();
        SetSelection(keep, Current is { } c && keep.Contains(c) ? c : keep.LastOrDefault());
    }

    // ── Editor ──

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditorOpen))]
    private ImageItemViewModel? _editorItem;

    public bool IsEditorOpen => EditorItem is not null;

    [ObservableProperty] private Bitmap? _editorPreview;
    [ObservableProperty] private double _editBrightness;
    [ObservableProperty] private double _editContrast;
    [ObservableProperty] private double _editSaturation;

    /// <summary>Crop in image fractions (0–1); null = no crop. Set by the view while dragging.</summary>
    [ObservableProperty] private Rect? _editCrop;

    public string[] CropAspects { get; } = [L.T("Free crop"), L.T("1:1 (square)"), "4:3", "3:2", "16:9", L.T("3:4 (portrait)"), L.T("9:16 (portrait)")];
    [ObservableProperty] private int _cropAspectIndex;

    /// <summary>Width/height ratio required for the crop, or null if free.</summary>
    public double? CropAspect => CropAspectIndex switch
    {
        1 => 1, 2 => 4.0 / 3, 3 => 3.0 / 2, 4 => 16.0 / 9, 5 => 3.0 / 4, 6 => 9.0 / 16, _ => null,
    };

    private SKBitmap? _editorSource;
    private DispatcherTimer? _editorRender;

    private bool CanEdit() => SelectionCount == 1 && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task OpenEditor()
    {
        var item = FirstSelected();
        if (item is null) return;
        CloseEditor();
        EditBrightness = EditContrast = EditSaturation = 0;
        EditCrop = null;
        CropAspectIndex = 0;
        var source = await Task.Run(() => ThumbnailLoader.DecodeOriented(item.Path, maxSide: 1400));
        if (source is null) { Status = L.T("The image couldn't be opened for editing."); return; }
        _editorSource = source;
        EditorItem = item;
        RenderEditorPreview();
    }

    partial void OnEditBrightnessChanged(double value) => ScheduleEditorRender();
    partial void OnEditContrastChanged(double value) => ScheduleEditorRender();
    partial void OnEditSaturationChanged(double value) => ScheduleEditorRender();

    private void ScheduleEditorRender()
    {
        if (_editorSource is null) return;
        _editorRender ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        _editorRender.Tick -= OnEditorRenderTick;
        _editorRender.Tick += OnEditorRenderTick;
        _editorRender.Stop();
        _editorRender.Start();
    }

    private void OnEditorRenderTick(object? sender, EventArgs e)
    {
        _editorRender?.Stop();
        RenderEditorPreview();
    }

    private EditSettings CurrentEdit(bool withCrop) => new(EditBrightness / 100, EditContrast / 100, EditSaturation / 100,
        withCrop && EditCrop is { } c ? new SKRect((float)c.X, (float)c.Y, (float)c.Right, (float)c.Bottom) : null);

    private void RenderEditorPreview()
    {
        if (_editorSource is null) return;
        var previous = EditorPreview;
        // The preview doesn't apply the crop: it's drawn on top as a rectangle.
        EditorPreview = ThumbnailLoader.ToAvalonia(ImageEditor.Apply(_editorSource, CurrentEdit(withCrop: false)));
        previous?.Dispose();
    }

    [RelayCommand]
    private void AutoAdjust()
    {
        if (_editorSource is null) return;
        var (b, c) = ImageEditor.Auto(_editorSource);
        EditBrightness = Math.Round(b * 100);
        EditContrast = Math.Round(c * 100);
    }

    [RelayCommand]
    private void ResetEdits()
    {
        EditBrightness = EditContrast = EditSaturation = 0;
        EditCrop = null;
    }

    [RelayCommand]
    private void ClearCrop() => EditCrop = null;

    [RelayCommand]
    private async Task SaveEdit()
    {
        if (EditorItem is not { } item) return;
        var settings = CurrentEdit(withCrop: true);
        CloseEditor();
        await RunBusy(L.F($"Saving the edited copy of {item.Name}…"), async () =>
        {
            var path = await Task.Run(() => ImageEditor.SaveCopy(item.Path, settings));
            AddNewFiles([path]);
            PushUndo(L.F($"edit {item.Name}"), async () =>
            {
                var removed = await Task.Run(() => FileOperations.MoveToRecycleBin([path]));
                ApplyFileChanges(removed.Select(ItemByPath).Where(i => i is not null).Select(i => (i!, (string?)null)));
                return L.T("Undone: edited copy sent to the recycle bin.");
            });
            if (ItemByPath(path) is { } created && Images.Contains(created)) Select(created);
            Status = L.F($"Saved as «{Path.GetFileName(path)}». The original didn't change.");
        });
    }

    [RelayCommand]
    private void CloseEditor()
    {
        EditorItem = null;
        // First remove it from the screen and then release it: releasing an image still being shown fails.
        var preview = EditorPreview;
        EditorPreview = null;
        preview?.Dispose();
        _editorSource?.Dispose();
        _editorSource = null;
    }

    // ── Map ──

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task ShowOnMap()
    {
        var items = GetSelectedItems().Take(50).ToList();
        var located = await Task.Run(() =>
        {
            foreach (var item in items)
            {
                var r = ImageInspector.Inspect(item.Path, devMode: false);
                if (r.Metadata.FirstOrDefault(m => m.Name == L.T("Coordinates (decimal)")) is { } m) return (item, m.Value);
            }
            return default((ImageItemViewModel, string)?);
        });
        if (located is not { } found)
        {
            Status = items.Count == 1 ? L.T("This image has no GPS location.") : L.T("None of the selected images has a GPS location.");
            return;
        }
        var parts = found.Item2.Split(',', StringSplitOptions.TrimEntries);
        var lat = parts[0];
        var lon = parts[1];
        // Opened by the default browser; the coordinates go to OpenStreetMap because the user asks for it.
        var url = $"https://www.openstreetmap.org/?mlat={lat}&mlon={lon}#map=16/{lat}/{lon}";
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            Status = L.F($"Opening the map for «{found.Item1.Name}» ({lat}, {lon}).");
        }
        catch (Exception ex) { Status = L.F($"Couldn't open the browser: {ex.Message}"); }
    }
}
