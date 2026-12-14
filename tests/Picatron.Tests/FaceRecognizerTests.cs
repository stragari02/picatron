using Picatron.Services;

namespace Picatron.Tests;

public static class FaceRecognizerTests
{
    private static float[] Unit(params float[] v)
    {
        var n = (float)Math.Sqrt(v.Sum(x => x * x));
        return v.Select(x => x / n).ToArray();
    }

    /// <summary>A vector at the given cosine from (1, 0).</summary>
    private static float[] At(double cosine) => [(float)cosine, (float)Math.Sqrt(1 - cosine * cosine)];

    [Test]
    public static void SamePersonThresholdIsShownAs90Percent()
    {
        Assert.Equal(100, FaceRecognizer.ToPercent(1), "identical faces");
        Assert.Equal(90, FaceRecognizer.ToPercent(FaceRecognizer.SamePersonCosine), "the same-person threshold is 90 %");
        Assert.Equal(89, FaceRecognizer.ToPercent(FaceRecognizer.SamePersonCosine - 0.001), "just below it isn't a match");
        Assert.Equal(95, FaceRecognizer.ToPercent((1 + FaceRecognizer.SamePersonCosine) / 2), "halfway above it");
        Assert.Equal(45, FaceRecognizer.ToPercent(FaceRecognizer.SamePersonCosine / 2), "proportional below it");
        Assert.Equal(0, FaceRecognizer.ToPercent(-0.5), "opposite vectors");
        Assert.Equal(100, FaceRecognizer.Similarity(Unit(3, 4), [0.6f, 0.8f]), "length doesn't matter");
    }

    [Test]
    public static void PhotosMatchWhenAnyChosenFaceIsThere()
    {
        var anna = new float[] { 1, 0, 0 };
        var ben = new float[] { 0, 1, 0 };
        DetectedFace Face(float[] v) => new(new FaceBox(0, 0, 0.1, 0.1), v, 0.9f);

        var both = new[] { Face(Unit(0.9f, 0, 0.44f)), Face(Unit(0.05f, 1, 0)) }; // Anna and Ben, other photo
        var stranger = new[] { Face(Unit(0.2f, 0.2f, 0.96f)) };                   // someone else
        Assert.True(FaceRecognizer.Compare([anna, ben], both) is { Matching: 2, Best: >= 90 }, "both people found");
        Assert.True(FaceRecognizer.Compare([anna], both) is { Matching: 1 }, "only Anna looked for: one face matches");
        Assert.True(FaceRecognizer.Compare([anna, ben], stranger) is { Matching: 0, Best: < 90 }, "a stranger isn't a match");
        Assert.True(FaceRecognizer.Compare([anna], []) is { Matching: 0, Best: 0 }, "a photo without faces");
    }
}
