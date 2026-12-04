using System.Numerics;
using SkiaSharp;

namespace Picatron.Services;

/// <summary>
/// Perceptual image fingerprint (64-bit dHash): the image is reduced to 9×8 grays and each bit says whether
/// a pixel is lighter than its neighbor. Resized, recompressed or reformatted copies give
/// equal or nearly equal fingerprints; different images differ in many bits.
/// </summary>
public static class DuplicateFinder
{
    /// <summary>Image fingerprint, or 0 if it couldn't be read (0 is used as "not computed").</summary>
    public static ulong Hash(string path)
    {
        try
        {
            using var small = ThumbnailLoader.DecodeOriented(path, width: 64);
            if (small is null) return 0;
            using var tiny = small.Resize(new SKImageInfo(9, 8, SKColorType.Bgra8888, SKAlphaType.Premul), SKFilterQuality.Medium);
            if (tiny is null) return 0;
            ulong hash = 0;
            int bit = 0;
            for (int y = 0; y < 8; y++)
            {
                for (int x = 0; x < 8; x++)
                {
                    if (Luma(tiny.GetPixel(x, y)) > Luma(tiny.GetPixel(x + 1, y))) hash |= 1UL << bit;
                    bit++;
                }
            }
            return hash == 0 ? 1 : hash; // 0 is reserved for "not computed"
        }
        catch { return 0; }
    }

    private static double Luma(SKColor c) => 0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue;

    public static int Distance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);

    /// <summary>
    /// Groups items whose fingerprints differ by at most <paramref name="maxDistance"/> bits
    /// (union-find: if A≈B and B≈C, all three go together). Returns only groups of 2 or more.
    /// </summary>
    public static List<List<T>> Group<T>(IReadOnlyList<T> items, Func<T, ulong> hashOf, int maxDistance = 6)
    {
        int n = items.Count;
        var parent = Enumerable.Range(0, n).ToArray();
        int Find(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
        var hashes = items.Select(hashOf).ToArray();
        for (int i = 0; i < n; i++)
        {
            if (hashes[i] == 0) continue;
            for (int j = i + 1; j < n; j++)
            {
                if (hashes[j] == 0 || Distance(hashes[i], hashes[j]) > maxDistance) continue;
                int a = Find(i), b = Find(j);
                if (a != b) parent[b] = a;
            }
        }
        return Enumerable.Range(0, n).GroupBy(Find).Where(g => g.Count() > 1)
            .Select(g => g.Select(i => items[i]).ToList()).ToList();
    }
}
