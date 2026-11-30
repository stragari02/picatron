using System.Collections.Concurrent;

namespace Picatron.Services;

public enum FileChangeKind { Created, Changed, Deleted, Renamed, Overflow }

public record FileChange(FileChangeKind Kind, string Path, string? OldPath = null);

/// <summary>
/// Vigila las carpetas indexadas y agrupa los cambios (creados, borrados, renombrados, modificados)
/// para aplicarlos cada cierto tiempo. Así la galería se actualiza sola cuando otro programa toca las fotos.
/// </summary>
public sealed class LibraryWatcher : IDisposable
{
    private readonly List<FileSystemWatcher> _watchers = new();
    private readonly ConcurrentQueue<FileChange> _queue = new();
    private readonly Func<string, bool> _isRelevant;

    public LibraryWatcher(IEnumerable<string> roots, Func<string, bool> isRelevant)
    {
        _isRelevant = isRelevant;
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var w = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    InternalBufferSize = 64 * 1024,
                };
                w.Created += (_, e) => Enqueue(FileChangeKind.Created, e.FullPath);
                w.Changed += (_, e) => Enqueue(FileChangeKind.Changed, e.FullPath);
                w.Deleted += (_, e) => _queue.Enqueue(new FileChange(FileChangeKind.Deleted, e.FullPath));
                w.Renamed += (_, e) => _queue.Enqueue(new FileChange(FileChangeKind.Renamed, e.FullPath, e.OldFullPath));
                // Si llegan demasiados cambios a la vez, el sistema descarta avisos: hay que volver a comprobar todo.
                w.Error += (_, _) => _queue.Enqueue(new FileChange(FileChangeKind.Overflow, root));
                w.EnableRaisingEvents = true;
                _watchers.Add(w);
            }
            catch { /* unidad sin soporte de avisos (p. ej. de red): se comprueba al arrancar */ }
        }
    }

    private void Enqueue(FileChangeKind kind, string path)
    {
        if (_isRelevant(path)) _queue.Enqueue(new FileChange(kind, path));
    }

    /// <summary>Saca los cambios pendientes, sin duplicados consecutivos de la misma ruta.</summary>
    public List<FileChange> Drain()
    {
        var list = new List<FileChange>();
        while (_queue.TryDequeue(out var c))
        {
            if (list.Count > 0 && list[^1] == c) continue;
            list.Add(c);
        }
        return list;
    }

    public void Dispose()
    {
        foreach (var w in _watchers) w.Dispose();
        _watchers.Clear();
    }
}
