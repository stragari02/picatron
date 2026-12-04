using System.Text;
using Picatron.Services.Analysis;
using SkiaSharp;

namespace Picatron.Tests;

public static class AnalysisTests
{
    [Test]
    public static void CleanImageHasNoFindings()
    {
        using var bmp = TestFiles.Natural();
        var r = ImageInspector.Inspect(TestFiles.Save(bmp, "clean.png", SKEncodedImageFormat.Png), devMode: true);
        Assert.Equal("PNG", r.Format, "format");
        Assert.True(r.Findings.All(f => f.Severity == Severity.Info || f.Title.Contains("chi-square")), "a clean image gives no serious findings");
        Assert.Equal(0L, r.TrailingBytes, "no data after the end");
    }

    [Test]
    public static void DetectsLsbMessage()
    {
        using var clean = TestFiles.Natural();
        using var stego = TestFiles.WithLsbMessage(clean, "Secret test message: the meeting is on Tuesday.");
        var r = ImageInspector.Inspect(TestFiles.Save(stego, "lsb.png", SKEncodedImageFormat.Png), devMode: true);
        Assert.True(r.Findings.Any(f => f.Severity == Severity.Danger && f.Detail.Contains("Secret test message")), "recovers the hidden message");
    }

    [Test]
    public static void DetectsZipAfterJpegEnd()
    {
        using var bmp = TestFiles.Natural();
        var path = TestFiles.Save(bmp, "zip.jpg", SKEncodedImageFormat.Jpeg);
        var jpeg = File.ReadAllBytes(path);
        File.WriteAllBytes(path, [.. jpeg, .. TestFiles.ZipWithOneFile()]);
        var r = ImageInspector.Inspect(path, devMode: true);
        Assert.Equal((long)jpeg.Length, r.EndOfImage, "the end of the image is the EOI");
        Assert.True(r.Embedded.Any(h => h.Kind.StartsWith("ZIP archive") && h.AfterEnd), "ZIP after the end");
    }

    [Test]
    public static void DetectsExecutableHeaderAfterPng()
    {
        using var bmp = TestFiles.Natural(100, 80);
        var path = TestFiles.Save(bmp, "exe.png", SKEncodedImageFormat.Png);
        var pe = new byte[512];
        pe[0] = (byte)'M'; pe[1] = (byte)'Z'; pe[0x3C] = 0x80; pe[0x80] = (byte)'P'; pe[0x81] = (byte)'E';
        File.WriteAllBytes(path, [.. File.ReadAllBytes(path), .. pe]);
        var r = ImageInspector.Inspect(path, devMode: false);
        Assert.True(r.Findings.Any(f => f.Severity == Severity.Danger && f.Title.Contains("Windows executable")), "PE header detected");
    }

    [Test]
    public static void FlagsSuspiciousMetadata()
    {
        using var bmp = TestFiles.Natural(100, 80);
        var path = TestFiles.Save(bmp, "meta.png", SKEncodedImageFormat.Png);
        var png = File.ReadAllBytes(path);
        png = TestFiles.InsertPngChunk(png, "tEXt", Encoding.Latin1.GetBytes("Comment\0<script>alert(1)</script>"));
        png = TestFiles.InsertPngChunk(png, "prIv", new byte[64]);
        File.WriteAllBytes(path, png);
        var r = ImageInspector.Inspect(path, devMode: false);
        Assert.True(r.Findings.Any(f => f.Title == "Code or commands in the metadata"), "script in metadata");
        Assert.True(r.Findings.Any(f => f.Title.Contains("prIv")), "non-standard chunk");
    }

    [Test]
    public static void ExtensionMismatch()
    {
        using var bmp = TestFiles.Natural(64, 64);
        var jpg = TestFiles.Save(bmp, "x.jpg", SKEncodedImageFormat.Jpeg);
        var renamed = Path.ChangeExtension(jpg, ".png");
        File.Move(jpg, renamed);
        var r = ImageInspector.Inspect(renamed, devMode: false);
        Assert.True(r.Findings.Any(f => f.Title == "The extension doesn't match the content"), "JPEG named .png");
    }

    [Test]
    public static void DctDecoderReadsWholeBaselineJpeg()
    {
        using var bmp = TestFiles.Natural(320, 240);
        var r = ImageInspector.Inspect(TestFiles.Save(bmp, "dct.jpg", SKEncodedImageFormat.Jpeg, 85), devMode: true);
        Assert.True(r.Dct is { Applicable: true }, $"DCT coefficients decoded ({r.Dct?.Note})");
        long expected420 = (320 / 16) * (240 / 16) * 6, expected444 = (320 / 8) * (240 / 8) * 3;
        Assert.True(r.Dct!.Blocks == expected420 || r.Dct.Blocks == expected444, $"decoded blocks: {r.Dct.Blocks}");
        Assert.True(r.Dct.JstegP < 0.95, "a normal photo doesn't look like JSteg");
    }

    [Test]
    public static void Sha256IsComputed()
    {
        using var bmp = TestFiles.Natural(32, 32);
        var path = TestFiles.Save(bmp, "h.png", SKEncodedImageFormat.Png);
        var r = ImageInspector.Inspect(path, devMode: false);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant(), r.Sha256, "SHA-256");
    }
}
