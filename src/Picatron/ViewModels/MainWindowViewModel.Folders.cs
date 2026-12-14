using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Picatron.Services;

namespace Picatron.ViewModels;

// New folders from the folder tree (its context menu and the button next to its title).
public partial class MainWindowViewModel
{
    /// <summary>Folder the new one is created in.</summary>
    [ObservableProperty] private FolderNodeViewModel? _newFolderParent;
    [ObservableProperty] private string _newFolderName = string.Empty;

    public bool IsNewFolderDialog => Dialog == DialogKind.NewFolder;

    /// <summary>Asks for the name of a new folder inside <paramref name="parent"/> (or the selected folder).</summary>
    [RelayCommand]
    private void OpenNewFolder(FolderNodeViewModel? parent)
    {
        parent ??= SelectedFolder;
        if (parent is null)
        {
            Status = L.T("Choose a folder in the tree first.");
            return;
        }
        NewFolderParent = parent;
        NewFolderName = L.T("New folder");
        DialogError = null;
        Dialog = DialogKind.NewFolder;
    }

    [RelayCommand]
    private void ConfirmNewFolder()
    {
        if (NewFolderParent is not { } parent) return;
        var name = NewFolderName.Trim();
        if (ValidateFolderName(name) is { } problem)
        {
            DialogError = problem;
            return;
        }
        var path = Path.Combine(parent.Path, name);
        if (Directory.Exists(path) || File.Exists(path))
        {
            DialogError = L.F($"«{name}» already exists in this folder.");
            return;
        }
        try
        {
            Directory.CreateDirectory(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            DialogError = ex is UnauthorizedAccessException
                ? L.T("Windows doesn't allow creating folders here.")
                : L.F($"The folder couldn't be created: {ex.Message}");
            return;
        }

        Dialog = DialogKind.None;
        // The tree only lists folders with images: the new (empty) one is pinned so it stays visible.
        _tree.Pin(path);
        var node = _tree.Ensure(path);
        parent.IsExpanded = true;
        FolderTree.Reveal(node);
        SelectedFolder = node;
        Status = L.F($"Folder «{name}» created in {parent.Name}.");
    }

    // ── Moving folders: drag and drop in the tree (Ctrl = copy) ──

    private (List<string> Sources, FolderNodeViewModel Target, bool Copy)? _pendingFolderMove;
    [ObservableProperty] private string _moveFolderTitle = string.Empty;
    [ObservableProperty] private string _moveFolderPrompt = string.Empty;
    [ObservableProperty] private string _moveFolderButton = string.Empty;

    public bool IsMoveFolderDialog => Dialog == DialogKind.MoveFolder;

    /// <summary>Folders Picatron is built around (indexed roots, Pictures, Desktop): they can be copied but not moved.</summary>
    private bool IsProtectedFolder(string path) =>
        _roots.Any(r => SamePath(r, path)) || SamePath(path, PicturesFolder) || DesktopFolders.Any(d => SamePath(d, path));

    /// <summary>Null if the folder can be dropped on <paramref name="target"/>; otherwise why not. Used while dragging.</summary>
    public string? CheckFolderDrop(string source, FolderNodeViewModel target, bool copy)
    {
        if (!copy && IsProtectedFolder(source)) return L.F($"«{Path.GetFileName(source.TrimEnd('\\'))}» can't be moved (Picatron needs it there); hold Ctrl to copy it.");
        return FolderOperations.CheckMove(source, target.Path);
    }

    /// <summary>Folders dropped on a tree folder: asks before moving (or copying) them.</summary>
    public void AskFolderDrop(IReadOnlyList<string> folders, FolderNodeViewModel target, bool copy)
    {
        var problems = folders.Select(f => CheckFolderDrop(f, target, copy)).ToList();
        var valid = folders.Where((_, i) => problems[i] is null).ToList();
        if (valid.Count == 0)
        {
            Status = problems.FirstOrDefault(p => p is not null) ?? string.Empty;
            return;
        }
        int images = _all.Count(i => valid.Any(f => IsUnder(i.Path, f)));
        var what = valid.Count == 1 ? $"«{Path.GetFileName(valid[0].TrimEnd('\\'))}»" : L.F($"{valid.Count} folders");
        var contents = images == 0 ? string.Empty : " " + L.F($"({images:N0} images and videos)");
        MoveFolderTitle = copy ? L.T("Copy folder") : L.T("Move folder");
        MoveFolderButton = copy ? L.T("Copy") : L.T("Move");
        MoveFolderPrompt = (copy ? L.F($"Copy {what}{contents} into «{target.Name}»?") : L.F($"Move {what}{contents} into «{target.Name}»?"))
                           + " " + L.T("It can be undone with Ctrl+Z.");
        _pendingFolderMove = (valid, target, copy);
        DialogError = null;
        Dialog = DialogKind.MoveFolder;
    }

    [RelayCommand]
    private async Task ConfirmFolderMove()
    {
        if (_pendingFolderMove is not { } pending) return;
        _pendingFolderMove = null;
        Dialog = DialogKind.None;
        var (sources, target, copy) = pending;
        var verb = copy ? L.T("Copying") : L.T("Moving");
        await RunBusy(L.F($"{verb} {sources.Count} folder(s) to {target.Path}…"), async () =>
        {
            var errors = new List<string>();
            var done = await Task.Run(() =>
            {
                var ok = new List<(string From, string To)>();
                foreach (var source in sources)
                {
                    try { ok.Add((source, copy ? FolderOperations.Copy(source, target.Path) : FolderOperations.Move(source, target.Path))); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        errors.Add($"{Path.GetFileName(source.TrimEnd('\\'))}: {ex.Message}");
                    }
                }
                return ok;
            });
            foreach (var (from, to) in done) await AfterFolderMovedAsync(from, to, copy);
            target.IsExpanded = true;
            FolderTree.Reveal(target);

            if (copy)
            {
                var copies = done.Select(d => d.To).ToList();
                PushUndo(L.F($"copy {copies.Count} folder(s)"), async () =>
                {
                    await Task.Run(() => FileOperations.MoveToRecycleBin(copies));
                    var gone = copies.Where(c => !Directory.Exists(c)).ToList();
                    ApplyFileChanges(_all.Where(i => gone.Any(c => IsUnder(i.Path, c))).Select(i => (i, (string?)null)).ToList());
                    foreach (var c in gone) _tree.MoveFolder(c, null);
                    return L.F($"Undone: {gone.Count} folder copy(ies) sent to the recycle bin.");
                });
            }
            else PushFolderMoveUndo(done);

            var names = string.Join(", ", done.Select(d => $"«{Path.GetFileName(d.To)}»"));
            var msg = done.Count == 0 ? string.Empty : copy ? L.F($"{names} copied to {target.Name}.") : L.F($"{names} moved to {target.Name}.");
            Status = errors.Count == 0 ? msg : L.F($"{msg} Errors: {string.Join("; ", errors.Take(3))}").Trim();
        });
    }

    private void PushFolderMoveUndo(List<(string From, string To)> moves)
    {
        if (moves.Count == 0) return;
        PushUndo(L.F($"move {moves.Count} folder(s)"), async () =>
        {
            var back = await Task.Run(() =>
            {
                var ok = new List<(string Now, string Back)>();
                foreach (var (from, to) in Enumerable.Reverse(moves))
                {
                    if (!Directory.Exists(to)) continue;
                    var dest = FolderOperations.UniqueFolderPath(from);
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        FolderOperations.MoveTo(to, dest);
                        ok.Add((to, dest));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* stays where it is */ }
                }
                return ok;
            });
            foreach (var (now, dest) in back) await AfterFolderMovedAsync(now, dest, copy: false);
            return L.F($"Undone: {back.Count} folder(s) returned to their place.");
        });
    }

    /// <summary>
    /// Brings the index, the tree, the albums and the gallery up to date after a folder moved (or was copied)
    /// from <paramref name="from"/> to <paramref name="to"/>.
    /// </summary>
    private async Task AfterFolderMovedAsync(string from, string to, bool copy)
    {
        string? selected = SelectedFolder?.Path;
        if (!copy)
        {
            // Indexed images keep their ratings, tags and albums: same as moving them one by one.
            var moved = _all.Where(i => IsUnder(i.Path, from)).Select(i => (i, (string?)FolderOperations.Rebase(i.Path, from, to))).ToList();
            if (moved.Count > 0) ApplyFileChanges(moved);
            _tree.MoveFolder(from, to);
        }
        // Files that weren't indexed (a folder from Explorer, or the copies) are added.
        var excluded = _excluded;
        var found = await Task.Run(() => ImageScanner.IsExcludedFolder(to, excluded)
            ? new List<string>()
            : ImageScanner.Scan(to, excluded).Select(f => f.FullName).ToList());
        AddNewFiles(found.Where(p => !_byPath.ContainsKey(p)));
        // An empty folder would vanish from the tree (it only lists folders with images): it's pinned.
        if (!_all.Any(i => IsUnder(i.Path, to))) _tree.Pin(to);
        var node = _tree.Ensure(to);

        if (!copy && selected is not null && IsUnder(selected, from))
        {
            var now = _tree.Find(FolderOperations.Rebase(selected, from, to)) ?? node;
            FolderTree.Reveal(now);
            SelectedFolder = now;
        }
    }

    /// <summary>Null if the name can be used for a folder on Windows; otherwise why not.</summary>
    internal static string? ValidateFolderName(string name)
    {
        if (name.Length == 0) return L.T("Write a name for the folder.");
        if (name is "." or "..") return L.T("That name isn't valid for a folder.");
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.IndexOfAny(['<', '>', ':', '"', '/', '\\', '|', '?', '*']) >= 0)
            return L.T("A folder name can't contain \\ / : * ? \" < > |");
        if (name.EndsWith('.')) return L.T("A folder name can't end with a dot.");
        var stem = name.Split('.')[0].ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3])))
            return L.T("That name is reserved by Windows.");
        if (name.Length > 200) return L.T("The name is too long.");
        return null;
    }
}
