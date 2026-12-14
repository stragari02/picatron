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

    /// <summary>«97 % similar · same name»</summary>
    public string MatchText
    {
        get
        {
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

/// <summary>
/// "Find copies" window: the selected image on the left (with its basic information) and, on the right, a
/// folder browser to choose where to look and the copies found there: same name, or more than 90 % alike.
/// </summary>
public partial class SimilarSearchViewModel : ObservableObject
{
    /// <summary>Most results kept: a very common name (IMG_0001) could otherwise match thousands of files.</summary>
    public const int MaxResults = 500;

    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private ImageItemViewModel? _source;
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
        Func<string, ImageItemViewModel> itemFor)
    {
        CancelSearch();
        ClearResults();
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

    private bool CanSearch() => SearchTarget is not null && !IsSearching;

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

        try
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
        catch (OperationCanceledException) { /* cancelled, closed, or the result limit was reached */ }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Progress = ex.Message; }
        finally
        {
            if (_storeHashes is { } store && !computed.IsEmpty) store(computed.ToList());
        }

        if (_searchCts != cts) return; // a newer search or the window closed
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background); // let posted results arrive
        _searchCts = null;
        IsSearching = false;
        int similar = Results.Count(r => r.LooksSame), byName = Results.Count(r => r.SameName);
        Progress = truncated
            ? L.F($"Stopped at {MaxResults:N0} results: choose a smaller folder.")
            : cts.IsCancellationRequested
                ? L.F($"Search stopped: {Results.Count:N0} found in {checkedCount:N0} files checked.")
                : Results.Count == 0
                    ? L.F($"No copies among {checkedCount:N0} files.")
                    : L.F($"{Results.Count:N0} found in {checkedCount:N0} files: {similar:N0} look the same, {byName:N0} have the same name.");
        OnPropertyChanged(nameof(NoResults));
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
        SetPreview(null, owned: false);
        Closed?.Invoke();
    }
}
