using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Picatron.Services;

namespace Picatron.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    private CancellationTokenSource? _cts;

    /// <summary>All indexed images, unfiltered.</summary>
    private readonly List<ImageItemViewModel> _all = new();

    /// <summary>Images matching the current filter (may be more than those shown).</summary>
    private int _matchCount;

    /// <summary>Drive being indexed, for the status bar.</summary>
    private string? _scanningDrive;

    /// <summary>Prevents selection changes made by code from filtering again.</summary>
    private bool _suppressFilter;

    private bool _wasRecycleMode;

    private readonly List<Album> _albums = AlbumStore.Load();
    public IReadOnlyList<Album> Albums => _albums;

    /// <summary>Images shown in the gallery (filtered by folder and catalog).</summary>
    [ObservableProperty] private ObservableCollection<ImageItemViewModel> _images = new();

    public string PicturesFolder { get; } = ImageScanner.GetPicturesFolder();
    public string DesktopFolder { get; } = ImageScanner.GetDesktopFolder();
    /// <summary>The Desktop Windows uses plus the local one when OneDrive redirects it (see ImageScanner).</summary>
    private List<string> DesktopFolders => ImageScanner.GetDesktopFolders();
    [ObservableProperty] private string _status = L.T("Looking for images…");

    // Gallery sizes (column width in px), from smallest to largest.
    private static readonly (string Name, double Width)[] Sizes =
    {
        (L.T("Small"), 150),
        ("Pinterest", 236),
        (L.T("Medium"), 320),
        (L.T("Large"), 520),
    };

    public int MaxSizeLevel => Sizes.Length - 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ColumnWidth), nameof(SizeName))]
    private double _sizeLevel = 1; // Pinterest

    private int SizeIndex => Math.Clamp((int)Math.Round(SizeLevel), 0, Sizes.Length - 1);
    public double ColumnWidth => Sizes[SizeIndex].Width;
    public string SizeName => Sizes[SizeIndex].Name;

    // ── Side panel: tree, catalogs, info ─────────────────

    private FolderTree _tree = new();

    [ObservableProperty] private ObservableCollection<FolderNodeViewModel> _folderRoots = new();

    [ObservableProperty] private FolderNodeViewModel? _selectedFolder;

    [ObservableProperty] private ObservableCollection<CatalogViewModel> _catalogs = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BeginDeleteAlbumCommand))]
    [NotifyPropertyChangedFor(nameof(DeleteAlbumPrompt))]
    private CatalogViewModel? _selectedCatalog;

    /// <summary>Image selected in the gallery; its info appears in the side panel.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrent))]
    private ImageItemViewModel? _current;

    public bool HasCurrent => Current is not null;

    partial void OnSelectedFolderChanged(FolderNodeViewModel? value)
    {
        if (_suppressFilter) return;
        // Catalogs (years, formats, albums…) span the whole library and so do their counters:
        // choosing a folder goes back to «All images» so the two filters aren't mixed.
        if (value is not null && SelectedCatalog is { IsAll: false })
            WithoutFilter(() => SelectedCatalog = Catalogs.FirstOrDefault(c => c.IsAll));
        ApplyFilter();
    }

    partial void OnSelectedCatalogChanged(CatalogViewModel? value)
    {
        if (value is not { IsAlbum: true }) IsConfirmingDelete = false;
        // While the catalog list is rebuilt the selection passes through null for a moment: that mustn't read the bin again.
        if (IsRecycleMode != _wasRecycleMode) { _wasRecycleMode = IsRecycleMode; OnRecycleModeChanged(refresh: !_suppressFilter); }
        if (_suppressFilter || value is { IsHeader: true }) return;
        // A catalog shows all its images, whatever folder they're in (as its counter says).
        if (value is { IsAll: false } && SelectedFolder is not null)
            WithoutFilter(() => SelectedFolder = null);
        ApplyFilter();
    }

    private void WithoutFilter(Action action)
    {
        var previous = _suppressFilter;
        _suppressFilter = true;
        try { action(); }
        finally { _suppressFilter = previous; }
    }

    private bool Matches(ImageItemViewModel item)
    {
        if (!MatchesFilters(item)) return false;
        if (SelectedCatalog is { IsAll: false, Filter: { } only }) return only(item);
        if (SelectedFolder is { } folder && !IsInFolder(item, folder.Path)) return false;
        if (SelectedCatalog is { Filter: { } filter } && !filter(item)) return false;
        return true;
    }

    private static bool IsInFolder(ImageItemViewModel item, string folder)
    {
        if (item.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)) return true;
        var prefix = folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar;
        return item.Folder.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private void ApplyFilter()
    {
        if (IsDuplicatesMode)
        {
            // Changing folder, catalog or filter leaves duplicates mode.
            IsDuplicatesMode = false;
            _duplicateGroup = null;
            _duplicateGroups = new();
            GalleryLayoutChanged?.Invoke();
        }
        // So does folder comparison.
        LeaveCompareMode();
        // The recycle bin view lists its own items (only the search and the filters apply).
        var visible = IsRecycleMode ? Sorted(_recycled.Where(MatchesFilters)) : Sorted(_all.Where(Matches));
        _matchCount = visible.Count;
        var keep = visible.ToHashSet();
        // Cards that disappear no longer get scroll notifications: release their thumbnails here.
        foreach (var item in Images)
            if (!keep.Contains(item) && item != Current) item.ReleaseThumbnail();
        Images = new ObservableCollection<ImageItemViewModel>(visible);
        KeepVisibleSelection();
        UpdateStatus();
    }

    public bool IsGalleryEmpty => Images.Count == 0 && (IsRecycleMode ? !_recycleLoading : _all.Count > 0 && _scanningDrive is null);

    private void UpdateStatus()
    {
        OnPropertyChanged(nameof(IsGalleryEmpty));
        OnPropertyChanged(nameof(GalleryEmptyText));
        if (IsRecycleMode)
        {
            Status = _recycleLoading && _recycled.Count == 0 ? L.T("Reading the recycle bin…")
                : L.F($"{_matchCount:N0} images and videos in the recycle bin") + (HasActiveFilters ? " · " + L.T("with filters") : string.Empty);
            return;
        }
        var scanning = _scanningDrive is { } d ? L.F($" · indexing {d}…") : string.Empty;
        if (_all.Count == 0)
        {
            Status = _scanningDrive is null ? L.T("No images found") : L.F($"Indexing {_scanningDrive}…");
            return;
        }

        if (SelectedCatalog is { IsAlbum: true } album)
        {
            Status = _matchCount == 0
                ? L.F($"The album «{album.Name}» is empty: right-click an image → Add to album")
                : L.F($"{_matchCount:N0} images · album «{album.Name}»{scanning}");
            return;
        }

        var parts = new List<string> { SelectedFolder?.Name ?? L.T("all drives") };
        if (SelectedCatalog is { IsAll: false, IsHeader: false } c) parts.Add(c.Name);
        if (HasActiveFilters) parts.Add(string.IsNullOrWhiteSpace(SearchText) ? L.T("with filters") : $"«{SearchText.Trim()}»");
        var where = string.Join(" · ", parts);
        Status = _matchCount > Images.Count
            ? L.F($"Showing {Images.Count:N0} of {_matchCount:N0} images · {where} — choose a subfolder to see the rest{scanning}")
            : L.F($"{_matchCount:N0} images · {where}{scanning}");
    }

    /// <summary>Rebuilds the catalog list (counters, albums) keeping the selection.</summary>
    private void RebuildCatalogs(string? selectKey = null, bool reapplyFilter = false)
    {
        var key = selectKey ?? SelectedCatalog?.Key ?? CatalogViewModel.AllKey;
        var list = CatalogViewModel.Build(_all, _albums, _recycleCount);
        WithoutFilter(() =>
        {
            Catalogs = new ObservableCollection<CatalogViewModel>(list);
            SelectedCatalog = list.FirstOrDefault(c => c.Key == key) ?? list[0];
        });
        if (reapplyFilter) ApplyFilter();
        else UpdateStatus();
    }

    [RelayCommand]
    private void OpenRootInExplorer() => SystemExplorer.Reveal(SelectedFolder?.Path ?? PicturesFolder);

    [RelayCommand]
    private void RevealSelected()
    {
        if (Selected is not null) SystemExplorer.Reveal(Selected.Path);
    }

    [RelayCommand]
    private void RevealCurrent()
    {
        if (Current is not null) SystemExplorer.Reveal(Current.Path);
    }

    [RelayCommand]
    private Task OpenCurrent() => Open(Current);

    [RelayCommand]
    private Task Refresh() => LoadAsync();

    // ── Albums ──────────────────────────────────────────────────

    [ObservableProperty] private bool _isCreatingAlbum;
    [ObservableProperty] private string _newAlbumName = string.Empty;
    [ObservableProperty] private string? _albumError;
    [ObservableProperty] private bool _isConfirmingDelete;

    public string DeleteAlbumPrompt => SelectedCatalog?.Album is { } a
        ? L.F($"Delete the album «{a.Name}»? The images aren't deleted from disk.")
        : string.Empty;

    [RelayCommand]
    private void BeginCreateAlbum()
    {
        IsConfirmingDelete = false;
        NewAlbumName = string.Empty;
        AlbumError = null;
        IsCreatingAlbum = true;
    }

    [RelayCommand]
    private void CreateAlbum()
    {
        var name = NewAlbumName.Trim();
        if (name.Length == 0)
        {
            AlbumError = L.T("Enter a name.");
            return;
        }
        if (_albums.Any(a => a.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)))
        {
            AlbumError = L.T("An album with that name already exists.");
            return;
        }
        var snapshot = SnapshotAlbums();
        _albums.Add(new Album { Name = name });
        if (!SaveAlbums()) { _albums.RemoveAt(_albums.Count - 1); return; }
        PushAlbumUndo(L.F($"create the album «{name}»"), snapshot);
        IsCreatingAlbum = false;
        RebuildCatalogs();
        Status = L.F($"Album «{name}» created. Right-click an image → Add to album.");
    }

    [RelayCommand]
    private void CancelAlbumEdit()
    {
        IsCreatingAlbum = false;
        IsConfirmingDelete = false;
        AlbumError = null;
    }

    private bool CanDeleteAlbum() => SelectedCatalog?.IsAlbum == true;

    [RelayCommand(CanExecute = nameof(CanDeleteAlbum))]
    private void BeginDeleteAlbum()
    {
        IsCreatingAlbum = false;
        IsConfirmingDelete = true;
    }

    [RelayCommand]
    private void DeleteAlbum()
    {
        IsConfirmingDelete = false;
        if (SelectedCatalog?.Album is not { } album) return;
        var snapshot = SnapshotAlbums();
        int index = _albums.IndexOf(album);
        _albums.Remove(album);
        if (!SaveAlbums()) { _albums.Insert(index, album); return; }
        PushAlbumUndo(L.F($"delete the album «{album.Name}»"), snapshot);
        RebuildCatalogs(CatalogViewModel.AllKey, reapplyFilter: true);
        Status = L.F($"Album «{album.Name}» deleted.");
    }

    private bool SaveAlbums()
    {
        try
        {
            AlbumStore.Save(_albums);
            return true;
        }
        catch (Exception ex)
        {
            Status = L.F($"Couldn't save the albums: {ex.Message}");
            return false;
        }
    }

    // ── Enlarged viewer ─────────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsViewerOpen))]
    private ImageItemViewModel? _selected;

    [ObservableProperty] private Bitmap? _fullImage;

    public bool IsViewerOpen => Selected is not null;

    [RelayCommand]
    public async Task Open(ImageItemViewModel? item)
    {
        if (item is null) return;
        Select(item);
        Selected = item;
        SetFullImage(item.Thumbnail, owned: false); // shows the thumbnail instantly
        var full = await ThumbnailLoader.LoadFullAsync(item.Path, MaxViewerSide);
        if (Selected == item && full is not null) SetFullImage(full, owned: true);
        else full?.Dispose();
    }

    [RelayCommand]
    public void CloseViewer()
    {
        Selected = null;
        SetFullImage(null, owned: false);
    }

    private const int MaxViewerSide = 4096;

    // Viewer image owned by the viewer (it's not the gallery thumbnail) and must be released.
    private Bitmap? _ownedFullImage;

    private void SetFullImage(Bitmap? bitmap, bool owned)
    {
        var previous = _ownedFullImage;
        FullImage = bitmap;
        _ownedFullImage = owned ? bitmap : null;
        if (previous is not null && previous != bitmap) previous.Dispose();
    }

    [RelayCommand]
    public Task Next() => Step(1);

    [RelayCommand]
    public Task Previous() => Step(-1);

    private Task Step(int delta)
    {
        if (Selected is null || Images.Count == 0) return Task.CompletedTask;
        int i = PositionInGallery(Selected, out bool exact);
        // If the image is no longer in the list (it was deleted), «next» is the one now in its place.
        int j = exact || delta < 0 ? i + delta : i;
        j = (j % Images.Count + Images.Count) % Images.Count;
        return Open(Images[j]);
    }

    /// <summary>
    /// Position of an image in the gallery. If the object was replaced (the file changed on disk) it's
    /// looked up by path; if it's gone, returns where it would be in the current order, so the
    /// viewer continues from there and doesn't jump to the start.
    /// </summary>
    private int PositionInGallery(ImageItemViewModel item, out bool exact)
    {
        exact = true;
        int i = Images.IndexOf(item);
        if (i >= 0) return i;
        for (int k = 0; k < Images.Count; k++)
            if (Images[k].Path.Equals(item.Path, StringComparison.OrdinalIgnoreCase)) return k;
        exact = false;
        int lo = 0, hi = Images.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (Compare(Images[mid], item) < 0) lo = mid + 1;
            else hi = mid;
        }
        return Math.Min(lo, Images.Count - 1);
    }

    public string SelectedInfo => Selected is null
        ? string.Empty
        : $"{Selected.Name}  ·  {Selected.Modified:g}  ·  {Selected.Size / 1024.0:N0} KB";

    partial void OnSelectedChanged(ImageItemViewModel? value) => OnPropertyChanged(nameof(SelectedInfo));
}
