using System.Diagnostics;
using System.IO.Compression;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Picatron.Services;

namespace Picatron.ViewModels;

// Arrastrar y soltar, portapapeles, exportar, imprimir y limpiar metadatos.
public partial class MainWindowViewModel
{
    // ── Soltar en una carpeta (desde la galería o desde el Explorador) ──

    /// <summary>
    /// Mueve (o copia) archivos a una carpeta. Las imágenes ya indexadas se actualizan en su sitio y se
    /// puede deshacer; las que vienen de fuera se añaden al índice.
    /// </summary>
    public async Task DropFilesAsync(IReadOnlyList<string> paths, string folder, bool copy)
    {
        var files = paths.Where(File.Exists).Where(p => !string.Equals(Path.GetDirectoryName(p), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)).ToList();
        if (files.Count == 0) { Status = "Las imágenes ya están en esa carpeta."; return; }
        var verb = copy ? "Copiando" : "Moviendo";
        await RunBusy($"{verb} {Count(files.Count)} a {folder}…", async () =>
        {
            var errors = new List<string>();
            var done = await Task.Run(() =>
            {
                var ok = new List<(string From, string To)>();
                foreach (var f in files)
                {
                    var target = FileOperations.UniquePath(Path.Combine(folder, Path.GetFileName(f)));
                    try
                    {
                        if (copy) File.Copy(f, target); else File.Move(f, target);
                        ok.Add((f, target));
                    }
                    catch (Exception ex) { errors.Add($"{Path.GetFileName(f)}: {ex.Message}"); }
                }
                return ok;
            });

            if (copy)
            {
                AddNewFiles(done.Select(d => d.To).Where(p => ImageScanner.IsRelevant(p, _excluded)));
                var created = done.Select(d => d.To).ToList();
                PushUndo($"copiar {Count(done.Count)}", async () =>
                {
                    var removed = (await Task.Run(() => FileOperations.MoveToRecycleBin(created))).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    ApplyFileChanges(removed.Select(ItemByPath).Where(i => i is not null).Select(i => (i!, (string?)null)));
                    return $"Deshecho: {Count(removed.Count)} copia(s) a la papelera.";
                });
            }
            else
            {
                var indexed = done.Where(d => _byPath.ContainsKey(d.From)).ToList();
                ApplyFileChanges(indexed.Select(d => (_byPath[d.From], (string?)d.To)));
                AddNewFiles(done.Where(d => !indexed.Contains(d)).Select(d => d.To).Where(p => ImageScanner.IsRelevant(p, _excluded)));
                PushMoveUndo($"mover {Count(done.Count)}", done);
            }
            var msg = $"{Count(done.Count)} {(copy ? "copiada(s)" : "movida(s)")} a {folder}";
            Status = errors.Count == 0 ? msg + "." : $"{msg}; errores: {string.Join("; ", errors.Take(3))}";
        });
    }

    // ── Exportar ──

    [ObservableProperty] private bool _exportAsZip;
    [ObservableProperty] private bool _exportStripMetadata = true;
    [ObservableProperty] private string? _exportFolder;

    public string ExportFolderText => ExportFolder ?? "Elige una carpeta de destino";

    partial void OnExportFolderChanged(string? value) => OnPropertyChanged(nameof(ExportFolderText));

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void OpenExport()
    {
        DialogError = null;
        Dialog = DialogKind.Export;
    }

    [RelayCommand]
    private async Task PickExportFolder()
    {
        if (PickFolder is not null && await PickFolder("Carpeta para exportar") is { } f) ExportFolder = f;
    }

    [RelayCommand]
    private async Task ConfirmExport()
    {
        if (ExportFolder is null) { DialogError = "Elige la carpeta de destino."; return; }
        var items = GetSelectedItems();
        var folder = ExportFolder;
        bool zip = ExportAsZip, strip = ExportStripMetadata;
        Dialog = DialogKind.None;

        await RunBusy($"Exportando {Count(items.Count)}…", async () =>
        {
            var result = await Task.Run(() =>
            {
                // Solo las imágenes que se limpian se cargan enteras en memoria; lo demás (vídeos incluidos, que
                // pueden ocupar varios GB) se copia por partes.
                void Write(string path, Stream destination)
                {
                    if (strip && MetadataTools.CanStrip(path))
                    {
                        var bytes = File.ReadAllBytes(path); // nosemgrep: unbounded-file-read (solo imágenes que pasan CanStrip)
                        destination.Write(MetadataTools.Strip(bytes, out _) ?? bytes);
                        return;
                    }
                    using var source = File.OpenRead(path);
                    source.CopyTo(destination);
                }
                if (zip)
                {
                    var name = SelectedCatalog?.Album?.Name ?? SelectedFolder?.Name ?? "Picatron";
                    var zipPath = FileOperations.UniquePath(Path.Combine(folder, FileOperations.SanitizeFileName($"{name} ({items.Count} imágenes).zip")));
                    using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
                    var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var item in items)
                    {
                        var entryName = item.Name;
                        for (int n = 2; !used.Add(entryName); n++)
                            entryName = $"{Path.GetFileNameWithoutExtension(item.Name)} ({n}){Path.GetExtension(item.Name)}";
                        // Las imágenes ya vienen comprimidas: guardarlas sin volver a comprimir es más rápido.
                        using var entry = archive.CreateEntry(entryName, CompressionLevel.NoCompression).Open();
                        Write(item.Path, entry);
                    }
                    return $"Exportadas {Count(items.Count)} a {zipPath}";
                }
                foreach (var item in items)
                {
                    var target = FileOperations.UniquePath(Path.Combine(folder, item.Name));
                    if (!strip || !MetadataTools.CanStrip(item.Path)) { File.Copy(item.Path, target); continue; }
                    using var output = File.Create(target);
                    Write(item.Path, output);
                }
                return $"Exportadas {Count(items.Count)} a {folder}";
            });
            Status = result + (strip ? " (sin metadatos personales)." : ".");
        });
    }

    // ── Imprimir ──

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Print()
    {
        if (!OperatingSystem.IsWindows()) { Status = "Imprimir solo está disponible en Windows."; return; }
        var items = GetSelectedItems().Take(10).ToList();
        foreach (var item in items)
        {
            // El verbo "print" abre el asistente de impresión de fotos de Windows.
            try { Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true, Verb = "print" }); }
            catch (Exception ex) { Status = $"No se pudo imprimir {item.Name}: {ex.Message}"; return; }
        }
        Status = SelectionCount > 10 ? "Se abrió la impresión de las 10 primeras." : $"Se abrió la impresión de {Count(items.Count)}.";
    }

    // ── Limpiar metadatos ──

    public string StripPrompt =>
        $"Quitar de {Count(SelectionCount)} los datos personales: ubicación GPS, cámara, fechas, autor, comentarios y XMP. " +
        "Los píxeles no se tocan y se conserva el perfil de color y la orientación. Funciona con JPG, PNG y WebP. Se puede deshacer con Ctrl+Z.";

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void AskStrip()
    {
        OnPropertyChanged(nameof(StripPrompt));
        Dialog = DialogKind.Strip;
    }

    [RelayCommand]
    private async Task ConfirmStrip()
    {
        var items = GetSelectedItems();
        Dialog = DialogKind.None;
        await RunBusy($"Limpiando metadatos de {Count(items.Count)}…", async () =>
        {
            var backups = new List<(string Path, string Backup)>();
            long removed = 0;
            int skipped = 0;
            await Task.Run(() =>
            {
                foreach (var item in items)
                {
                    try
                    {
                        // Vídeos y formatos que no se limpian: se saltan sin leerlos enteros.
                        if (!MetadataTools.CanStrip(item.Path)) { skipped++; continue; }
                        var bytes = File.ReadAllBytes(item.Path); // nosemgrep: unbounded-file-read (solo imágenes que pasan CanStrip)
                        var clean = MetadataTools.Strip(bytes, out int n);
                        if (clean is null || n == 0) { skipped++; continue; }
                        var backup = Backup(item.Path);
                        JpegOrientation.WriteAtomically(item.Path, clean);
                        backups.Add((item.Path, backup));
                        removed += n;
                    }
                    catch { skipped++; }
                }
            });
            ApplyFileChanges(backups.Select(b => ItemByPath(b.Path)).Where(i => i is not null).Select(i => (i!, (string?)i!.Path)), reselect: true);
            PushRestoreUndo($"limpiar metadatos de {Count(backups.Count)}", backups);
            Status = $"Metadatos quitados de {Count(backups.Count)} ({Services.Analysis.Bytes.Size(removed)})" +
                     (skipped > 0 ? $"; {skipped} no tenían metadatos o no son JPG/PNG/WebP." : ".");
        });
    }

    // ── Portapapeles ──

    /// <summary>Lo pone la vista: copia rutas de archivo al portapapeles / las lee.</summary>
    public Func<IReadOnlyList<string>, Task>? CopyFilesToClipboard { get; set; }
    public Func<Task<IReadOnlyList<string>>>? ReadFilesFromClipboard { get; set; }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task CopyToClipboard()
    {
        if (CopyFilesToClipboard is null) return;
        var paths = GetSelectedItems().Select(i => i.Path).ToList();
        await CopyFilesToClipboard(paths);
        Status = $"{Count(paths.Count)} copiada(s): pégalas en el Explorador u otra aplicación.";
    }

    [RelayCommand]
    private async Task PasteFromClipboard()
    {
        if (ReadFilesFromClipboard is null) return;
        if (SelectedFolder is null) { Status = "Elige una carpeta en el árbol para pegar ahí."; return; }
        var files = (await ReadFilesFromClipboard()).Where(File.Exists).ToList();
        if (files.Count == 0) { Status = "El portapapeles no tiene archivos."; return; }
        await DropFilesAsync(files, SelectedFolder.Path, copy: true);
    }
}
