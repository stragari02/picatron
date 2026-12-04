using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Picatron.Services;
using Picatron.ViewModels;
using Picatron.Views;

namespace Picatron;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Icons.Load(this);
        // The theme is applied before any window is created: they all use its «T.*» resources.
        Theme.Apply(Theme.Find(AppSettings.Load().ThemeId));
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            MainWindowViewModel.ClearUndoFolder();
            // HEIC, RAW, TIFF, videos…: whatever Skia can't decode is requested from Windows.
            ThumbnailLoader.ExternalThumbnail = ShellThumbnails.Get;

            // Loading window while the index is read; the main one appears once there are images.
            var splash = new SplashWindow();
            desktop.MainWindow = splash;
            splash.Show();
            var splashShown = System.Diagnostics.Stopwatch.StartNew();

            Dispatcher.UIThread.Post(async () =>
            {
                var vm = new MainWindowViewModel();
                var main = new MainWindow { DataContext = vm };
                void OnStatus(object? s, System.ComponentModel.PropertyChangedEventArgs e)
                {
                    if (e.PropertyName == nameof(MainWindowViewModel.Status)) splash.SetStatus(vm.Status);
                }
                vm.PropertyChanged += OnStatus;
                splash.SetStatus(L.T("Reading the image index…"));
                _ = vm.LoadAsync();

                // At most 10 s: if the first drive is slow (a disk waking up), the gallery opens anyway
                // and keeps indexing in view.
                await Task.WhenAny(vm.FirstImagesReady, Task.Delay(10_000));
                // No artificial wait: as soon as there are images the gallery opens. It only avoids a flicker if
                // the loading window was barely visible (counted from when it appeared, not from here).
                var minSplash = TimeSpan.FromMilliseconds(400);
                if (splashShown.Elapsed < minSplash) await Task.Delay(minSplash - splashShown.Elapsed);

                vm.PropertyChanged -= OnStatus;
                desktop.MainWindow = main;
                main.Show();
                main.Activate();
                splash.Close();
                // Optional diagnostics: PICATRON_STARTUP_LOG=<file> records how long the gallery took to show.
                if (Environment.GetEnvironmentVariable("PICATRON_STARTUP_LOG") is { Length: > 0 } log)
                    Dispatcher.UIThread.Post(() =>
                    {
                        var ms = (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds;
                        try { File.AppendAllText(log, $"{ms:F0}{Environment.NewLine}"); }
                        catch (Exception) { /* diagnostics only: if it can't be written, it's ignored */ }
                    }, DispatcherPriority.Background);
                // The video engine is prepared in the background so the first video opens instantly.
                await Task.Delay(1500);
                VideoEngine.Prewarm();
            });
        }
        base.OnFrameworkInitializationCompleted();
    }
}
