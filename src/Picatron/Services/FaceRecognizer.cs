using System.Collections.Concurrent;
using FaceAiSharp;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SkiaSharp;

namespace Picatron.Services;

/// <summary>Where a face is, as fractions (0–1) of the oriented image.</summary>
public readonly record struct FaceBox(double X, double Y, double Width, double Height);

/// <summary>A face found in an image: where it is and its identity vector (ArcFace embedding, length 1).</summary>
public sealed record DetectedFace(FaceBox Box, float[] Embedding, float Confidence);

/// <summary>
/// Face recognition, entirely on this PC: SCRFD finds the faces (and five landmarks: eyes, nose, mouth corners),
/// each face is aligned with them and ArcFace turns it into a vector; two faces of the same person give
/// vectors pointing the same way. Models run on ONNX Runtime (CPU) and are loaded on first use.
/// </summary>
public static class FaceRecognizer
{
    /// <summary>
    /// Cosine similarity from which two faces are taken as the same person (the value recommended for this
    /// ArcFace model). It's shown as 90 %, so «≥ 90 %» means «the same person» and 100 % is the same photo.
    /// </summary>
    public const double SamePersonCosine = 0.42;

    /// <summary>Faces smaller than this (in pixels of the analysed image) are too blurry to recognize.</summary>
    private const int MinFaceSide = 20;

    /// <summary>Images are analysed at most at this size: enough for faces in group photos, and fast.</summary>
    public const int AnalysisSide = 1280;

    private static readonly object Gate = new();
    private static IFaceDetectorWithLandmarks? _detector;
    private static IFaceEmbeddingsGenerator? _embedder;
    private static readonly ConcurrentDictionary<string, (long Length, DateTime Written, DetectedFace[] Faces)> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Face similarity as a percentage: 90 % at the same-person threshold, 100 % for identical faces and
    /// proportionally lower below the threshold (0 % for unrelated or opposite vectors).
    /// </summary>
    public static int Similarity(float[] a, float[] b) => ToPercent(Cosine(a, b));

    internal static int ToPercent(double cosine)
    {
        double p = cosine >= SamePersonCosine
            ? 90 + (cosine - SamePersonCosine) / (1 - SamePersonCosine) * 10
            : Math.Max(0, cosine) / SamePersonCosine * 90;
        // Rounded down: 89.9 % isn't a match.
        return (int)Math.Clamp(Math.Floor(p + 1e-9), 0, 100);
    }

    /// <summary>
    /// Compares the faces looked for with those of an image: the best similarity of any pair, and how many of the
    /// image's faces are at least 90 % like one of those looked for.
    /// </summary>
    public static (int Best, int Matching) Compare(IReadOnlyList<float[]> wanted, IReadOnlyList<DetectedFace> faces)
    {
        int best = 0, matching = 0;
        foreach (var face in faces)
        {
            int top = 0;
            foreach (var w in wanted) top = Math.Max(top, Similarity(w, face.Embedding));
            best = Math.Max(best, top);
            if (top >= SimilarSearch.MinSimilarity) matching++;
        }
        return (best, matching);
    }

    internal static double Cosine(float[] a, float[] b)
    {
        double dot = 0, na = 0, nb = 0;
        for (int i = 0; i < a.Length && i < b.Length; i++)
        {
            dot += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }
        return na == 0 || nb == 0 ? 0 : dot / Math.Sqrt(na * nb);
    }

    /// <summary>Faces in a file (cached while the file doesn't change). Empty for videos and unreadable files.</summary>
    public static DetectedFace[] Detect(string path)
    {
        FileInfo info;
        try { info = new FileInfo(path); if (!info.Exists) return []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        if (Cache.TryGetValue(path, out var known) && known.Length == info.Length && known.Written == info.LastWriteTimeUtc)
            return known.Faces;

        using var bitmap = ThumbnailLoader.DecodeOriented(path, maxSide: AnalysisSide);
        var faces = bitmap is null ? [] : Detect(bitmap);
        Cache[path] = (info.Length, info.LastWriteTimeUtc, faces);
        return faces;
    }

    /// <summary>Faces in an already decoded (and oriented) image.</summary>
    public static DetectedFace[] Detect(SKBitmap bitmap)
    {
        using var image = ToImageSharp(bitmap);
        lock (Gate) // one inference at a time: ONNX Runtime already uses every core for each one
        {
            EnsureModels();
            var found = _detector!.DetectFaces(image);
            var faces = new List<DetectedFace>(found.Count);
            foreach (var f in found.OrderBy(f => f.Box.X))
            {
                if (f.Landmarks is not { Count: >= 5 } landmarks) continue;
                if (Math.Min(f.Box.Width, f.Box.Height) < MinFaceSide) continue;
                var embedding = Embed(image, f.Box, landmarks);
                if (embedding is null) continue;
                var box = new FaceBox(
                    Math.Clamp(f.Box.X / image.Width, 0, 1), Math.Clamp(f.Box.Y / image.Height, 0, 1),
                    Math.Clamp(f.Box.Width / image.Width, 0, 1), Math.Clamp(f.Box.Height / image.Height, 0, 1));
                faces.Add(new DetectedFace(box, embedding, f.Confidence ?? 1));
            }
            return faces.ToArray();
        }
    }

    /// <summary>Loads the models (once). Throws if they or ONNX Runtime are missing.</summary>
    public static void EnsureModels()
    {
        lock (Gate)
        {
            _detector ??= FaceAiSharpBundleFactory.CreateFaceDetectorWithLandmarks();
            _embedder ??= FaceAiSharpBundleFactory.CreateFaceEmbeddingsGenerator();
        }
    }

    /// <summary>The face cut out with some margin, aligned by its landmarks and turned into a unit vector.</summary>
    private static float[]? Embed(Image<Rgb24> image, RectangleF box, IReadOnlyList<PointF> landmarks)
    {
        float margin = Math.Max(box.Width, box.Height) * 0.6f;
        var area = Rectangle.Intersect(new Rectangle(0, 0, image.Width, image.Height),
            Rectangle.Round(new RectangleF(box.X - margin, box.Y - margin, box.Width + 2 * margin, box.Height + 2 * margin)));
        if (area.Width < MinFaceSide || area.Height < MinFaceSide) return null;
        using var face = image.Clone(c => c.Crop(area));
        var shifted = landmarks.Select(p => new PointF(p.X - area.X, p.Y - area.Y)).ToList();
        _embedder!.AlignFaceUsingLandmarks(face, shifted);
        var v = _embedder.GenerateEmbedding(face);
        double norm = Math.Sqrt(v.Sum(x => (double)x * x));
        if (norm == 0 || double.IsNaN(norm)) return null;
        for (int i = 0; i < v.Length; i++) v[i] = (float)(v[i] / norm);
        return v;
    }

    private static Image<Rgb24> ToImageSharp(SKBitmap bitmap)
    {
        var info = new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var rgba = new SKBitmap(info);
        using (var canvas = new SKCanvas(rgba))
        {
            canvas.Clear(SKColors.White); // transparent areas (PNG) become white, not black
            canvas.DrawBitmap(bitmap, 0, 0);
        }
        using var image = Image.LoadPixelData<Rgba32>(rgba.GetPixelSpan(), rgba.Width, rgba.Height);
        return image.CloneAs<Rgb24>();
    }
}
