using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Picatron.ViewModels;

/// <summary>
/// Carpeta (o unidad) del árbol. El árbol se construye a partir de las imágenes indexadas:
/// solo aparecen las carpetas con imágenes y las carpetas que llevan hasta ellas.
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
    public bool IsFolder => !IsDrive;
    public ObservableCollection<FolderNodeViewModel> Children { get; } = new();

    /// <summary>Imágenes en esta carpeta y sus subcarpetas.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText))]
    private int _imageCount;

    /// <summary>Solo para unidades: se está indexando.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText))]
    private bool _isScanning;

    [ObservableProperty] private bool _isExpanded;

    public string CountText => IsScanning
        ? (ImageCount > 0 ? $"{ImageCount:N0}…" : "…")
        : ImageCount.ToString("N0");

    /// <summary>Inserta un hijo manteniendo el orden alfabético.</summary>
    public void InsertChild(FolderNodeViewModel child)
    {
        int i = 0;
        while (i < Children.Count && string.Compare(Children[i].Name, child.Name, StringComparison.CurrentCultureIgnoreCase) < 0) i++;
        Children.Insert(i, child);
    }
}

/// <summary>Árbol de unidades y carpetas con imágenes, alimentado por el indexador.</summary>
public class FolderTree
{
    private readonly Dictionary<string, FolderNodeViewModel> _nodes = new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<FolderNodeViewModel> Roots { get; } = new();

    public FolderNodeViewModel AddDrive(DriveInfo drive)
    {
        string label;
        try { label = drive.VolumeLabel; } catch { label = string.Empty; }
        var letter = drive.Name.TrimEnd(System.IO.Path.DirectorySeparatorChar);
        var name = string.IsNullOrWhiteSpace(label) ? $"Disco local ({letter})" : $"{label} ({letter})";
        var node = new FolderNodeViewModel(drive.RootDirectory.FullName, name, null, isDrive: true);
        _nodes[node.Path] = node;
        Roots.Add(node);
        return node;
    }

    public FolderNodeViewModel? Find(string path) => _nodes.GetValueOrDefault(Normalize(path));

    /// <summary>Crea (si hace falta) el nodo de la carpeta y los de sus carpetas superiores.</summary>
    public FolderNodeViewModel Ensure(string path)
    {
        path = Normalize(path);
        if (_nodes.TryGetValue(path, out var existing)) return existing;

        var parentPath = System.IO.Path.GetDirectoryName(path);
        FolderNodeViewModel node;
        if (parentPath is null)
        {
            // Raíz de una unidad no registrada (p. ej. una unidad de red): se añade como raíz.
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

    /// <summary>Suma imágenes a una carpeta y a todas sus carpetas superiores.</summary>
    public void AddImages(string folder, int count)
    {
        for (var node = Ensure(folder); node is not null; node = node.Parent)
            node.ImageCount += count;
    }

    /// <summary>Expande las carpetas superiores para que el nodo quede visible.</summary>
    public static void Reveal(FolderNodeViewModel node)
    {
        for (var p = node.Parent; p is not null; p = p.Parent) p.IsExpanded = true;
    }

    private static string Normalize(string path)
    {
        var root = System.IO.Path.GetPathRoot(path);
        // "C:\" se queda igual; "C:\Users\" pasa a "C:\Users".
        return path.Length > (root?.Length ?? 0) ? System.IO.Path.TrimEndingDirectorySeparator(path) : path;
    }
}
