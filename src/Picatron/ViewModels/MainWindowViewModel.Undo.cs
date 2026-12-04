using CommunityToolkit.Mvvm.Input;
using Picatron.Services;

namespace Picatron.ViewModels;

/// <summary>Una operación que se puede deshacer: qué fue, cómo revertirla y qué copias de seguridad usa.</summary>
public record UndoEntry(string Description, Func<Task<string>> Revert, IReadOnlyList<string> Backups);

// Deshacer (Ctrl+Z): girar, renombrar, mover, copias redimensionadas, álbumes y limpiar metadatos.
public partial class MainWindowViewModel
{
    private const int MaxUndo = 30;
    private readonly List<UndoEntry> _undo = new();

    private static readonly string UndoFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Picatron", "undo");

    public bool CanUndo => _undo.Count > 0 && !IsBusy;
    public string UndoTip => _undo.Count > 0 ? $"Deshacer: {_undo[^1].Description} (Ctrl+Z)" : "Nada que deshacer";

    /// <summary>Las copias de seguridad de la sesión anterior ya no sirven: se borran al arrancar.</summary>
    public static void ClearUndoFolder()
    {
        try { if (Directory.Exists(UndoFolder)) Directory.Delete(UndoFolder, recursive: true); }
        catch { /* en uso o sin permiso: no es grave */ }
    }

    private void PushUndo(string description, Func<Task<string>> revert, IReadOnlyList<string>? backups = null)
    {
        _undo.Add(new UndoEntry(description, revert, backups ?? Array.Empty<string>()));
        while (_undo.Count > MaxUndo)
        {
            DeleteBackups(_undo[0]);
            _undo.RemoveAt(0);
        }
        NotifyUndo();
    }

    private void NotifyUndo()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(UndoTip));
        UndoCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private async Task Undo()
    {
        var entry = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        NotifyUndo();
        await RunBusy($"Deshaciendo: {entry.Description}…", async () =>
        {
            Status = await entry.Revert();
            DeleteBackups(entry);
        });
        NotifyUndo();
    }

    private static void DeleteBackups(UndoEntry entry)
    {
        foreach (var b in entry.Backups)
            try { File.Delete(b); } catch { /* ignorar */ }
    }

    /// <summary>Copia un archivo antes de modificarlo, para poder restaurarlo.</summary>
    private static string Backup(string path)
    {
        Directory.CreateDirectory(UndoFolder);
        var backup = Path.Combine(UndoFolder, $"{Guid.NewGuid():N}{Path.GetExtension(path)}");
        File.Copy(path, backup);
        return backup;
    }

    private ImageItemViewModel? ItemByPath(string path) => _byPath.GetValueOrDefault(path);

    /// <summary>Deshacer para archivos modificados en su sitio: restaura las copias de seguridad.</summary>
    private void PushRestoreUndo(string description, List<(string Path, string Backup)> backups)
    {
        if (backups.Count == 0) return;
        PushUndo(description, async () =>
        {
            int ok = await Task.Run(() =>
            {
                int n = 0;
                foreach (var (path, backup) in backups)
                {
                    try { File.Copy(backup, path, overwrite: true); n++; } catch { /* sigue con las demás */ }
                }
                return n;
            });
            ApplyFileChanges(backups.Select(b => ItemByPath(b.Path)).Where(i => i is not null).Select(i => (i!, (string?)i!.Path)), reselect: true);
            return $"Deshecho: {Count(ok)} restaurada(s).";
        }, backups.Select(b => b.Backup).ToList());
    }

    /// <summary>Deshacer para archivos movidos o renombrados: los devuelve a su ruta anterior.</summary>
    private void PushMoveUndo(string description, List<(string From, string To)> moves)
    {
        if (moves.Count == 0) return;
        PushUndo(description, async () =>
        {
            var back = await Task.Run(() =>
            {
                var done = new List<(string Now, string Back)>();
                // Primero a temporales, por si se intercambiaron nombres entre sí.
                var temps = new List<(string Temp, string From, string To)>();
                foreach (var (from, to) in moves)
                {
                    if (!File.Exists(to)) continue;
                    var tmp = Path.Combine(Path.GetDirectoryName(to)!, $".picatron-{Guid.NewGuid():N}{Path.GetExtension(to)}");
                    try { File.Move(to, tmp); temps.Add((tmp, from, to)); }
                    catch (Exception) { /* bloqueado o sin permiso: ese archivo se queda como está y no cuenta como deshecho */ }
                }
                foreach (var (tmp, from, to) in temps)
                {
                    var target = FileOperations.UniquePath(from);
                    try { Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Move(tmp, target); done.Add((to, target)); }
                    catch (Exception)
                    {
                        // No se pudo llevar a su nombre anterior: se intenta dejarlo donde estaba; si tampoco se puede,
                        // queda con el nombre temporal (oculto por empezar con punto) y el archivo no se pierde.
                        try { File.Move(tmp, to); }
                        catch (Exception) { /* ver arriba */ }
                    }
                }
                return done;
            });
            ApplyFileChanges(back.Select(m => (ItemByPath(m.Now), m.Back)).Where(x => x.Item1 is not null).Select(x => (x.Item1!, (string?)x.Back)), reselect: true);
            return $"Deshecho: {Count(back.Count)} devuelta(s) a su sitio.";
        });
    }

    /// <summary>Deshacer para álbumes: vuelve a la copia de los álbumes tomada antes del cambio.</summary>
    private void PushAlbumUndo(string description, List<Album> snapshot)
    {
        PushUndo(description, () =>
        {
            _albums.Clear();
            _albums.AddRange(snapshot);
            SaveAlbums();
            RebuildCatalogs(reapplyFilter: true);
            return Task.FromResult("Deshecho: álbumes como estaban.");
        });
    }

    private List<Album> SnapshotAlbums() =>
        _albums.Select(a => new Album { Name = a.Name, Paths = new HashSet<string>(a.Paths, StringComparer.OrdinalIgnoreCase) }).ToList();
}
