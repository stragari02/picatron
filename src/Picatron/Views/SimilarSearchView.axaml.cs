using Avalonia.Controls;
using Avalonia.Input;
using Picatron.ViewModels;

namespace Picatron.Views;

/// <summary>«Find copies» window: an image on the left; folder browser and results on the right.</summary>
public partial class SimilarSearchView : UserControl
{
    public SimilarSearchView() => InitializeComponent();

    /// <summary>Double-click on a drive or folder opens it (a single click selects it as the place to search).</summary>
    private void OnFolderDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && (e.Source as Control)?.DataContext is FolderEntry entry)
            vm.SimilarSearch.OpenEntryCommand.Execute(entry);
    }
}
