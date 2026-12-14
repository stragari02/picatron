namespace Picatron.Services;

/// <summary>
/// A file found by the copy search: how similar it looks (0–100 %, 0 = unknown) and whether its name matches.
/// In a face search, <paramref name="Faces"/> is how many of its faces match and Similarity is the best face's.
/// </summary>
public sealed record SimilarMatch(string Path, int Similarity, bool SameName, int Faces = 0)
{
    /// <summary>Looks like the source (above the threshold), whatever its name.</summary>
    public bool LooksSame => Similarity >= SimilarSearch.MinSimilarity;
}

/// <summary>
/// "Find copies" of one image inside a folder: files with the same name (ignoring the extension and case) and
/// images that look the same at more than 90 % (resized, re-encoded, converted to another format…).
/// Similarity comes from the 64-bit perceptual fingerprint of <see cref="DuplicateFinder"/>: the share of equal bits.
/// </summary>
public static class SimilarSearch
{
    /// <summary>Minimum similarity, in percent, to count as a copy.</summary>
    public const int MinSimilarity = 90;

    /// <summary>Similarity of two fingerprints in percent (100 = identical); 0 if either is unknown.</summary>
    public static int Similarity(ulong a, ulong b) =>
        a == 0 || b == 0 ? 0 : (int)Math.Round((64 - DuplicateFinder.Distance(a, b)) * 100.0 / 64);

    /// <summary>Same name: «IMG_1234.jpg», «img_1234.PNG» and «IMG_1234.heic» all match.</summary>
    public static bool SameName(string a, string b) =>
        string.Equals(Path.GetFileNameWithoutExtension(a), Path.GetFileNameWithoutExtension(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Checks one candidate against the source. The fingerprint is only computed when needed
    /// (<paramref name="hashOf"/> is called for images only). Returns null if it isn't a copy.
    /// </summary>
    public static SimilarMatch? Check(string source, ulong sourceHash, string candidate, Func<string, ulong> hashOf)
    {
        if (IsSameFile(source, candidate)) return null;
        bool sameName = SameName(source, candidate);
        int similarity = sourceHash != 0 && !ImageScanner.IsVideo(candidate) ? Similarity(sourceHash, hashOf(candidate)) : 0;
        var match = new SimilarMatch(candidate, similarity, sameName);
        return sameName || match.LooksSame ? match : null;
    }

    /// <summary>
    /// Is <paramref name="candidate"/> the very same file as <paramref name="source"/>? Besides the path, on Windows it
    /// compares the file's identity (volume + file number), so the image isn't listed as a copy of itself when it's
    /// reached through another path (a folder link, a mapped drive, a redirected Desktop…). The identity is only
    /// read when name and size already match, which keeps the search fast.
    /// </summary>
    public static bool IsSameFile(string source, string candidate)
    {
        try
        {
            if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(candidate), StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.Equals(Path.GetFileName(source), Path.GetFileName(candidate), StringComparison.OrdinalIgnoreCase)) return false;
            if (new FileInfo(source).Length != new FileInfo(candidate).Length) return false;
            return OperatingSystem.IsWindows() && FileId(source) is { } a && FileId(candidate) is { } b && a == b;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct BY_HANDLE_FILE_INFORMATION
    {
        public uint Attributes;
        public long CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle, out BY_HANDLE_FILE_INFORMATION info);

    private static (uint Volume, ulong Index)? FileId(string path)
    {
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return GetFileInformationByHandle(handle, out var info)
            ? (info.VolumeSerialNumber, ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow)
            : null;
    }
}
