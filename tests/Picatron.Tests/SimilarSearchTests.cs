using Picatron.Services;

namespace Picatron.Tests;

public static class SimilarSearchTests
{
    [Test]
    public static void CopiesAreFoundByNameOrAbove90Percent()
    {
        ulong source = 0x0123_4567_89AB_CDEF;
        Assert.Equal(100, SimilarSearch.Similarity(source, source), "same fingerprint = 100 %");
        Assert.Equal(91, SimilarSearch.Similarity(source, source ^ 0b11_1111), "6 bits apart ≈ 91 %");
        Assert.Equal(89, SimilarSearch.Similarity(source, source ^ 0b111_1111), "7 bits apart ≈ 89 %");
        Assert.Equal(0, SimilarSearch.Similarity(source, 0), "unknown fingerprint");

        Assert.True(SimilarSearch.SameName(@"C:\a\IMG_1234.jpg", @"D:\b\img_1234.PNG"), "same name ignoring case and extension");
        Assert.True(!SimilarSearch.SameName(@"C:\a\IMG_1234.jpg", @"D:\b\IMG_1234 (2).jpg"), "a different name");

        var hashes = new Dictionary<string, ulong>
        {
            [@"D:\x\resized.jpg"] = source ^ 0b1,        // 98 %
            [@"D:\x\other.jpg"] = ~source,               // 0 %
            [@"D:\x\photo.png"] = ~source,               // same name, looks different
            [@"D:\x\borderline.jpg"] = source ^ 0x7F,    // 89 %: not a copy
        };
        ulong Hash(string p) => hashes.GetValueOrDefault(p);
        const string src = @"C:\pics\photo.jpg";

        var resized = SimilarSearch.Check(src, source, @"D:\x\resized.jpg", Hash);
        Assert.True(resized is { LooksSame: true, SameName: false, Similarity: 98 }, "a resized copy looks the same");
        Assert.True(SimilarSearch.Check(src, source, @"D:\x\other.jpg", Hash) is null, "a different image isn't a copy");
        Assert.True(SimilarSearch.Check(src, source, @"D:\x\borderline.jpg", Hash) is null, "89 % is below the threshold");
        var byName = SimilarSearch.Check(src, source, @"D:\x\photo.png", Hash);
        Assert.True(byName is { SameName: true, LooksSame: false }, "same name is reported even if it looks different");
        Assert.True(SimilarSearch.Check(src, source, src, Hash) is null, "the image itself is skipped");
        Assert.True(SimilarSearch.Check(src, source, @"D:\x\photo.mp4", _ => throw new InvalidOperationException()) is { SameName: true },
            "videos are matched by name only (no fingerprint)");
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string newFile, string existingFile, IntPtr security);

    [Test]
    public static void TheSourceImageIsNeverItsOwnCopy()
    {
        var dir = Directory.CreateTempSubdirectory("picatron-same-").FullName;
        try
        {
            var photo = Path.Combine(dir, "photo.jpg");
            File.WriteAllBytes(photo, [1, 2, 3, 4]);
            var copy = Path.Combine(dir, "sub", "photo.jpg");
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(photo, copy);

            Assert.True(SimilarSearch.IsSameFile(photo, photo.ToUpperInvariant()), "the same path written differently");
            Assert.True(!SimilarSearch.IsSameFile(photo, copy), "a real copy is another file");
            // The same file reached by another path (here a hard link; also junctions, mapped drives…) is still the source.
            var link = Path.Combine(dir, "sub2", "photo.jpg");
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            if (OperatingSystem.IsWindows() && CreateHardLink(link, photo, IntPtr.Zero))
                Assert.True(SimilarSearch.IsSameFile(photo, link), "another path to the same file");
            Assert.True(SimilarSearch.Check(photo, 1, photo, _ => 1) is null, "the source isn't listed as its own copy");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
