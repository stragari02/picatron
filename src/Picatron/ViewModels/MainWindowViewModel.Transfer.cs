using System.Diagnostics;
using System.IO.Compression;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Picatron.Services;

namespace Picatron.ViewModels;

// Drag and drop, clipboard, export, print and metadata cleaning.
public partial class MainWindowViewModel
{
    // ── Drop onto a folder (from the gallery or from Explorer) ──

    /// <summary>
    /// Moves (or copies) files to a folder. Already indexed images are updated in place and it
    /// can be undone; those coming from outside are added to the index.
    /// </summary>
    public async Task DropFilesAsync(IReadOnlyList<string> paths, string folder, bool copy)
    {
        var files = paths.Where(File.Exists).Where(p => !string.Equals(Path.GetDirectoryName(p), folder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)).ToList();
        if (files.Count == 0) { Status = L.T("The images are already in that folder."); return; }
        var verb = copy ? L.T("Copying") : L.T("Moving");
        await RunBusy(L.F($"{verb} {Count(files.Count)} to {folder}…"), async () =>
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
                PushUndo(L.F($"copy {Count(done.Count)}"), async () =>
                {
                    var removed = (await Task.Run(() => FileOperations.MoveToRecycleBin(created))).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    ApplyFileChanges(removed.Select(ItemByPath).Where(i => i is not null).Select(i => (i!, (string?)null)));
                    return L.F($"Undone: {Count(removed.Count)} copy(ies) to the recycle bin.");
                });
            }
            else
            {
                var indexed = done.Where(d => _byPath.ContainsKey(d.From)).ToList();
                ApplyFileChanges(indexed.Select(d => (_byPath[d.From], (string?)d.To)));
                AddNewFiles(done.Where(d => !indexed.Contains(d)).Select(d => d.To).Where(p => ImageScanner.IsRelevant(p, _excluded)));
                PushMoveUndo(L.F($"move {Count(done.Count)}"), done);
            }
            var msg = copy ? L.F($"{Count(done.Count)} copied to {folder}") : L.F($"{Count(done.Count)} moved to {folder}");
            Status = errors.Count == 0 ? msg + "." : L.F($"{msg}; errors: {string.Join("; ", errors.Take(3))}");
        });
    }

    // ── Export ──

    [ObservableProperty] private bool _exportAsZip;
    [ObservableProperty] private bool _exportStripMetadata = true;
    [ObservableProperty] private string? _exportFolder;

    public string ExportFolderText => ExportFolder ?? L.T("Choose a destination folder");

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
        if (PickFolder is not null && await PickFolder(L.T("Folder to export to")) is { } f) ExportFolder = f;
    }

    [RelayCommand]
    private async Task ConfirmExport()
    {
        if (ExportFolder is null) { DialogError = L.T("Choose the destination folder."); return; }
        var items = GetSelectedItems();
        var folder = ExportFolder;
        bool zip = ExportAsZip, strip = ExportStripMetadata;
        Dialog = DialogKind.None;

        await RunBusy(L.F($"Exporting {Count(items.Count)}…"), async () =>
        {
            var result = await Task.Run(() =>
            {
                // Only images being cleaned are loaded whole into memory; everything else (videos included, which
                // can take several GB) is copied in chunks.
                void Write(string path, Stream destination)
                {
                    if (strip && MetadataTools.CanStrip(path))
                    {
                        var bytes = File.ReadAllBytes(path); // nosemgrep: unbounded-file-read (only images that pass CanStrip)
                        destination.Write(MetadataTools.Strip(bytes, out _) ?? bytes);
                        return;
                    }
                    using var source = File.OpenRead(path);
                    source.CopyTo(destination);
                }
                if (zip)
                {
                    var name = SelectedCatalog?.Album?.Name ?? SelectedFolder?.Name ?? "Picatron";
                    var zipPath = FileOperations.UniquePath(Path.Combine(folder, FileOperations.SanitizeFileName(L.F($"{name} ({items.Count} images).zip"))));
                    using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
                    var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var item in items)
                    {
                        var entryName = item.Name;
                        for (int n = 2; !used.Add(entryName); n++)
                            entryName = $"{Path.GetFileNameWithoutExtension(item.Name)} ({n}){Path.GetExtension(item.Name)}";
                        // Images are already compressed: storing them without recompressing is faster.
                        using var entry = archive.CreateEntry(entryName, CompressionLevel.NoCompression).Open();
                        Write(item.Path, entry);
                    }
                    return L.F($"Exported {Count(items.Count)} to {zipPath}");
                }
                foreach (var item in items)
                {
                    var target = FileOperations.UniquePath(Path.Combine(folder, item.Name));
                    if (!strip || !MetadataTools.CanStrip(item.Path)) { File.Copy(item.Path, target); continue; }
                    using var output = File.Create(target);
                    Write(item.Path, output);
                }
                return L.F($"Exported {Count(items.Count)} to {folder}");
            });
            Status = result + (strip ? L.T(" (without personal metadata).") : ".");
        });
    }

    // ── Print ──

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Print()
    {
        if (!OperatingSystem.IsWindows()) { Status = L.T("Printing is only available on Windows."); return; }
        var items = GetSelectedItems().Take(10).ToList();
        foreach (var item in items)
        {
            // The "print" verb opens the Windows photo printing wizard.
            try { Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true, Verb = "print" }); }
            catch (Exception ex) { Status = L.F($"Couldn't print {item.Name}: {ex.Message}"); return; }
        }
        Status = SelectionCount > 10 ? L.T("Printing opened for the first 10.") : L.F($"Printing opened for {Count(items.Count)}.");
    }

    // ── Clean metadata ──

    public string StripPrompt =>
        L.F($"Remove personal data from {Count(SelectionCount)}: GPS location, camera, dates, author, comments and XMP. ") +
        L.T("Pixels aren't touched and the color profile and orientation are kept. Works with JPG, PNG and WebP. Can be undone with Ctrl+Z.");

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
        await RunBusy(L.F($"Cleaning metadata from {Count(items.Count)}…"), async () =>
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
                        // Videos and formats that aren't cleaned: skipped without reading them whole.
                        if (!MetadataTools.CanStrip(item.Path)) { skipped++; continue; }
                        var bytes = File.ReadAllBytes(item.Path); // nosemgrep: unbounded-file-read (only images that pass CanStrip)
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
            PushRestoreUndo(L.F($"clean metadata from {Count(backups.Count)}"), backups);
            Status = L.F($"Metadata removed from {Count(backups.Count)} ({Services.Analysis.Bytes.Size(removed)})") +
                     (skipped > 0 ? L.F($"; {skipped} had no metadata or aren't JPG/PNG/WebP.") : ".");
        });
    }

    // ── Clipboard ──

    /// <summary>Set by the view: copies file paths to the clipboard / reads them.</summary>
    public Func<IReadOnlyList<string>, Task>? CopyFilesToClipboard { get; set; }
    public Func<Task<IReadOnlyList<string>>>? ReadFilesFromClipboard { get; set; }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task CopyToClipboard()
    {
        if (CopyFilesToClipboard is null) return;
        var paths = GetSelectedItems().Select(i => i.Path).ToList();
        await CopyFilesToClipboard(paths);
        Status = L.F($"{Count(paths.Count)} copied: paste them in Explorer or another app.");
    }

    [RelayCommand]
    private async Task PasteFromClipboard()
    {
        if (ReadFilesFromClipboard is null) return;
        if (SelectedFolder is null) { Status = L.T("Choose a folder in the tree to paste there."); return; }
        var files = (await ReadFilesFromClipboard()).Where(File.Exists).ToList();
        if (files.Count == 0) { Status = L.T("The clipboard has no files."); return; }
        await DropFilesAsync(files, SelectedFolder.Path, copy: true);
    }
}
