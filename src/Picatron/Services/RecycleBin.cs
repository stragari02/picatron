using System.Runtime.Versioning;
using System.Security.Principal;

namespace Picatron.Services;

/// <summary>A file in the Windows recycle bin.</summary>
/// <param name="DataPath">The deleted file itself («$R…», same extension as the original).</param>
/// <param name="InfoPath">Its record («$I…»): original path, size and deletion date.</param>
public record RecycledFile(string DataPath, string InfoPath, string OriginalPath, DateTime DeletedAt, long Size)
{
    public string OriginalName => Path.GetFileName(OriginalPath);
    public string OriginalFolder => Path.GetDirectoryName(OriginalPath) ?? string.Empty;
}

/// <summary>
/// Reads the user's Windows recycle bin («X:\$Recycle.Bin\&lt;SID&gt;» on each drive) to show its images and
/// videos, restore them to their folder or delete them for good. Each deleted file is a pair:
/// «$Rxxxxxx.ext» (the content) and «$Ixxxxxx.ext» (where it came from and when it was deleted).
/// </summary>
public static class RecycleBin
{
    public static bool IsSupported => OperatingSystem.IsWindows();

    /// <summary>Images and videos in the recycle bin (with the current extensions), newest deletion first.</summary>
    public static List<RecycledFile> List()
    {
        var list = new List<RecycledFile>();
        if (!OperatingSystem.IsWindows()) return list;
        var sid = UserSid();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (!drive.IsReady || drive.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
                var bin = Path.Combine(drive.RootDirectory.FullName, "$Recycle.Bin", sid);
                if (!Directory.Exists(bin)) continue;
                foreach (var info in Directory.EnumerateFiles(bin, "$I*"))
                {
                    if (!ImageScanner.Extensions.Contains(Path.GetExtension(info))) continue;
                    var data = Path.Combine(bin, "$R" + Path.GetFileName(info)[2..]);
                    if (File.Exists(data) && Read(info, data) is { } file) list.Add(file);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* drive gone or not ours */ }
        }
        return list.OrderByDescending(f => f.DeletedAt).ToList();
    }

    /// <summary>
    /// Puts the file back where it was, or into <paramref name="folder"/> if given (with « (2)» if that name is
    /// taken now). Returns the final path. Throws when it can't (see <see cref="IsRestoreError"/>): for example the
    /// original drive isn't connected any more, or there's no permission to write there.
    /// </summary>
    public static string Restore(RecycledFile file, string? folder = null)
    {
        var targetFolder = folder ?? file.OriginalFolder;
        Directory.CreateDirectory(targetFolder);
        var target = FileOperations.UniquePath(Path.Combine(targetFolder, file.OriginalName));
        File.Move(file.DataPath, target); // also across drives (copies, then removes it from the bin)
        TryDelete(file.InfoPath);
        return target;
    }

    /// <summary>Errors that mean «it can't go there» (the file stays in the recycle bin).</summary>
    public static bool IsRestoreError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException;

    /// <summary>Deletes the file for good. True if it's gone.</summary>
    public static bool Delete(RecycledFile file)
    {
        try { File.Delete(file.DataPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        TryDelete(file.InfoPath);
        return !File.Exists(file.DataPath);
    }

    /// <summary>
    /// Parses a «$I» record. Version 1 (Vista–8): 8 version + 8 size + 8 date + 520 bytes of path.
    /// Version 2 (10+): 8 version + 8 size + 8 date + 4 length in characters (with the final \0) + path.
    /// </summary>
    internal static RecycledFile? Read(string infoPath, string dataPath)
    {
        try
        {
            var bytes = File.ReadAllBytes(infoPath);
            if (bytes.Length < 28) return null;
            long version = BitConverter.ToInt64(bytes, 0);
            long size = BitConverter.ToInt64(bytes, 8);
            var deleted = DateTime.FromFileTime(BitConverter.ToInt64(bytes, 16));
            string path;
            if (version == 2)
            {
                int chars = BitConverter.ToInt32(bytes, 24);
                if (chars <= 0 || 28 + chars * 2 > bytes.Length) return null;
                path = System.Text.Encoding.Unicode.GetString(bytes, 28, chars * 2);
            }
            else if (version == 1)
            {
                path = System.Text.Encoding.Unicode.GetString(bytes, 24, Math.Min(520, bytes.Length - 24));
            }
            else return null;
            path = path.TrimEnd('\0');
            int nul = path.IndexOf('\0');
            if (nul >= 0) path = path[..nul];
            return path.Length == 0 ? null : new RecycledFile(dataPath, infoPath, path, deleted, size);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static string UserSid() => WindowsIdentity.GetCurrent().User?.Value ?? string.Empty;

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* only the record is left */ }
    }
}
