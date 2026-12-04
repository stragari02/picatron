using CommunityToolkit.Mvvm.Input;
using Picatron.Services;

namespace Picatron.ViewModels;

/// <summary>An undoable operation: what it was, how to revert it and which backups it uses.</summary>
public record UndoEntry(string Description, Func<Task<string>> Revert, IReadOnlyList<string> Backups);

// Undo (Ctrl+Z): rotate, rename, move, resized copies, albums and metadata cleaning.
public partial class MainWindowViewModel
{
    private const int MaxUndo = 30;
    private readonly List<UndoEntry> _undo = new();

    private static readonly string UndoFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Picatron", "undo");

    public bool CanUndo => _undo.Count > 0 && !IsBusy;
    public string UndoTip => _undo.Count > 0 ? L.F($"Undo: {_undo[^1].Description} (Ctrl+Z)") : L.T("Nothing to undo");

    /// <summary>Backups from the previous session are no longer useful: deleted at startup.</summary>
    public static void ClearUndoFolder()
    {
        try { if (Directory.Exists(UndoFolder)) Directory.Delete(UndoFolder, recursive: true); }
        catch { /* in use or no permission: not a big deal */ }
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
        await RunBusy(L.F($"Undoing: {entry.Description}…"), async () =>
        {
            Status = await entry.Revert();
            DeleteBackups(entry);
        });
        NotifyUndo();
    }

    private static void DeleteBackups(UndoEntry entry)
    {
        foreach (var b in entry.Backups)
            try { File.Delete(b); } catch { /* ignore */ }
    }

    /// <summary>Copies a file before modifying it, so it can be restored.</summary>
    private static string Backup(string path)
    {
        Directory.CreateDirectory(UndoFolder);
        var backup = Path.Combine(UndoFolder, $"{Guid.NewGuid():N}{Path.GetExtension(path)}");
        File.Copy(path, backup);
        return backup;
    }

    private ImageItemViewModel? ItemByPath(string path) => _byPath.GetValueOrDefault(path);

    /// <summary>Undo for files modified in place: restores the backups.</summary>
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
                    try { File.Copy(backup, path, overwrite: true); n++; } catch { /* continue with the rest */ }
                }
                return n;
            });
            ApplyFileChanges(backups.Select(b => ItemByPath(b.Path)).Where(i => i is not null).Select(i => (i!, (string?)i!.Path)), reselect: true);
            return L.F($"Undone: {Count(ok)} restored.");
        }, backups.Select(b => b.Backup).ToList());
    }

    /// <summary>Undo for moved or renamed files: returns them to their previous path.</summary>
    private void PushMoveUndo(string description, List<(string From, string To)> moves)
    {
        if (moves.Count == 0) return;
        PushUndo(description, async () =>
        {
            var back = await Task.Run(() =>
            {
                var done = new List<(string Now, string Back)>();
                // Temporary names first, in case names were swapped among them.
                var temps = new List<(string Temp, string From, string To)>();
                foreach (var (from, to) in moves)
                {
                    if (!File.Exists(to)) continue;
                    var tmp = Path.Combine(Path.GetDirectoryName(to)!, $".picatron-{Guid.NewGuid():N}{Path.GetExtension(to)}");
                    try { File.Move(to, tmp); temps.Add((tmp, from, to)); }
                    catch (Exception) { /* locked or no permission: that file stays as it is and doesn't count as undone */ }
                }
                foreach (var (tmp, from, to) in temps)
                {
                    var target = FileOperations.UniquePath(from);
                    try { Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Move(tmp, target); done.Add((to, target)); }
                    catch (Exception)
                    {
                        // Couldn't restore its previous name: try to leave it where it was; if that fails too,
                        // it keeps the temporary name (hidden because it starts with a dot) and the file isn't lost.
                        try { File.Move(tmp, to); }
                        catch (Exception) { /* see above */ }
                    }
                }
                return done;
            });
            ApplyFileChanges(back.Select(m => (ItemByPath(m.Now), m.Back)).Where(x => x.Item1 is not null).Select(x => (x.Item1!, (string?)x.Back)), reselect: true);
            return L.F($"Undone: {Count(back.Count)} returned to their place.");
        });
    }

    /// <summary>Undo for albums: goes back to the albums snapshot taken before the change.</summary>
    private void PushAlbumUndo(string description, List<Album> snapshot)
    {
        PushUndo(description, () =>
        {
            _albums.Clear();
            _albums.AddRange(snapshot);
            SaveAlbums();
            RebuildCatalogs(reapplyFilter: true);
            return Task.FromResult(L.T("Undone: albums as they were."));
        });
    }

    private List<Album> SnapshotAlbums() =>
        _albums.Select(a => new Album { Name = a.Name, Paths = new HashSet<string>(a.Paths, StringComparer.OrdinalIgnoreCase) }).ToList();
}
