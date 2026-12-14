using CommunityToolkit.Mvvm.Input;
using Picatron.Services.Analysis;

namespace Picatron.ViewModels;

// Multiple selection: click, Ctrl+click, Shift+click, Ctrl+A.
public partial class MainWindowViewModel
{
    private readonly List<ImageItemViewModel> _selection = new();
    private ImageItemViewModel? _anchor;

    /// <summary>
    /// Copy of the selected images, in the order they appear in the gallery. It's a new copy on every
    /// call (actions keep it and the selection may change while they work): call it once per action.
    /// </summary>
    public List<ImageItemViewModel> GetSelectedItems()
    {
        if (_selection.Count <= 1) return _selection.ToList();
        var order = new Dictionary<ImageItemViewModel, int>(Images.Count);
        for (int i = 0; i < Images.Count; i++) order[Images[i]] = i;
        return _selection.OrderBy(i => order.GetValueOrDefault(i, int.MaxValue)).ToList();
    }

    /// <summary>The first selected one in gallery order, without copying or sorting the whole selection.</summary>
    private ImageItemViewModel? FirstSelected()
    {
        if (_selection.Count <= 1) return _selection.FirstOrDefault();
        var set = _selection.ToHashSet();
        return Images.FirstOrDefault(set.Contains) ?? _selection[0];
    }

    public int SelectionCount => _selection.Count;
    public bool HasSelection => _selection.Count > 0;
    public bool HasMultipleSelection => _selection.Count > 1;

    public string SelectionSummary
    {
        get
        {
            long bytes = _selection.Sum(i => i.Size);
            var what = _selection.Count == 1 ? L.T("1 image selected") : L.F($"{_selection.Count:N0} images selected");
            return $"{what} · {Bytes.Size(bytes)}";
        }
    }

    /// <summary>Click on a card. Ctrl toggles, Shift selects the range from the last one clicked.</summary>
    public void ClickSelect(ImageItemViewModel item, bool ctrl, bool shift)
    {
        int a = shift && _anchor is not null ? Images.IndexOf(_anchor) : -1;
        if (a >= 0)
        {
            int b = Images.IndexOf(item);
            var range = Images.Skip(Math.Min(a, b)).Take(Math.Abs(a - b) + 1);
            SetSelection(ctrl ? _selection.Concat(range) : range, item, keepAnchor: true);
            return;
        }
        if (ctrl)
        {
            var next = _selection.Contains(item) ? _selection.Where(i => i != item) : _selection.Append(item);
            SetSelection(next, item);
            return;
        }
        SetSelection([item], item);
    }

    // ── Drag selection (rectangle), like Explorer ──

    private HashSet<ImageItemViewModel> _boxBase = new();

    /// <summary>The drag starts: the current selection is the base Ctrl and Shift work against.</summary>
    public void BeginBoxSelect() => _boxBase = _selection.ToHashSet();

    /// <summary>
    /// The images the rectangle touches become the selection; with Ctrl they're toggled against the selection there
    /// was before the drag, with Shift they're added to it.
    /// </summary>
    public void BoxSelect(IReadOnlyList<ImageItemViewModel> touched, bool toggle, bool add)
    {
        var touchedSet = touched.ToHashSet();
        IEnumerable<ImageItemViewModel> next = toggle
            ? _boxBase.Where(i => !touchedSet.Contains(i)).Concat(touched.Where(t => !_boxBase.Contains(t)))
            : add ? _boxBase.Concat(touched) : touched;
        var list = next.ToList();
        var listSet = list.ToHashSet();
        var current = touched.LastOrDefault(listSet.Contains);
        SetSelection(list, current, keepAnchor: current is null);
    }

    /// <summary>Selects only this image (or none).</summary>
    public void Select(ImageItemViewModel? item) => SetSelection(item is null ? [] : [item], item);

    /// <summary>Right click: if the image isn't in the selection, it becomes the only one selected.</summary>
    public void EnsureSelected(ImageItemViewModel item)
    {
        if (!_selection.Contains(item)) Select(item);
        else SetCurrent(item);
    }

    [RelayCommand]
    private void SelectAll() => SetSelection(Images, Current is { } c && Images.Contains(c) ? c : Images.FirstOrDefault());

    [RelayCommand]
    private void ClearSelection() => SetSelection([], null);

    private void SetSelection(IEnumerable<ImageItemViewModel> items, ImageItemViewModel? current, bool keepAnchor = false)
    {
        var next = items.Distinct().ToList();
        var nextSet = next.ToHashSet();
        foreach (var old in _selection)
            if (!nextSet.Contains(old)) old.IsSelected = false;
        foreach (var item in next) item.IsSelected = true;
        _selection.Clear();
        _selection.AddRange(next);
        if (!keepAnchor) _anchor = current;

        SetCurrent(current is not null && nextSet.Contains(current) ? current : next.LastOrDefault());
        OnPropertyChanged(nameof(SelectionCount));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HasMultipleSelection));
        OnPropertyChanged(nameof(SelectionSummary));
        NotifySelectionCommands();
    }

    /// <summary>Image whose details are shown in the info panel.</summary>
    private void SetCurrent(ImageItemViewModel? item)
    {
        if (Current == item) return;
        if (Current is { } previous && !Images.Contains(previous))
            previous.ReleaseThumbnail(); // no longer has a card: nobody else will release its thumbnail
        Current = item;
        if (item is not null) _ = item.EnsureDimensionsAsync();
    }

    /// <summary>After filtering, only images still visible stay selected.</summary>
    private void KeepVisibleSelection()
    {
        var visible = Images.ToHashSet();
        SetSelection(_selection.Where(visible.Contains), Current is { } c && visible.Contains(c) ? c : null);
    }
}
