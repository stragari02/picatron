namespace Picatron.Services;

public static class ImageScanner
{
    /// <summary>Formats SkiaSharp decodes (on every system).</summary>
    public static readonly HashSet<string> SkiaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".ico", ".wbmp"
    };

    /// <summary>Formats shown with Windows thumbnails (if a codec is installed).</summary>
    public static readonly HashSet<string> ShellImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".heic", ".heif", ".avif", ".tif", ".tiff", ".jxr", ".hdp",
        ".dng", ".cr2", ".cr3", ".nef", ".arw", ".orf", ".rw2", ".raf", ".srw", ".pef",
    };

    public static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mov", ".m4v", ".avi", ".mkv", ".wmv", ".webm", ".3gp", ".mts",
    };

    /// <summary>Extensions indexed right now (depends on the system and on Settings).</summary>
    public static HashSet<string> Extensions { get; private set; } = Build(includeVideos: true);

    public static void Configure(bool includeVideos) => Extensions = Build(includeVideos);

    private static HashSet<string> Build(bool includeVideos)
    {
        var set = new HashSet<string>(SkiaExtensions, StringComparer.OrdinalIgnoreCase);
        if (OperatingSystem.IsWindows())
        {
            set.UnionWith(ShellImageExtensions);
            if (includeVideos) set.UnionWith(VideoExtensions);
        }
        return set;
    }

    public static bool IsVideo(string path) => VideoExtensions.Contains(Path.GetExtension(path));

    /// <summary>
    /// Folders not walked when indexing a drive: system, programs, app data
    /// and development folders, full of icons and resources that aren't the user's photos.
    /// Folders starting with a dot and hidden or system ones are skipped too.
    /// </summary>
    public static readonly HashSet<string> DefaultSkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "AppData", "$Recycle.Bin",
        "System Volume Information", "Recovery", "PerfLogs", "MSOCache", "OneDriveTemp",
        "node_modules", "bin", "obj", "packages", "Library", "venv", "__pycache__", "site-packages",
        "Temp", "tmp",
    };

    /// <summary>System "Pictures" folder (Windows, macOS and Linux/XDG).</summary>
    public static string GetPicturesFolder()
    {
        var path = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (string.IsNullOrEmpty(path))
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures");
        return path;
    }

    /// <summary>The user's Desktop folder (empty if the system has none).</summary>
    public static string GetDesktopFolder() => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

    /// <summary>
    /// Every Desktop folder of the user that exists. When OneDrive backs up the Desktop, Windows points the
    /// Desktop at "OneDrive\Desktop", but the local "%USERPROFILE%\Desktop" usually still exists with files in
    /// it: both are returned, the one Windows uses first.
    /// </summary>
    public static List<string> GetDesktopFolders() => GetDesktops().Select(d => d.Path).ToList();

    /// <summary>
    /// Where a Desktop folder lives, to name it in the tree. <see cref="Main"/> is the one Windows shows on screen,
    /// wherever it is (often «OneDrive\Desktop»); the others are extra copies that still hold files.
    /// </summary>
    public enum DesktopKind { Main, Local, OneDrive, Public }

    /// <summary>
    /// Every Desktop folder of the user that exists, the one Windows uses first:
    /// <list type="bullet">
    /// <item>the Desktop Windows points at (which may already be inside OneDrive),</item>
    /// <item>the local «%USERPROFILE%\Desktop», which keeps its files when OneDrive starts backing up the Desktop,</item>
    /// <item>the Desktop inside each OneDrive (personal or work, «Desktop» or a localized name like «Escritorio»),</item>
    /// <item>the public Desktop shared by every user (shown on everyone's desktop), only if it has images.</item>
    /// </list>
    /// </summary>
    public static List<(string Path, DesktopKind Kind)> GetDesktops()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var oneDrives = OneDriveFolders(profile);
        return GetDesktops(GetDesktopFolder(), profile, oneDrives, Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
    }

    /// <summary>Testable core of <see cref="GetDesktops()"/>.</summary>
    internal static List<(string Path, DesktopKind Kind)> GetDesktops(string? windowsDesktop, string? profile, IReadOnlyList<string> oneDrives, string? publicDesktop)
    {
        var found = new List<(string Path, DesktopKind Kind)>();
        DesktopKind KindOf(string path) =>
            oneDrives.Any(o => path.StartsWith(Path.TrimEndingDirectorySeparator(o) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                ? DesktopKind.OneDrive : DesktopKind.Local;
        void Add(string? path, DesktopKind? kind = null)
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (found.Any(f => string.Equals(f.Path, full, StringComparison.OrdinalIgnoreCase))) return;
            found.Add((full, kind ?? KindOf(full)));
        }
        Add(windowsDesktop, DesktopKind.Main);
        if (!string.IsNullOrEmpty(profile)) Add(Path.Combine(profile, "Desktop"));
        foreach (var od in oneDrives)
            foreach (var name in new[] { "Desktop", "Escritorio", "Bureau", "Schreibtisch", "Área de Trabalho", "Scrivania" })
                Add(Path.Combine(od, name), DesktopKind.OneDrive);
        if (!string.IsNullOrEmpty(publicDesktop) && HasImages(publicDesktop)) Add(publicDesktop, DesktopKind.Public);
        return found;
    }

    /// <summary>The user's OneDrive folders: personal and work («OneDrive - Company»).</summary>
    private static List<string> OneDriveFolders(string? profile)
    {
        var list = new List<string>();
        foreach (var v in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
            if (Environment.GetEnvironmentVariable(v) is { Length: > 0 } p && Directory.Exists(p)) list.Add(p);
        if (!string.IsNullOrEmpty(profile))
        {
            try { list.AddRange(Directory.EnumerateDirectories(profile, "OneDrive*")); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* no access to the profile */ }
        }
        return list.Select(p => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)))
                   .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool HasImages(string folder)
    {
        try { return Directory.EnumerateFiles(folder).Any(f => Extensions.Contains(Path.GetExtension(f))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>A junction or symbolic link (not a OneDrive placeholder, which is a reparse point without a target).</summary>
    private static bool IsLink(DirectoryInfo dir)
    {
        if ((dir.Attributes & FileAttributes.ReparsePoint) == 0) return false;
        try { return dir.LinkTarget is not null; }
        catch (IOException) { return true; } // unreadable: don't risk a loop
    }

    /// <summary>Available fixed and removable drives, with the system one first.</summary>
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

    /// <summary>Is it an image that would be indexed (known extension and outside excluded or hidden folders)?</summary>
    public static bool IsRelevant(string path, HashSet<string> excluded)
    {
        if (!Extensions.Contains(Path.GetExtension(path))) return false;
        var dir = Path.GetDirectoryName(path);
        if (dir is null) return true;
        foreach (var part in dir.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            if (part.StartsWith('.') || excluded.Contains(part)) return false;
        return !Path.GetFileName(path).StartsWith('.');
    }

    /// <summary>Is the folder excluded (itself or a parent)?</summary>
    public static bool IsExcludedFolder(string folder, HashSet<string> excluded) =>
        folder.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Skip(1)
              .Any(part => part.StartsWith('.') || excluded.Contains(part));

    /// <summary>
    /// Walks a whole folder or drive returning images. Skips the folders in <paramref name="excluded"/>,
    /// hidden ones, system ones, those without permission and links (to avoid loops).
    /// </summary>
    public static IEnumerable<FileInfo> Scan(string root, CancellationToken ct = default) => Scan(root, DefaultSkippedFolders, ct);

    /// <param name="skipFolders">Folders (full paths) not to walk, for example because they were already indexed.</param>
    public static IEnumerable<FileInfo> Scan(string root, HashSet<string> excluded, CancellationToken ct = default, IEnumerable<string>? skipFolders = null)
    {
        if (!Directory.Exists(root)) yield break;
        var skip = new HashSet<string>((skipFolders ?? Enumerable.Empty<string>())
            .Select(s => s.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), StringComparer.OrdinalIgnoreCase);
        // Reparse points aren't skipped as a whole: OneDrive files and folders (especially «online-only» ones) are
        // reparse points too. Only real links (junctions, symbolic links) are left out, to avoid loops.
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        };
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.Count > 0)
        {
            if (ct.IsCancellationRequested) yield break;
            var dir = pending.Pop();
            IEnumerable<FileSystemInfo> entries;
            try { entries = dir.EnumerateFileSystemInfos("*", options).ToList(); }
            catch { continue; } // folder deleted or no permission

            foreach (var entry in entries)
            {
                if (entry is DirectoryInfo sub)
                {
                    if (!sub.Name.StartsWith('.') && !excluded.Contains(sub.Name) && !skip.Contains(sub.FullName) && !IsLink(sub))
                        pending.Push(sub);
                }
                else if (entry is FileInfo file && Extensions.Contains(file.Extension) && !file.Name.StartsWith('.'))
                {
                    yield return file;
                }
            }
        }
    }
}
