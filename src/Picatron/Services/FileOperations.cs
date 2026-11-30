using System.Runtime.InteropServices;
using SkiaSharp;

namespace Picatron.Services;

/// <summary>Operaciones sobre archivos de imagen: papelera, rotar, copias redimensionadas, nombres únicos.</summary>
public static class FileOperations
{
    // ── Papelera ─────────────────────────────────────────────────

    /// <summary>
    /// Envía los archivos a la papelera (se pueden recuperar). Devuelve los que ya no existen después.
    /// </summary>
    public static List<string> MoveToRecycleBin(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return new();
        if (OperatingSystem.IsWindows()) WindowsRecycle(paths);
        else FreedesktopOrMacTrash(paths);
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
            // Lista de rutas separadas por \0 y terminada en \0\0.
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
            catch { /* se informa como no eliminado */ }
        }
    }

    // ── Nombres ──────────────────────────────────────────────────

    /// <summary>Si la ruta ya existe, añade " (2)", " (3)"… antes de la extensión.</summary>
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

    // ── Rotar ─────────────────────────────────────────────────────

    /// <summary>Formatos que se pueden volver a guardar (SkiaSharp solo codifica JPEG, PNG y WebP).</summary>
    public static bool CanReencode(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp";

    private static SKEncodedImageFormat FormatFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".png" => SKEncodedImageFormat.Png,
        ".webp" => SKEncodedImageFormat.Webp,
        _ => SKEncodedImageFormat.Jpeg,
    };

    /// <summary>Gira la imagen 90° y la guarda sobre el mismo archivo (a través de un temporal).</summary>
    public static void Rotate(string path, bool clockwise)
    {
        using var source = SKBitmap.Decode(path) ?? throw new InvalidOperationException("No se pudo leer la imagen.");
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
        SaveReplacing(rotated, path, FormatFor(path));
    }

    // ── Redimensionar ────────────────────────────────────────────

    public enum ResizeMode { LongestSide, Percent }

    /// <summary>Tamaño resultante, o null si no hay que tocar la imagen (ya es igual o más pequeña).</summary>
    public static (int Width, int Height)? TargetSize(int width, int height, ResizeMode mode, double value)
    {
        double scale = mode == ResizeMode.Percent ? value / 100.0 : value / Math.Max(width, height);
        if (scale >= 1 || scale <= 0) return null; // no se amplía
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    /// <summary>
    /// Crea una copia redimensionada con otro nombre. Patrón con {nombre}, {ancho}, {alto} y {n}.
    /// Los formatos que no se pueden codificar (GIF, BMP, ICO) se guardan como PNG.
    /// Devuelve la ruta creada, o null si la imagen ya era más pequeña.
    /// </summary>
    public static string? CreateResizedCopy(string path, ResizeMode mode, double value, string pattern, string? outputFolder, int n)
    {
        using var codec = SKCodec.Create(path) ?? throw new InvalidOperationException("No se pudo leer la imagen.");
        var target = TargetSize(codec.Info.Width, codec.Info.Height, mode, value);
        if (target is null) return null;

        using var source = SKBitmap.Decode(codec) ?? throw new InvalidOperationException("No se pudo decodificar la imagen.");
        var info = new SKImageInfo(target.Value.Width, target.Value.Height, source.ColorType, source.AlphaType);
        using var resized = source.Resize(info, SKFilterQuality.High) ?? throw new InvalidOperationException("No se pudo redimensionar.");

        var ext = CanReencode(path) ? Path.GetExtension(path) : ".png";
        var name = SanitizeFileName(pattern
            .Replace("{nombre}", Path.GetFileNameWithoutExtension(path))
            .Replace("{ancho}", target.Value.Width.ToString())
            .Replace("{alto}", target.Value.Height.ToString())
            .Replace("{n}", n.ToString()));
        if (name.Length == 0) name = Path.GetFileNameWithoutExtension(path) + "_" + target.Value.Width;
        var folder = string.IsNullOrEmpty(outputFolder) ? Path.GetDirectoryName(path)! : outputFolder;
        var destination = UniquePath(Path.Combine(folder, name + ext));

        using var stream = File.Create(destination);
        using var data = SKImage.FromBitmap(resized).Encode(FormatFor(destination), 92);
        data.SaveTo(stream);
        return destination;
    }

    private static void SaveReplacing(SKBitmap bitmap, string path, SKEncodedImageFormat format)
    {
        var tmp = path + ".picatron.tmp";
        try
        {
            using (var image = SKImage.FromBitmap(bitmap))
            using (var data = image.Encode(format, format == SKEncodedImageFormat.Jpeg ? 95 : 100))
            using (var stream = File.Create(tmp))
            {
                if (data is null) throw new InvalidOperationException("No se pudo codificar la imagen.");
                data.SaveTo(stream);
            }
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }
}
