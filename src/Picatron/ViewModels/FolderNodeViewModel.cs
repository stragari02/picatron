using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Picatron.ViewModels;

/// <summary>
/// Folder (or drive) in the tree. The tree is built from the indexed images:
/// only folders with images and the folders leading to them appear.
/// </summary>
public partial class FolderNodeViewModel : ObservableObject
{
    public FolderNodeViewModel(string path, string name, FolderNodeViewModel? parent, bool isDrive = false)
    {
        Path = path;
        Name = name;
        Parent = parent;
        IsDrive = isDrive;
    }

    public string Path { get; }
    public string Name { get; }
    public FolderNodeViewModel? Parent { get; }
    public bool IsDrive { get; }
    public bool IsFolder => !IsDrive && !IsShortcut;

    /// <summary>
    /// A quick-access entry at the top of the tree (e.g. «Desktop (OneDrive)») for a folder that also appears in
    /// its place inside its drive; it shows the same images and count.
    /// </summary>
    public FolderNodeViewModel? ShortcutTarget { get; init; }
    public bool IsShortcut => ShortcutTarget is not null;
    public ObservableCollection<FolderNodeViewModel> Children { get; } = new();

    /// <summary>Images in this folder and its subfolders.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText))]
    private int _imageCount;

    /// <summary>Drives only: it's being indexed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText))]
    private bool _isScanning;

    [ObservableProperty] private bool _isExpanded;

    /// <summary>A folder is being dragged over this one and can be dropped here.</summary>
    [ObservableProperty] private bool _isDropTarget;

    public string CountText
    {
        get
        {
            if (!IsScanning) return ImageCount.ToString("N0");
            return ImageCount > 0 ? $"{ImageCount:N0}…" : "…";
        }
    }

    /// <summary>Inserts a child keeping alphabetical order.</summary>
    public void InsertChild(FolderNodeViewModel child)
    {
        int i = 0;
        while (i < Children.Count && string.Compare(Children[i].Name, child.Name, StringComparison.CurrentCultureIgnoreCase) < 0) i++;
        Children.Insert(i, child);
    }
}

/// <summary>Tree of drives and folders with images, fed by the indexer.</summary>
public class FolderTree
{
    private readonly Dictionary<string, FolderNodeViewModel> _nodes = new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<FolderNodeViewModel> Roots { get; } = new();

    public FolderNodeViewModel AddDrive(DriveInfo drive)
    {
        string label;
        try { label = drive.VolumeLabel; } catch { label = string.Empty; }
        var letter = drive.Name.TrimEnd(System.IO.Path.DirectorySeparatorChar);
        var name = string.IsNullOrWhiteSpace(label) ? L.F($"Local Disk ({letter})") : $"{label} ({letter})";
        var node = new FolderNodeViewModel(drive.RootDirectory.FullName, name, null, isDrive: true);
        _nodes[node.Path] = node;
        Roots.Add(node);
        return node;
    }

    public FolderNodeViewModel? Find(string path) => _nodes.GetValueOrDefault(Normalize(path));

    private int _shortcuts;

    /// <summary>
    /// Adds a quick-access entry above the drives for a folder (kept in the tree even when empty), named so
    /// it's recognizable at a glance; it mirrors the folder's image count.
    /// </summary>
    public FolderNodeViewModel AddShortcut(string path, string name)
    {
        var target = Ensure(path);
        Pin(path);
        var shortcut = new FolderNodeViewModel(target.Path, name, null) { ShortcutTarget = target, ImageCount = target.ImageCount };
        target.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FolderNodeViewModel.ImageCount)) shortcut.ImageCount = target.ImageCount;
        };
        Roots.Insert(_shortcuts++, shortcut);
        return shortcut;
    }

    /// <summary>Takes a drive (or root folder) and everything under it out of the tree.</summary>
    public void RemoveRoot(string path)
    {
        if (Find(path) is not { } node) return;
        Roots.Remove(node);
        var prefix = node.Path.EndsWith(System.IO.Path.DirectorySeparatorChar) ? node.Path : node.Path + System.IO.Path.DirectorySeparatorChar;
        foreach (var key in _nodes.Keys.Where(k => k.Equals(node.Path, StringComparison.OrdinalIgnoreCase)
                                                  || k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
            _nodes.Remove(key);
    }

    /// <summary>Creates (if needed) the folder's node and those of its parent folders.</summary>
    public FolderNodeViewModel Ensure(string path)
    {
        path = Normalize(path);
        if (_nodes.TryGetValue(path, out var existing)) return existing;

        var parentPath = System.IO.Path.GetDirectoryName(path);
        FolderNodeViewModel node;
        if (parentPath is null)
        {
            // Root of an unregistered drive (e.g. a network drive): added as a root.
            node = new FolderNodeViewModel(path, path, null, isDrive: true);
            Roots.Add(node);
        }
        else
        {
            var parent = Ensure(parentPath);
            node = new FolderNodeViewModel(path, System.IO.Path.GetFileName(path), parent);
            parent.InsertChild(node);
        }
        _nodes[path] = node;
        return node;
    }

    /// <summary>Folders that stay in the tree even with no images (e.g. the Pictures folder).</summary>
    private readonly HashSet<string> _pinned = new(StringComparer.OrdinalIgnoreCase);

    public void Pin(string path) => _pinned.Add(Normalize(path));

    /// <summary>
    /// A folder moved away: its pins follow it to <paramref name="newPath"/> (or are dropped if null) and its
    /// nodes leave the tree (those with images already left as their images moved).
    /// </summary>
    public void MoveFolder(string oldPath, string? newPath)
    {
        oldPath = Normalize(oldPath);
        var prefix = oldPath + System.IO.Path.DirectorySeparatorChar;
        bool Under(string p) => p.Equals(oldPath, StringComparison.OrdinalIgnoreCase) || p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

        foreach (var pin in _pinned.Where(Under).ToList())
        {
            _pinned.Remove(pin);
            if (newPath is not null) _pinned.Add(Normalize(newPath) + pin[oldPath.Length..]);
        }
        if (Find(oldPath) is { Parent: { } parent } node && node.ImageCount <= 0)
        {
            parent.Children.Remove(node);
            foreach (var key in _nodes.Keys.Where(Under).ToList()) _nodes.Remove(key);
            Prune(parent);
        }
    }

    /// <summary>
    /// Adds (or subtracts) images to a folder and all its parents. Folders left without
    /// images disappear from the tree, except drives and pinned ones.
    /// </summary>
    public void AddImages(string folder, int count)
    {
        var start = count < 0 ? Find(folder) : Ensure(folder);
        for (var node = start; node is not null; node = node.Parent)
            node.ImageCount += count;
        if (count < 0) Prune(start);
    }

    private void Prune(FolderNodeViewModel? node)
    {
        while (node is { IsDrive: false, ImageCount: <= 0, Parent: { } parent } && node.Children.Count == 0
               && !_pinned.Any(p => p.Equals(node.Path, StringComparison.OrdinalIgnoreCase)
                                    || p.StartsWith(node.Path + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
        {
            parent.Children.Remove(node);
            _nodes.Remove(node.Path);
            node = parent;
        }
    }

    /// <summary>Expands the parent folders so the node becomes visible.</summary>
    public static void Reveal(FolderNodeViewModel node)
    {
        for (var p = node.Parent; p is not null; p = p.Parent) p.IsExpanded = true;
    }

    private static string Normalize(string path)
    {
        var root = System.IO.Path.GetPathRoot(path);
        // "C:\" stays the same; "C:\Users\" becomes "C:\Users".
        return path.Length > (root?.Length ?? 0) ? System.IO.Path.TrimEndingDirectorySeparator(path) : path;
    }
}
