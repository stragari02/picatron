using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Picatron.Services;
using CachedImage = Picatron.Services.CachedImage;

namespace Picatron.ViewModels;

public partial class ImageItemViewModel : ObservableObject
{
    private CancellationTokenSource? _loadCts;
    private int _loadingWidth;

    public ImageItemViewModel(FileInfo file)
        : this(file.FullName, file.Length, file.LastWriteTime, 0, 0, 0) { }

    /// <summary>From the saved index: without touching the disk.</summary>
    public ImageItemViewModel(CachedImage c)
        : this(c.Path, c.Size, new DateTime(c.ModifiedTicks), c.Width, c.Height, c.Hash) { }

    /// <summary>
    /// A file in the recycle bin: shown with its original name and folder and its deletion date, while the
    /// thumbnail and the viewer read the recycled copy («$R…»).
    /// </summary>
    public ImageItemViewModel(RecycledFile file)
        : this(file.DataPath, file.Size, file.DeletedAt, 0, 0, 0, file.OriginalName, file.OriginalFolder)
    {
        Recycled = file;
    }

    /// <summary>Set for the items of the recycle bin view.</summary>
    public RecycledFile? Recycled { get; }
    public bool IsRecycled => Recycled is not null;

    private ImageItemViewModel(string path, long size, DateTime modified, int width, int height, ulong hash,
        string? name = null, string? folder = null)
    {
        Path = path;
        Name = name ?? System.IO.Path.GetFileName(path);
        Folder = folder ?? System.IO.Path.GetDirectoryName(path) ?? string.Empty;
        Modified = modified;
        Size = size;
        var ext = System.IO.Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        Format = ext == "JPEG" ? "JPG" : ext;
        PixelWidth = width;
        PixelHeight = height;
        Hash = hash;
        if (width > 0 && height > 0) AspectRatio = (double)height / width;
    }

    /// <summary>Visible width and height (already oriented); 0 while unknown.</summary>
    public int PixelWidth { get; private set; }
    public int PixelHeight { get; private set; }

    /// <summary>User tags (saved in the library).</summary>
    [ObservableProperty] private IReadOnlyList<string>? _tags;

    /// <summary>Rating from 0 to 5 stars.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RatingText), nameof(HasRating))]
    private int _rating;

    public string RatingText => new('★', Rating);
    public bool HasRating => Rating > 0;

    /// <summary>Marked as favorite.</summary>
    [ObservableProperty] private bool _isFavorite;

    /// <summary>Perceptual fingerprint (dHash) to find duplicates; 0 = not computed.</summary>
    public ulong Hash { get; set; }

    public void SetPixelSize(int width, int height)
    {
        PixelWidth = width;
        PixelHeight = height;
        if (width > 0 && height > 0 && Thumbnail is null) AspectRatio = (double)height / width;
        if (Dimensions is null && width > 0) Dimensions = $"{width} × {height} px";
    }

    public CachedImage ToCache() => new(Path, Size, Modified.Ticks, PixelWidth, PixelHeight, Hash);

    /// <summary>Is the file on disk still the same as the indexed one?</summary>
    public bool SameAs(FileInfo f) => f.Length == Size && f.LastWriteTime.Ticks == Modified.Ticks;

    public string Path { get; }
    public string Name { get; }
    public string Folder { get; }
    public DateTime Modified { get; }
    public long Size { get; }
    public string Format { get; }
    public bool IsVideo => ImageScanner.IsVideo(Path);

    public string SizeText => Size switch
    {
        >= 1024 * 1024 => $"{Size / 1048576.0:N1} MB",
        _ => $"{Size / 1024.0:N0} KB",
    };

    /// <summary>Names of the albums an image is in (set by the main view model); none → the folder is shown.</summary>
    public static Func<ImageItemViewModel, IReadOnlyList<string>>? AlbumsOf { get; set; }

    /// <summary>Label shown on the card under the pointer: its album (or albums) or, if in none, its folder.</summary>
    [ObservableProperty] private string? _origin;
    [ObservableProperty] private bool _originIsAlbum;

    /// <summary>Recomputed each time the pointer enters the card, so album changes show at once.</summary>
    public void RefreshOrigin()
    {
        var albums = AlbumsOf?.Invoke(this) ?? [];
        OriginIsAlbum = albums.Count > 0;
        if (OriginIsAlbum)
            Origin = albums.Count == 1 ? albums[0] : $"{albums[0]} +{albums.Count - 1}";
        else
        {
            var name = System.IO.Path.GetFileName(Folder.TrimEnd('\\', '/'));
            Origin = string.IsNullOrEmpty(name) ? Folder : name;
        }
    }

    /// <summary>Folder comparison: what this file shares with the other folder (none = it's only here).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCompareMatch), nameof(CompareText))]
    private CompareMatch _compareMatch;

    public bool IsCompareMatch => CompareMatch != CompareMatch.None;

    /// <summary>Card badge: «same name · identical», «similar»…</summary>
    public string CompareText
    {
        get
        {
            var parts = new List<string>(3);
            if (CompareMatch.HasFlag(CompareMatch.Name)) parts.Add(L.T("same name"));
            if (CompareMatch.HasFlag(CompareMatch.Content)) parts.Add(L.T("identical"));
            if (CompareMatch.HasFlag(CompareMatch.Similar)) parts.Add(L.T("similar"));
            return string.Join(" · ", parts);
        }
    }

    /// <summary>Image selected in the gallery (highlighted and shown in the info panel).</summary>
    [ObservableProperty] private bool _isSelected;

    /// <summary>Dimensions in pixels, e.g. "1920 × 1080". Read from the file header when requested.</summary>
    [ObservableProperty] private string? _dimensions;

    public async Task EnsureDimensionsAsync()
    {
        if (Dimensions is not null) return;
        var size = await Task.Run(() => ThumbnailLoader.ReadSize(Path));
        Dimensions = size is { } s ? $"{s.Width} × {s.Height} px" : L.T("Unknown");
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoading))]
    private Bitmap? _thumbnail;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoading))]
    private bool _failed;

    /// <summary>Image height / width; remembered after the first load.</summary>
    [ObservableProperty] private double _aspectRatio = 0.75;

    public bool IsLoading => Thumbnail is null && !Failed;

    /// <summary>
    /// Ensures a thumbnail about <paramref name="width"/> px wide: loads it if it's not in memory
    /// and decodes it again if the current one is too small (blurry) or too large (wastes memory).
    /// Call from the UI thread.
    /// </summary>
    public void EnsureThumbnail(int width)
    {
        if (Failed) return;
        if (_loadCts is not null && _loadingWidth == width) return;
        if (_loadCts is null && Thumbnail is { } current && Fits(current.PixelSize.Width, width)) return;
        StartLoad(width);
    }

    /// <summary>Adjusts the thumbnail size only if it's already loaded or loading.</summary>
    public void ResizeThumbnail(int width)
    {
        if (Thumbnail is null && _loadCts is null) return;
        EnsureThumbnail(width);
    }

    private static bool Fits(int have, int want) => have >= want * 0.9 && have <= want * 1.6;

    private void StartLoad(int width)
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        _loadingWidth = width;
        _ = LoadAsync(cts, width);
    }

    /// <summary>Releases the thumbnail (and cancels its load). Call from the UI thread.</summary>
    public void ReleaseThumbnail()
    {
        if (_loadCts is { } cts)
        {
            _loadCts = null;
            cts.Cancel();
        }
        if (Thumbnail is { } bmp)
        {
            Thumbnail = null;
            bmp.Dispose();
        }
    }

    private async Task LoadAsync(CancellationTokenSource cts, int width)
    {
        Bitmap? bmp;
        try
        {
            bmp = await ThumbnailLoader.LoadAsync(Path, width, cts.Token);
        }
        catch
        {
            // Whoever cancelled it already removed (or replaced) _loadCts, so nobody else uses it.
            if (cts.IsCancellationRequested) { cts.Dispose(); return; }
            bmp = null;
        }

        Dispatcher.UIThread.Post(() =>
        {
            // If it was released while loading, discard the result.
            if (_loadCts != cts)
            {
                bmp?.Dispose();
                cts.Dispose();
                return;
            }
            _loadCts = null;
            cts.Dispose();

            if (bmp is null)
            {
                if (Thumbnail is null) Failed = true; // if there was one already, keep it
                return;
            }
            AspectRatio = (double)bmp.PixelSize.Height / bmp.PixelSize.Width;
            var previous = Thumbnail; // the previous one is shown until the new one is ready, without flicker
            Thumbnail = bmp;
            previous?.Dispose();
        });
    }
}
