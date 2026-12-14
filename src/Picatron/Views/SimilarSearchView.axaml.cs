using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.VisualTree;
using Picatron.ViewModels;

namespace Picatron.Views;

/// <summary>«Find copies» window: an image on the left; folder browser and results on the right.</summary>
public partial class SimilarSearchView : UserControl
{
    public SimilarSearchView()
    {
        InitializeComponent();
        // Drag on an empty spot of the results: rectangle selection, like Explorer (and like the gallery).
        var marquee = new Controls.MarqueeSelector(ResultsScroll, ResultsList, ResultsMarquee, ResultsIn, (items, mods) =>
            (DataContext as MainWindowViewModel)?.BoxSelect(items.Cast<SimilarResultViewModel>().Select(r => r.Item).ToList(),
                toggle: mods.HasFlag(KeyModifiers.Control) || mods.HasFlag(KeyModifiers.Meta), add: mods.HasFlag(KeyModifiers.Shift)));
        marquee.Started += () => (DataContext as MainWindowViewModel)?.BeginBoxSelect();
    }

    /// <summary>Results whose card touches an area of the list, in list order.</summary>
    private IReadOnlyList<object> ResultsIn(Rect area)
    {
        var touched = new List<object>();
        foreach (var container in ResultsList.GetRealizedContainers())
        {
            // The card itself (without the gap around it)
            var card = (container as ContentPresenter)?.Child ?? container;
            if (card.DataContext is not SimilarResultViewModel result || card.TranslatePoint(default, ResultsList) is not { } at) continue;
            if (new Rect(at, card.Bounds.Size).Intersects(area)) touched.Add(result);
        }
        return touched;
    }

    /// <summary>Double-click on a drive or folder opens it (a single click selects it as the place to search).</summary>
    private void OnFolderDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && (e.Source as Control)?.DataContext is FolderEntry entry)
            vm.SimilarSearch.OpenEntryCommand.Execute(entry);
    }

    /// <summary>A click on a face's box on the image includes it in the search or leaves it out.</summary>
    private void OnFaceBoxTapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is SourceFaceViewModel face) face.ToggleCommand.Execute(null);
    }

    /// <summary>Click on a result selects it like a gallery card (Ctrl toggles, Shift selects a range); its buttons don't.</summary>
    private void OnResultTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || (sender as Control)?.DataContext is not SimilarResultViewModel result) return;
        if (e.Source is Visual source && source.FindAncestorOfType<Button>(includeSelf: true) is not null) return;
        vm.ClickSearchResult(result, ctrl: e.KeyModifiers.HasFlag(KeyModifiers.Control), shift: e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        e.Handled = true;
    }
}
