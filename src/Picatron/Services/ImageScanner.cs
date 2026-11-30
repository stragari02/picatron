namespace Picatron.Services;

public static class ImageScanner
{
    public static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".ico", ".wbmp"
    };

    /// <summary>
    /// Carpetas que no se recorren al indexar una unidad: sistema, programas, datos de aplicaciones
    /// y carpetas de desarrollo, llenas de iconos y recursos que no son fotos del usuario.
    /// También se saltan las que empiezan por punto y las ocultas o de sistema.
    /// </summary>
    public static readonly HashSet<string> DefaultSkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "AppData", "$Recycle.Bin",
        "System Volume Information", "Recovery", "PerfLogs", "MSOCache", "OneDriveTemp",
        "node_modules", "bin", "obj", "packages", "Library", "venv", "__pycache__", "site-packages",
        "Temp", "tmp",
    };

    /// <summary>Carpeta "Imágenes" del sistema (Windows, macOS y Linux/XDG).</summary>
    public static string GetPicturesFolder()
    {
        var path = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (string.IsNullOrEmpty(path))
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures");
        return path;
    }

    /// <summary>Unidades fijas y extraíbles disponibles, con la del sistema primero.</summary>
    public static List<DriveInfo> GetDrives()
    {
        var system = Path.GetPathRoot(Environment.SystemDirectory) ?? string.Empty;
        return DriveInfo.GetDrives()
            .Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && SafeIsReady(d))
            .OrderBy(d => d.Name.Equals(system, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        static bool SafeIsReady(DriveInfo d)
        {
            try { return d.IsReady; } catch { return false; }
        }
    }

    /// <summary>¿Es una imagen que se indexaría (extensión conocida y fuera de carpetas excluidas u ocultas)?</summary>
    public static bool IsRelevant(string path, HashSet<string> excluded)
    {
        if (!Extensions.Contains(Path.GetExtension(path))) return false;
        var dir = Path.GetDirectoryName(path);
        if (dir is null) return true;
        foreach (var part in dir.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            if (part.StartsWith('.') || excluded.Contains(part)) return false;
        return !Path.GetFileName(path).StartsWith('.');
    }

    /// <summary>¿La carpeta está excluida (ella o alguna superior)?</summary>
    public static bool IsExcludedFolder(string folder, HashSet<string> excluded) =>
        folder.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Skip(1)
              .Any(part => part.StartsWith('.') || excluded.Contains(part));

    /// <summary>
    /// Recorre una carpeta o unidad completa devolviendo imágenes. Salta las carpetas de <paramref name="excluded"/>,
    /// las ocultas, de sistema, sin permiso y los enlaces (para no entrar en bucles).
    /// </summary>
    public static IEnumerable<FileInfo> Scan(string root, CancellationToken ct = default) => Scan(root, DefaultSkippedFolders, ct);

    public static IEnumerable<FileInfo> Scan(string root, HashSet<string> excluded, CancellationToken ct = default)
    {
        if (!Directory.Exists(root)) yield break;
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
        };
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.Count > 0)
        {
            if (ct.IsCancellationRequested) yield break;
            var dir = pending.Pop();
            IEnumerable<FileSystemInfo> entries;
            try { entries = dir.EnumerateFileSystemInfos("*", options).ToList(); }
            catch { continue; } // carpeta eliminada o sin permiso

            foreach (var entry in entries)
            {
                if (entry is DirectoryInfo sub)
                {
                    if (!sub.Name.StartsWith('.') && !excluded.Contains(sub.Name)) pending.Push(sub);
                }
                else if (entry is FileInfo file && Extensions.Contains(file.Extension) && !file.Name.StartsWith('.'))
                {
                    yield return file;
                }
            }
        }
    }
}
