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
        if (IsRecycleMode && refresh) _ = RefreshRecycleBinAsync();
    }

    private bool CanRestore() => IsRecycleMode && HasSelection && !IsBusy;

    /// <summary>Puts the selected files back in their folders and adds them to the gallery again.</summary>
    [RelayCommand(CanExecute = nameof(CanRestore))]
    private async Task RestoreSelected()
    {
        var items = GetSelectedItems().Where(i => i.Recycled is not null).ToList();
        if (items.Count == 0) return;
        await RunBusy(L.F($"Restoring {Count(items.Count)}…"), async () =>
        {
            var restored = await Task.Run(() =>
            {
                var done = new List<(ImageItemViewModel Item, string Path)>();
                foreach (var item in items)
                {
                    try { done.Add((item, RecycleBin.Restore(item.Recycled!))); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* counted as failed */ }
                }
                return done;
            });
            RemoveRecycled(restored.Select(r => r.Item));
            // Back in the library if they're in an indexed place (the folder watcher may add them too).
            var back = restored.Select(r => r.Path)
                .Where(p => _roots.Any(root => IsUnder(p, root)) && ImageScanner.IsRelevant(p, _excluded))
                .Select(p => new ImageItemViewModel(new FileInfo(p))).ToList();
            AddItems(back);
            RebuildCatalogs(reapplyFilter: true);
            int failed = items.Count - restored.Count;
            Status = failed == 0
                ? L.F($"{Count(restored.Count)} restored to their folder.")
                : L.F($"{Count(restored.Count)} restored; {failed} couldn't be restored.");
        });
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
