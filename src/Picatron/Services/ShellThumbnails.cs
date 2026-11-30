using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Picatron.Services;

/// <summary>
/// Miniaturas de Windows (las mismas que muestra el Explorador) para formatos que SkiaSharp no decodifica:
/// HEIC/HEIF, AVIF, TIFF, RAW de cámara y vídeos. Dependen de los códecs instalados en el sistema
/// (p. ej. "Extensiones de imagen HEIF" y "Extensión de imagen RAW" de Microsoft Store).
/// La interfaz de Windows exige hilos STA, así que se usan hilos propios con una cola de trabajos.
/// </summary>
public static class ShellThumbnails
{
    private static readonly BlockingCollection<(string Path, int Size, TaskCompletionSource<Bitmap?> Done)> Queue = new();
    private static int _started;

    public static bool IsSupported => OperatingSystem.IsWindows();

    /// <summary>Miniatura de hasta <paramref name="size"/> px de lado, o null si Windows no sabe generarla.</summary>
    public static Bitmap? Get(string path, int size)
    {
        if (!IsSupported) return null;
        if (Interlocked.Exchange(ref _started, 1) == 0)
        {
            for (int i = 0; i < 2; i++)
            {
                var t = new Thread(Worker) { IsBackground = true, Name = "Miniaturas de Windows" };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
            }
        }
        var tcs = new TaskCompletionSource<Bitmap?>();
        Queue.Add((path, Math.Clamp(size, 64, 2048), tcs));
        return tcs.Task.Wait(TimeSpan.FromSeconds(20)) ? tcs.Task.Result : null;
    }

    private static void Worker()
    {
        foreach (var (path, size, done) in Queue.GetConsumingEnumerable())
        {
            try { done.SetResult(Render(path, size)); }
            catch { done.TrySetResult(null); }
        }
    }

    private static Bitmap? Render(string path, int size)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var factory) != 0 || factory is null) return null;
        try
        {
            // Solo miniatura real (no el icono genérico del tipo de archivo).
            const int SIIGBF_RESIZETOFIT = 0x0, SIIGBF_THUMBNAILONLY = 0x8;
            if (factory.GetImage(new SIZE { cx = size, cy = size }, SIIGBF_RESIZETOFIT | SIIGBF_THUMBNAILONLY, out var hbitmap) != 0 || hbitmap == IntPtr.Zero)
                return null;
            try { return FromHBitmap(hbitmap); }
            finally { DeleteObject(hbitmap); }
        }
        finally { Marshal.ReleaseComObject(factory); }
    }

    private static Bitmap? FromHBitmap(IntPtr hbitmap)
    {
        if (GetObject(hbitmap, Marshal.SizeOf<BITMAP>(), out BITMAP bm) == 0 || bm.bmWidth <= 0 || bm.bmHeight <= 0) return null;
        int w = bm.bmWidth, h = bm.bmHeight;
        var header = new BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, // negativo = de arriba abajo
            biPlanes = 1, biBitCount = 32, biCompression = 0,
        };
        var pixels = new byte[w * h * 4];
        var dc = GetDC(IntPtr.Zero);
        try
        {
            if (GetDIBits(dc, hbitmap, 0, (uint)h, pixels, ref header, 0) == 0) return null;
        }
        finally { ReleaseDC(IntPtr.Zero, dc); }

        // Muchas miniaturas opacas vienen con alfa a 0: en ese caso se trata como opaca.
        bool anyAlpha = false;
        for (int i = 3; i < pixels.Length; i += 4) if (pixels[i] != 0) { anyAlpha = true; break; }
        if (!anyAlpha) for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;

        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, handle.AddrOfPinnedObject(),
                new PixelSize(w, h), new Vector(96, 96), w * 4);
        }
        finally { handle.Free(); }
    }

    // ── Interoperabilidad con Windows ──

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory? factory);

    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr h);
    [DllImport("gdi32.dll")] private static extern int GetObject(IntPtr h, int size, out BITMAP bm);
    [DllImport("gdi32.dll")] private static extern int GetDIBits(IntPtr dc, IntPtr hbm, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER bi, uint usage);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
}
