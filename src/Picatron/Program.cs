using Avalonia;

namespace Picatron;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            // Dibujo por CPU en lugar de GPU: ~150 MB menos de memoria (el controlador de Direct3D
            // reserva texturas y búferes propios) a cambio de ~25 % más de CPU al desplazarse.
            // Para volver a la GPU, quitar esta línea.
            .With(new Win32PlatformOptions { RenderingMode = new[] { Win32RenderingMode.Software } })
            .WithInterFont()
            .LogToTrace();
}
