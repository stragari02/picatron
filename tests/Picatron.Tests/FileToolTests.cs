using System.Text;
using Picatron.Services;
using Picatron.Services.Analysis;
using Picatron.ViewModels;
using SkiaSharp;

namespace Picatron.Tests;

public static class FileToolTests
{
    private static int Sos(byte[] b)
    {
        for (int i = 2; i + 1 < b.Length; i++) if (b[i] == 0xFF && b[i + 1] == 0xDA) return i;
        return -1;
    }

    [Test]
    public static void JpegRotationIsLossless()
    {
        using var bmp = TestFiles.Natural(400, 300);
        var path = TestFiles.Save(bmp, "rot.jpg", SKEncodedImageFormat.Jpeg);
        var original = File.ReadAllBytes(path);

        Assert.True(FileOperations.Rotate(path, clockwise: true), "JPEG rotation is lossless");
        Assert.Equal(SKEncodedOrigin.RightTop, ThumbnailLoader.ReadOrigin(path), "orientation 6");
        Assert.Equal((300, 400), ThumbnailLoader.ReadSize(path)!.Value, "visible dimensions");
        for (int i = 0; i < 3; i++) FileOperations.Rotate(path, clockwise: true);
        Assert.Equal(SKEncodedOrigin.TopLeft, ThumbnailLoader.ReadOrigin(path), "4 rotations = original orientation");

        var after = File.ReadAllBytes(path);
        Assert.True(after.AsSpan(Sos(after)).SequenceEqual(original.AsSpan(Sos(original))), "compressed data doesn't change");
    }

    [Test]
    public static void OrientedDecodePutsPixelsUpright()
    {
        using var bmp = new SKBitmap(200, 100);
        using (var c = new SKCanvas(bmp)) { c.Clear(SKColors.Blue); c.DrawRect(0, 0, 40, 20, new SKPaint { Color = SKColors.Red }); }
        var path = TestFiles.Save(bmp, "corner.jpg", SKEncodedImageFormat.Jpeg, 95);
        FileOperations.Rotate(path, clockwise: true);
        using var o = ThumbnailLoader.DecodeOriented(path)!;
        Assert.Equal((100, 200), (o.Width, o.Height), "rotated size");
        var px = o.GetPixel(90, 5); // the red corner (top left) ends up top right
        Assert.True(px.Red > 200 && px.Blue < 80, $"red corner top right ({px})");
    }

    [Test]
    public static void PngRotationKeepsText()
    {
        using var bmp = TestFiles.Natural(120, 60);
        var path = TestFiles.Save(bmp, "text.png", SKEncodedImageFormat.Png);
        File.WriteAllBytes(path, TestFiles.InsertPngChunk(File.ReadAllBytes(path), "tEXt", Encoding.Latin1.GetBytes("Author\0Ana")));
        FileOperations.Rotate(path, clockwise: false);
        var r = ImageInspector.Inspect(path, devMode: false);
        Assert.True(r.Header.Any(h => h.Name == "Dimensions" && h.Value.StartsWith("60 × 120")), "rotated PNG");
        Assert.True(r.Metadata.Any(m => m.Name == "Author" && m.Value == "Ana"), "keeps the text");
    }

    [Test]
    public static void StripRemovesPersonalDataButKeepsOrientation()
    {
        using var bmp = TestFiles.Natural(100, 80);
        var path = TestFiles.Save(bmp, "private.jpg", SKEncodedImageFormat.Jpeg);
        FileOperations.Rotate(path, clockwise: false); // orientation 8
        var bytes = File.ReadAllBytes(path);
        var comment = Encoding.ASCII.GetBytes("personal data");
        byte[] com = [0xFF, 0xFE, 0, (byte)(comment.Length + 2), .. comment];
        bytes = [.. bytes[..2], .. com, .. bytes[2..]];
        var clean = MetadataTools.Strip(bytes, out int removed)!;
        File.WriteAllBytes(path, clean);
        Assert.True(removed > 0, "bytes were removed");
        Assert.True(!ImageInspector.Inspect(path, false).Metadata.Any(m => m.Name.Contains("Comment")), "no comment");
        Assert.Equal(SKEncodedOrigin.LeftBottom, ThumbnailLoader.ReadOrigin(path), "orientation kept");
    }

    [Test]
    public static void ResizedCopyHasNewNameAndSize()
    {
        using var bmp = TestFiles.Natural(800, 400);
        var path = TestFiles.Save(bmp, "large.png", SKEncodedImageFormat.Png);
        var copy = FileOperations.CreateResizedCopy(path, FileOperations.ResizeMode.LongestSide, 200, "{name}_{width}", null, 1)!;
        Assert.True(copy.EndsWith("_200.png"), $"name: {Path.GetFileName(copy)}");
        Assert.Equal((200, 100), ThumbnailLoader.ReadSize(copy)!.Value, "copy size");
        Assert.True(FileOperations.CreateResizedCopy(path, FileOperations.ResizeMode.LongestSide, 2000, "x", null, 1) is null, "doesn't upscale");
    }

    [Test]
    public static void DuplicateHashGroupsVariants()
    {
        using var a = TestFiles.Natural(300, 200, seed: 1);
        using var other = TestFiles.Natural(300, 200, seed: 2);
        var png = TestFiles.Save(a, "a.png", SKEncodedImageFormat.Png);
        var jpg = TestFiles.Save(a, "a.jpg", SKEncodedImageFormat.Jpeg, 70);
        using var small = a.Resize(new SKImageInfo(150, 100), SKFilterQuality.High)!;
        var resized = TestFiles.Save(small, "a-small.png", SKEncodedImageFormat.Png);
        using var different = new SKBitmap(300, 200);
        using (var c = new SKCanvas(different)) { c.Clear(SKColors.Black); c.DrawCircle(150, 100, 80, new SKPaint { Color = SKColors.White }); }
        var circle = TestFiles.Save(different, "circle.png", SKEncodedImageFormat.Png);

        var files = new[] { png, jpg, resized, circle };
        var groups = DuplicateFinder.Group(files, DuplicateFinder.Hash);
        Assert.Equal(1, groups.Count, "one group");
        Assert.Equal(3, groups[0].Count, "PNG, JPG and reduced version together; the circle apart");
    }

    [Test]
    public static void NaturalSortOrdersNumbersByValue()
    {
        var names = new List<string> { "photo 10.jpg", "photo 2.jpg", "photo 1.jpg", "Photo 3.jpg" };
        names.Sort(MainWindowViewModel.Natural);
        Assert.Equal("photo 1.jpg,photo 2.jpg,Photo 3.jpg,photo 10.jpg", string.Join(",", names), "natural order");
    }

    [Test]
    public static void DeletePermanentlyReportsWhatIsGone()
    {
        var dir = Directory.CreateTempSubdirectory("picatron-del-").FullName;
        try
        {
            var a = Path.Combine(dir, "a.jpg");
            File.WriteAllBytes(a, [1, 2, 3]);
            var locked = Path.Combine(dir, "locked.jpg");
            File.WriteAllBytes(locked, [1]);
            using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var gone = FileOperations.DeletePermanently([a, locked]);
                Assert.True(gone.Count == 1 && gone[0] == a && !File.Exists(a), "the free file is deleted");
                Assert.True(File.Exists(locked), "a file in use is kept and not reported");
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Test]
    public static void UniquePathAddsCounter()
    {
        var path = TestFiles.NewPath("repeated.png");
        File.WriteAllBytes(path, [1]);
        Assert.True(FileOperations.UniquePath(path).EndsWith("repeated (2).png"), "adds (2)");
    }
}
