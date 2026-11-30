using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Picatron.ViewModels;
using Picatron.Views;

namespace Picatron;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            MainWindowViewModel.ClearUndoFolder();
            // HEIC, RAW, TIFF, vídeos…: lo que Skia no decodifica lo pide a Windows.
            Services.ThumbnailLoader.ExternalThumbnail = Services.ShellThumbnails.Get;
            var vm = new MainWindowViewModel();
            desktop.MainWindow = new MainWindow { DataContext = vm };
            _ = vm.LoadAsync();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
