using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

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
