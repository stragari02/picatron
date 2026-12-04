using Avalonia;
using Picatron.Services;

namespace Picatron;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // The language goes first: every text (static ones too) is read in it.
        L.Use(AppSettings.Load().Language);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
        // By default it renders with the CPU: ~150 MB less memory (the Direct3D driver reserves
        // its own textures and buffers) at the cost of a bit more CPU while scrolling. Changed in Settings.
        if (!AppSettings.Load().UseGpu)
            builder = builder.With(new Win32PlatformOptions { RenderingMode = new[] { Win32RenderingMode.Software } });
        return builder;
    }
}
