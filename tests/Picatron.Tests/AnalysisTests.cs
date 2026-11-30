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
        var r = ImageInspector.Inspect(TestFiles.Save(bmp, "limpia.png", SKEncodedImageFormat.Png), devMode: true);
        Assert.Equal("PNG", r.Format, "formato");
        Assert.True(r.Findings.All(f => f.Severity == Severity.Info || f.Title.Contains("chi-cuadrado")), "una imagen limpia no da hallazgos graves");
        Assert.Equal(0L, r.TrailingBytes, "sin datos tras el final");
    }

    [Test]
    public static void DetectsLsbMessage()
    {
        using var clean = TestFiles.Natural();
        using var stego = TestFiles.WithLsbMessage(clean, "Mensaje secreto de prueba: la reunion es el martes.");
        var r = ImageInspector.Inspect(TestFiles.Save(stego, "lsb.png", SKEncodedImageFormat.Png), devMode: true);
        Assert.True(r.Findings.Any(f => f.Severity == Severity.Danger && f.Detail.Contains("Mensaje secreto")), "recupera el mensaje oculto");
    }

    [Test]
    public static void DetectsZipAfterJpegEnd()
    {
        using var bmp = TestFiles.Natural();
        var path = TestFiles.Save(bmp, "zip.jpg", SKEncodedImageFormat.Jpeg);
        var jpeg = File.ReadAllBytes(path);
        File.WriteAllBytes(path, [.. jpeg, .. TestFiles.ZipWithOneFile()]);
        var r = ImageInspector.Inspect(path, devMode: true);
        Assert.Equal((long)jpeg.Length, r.EndOfImage, "el final de la imagen es el EOI");
        Assert.True(r.Embedded.Any(h => h.Kind.StartsWith("Archivo ZIP") && h.AfterEnd), "ZIP detrás del final");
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
        Assert.True(r.Findings.Any(f => f.Severity == Severity.Danger && f.Title.Contains("Ejecutable de Windows")), "cabecera PE detectada");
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
        Assert.True(r.Findings.Any(f => f.Title == "Código o comandos en los metadatos"), "script en metadatos");
        Assert.True(r.Findings.Any(f => f.Title.Contains("prIv")), "chunk no estándar");
    }

    [Test]
    public static void ExtensionMismatch()
    {
        using var bmp = TestFiles.Natural(64, 64);
        var jpg = TestFiles.Save(bmp, "x.jpg", SKEncodedImageFormat.Jpeg);
        var renamed = Path.ChangeExtension(jpg, ".png");
        File.Move(jpg, renamed);
        var r = ImageInspector.Inspect(renamed, devMode: false);
        Assert.True(r.Findings.Any(f => f.Title == "La extensión no coincide con el contenido"), "JPEG llamado .png");
    }

    [Test]
    public static void DctDecoderReadsWholeBaselineJpeg()
    {
        using var bmp = TestFiles.Natural(320, 240);
        var r = ImageInspector.Inspect(TestFiles.Save(bmp, "dct.jpg", SKEncodedImageFormat.Jpeg, 85), devMode: true);
        Assert.True(r.Dct is { Applicable: true }, $"coeficientes DCT decodificados ({r.Dct?.Note})");
        long expected420 = (320 / 16) * (240 / 16) * 6, expected444 = (320 / 8) * (240 / 8) * 3;
        Assert.True(r.Dct!.Blocks == expected420 || r.Dct.Blocks == expected444, $"bloques decodificados: {r.Dct.Blocks}");
        Assert.True(r.Dct.JstegP < 0.95, "una foto normal no parece JSteg");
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
