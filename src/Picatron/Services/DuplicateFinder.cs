using System.Numerics;
using SkiaSharp;

namespace Picatron.Services;

/// <summary>
/// Huella perceptual de imágenes (dHash de 64 bits): se reduce la imagen a 9×8 grises y cada bit dice si
/// un píxel es más claro que su vecino. Copias redimensionadas, recomprimidas o con otro formato dan
/// huellas iguales o casi iguales; imágenes distintas difieren en muchos bits.
/// </summary>
public static class DuplicateFinder
{
    /// <summary>Huella de la imagen, o 0 si no se pudo leer (0 se usa como "sin calcular").</summary>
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
            return hash == 0 ? 1 : hash; // 0 está reservado para "sin calcular"
        }
        catch { return 0; }
    }

    private static double Luma(SKColor c) => 0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue;

    public static int Distance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);

    /// <summary>
    /// Agrupa elementos cuyas huellas difieren en como mucho <paramref name="maxDistance"/> bits
    /// (unión de conjuntos: si A≈B y B≈C, los tres van juntos). Devuelve solo grupos de 2 o más.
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
