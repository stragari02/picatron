using System.Runtime.InteropServices;
using SkiaSharp;

namespace Picatron.Services;

/// <summary>Operations on image files: recycle bin, rotate, resized copies, unique names.</summary>
public static class FileOperations
{
    // ── Recycle bin ─────────────────────────────────────────────────

    /// <summary>
    /// Sends the files to the recycle bin (they can be recovered). Returns those that no longer exist afterwards.
    /// </summary>
    public static List<string> MoveToRecycleBin(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return new();
        if (OperatingSystem.IsWindows()) WindowsRecycle(paths);
        else FreedesktopOrMacTrash(paths);
        return paths.Where(p => !File.Exists(p)).ToList();
    }

    /// <summary>Deletes the files for good (no recycle bin). Returns those that no longer exist afterwards.</summary>
    public static List<string> DeletePermanently(IReadOnlyList<string> paths)
    {
        foreach (var p in paths)
        {
            try { File.Delete(p); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* reported as not deleted */ }
        }
        return paths.Where(p => !File.Exists(p)).ToList();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    private static void WindowsRecycle(IReadOnlyList<string> paths)
    {
        const uint FO_DELETE = 3;
        const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            // List of paths separated by \0 and terminated by \0\0.
            pFrom = string.Join('\0', paths) + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
        };
        SHFileOperation(ref op);
    }

    private static void FreedesktopOrMacTrash(IReadOnlyList<string> paths)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var trash = OperatingSystem.IsMacOS()
            ? Path.Combine(home, ".Trash")
            : Path.Combine(home, ".local", "share", "Trash", "files");
        Directory.CreateDirectory(trash);
        foreach (var p in paths)
        {
            try { File.Move(p, UniquePath(Path.Combine(trash, Path.GetFileName(p)))); }
            catch { /* reported as not deleted */ }
        }
    }

    // ── Names ──────────────────────────────────────────────────

    /// <summary>If the path already exists, adds " (2)", " (3)"… before the extension.</summary>
    public static string UniquePath(string desired)
    {
        if (!File.Exists(desired) && !Directory.Exists(desired)) return desired;
        var dir = Path.GetDirectoryName(desired) ?? string.Empty;
        var name = Path.GetFileNameWithoutExtension(desired);
        var ext = Path.GetExtension(desired);
        for (int i = 2; ; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
    }

    public static string SanitizeFileName(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name.Trim().TrimEnd('.');
    }

    // ── Rotate ─────────────────────────────────────────────────────

    /// <summary>Formats that can be saved again (SkiaSharp only encodes JPEG, PNG and WebP).</summary>
    public static bool CanReencode(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp";

    private static SKEncodedImageFormat FormatFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => SKEncodedImageFormat.Png,
        ".webp" => SKEncodedImageFormat.Webp,
        _ => SKEncodedImageFormat.Jpeg,
    };

    /// <summary>
    /// Rotates the image 90°. In JPEG it does so losslessly by changing the EXIF orientation; in other
    /// formats it re-saves the pixels keeping the metadata. Returns true if it was lossless.
    /// </summary>
    public static bool Rotate(string path, bool clockwise)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".jpg" or ".jpeg" && JpegOrientation.TryRotate(path, clockwise)) return true;

        var original = File.ReadAllBytes(path); // nosemgrep: unbounded-file-read (only images that can be re-encoded)
        var origin = ThumbnailLoader.ReadOrigin(path);
        var raw = SKBitmap.Decode(path) ?? throw new InvalidOperationException(L.T("The image couldn't be read."));
        using var source = ThumbnailLoader.Orient(raw, origin);
        using var rotated = new SKBitmap(new SKImageInfo(source.Height, source.Width, source.ColorType, source.AlphaType));
        using (var canvas = new SKCanvas(rotated))
        {
            if (clockwise)
            {
                canvas.Translate(rotated.Width, 0);
                canvas.RotateDegrees(90);
            }
            else
            {
                canvas.Translate(0, rotated.Height);
                canvas.RotateDegrees(-90);
            }
            canvas.DrawBitmap(source, 0, 0);
        }
        var encoded = Encode(rotated, FormatFor(path));
        // The pixels are now upright: if a PNG had EXIF orientation, it's dropped so it isn't rotated twice.
        JpegOrientation.WriteAtomically(path, MetadataTools.CarryOver(original, encoded, dropOrientation: origin != SKEncodedOrigin.TopLeft));
        return ext == ".png"; // PNG doesn't lose quality when saved again
    }

    private static byte[] Encode(SKBitmap bitmap, SKEncodedImageFormat format)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, format == SKEncodedImageFormat.Jpeg ? 95 : 100)
                         ?? throw new InvalidOperationException(L.T("The image couldn't be encoded."));
        return data.ToArray();
    }

    // ── Resize ────────────────────────────────────────────

    public enum ResizeMode { LongestSide, Percent }

    /// <summary>Resulting size, or null if the image doesn't need to change (it's already equal or smaller).</summary>
    public static (int Width, int Height)? TargetSize(int width, int height, ResizeMode mode, double value)
    {
        double scale = mode == ResizeMode.Percent ? value / 100.0 : value / Math.Max(width, height);
        if (scale >= 1 || scale <= 0) return null; // never upscaled
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    /// <summary>
    /// Creates a resized copy with another name. Pattern with {name}, {width}, {height} and {n}.
    /// Formats that can't be encoded (GIF, BMP, ICO) are saved as PNG.
    /// Returns the created path, or null if the image was already smaller.
    /// </summary>
    public static string? CreateResizedCopy(string path, ResizeMode mode, double value, string pattern, string? outputFolder, int n)
    {
        var size = ThumbnailLoader.ReadSize(path) ?? throw new InvalidOperationException(L.T("The image couldn't be read."));
        var target = TargetSize(size.Width, size.Height, mode, value);
        if (target is null) return null;

        // Decoded already oriented: the copy comes out upright without relying on the EXIF tag.
        using var oriented = ThumbnailLoader.DecodeOriented(path) ?? throw new InvalidOperationException(L.T("The image couldn't be decoded."));
        var info = new SKImageInfo(target.Value.Width, target.Value.Height, oriented.ColorType, oriented.AlphaType);
        using var resized = oriented.Resize(info, SKFilterQuality.High) ?? throw new InvalidOperationException(L.T("Couldn't resize."));

        var ext = CanReencode(path) ? Path.GetExtension(path) : ".png";
        var name = SanitizeFileName(pattern
            .Replace("{name}", Path.GetFileNameWithoutExtension(path))
            .Replace("{width}", target.Value.Width.ToString())
            .Replace("{height}", target.Value.Height.ToString())
            .Replace("{n}", n.ToString()));
        if (name.Length == 0) name = Path.GetFileNameWithoutExtension(path) + "_" + target.Value.Width;
        var folder = string.IsNullOrEmpty(outputFolder) ? Path.GetDirectoryName(path)! : outputFolder;
        var destination = UniquePath(Path.Combine(folder, name + ext));

        using var stream = File.Create(destination);
        using var data = SKImage.FromBitmap(resized).Encode(FormatFor(destination), 92);
        data.SaveTo(stream);
        return destination;
    }

}
