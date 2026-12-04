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
        // El tema se aplica antes de crear ninguna ventana: todas usan sus recursos «T.*».
        Theme.Apply(Theme.Find(AppSettings.Load().ThemeId));
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            MainWindowViewModel.ClearUndoFolder();
            // HEIC, RAW, TIFF, vídeos…: lo que Skia no decodifica lo pide a Windows.
            ThumbnailLoader.ExternalThumbnail = ShellThumbnails.Get;

            // Ventana de carga mientras se lee el índice; la principal aparece cuando ya hay imágenes.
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
                splash.SetStatus("Leyendo el índice de imágenes…");
                _ = vm.LoadAsync();

                // Como mucho 10 s: si la primera unidad tarda (un disco que despierta), la galería se abre igual
                // y sigue indexando a la vista.
                await Task.WhenAny(vm.FirstImagesReady, Task.Delay(10_000));
                // Sin espera artificial: en cuanto hay imágenes se abre la galería. Solo se evita un parpadeo si
                // la ventana de carga apenas llegó a verse (se cuenta desde que apareció, no desde aquí).
                var minSplash = TimeSpan.FromMilliseconds(400);
                if (splashShown.Elapsed < minSplash) await Task.Delay(minSplash - splashShown.Elapsed);

                vm.PropertyChanged -= OnStatus;
                desktop.MainWindow = main;
                main.Show();
                main.Activate();
                splash.Close();
                // Diagnóstico opcional: PICATRON_STARTUP_LOG=<archivo> anota cuánto tardó en verse la galería.
                if (Environment.GetEnvironmentVariable("PICATRON_STARTUP_LOG") is { Length: > 0 } log)
                    Dispatcher.UIThread.Post(() =>
                    {
                        var ms = (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds;
                        try { File.AppendAllText(log, $"{ms:F0}{Environment.NewLine}"); }
                        catch (Exception) { /* solo es diagnóstico: si no se puede escribir, se ignora */ }
                    }, DispatcherPriority.Background);
                // El motor de vídeo se prepara en segundo plano para que el primer vídeo abra al instante.
                await Task.Delay(1500);
                VideoEngine.Prewarm();
            });
        }
        base.OnFrameworkInitializationCompleted();
    }
}
