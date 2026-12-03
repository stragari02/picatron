using LibVLCSharp.Shared;

namespace Picatron.Services;

/// <summary>
/// Motor de vídeo (LibVLC) compartido, preparado en segundo plano al arrancar la app.
/// La primera vez que LibVLC arranca recorre sus ~320 complementos (DLL) para saber qué hace cada uno:
/// sin caché eso tardaba más de 20 s con el disco «en frío». Aquí se le pide que guarde esa caché
/// (plugins.dat) junto a los complementos, así las siguientes veces arranca en unas decenas de milisegundos.
/// </summary>
public static class VideoEngine
{
    private static Task<LibVLC?>? _init;

    /// <summary>El motor, creado una sola vez (en un hilo de fondo). Null si LibVLC no se pudo cargar.</summary>
    public static Task<LibVLC?> Get() => _init ??= Task.Run(Create);

    public static bool IsReady => _init is { IsCompletedSuccessfully: true };

    /// <summary>Empieza a preparar el motor sin esperar (al arrancar, cuando la ventana ya está a la vista).</summary>
    public static void Prewarm() => _ = Get();

    private static LibVLC? Create()
    {
        try
        {
            Core.Initialize();
            var args = new List<string> { "--no-video-title-show" };
            var plugins = Path.Combine(AppContext.BaseDirectory, "libvlc",
                Environment.Is64BitProcess ? "win-x64" : "win-x86", "plugins");
            if (Directory.Exists(plugins) && !File.Exists(Path.Combine(plugins, "plugins.dat")) && CanWrite(plugins))
                args.Add("--reset-plugins-cache");   // recorre los complementos una vez y guarda plugins.dat
            return new LibVLC(args.ToArray());
        }
        catch
        {
            return null;
        }
    }

    private static bool CanWrite(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, ".picatron-write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }
}
