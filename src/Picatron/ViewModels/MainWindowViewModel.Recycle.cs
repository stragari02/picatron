using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using Picatron.Services;

namespace Picatron.ViewModels;

// Recycle bin view: a catalog that shows the images and videos in the Windows recycle bin, to restore them to
// their folder or delete them for good.
public partial class MainWindowViewModel
{
    /// <summary>Items of the recycle bin (read when the catalog is opened and after deleting).</summary>
    private List<ImageItemViewModel> _recycled = new();
    private int _recycleCount = -1;
    private bool _recycleLoading;

    public bool IsRecycleMode => SelectedCatalog?.Key == CatalogViewModel.RecycleKey;

    /// <summary>Text under «Nothing here» when the gallery is empty.</summary>
    public string GalleryEmptyText => IsRecycleMode && !HasActiveFilters
        ? L.T("The recycle bin has no images or videos.")
        : L.T("No images match this filter.");

    /// <summary>Reads the recycle bin again (in the background) and refreshes its counter and, if open, the gallery.</summary>
    private async Task RefreshRecycleBinAsync()
    {
        if (!RecycleBin.IsSupported || _recycleLoading) return;
        _recycleLoading = true;
        try
        {
            var files = await Task.Run(RecycleBin.List);
            var known = _recycled.Where(i => i.Recycled is not null).ToDictionary(i => i.Path, StringComparer.OrdinalIgnoreCase);
            // Same file as before → same item (keeps its thumbnail and selection).
            _recycled = files.Select(f => known.TryGetValue(f.DataPath, out var old) ? old : new ImageItemViewModel(f)).ToList();
            foreach (var gone in known.Values.Except(_recycled)) gone.ReleaseThumbnail();
            _recycleCount = _recycled.Count;
            var status = Status; // only the counter changes: the message on screen stays
            RebuildCatalogs(reapplyFilter: IsRecycleMode);
            if (!IsRecycleMode) Status = status;
        }
        finally { _recycleLoading = false; }
    }

    private void OnRecycleModeChanged(bool refresh)
    {
        OnPropertyChanged(nameof(IsRecycleMode));
        OnPropertyChanged(nameof(GalleryEmptyText));
        NotifySelectionCommands();
        RestoreSelectedCommand.NotifyCanExecuteChanged();
        RestoreSelectedToCommand.NotifyCanExecuteChanged();
        if (IsRecycleMode && refresh) _ = RefreshRecycleBinAsync();
    }

    private bool CanRestore() => IsRecycleMode && HasSelection && !IsBusy;

    /// <summary>
    /// Puts the selected files back in their folders and adds them to the gallery again. Those that can't go back
    /// (their drive isn't connected, the folder can't be created, no permission…) stay in the bin and a dialog
    /// offers to restore them to another folder or drive.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRestore))]
    private async Task RestoreSelected()
    {
        var items = GetSelectedItems().Where(i => i.Recycled is not null).ToList();
        if (items.Count == 0) return;
        var (restored, failed) = await RestoreAsync(items, folder: null);
        if (failed.Count == 0)
        {
            Status = L.F($"{Count(restored)} restored to their folder.");
            return;
        }
        _restorePending = failed.Select(f => f.Item).ToList();
        RestoreElsewherePrompt = RestorePrompt(restored, failed);
        Dialog = DialogKind.RestoreElsewhere;
    }

    /// <summary>Restores the selected files into a folder or drive chosen now, instead of where they were.</summary>
    [RelayCommand(CanExecute = nameof(CanRestore))]
    private async Task RestoreSelectedTo()
    {
        var items = GetSelectedItems().Where(i => i.Recycled is not null).ToList();
        if (items.Count == 0 || PickFolder is null) return;
        if (await PickFolder(L.T("Folder or drive to restore into")) is not { } folder) return;
        await RestoreIntoAsync(items, folder);
    }

    // ── Restoring elsewhere when the original folder isn't available ──

    private List<ImageItemViewModel> _restorePending = new();
    public bool IsRestoreElsewhereDialog => Dialog == DialogKind.RestoreElsewhere;
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty] private string _restoreElsewherePrompt = string.Empty;

    /// <summary>«2 restored. 3 couldn't go back to their folder: E:\Photos isn't available (…)».</summary>
    private string RestorePrompt(int restored, List<(ImageItemViewModel Item, string Reason)> failed)
    {
        var first = failed[0];
        var reason = first.Reason;
        var where = first.Item.Recycled!.OriginalFolder;
        var text = restored > 0 ? L.F($"{Count(restored)} restored to their folder.") + " " : string.Empty;
        text += failed.Count == 1
            ? L.F($"«{first.Item.Name}» couldn't go back to {where}: {reason}")
            : L.F($"{failed.Count} couldn't go back to their folder (for example {where}: {reason})");
        return text + "\n\n" + (failed.Count == 1
            ? L.T("Choose another folder or drive to restore it into; it stays in the recycle bin until then.")
            : L.T("Choose another folder or drive to restore them into; they stay in the recycle bin until then."));
    }

    /// <summary>Why the original folder can't be used, in words.</summary>
    private static string RestoreReason(RecycledFile file, Exception ex)
    {
        var root = Path.GetPathRoot(file.OriginalPath);
        if (!string.IsNullOrEmpty(root) && !Directory.Exists(root))
        {
            var drive = root.TrimEnd('\\');
            return L.F($"the drive {drive} isn't connected.");
        }
        if (ex is UnauthorizedAccessException) return L.T("Windows doesn't allow writing there.");
        return L.T("the folder can't be created or used there.");
    }

    [RelayCommand]
    private async Task ChooseRestoreFolder()
    {
        var pending = _restorePending;
        Dialog = DialogKind.None;
        if (pending.Count == 0 || PickFolder is null) return;
        if (await PickFolder(L.T("Folder or drive to restore into")) is not { } folder)
        {
            Status = L.F($"{Count(pending.Count)} are still in the recycle bin.");
            return;
        }
        _restorePending = new();
        await RestoreIntoAsync(pending, folder);
    }

    private async Task RestoreIntoAsync(List<ImageItemViewModel> items, string folder)
    {
        var (restored, failed) = await RestoreAsync(items, folder);
        Status = failed.Count == 0
            ? L.F($"{Count(restored)} restored to {folder}.")
            : L.F($"{Count(restored)} restored to {folder}; {failed.Count} couldn't be restored: {failed[0].Reason}");
    }

    /// <summary>Restores to their folder (or to <paramref name="folder"/>) and puts back in the library what lands in an indexed place.</summary>
    private async Task<(int Restored, List<(ImageItemViewModel Item, string Reason)> Failed)> RestoreAsync(List<ImageItemViewModel> items, string? folder)
    {
        int restoredCount = 0;
        var failed = new List<(ImageItemViewModel, string)>();
        await RunBusy(L.F($"Restoring {Count(items.Count)}…"), async () =>
        {
            var restored = await Task.Run(() =>
            {
                var done = new List<(ImageItemViewModel Item, string Path)>();
                foreach (var item in items)
                {
                    try { done.Add((item, RecycleBin.Restore(item.Recycled!, folder))); }
                    catch (Exception ex) when (RecycleBin.IsRestoreError(ex)) { failed.Add((item, RestoreReason(item.Recycled!, ex))); }
                }
                return done;
            });
            RemoveRecycled(restored.Select(r => r.Item));
            // Back in the library if they're in an indexed place (the folder watcher may add them too).
            var back = restored.Select(r => r.Path)
                .Where(p => _roots.Any(root => IsUnder(p, root)) && ImageScanner.IsRelevant(p, _excluded) && !_byPath.ContainsKey(p))
                .Select(p => new ImageItemViewModel(new FileInfo(p))).ToList();
            AddItems(back);
            RebuildCatalogs(reapplyFilter: true);
            restoredCount = restored.Count;
        });
        return (restoredCount, failed);
    }

    /// <summary>Deletes recycle bin items for good (from the delete dialog in this view).</summary>
    private async Task DeleteRecycledAsync(List<ImageItemViewModel> items)
    {
        await RunBusy(L.F($"Deleting {Count(items.Count)} permanently…"), async () =>
        {
            var deleted = await Task.Run(() => items.Where(i => i.Recycled is { } f && RecycleBin.Delete(f)).ToList());
            RemoveRecycled(deleted);
            RebuildCatalogs(reapplyFilter: true);
            int failed = items.Count - deleted.Count;
            Status = failed == 0
                ? L.F($"{Count(deleted.Count)} deleted permanently.")
                : L.F($"{Count(deleted.Count)} deleted permanently; {failed} couldn't be deleted (in use or no permission).");
        });
    }

    private void RemoveRecycled(IEnumerable<ImageItemViewModel> items)
    {
        var gone = items.ToHashSet();
        if (gone.Count == 0) return;
        if (Current is { } c && gone.Contains(c)) CloseViewer();
        SetSelection(_selection.Where(i => !gone.Contains(i)).ToList(), null);
        foreach (var item in gone) item.ReleaseThumbnail();
        _recycled.RemoveAll(gone.Contains);
        _recycleCount = _recycled.Count;
        if (IsRecycleMode) Images = new ObservableCollection<ImageItemViewModel>(Images.Where(i => !gone.Contains(i)));
    }
}
