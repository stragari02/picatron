using Avalonia.Threading;
using Picatron.Services;

namespace Picatron.ViewModels;

// Drives connected or disconnected while Picatron is open (USB sticks, memory cards, portable disks).
public partial class MainWindowViewModel
{
    private DispatcherTimer? _driveTimer;
    private HashSet<string> _knownDrives = new(StringComparer.OrdinalIgnoreCase);
    private bool _checkingDrives;

    /// <summary>Remembers the current drives and starts checking for changes every few seconds.</summary>
    private void StartDriveMonitor(IEnumerable<DriveInfo> drives)
    {
        _knownDrives = drives.Select(d => d.RootDirectory.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (_driveTimer is not null) return;
        // Polling is cheap (it only lists the drives) and works the same with any kind of disk.
        _driveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _driveTimer.Tick += async (_, _) => await CheckDrivesAsync();
        _driveTimer.Start();
    }

    private void StopDriveMonitor()
    {
        _driveTimer?.Stop();
        _driveTimer = null;
    }

    private async Task CheckDrivesAsync()
    {
        // Only when indexing "all drives": with chosen folders, a new drive isn't part of the library.
        if (_checkingDrives || _cts is null || Settings.IndexedFolders.Count > 0) return;
        _checkingDrives = true;
        try
        {
            var drives = await Task.Run(ImageScanner.GetDrives);
            var now = drives.Select(d => d.RootDirectory.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var removed = _knownDrives.Where(k => !now.Contains(k)).ToList();
            var added = drives.Where(d => !_knownDrives.Contains(d.RootDirectory.FullName)).ToList();
            _knownDrives = now;
            foreach (var root in removed) DetachDrive(root);
            foreach (var drive in added) _ = AttachDriveAsync(drive, _cts.Token);
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Drive check failed: {ex.Message}"); }
        finally { _checkingDrives = false; }
    }

    /// <summary>A drive was connected: it appears in the tree and is indexed in the background.</summary>
    private async Task AttachDriveAsync(DriveInfo drive, CancellationToken ct)
    {
        if (_tree.Find(drive.RootDirectory.FullName) is { IsDrive: true }) return;
        var node = _tree.AddDrive(drive);
        _roots.Add(node.Path);
        node.IsScanning = true;
        _scanningDrive = node.Name;
        UpdateStatus();
        await IndexAsync(node.Path, ct);
        if (ct.IsCancellationRequested) return;
        node.IsScanning = false;
        if (_scanningDrive == node.Name) _scanningDrive = null;
        RebuildCatalogs();
        UpdateStatus();
        Status = L.F($"Drive connected: {node.Name} ({Count(_all.Count(i => IsUnder(i.Path, node.Path)))})");
        StartWatcher();
        SaveIndex();
    }

    /// <summary>
    /// A drive was disconnected: its images leave the gallery and the tree. Their ratings, tags and albums are
    /// kept, so everything is back as it was when the drive is connected again.
    /// </summary>
    private void DetachDrive(string root)
    {
        var gone = _all.Where(i => IsUnder(i.Path, root)).ToHashSet();
        foreach (var item in gone)
        {
            item.ReleaseThumbnail();
            item.IsSelected = false;
            _byPath.Remove(item.Path);
        }
        _all.RemoveAll(gone.Contains);
        for (int i = Images.Count - 1; i >= 0; i--)
            if (gone.Contains(Images[i])) Images.RemoveAt(i);
        if (Selected is not null && gone.Contains(Selected)) CloseViewer();

        bool wasShown = SelectedFolder is not null && IsUnder(SelectedFolder.Path, root);
        _tree.RemoveRoot(root);
        _roots.RemoveAll(r => IsUnder(r, root));
        if (wasShown) SelectedFolder = _tree.Find(PicturesFolder);

        SetSelection(_selection.Where(s => !gone.Contains(s)).ToList(), Current is not null && !gone.Contains(Current) ? Current : null);
        _matchCount = _all.Count(Matches);
        RebuildCatalogs();
        _indexDirty = true;
        StartWatcher();
        UpdateStatus();
        var name = Path.GetPathRoot(root)?.TrimEnd(Path.DirectorySeparatorChar) ?? root;
        Status = L.F($"Drive disconnected: {name}");
    }
}
