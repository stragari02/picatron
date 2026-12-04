using System.Collections.Concurrent;

namespace Picatron.Services;

public enum FileChangeKind { Created, Changed, Deleted, Renamed, Overflow }

public record FileChange(FileChangeKind Kind, string Path, string? OldPath = null);

/// <summary>
/// Watches the indexed folders and batches the changes (created, deleted, renamed, modified)
/// to apply them every so often. That way the gallery updates itself when another program touches the photos.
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
                // If too many changes arrive at once, the system drops notifications: everything must be checked again.
                w.Error += (_, _) => _queue.Enqueue(new FileChange(FileChangeKind.Overflow, root));
                w.EnableRaisingEvents = true;
                _watchers.Add(w);
            }
            catch { /* drive without notification support (e.g. network): checked at startup */ }
        }
    }

    private void Enqueue(FileChangeKind kind, string path)
    {
        if (_isRelevant(path)) _queue.Enqueue(new FileChange(kind, path));
    }

    /// <summary>Takes the pending changes, without consecutive duplicates of the same path.</summary>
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
