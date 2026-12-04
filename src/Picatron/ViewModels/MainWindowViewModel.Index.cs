using System.Collections.ObjectModel;
using Avalonia.Threading;
using Picatron.Services;

namespace Picatron.ViewModels;

// Indexado: arranque desde el índice guardado, comprobación en segundo plano, vigilancia de carpetas
// y lectura de dimensiones.
public partial class MainWindowViewModel
{
    public AppSettings Settings { get; } = AppSettings.Load();

    private readonly Dictionary<string, ImageItemViewModel> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _excluded = new(StringComparer.OrdinalIgnoreCase);
    private List<string> _roots = new();
    private LibraryWatcher? _watcher;
    private DispatcherTimer? _watchTimer;
    private bool _indexDirty;
    private DateTime _lastIndexSave = DateTime.Now;

    private readonly TaskCompletionSource _firstImages = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Se completa cuando la galería ya tiene algo que enseñar: el índice guardado está cargado o terminó de
    /// recorrerse la primera unidad. La ventana de carga espera a esto.
    /// </summary>
    public Task FirstImagesReady => _firstImages.Task;

    public MainWindowViewModel()
    {
        SizeLevel = Settings.SizeLevel;
        DevMode = Settings.DevMode;
        InitBrowsing();
    }

    private static bool IsUnder(string path, string root) =>
        path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static bool SamePath(string a, string b) =>
        string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    public async Task LoadAsync()
    {
        // El anterior no se libera a propósito: tareas en segundo plano (dimensiones, vigilancia de carpetas) aún
        // consultan su token tras cancelarlo. Sin temporizadores no retiene recursos nativos y lo recoge el GC.
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        StopWatcher();
        foreach (var old in Images) old.ReleaseThumbnail();
        _all.Clear();
        _byPath.Clear();
        _matchCount = 0;
        Select(null);
        _excluded = Settings.ExcludedSet();
        ImageScanner.Configure(Settings.IncludeVideos);

        // Árbol: las unidades (o solo las carpetas elegidas en Ajustes) y la carpeta Imágenes seleccionada.
        _tree = new FolderTree();
        var roots = new List<(string Path, FolderNodeViewModel Node)>();
        var drives = ImageScanner.GetDrives();
        if (Settings.IndexedFolders.Count == 0)
        {
            foreach (var d in drives)
            {
                var node = _tree.AddDrive(d);
                roots.Add((node.Path, node));
            }
            if (!roots.Any(r => IsUnder(PicturesFolder, r.Path)))
                roots.Insert(0, (PicturesFolder, _tree.Ensure(PicturesFolder)));
        }
        else
        {
            foreach (var d in drives.Where(d => Settings.IndexedFolders.Any(f => IsUnder(f, d.RootDirectory.FullName))))
                _tree.AddDrive(d);
            foreach (var folder in Settings.IndexedFolders.Where(Directory.Exists))
            {
                var node = _tree.Ensure(folder);
                _tree.Pin(folder);
                roots.Add((folder, node));
            }
        }
        _roots = roots.Select(r => r.Path).ToList();
        FolderRoots = _tree.Roots;

        FolderNodeViewModel? start = null;
        if (roots.Any(r => IsUnder(PicturesFolder, r.Path)))
        {
            start = _tree.Ensure(PicturesFolder);
            _tree.Pin(PicturesFolder);
            FolderTree.Reveal(start);
        }
        WithoutFilter(() =>
        {
            Catalogs = new ObservableCollection<CatalogViewModel>(CatalogViewModel.Build(_all, _albums));
            SelectedCatalog = Catalogs.FirstOrDefault(c => c.IsAll);
            SelectedFolder = start;
        });
        Images = new ObservableCollection<ImageItemViewModel>();

        // 1) Índice guardado: la galería aparece al instante.
        var cached = await Task.Run(IndexCache.Load, ct);
        var usable = cached.Where(c => roots.Any(r => IsUnder(c.Path, r.Path)) && ImageScanner.IsRelevant(c.Path, _excluded)).ToList();
        bool fromCache = usable.Count > 0;
        if (fromCache)
        {
            AddItems(usable.Select(c => new ImageItemViewModel(c)));
            RebuildCatalogs();
            _firstImages.TrySetResult();
        }

        // 2) Recorrido del disco: completo la primera vez, o solo para aplicar diferencias.
        foreach (var root in roots) root.Node.IsScanning = true;

        // Primera vez (sin índice): la carpeta Imágenes va antes que nada, así la galería se abre con las fotos
        // del usuario en uno o dos segundos; luego su unidad se recorre sin volver a entrar en ella.
        string? picturesFirst = null;
        if (!fromCache && Directory.Exists(PicturesFolder)
            && roots.Any(r => IsUnder(PicturesFolder, r.Path) && !SamePath(r.Path, PicturesFolder)))
        {
            picturesFirst = PicturesFolder;
            _scanningDrive = Path.GetFileName(PicturesFolder.TrimEnd('\\', '/'));
            UpdateStatus();
            await IndexAsync(picturesFirst, ct);
            if (ct.IsCancellationRequested) return;
            RebuildCatalogs();
            _firstImages.TrySetResult();
        }

        foreach (var root in roots)
        {
            if (ct.IsCancellationRequested) return;
            _scanningDrive = root.Node.Name;
            UpdateStatus();
            if (fromCache) await ReconcileAsync(root.Path, ct);
            else await IndexAsync(root.Path, ct, picturesFirst is not null && IsUnder(picturesFirst, root.Path) ? picturesFirst : null);
            if (ct.IsCancellationRequested) return;
            root.Node.IsScanning = false;
            _scanningDrive = null;
            RebuildCatalogs();
            _firstImages.TrySetResult();
        }
        _firstImages.TrySetResult();

        SaveIndex();
        StartWatcher();
        _ = FillDimensionsAsync(ct);
    }

    /// <summary>Añade imágenes al índice, al árbol y (si cumplen el filtro) a la galería.</summary>
    private void AddItems(IEnumerable<ImageItemViewModel> items)
    {
        var list = items.Where(i => !_byPath.ContainsKey(i.Path)).ToList();
        foreach (var group in list.GroupBy(i => i.Folder, StringComparer.OrdinalIgnoreCase))
            _tree.AddImages(group.Key, group.Count());
        var matching = new List<ImageItemViewModel>();
        foreach (var item in list)
        {
            ApplyNotes(item);
            _all.Add(item);
            _byPath[item.Path] = item;
            if (Matches(item)) matching.Add(item);
        }
        _matchCount += matching.Count;
        // Pocas: se insertan en su sitio. Muchas: se rehace la lista ordenada de una vez (mucho más rápido).
        if (matching.Count <= 50) foreach (var item in matching) InsertSorted(item);
        else if (matching.Count > 0) Images = new ObservableCollection<ImageItemViewModel>(Sorted(Images.Concat(matching)));
        if (list.Count > 0) _indexDirty = true;
        UpdateStatus();
    }

    /// <summary>Primer indexado: muestra las imágenes según se encuentran.</summary>
    private async Task IndexAsync(string root, CancellationToken ct, string? skip = null)
    {
        var batch = new List<ImageItemViewModel>();
        var excluded = _excluded;
        await Task.Run(async () =>
        {
            foreach (var file in ImageScanner.Scan(root, excluded, ct, skip))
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
                if (!ct.IsCancellationRequested) AddItems(items);
            });
        }
    }

    /// <summary>Con índice guardado: recorre el disco y aplica solo altas, bajas y archivos modificados.</summary>
    private async Task ReconcileAsync(string root, CancellationToken ct)
    {
        var excluded = _excluded;
        List<FileInfo> scanned;
        try { scanned = await Task.Run(() => ImageScanner.Scan(root, excluded, ct).ToList(), ct); }
        catch (OperationCanceledException) { return; }
        if (ct.IsCancellationRequested) return;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changes = new List<(ImageItemViewModel, string?)>();
        var added = new List<ImageItemViewModel>();
        foreach (var f in scanned)
        {
            seen.Add(f.FullName);
            if (_byPath.TryGetValue(f.FullName, out var item))
            {
                if (!item.SameAs(f)) changes.Add((item, f.FullName));
            }
            else added.Add(new ImageItemViewModel(f));
        }
        foreach (var item in _all)
            if (IsUnder(item.Path, root) && !seen.Contains(item.Path) && _roots.Count(r => IsUnder(item.Path, r)) == 1)
                changes.Add((item, null));

        if (changes.Count > 0) ApplyFileChanges(changes);
        if (added.Count > 0) AddItems(added);
    }

    /// <summary>Lee en segundo plano las dimensiones que faltan, para que las tarjetas tengan su forma real.</summary>
    private async Task FillDimensionsAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(1500, ct);
            var pending = _all.Where(i => i.PixelWidth == 0).ToList();
            // Primero las de la galería, que son las que se ven.
            var shown = Images.ToHashSet();
            pending = pending.OrderBy(i => shown.Contains(i) ? 0 : 1).ToList();
            foreach (var chunk in pending.Chunk(300))
            {
                var sizes = await Task.Run(() => chunk.Select(i => (Item: i, Size: ThumbnailLoader.ReadSize(i.Path))).ToList(), ct);
                foreach (var (item, size) in sizes)
                    item.SetPixelSize(size?.Width ?? -1, size?.Height ?? -1);
                _indexDirty = true;
                GalleryLayoutChanged?.Invoke(); // las tarjetas toman su forma real
            }
            SaveIndex();
        }
        catch (OperationCanceledException) { /* se recargó la biblioteca: el nuevo recorrido las completará */ }
    }

    public void SaveIndex()
    {
        var snapshot = _all.Select(i => i.ToCache()).ToList();
        _indexDirty = false;
        _lastIndexSave = DateTime.Now;
        Task.Run(() => IndexCache.Save(snapshot));
    }

    // ── Vigilancia de carpetas ──

    private void StartWatcher()
    {
        StopWatcher();
        var excluded = _excluded;
        // Rutas sin extensión pueden ser carpetas (creadas o movidas): también interesan.
        _watcher = new LibraryWatcher(_roots, p => !Path.HasExtension(p) || ImageScanner.IsRelevant(p, excluded));
        _watchTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _watchTimer.Tick += async (_, _) => await ProcessWatcherAsync();
        _watchTimer.Start();
    }

    private void StopWatcher()
    {
        _watchTimer?.Stop();
        _watchTimer = null;
        _watcher?.Dispose();
        _watcher = null;
    }

    private bool _processing;

    private async Task ProcessWatcherAsync()
    {
        // Mientras Picatron hace sus propias operaciones, los avisos esperan: así no se pisan.
        if (_watcher is null || IsBusy || _processing) return;
        if (_indexDirty && (DateTime.Now - _lastIndexSave).TotalSeconds > 15) SaveIndex();
        var changes = _watcher.Drain();
        if (changes.Count == 0) return;
        _processing = true;
        try
        {
            if (changes.Any(c => c.Kind == FileChangeKind.Overflow))
            {
                foreach (var root in _roots) await ReconcileAsync(root, _cts?.Token ?? default);
                return;
            }

            var updates = new Dictionary<ImageItemViewModel, string?>();
            var additions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var folders = new List<string>();

            void UnderFolder(string folder, Func<ImageItemViewModel, string?> map)
            {
                foreach (var i in _all.Where(i => IsUnder(i.Path, folder) && !i.Path.Equals(folder, StringComparison.OrdinalIgnoreCase)))
                    updates[i] = map(i);
            }

            foreach (var c in changes)
            {
                switch (c.Kind)
                {
                    case FileChangeKind.Created or FileChangeKind.Changed:
                        if (Directory.Exists(c.Path)) { if (c.Kind == FileChangeKind.Created) folders.Add(c.Path); }
                        else if (File.Exists(c.Path) && ImageScanner.IsRelevant(c.Path, _excluded))
                        {
                            if (_byPath.TryGetValue(c.Path, out var item)) { if (!item.SameAs(new FileInfo(c.Path))) updates[item] = c.Path; }
                            else additions.Add(c.Path);
                        }
                        break;
                    case FileChangeKind.Deleted:
                        if (_byPath.TryGetValue(c.Path, out var gone)) updates[gone] = null;
                        else UnderFolder(c.Path, _ => null);
                        additions.Remove(c.Path);
                        break;
                    case FileChangeKind.Renamed when c.OldPath is not null:
                        if (_byPath.TryGetValue(c.OldPath, out var renamed))
                            updates[renamed] = ImageScanner.IsRelevant(c.Path, _excluded) ? c.Path : null;
                        else if (Directory.Exists(c.Path))
                            UnderFolder(c.OldPath, i => c.Path + i.Path[c.OldPath.Length..]);
                        else if (File.Exists(c.Path) && ImageScanner.IsRelevant(c.Path, _excluded))
                            additions.Add(c.Path);
                        break;
                }
            }

            if (updates.Count > 0) ApplyFileChanges(updates.Select(kv => (kv.Key, kv.Value)));
            if (additions.Count > 0) AddNewFiles(additions.Where(p => !_byPath.ContainsKey(p)));
            foreach (var folder in folders.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (ImageScanner.IsExcludedFolder(folder, _excluded)) continue;
                var excluded = _excluded;
                var files = await Task.Run(() => ImageScanner.Scan(folder, excluded).Select(f => f.FullName).ToList());
                AddNewFiles(files.Where(p => !_byPath.ContainsKey(p)));
            }
            _indexDirty = true;
        }
        finally { _processing = false; }
    }

    /// <summary>Al cerrar: guarda índice y preferencias.</summary>
    public void Shutdown()
    {
        StopWatcher();
        _cts?.Cancel();
        Settings.SizeLevel = SizeLevel;
        Settings.DevMode = DevMode;
        Settings.Save();
        IndexCache.Save(_all.Select(i => i.ToCache()).ToList());
    }
}
