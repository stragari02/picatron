using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace Picatron.Views;

public partial class SplashWindow : Window
{
    private readonly TextBlock _status;

    public SplashWindow()
    {
        AvaloniaXamlLoader.Load(this);
        _status = this.FindControl<TextBlock>("StatusText")!;
    }

    public void SetStatus(string text) => _status.Text = text;
}
