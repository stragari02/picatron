using CommunityToolkit.Mvvm.Input;
using Picatron.Services.Analysis;

namespace Picatron.ViewModels;

// Selección múltiple: clic, Ctrl+clic, Mayús+clic, Ctrl+A.
public partial class MainWindowViewModel
{
    private readonly List<ImageItemViewModel> _selection = new();
    private ImageItemViewModel? _anchor;

    /// <summary>
    /// Copia de las imágenes seleccionadas, en el orden en que aparecen en la galería. Es una copia nueva en cada
    /// llamada (las acciones la guardan y pueden cambiar la selección mientras trabajan): llamarla una vez por acción.
    /// </summary>
    public List<ImageItemViewModel> GetSelectedItems()
    {
        if (_selection.Count <= 1) return _selection.ToList();
        var order = new Dictionary<ImageItemViewModel, int>(Images.Count);
        for (int i = 0; i < Images.Count; i++) order[Images[i]] = i;
        return _selection.OrderBy(i => order.GetValueOrDefault(i, int.MaxValue)).ToList();
    }

    /// <summary>La primera seleccionada según el orden de la galería, sin copiar ni ordenar toda la selección.</summary>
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
            var what = _selection.Count == 1 ? "1 imagen seleccionada" : $"{_selection.Count:N0} imágenes seleccionadas";
            return $"{what} · {Bytes.Size(bytes)}";
        }
    }

    /// <summary>Clic en una tarjeta. Ctrl alterna, Mayús selecciona el rango desde la última pulsada.</summary>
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

    /// <summary>Selecciona solo esta imagen (o ninguna).</summary>
    public void Select(ImageItemViewModel? item) => SetSelection(item is null ? [] : [item], item);

    /// <summary>Clic derecho: si la imagen no está en la selección, pasa a ser la única seleccionada.</summary>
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

    /// <summary>Imagen cuyo detalle se muestra en el panel de información.</summary>
    private void SetCurrent(ImageItemViewModel? item)
    {
        if (Current == item) return;
        if (Current is { } previous && !Images.Contains(previous))
            previous.ReleaseThumbnail(); // ya no tiene tarjeta: nadie más liberará su miniatura
        Current = item;
        if (item is not null) _ = item.EnsureDimensionsAsync();
    }

    /// <summary>Tras filtrar, solo siguen seleccionadas las imágenes que siguen visibles.</summary>
    private void KeepVisibleSelection()
    {
        var visible = Images.ToHashSet();
        SetSelection(_selection.Where(visible.Contains), Current is { } c && visible.Contains(c) ? c : null);
    }
}
