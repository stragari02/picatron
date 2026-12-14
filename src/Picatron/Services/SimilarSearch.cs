namespace Picatron.Services;

/// <summary>A file found by the copy search: how similar it looks (0–100 %, 0 = unknown) and whether its name matches.</summary>
public sealed record SimilarMatch(string Path, int Similarity, bool SameName)
{
    /// <summary>Looks like the source (above the threshold), whatever its name.</summary>
    public bool LooksSame => Similarity >= SimilarSearch.MinSimilarity;
}

/// <summary>
/// "Find copies" of one image inside a folder: files with the same name (ignoring the extension and case) and
/// images that look the same at more than 90 % (resized, re-encoded, converted to another format…).
/// Similarity comes from the 64-bit perceptual fingerprint of <see cref="DuplicateFinder"/>: the share of equal bits.
/// </summary>
public static class SimilarSearch
{
    /// <summary>Minimum similarity, in percent, to count as a copy.</summary>
    public const int MinSimilarity = 90;

    /// <summary>Similarity of two fingerprints in percent (100 = identical); 0 if either is unknown.</summary>
    public static int Similarity(ulong a, ulong b) =>
        a == 0 || b == 0 ? 0 : (int)Math.Round((64 - DuplicateFinder.Distance(a, b)) * 100.0 / 64);

    /// <summary>Same name: «IMG_1234.jpg», «img_1234.PNG» and «IMG_1234.heic» all match.</summary>
    public static bool SameName(string a, string b) =>
        string.Equals(Path.GetFileNameWithoutExtension(a), Path.GetFileNameWithoutExtension(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Checks one candidate against the source. The fingerprint is only computed when needed
    /// (<paramref name="hashOf"/> is called for images only). Returns null if it isn't a copy.
    /// </summary>
    public static SimilarMatch? Check(string source, ulong sourceHash, string candidate, Func<string, ulong> hashOf)
    {
        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(candidate), StringComparison.OrdinalIgnoreCase)) return null;
        bool sameName = SameName(source, candidate);
        int similarity = sourceHash != 0 && !ImageScanner.IsVideo(candidate) ? Similarity(sourceHash, hashOf(candidate)) : 0;
        var match = new SimilarMatch(candidate, similarity, sameName);
        return sameName || match.LooksSame ? match : null;
    }
}
