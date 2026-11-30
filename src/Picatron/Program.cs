using Avalonia;
using Picatron.Services;

namespace Picatron;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
        // Por defecto se dibuja con la CPU: ~150 MB menos de memoria (el controlador de Direct3D reserva
        // texturas y búferes propios) a cambio de algo más de CPU al desplazarse. Se cambia en Ajustes.
        if (!AppSettings.Load().UseGpu)
            builder = builder.With(new Win32PlatformOptions { RenderingMode = new[] { Win32RenderingMode.Software } });
        return builder;
    }
}
