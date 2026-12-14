using System.Security.Cryptography;

namespace Picatron.Services;

/// <summary>Why a file counts as duplicated in the other folder (it can be more than one reason).</summary>
[Flags]
public enum CompareMatch
{
    None = 0,
    /// <summary>The other folder has a file with the same name.</summary>
    Name = 1,
    /// <summary>The other folder has a byte-for-byte identical file.</summary>
    Content = 2,
    /// <summary>The other folder has a visually identical or nearly identical image (resized, re-encoded…).</summary>
    Similar = 4,
}

/// <summary>
/// Compares the files of two folders: each one is marked with what it shares with some file on the other side.
/// Files are only compared across sides, never within the same folder.
/// </summary>
public static class FolderCompare
{
    /// <param name="perceptualHash">Fingerprint for images (see <see cref="DuplicateFinder"/>), 0 if none; null to skip.</param>
    public static Dictionary<string, CompareMatch> Compare(IReadOnlyList<string> a, IReadOnlyList<string> b,
        bool byContent, Func<string, ulong>? perceptualHash = null, CancellationToken ct = default)
    {
        var result = new Dictionary<string, CompareMatch>(StringComparer.OrdinalIgnoreCase);
        void Mark(string path, CompareMatch m) => result[path] = result.GetValueOrDefault(path) | m;

        // Same name
        var namesB = b.GroupBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
                      .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        foreach (var pa in a)
        {
            if (!namesB.TryGetValue(Path.GetFileName(pa), out var same)) continue;
            Mark(pa, CompareMatch.Name);
            foreach (var pb in same) Mark(pb, CompareMatch.Name);
        }
        if (!byContent) return result;

        // Identical content: only files whose size also appears on the other side are read.
        static long SizeOf(string p) { try { return new FileInfo(p).Length; } catch { return -1; } }
        var sizeA = a.ToDictionary(p => p, SizeOf, StringComparer.OrdinalIgnoreCase);
        var sizeB = b.ToDictionary(p => p, SizeOf, StringComparer.OrdinalIgnoreCase);
        var shared = sizeA.Values.Where(s => s >= 0).ToHashSet();
        shared.IntersectWith(sizeB.Values);
        var hashA = sizeA.Where(kv => shared.Contains(kv.Value)).Select(kv => (kv.Key, Hash: Sha256(kv.Key, ct))).Where(x => x.Hash is not null).ToList();
        var hashB = sizeB.Where(kv => shared.Contains(kv.Value)).Select(kv => (kv.Key, Hash: Sha256(kv.Key, ct))).Where(x => x.Hash is not null).ToList();
        var byHashB = hashB.GroupBy(x => x.Hash!).ToDictionary(g => g.Key, g => g.Select(x => x.Key).ToList());
        foreach (var (pa, h) in hashA)
        {
            if (!byHashB.TryGetValue(h!, out var same)) continue;
            Mark(pa, CompareMatch.Content);
            foreach (var pb in same) Mark(pb, CompareMatch.Content);
        }

        // Visually the same image (different file)
        if (perceptualHash is null) return result;
        var fa = a.Select(p => (Path: p, H: perceptualHash(p))).Where(x => x.H != 0).ToList();
        var fb = b.Select(p => (Path: p, H: perceptualHash(p))).Where(x => x.H != 0).ToList();
        foreach (var (pa, ha) in fa)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var (pb, hb) in fb)
            {
                if (DuplicateFinder.Distance(ha, hb) > SimilarDistance) continue;
                // Identical bytes already say more than «similar».
                if (!result.GetValueOrDefault(pa).HasFlag(CompareMatch.Content)) Mark(pa, CompareMatch.Similar);
                if (!result.GetValueOrDefault(pb).HasFlag(CompareMatch.Content)) Mark(pb, CompareMatch.Similar);
            }
        }
        return result;
    }

    /// <summary>Same threshold as the duplicate finder.</summary>
    public const int SimilarDistance = 6;

    private static string? Sha256(string path, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
