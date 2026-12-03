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
        // Los catálogos (años, formatos, álbumes…) abarcan toda la biblioteca y sus contadores también:
        // elegir una carpeta vuelve a «Todas las imágenes» para no mezclar los dos filtros.
        if (value is not null && SelectedCatalog is { IsAll: false })
            WithoutFilter(() => SelectedCatalog = Catalogs.FirstOrDefault(c => c.IsAll));
        ApplyFilter();
    }

    partial void OnSelectedCatalogChanged(CatalogViewModel? value)
    {
        if (value is not { IsAlbum: true }) IsConfirmingDelete = false;
        if (_suppressFilter || value is { IsHeader: true }) return;
        // Un catálogo muestra todas sus imágenes, estén en la carpeta que estén (como dice su contador).
        if (value is { IsAll: false } && SelectedFolder is not null)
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
        if (!MatchesFilters(item)) return false;
        if (SelectedCatalog is { IsAll: false, Filter: { } only }) return only(item);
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
        if (IsDuplicatesMode)
        {
            // Cambiar de carpeta, catálogo o filtro sale del modo duplicados.
            IsDuplicatesMode = false;
            _duplicateGroup = null;
            _duplicateGroups = new();
            GalleryLayoutChanged?.Invoke();
        }
        var visible = Sorted(_all.Where(Matches));
        _matchCount = visible.Count;
        var keep = visible.ToHashSet();
        // Las tarjetas que desaparecen ya no reciben avisos de desplazamiento: libera sus miniaturas aquí.
        foreach (var item in Images)
            if (!keep.Contains(item) && item != Current) item.ReleaseThumbnail();
        Images = new ObservableCollection<ImageItemViewModel>(visible);
        KeepVisibleSelection();
        UpdateStatus();
    }

    public bool IsGalleryEmpty => Images.Count == 0 && _all.Count > 0 && _scanningDrive is null;

    private void UpdateStatus()
    {
        OnPropertyChanged(nameof(IsGalleryEmpty));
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
        if (HasActiveFilters) parts.Add(string.IsNullOrWhiteSpace(SearchText) ? "con filtros" : $"«{SearchText.Trim()}»");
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
        var snapshot = SnapshotAlbums();
        _albums.Add(new Album { Name = name });
        if (!SaveAlbums()) { _albums.RemoveAt(_albums.Count - 1); return; }
        PushAlbumUndo($"crear el álbum «{name}»", snapshot);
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
        var snapshot = SnapshotAlbums();
        int index = _albums.IndexOf(album);
        _albums.Remove(album);
        if (!SaveAlbums()) { _albums.Insert(index, album); return; }
        PushAlbumUndo($"eliminar el álbum «{album.Name}»", snapshot);
        RebuildCatalogs(CatalogViewModel.AllKey, reapplyFilter: true);
        Status = $"Álbum «{album.Name}» eliminado.";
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
        int i = PositionInGallery(Selected, out bool exact);
        // Si la imagen ya no está en la lista (se borró), «siguiente» es la que ocupa ahora su sitio.
        int j = exact || delta < 0 ? i + delta : i;
        j = (j % Images.Count + Images.Count) % Images.Count;
        return Open(Images[j]);
    }

    /// <summary>
    /// Posición de una imagen en la galería. Si el objeto fue sustituido (el archivo cambió en disco) se
    /// busca por ruta; si ya no está, se devuelve dónde le tocaría estar según el orden actual, para que el
    /// visor siga desde ahí y no salte al principio.
    /// </summary>
    private int PositionInGallery(ImageItemViewModel item, out bool exact)
    {
        exact = true;
        int i = Images.IndexOf(item);
        if (i >= 0) return i;
        for (int k = 0; k < Images.Count; k++)
            if (Images[k].Path.Equals(item.Path, StringComparison.OrdinalIgnoreCase)) return k;
        exact = false;
        int lo = 0, hi = Images.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (Compare(Images[mid], item) < 0) lo = mid + 1;
            else hi = mid;
        }
        return Math.Min(lo, Images.Count - 1);
    }

    public string SelectedInfo => Selected is null
        ? string.Empty
        : $"{Selected.Name}  ·  {Selected.Modified:g}  ·  {Selected.Size / 1024.0:N0} KB";

    partial void OnSelectedChanged(ImageItemViewModel? value) => OnPropertyChanged(nameof(SelectedInfo));
}
