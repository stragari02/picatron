using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Picatron.Services;

namespace Picatron.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    private CancellationTokenSource? _cts;

    /// <summary>
    /// Máximo de imágenes en la galería a la vez: cada tarjeta es un control, y una unidad entera
    /// puede tener decenas de miles. Para ver el resto hay que elegir una subcarpeta.
    /// </summary>
    public const int MaxShown = 1000;

    /// <summary>Todas las imágenes indexadas, sin filtrar.</summary>
    private readonly List<ImageItemViewModel> _all = new();

    /// <summary>Imágenes que cumplen el filtro actual (pueden ser más de las que se muestran).</summary>
    private int _matchCount;

    /// <summary>Unidad que se está indexando, para la barra de estado.</summary>
    private string? _scanningDrive;

    /// <summary>Evita que los cambios de selección hechos por código vuelvan a filtrar.</summary>
    private bool _suppressFilter;

    private readonly List<Album> _albums = AlbumStore.Load();
    public IReadOnlyList<Album> Albums => _albums;

    /// <summary>Imágenes que se muestran en la galería (filtradas por carpeta y catálogo).</summary>
    [ObservableProperty] private ObservableCollection<ImageItemViewModel> _images = new();

    public string PicturesFolder { get; } = ImageScanner.GetPicturesFolder();
    [ObservableProperty] private string _status = "Buscando imágenes…";

    // Tamaños de la galería (ancho de columna en px), de menor a mayor.
    private static readonly (string Name, double Width)[] Sizes =
    {
        ("Pequeño", 150),
        ("Pinterest", 236),
        ("Mediano", 320),
        ("Grande", 520),
    };

    public int MaxSizeLevel => Sizes.Length - 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ColumnWidth), nameof(SizeName))]
    private double _sizeLevel = 1; // Pinterest

    private int SizeIndex => Math.Clamp((int)Math.Round(SizeLevel), 0, Sizes.Length - 1);
    public double ColumnWidth => Sizes[SizeIndex].Width;
    public string SizeName => Sizes[SizeIndex].Name;

    // ── Panel lateral: árbol, catálogos, información ─────────────────

    private FolderTree _tree = new();

    [ObservableProperty] private ObservableCollection<FolderNodeViewModel> _folderRoots = new();

    [ObservableProperty] private FolderNodeViewModel? _selectedFolder;

    [ObservableProperty] private ObservableCollection<CatalogViewModel> _catalogs = new();

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BeginDeleteAlbumCommand))]
    [NotifyPropertyChangedFor(nameof(DeleteAlbumPrompt))]
    private CatalogViewModel? _selectedCatalog;

    /// <summary>Imagen seleccionada en la galería; su información aparece en el panel lateral.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCurrent))]
    private ImageItemViewModel? _current;

    public bool HasCurrent => Current is not null;

    partial void OnSelectedFolderChanged(FolderNodeViewModel? value)
    {
        if (_suppressFilter) return;
        // Los álbumes reúnen imágenes de cualquier carpeta: elegir una carpeta sale del álbum.
        if (value is not null && SelectedCatalog is { IsAlbum: true })
            WithoutFilter(() => SelectedCatalog = Catalogs.FirstOrDefault(c => c.IsAll));
        ApplyFilter();
    }

    partial void OnSelectedCatalogChanged(CatalogViewModel? value)
    {
        if (value is not { IsAlbum: true }) IsConfirmingDelete = false;
        if (_suppressFilter || value is { IsHeader: true }) return;
        // Un álbum se muestra completo, sin el filtro de carpeta.
        if (value is { IsAlbum: true } && SelectedFolder is not null)
            WithoutFilter(() => SelectedFolder = null);
        ApplyFilter();
    }

    private void WithoutFilter(Action action)
    {
        var previous = _suppressFilter;
        _suppressFilter = true;
        try { action(); }
        finally { _suppressFilter = previous; }
    }

    private bool Matches(ImageItemViewModel item)
    {
        if (SelectedCatalog is { IsAlbum: true, Filter: { } inAlbum }) return inAlbum(item);
        if (SelectedFolder is { } folder && !IsInFolder(item, folder.Path)) return false;
        if (SelectedCatalog is { Filter: { } filter } && !filter(item)) return false;
        return true;
    }

    private static bool IsInFolder(ImageItemViewModel item, string folder)
    {
        if (item.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase)) return true;
        var prefix = folder.EndsWith(Path.DirectorySeparatorChar) ? folder : folder + Path.DirectorySeparatorChar;
        return item.Folder.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private void ApplyFilter()
    {
        var visible = new List<ImageItemViewModel>(Math.Min(MaxShown, _all.Count));
        _matchCount = 0;
        foreach (var item in _all)
        {
            if (!Matches(item)) continue;
            _matchCount++;
            if (visible.Count < MaxShown) visible.Add(item);
        }
        var keep = visible.ToHashSet();
        // Las tarjetas que desaparecen ya no reciben avisos de desplazamiento: libera sus miniaturas aquí.
        foreach (var item in Images)
            if (!keep.Contains(item) && item != Current) item.ReleaseThumbnail();
        Images = new ObservableCollection<ImageItemViewModel>(visible);
        KeepVisibleSelection();
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        var scanning = _scanningDrive is { } d ? $" · indexando {d}…" : string.Empty;
        if (_all.Count == 0)
        {
            Status = _scanningDrive is null ? "No se encontraron imágenes" : $"Indexando {_scanningDrive}…";
            return;
        }

        if (SelectedCatalog is { IsAlbum: true } album)
        {
            Status = _matchCount == 0
                ? $"El álbum «{album.Name}» está vacío: clic derecho en una imagen → Añadir a álbum"
                : $"{_matchCount:N0} imágenes · álbum «{album.Name}»{scanning}";
            return;
        }

        var parts = new List<string> { SelectedFolder?.Name ?? "todas las unidades" };
        if (SelectedCatalog is { IsAll: false, IsHeader: false } c) parts.Add(c.Name);
        var where = string.Join(" · ", parts);
        Status = _matchCount > Images.Count
            ? $"Mostrando {Images.Count:N0} de {_matchCount:N0} imágenes · {where} — elige una subcarpeta para ver el resto{scanning}"
            : $"{_matchCount:N0} imágenes · {where}{scanning}";
    }

    /// <summary>Reconstruye la lista de catálogos (contadores, álbumes) conservando la selección.</summary>
    private void RebuildCatalogs(string? selectKey = null, bool reapplyFilter = false)
    {
        var key = selectKey ?? SelectedCatalog?.Key ?? CatalogViewModel.AllKey;
        var list = CatalogViewModel.Build(_all, _albums);
        WithoutFilter(() =>
        {
            Catalogs = new ObservableCollection<CatalogViewModel>(list);
            SelectedCatalog = list.FirstOrDefault(c => c.Key == key) ?? list[0];
        });
        if (reapplyFilter) ApplyFilter();
        else UpdateStatus();
    }

    // ── Indexado ─────────────────────────────────────────────────

    public async Task LoadAsync()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        foreach (var old in Images) old.ReleaseThumbnail();
        _all.Clear();
        _matchCount = 0;
        Select(null);

        // Árbol: todas las unidades, y la carpeta Imágenes visible y seleccionada desde el principio.
        _tree = new FolderTree();
        var drives = ImageScanner.GetDrives();
        var driveNodes = drives.Select(d => _tree.AddDrive(d)).ToList();
        FolderRoots = _tree.Roots;
        var pictures = _tree.Ensure(PicturesFolder);
        FolderTree.Reveal(pictures);

        var roots = driveNodes.Select(n => (Path: n.Path, Node: n)).ToList();
        // Si la carpeta Imágenes no está en ninguna unidad local (p. ej. en red), se indexa aparte.
        if (!roots.Any(r => PicturesFolder.StartsWith(r.Path, StringComparison.OrdinalIgnoreCase)))
            roots.Insert(0, (PicturesFolder, pictures));

        WithoutFilter(() =>
        {
            Catalogs = new ObservableCollection<CatalogViewModel>(CatalogViewModel.Build(_all, _albums));
            SelectedCatalog = Catalogs.FirstOrDefault(c => c.IsAll);
            SelectedFolder = pictures;
        });
        Images = new ObservableCollection<ImageItemViewModel>();

        foreach (var root in roots) root.Node.IsScanning = true;
        foreach (var root in roots)
        {
            if (ct.IsCancellationRequested) return;
            _scanningDrive = root.Node.Name;
            UpdateStatus();
            await IndexAsync(root.Path, ct);
            if (ct.IsCancellationRequested) return;
            root.Node.IsScanning = false;
            _scanningDrive = null;
            RebuildCatalogs(); // contadores de años, formatos y álbumes con lo indexado hasta ahora
        }
    }

    private async Task IndexAsync(string root, CancellationToken ct)
    {
        var batch = new List<ImageItemViewModel>();
        await Task.Run(async () =>
        {
            foreach (var file in ImageScanner.Scan(root, ct))
            {
                batch.Add(new ImageItemViewModel(file));
                if (batch.Count >= 200) await Flush();
            }
            await Flush();
        }, ct);

        async Task Flush()
        {
            if (batch.Count == 0 || ct.IsCancellationRequested) return;
            var items = batch.ToArray();
            batch.Clear();
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested) return;
                foreach (var group in items.GroupBy(i => i.Folder, StringComparer.OrdinalIgnoreCase))
                    _tree.AddImages(group.Key, group.Count());
                foreach (var item in items)
                {
                    _all.Add(item);
                    if (!Matches(item)) continue;
                    _matchCount++;
                    if (Images.Count < MaxShown) Images.Add(item);
                }
                UpdateStatus();
            });
            // Las miniaturas se cargan desde la vista, solo para las tarjetas cercanas a la zona visible.
        }
    }

    [RelayCommand]
    private void OpenRootInExplorer() => SystemExplorer.Reveal(SelectedFolder?.Path ?? PicturesFolder);

    [RelayCommand]
    private void RevealSelected()
    {
        if (Selected is not null) SystemExplorer.Reveal(Selected.Path);
    }

    [RelayCommand]
    private void RevealCurrent()
    {
        if (Current is not null) SystemExplorer.Reveal(Current.Path);
    }

    [RelayCommand]
    private Task OpenCurrent() => Open(Current);

    [RelayCommand]
    private Task Refresh() => LoadAsync();

    // ── Álbumes ──────────────────────────────────────────────────

    [ObservableProperty] private bool _isCreatingAlbum;
    [ObservableProperty] private string _newAlbumName = string.Empty;
    [ObservableProperty] private string? _albumError;
    [ObservableProperty] private bool _isConfirmingDelete;

    public string DeleteAlbumPrompt => SelectedCatalog?.Album is { } a
        ? $"¿Eliminar el álbum «{a.Name}»? Las imágenes no se borran del disco."
        : string.Empty;

    [RelayCommand]
    private void BeginCreateAlbum()
    {
        IsConfirmingDelete = false;
        NewAlbumName = string.Empty;
        AlbumError = null;
        IsCreatingAlbum = true;
    }

    [RelayCommand]
    private void CreateAlbum()
    {
        var name = NewAlbumName.Trim();
        if (name.Length == 0)
        {
            AlbumError = "Escribe un nombre.";
            return;
        }
        if (_albums.Any(a => a.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)))
        {
            AlbumError = "Ya existe un álbum con ese nombre.";
            return;
        }
        _albums.Add(new Album { Name = name });
        if (!SaveAlbums()) { _albums.RemoveAt(_albums.Count - 1); return; }
        IsCreatingAlbum = false;
        RebuildCatalogs();
        Status = $"Álbum «{name}» creado. Clic derecho en una imagen → Añadir a álbum.";
    }

    [RelayCommand]
    private void CancelAlbumEdit()
    {
        IsCreatingAlbum = false;
        IsConfirmingDelete = false;
        AlbumError = null;
    }

    private bool CanDeleteAlbum() => SelectedCatalog?.IsAlbum == true;

    [RelayCommand(CanExecute = nameof(CanDeleteAlbum))]
    private void BeginDeleteAlbum()
    {
        IsCreatingAlbum = false;
        IsConfirmingDelete = true;
    }

    [RelayCommand]
    private void DeleteAlbum()
    {
        IsConfirmingDelete = false;
        if (SelectedCatalog?.Album is not { } album) return;
        int index = _albums.IndexOf(album);
        _albums.Remove(album);
        if (!SaveAlbums()) { _albums.Insert(index, album); return; }
        RebuildCatalogs(CatalogViewModel.AllKey, reapplyFilter: true);
        Status = $"Álbum «{album.Name}» eliminado.";
    }

    public void AddToAlbum(Album album, ImageItemViewModel item)
    {
        if (!album.Paths.Add(item.Path)) return;
        if (!SaveAlbums()) { album.Paths.Remove(item.Path); return; }
        RebuildCatalogs();
        Status = $"«{item.Name}» añadida al álbum «{album.Name}».";
    }

    public void RemoveFromAlbum(Album album, ImageItemViewModel item)
    {
        if (!album.Paths.Remove(item.Path)) return;
        if (!SaveAlbums()) { album.Paths.Add(item.Path); return; }
        RebuildCatalogs(reapplyFilter: true);
    }

    private bool SaveAlbums()
    {
        try
        {
            AlbumStore.Save(_albums);
            return true;
        }
        catch (Exception ex)
        {
            Status = $"No se pudieron guardar los álbumes: {ex.Message}";
            return false;
        }
    }

    // ── Visor ampliado ─────────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsViewerOpen))]
    private ImageItemViewModel? _selected;

    [ObservableProperty] private Bitmap? _fullImage;

    public bool IsViewerOpen => Selected is not null;

    [RelayCommand]
    public async Task Open(ImageItemViewModel? item)
    {
        if (item is null) return;
        Select(item);
        Selected = item;
        SetFullImage(item.Thumbnail, owned: false); // muestra la miniatura al instante
        var full = await ThumbnailLoader.LoadFullAsync(item.Path, MaxViewerSide);
        if (Selected == item && full is not null) SetFullImage(full, owned: true);
        else full?.Dispose();
    }

    [RelayCommand]
    public void CloseViewer()
    {
        Selected = null;
        SetFullImage(null, owned: false);
    }

    private const int MaxViewerSide = 4096;

    // Imagen del visor que pertenece al visor (no es la miniatura de la galería) y debe liberarse.
    private Bitmap? _ownedFullImage;

    private void SetFullImage(Bitmap? bitmap, bool owned)
    {
        var previous = _ownedFullImage;
        FullImage = bitmap;
        _ownedFullImage = owned ? bitmap : null;
        if (previous is not null && previous != bitmap) previous.Dispose();
    }

    [RelayCommand]
    public Task Next() => Step(1);

    [RelayCommand]
    public Task Previous() => Step(-1);

    private Task Step(int delta)
    {
        if (Selected is null || Images.Count == 0) return Task.CompletedTask;
        int i = Images.IndexOf(Selected);
        int j = (i + delta + Images.Count) % Images.Count;
        return Open(Images[j]);
    }

    public string SelectedInfo => Selected is null
        ? string.Empty
        : $"{Selected.Name}  ·  {Selected.Modified:g}  ·  {Selected.Size / 1024.0:N0} KB";

    partial void OnSelectedChanged(ImageItemViewModel? value) => OnPropertyChanged(nameof(SelectedInfo));
}
