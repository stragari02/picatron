using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Picatron.Services;

namespace Picatron.ViewModels;

public enum DialogKind { None, Delete, Rotate, Resize, Rename, NewAlbum, Settings, Export, Strip, NewFolder, MoveFolder, Compare, RestoreElsewhere }

// Actions on the selection: delete, rotate, resize, rename, move, albums and analysis.
public partial class MainWindowViewModel
{
    /// <summary>Set by the view: opens the system folder picker and returns the chosen path.</summary>
    public Func<string, Task<string?>>? PickFolder { get; set; }

    public InspectorViewModel Inspector { get; } = new();

    [ObservableProperty] private bool _devMode;

    partial void OnDevModeChanged(bool value) => Inspector.Rerun(value);

    [ObservableProperty] private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDialogOpen), nameof(IsDeleteDialog), nameof(IsRotateDialog),
        nameof(IsResizeDialog), nameof(IsRenameDialog), nameof(IsNewAlbumDialog), nameof(IsSettingsDialog),
        nameof(IsExportDialog), nameof(IsStripDialog), nameof(IsNewFolderDialog), nameof(IsMoveFolderDialog),
        nameof(IsCompareDialog), nameof(IsRestoreElsewhereDialog), nameof(DialogWidth))]
    private DialogKind _dialog;

    public bool IsSettingsDialog => Dialog == DialogKind.Settings;
    public double DialogWidth => Dialog switch { DialogKind.Settings => 900, DialogKind.Compare => 600, _ => 480 };
    public bool IsExportDialog => Dialog == DialogKind.Export;
    public bool IsStripDialog => Dialog == DialogKind.Strip;

    public bool IsDialogOpen => Dialog != DialogKind.None;
    public bool IsDeleteDialog => Dialog == DialogKind.Delete;
    public bool IsRotateDialog => Dialog == DialogKind.Rotate;
    public bool IsResizeDialog => Dialog == DialogKind.Resize;
    public bool IsRenameDialog => Dialog == DialogKind.Rename;
    public bool IsNewAlbumDialog => Dialog == DialogKind.NewAlbum;

    [ObservableProperty] private string? _dialogError;

    // Editing actions don't apply to files in the recycle bin: there only restore and delete do.
    private bool CanAct() => HasSelection && !IsBusy && !IsRecycleMode;
    private bool CanDelete() => HasSelection && !IsBusy;

    private void NotifySelectionCommands()
    {
        AskDeleteCommand.NotifyCanExecuteChanged();
        RestoreSelectedCommand.NotifyCanExecuteChanged();
        RestoreSelectedToCommand.NotifyCanExecuteChanged();
        AskRotateCommand.NotifyCanExecuteChanged();
        OpenResizeCommand.NotifyCanExecuteChanged();
        OpenRenameCommand.NotifyCanExecuteChanged();
        MoveToFolderCommand.NotifyCanExecuteChanged();
        AnalyzeCommand.NotifyCanExecuteChanged();
        OpenNewAlbumForSelectionCommand.NotifyCanExecuteChanged();
        CompareCommand.NotifyCanExecuteChanged();
        OpenExportCommand.NotifyCanExecuteChanged();
        PrintCommand.NotifyCanExecuteChanged();
        AskStripCommand.NotifyCanExecuteChanged();
        CopyToClipboardCommand.NotifyCanExecuteChanged();
        OpenEditorCommand.NotifyCanExecuteChanged();
        ShowOnMapCommand.NotifyCanExecuteChanged();
        FindCopiesCommand.NotifyCanExecuteChanged();
        FindFacesCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsBusyChanged(bool value)
    {
        if (!value) RevalidateSearchResults();
        NotifySelectionCommands();
        NotifyUndo();
    }

    [RelayCommand]
    private void CloseDialog()
    {
        Dialog = DialogKind.None;
        DialogError = null;
        DeletePermanently = false;
    }

    private string Count(int n) => n == 1 ? L.T("1 image") : L.F($"{n:N0} images");

    // ── Delete (to the recycle bin) ─────────────────────────────────

    /// <summary>
    /// Ctrl held while the delete dialog is open (set by the view): the files are deleted for good instead of
    /// going to the recycle bin. Releasing Ctrl goes back to the recycle bin.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeletePrompt), nameof(DeleteTitle), nameof(DeleteButtonText))]
    private bool _deletePermanently;

    public string DeleteTitle => DeletePermanently ? L.T("Delete permanently") : L.T("Delete");
    public string DeleteButtonText => DeletePermanently ? L.T("Delete permanently") : L.T("Send to recycle bin");
    public string DeletePrompt => IsRecycleMode
        ? L.F($"Delete {Count(SelectionCount)} from the recycle bin permanently? They can't be recovered.")
        : DeletePermanently
        ? L.F($"Delete {Count(SelectionCount)} permanently? They won't go to the recycle bin and can't be recovered.")
        : L.F($"Send {Count(SelectionCount)} to the recycle bin? You can recover them from there.");

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private void AskDelete()
    {
        DeletePermanently = IsRecycleMode; // already in the recycle bin: the only way left is for good
        OnPropertyChanged(nameof(DeletePrompt));
        Dialog = DialogKind.Delete;
    }

    [RelayCommand]
    private async Task ConfirmDelete()
    {
        var items = GetSelectedItems();
        bool permanent = DeletePermanently; // as it was at the moment of the click
        Dialog = DialogKind.None;
        DeletePermanently = false;
        if (IsRecycleMode)
        {
            await DeleteRecycledAsync(items);
            return;
        }
        var busy = permanent ? L.F($"Deleting {Count(items.Count)} permanently…") : L.F($"Sending {Count(items.Count)} to the recycle bin…");
        await RunBusy(busy, async () =>
        {
            var paths = items.Select(i => i.Path).ToList();
            var deleted = (await Task.Run(() => permanent ? FileOperations.DeletePermanently(paths) : FileOperations.MoveToRecycleBin(paths)))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            ApplyFileChanges(items.Where(i => deleted.Contains(i.Path)).Select(i => (i, (string?)null)));
            int failed = items.Count - deleted.Count;
            Status = (permanent, failed == 0) switch
            {
                (true, true) => L.F($"{Count(deleted.Count)} deleted permanently."),
                (true, false) => L.F($"{Count(deleted.Count)} deleted permanently; {failed} couldn't be deleted (in use or no permission)."),
                (false, true) => L.F($"{Count(deleted.Count)} sent to the recycle bin. To recover them, open Catalogs → Recycle bin."),
                _ => L.F($"{Count(deleted.Count)} sent to the recycle bin; {failed} couldn't be deleted (in use or no permission)."),
            };
        });
        if (!permanent) _ = RefreshRecycleBinAsync(); // its counter in Catalogs
    }

    // ── Rotate ─────────────────────────────────────────────────────

    private bool _rotateClockwise;

    public string RotatePrompt
    {
        get
        {
            var items = GetSelectedItems();
            int unsupported = items.Count(i => !FileOperations.CanReencode(i.Path));
            var dir = _rotateClockwise ? "right" : "left";
            var text = L.F($"Rotate {Count(items.Count - unsupported)} 90° {dir}. JPG and PNG are rotated without quality loss ") +
                       L.T("and keep their metadata; WebP is recompressed. Can be undone with Ctrl+Z.");
            if (unsupported > 0) text += L.F($" {Count(unsupported)} in GIF/BMP/ICO can't be rotated and will be skipped.");
            return text;
        }
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void AskRotate(string direction)
    {
        _rotateClockwise = direction == "right";
        OnPropertyChanged(nameof(RotatePrompt));
        Dialog = DialogKind.Rotate;
    }

    [RelayCommand]
    private async Task ConfirmRotate()
    {
        var items = GetSelectedItems().Where(i => FileOperations.CanReencode(i.Path)).ToList();
        bool clockwise = _rotateClockwise;
        Dialog = DialogKind.None;
        await RunBusy(L.F($"Rotating {Count(items.Count)}…"), async () =>
        {
            var errors = new List<string>();
            var backups = new List<(string Path, string Backup)>();
            int lossless = 0;
            var done = await Task.Run(() =>
            {
                var ok = new List<ImageItemViewModel>();
                foreach (var item in items)
                {
                    try
                    {
                        var backup = Backup(item.Path);
                        if (FileOperations.Rotate(item.Path, clockwise)) lossless++;
                        backups.Add((item.Path, backup));
                        ok.Add(item);
                    }
                    catch (Exception ex) { errors.Add($"{item.Name}: {ex.Message}"); }
                }
                return ok;
            });
            ApplyFileChanges(done.Select(i => (i, (string?)i.Path)), reselect: true);
            PushRestoreUndo(L.F($"rotate {Count(done.Count)}"), backups);
            var msg = L.F($"{Count(done.Count)} rotated") + (lossless > 0 ? L.F($", {lossless} lossless") : "");
            Status = errors.Count == 0 ? msg + "." : L.F($"{msg}; errors: {string.Join("; ", errors.Take(3))}");
        });
    }

    // ── Resized copies ───────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResizePreview), nameof(ResizeModeIndex))]
    private bool _resizeByPercent;

    /// <summary>For the dropdown: 0 = longest side in pixels, 1 = percentage.</summary>
    public int ResizeModeIndex
    {
        get => ResizeByPercent ? 1 : 0;
        set => ResizeByPercent = value == 1;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResizePreview))]
    private string _resizeValue = "1280";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResizePreview))]
    private string _resizePattern = "{name}_{width}px";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResizeFolderText))]
    private string? _resizeFolder;

    public string ResizeFolderText => ResizeFolder ?? L.T("The same folder as each image");

    public string ResizePreview
    {
        get
        {
            if (Current is not { } sample) return string.Empty;
            if (!TryParseResize(out var value)) return L.T("Enter a number greater than 0.");
            var dims = ThumbnailLoader.ReadSize(sample.Path);
            if (dims is null) return string.Empty;
            var mode = ResizeByPercent ? FileOperations.ResizeMode.Percent : FileOperations.ResizeMode.LongestSide;
            var target = FileOperations.TargetSize(dims.Value.Width, dims.Value.Height, mode, value);
            if (target is null) return L.F($"Example: «{sample.Name}» ({dims.Value.Width}×{dims.Value.Height}) is already smaller; it will be skipped.");
            var ext = FileOperations.CanReencode(sample.Path) ? Path.GetExtension(sample.Path) : ".png";
            var name = FileOperations.SanitizeFileName(ResizePattern
                .Replace("{name}", Path.GetFileNameWithoutExtension(sample.Path))
                .Replace("{width}", target.Value.Width.ToString())
                .Replace("{height}", target.Value.Height.ToString())
                .Replace("{n}", "1"));
            return L.F($"Example: «{sample.Name}» → «{name}{ext}» ({target.Value.Width}×{target.Value.Height})");
        }
    }

    private bool TryParseResize(out double value) =>
        double.TryParse(ResizeValue, NumberStyles.Float, CultureInfo.CurrentCulture, out value) && value > 0;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void OpenResize()
    {
        DialogError = null;
        OnPropertyChanged(nameof(ResizePreview));
        Dialog = DialogKind.Resize;
    }

    [RelayCommand]
    private void SetResizePreset(string value)
    {
        ResizeByPercent = value.EndsWith('%');
        ResizeValue = value.TrimEnd('%');
    }

    [RelayCommand]
    private async Task PickResizeFolder()
    {
        if (PickFolder is null) return;
        if (await PickFolder(L.T("Folder for the resized copies")) is { } folder) ResizeFolder = folder;
    }

    [RelayCommand]
    private void ResetResizeFolder() => ResizeFolder = null;

    [RelayCommand]
    private async Task ConfirmResize()
    {
        if (!TryParseResize(out var value) || (ResizeByPercent && value >= 100))
        {
            DialogError = ResizeByPercent ? L.T("The percentage must be between 1 and 99.") : L.T("Enter a size in pixels greater than 0.");
            return;
        }
        if (string.IsNullOrWhiteSpace(ResizePattern))
        {
            DialogError = L.T("Enter a name pattern.");
            return;
        }
        var items = GetSelectedItems();
        var mode = ResizeByPercent ? FileOperations.ResizeMode.Percent : FileOperations.ResizeMode.LongestSide;
        var pattern = ResizePattern;
        var folder = ResizeFolder;
        Dialog = DialogKind.None;

        await RunBusy(L.F($"Creating {Count(items.Count)} resized…"), async () =>
        {
            var errors = new List<string>();
            int skipped = 0;
            var created = await Task.Run(() =>
            {
                var paths = new List<string>();
                int n = 1;
                foreach (var item in items)
                {
                    try
                    {
                        var p = FileOperations.CreateResizedCopy(item.Path, mode, value, pattern, folder, n++);
                        if (p is null) skipped++;
                        else paths.Add(p);
                    }
                    catch (Exception ex) { errors.Add($"{item.Name}: {ex.Message}"); }
                }
                return paths;
            });
            AddNewFiles(created);
            if (created.Count > 0)
                PushUndo(L.F($"create {Count(created.Count)} resized"), async () =>
                {
                    var removed = (await Task.Run(() => FileOperations.MoveToRecycleBin(created))).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    ApplyFileChanges(removed.Select(ItemByPath).Where(i => i is not null).Select(i => (i!, (string?)null)));
                    return L.F($"Undone: {Count(removed.Count)} copy(ies) sent to the recycle bin.");
                });
            var msg = L.F($"{Count(created.Count)} created");
            if (skipped > 0) msg += L.F($"; {skipped} skipped because they're already smaller");
            if (errors.Count > 0) msg += L.F($"; errors: {string.Join("; ", errors.Take(3))}");
            Status = msg + ".";
        });
    }

    // ── Batch rename ────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RenamePreview))]
    private string _renameBase = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RenamePreview))]
    private string _renameStart = "1";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RenamePreview))]
    private string _renameDigits = "3";

    private bool TryRenameParams(out string baseName, out int start, out int digits)
    {
        baseName = FileOperations.SanitizeFileName(RenameBase);
        bool ok = int.TryParse(RenameStart, out start) & int.TryParse(RenameDigits, out digits);
        return ok && baseName.Length > 0 && start >= 0 && digits is >= 1 and <= 9;
    }

    private string NewName(ImageItemViewModel item, string baseName, int number, int digits) =>
        $"{baseName} {number.ToString(new string('0', digits))}{Path.GetExtension(item.Path).ToLowerInvariant()}";

    public string RenamePreview
    {
        get
        {
            if (!TryRenameParams(out var b, out var s, out var d)) return L.T("Enter a base name, a starting number and 1 to 9 digits.");
            var items = GetSelectedItems();
            var examples = items.Take(3).Select((item, i) => $"«{item.Name}» → «{NewName(item, b, s + i, d)}»");
            return string.Join("\n", examples) + (items.Count > 3 ? L.F($"\n… and {items.Count - 3} more") : "");
        }
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void OpenRename()
    {
        DialogError = null;
        if (RenameBase.Length == 0 && Current is { } c) RenameBase = Path.GetFileNameWithoutExtension(c.Name);
        OnPropertyChanged(nameof(RenamePreview));
        Dialog = DialogKind.Rename;
    }

    [RelayCommand]
    private async Task ConfirmRename()
    {
        if (!TryRenameParams(out var baseName, out var start, out var digits))
        {
            DialogError = L.T("Check the name, the starting number and the digits.");
            return;
        }
        var items = GetSelectedItems();
        var plan = items.Select((item, i) => (Item: item, Target: Path.Combine(item.Folder, NewName(item, baseName, start + i, digits)))).ToList();

        // Conflicts: a target that already exists and isn't one of the images being renamed.
        var sources = items.Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var clash = plan.FirstOrDefault(p => File.Exists(p.Target) && !sources.Contains(p.Target));
        if (clash.Item is not null)
        {
            DialogError = L.F($"«{Path.GetFileName(clash.Target)}» already exists in {clash.Item.Folder}. Choose another base name.");
            return;
        }
        Dialog = DialogKind.None;

        await RunBusy(L.F($"Renaming {Count(items.Count)}…"), async () =>
        {
            var errors = new List<string>();
            var done = await Task.Run(() =>
            {
                // Two steps (temporary names first) so names can be swapped between selected images.
                var temp = new List<(ImageItemViewModel Item, string Temp, string Target)>();
                foreach (var (item, target) in plan)
                {
                    if (item.Path.Equals(target, StringComparison.Ordinal)) continue;
                    var tmp = Path.Combine(item.Folder, $".picatron-{Guid.NewGuid():N}{Path.GetExtension(item.Path)}");
                    try { File.Move(item.Path, tmp); temp.Add((item, tmp, target)); }
                    catch (Exception ex) { errors.Add($"{item.Name}: {ex.Message}"); }
                }
                var ok = new List<(ImageItemViewModel, string?)>();
                foreach (var (item, tmp, target) in temp)
                {
                    try { File.Move(tmp, target); ok.Add((item, target)); }
                    catch (Exception ex)
                    {
                        errors.Add($"{item.Name}: {ex.Message}");
                        try { File.Move(tmp, item.Path); } catch { ok.Add((item, tmp)); }
                    }
                }
                return ok;
            });
            PushMoveUndo(L.F($"rename {Count(done.Count)}"), done.Where(d => d.Item2 is not null).Select(d => (d.Item1.Path, d.Item2!)).ToList());
            ApplyFileChanges(done, reselect: true);
            Status = errors.Count == 0 ? L.F($"{Count(done.Count)} renamed.") : L.F($"{Count(done.Count)} renamed; errors: {string.Join("; ", errors.Take(3))}");
        });
    }

    // ── Move to folder ──────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task MoveToFolder()
    {
        if (PickFolder is null) return;
        var items = GetSelectedItems();
        var folder = await PickFolder(L.F($"Move {Count(items.Count)} to…"));
        if (folder is null) return;

        await RunBusy(L.F($"Moving {Count(items.Count)}…"), async () =>
        {
            var errors = new List<string>();
            int renamed = 0;
            var done = await Task.Run(() =>
            {
                var ok = new List<(ImageItemViewModel, string?)>();
                foreach (var item in items)
                {
                    if (string.Equals(item.Folder, folder.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) continue;
                    var target = FileOperations.UniquePath(Path.Combine(folder, item.Name));
                    if (Path.GetFileName(target) != item.Name) renamed++;
                    try { File.Move(item.Path, target); ok.Add((item, target)); }
                    catch (Exception ex) { errors.Add($"{item.Name}: {ex.Message}"); }
                }
                return ok;
            });
            PushMoveUndo(L.F($"move {Count(done.Count)}"), done.Select(d => (d.Item1.Path, d.Item2!)).ToList());
            ApplyFileChanges(done);
            var msg = L.F($"{Count(done.Count)} moved to {folder}");
            if (renamed > 0) msg += L.F($" ({renamed} with another name because one with the same name already existed)");
            if (errors.Count > 0) msg += L.F($"; errors: {string.Join("; ", errors.Take(3))}");
            Status = msg + ".";
        });
    }

    // ── Albums from the selection ─────────────────────────────────

    [ObservableProperty] private string _selectionAlbumName = string.Empty;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void OpenNewAlbumForSelection()
    {
        SelectionAlbumName = string.Empty;
        DialogError = null;
        Dialog = DialogKind.NewAlbum;
    }

    [RelayCommand]
    private void ConfirmNewAlbumForSelection()
    {
        var name = SelectionAlbumName.Trim();
        if (name.Length == 0) { DialogError = L.T("Enter a name."); return; }
        if (_albums.Any(a => a.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)))
        {
            DialogError = L.T("An album with that name already exists.");
            return;
        }
        var snapshot = SnapshotAlbums();
        var album = new Album { Name = name };
        foreach (var item in _selection) album.Paths.Add(item.Path);
        _albums.Add(album);
        if (!SaveAlbums()) { _albums.Remove(album); return; }
        PushAlbumUndo(L.F($"create the album «{name}»"), snapshot);
        Dialog = DialogKind.None;
        RebuildCatalogs();
        Status = L.F($"Album «{name}» created with {Count(album.Paths.Count)}.");
    }

    public void AddSelectionToAlbum(Album album)
    {
        var snapshot = SnapshotAlbums();
        var added = _selection.Where(i => album.Paths.Add(i.Path)).ToList();
        if (added.Count == 0) { Status = L.F($"They were all already in «{album.Name}»."); return; }
        if (!SaveAlbums()) { foreach (var i in added) album.Paths.Remove(i.Path); return; }
        PushAlbumUndo(L.F($"add {Count(added.Count)} to «{album.Name}»"), snapshot);
        RebuildCatalogs();
        Status = L.F($"{Count(added.Count)} added to «{album.Name}».");
    }

    public void RemoveSelectionFromAlbum(Album album)
    {
        var snapshot = SnapshotAlbums();
        var removed = _selection.Where(i => album.Paths.Remove(i.Path)).ToList();
        if (removed.Count == 0) return;
        if (!SaveAlbums()) { foreach (var i in removed) album.Paths.Add(i.Path); return; }
        PushAlbumUndo(L.F($"remove {Count(removed.Count)} from «{album.Name}»"), snapshot);
        RebuildCatalogs(reapplyFilter: true);
        Status = L.F($"{Count(removed.Count)} removed from «{album.Name}».");
    }

    // ── Analysis ──────────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Analyze()
    {
        Inspector.PickFolder = PickFolder;
        Inspector.Start(GetSelectedItems(), DevMode);
    }

    // ── Apply file changes to the index ────────────────────

    private async Task RunBusy(string message, Func<Task> work)
    {
        IsBusy = true;
        Status = message;
        try { await work(); }
        catch (Exception ex) { Status = $"Error: {ex.Message}"; }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Reflects in the index, the tree, the albums and the gallery that some files were deleted (new path null),
    /// moved or renamed (another path) or modified (same path). Modifies the gallery in place so the
    /// scroll position isn't lost.
    /// </summary>
    private void ApplyFileChanges(IEnumerable<(ImageItemViewModel Old, string? NewPath)> changes, bool reselect = false)
    {
        var replaced = new Dictionary<ImageItemViewModel, ImageItemViewModel?>();
        bool albumsChanged = false;
        var index = new Dictionary<ImageItemViewModel, int>();
        for (int i = 0; i < _all.Count; i++) index[_all[i]] = i;

        foreach (var (old, newPath) in changes)
        {
            if (!index.TryGetValue(old, out var at))
            {
                // A Find copies result outside the index (renamed, moved, deleted from there): it follows its file.
                if (SimilarSearch.IsOpen && SimilarSearch.Results.Any(r => r.Item == old))
                {
                    old.IsSelected = false;
                    ImageItemViewModel? moved = null;
                    if (newPath is not null && File.Exists(newPath))
                        moved = _byPath.GetValueOrDefault(newPath) ?? new ImageItemViewModel(new FileInfo(newPath));
                    MoveNotes(old, moved);
                    replaced[old] = moved;
                }
                continue;
            }
            old.ReleaseThumbnail();
            old.IsSelected = false;
            _tree.AddImages(old.Folder, -1);

            _byPath.Remove(old.Path);
            ImageItemViewModel? fresh = null;
            if (newPath is not null && File.Exists(newPath) && !_byPath.ContainsKey(newPath))
            {
                fresh = new ImageItemViewModel(new FileInfo(newPath));
                _all[at] = fresh;
                _byPath[fresh.Path] = fresh;
                _tree.AddImages(fresh.Folder, +1);
            }
            foreach (var album in _albums)
            {
                if (!album.Paths.Remove(old.Path)) continue;
                albumsChanged = true;
                if (fresh is not null) album.Paths.Add(fresh.Path);
            }
            MoveNotes(old, fresh);
            replaced[old] = fresh;
        }

        if (replaced.Values.Any(v => v is null))
            _all.RemoveAll(i => replaced.TryGetValue(i, out var f) && f is null);

        for (int i = Images.Count - 1; i >= 0; i--)
        {
            if (!replaced.TryGetValue(Images[i], out var fresh)) continue;
            if (fresh is not null && Matches(fresh)) Images[i] = fresh;
            else Images.RemoveAt(i);
        }

        if (albumsChanged) SaveAlbums();
        _library.Save();
        _indexDirty = true;

        // The selection is kept: changed images switch to their new version and deleted ones leave it.
        // With reselect, all the ones just modified also end up selected.
        var visible = Images.ToHashSet();
        // With the Find copies window open, its results count as visible (they're what's selected there).
        if (SimilarSearch.IsOpen)
        {
            SimilarSearch.OnItemsReplaced(replaced);
            visible.UnionWith(SimilarSearch.Results.Select(r => r.Item));
        }
        var keep = _selection
            .Select(s => replaced.TryGetValue(s, out var f) ? f : s)
            .Where(s => s is not null && visible.Contains(s)).Cast<ImageItemViewModel>();
        if (reselect) keep = keep.Concat(replaced.Values.Where(v => v is not null && visible.Contains(v)).Cast<ImageItemViewModel>());
        var newSelection = keep.Distinct().ToList();
        // If the viewer shows an image that just changed on disk, it switches to its new version.
        if (Selected is not null && replaced.TryGetValue(Selected, out var viewerFresh) && viewerFresh is not null)
            Selected = viewerFresh;
        var newCurrent = Current is not null && replaced.TryGetValue(Current, out var c) ? c : Current;
        SetSelection(newSelection, newCurrent is not null && visible.Contains(newCurrent) ? newCurrent : newSelection.LastOrDefault());
        _matchCount = _all.Count(Matches);
        RebuildCatalogs();
    }

    /// <summary>Adds new files to the index (resized copies, changes detected on disk…).</summary>
    private void AddNewFiles(IEnumerable<string> paths)
    {
        var items = paths.Where(File.Exists).Select(p => new ImageItemViewModel(new FileInfo(p))).ToList();
        if (items.Count == 0) return;
        AddItems(items);
        RebuildCatalogs();
    }
}
