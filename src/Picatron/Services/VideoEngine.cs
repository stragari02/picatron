using LibVLCSharp.Shared;

namespace Picatron.Services;

/// <summary>
/// Shared video engine (LibVLC), prepared in the background when the app starts.
/// The first time LibVLC starts it walks its ~320 plugins (DLLs) to learn what each one does:
/// without a cache that took more than 20 s with a «cold» disk. Here it's asked to save that cache
/// (plugins.dat) next to the plugins, so later starts take a few tens of milliseconds.
/// </summary>
public static class VideoEngine
{
    private static Task<LibVLC?>? _init;

    /// <summary>The engine, created only once (on a background thread). Null if LibVLC couldn't be loaded.</summary>
    public static Task<LibVLC?> Get() => _init ??= Task.Run(Create);

    public static bool IsReady => _init is { IsCompletedSuccessfully: true };

    /// <summary>Starts preparing the engine without waiting (at startup, once the window is visible).</summary>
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
                args.Add("--reset-plugins-cache");   // walks the plugins once and saves plugins.dat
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
