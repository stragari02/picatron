namespace Picatron.Services;

/// <summary>Moving and copying whole folders (drag and drop in the folder tree).</summary>
public static class FolderOperations
{
    /// <summary>Is <paramref name="path"/> the folder itself or something inside it?</summary>
    public static bool IsSameOrInside(string path, string folder)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (path.Equals(folder, StringComparison.OrdinalIgnoreCase)) return true;
        var prefix = folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Null if <paramref name="source"/> can be moved or copied into <paramref name="targetParent"/>; otherwise why not.</summary>
    public static string? CheckMove(string source, string targetParent)
    {
        if (!Directory.Exists(source)) return L.T("The folder no longer exists.");
        if (!Directory.Exists(targetParent)) return L.T("The destination folder no longer exists.");
        if (Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(source)) is null) return L.T("A drive can't be moved.");
        if (IsSameOrInside(targetParent, source)) return L.T("A folder can't be moved inside itself.");
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(source));
        if (parent is not null && Path.TrimEndingDirectorySeparator(parent).Equals(Path.TrimEndingDirectorySeparator(targetParent), StringComparison.OrdinalIgnoreCase))
            return L.T("The folder is already there.");
        return null;
    }

    /// <summary>«name», or «name (2)», «name (3)»… if a file or folder already has that name.</summary>
    public static string UniqueFolderPath(string desired)
    {
        if (!Directory.Exists(desired) && !File.Exists(desired)) return desired;
        for (int i = 2; ; i++)
        {
            var candidate = $"{desired} ({i})";
            if (!Directory.Exists(candidate) && !File.Exists(candidate)) return candidate;
        }
    }

    /// <summary>
    /// Moves the folder into <paramref name="targetParent"/> (renamed with a counter if the name is taken) and
    /// returns its new path. On another drive it's copied and then the original is deleted.
    /// </summary>
    public static string Move(string source, string targetParent)
    {
        source = Path.TrimEndingDirectorySeparator(source);
        var target = UniqueFolderPath(Path.Combine(targetParent, Path.GetFileName(source)));
        MoveTo(source, target);
        return target;
    }

    /// <summary>Moves the folder to exactly <paramref name="target"/> (which must not exist).</summary>
    public static void MoveTo(string source, string target)
    {
        if (string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase))
        {
            Directory.Move(source, target);
            return;
        }
        CopyTree(source, target);
        Directory.Delete(source, recursive: true);
    }

    /// <summary>Copies the folder (with everything inside) into <paramref name="targetParent"/>; returns the copy's path.</summary>
    public static string Copy(string source, string targetParent)
    {
        source = Path.TrimEndingDirectorySeparator(source);
        var target = UniqueFolderPath(Path.Combine(targetParent, Path.GetFileName(source)));
        CopyTree(source, target);
        return target;
    }

    private static void CopyTree(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        foreach (var dir in Directory.EnumerateDirectories(source))
        {
            // Links and junctions aren't followed: they could point back up and never end.
            if (new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            CopyTree(dir, Path.Combine(target, Path.GetFileName(dir)));
        }
    }

    /// <summary>A path under <paramref name="oldRoot"/> rewritten under <paramref name="newRoot"/>.</summary>
    public static string Rebase(string path, string oldRoot, string newRoot) =>
        Path.TrimEndingDirectorySeparator(newRoot) + path[Path.TrimEndingDirectorySeparator(oldRoot).Length..];
}
