using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Picatron.ViewModels;

namespace Picatron.Views;

public partial class MainWindow : Window
{
    private double _zoom = 1;
    private readonly Expander[] _sections;

    public MainWindow()
    {
        InitializeComponent();
        // Túnel: el visor recibe las flechas antes que el control con foco (p. ej. el deslizador).
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);

        _sections = new[] { FoldersSection, CatalogsSection, InfoSection };
        foreach (var section in _sections)
            section.PropertyChanged += (s, e) =>
            {
                if (e.Property == Expander.IsExpandedProperty) OnSectionToggled((Expander)s!);
            };
        UpdateAccordionRows();

        Gallery.ItemTemplate = (Avalonia.Controls.Templates.IDataTemplate)Resources["CardTemplate"]!;
        Gallery.AspectSelector = o => ((ImageItemViewModel)o).AspectRatio;
        // Una tarjeta que sale de la zona cercana a la vista libera su miniatura (salvo la imagen activa).
        Gallery.ItemRecycled = o =>
        {
            if (o is ImageItemViewModel item && Vm is { } v && v.Current != item && v.Selected != item) item.ReleaseThumbnail();
        };

        DataContextChanged += (_, _) =>
        {
            if (Vm is not { } vm) return;
            vm.PropertyChanged += OnViewModelPropertyChanged;
            vm.PickFolder = PickFolderAsync;
            Gallery.GroupSelector = vm.GroupKey;
            vm.GalleryLayoutChanged += () =>
            {
                Gallery.GroupSelector = vm.GroupKey;
                Gallery.InvalidateLayout();
            };
            RestoreWindowState(vm.Settings);
        };
        Closing += (_, _) =>
        {
            if (Vm is not { } vm) return;
            var s = vm.Settings;
            s.WindowMaximized = WindowState == WindowState.Maximized;
            if (WindowState == WindowState.Normal) { s.WindowWidth = Width; s.WindowHeight = Height; }
            s.PanelWidth = BodyGrid.ColumnDefinitions[0].ActualWidth;
            vm.Shutdown();
        };
    }

    private void RestoreWindowState(Services.AppSettings s)
    {
        Width = Math.Max(MinWidth, s.WindowWidth);
        Height = Math.Max(MinHeight, s.WindowHeight);
        if (s.WindowMaximized) WindowState = WindowState.Maximized;
        BodyGrid.ColumnDefinitions[0].Width = new GridLength(Math.Clamp(s.PanelWidth, 200, 600));
    }

    private async Task<string?> PickFolderAsync(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // El cursor va directo al campo del nombre al crear un álbum.
        if (e.PropertyName == nameof(MainWindowViewModel.IsCreatingAlbum) && Vm is { IsCreatingAlbum: true })
            Avalonia.Threading.Dispatcher.UIThread.Post(() => AlbumNameBox.Focus());
        if (e.PropertyName == nameof(MainWindowViewModel.Dialog) && Vm is { IsNewAlbumDialog: true })
            Avalonia.Threading.Dispatcher.UIThread.Post(() => SelectionAlbumBox.Focus());
        // Al pasar de imagen en el visor (o en la presentación) se quita el zoom, y al cerrarlo la galería
        // muestra la última imagen vista.
        if (e.PropertyName == nameof(MainWindowViewModel.Selected) && Vm is { } vm)
        {
            ResetZoom();
            if (vm.Selected is null && vm.Current is { } current) Gallery.ScrollIntoView(current);
        }
    }

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    // ── Acordeón: solo una sección abierta, y esa ocupa el alto disponible ──

    private void OnSectionToggled(Expander changed)
    {
        if (changed.IsExpanded)
            foreach (var other in _sections)
                if (other != changed) other.IsExpanded = false;
        UpdateAccordionRows();
    }

    private void UpdateAccordionRows()
    {
        for (int i = 0; i < _sections.Length; i++)
            Accordion.RowDefinitions[i].Height = _sections[i].IsExpanded ? GridLength.Star : GridLength.Auto;
    }

    // ── Galería ──

    // Clic: selecciona. Ctrl (o Cmd) + clic: añade o quita. Mayús + clic: rango.
    private void OnCardTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control { DataContext: ImageItemViewModel item } || Vm is not { } vm) return;
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        vm.ClickSelect(item, ctrl, shift);
    }

    private async void OnCardDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: ImageItemViewModel item } && Vm is { } vm)
        {
            ResetZoom();
            await vm.Open(item);
        }
    }

    // Arrastrar tarjetas (se completa en la fase de arrastrar y soltar).
    private void OnCardPointerPressed(object? sender, PointerPressedEventArgs e) { }

    // Menú contextual: actúa sobre la selección (si la tarjeta no estaba seleccionada, pasa a ser la única).
    private void OnCardContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control { DataContext: ImageItemViewModel item } card || Vm is not { } vm) return;
        vm.EnsureSelected(item);
        int n = vm.SelectionCount;

        var menu = new ContextMenu();
        if (n == 1)
        {
            menu.Items.Add(Item("Abrir", async () => { ResetZoom(); await vm.Open(item); }));
            menu.Items.Add(Item("Mostrar en carpeta", () => Services.SystemExplorer.Reveal(item.Path)));
            menu.Items.Add(new Separator());
        }
        menu.Items.Add(Item("Girar a la izquierda", () => vm.AskRotateCommand.Execute("left")));
        menu.Items.Add(Item("Girar a la derecha", () => vm.AskRotateCommand.Execute("right")));
        menu.Items.Add(Item("Crear copias redimensionadas…", () => vm.OpenResizeCommand.Execute(null)));
        menu.Items.Add(Item(n == 1 ? "Renombrar…" : "Renombrar en lote…", () => vm.OpenRenameCommand.Execute(null)));
        menu.Items.Add(Item("Mover a carpeta…", () => vm.MoveToFolderCommand.Execute(null)));
        var album = new MenuItem { Header = "Álbum" };
        foreach (var entry in AlbumMenuItems(vm)) album.Items.Add(entry);
        menu.Items.Add(album);
        menu.Items.Add(Item(vm.DevMode ? "Analizar (modo dev)" : "Analizar", () => vm.AnalyzeCommand.Execute(null)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(n == 1 ? "Eliminar" : $"Eliminar {n} imágenes", () => vm.AskDeleteCommand.Execute(null)));
        menu.Open(card);
        e.Handled = true;
    }

    private void OnAlbumMenuClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control button || Vm is not { } vm) return;
        var flyout = new MenuFlyout();
        foreach (var entry in AlbumMenuItems(vm)) flyout.Items.Add(entry);
        flyout.ShowAt(button);
    }

    /// <summary>Entradas de álbum para la selección: añadir a uno existente, crear uno nuevo, quitar del actual.</summary>
    private static IEnumerable<Control> AlbumMenuItems(MainWindowViewModel vm)
    {
        var selected = vm.SelectedItems;
        foreach (var album in vm.Albums.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            bool all = selected.All(i => album.Contains(i.Path));
            var entry = Item(all ? $"✓ Añadir a «{album.Name}»" : $"Añadir a «{album.Name}»", () => vm.AddSelectionToAlbum(album));
            entry.IsEnabled = !all;
            yield return entry;
        }
        if (vm.Albums.Count > 0) yield return new Separator();
        yield return Item("Nuevo álbum con la selección…", () => vm.OpenNewAlbumForSelectionCommand.Execute(null));
        if (vm.SelectedCatalog?.Album is { } current && selected.Any(i => current.Contains(i.Path)))
            yield return Item($"Quitar de «{current.Name}»", () => vm.RemoveSelectionFromAlbum(current));
    }

    private static MenuItem Item(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private static MenuItem Item(string header, Func<Task> action)
    {
        var item = new MenuItem { Header = header };
        item.Click += async (_, _) => await action();
        return item;
    }

    // Carga las miniaturas cercanas a la zona visible y libera las lejanas.
    // La distancia de liberación es mayor que la de carga para no repetir trabajo al desplazarse poco.
    private const double LoadMarginScreens = 1;
    private const double ReleaseMarginScreens = 3;

    private void OnCardViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        if (sender is not Control { DataContext: ImageItemViewModel item } card) return;
        var vp = e.EffectiveViewport;
        if (vp.Height <= 0) return;

        // Distancia vertical entre la tarjeta (0..Bounds.Height) y la zona visible.
        double distance = Math.Max(0, Math.Max(vp.Top - card.Bounds.Height, -vp.Bottom));
        bool near = distance <= vp.Height * LoadMarginScreens;

        // "near" activa la animación del esqueleto solo donde puede verse.
        card.Classes.Set("near", near);

        if (near)
            item.EnsureThumbnail(ThumbnailWidthFor(card));
        else if (distance > vp.Height * ReleaseMarginScreens && Vm?.Selected != item && Vm?.Current != item)
            item.ReleaseThumbnail();
    }

    // Al cambiar el tamaño de la galería, las tarjetas que ya tienen miniatura la ajustan a su nuevo ancho.
    private void OnCardSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && sender is Control { DataContext: ImageItemViewModel item } card)
            item.ResizeThumbnail(ThumbnailWidthFor(card));
    }

    // Ancho de decodificación = ancho real de la tarjeta en píxeles de pantalla, redondeado a múltiplos de 80
    // para no volver a decodificar por cambios de pocos píxeles.
    private static int ThumbnailWidthFor(Control card)
    {
        double scaling = TopLevel.GetTopLevel(card)?.RenderScaling ?? 1;
        double px = card.Bounds.Width > 0 ? card.Bounds.Width * scaling : 400;
        return Math.Clamp((int)Math.Ceiling(px / 80) * 80, 160, 1600);
    }

    // ── Visor ──

    private void OnViewerBackgroundTapped(object? sender, TappedEventArgs e)
    {
        // Cerrar solo si se toca fuera de la imagen
        if (e.Source == sender) Vm?.CloseViewer();
    }

    // Zoom y desplazamiento compartidos por el visor y la comparación.
    private Vector _pan;
    private Point? _dragStart;
    private Vector _panStart;

    private void OnViewerWheel(object? sender, PointerWheelEventArgs e)
    {
        _zoom = Math.Clamp(_zoom * (e.Delta.Y > 0 ? 1.15 : 1 / 1.15), 1, 8);
        if (_zoom <= 1.001) _pan = default;
        ApplyViewerTransform();
        e.Handled = true;
    }

    private void OnCompareWheel(object? sender, PointerWheelEventArgs e) => OnViewerWheel(sender, e);

    private void OnViewerPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_zoom <= 1.001 || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _dragStart = e.GetPosition(this);
        _panStart = _pan;
        e.Pointer.Capture(sender as IInputElement);
        Cursor = new Cursor(StandardCursorType.SizeAll);
    }

    private void OnViewerPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragStart is not { } start) return;
        _pan = _panStart + (e.GetPosition(this) - start);
        ApplyViewerTransform();
    }

    private void OnViewerPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragStart is null) return;
        _dragStart = null;
        e.Pointer.Capture(null);
        Cursor = Cursor.Default;
    }

    private void OnViewerDoubleTapped(object? sender, TappedEventArgs e)
    {
        _zoom = _zoom > 1.001 ? 1 : 2;
        _pan = default;
        ApplyViewerTransform();
        e.Handled = true;
    }

    private void ApplyViewerTransform()
    {
        Transform Make()
        {
            var g = new TransformGroup();
            g.Children.Add(new ScaleTransform(_zoom, _zoom));
            g.Children.Add(new TranslateTransform(_pan.X, _pan.Y));
            return g;
        }
        bool identity = _zoom <= 1.001 && _pan == default;
        ViewerFrame.RenderTransform = identity ? null : Make();
        CompareLeftImage.RenderTransform = identity ? null : Make();
        CompareRightImage.RenderTransform = identity ? null : Make();
    }

    private void ResetZoom()
    {
        _zoom = 1;
        _pan = default;
        ApplyViewerTransform();
    }

    private WindowState _stateBeforeFullscreen = WindowState.Normal;

    private void OnFullscreenClick(object? sender, RoutedEventArgs e) => ToggleFullscreen();

    private void ToggleFullscreen()
    {
        if (WindowState == WindowState.FullScreen) WindowState = _stateBeforeFullscreen;
        else
        {
            _stateBeforeFullscreen = WindowState;
            WindowState = WindowState.FullScreen;
        }
    }

    private async void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (Vm is not { } vm) return;

        // Encima de todo: diálogos y ventana de análisis se cierran con Esc.
        if (vm.IsDialogOpen)
        {
            if (e.Key == Key.Escape) { vm.CloseDialogCommand.Execute(null); e.Handled = true; }
            return;
        }
        if (vm.Inspector.IsOpen)
        {
            if (e.Key == Key.Escape) { vm.Inspector.CloseCommand.Execute(null); e.Handled = true; }
            return;
        }

        if (vm.IsCompareOpen)
        {
            if (e.Key == Key.Escape) { vm.CloseCompareCommand.Execute(null); ResetZoom(); e.Handled = true; }
            if (e.Key == Key.D0) { ResetZoom(); e.Handled = true; }
            return;
        }

        if (e.Key == Key.F11) { ToggleFullscreen(); e.Handled = true; return; }

        if (vm.IsViewerOpen)
        {
            switch (e.Key)
            {
                case Key.Escape:
                    vm.CloseViewer();
                    ResetZoom();
                    if (WindowState == WindowState.FullScreen) WindowState = _stateBeforeFullscreen;
                    break;
                case Key.Right: ResetZoom(); await vm.Next(); break;
                case Key.Left: ResetZoom(); await vm.Previous(); break;
                case Key.Space: vm.ToggleSlideshowCommand.Execute(null); break;
                case Key.I: vm.ToggleViewerInfoCommand.Execute(null); break;
                case Key.D0: ResetZoom(); break;
                default: return;
            }
            e.Handled = true;
            return;
        }

        bool ctrlKey = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (e.Key == Key.F && ctrlKey) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; return; }

        // Galería. No interferir mientras se escribe en un campo de texto.
        if (e.Source is TextBox) return;
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        switch (e.Key)
        {
            case Key.A when ctrl: vm.SelectAllCommand.Execute(null); break;
            case Key.Z when ctrl && vm.UndoCommand.CanExecute(null): await vm.UndoCommand.ExecuteAsync(null); break;
            case Key.Escape when vm.HasSelection: vm.ClearSelectionCommand.Execute(null); break;
            case Key.Delete when vm.AskDeleteCommand.CanExecute(null): vm.AskDeleteCommand.Execute(null); break;
            case Key.F2 when vm.OpenRenameCommand.CanExecute(null): vm.OpenRenameCommand.Execute(null); break;
            case >= Key.D0 and <= Key.D5 when !ctrl && vm.HasSelection: vm.SetRatingCommand.Execute(((int)(e.Key - Key.D0)).ToString()); break;
            case >= Key.NumPad0 and <= Key.NumPad5 when vm.HasSelection: vm.SetRatingCommand.Execute(((int)(e.Key - Key.NumPad0)).ToString()); break;
            case Key.F when !ctrl && vm.HasSelection: vm.ToggleFavoriteCommand.Execute(null); break;
            default: return;
        }
        e.Handled = true;
    }
}
