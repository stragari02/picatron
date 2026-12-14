using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Picatron.ViewModels;

namespace Picatron.Views;

public partial class MainWindow : Window
{
    private double _zoom = 1;
    private ImageItemViewModel? _ambientFor;

    public MainWindow()
    {
        InitializeComponent();
        // Tunnel: the viewer gets the arrow keys before the focused control (e.g. the slider).
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        // Delete dialog: Ctrl held = delete permanently. Released (or the window loses focus) = recycle bin again.
        AddHandler(KeyUpEvent, (_, e) =>
        {
            if (Vm is { IsDeleteDialog: true, IsRecycleMode: false } vm && e.Key is Key.LeftCtrl or Key.RightCtrl) vm.DeletePermanently = false;
        }, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (Vm is { IsDeleteDialog: true, IsRecycleMode: false } vm) vm.DeletePermanently = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        Deactivated += (_, _) => { if (Vm is { IsRecycleMode: false } vm) vm.DeletePermanently = false; };

        EditorImage.SizeChanged += (_, _) => SyncCropRect();
        FolderTreeView.AddHandler(DragDrop.DragOverEvent, OnTreeDragOver);
        FolderTreeView.AddHandler(DragDrop.DragLeaveEvent, (_, _) => SetDropTarget(null));
        FolderTreeView.AddHandler(DragDrop.DropEvent, OnTreeDrop);
        // Tree folders can be dragged too (onto another folder, or out to Explorer). handledEventsToo: the tree
        // item marks the press as handled when it selects the folder.
        FolderTreeView.AddHandler(PointerPressedEvent, OnTreePointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        FolderTreeView.AddHandler(PointerMovedEvent, OnTreePointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        FolderTreeView.AddHandler(PointerReleasedEvent, (_, _) => _treeDrag = null, RoutingStrategies.Bubble, handledEventsToo: true);
        FolderTreeView.ContextRequested += OnTreeContextRequested;
        Gallery.ItemTemplate = (Avalonia.Controls.Templates.IDataTemplate)Resources["CardTemplate"]!;
        // Drag on an empty spot of the gallery: rectangle selection, like Explorer.
        var marquee = new Controls.MarqueeSelector(GalleryScroll, Gallery, GalleryMarquee, Gallery.ItemsIn, (items, mods) =>
            Vm?.BoxSelect(items.Cast<ImageItemViewModel>().ToList(),
                toggle: mods.HasFlag(KeyModifiers.Control) || mods.HasFlag(KeyModifiers.Meta), add: mods.HasFlag(KeyModifiers.Shift)));
        marquee.Started += () =>
        {
            Vm?.BeginBoxSelect();
            Gallery.Focus();
        };
        Gallery.AspectSelector = o => ((ImageItemViewModel)o).AspectRatio;
        // A card that leaves the area near the view releases its thumbnail (except the active image).
        Gallery.ItemRecycled = o =>
        {
            if (o is ImageItemViewModel item && Vm is { } v && v.Current != item && v.Selected != item) item.ReleaseThumbnail();
        };

        // Cards are only realized near the view: each one loads its thumbnail as soon as it gets an image.
        Gallery.ItemRealized = (o, card) => ((ImageItemViewModel)o).EnsureThumbnail(ThumbnailWidthFor(card));
        DataContextChanged += (_, _) =>
        {
            if (Vm is not { } vm) return;
            vm.PropertyChanged += OnViewModelPropertyChanged;
            vm.PickFolder = PickFolderAsync;
            vm.CopyFilesToClipboard = CopyFilesAsync;
            vm.ReadFilesFromClipboard = ReadClipboardFilesAsync;
            Gallery.GroupSelector = vm.GroupKey;
            vm.GalleryLayoutChanged += () =>
            {
                Gallery.GroupSelector = vm.GroupKey;
                Gallery.InvalidateLayout();
            };
            RestoreWindowState(vm.Settings);
            vm.SimilarSearch.PropertyChanged += (_, pe) =>
            {
                if (pe.PropertyName == nameof(SimilarSearchViewModel.IsOpen)) MoveSelectionDock(vm.SimilarSearch.IsOpen);
            };
            vm.RestartRequested += () =>
            {
                _restart = true;
                Close();
            };
        };
        Closing += (_, _) =>
        {
            if (Vm is not { } vm) return;
            var s = vm.Settings;
            s.WindowMaximized = WindowState == WindowState.Maximized;
            if (WindowState == WindowState.Normal) { s.WindowWidth = Width; s.WindowHeight = Height; }
            s.PanelWidth = BodyGrid.ColumnDefinitions[0].ActualWidth;
            DisposeVideo();
            vm.Shutdown();
        };
        // After closing (index and preferences already saved), a new Picatron opens: e.g. to change the language.
        Closed += (_, _) =>
        {
            if (_restart && Environment.ProcessPath is { } exe)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false });
        };
    }

    private bool _restart;

    /// <summary>
    /// The selection dock lives in the gallery; while the Find copies window is open it moves on top of it (into
    /// DockOverlayHost) so the selected results can use the same actions, and goes back when it closes.
    /// </summary>
    private void MoveSelectionDock(bool overSearch)
    {
        var target = overSearch ? (Panel)DockOverlayHost : GalleryPane;
        if (SelectionDock.Parent == target || SelectionDock.Parent is not Panel from) return;
        from.Children.Remove(SelectionDock);
        target.Children.Add(SelectionDock);
        Grid.SetRow(SelectionDock, overSearch ? 0 : 2);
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
        // The cursor goes straight to the name field when creating an album.
        if (e.PropertyName == nameof(MainWindowViewModel.IsCreatingAlbum) && Vm is { IsCreatingAlbum: true })
            Avalonia.Threading.Dispatcher.UIThread.Post(() => AlbumNameBox.Focus());
        if (e.PropertyName == nameof(MainWindowViewModel.Dialog) && Vm is { IsNewAlbumDialog: true })
            Avalonia.Threading.Dispatcher.UIThread.Post(() => DialogsHost.Ensure<DialogsView>().SelectionAlbumBox.Focus());
        // New folder: the name field gets the focus with the suggested name selected, ready to be overwritten.
        if (e.PropertyName == nameof(MainWindowViewModel.Dialog) && Vm is { IsNewFolderDialog: true })
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                var box = DialogsHost.Ensure<DialogsView>().NewFolderBox;
                box.Focus();
                box.SelectAll();
            });
        if (e.PropertyName is nameof(MainWindowViewModel.EditCrop) or nameof(MainWindowViewModel.EditorPreview)) SyncCropRect();
        // The viewer glow is computed from the first image that arrives (the thumbnail, instantly).
        if (e.PropertyName == nameof(MainWindowViewModel.FullImage) && Vm is { FullImage: { } shown, Selected: not null }
            && _ambientFor != Vm.Selected)
        {
            _ambientFor = Vm.Selected;
            UpdateAmbient(shown);
        }
        // When moving to another image in the viewer (or in the slideshow) the zoom is reset, and on close the gallery
        // shows the last image viewed.
        if (e.PropertyName == nameof(MainWindowViewModel.Selected) && Vm is { } vm)
        {
            ResetZoom();
            SyncVideo(vm.Selected);
            if (vm.Selected is null && vm.Current is { } current) Gallery.ScrollIntoView(current);
        }
    }

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;


    // ── Gallery ──

    // Click: selects. Ctrl (or Cmd) + click: adds or removes. Shift + click: range.
    /// <summary>The card's album/folder label is worked out when the pointer arrives (albums may have changed).</summary>
    private void OnCardPointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is Control { DataContext: ImageItemViewModel item }) item.RefreshOrigin();
    }

    private void OnCardTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control { DataContext: ImageItemViewModel item } || Vm is not { } vm) return;
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        vm.ClickSelect(item, ctrl, shift);
        Gallery.Focus(); // the arrow keys now move through the gallery
    }

    private async void OnCardDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: ImageItemViewModel item } && Vm is { } vm)
        {
            ResetZoom();
            await vm.Open(item);
        }
    }

    // ── Dragging cards: to a tree folder (move; Ctrl = copy) or to another app ──

    private Point? _dragOrigin;

    private void OnCardPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _dragOrigin = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ? e.GetPosition(this) : null;
    }

    private void OnCardPointerReleased(object? sender, PointerReleasedEventArgs e) => _dragOrigin = null;

    private async void OnCardPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragOrigin is not { } origin || sender is not Control { DataContext: ImageItemViewModel item } || Vm is not { } vm) return;
        var delta = e.GetPosition(this) - origin;
        if (Math.Abs(delta.X) + Math.Abs(delta.Y) < 10) return;
        _dragOrigin = null;
        vm.EnsureSelected(item);
        var files = await StorageItemsAsync(vm.GetSelectedItems().Select(i => i.Path));
        if (files.Count == 0) return;
        var data = new DataTransfer();
        foreach (var file in files) data.Add(DataTransferItem.Create(DataFormat.File, file));
        await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Copy | DragDropEffects.Move);
    }

    /// <summary>Paths → storage items, the file format Explorer and other apps understand.</summary>
    private async Task<List<Avalonia.Platform.Storage.IStorageItem>> StorageItemsAsync(IEnumerable<string> paths)
    {
        var items = new List<Avalonia.Platform.Storage.IStorageItem>();
        foreach (var path in paths)
            if (await StorageProvider.TryGetFileFromPathAsync(path) is { } file) items.Add(file);
        return items;
    }

    private static IReadOnlyList<string> DroppedFiles(IDataTransfer data) =>
        data.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList() ?? [];

    private static FolderNodeViewModel? NodeAt(DragEventArgs e) =>
        (e.Source as Control)?.DataContext as FolderNodeViewModel;

    // ── Dragging tree folders ──

    private (Point Origin, FolderNodeViewModel Node)? _treeDrag;
    private FolderNodeViewModel? _dropTarget;

    private void OnTreePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _treeDrag = null;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.Source is not Control source) return;
        // Not from the expand arrow: only from the folder's own row.
        if (source.FindAncestorOfType<ToggleButton>(includeSelf: true) is not null) return;
        if (source.FindAncestorOfType<TreeViewItem>(includeSelf: true)?.DataContext is FolderNodeViewModel { IsFolder: true } node)
            _treeDrag = (e.GetPosition(this), node);
    }

    private async void OnTreePointerMoved(object? sender, PointerEventArgs e)
    {
        if (_treeDrag is not { } drag) return;
        var delta = e.GetPosition(this) - drag.Origin;
        if (Math.Abs(delta.X) + Math.Abs(delta.Y) < 10) return;
        _treeDrag = null;
        if (await StorageProvider.TryGetFolderFromPathAsync(drag.Node.Path) is not { } folder) return;
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(DataFormat.File, folder));
        await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Copy | DragDropEffects.Move);
        SetDropTarget(null);
    }

    private void SetDropTarget(FolderNodeViewModel? node)
    {
        if (_dropTarget == node) return;
        if (_dropTarget is not null) _dropTarget.IsDropTarget = false;
        _dropTarget = node;
        if (node is not null) node.IsDropTarget = true;
    }

    /// <summary>Dropped paths split into files and folders.</summary>
    private static (List<string> Files, List<string> Folders) SplitDropped(IDataTransfer data)
    {
        var paths = DroppedFiles(data);
        return (paths.Where(File.Exists).ToList(), paths.Where(Directory.Exists).ToList());
    }

    private void OnTreeDragOver(object? sender, DragEventArgs e)
    {
        bool copy = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var node = NodeAt(e);
        var (files, folders) = SplitDropped(e.DataTransfer);
        bool accepts = node is not null && Vm is { } vm &&
                       ((files.Count > 0 && !node.IsDrive) || (folders.Count > 0 && folders.Any(f => vm.CheckFolderDrop(f, node, copy) is null)));
        SetDropTarget(accepts && folders.Count > 0 ? node : null);
        if (!accepts) e.DragEffects = DragDropEffects.None;
        else e.DragEffects = copy ? DragDropEffects.Copy : DragDropEffects.Move;
    }

    private async void OnTreeDrop(object? sender, DragEventArgs e)
    {
        SetDropTarget(null);
        if (NodeAt(e) is not { } node || Vm is not { } vm) return;
        bool copy = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var (files, folders) = SplitDropped(e.DataTransfer);
        if (folders.Count > 0) vm.AskFolderDrop(folders, node, copy);
        else if (files.Count > 0 && !node.IsDrive) await vm.DropFilesAsync(files, node.Path, copy);
    }

    private async Task CopyFilesAsync(IReadOnlyList<string> paths)
    {
        if (Clipboard is null) return;
        await Avalonia.Input.Platform.ClipboardExtensions.SetFilesAsync(Clipboard, await StorageItemsAsync(paths));
    }

    private async Task<IReadOnlyList<string>> ReadClipboardFilesAsync()
    {
        if (Clipboard is null) return [];
        var files = await Avalonia.Input.Platform.ClipboardExtensions.TryGetFilesAsync(Clipboard);
        return files?.Select(f => f.TryGetLocalPath()).OfType<string>().ToList() ?? [];
    }

    // Context menu: acts on the selection (if the card wasn't selected, it becomes the only one).
    private void OnCardContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not Control { DataContext: ImageItemViewModel item } card || Vm is not { } vm) return;
        vm.EnsureSelected(item);
        int n = vm.SelectionCount;

        var menu = new ContextMenu();
        if (vm.IsRecycleMode)
        {
            // In the recycle bin: look at it, put it back, or delete it for good.
            if (n == 1) menu.Items.Add(WithIcon(Item(L.T("Open"), async () => { ResetZoom(); await vm.Open(item); }), "I.OpenImage"));
            menu.Items.Add(WithIcon(Item(L.T("Restore to its folder"), async () => await vm.RestoreSelectedCommand.ExecuteAsync(null)), "I.Undo"));
            menu.Items.Add(WithIcon(Item(L.T("Restore to another folder or drive…"), async () => await vm.RestoreSelectedToCommand.ExecuteAsync(null)), "I.Move"));
            menu.Items.Add(new Separator());
            menu.Items.Add(WithIcon(Item(L.T("Delete permanently"), () => vm.AskDeleteCommand.Execute(null)), "I.Delete"));
            menu.Open(card);
            e.Handled = true;
            return;
        }
        if (n == 1)
        {
            menu.Items.Add(WithIcon(Item(L.T("Open"), async () => { ResetZoom(); await vm.Open(item); }), "I.OpenImage"));
            menu.Items.Add(WithIcon(Item(L.T("Show in folder"), () => Services.SystemExplorer.Reveal(item.Path)), "I.FolderOpen"));
            menu.Items.Add(WithIcon(Item(L.T("Find copies of this image…"), () => vm.FindCopiesCommand.Execute(null)), "I.Search"));
            if (!item.IsVideo)
                menu.Items.Add(WithIcon(Item(L.T("Find this face in other photos…"), () => vm.FindFacesCommand.Execute(null)), "I.Face"));
            menu.Items.Add(new Separator());
        }
        menu.Items.Add(WithIcon(Item(L.T("Rotate left"), () => vm.AskRotateCommand.Execute("left")), "I.RotateLeft"));
        menu.Items.Add(WithIcon(Item(L.T("Rotate right"), () => vm.AskRotateCommand.Execute("right")), "I.RotateRight"));
        menu.Items.Add(WithIcon(Item(L.T("Create resized copies…"), () => vm.OpenResizeCommand.Execute(null)), "I.Resize"));
        if (n == 1) menu.Items.Add(WithIcon(Item(L.T("Edit…"), () => vm.OpenEditorCommand.Execute(null)), "I.Edit"));
        menu.Items.Add(WithIcon(Item(n == 1 ? L.T("Rename…") : L.T("Batch rename…"), () => vm.OpenRenameCommand.Execute(null)), "I.Rename"));
        menu.Items.Add(WithIcon(Item(L.T("Move to folder…"), () => vm.MoveToFolderCommand.Execute(null)), "I.Move"));
        var album = WithIcon(new MenuItem { Header = L.T("Album") }, "I.Album");
        foreach (var entry in AlbumMenuItems(vm)) album.Items.Add(entry);
        menu.Items.Add(album);
        menu.Items.Add(WithIcon(Item(vm.DevMode ? L.T("Analyze (dev mode)") : L.T("Analyze"), () => vm.AnalyzeCommand.Execute(null)), "I.Analyze"));
        menu.Items.Add(new Separator());
        menu.Items.Add(WithIcon(Item(L.T("Copy"), async () => await vm.CopyToClipboardCommand.ExecuteAsync(null)), "I.Copy"));
        menu.Items.Add(WithIcon(Item(L.T("Export…"), () => vm.OpenExportCommand.Execute(null)), "I.Export"));
        menu.Items.Add(WithIcon(Item(L.T("Print…"), () => vm.PrintCommand.Execute(null)), "I.Print"));
        menu.Items.Add(WithIcon(Item(L.T("Clean metadata…"), () => vm.AskStripCommand.Execute(null)), "I.Shield"));
        menu.Items.Add(new Separator());
        menu.Items.Add(WithIcon(Item(n == 1 ? L.T("Delete") : L.F($"Delete {n} images"), () => vm.AskDeleteCommand.Execute(null)), "I.Delete"));
        menu.Open(card);
        e.Handled = true;
    }

    // Folder tree context menu: new folder inside the one under the pointer, and open it in the Explorer.
    private void OnTreeContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (e.Source is not Control source || Vm is not { } vm) return;
        var row = source.FindAncestorOfType<TreeViewItem>(includeSelf: true);
        if (row?.DataContext is not FolderNodeViewModel node) return;
        var menu = new ContextMenu();
        menu.Items.Add(WithIcon(Item(L.T("New folder…"), () => vm.OpenNewFolderCommand.Execute(node)), "I.FolderPlus"));
        menu.Items.Add(WithIcon(Item(L.T("Compare with another folder…"), () => vm.OpenCompareCommand.Execute(node)), "I.Compare"));
        menu.Items.Add(WithIcon(Item(L.T("Open in Explorer"), () => Services.SystemExplorer.Reveal(node.Path)), "I.FolderOpen"));
        menu.Open(row);
        e.Handled = true;
    }

    private void OnAlbumMenuClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control button || Vm is not { } vm) return;
        var flyout = new MenuFlyout();
        foreach (var entry in AlbumMenuItems(vm)) flyout.Items.Add(entry);
        flyout.ShowAt(button);
    }

    /// <summary>Album entries for the selection: add to an existing one, create a new one, remove from the current one.</summary>
    private static IEnumerable<Control> AlbumMenuItems(MainWindowViewModel vm)
    {
        var selected = vm.GetSelectedItems();
        foreach (var album in vm.Albums.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            bool all = selected.All(i => album.Contains(i.Path));
            var entry = Item(all ? L.F($"✓ Add to «{album.Name}»") : L.F($"Add to «{album.Name}»"), () => vm.AddSelectionToAlbum(album));
            entry.IsEnabled = !all;
            yield return entry;
        }
        if (vm.Albums.Count > 0) yield return new Separator();
        yield return Item(L.T("New album from the selection…"), () => vm.OpenNewAlbumForSelectionCommand.Execute(null));
        if (vm.SelectedCatalog?.Album is { } current && selected.Any(i => current.Contains(i.Path)))
            yield return Item(L.F($"Remove from «{current.Name}»"), () => vm.RemoveSelectionFromAlbum(current));
    }

    /// <summary>Gives a menu entry the same icon as its button (Font Awesome «I.…» resource).</summary>
    private static MenuItem WithIcon(MenuItem item, string iconKey)
    {
        if (Services.Icons.Get(iconKey) is { } geometry)
            item.Icon = new PathIcon { Data = geometry, Width = 16, Height = 16 };
        return item;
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

    // Loads the thumbnails near the visible area and releases the distant ones.
    // The release distance is larger than the load distance so work isn't repeated on small scrolls.
    private const double LoadMarginScreens = 1;
    private const double ReleaseMarginScreens = 3;

    private void OnCardViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        if (sender is not Control { DataContext: ImageItemViewModel item } card) return;
        var vp = e.EffectiveViewport;
        if (vp.Height <= 0) return;

        // Vertical distance between the card (0..Bounds.Height) and the visible area.
        double distance = Math.Max(0, Math.Max(vp.Top - card.Bounds.Height, -vp.Bottom));
        bool near = distance <= vp.Height * LoadMarginScreens;

        // "near" enables the skeleton animation only where it can be seen.
        card.Classes.Set("near", near);

        if (near)
            item.EnsureThumbnail(ThumbnailWidthFor(card));
        else if (distance > vp.Height * ReleaseMarginScreens && Vm?.Selected != item && Vm?.Current != item)
            item.ReleaseThumbnail();
    }

    // When the gallery size changes, cards that already have a thumbnail adjust it to their new width.
    private void OnCardSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged && sender is Control { DataContext: ImageItemViewModel item } card)
            item.ResizeThumbnail(ThumbnailWidthFor(card));
    }

    // Decode width = actual card width in screen pixels, rounded to multiples of 80
    // so it isn't decoded again for changes of a few pixels.
    private static int ThumbnailWidthFor(Control card)
    {
        double scaling = TopLevel.GetTopLevel(card)?.RenderScaling ?? 1;
        double px = card.Bounds.Width > 0 ? card.Bounds.Width * scaling : 400;
        return Math.Clamp((int)Math.Ceiling(px / 80) * 80, 160, 1600);
    }

    // ── Gallery keyboard ──

    /// <summary>Is the focus on the gallery (or on no control that uses the arrow keys)?</summary>
    private bool GalleryHasFocus()
    {
        var focused = FocusManager?.GetFocusedElement();
        return focused is null || focused == this || focused is Visual v && (v == Gallery || GalleryScroll.IsVisualAncestorOf(v));
    }

    private void MoveInGallery(MainWindowViewModel vm, Key key, bool extend)
    {
        if (vm.Images.Count == 0) return;
        ImageItemViewModel? next;
        if (vm.Current is not { } current || !vm.Images.Contains(current)) next = vm.Images[0];
        else
        {
            var (dx, dy) = key switch { Key.Left => (-1, 0), Key.Right => (1, 0), Key.Up => (0, -1), _ => (0, 1) };
            next = Gallery.Neighbor(current, dx, dy) as ImageItemViewModel;
        }
        if (next is null) return;
        vm.ClickSelect(next, ctrl: false, shift: extend);
        Gallery.ScrollIntoView(next);
    }

    // ── Viewer ──

    private void OnViewerBackgroundTapped(object? sender, TappedEventArgs e)
    {
        // Close only when clicking outside the image
        if (e.Source == sender) Vm?.CloseViewer();
    }

    // Zoom and pan shared by the viewer and the comparison.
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
        ZoomText.Text = _zoom <= 1.001 ? L.T("Fit") : $"{_zoom * 100:0} %";
        ViewerBrackets.IsVisible = identity;
        ViewerFrame.RenderTransform = identity ? null : Make();
        CompareLeftImage.RenderTransform = identity ? null : Make();
        CompareRightImage.RenderTransform = identity ? null : Make();
    }

    private void ZoomBy(double factor)
    {
        _zoom = Math.Clamp(_zoom * factor, 1, 8);
        if (_zoom <= 1.001) _pan = default;
        ApplyViewerTransform();
    }

    private void OnZoomIn(object? sender, RoutedEventArgs e) => ZoomBy(1.25);
    private void OnZoomOut(object? sender, RoutedEventArgs e) => ZoomBy(1 / 1.25);
    private void OnZoomFit(object? sender, RoutedEventArgs e) => ResetZoom();

    /// <summary>
    /// Tints the viewer's background glow with the photo's colors: the average of its left half
    /// top-left and that of the right half bottom-right, more saturated and with restrained brightness.
    /// Reads only a few scattered rows, so it costs the same with a thumbnail as with the full image.
    /// </summary>
    private void UpdateAmbient(Avalonia.Media.Imaging.Bitmap? bmp)
    {
        if (bmp is null) return;
        try
        {
            var size = bmp.PixelSize;
            if (size.Width < 2 || size.Height < 2) return;
            bool rgba = bmp.Format is { } f && f == Avalonia.Platform.PixelFormats.Rgba8888;
            var row = new byte[size.Width * 4];
            double[] left = new double[4], right = new double[4];
            var handle = System.Runtime.InteropServices.GCHandle.Alloc(row, System.Runtime.InteropServices.GCHandleType.Pinned);
            try
            {
                const int rows = 14;
                int step = Math.Max(1, size.Width / 48);
                for (int r = 0; r < rows; r++)
                {
                    int y = (int)((r + 0.5) * size.Height / rows);
                    bmp.CopyPixels(new PixelRect(0, y, size.Width, 1), handle.AddrOfPinnedObject(), row.Length, row.Length);
                    for (int x = 0; x < size.Width; x += step)
                    {
                        var acc = x < size.Width / 2 ? left : right;
                        int o = x * 4;
                        acc[0] += row[o]; acc[1] += row[o + 1]; acc[2] += row[o + 2]; acc[3]++;
                    }
                }
            }
            finally { handle.Free(); }

            Color Tint(double[] a)
            {
                double n = Math.Max(1, a[3]);
                byte c0 = (byte)(a[0] / n), c1 = (byte)(a[1] / n), c2 = (byte)(a[2] / n);
                var c = rgba ? Color.FromRgb(c0, c1, c2) : Color.FromRgb(c2, c1, c0);
                var hsv = c.ToHsv();
                return new HsvColor(1, hsv.H, Math.Min(1, hsv.S * 1.35 + 0.12), Math.Clamp(hsv.V * 1.1, 0.45, 0.8)).ToRgb();
            }
            AnimateGlow(Tint(left), Tint(right));
        }
        catch { /* unusual format: the previous glow stays */ }
    }

    // Glow transition: blends the current colors with the new ones over 0.7 s (eased at the end).
    private DispatcherTimer? _glowTimer;
    private Color _glowFromA, _glowFromB, _glowToA, _glowToB;
    private DateTime _glowStart;
    private static readonly TimeSpan GlowDuration = TimeSpan.FromMilliseconds(700);

    private void AnimateGlow(Color a, Color b)
    {
        _glowFromA = GlowColor(AmbientA);
        _glowFromB = GlowColor(AmbientB);
        _glowToA = a;
        _glowToB = b;
        _glowStart = DateTime.Now;
        _glowTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => StepGlow());
        _glowTimer.Start();
    }

    private void StepGlow()
    {
        double t = Math.Clamp((DateTime.Now - _glowStart) / GlowDuration, 0, 1);
        double e = 1 - Math.Pow(1 - t, 3);   // cubic ease-out
        SetGlow(AmbientA, Mix(_glowFromA, _glowToA, e));
        SetGlow(AmbientB, Mix(_glowFromB, _glowToB, e));
        if (t >= 1) _glowTimer?.Stop();
    }

    private static Color Mix(Color x, Color y, double t) => Color.FromRgb(
        (byte)Math.Round(x.R + (y.R - x.R) * t), (byte)Math.Round(x.G + (y.G - x.G) * t), (byte)Math.Round(x.B + (y.B - x.B) * t));

    private static Color GlowColor(Border b) =>
        b.Background is RadialGradientBrush { GradientStops.Count: > 0 } g ? g.GradientStops[0].Color : Colors.Black;

    private static void SetGlow(Border b, Color c)
    {
        if (b.Background is RadialGradientBrush { GradientStops.Count: 2 } g)
        {
            g.GradientStops[0].Color = c;
            g.GradientStops[1].Color = Color.FromArgb(0, c.R, c.G, c.B);
        }
    }

    private void ResetZoom()
    {
        _zoom = 1;
        _pan = default;
        ApplyViewerTransform();
    }

    // ── Crop in the editor ──

    private Point? _cropStart;

    /// <summary>Rectangle where the image is drawn inside the editor area (Stretch=Uniform centers it).</summary>
    private Rect EditorImageRect()
    {
        var b = EditorImage.Bounds;
        if (Vm?.EditorPreview is not { } src || b.Width <= 0) return default;
        var size = src.Size;
        if (size.Width <= 0) return default;
        double s = Math.Min(b.Width / size.Width, b.Height / size.Height);
        double w = size.Width * s, h = size.Height * s;
        return new Rect(b.X + (b.Width - w) / 2, b.Y + (b.Height - h) / 2, w, h);
    }

    private void OnCropPressed(object? sender, PointerPressedEventArgs e)
    {
        var p = e.GetPosition(EditorArea);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || !EditorImageRect().Contains(p)) return;
        _cropStart = p;
        e.Pointer.Capture(EditorArea);
    }

    private void OnCropMoved(object? sender, PointerEventArgs e)
    {
        if (_cropStart is not { } start || Vm is not { } vm) return;
        var img = EditorImageRect();
        var p = e.GetPosition(EditorArea);
        double x2 = Math.Clamp(p.X, img.X, img.Right), y2 = Math.Clamp(p.Y, img.Y, img.Bottom);
        double w = x2 - start.X, h = y2 - start.Y;
        if (vm.CropAspect is { } aspect && Math.Abs(w) > 1)
        {
            // The height is fitted to the ratio and, if it goes outside the image, the width is reduced.
            h = Math.Sign(h == 0 ? 1 : h) * Math.Abs(w) / aspect;
            double maxH = h > 0 ? img.Bottom - start.Y : start.Y - img.Y;
            if (Math.Abs(h) > maxH) { h = Math.Sign(h) * maxH; w = Math.Sign(w) * maxH * aspect; }
        }
        ShowCrop(new Rect(Math.Min(start.X, start.X + w), Math.Min(start.Y, start.Y + h), Math.Abs(w), Math.Abs(h)));
    }

    private void OnCropReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_cropStart is null || Vm is not { } vm) return;
        _cropStart = null;
        e.Pointer.Capture(null);
        var r = new Rect(Canvas.GetLeft(CropRect), Canvas.GetTop(CropRect), CropRect.Width, CropRect.Height);
        var img = EditorImageRect();
        if (!CropRect.IsVisible || r.Width < 8 || r.Height < 8 || img.Width <= 0) { vm.EditCrop = null; CropRect.IsVisible = false; return; }
        vm.EditCrop = new Rect((r.X - img.X) / img.Width, (r.Y - img.Y) / img.Height, r.Width / img.Width, r.Height / img.Height);
    }

    private void ShowCrop(Rect r)
    {
        Canvas.SetLeft(CropRect, r.X);
        Canvas.SetTop(CropRect, r.Y);
        CropRect.Width = r.Width;
        CropRect.Height = r.Height;
        CropRect.IsVisible = r.Width > 1 && r.Height > 1;
    }

    /// <summary>Repositions the crop rectangle (e.g. when the window is resized).</summary>
    private void SyncCropRect()
    {
        if (Vm?.EditCrop is not { } c) { CropRect.IsVisible = false; return; }
        var img = EditorImageRect();
        ShowCrop(new Rect(img.X + c.X * img.Width, img.Y + c.Y * img.Height, c.Width * img.Width, c.Height * img.Height));
    }

    // ── Custom title bar ──

    /// <summary>
    /// Does the click land on a free area of the bar (background, logo or title) and not on a button, the search or the
    /// slider? It walks from the pressed element up to the bar: the window is also a templated
    /// control, so you can't look for «any templated ancestor».
    /// </summary>
    private bool IsEmptyTitleArea(object? source)
    {
        for (var v = source as Visual; v is not null && v != TitleBar; v = v.GetVisualParent())
            if (v is TemplatedControl and not UserControl) return false;
        return true;
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (IsEmptyTitleArea(e.Source) && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.ClickCount == 1)
            BeginMoveDrag(e);
    }

    private void OnTitleBarDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (!IsEmptyTitleArea(e.Source)) return;
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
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

        // On top of everything: dialogs and the analysis window close with Esc.
        if (vm.IsDialogOpen)
        {
            if (vm.IsDeleteDialog && e.Key is Key.LeftCtrl or Key.RightCtrl) vm.DeletePermanently = true;
            if (e.Key == Key.Escape) { vm.CloseDialogCommand.Execute(null); e.Handled = true; }
            return;
        }
        if (vm.Inspector.IsOpen)
        {
            if (e.Key == Key.Escape) { vm.Inspector.CloseCommand.Execute(null); e.Handled = true; }
            return;
        }
        if (vm.IsEditorOpen)
        {
            if (e.Key == Key.Escape) { vm.CloseEditorCommand.Execute(null); e.Handled = true; }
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
            if (HandleVideoKey(e.Key)) { e.Handled = true; return; }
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

        // Find copies window (under the viewer and editor its actions open). Esc unselects, then closes it;
        // the selection bar's keys work on the selected results; the rest belong to its fields.
        if (vm.SimilarSearch.IsOpen)
        {
            bool ctrlDown = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
            if (e.Key == Key.Escape)
            {
                if (vm.HasSelection) vm.ClearSelectionCommand.Execute(null);
                else vm.SimilarSearch.CloseCommand.Execute(null);
                e.Handled = true;
                return;
            }
            if (e.Source is TextBox) return;
            switch (e.Key)
            {
                case Key.Z when ctrlDown && vm.UndoCommand.CanExecute(null): await vm.UndoCommand.ExecuteAsync(null); break;
                case Key.C when ctrlDown && vm.CopyToClipboardCommand.CanExecute(null): await vm.CopyToClipboardCommand.ExecuteAsync(null); break;
                case Key.Delete when vm.AskDeleteCommand.CanExecute(null): vm.AskDeleteCommand.Execute(null); break;
                case Key.F2 when vm.OpenRenameCommand.CanExecute(null): vm.OpenRenameCommand.Execute(null); break;
                case >= Key.D0 and <= Key.D5 when !ctrlDown && vm.HasSelection: vm.SetRatingCommand.Execute(((int)(e.Key - Key.D0)).ToString()); break;
                default: return;
            }
            e.Handled = true;
            return;
        }

        bool ctrlKey =e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (e.Key == Key.F && ctrlKey) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; return; }

        // Gallery. Don't interfere while typing in a text field.
        if (e.Source is TextBox) return;
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        switch (e.Key)
        {
            case Key.A when ctrl: vm.SelectAllCommand.Execute(null); break;
            case Key.Z when ctrl && vm.UndoCommand.CanExecute(null): await vm.UndoCommand.ExecuteAsync(null); break;
            case Key.C when ctrl && vm.CopyToClipboardCommand.CanExecute(null): await vm.CopyToClipboardCommand.ExecuteAsync(null); break;
            case Key.V when ctrl: await vm.PasteFromClipboardCommand.ExecuteAsync(null); break;
            case Key.Escape when vm.HasSelection: vm.ClearSelectionCommand.Execute(null); break;
            case Key.Delete when vm.AskDeleteCommand.CanExecute(null): vm.AskDeleteCommand.Execute(null); break;
            case Key.F2 when vm.OpenRenameCommand.CanExecute(null): vm.OpenRenameCommand.Execute(null); break;
            case >= Key.D0 and <= Key.D5 when !ctrl && vm.HasSelection: vm.SetRatingCommand.Execute(((int)(e.Key - Key.D0)).ToString()); break;
            case >= Key.NumPad0 and <= Key.NumPad5 when vm.HasSelection: vm.SetRatingCommand.Execute(((int)(e.Key - Key.NumPad0)).ToString()); break;
            case Key.F when !ctrl && vm.HasSelection: vm.ToggleFavoriteCommand.Execute(null); break;
            case Key.Left or Key.Right or Key.Up or Key.Down when GalleryHasFocus():
                MoveInGallery(vm, e.Key, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                break;
            case Key.Home or Key.End when GalleryHasFocus() && vm.Images.Count > 0:
                var target = e.Key == Key.Home ? vm.Images[0] : vm.Images[^1];
                vm.ClickSelect(target, false, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                Gallery.ScrollIntoView(target);
                break;
            case Key.Enter when GalleryHasFocus() && vm.Current is { } toOpen:
                ResetZoom();
                await vm.Open(toOpen);
                break;
            default: return;
        }
        e.Handled = true;
    }
}
