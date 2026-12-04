using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Picatron.Services;

namespace Picatron.ViewModels;

public enum DialogKind { None, Delete, Rotate, Resize, Rename, NewAlbum, Settings, Export, Strip }

// Acciones sobre la selección: eliminar, rotar, redimensionar, renombrar, mover, álbumes y análisis.
public partial class MainWindowViewModel
{
    /// <summary>Lo pone la vista: abre el selector de carpetas del sistema y devuelve la ruta elegida.</summary>
    public Func<string, Task<string?>>? PickFolder { get; set; }

    public InspectorViewModel Inspector { get; } = new();

    [ObservableProperty] private bool _devMode;

    partial void OnDevModeChanged(bool value) => Inspector.Rerun(value);

    [ObservableProperty] private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDialogOpen), nameof(IsDeleteDialog), nameof(IsRotateDialog),
        nameof(IsResizeDialog), nameof(IsRenameDialog), nameof(IsNewAlbumDialog), nameof(IsSettingsDialog),
        nameof(IsExportDialog), nameof(IsStripDialog), nameof(DialogWidth))]
    private DialogKind _dialog;

    public bool IsSettingsDialog => Dialog == DialogKind.Settings;
    public double DialogWidth => Dialog == DialogKind.Settings ? 900 : 480;
    public bool IsExportDialog => Dialog == DialogKind.Export;
    public bool IsStripDialog => Dialog == DialogKind.Strip;

    public bool IsDialogOpen => Dialog != DialogKind.None;
    public bool IsDeleteDialog => Dialog == DialogKind.Delete;
    public bool IsRotateDialog => Dialog == DialogKind.Rotate;
    public bool IsResizeDialog => Dialog == DialogKind.Resize;
    public bool IsRenameDialog => Dialog == DialogKind.Rename;
    public bool IsNewAlbumDialog => Dialog == DialogKind.NewAlbum;

    [ObservableProperty] private string? _dialogError;

    private bool CanAct() => HasSelection && !IsBusy;

    private void NotifySelectionCommands()
    {
        AskDeleteCommand.NotifyCanExecuteChanged();
        AskRotateCommand.NotifyCanExecuteChanged();
        OpenResizeCommand.NotifyCanExecuteChanged();
        OpenRenameCommand.NotifyCanExecuteChanged();
        MoveToFolderCommand.NotifyCanExecuteChanged();
        AnalyzeCommand.NotifyCanExecuteChanged();
        OpenNewAlbumForSelectionCommand.NotifyCanExecuteChanged();
        CompareCommand.NotifyCanExecuteChanged();
        OpenExportCommand.NotifyCanExecuteChanged();
        PrintCommand.NotifyCanExecuteChanged();
        AskStripCommand.NotifyCanExecuteChanged();
        CopyToClipboardCommand.NotifyCanExecuteChanged();
        OpenEditorCommand.NotifyCanExecuteChanged();
        ShowOnMapCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsBusyChanged(bool value)
    {
        NotifySelectionCommands();
        NotifyUndo();
    }

    [RelayCommand]
    private void CloseDialog()
    {
        Dialog = DialogKind.None;
        DialogError = null;
    }

    private string Count(int n) => n == 1 ? "1 imagen" : $"{n:N0} imágenes";

    // ── Eliminar (a la papelera) ─────────────────────────────────

    public string DeletePrompt => $"¿Enviar {Count(SelectionCount)} a la papelera? Podrás recuperarlas desde ahí.";

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void AskDelete()
    {
        OnPropertyChanged(nameof(DeletePrompt));
        Dialog = DialogKind.Delete;
    }

    [RelayCommand]
    private async Task ConfirmDelete()
    {
        var items = GetSelectedItems();
        Dialog = DialogKind.None;
        await RunBusy($"Enviando {Count(items.Count)} a la papelera…", async () =>
        {
            var deleted = (await Task.Run(() => FileOperations.MoveToRecycleBin(items.Select(i => i.Path).ToList())))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            ApplyFileChanges(items.Where(i => deleted.Contains(i.Path)).Select(i => (i, (string?)null)));
            int failed = items.Count - deleted.Count;
            Status = failed == 0
                ? $"{Count(deleted.Count)} enviada(s) a la papelera. Para recuperarlas, ábrela desde el escritorio."
                : $"{Count(deleted.Count)} enviada(s) a la papelera; {failed} no se pudieron eliminar (en uso o sin permiso).";
        });
    }

    // ── Rotar ─────────────────────────────────────────────────────

    private bool _rotateClockwise;

    public string RotatePrompt
    {
        get
        {
            var items = GetSelectedItems();
            int unsupported = items.Count(i => !FileOperations.CanReencode(i.Path));
            var dir = _rotateClockwise ? "a la derecha" : "a la izquierda";
            var text = $"Girar {Count(items.Count - unsupported)} 90° {dir}. Las JPG y PNG se giran sin perder calidad " +
                       "y se conservan sus metadatos; las WebP se vuelven a comprimir. Se puede deshacer con Ctrl+Z.";
            if (unsupported > 0) text += $" {Count(unsupported)} en GIF/BMP/ICO no se pueden girar y se omitirán.";
            return text;
        }
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void AskRotate(string direction)
    {
        _rotateClockwise = direction == "right";
        OnPropertyChanged(nameof(RotatePrompt));
        Dialog = DialogKind.Rotate;
    }

    [RelayCommand]
    private async Task ConfirmRotate()
    {
        var items = GetSelectedItems().Where(i => FileOperations.CanReencode(i.Path)).ToList();
        bool clockwise = _rotateClockwise;
        Dialog = DialogKind.None;
        await RunBusy($"Girando {Count(items.Count)}…", async () =>
        {
            var errors = new List<string>();
            var backups = new List<(string Path, string Backup)>();
            int lossless = 0;
            var done = await Task.Run(() =>
            {
                var ok = new List<ImageItemViewModel>();
                foreach (var item in items)
                {
                    try
                    {
                        var backup = Backup(item.Path);
                        if (FileOperations.Rotate(item.Path, clockwise)) lossless++;
                        backups.Add((item.Path, backup));
                        ok.Add(item);
                    }
                    catch (Exception ex) { errors.Add($"{item.Name}: {ex.Message}"); }
                }
                return ok;
            });
            ApplyFileChanges(done.Select(i => (i, (string?)i.Path)), reselect: true);
            PushRestoreUndo($"girar {Count(done.Count)}", backups);
            var msg = $"{Count(done.Count)} girada(s)" + (lossless > 0 ? $", {lossless} sin pérdida" : "");
            Status = errors.Count == 0 ? msg + "." : $"{msg}; errores: {string.Join("; ", errors.Take(3))}";
        });
    }

    // ── Copias redimensionadas ───────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResizePreview), nameof(ResizeModeIndex))]
    private bool _resizeByPercent;

    /// <summary>Para el desplegable: 0 = lado mayor en píxeles, 1 = porcentaje.</summary>
    public int ResizeModeIndex
    {
        get => ResizeByPercent ? 1 : 0;
        set => ResizeByPercent = value == 1;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResizePreview))]
    private string _resizeValue = "1280";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResizePreview))]
    private string _resizePattern = "{nombre}_{ancho}px";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResizeFolderText))]
    private string? _resizeFolder;

    public string ResizeFolderText => ResizeFolder ?? "La misma carpeta de cada imagen";

    public string ResizePreview
    {
        get
        {
            if (Current is not { } sample) return string.Empty;
            if (!TryParseResize(out var value)) return "Escribe un número mayor que 0.";
            var dims = ThumbnailLoader.ReadSize(sample.Path);
            if (dims is null) return string.Empty;
            var mode = ResizeByPercent ? FileOperations.ResizeMode.Percent : FileOperations.ResizeMode.LongestSide;
            var target = FileOperations.TargetSize(dims.Value.Width, dims.Value.Height, mode, value);
            if (target is null) return $"Ejemplo: «{sample.Name}» ({dims.Value.Width}×{dims.Value.Height}) ya es más pequeña; se omitirá.";
            var ext = FileOperations.CanReencode(sample.Path) ? Path.GetExtension(sample.Path) : ".png";
            var name = FileOperations.SanitizeFileName(ResizePattern
                .Replace("{nombre}", Path.GetFileNameWithoutExtension(sample.Path))
                .Replace("{ancho}", target.Value.Width.ToString())
                .Replace("{alto}", target.Value.Height.ToString())
                .Replace("{n}", "1"));
            return $"Ejemplo: «{sample.Name}» → «{name}{ext}» ({target.Value.Width}×{target.Value.Height})";
        }
    }

    private bool TryParseResize(out double value) =>
        double.TryParse(ResizeValue, NumberStyles.Float, CultureInfo.CurrentCulture, out value) && value > 0;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void OpenResize()
    {
        DialogError = null;
        OnPropertyChanged(nameof(ResizePreview));
        Dialog = DialogKind.Resize;
    }

    [RelayCommand]
    private void SetResizePreset(string value)
    {
        ResizeByPercent = value.EndsWith('%');
        ResizeValue = value.TrimEnd('%');
    }

    [RelayCommand]
    private async Task PickResizeFolder()
    {
        if (PickFolder is null) return;
        if (await PickFolder("Carpeta para las copias redimensionadas") is { } folder) ResizeFolder = folder;
    }

    [RelayCommand]
    private void ResetResizeFolder() => ResizeFolder = null;

    [RelayCommand]
    private async Task ConfirmResize()
    {
        if (!TryParseResize(out var value) || (ResizeByPercent && value >= 100))
        {
            DialogError = ResizeByPercent ? "El porcentaje debe estar entre 1 y 99." : "Escribe un tamaño en píxeles mayor que 0.";
            return;
        }
        if (string.IsNullOrWhiteSpace(ResizePattern))
        {
            DialogError = "Escribe un patrón de nombre.";
            return;
        }
        var items = GetSelectedItems();
        var mode = ResizeByPercent ? FileOperations.ResizeMode.Percent : FileOperations.ResizeMode.LongestSide;
        var pattern = ResizePattern;
        var folder = ResizeFolder;
        Dialog = DialogKind.None;

        await RunBusy($"Creando {Count(items.Count)} redimensionada(s)…", async () =>
        {
            var errors = new List<string>();
            int skipped = 0;
            var created = await Task.Run(() =>
            {
                var paths = new List<string>();
                int n = 1;
                foreach (var item in items)
                {
                    try
                    {
                        var p = FileOperations.CreateResizedCopy(item.Path, mode, value, pattern, folder, n++);
                        if (p is null) skipped++;
                        else paths.Add(p);
                    }
                    catch (Exception ex) { errors.Add($"{item.Name}: {ex.Message}"); }
                }
                return paths;
            });
            AddNewFiles(created);
            if (created.Count > 0)
                PushUndo($"crear {Count(created.Count)} redimensionada(s)", async () =>
                {
                    var removed = (await Task.Run(() => FileOperations.MoveToRecycleBin(created))).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    ApplyFileChanges(removed.Select(ItemByPath).Where(i => i is not null).Select(i => (i!, (string?)null)));
                    return $"Deshecho: {Count(removed.Count)} copia(s) enviada(s) a la papelera.";
                });
            var msg = $"{Count(created.Count)} creada(s)";
            if (skipped > 0) msg += $"; {skipped} omitida(s) por ser ya más pequeñas";
            if (errors.Count > 0) msg += $"; errores: {string.Join("; ", errors.Take(3))}";
            Status = msg + ".";
        });
    }

    // ── Renombrar en lote ────────────────────────────────────────

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RenamePreview))]
    private string _renameBase = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RenamePreview))]
    private string _renameStart = "1";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RenamePreview))]
    private string _renameDigits = "3";

    private bool TryRenameParams(out string baseName, out int start, out int digits)
    {
        baseName = FileOperations.SanitizeFileName(RenameBase);
        bool ok = int.TryParse(RenameStart, out start) & int.TryParse(RenameDigits, out digits);
        return ok && baseName.Length > 0 && start >= 0 && digits is >= 1 and <= 9;
    }

    private string NewName(ImageItemViewModel item, string baseName, int number, int digits) =>
        $"{baseName} {number.ToString(new string('0', digits))}{Path.GetExtension(item.Path).ToLowerInvariant()}";

    public string RenamePreview
    {
        get
        {
            if (!TryRenameParams(out var b, out var s, out var d)) return "Escribe un nombre base, un número inicial y de 1 a 9 dígitos.";
            var items = GetSelectedItems();
            var examples = items.Take(3).Select((item, i) => $"«{item.Name}» → «{NewName(item, b, s + i, d)}»");
            return string.Join("\n", examples) + (items.Count > 3 ? $"\n… y {items.Count - 3} más" : "");
        }
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void OpenRename()
    {
        DialogError = null;
        if (RenameBase.Length == 0 && Current is { } c) RenameBase = Path.GetFileNameWithoutExtension(c.Name);
        OnPropertyChanged(nameof(RenamePreview));
        Dialog = DialogKind.Rename;
    }

    [RelayCommand]
    private async Task ConfirmRename()
    {
        if (!TryRenameParams(out var baseName, out var start, out var digits))
        {
            DialogError = "Revisa el nombre, el número inicial y los dígitos.";
            return;
        }
        var items = GetSelectedItems();
        var plan = items.Select((item, i) => (Item: item, Target: Path.Combine(item.Folder, NewName(item, baseName, start + i, digits)))).ToList();

        // Conflictos: un destino que ya existe y no es una de las imágenes que se renombran.
        var sources = items.Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var clash = plan.FirstOrDefault(p => File.Exists(p.Target) && !sources.Contains(p.Target));
        if (clash.Item is not null)
        {
            DialogError = $"Ya existe «{Path.GetFileName(clash.Target)}» en {clash.Item.Folder}. Elige otro nombre base.";
            return;
        }
        Dialog = DialogKind.None;

        await RunBusy($"Renombrando {Count(items.Count)}…", async () =>
        {
            var errors = new List<string>();
            var done = await Task.Run(() =>
            {
                // Dos pasos (primero a nombres temporales) para poder intercambiar nombres entre imágenes seleccionadas.
                var temp = new List<(ImageItemViewModel Item, string Temp, string Target)>();
                foreach (var (item, target) in plan)
                {
                    if (item.Path.Equals(target, StringComparison.Ordinal)) continue;
                    var tmp = Path.Combine(item.Folder, $".picatron-{Guid.NewGuid():N}{Path.GetExtension(item.Path)}");
                    try { File.Move(item.Path, tmp); temp.Add((item, tmp, target)); }
                    catch (Exception ex) { errors.Add($"{item.Name}: {ex.Message}"); }
                }
                var ok = new List<(ImageItemViewModel, string?)>();
                foreach (var (item, tmp, target) in temp)
                {
                    try { File.Move(tmp, target); ok.Add((item, target)); }
                    catch (Exception ex)
                    {
                        errors.Add($"{item.Name}: {ex.Message}");
                        try { File.Move(tmp, item.Path); } catch { ok.Add((item, tmp)); }
                    }
                }
                return ok;
            });
            PushMoveUndo($"renombrar {Count(done.Count)}", done.Where(d => d.Item2 is not null).Select(d => (d.Item1.Path, d.Item2!)).ToList());
            ApplyFileChanges(done, reselect: true);
            Status = errors.Count == 0 ? $"{Count(done.Count)} renombrada(s)." : $"{Count(done.Count)} renombrada(s); errores: {string.Join("; ", errors.Take(3))}";
        });
    }

    // ── Mover a carpeta ──────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task MoveToFolder()
    {
        if (PickFolder is null) return;
        var items = GetSelectedItems();
        var folder = await PickFolder($"Mover {Count(items.Count)} a…");
        if (folder is null) return;

        await RunBusy($"Moviendo {Count(items.Count)}…", async () =>
        {
            var errors = new List<string>();
            int renamed = 0;
            var done = await Task.Run(() =>
            {
                var ok = new List<(ImageItemViewModel, string?)>();
                foreach (var item in items)
                {
                    if (string.Equals(item.Folder, folder.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) continue;
                    var target = FileOperations.UniquePath(Path.Combine(folder, item.Name));
                    if (Path.GetFileName(target) != item.Name) renamed++;
                    try { File.Move(item.Path, target); ok.Add((item, target)); }
                    catch (Exception ex) { errors.Add($"{item.Name}: {ex.Message}"); }
                }
                return ok;
            });
            PushMoveUndo($"mover {Count(done.Count)}", done.Select(d => (d.Item1.Path, d.Item2!)).ToList());
            ApplyFileChanges(done);
            var msg = $"{Count(done.Count)} movida(s) a {folder}";
            if (renamed > 0) msg += $" ({renamed} con otro nombre porque ya existía uno igual)";
            if (errors.Count > 0) msg += $"; errores: {string.Join("; ", errors.Take(3))}";
            Status = msg + ".";
        });
    }

    // ── Álbumes con la selección ─────────────────────────────────

    [ObservableProperty] private string _selectionAlbumName = string.Empty;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void OpenNewAlbumForSelection()
    {
        SelectionAlbumName = string.Empty;
        DialogError = null;
        Dialog = DialogKind.NewAlbum;
    }

    [RelayCommand]
    private void ConfirmNewAlbumForSelection()
    {
        var name = SelectionAlbumName.Trim();
        if (name.Length == 0) { DialogError = "Escribe un nombre."; return; }
        if (_albums.Any(a => a.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase)))
        {
            DialogError = "Ya existe un álbum con ese nombre.";
            return;
        }
        var snapshot = SnapshotAlbums();
        var album = new Album { Name = name };
        foreach (var item in _selection) album.Paths.Add(item.Path);
        _albums.Add(album);
        if (!SaveAlbums()) { _albums.Remove(album); return; }
        PushAlbumUndo($"crear el álbum «{name}»", snapshot);
        Dialog = DialogKind.None;
        RebuildCatalogs();
        Status = $"Álbum «{name}» creado con {Count(album.Paths.Count)}.";
    }

    public void AddSelectionToAlbum(Album album)
    {
        var snapshot = SnapshotAlbums();
        var added = _selection.Where(i => album.Paths.Add(i.Path)).ToList();
        if (added.Count == 0) { Status = $"Ya estaban todas en «{album.Name}»."; return; }
        if (!SaveAlbums()) { foreach (var i in added) album.Paths.Remove(i.Path); return; }
        PushAlbumUndo($"añadir {Count(added.Count)} a «{album.Name}»", snapshot);
        RebuildCatalogs();
        Status = $"{Count(added.Count)} añadida(s) a «{album.Name}».";
    }

    public void RemoveSelectionFromAlbum(Album album)
    {
        var snapshot = SnapshotAlbums();
        var removed = _selection.Where(i => album.Paths.Remove(i.Path)).ToList();
        if (removed.Count == 0) return;
        if (!SaveAlbums()) { foreach (var i in removed) album.Paths.Add(i.Path); return; }
        PushAlbumUndo($"quitar {Count(removed.Count)} de «{album.Name}»", snapshot);
        RebuildCatalogs(reapplyFilter: true);
        Status = $"{Count(removed.Count)} quitada(s) de «{album.Name}».";
    }

    // ── Análisis ──────────────────────────────────────────────────

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Analyze()
    {
        Inspector.PickFolder = PickFolder;
        Inspector.Start(GetSelectedItems(), DevMode);
    }

    // ── Aplicar cambios de archivos al índice ────────────────────

    private async Task RunBusy(string message, Func<Task> work)
    {
        IsBusy = true;
        Status = message;
        try { await work(); }
        catch (Exception ex) { Status = $"Error: {ex.Message}"; }
        finally { IsBusy = false; }
    }

    /// <summary>
    /// Refleja en el índice, el árbol, los álbumes y la galería que unos archivos se eliminaron (ruta nueva null),
    /// se movieron o renombraron (otra ruta) o se modificaron (misma ruta). Modifica la galería en su sitio para
    /// no perder la posición de desplazamiento.
    /// </summary>
    private void ApplyFileChanges(IEnumerable<(ImageItemViewModel Old, string? NewPath)> changes, bool reselect = false)
    {
        var replaced = new Dictionary<ImageItemViewModel, ImageItemViewModel?>();
        bool albumsChanged = false;
        var index = new Dictionary<ImageItemViewModel, int>();
        for (int i = 0; i < _all.Count; i++) index[_all[i]] = i;

        foreach (var (old, newPath) in changes)
        {
            if (!index.TryGetValue(old, out var at)) continue;
            old.ReleaseThumbnail();
            old.IsSelected = false;
            _tree.AddImages(old.Folder, -1);

            _byPath.Remove(old.Path);
            ImageItemViewModel? fresh = null;
            if (newPath is not null && File.Exists(newPath) && !_byPath.ContainsKey(newPath))
            {
                fresh = new ImageItemViewModel(new FileInfo(newPath));
                _all[at] = fresh;
                _byPath[fresh.Path] = fresh;
                _tree.AddImages(fresh.Folder, +1);
            }
            foreach (var album in _albums)
            {
                if (!album.Paths.Remove(old.Path)) continue;
                albumsChanged = true;
                if (fresh is not null) album.Paths.Add(fresh.Path);
            }
            MoveNotes(old, fresh);
            replaced[old] = fresh;
        }

        if (replaced.Values.Any(v => v is null))
            _all.RemoveAll(i => replaced.TryGetValue(i, out var f) && f is null);

        for (int i = Images.Count - 1; i >= 0; i--)
        {
            if (!replaced.TryGetValue(Images[i], out var fresh)) continue;
            if (fresh is not null && Matches(fresh)) Images[i] = fresh;
            else Images.RemoveAt(i);
        }

        if (albumsChanged) SaveAlbums();
        _library.Save();
        _indexDirty = true;

        // La selección se conserva: las imágenes cambiadas pasan a su versión nueva y las borradas salen.
        // Con reselect, además, quedan seleccionadas todas las que se acaban de modificar.
        var visible = Images.ToHashSet();
        var keep = _selection
            .Select(s => replaced.TryGetValue(s, out var f) ? f : s)
            .Where(s => s is not null && visible.Contains(s)).Cast<ImageItemViewModel>();
        if (reselect) keep = keep.Concat(replaced.Values.Where(v => v is not null && visible.Contains(v)).Cast<ImageItemViewModel>());
        var newSelection = keep.Distinct().ToList();
        // Si el visor muestra una imagen que acaba de cambiar en disco, pasa a mostrar su versión nueva.
        if (Selected is not null && replaced.TryGetValue(Selected, out var viewerFresh) && viewerFresh is not null)
            Selected = viewerFresh;
        var newCurrent = Current is not null && replaced.TryGetValue(Current, out var c) ? c : Current;
        SetSelection(newSelection, newCurrent is not null && visible.Contains(newCurrent) ? newCurrent : newSelection.LastOrDefault());
        _matchCount = _all.Count(Matches);
        RebuildCatalogs();
    }

    /// <summary>Añade al índice archivos nuevos (copias redimensionadas, cambios detectados en disco…).</summary>
    private void AddNewFiles(IEnumerable<string> paths)
    {
        var items = paths.Where(File.Exists).Select(p => new ImageItemViewModel(new FileInfo(p))).ToList();
        if (items.Count == 0) return;
        AddItems(items);
        RebuildCatalogs();
    }
}
