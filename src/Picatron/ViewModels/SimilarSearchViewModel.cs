using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Picatron.Services;

namespace Picatron.ViewModels;

/// <summary>A row of the source image's basic information.</summary>
public sealed record SearchInfoRow(string Name, string Value);

/// <summary>A drive or folder in the search window's folder browser.</summary>
public sealed record FolderEntry(string Name, string Path, bool IsDrive)
{
    public bool IsFolder => !IsDrive;
}

/// <summary>A copy found: its thumbnail, where it is and why it matches.</summary>
public partial class SimilarResultViewModel : ObservableObject
{
    public SimilarResultViewModel(SimilarMatch match, ImageItemViewModel item)
    {
        Match = match;
        Item = item;
        Name = System.IO.Path.GetFileName(match.Path);
        Folder = System.IO.Path.GetDirectoryName(match.Path) ?? string.Empty;
        try
        {
            var info = new FileInfo(match.Path);
            Written = info.LastWriteTimeUtc;
            Details = $"{(info.Length >= 1048576 ? $"{info.Length / 1048576.0:N1} MB" : $"{info.Length / 1024.0:N0} KB")} · {info.LastWriteTime:g}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Details = string.Empty; }
    }

    public SimilarMatch Match { get; }

    /// <summary>The image as the rest of Picatron sees it (the indexed one, or one made for this search): selection and actions use it.</summary>
    public ImageItemViewModel Item { get; }

    /// <summary>File time when found: if it changes (rotated, cleaned…) the thumbnail is loaded again.</summary>
    public DateTime Written { get; }
    public string Path => Match.Path;
    public string Name { get; }
    public string Folder { get; }
    public string Details { get; }
    public bool LooksSame => Match.LooksSame;
    public bool SameName => Match.SameName;
    public string SimilarityText => Match.Similarity > 0 ? $"{Match.Similarity} %" : "—";

    /// <summary>«97 % similar · same name», or in a face search «same face · 95 %».</summary>
    public string MatchText
    {
        get
        {
            if (Match.Faces > 0)
                return Match.Faces == 1 ? L.F($"same face · {Match.Similarity} %") : L.F($"{Match.Faces} faces match · {Match.Similarity} %");
            var parts = new List<string>(2);
            if (Match.LooksSame) parts.Add(Match.Similarity >= 100 ? L.T("visually identical") : L.F($"{Match.Similarity} % similar"));
            if (Match.SameName) parts.Add(L.T("same name"));
            return string.Join(" · ", parts);
        }
    }

    [ObservableProperty] private Bitmap? _thumbnail;

    private CancellationTokenSource? _cts;

    public async void LoadThumbnail()
    {
        _cts = new CancellationTokenSource();
        try
        {
            var bmp = await ThumbnailLoader.LoadAsync(Path, 240, _cts.Token);
            if (_cts is null) { bmp?.Dispose(); return; }
            Thumbnail = bmp;
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException) { /* stays without a thumbnail */ }
    }

    public void Release()
    {
        _cts?.Cancel();
        _cts = null;
        var bmp = Thumbnail;
        Thumbnail = null;
        bmp?.Dispose();
    }

    [RelayCommand]
    private void Reveal() => SystemExplorer.Reveal(Path);

    [RelayCommand]
    private void OpenFile()
    {
        try { Process.Start(new ProcessStartInfo(Path) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { Debug.WriteLine(ex.Message); }
    }
}

/// <summary>A face found in the source image: its crop, where it is on the preview and whether to look for it.</summary>
public partial class SourceFaceViewModel : ObservableObject
{
    /// <summary>Width of the frame the boxes are placed in; its height follows the image's proportions.</summary>
    public const double FrameWidth = 1000;

    public SourceFaceViewModel(int number, DetectedFace face, Bitmap? crop, double frameHeight, Action changed)
    {
        Number = number;
        Face = face;
        Crop = crop;
        _changed = changed;
        Left = face.Box.X * FrameWidth;
        Top = face.Box.Y * frameHeight;
        Width = Math.Max(4, face.Box.Width * FrameWidth);
        Height = Math.Max(4, face.Box.Height * frameHeight);
    }

    private readonly Action _changed;
    public int Number { get; }
    public string Label => Number.ToString(L.Culture);
    public DetectedFace Face { get; }
    public Bitmap? Crop { get; }
    public double Left { get; }
    public double Top { get; }
    public double Width { get; }
    public double Height { get; }

    /// <summary>Looked for in the search (all of them at first; a click leaves one out).</summary>
    [ObservableProperty] private bool _isChosen = true;

    partial void OnIsChosenChanged(bool value) => _changed();

    [RelayCommand]
    private void Toggle() => IsChosen = !IsChosen;
}

/// <summary>
/// "Find copies" window:the selected image on the left (with its basic information) and, on the right, a
/// folder browser to choose where to look and the copies found there: same name, or more than 90 % alike.
/// </summary>
public partial class SimilarSearchViewModel : ObservableObject
{
    /// <summary>Most results kept: a very common name (IMG_0001) could otherwise match thousands of files.</summary>
    public const int MaxResults = 500;

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private ImageItemViewModel? _source;

    // ── Face mode: the same window looks for photos of the same people instead of copies ──

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(IntroText), nameof(NoResultsText))]
    private bool _isFaceMode;

    public string Title => IsFaceMode ? L.T("Find this face") : L.T("Find copies");
    public string IntroText => IsFaceMode
        ? L.T("Choose where to search and press Search: photos where one of the chosen faces appears (90 % or more alike) will appear here.")
        : L.T("Choose where to search and press Search: copies with the same name or that look more than 90 % alike will appear here.");
    public string NoResultsText => IsFaceMode
        ? L.T("No photos with this face there. Try a larger folder or a whole drive.")
        : L.T("No copies found there. Try a larger folder or a whole drive.");

    public ObservableCollection<SourceFaceViewModel> Faces { get; } = new();
    [ObservableProperty] private string _facesStatus = string.Empty;
    [ObservableProperty] private double _faceFrameHeight = SourceFaceViewModel.FrameWidth;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchCommand))]
    private bool _isDetecting;

    public bool HasFaces => Faces.Count > 0;
    [ObservableProperty] private Bitmap? _preview;
    public ObservableCollection<SearchInfoRow> Info { get; } = new();

    /// <summary>Set by the main view model: folder picker, known fingerprints and where to save new ones.</summary>
    public Func<string, Task<string?>>? PickFolder { get; set; }
    private Func<string, IReadOnlyDictionary<string, ulong>>? _knownHashes;
    private Func<string, ImageItemViewModel>? _itemFor;

    /// <summary>Raised when the window closes (the main view gives back the selection it had).</summary>
    public event Action? Closed;
    private Action<IReadOnlyList<(string Path, ulong Hash)>>? _storeHashes;
    private HashSet<string> _excluded = new(StringComparer.OrdinalIgnoreCase);
    private ulong _sourceHash;

    // ── Folder browser ──

    /// <summary>Folder whose contents are listed; null = the list of drives («This PC»).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SearchTarget), nameof(SearchTargetText), nameof(CanGoUp))]
    [NotifyCanExecuteChangedFor(nameof(SearchCommand), nameof(GoUpCommand))]
    private string? _currentPath;

    [ObservableProperty] private string _pathText = string.Empty;
    [ObservableProperty] private string? _browserError;
    public ObservableCollection<FolderEntry> Entries { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SearchTarget), nameof(SearchTargetText))]
    [NotifyCanExecuteChangedFor(nameof(SearchCommand))]
    private FolderEntry? _selectedEntry;

    [ObservableProperty] private bool _includeSubfolders = true;

    /// <summary>Where the search runs: the folder or drive selected in the list, or else the one being browsed.</summary>
    public string? SearchTarget => SelectedEntry?.Path ?? CurrentPath;
    public string SearchTargetText => SearchTarget ?? L.T("Choose a drive or a folder");
    public bool CanGoUp => CurrentPath is not null;

    // ── Search ──

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SearchCommand))]
    private bool _isSearching;

    [ObservableProperty] private string _progress = string.Empty;
    [ObservableProperty] private bool _searched;
    public ObservableCollection<SimilarResultViewModel> Results { get; } = new();
    public bool NoResults => Searched && !IsSearching && Results.Count == 0;
    private CancellationTokenSource? _searchCts;

    partial void OnIsSearchingChanged(bool value) => OnPropertyChanged(nameof(NoResults));
    partial void OnSearchedChanged(bool value) => OnPropertyChanged(nameof(NoResults));

    public void Start(ImageItemViewModel item, HashSet<string> excluded,
        Func<string, IReadOnlyDictionary<string, ulong>> knownHashes, Action<IReadOnlyList<(string Path, ulong Hash)>> storeHashes,
        Func<string, ImageItemViewModel> itemFor, bool faces = false)
    {
        CancelSearch();
        ClearResults();
        ClearFaces();
        IsFaceMode = faces;
        Searched = false;
        Progress = string.Empty;
        _excluded = excluded;
        _knownHashes = knownHashes;
        _itemFor = itemFor;
        _storeHashes = storeHashes;
        Source = item;
        _sourceHash = item.Hash;

        Info.Clear();
        Info.Add(new(L.T("Name"), item.Name));
        Info.Add(new(L.T("Folder"), item.Folder));
        Info.Add(new(L.T("Format"), item.Format));
        Info.Add(new(L.T("File size"), item.SizeText));
        Info.Add(new(L.T("Modified"), item.Modified.ToString("g", L.Culture)));
        if (item.PixelWidth > 0) Info.Add(new(L.T("Dimensions"), $"{item.PixelWidth} × {item.PixelHeight} px"));

        SetPreview(item.Thumbnail, owned: false);
        _ = LoadPreviewAsync(item);
        if (faces) _ = DetectSourceFacesAsync(item);
        Navigate(Path.GetDirectoryName(item.Folder.TrimEnd('\\')) is { } parent ? parent : item.Folder);
        SelectedEntry = Entries.FirstOrDefault(e => string.Equals(e.Path, item.Folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
        IsOpen = true;
    }

    private Bitmap? _ownedPreview;

    private void SetPreview(Bitmap? bitmap, bool owned)
    {
        var previous = _ownedPreview;
        Preview = bitmap;
        _ownedPreview = owned ? bitmap : null;
        if (previous is not null && previous != bitmap) previous.Dispose();
    }

    private async Task LoadPreviewAsync(ImageItemViewModel item)
    {
        var bmp = item.IsVideo ? await ThumbnailLoader.LoadAsync(item.Path, 900) : await ThumbnailLoader.LoadFullAsync(item.Path, 1600);
        if (Source == item && bmp is not null) SetPreview(bmp, owned: true);
        else bmp?.Dispose();
        if (item.PixelWidth <= 0 && Source == item && await Task.Run(() => ThumbnailLoader.ReadSize(item.Path)) is { } size)
            Info.Add(new(L.T("Dimensions"), $"{size.Width} × {size.Height} px"));
        if (_sourceHash == 0 && !item.IsVideo)
        {
            _sourceHash = await Task.Run(() => DuplicateFinder.Hash(item.Path));
            if (_sourceHash != 0) _storeHashes?.Invoke([(item.Path, _sourceHash)]);
        }
    }

    /// <summary>Finds the faces of the image to look for, with a small crop of each one to choose from.</summary>
    private async Task DetectSourceFacesAsync(ImageItemViewModel item)
    {
        IsDetecting = true;
        FacesStatus = L.T("Looking for faces in this image…");
        try
        {
            var (faces, crops, aspect) = await Task.Run(() =>
            {
                using var bmp = ThumbnailLoader.DecodeOriented(item.Path, maxSide: FaceRecognizer.AnalysisSide);
                if (bmp is null) return ([], [], 1.0);
                var found = FaceRecognizer.Detect(bmp);
                return (found, found.Select(f => CropFace(bmp, f.Box)).ToArray(), (double)bmp.Height / bmp.Width);
            });
            if (Source != item)
            {
                foreach (var c in crops) c?.Dispose();
                return;
            }
            FaceFrameHeight = SourceFaceViewModel.FrameWidth * aspect;
            for (int i = 0; i < faces.Length; i++)
                Faces.Add(new SourceFaceViewModel(i + 1, faces[i], crops[i], FaceFrameHeight, OnChosenFacesChanged));
            OnPropertyChanged(nameof(HasFaces));
            FacesStatus = faces.Length switch
            {
                0 => L.T("No faces were found in this image."),
                1 => L.T("1 face found."),
                _ => L.F($"{faces.Length} faces found: click one to leave it out of the search."),
            };
        }
        catch (Exception ex)
        {
            // Missing models or ONNX Runtime, out of memory…: the window still works as a copy search would.
            if (Source == item) FacesStatus = L.F($"Face recognition isn't available: {ex.Message}");
        }
        finally
        {
            if (Source == item) IsDetecting = false;
        }
    }

    /// <summary>A square around the face with some room, 96 px.</summary>
    private static Bitmap? CropFace(SkiaSharp.SKBitmap source, FaceBox box)
    {
        double cx = (box.X + box.Width / 2) * source.Width, cy = (box.Y + box.Height / 2) * source.Height;
        double side = Math.Max(box.Width * source.Width, box.Height * source.Height) * 1.35;
        var rect = SkiaSharp.SKRectI.Round(new SkiaSharp.SKRect((float)(cx - side / 2), (float)(cy - side / 2), (float)(cx + side / 2), (float)(cy + side / 2)));
        rect.Intersect(new SkiaSharp.SKRectI(0, 0, source.Width, source.Height));
        if (rect.Width < 2 || rect.Height < 2) return null;
        using var crop = new SkiaSharp.SKBitmap(96, 96);
        using (var canvas = new SkiaSharp.SKCanvas(crop))
        using (var paint = new SkiaSharp.SKPaint { FilterQuality = SkiaSharp.SKFilterQuality.High })
            canvas.DrawBitmap(source, rect, new SkiaSharp.SKRect(0, 0, 96, 96), paint);
        return ThumbnailLoader.ToAvalonia(crop);
    }

    private void OnChosenFacesChanged() => SearchCommand.NotifyCanExecuteChanged();

    private void ClearFaces()
    {
        var old = Faces.ToList();
        Faces.Clear();
        foreach (var f in old) f.Crop?.Dispose();
        FacesStatus = string.Empty;
        IsDetecting = false;
        OnPropertyChanged(nameof(HasFaces));
    }

    // ── Browsing ──

    /// <summary>Lists the subfolders of <paramref name="path"/> (or the drives if null).</summary>
    public void Navigate(string? path)
    {
        BrowserError = null;
        var entries = new List<FolderEntry>();
        if (path is null)
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady) continue;
                    var letter = d.Name.TrimEnd('\\');
                    var label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? L.F($"Local Disk ({letter})") : $"{d.VolumeLabel} ({letter})";
                    entries.Add(new FolderEntry(label, d.RootDirectory.FullName, IsDrive: true));
                }
                catch (IOException) { /* a drive that went away meanwhile */ }
            }
        }
        else
        {
            try
            {
                var dir = new DirectoryInfo(path);
                if (!dir.Exists) { BrowserError = L.T("That folder doesn't exist."); return; }
                path = dir.FullName;
                entries.AddRange(dir.EnumerateDirectories()
                    .Where(d => (d.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
                    .OrderBy(d => d.Name, Comparer<string>.Create(MainWindowViewModel.Natural))
                    .Select(d => new FolderEntry(d.Name, d.FullName, IsDrive: false)));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                BrowserError = L.T("Windows doesn't allow opening this folder.");
                return;
            }
        }
        CurrentPath = path;
        PathText = path ?? string.Empty;
        Entries.Clear();
        foreach (var e in entries) Entries.Add(e);
        SelectedEntry = null;
    }

    [RelayCommand]
    private void OpenEntry(FolderEntry? entry)
    {
        if (entry is not null) Navigate(entry.Path);
    }

    [RelayCommand(CanExecute = nameof(CanGoUp))]
    private void GoUp()
    {
        if (CurrentPath is null) return;
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(CurrentPath));
        Navigate(parent); // a drive root has no parent: back to the drive list
    }

    [RelayCommand]
    private void GoToPath()
    {
        var text = PathText.Trim().Trim('"');
        Navigate(text.Length == 0 ? null : text);
    }

    [RelayCommand]
    private void GoToPlace(string place) => Navigate(place switch
    {
        "pictures" => ImageScanner.GetPicturesFolder(),
        "desktop" => ImageScanner.GetDesktopFolder(),
        "image" => Source?.Folder,
        _ => null,
    });

    [RelayCommand]
    private async Task PickSearchFolder()
    {
        if (PickFolder is not null && await PickFolder(L.T("Folder to search in")) is { } f) Navigate(f);
    }

    // ── Searching ──

    private bool CanSearch() => SearchTarget is not null && !IsSearching
        && (!IsFaceMode || (!IsDetecting && Faces.Any(f => f.IsChosen)));

    [RelayCommand(CanExecute = nameof(CanSearch))]
    private async Task Search()
    {
        if (Source is not { } source || SearchTarget is not { } root) return;
        CancelSearch();
        ClearResults();
        var cts = _searchCts = new CancellationTokenSource();
        var ct = cts.Token;
        IsSearching = true;
        Searched = true;
        Progress = L.T("Searching…");
        bool sub = IncludeSubfolders;
        var excluded = _excluded;
        var known = _knownHashes?.Invoke(root) ?? new Dictionary<string, ulong>();
        var computed = new System.Collections.Concurrent.ConcurrentBag<(string, ulong)>();
        int checkedCount = 0, found = 0;
        bool truncated = false;

        bool faceMode = IsFaceMode;
        var wanted = Faces.Where(f => f.IsChosen).Select(f => f.Face.Embedding).ToList();

        try
        {
            if (faceMode)
            {
                // Faces: every image is analysed (videos are skipped). Two at a time: decoding runs in parallel and
                // the recognizer itself already uses every core.
                await Task.Run(() =>
                {
                    var files = (sub
                            ? ImageScanner.Scan(root, excluded, ct).Select(f => f.FullName)
                            : Directory.EnumerateFiles(root).Where(p => ImageScanner.Extensions.Contains(Path.GetExtension(p))))
                        .Where(p => !ImageScanner.IsVideo(p));
                    Parallel.ForEach(files, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 2 }, file =>
                    {
                        if (SimilarSearch.IsSameFile(source.Path, file)) return;
                        var (best, matching) = FaceRecognizer.Compare(wanted, FaceRecognizer.Detect(file));
                        int n = Interlocked.Increment(ref checkedCount);
                        if (matching > 0)
                        {
                            if (Interlocked.Increment(ref found) > MaxResults) { truncated = true; cts.Cancel(); return; }
                            var match = new SimilarMatch(file, best, SameName: false, Faces: matching);
                            Dispatcher.UIThread.Post(() => { if (_searchCts == cts) AddResult(match); });
                        }
                        if (n % 5 == 0)
                            Dispatcher.UIThread.Post(() =>
                            {
                                if (_searchCts == cts) Progress = L.F($"Checked {n:N0} images · {Math.Min(found, MaxResults):N0} with this face…");
                            });
                    });
                }, ct);
            }
            else await SearchCopies();
        }
        catch (OperationCanceledException) { /* cancelled, closed, or the result limit was reached */ }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Progress = ex.Message; }
        catch (Exception ex) when (faceMode) { Progress = L.F($"Face recognition isn't available: {ex.Message}"); }
        finally
        {
            if (_storeHashes is { } store && !computed.IsEmpty) store(computed.ToList());
        }

        if (_searchCts != cts) return; // a newer search or the window closed
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background); // let posted results arrive
        _searchCts = null;
        IsSearching = false;
        int similar = Results.Count(r => r.LooksSame), byName = Results.Count(r => r.SameName);
        if (truncated) Progress = L.F($"Stopped at {MaxResults:N0} results: choose a smaller folder.");
        else if (cts.IsCancellationRequested) Progress = L.F($"Search stopped: {Results.Count:N0} found in {checkedCount:N0} files checked.");
        else if (faceMode)
            Progress = Results.Count == 0
                ? L.F($"No photos with this face among {checkedCount:N0} images.")
                : L.F($"{Results.Count:N0} photos with this face among {checkedCount:N0} images checked.");
        else
            Progress = Results.Count == 0
                ? L.F($"No copies among {checkedCount:N0} files.")
                : L.F($"{Results.Count:N0} found in {checkedCount:N0} files: {similar:N0} look the same, {byName:N0} have the same name.");
        OnPropertyChanged(nameof(NoResults));
        return;

        async Task SearchCopies()
        {
            // The source fingerprint may still be being computed (a big image): it's needed before comparing.
            if (_sourceHash == 0 && !source.IsVideo) _sourceHash = await Task.Run(() => DuplicateFinder.Hash(source.Path), ct);
            var sourceHash = _sourceHash;
            await Task.Run(() =>
            {
                var files = sub
                    ? ImageScanner.Scan(root, excluded, ct).Select(f => f.FullName)
                    : Directory.EnumerateFiles(root).Where(p => ImageScanner.Extensions.Contains(Path.GetExtension(p)));
                Parallel.ForEach(files, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2) }, file =>
                {
                    var match = SimilarSearch.Check(source.Path, sourceHash, file, p =>
                    {
                        if (known.TryGetValue(p, out var h)) return h;
                        h = DuplicateFinder.Hash(p);
                        if (h != 0) computed.Add((p, h));
                        return h;
                    });
                    int n = Interlocked.Increment(ref checkedCount);
                    if (match is not null)
                    {
                        if (Interlocked.Increment(ref found) > MaxResults) { truncated = true; cts.Cancel(); return; }
                        Dispatcher.UIThread.Post(() => { if (_searchCts == cts) AddResult(match); });
                    }
                    if (n % 50 == 0)
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (_searchCts == cts) Progress = L.F($"Checked {n:N0} files · {Math.Min(found, MaxResults):N0} found…");
                        });
                });
            }, ct);
        }
    }

    /// <summary>Inserted in order: the most alike first, then same-name-only matches.</summary>
    private void AddResult(SimilarMatch match)
    {
        if (_itemFor is null) return;
        var result = new SimilarResultViewModel(match, _itemFor(match.Path));
        int Score(SimilarResultViewModel r) => (r.LooksSame ? 1000 : 0) + r.Match.Similarity + (r.SameName ? 1 : 0);
        int i = 0;
        while (i < Results.Count && Score(Results[i]) >= Score(result)) i++;
        Results.Insert(i, result);
        result.LoadThumbnail();
        OnPropertyChanged(nameof(NoResults));
    }

    [RelayCommand]
    private void CancelSearch()
    {
        _searchCts?.Cancel();
    }

    // ── Keeping results in step with actions done on them (from the main selection bar) ──

    /// <summary>Indexed images that were deleted (null), moved or renamed (new item), or changed in place (same path).</summary>
    public void OnItemsReplaced(IReadOnlyDictionary<ImageItemViewModel, ImageItemViewModel?> replaced)
    {
        for (int i = Results.Count - 1; i >= 0; i--)
        {
            var r = Results[i];
            if (!replaced.TryGetValue(r.Item, out var fresh)) continue;
            r.Release();
            if (fresh is null) { Results.RemoveAt(i); continue; }
            var moved = new SimilarResultViewModel(r.Match with { Path = fresh.Path }, fresh);
            Results[i] = moved;
            moved.LoadThumbnail();
        }
        OnPropertyChanged(nameof(NoResults));
    }

    /// <summary>
    /// After any action: results whose file is gone (deleted, moved away) leave the list, and those modified on disk
    /// (rotated, cleaned) load their thumbnail again. Covers images that aren't in the index too.
    /// Returns the items that left.
    /// </summary>
    public List<ImageItemViewModel> Revalidate()
    {
        var gone = new List<ImageItemViewModel>();
        for (int i = Results.Count - 1; i >= 0; i--)
        {
            var r = Results[i];
            if (!File.Exists(r.Path))
            {
                r.Release();
                Results.RemoveAt(i);
                gone.Add(r.Item);
                continue;
            }
            DateTime written;
            try { written = File.GetLastWriteTimeUtc(r.Path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (written == r.Written) continue;
            r.Release();
            var fresh = new SimilarResultViewModel(r.Match, r.Item);
            Results[i] = fresh;
            fresh.LoadThumbnail();
        }
        OnPropertyChanged(nameof(NoResults));
        return gone;
    }

    private void ClearResults()
    {
        foreach (var r in Results) r.Release();
        Results.Clear();
        OnPropertyChanged(nameof(NoResults));
    }

    [RelayCommand]
    private void Close()
    {
        _searchCts?.Cancel();
        _searchCts = null;
        IsSearching = false;
        IsOpen = false;
        ClearResults();
        Source = null;
        ClearFaces();
        SetPreview(null, owned: false);
        Closed?.Invoke();
    }
}
