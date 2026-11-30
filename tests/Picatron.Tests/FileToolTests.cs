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

        Assert.True(FileOperations.Rotate(path, clockwise: true), "el giro de JPEG es sin pérdida");
        Assert.Equal(SKEncodedOrigin.RightTop, ThumbnailLoader.ReadOrigin(path), "orientación 6");
        Assert.Equal((300, 400), ThumbnailLoader.ReadSize(path)!.Value, "dimensiones visibles");
        for (int i = 0; i < 3; i++) FileOperations.Rotate(path, clockwise: true);
        Assert.Equal(SKEncodedOrigin.TopLeft, ThumbnailLoader.ReadOrigin(path), "4 giros = orientación original");

        var after = File.ReadAllBytes(path);
        Assert.True(after.AsSpan(Sos(after)).SequenceEqual(original.AsSpan(Sos(original))), "los datos comprimidos no cambian");
    }

    [Test]
    public static void OrientedDecodePutsPixelsUpright()
    {
        using var bmp = new SKBitmap(200, 100);
        using (var c = new SKCanvas(bmp)) { c.Clear(SKColors.Blue); c.DrawRect(0, 0, 40, 20, new SKPaint { Color = SKColors.Red }); }
        var path = TestFiles.Save(bmp, "esquina.jpg", SKEncodedImageFormat.Jpeg, 95);
        FileOperations.Rotate(path, clockwise: true);
        using var o = ThumbnailLoader.DecodeOriented(path)!;
        Assert.Equal((100, 200), (o.Width, o.Height), "tamaño girado");
        var px = o.GetPixel(90, 5); // la esquina roja (arriba a la izquierda) queda arriba a la derecha
        Assert.True(px.Red > 200 && px.Blue < 80, $"esquina roja arriba a la derecha ({px})");
    }

    [Test]
    public static void PngRotationKeepsText()
    {
        using var bmp = TestFiles.Natural(120, 60);
        var path = TestFiles.Save(bmp, "texto.png", SKEncodedImageFormat.Png);
        File.WriteAllBytes(path, TestFiles.InsertPngChunk(File.ReadAllBytes(path), "tEXt", Encoding.Latin1.GetBytes("Author\0Ana")));
        FileOperations.Rotate(path, clockwise: false);
        var r = ImageInspector.Inspect(path, devMode: false);
        Assert.True(r.Header.Any(h => h.Name == "Dimensiones" && h.Value.StartsWith("60 × 120")), "PNG girado");
        Assert.True(r.Metadata.Any(m => m.Name == "Author" && m.Value == "Ana"), "conserva el texto");
    }

    [Test]
    public static void StripRemovesPersonalDataButKeepsOrientation()
    {
        using var bmp = TestFiles.Natural(100, 80);
        var path = TestFiles.Save(bmp, "privado.jpg", SKEncodedImageFormat.Jpeg);
        FileOperations.Rotate(path, clockwise: false); // orientación 8
        var bytes = File.ReadAllBytes(path);
        var comment = Encoding.ASCII.GetBytes("datos personales");
        byte[] com = [0xFF, 0xFE, 0, (byte)(comment.Length + 2), .. comment];
        bytes = [.. bytes[..2], .. com, .. bytes[2..]];
        var clean = MetadataTools.Strip(bytes, out int removed)!;
        File.WriteAllBytes(path, clean);
        Assert.True(removed > 0, "se quitaron bytes");
        Assert.True(!ImageInspector.Inspect(path, false).Metadata.Any(m => m.Name.Contains("Comentario")), "sin comentario");
        Assert.Equal(SKEncodedOrigin.LeftBottom, ThumbnailLoader.ReadOrigin(path), "orientación conservada");
    }

    [Test]
    public static void ResizedCopyHasNewNameAndSize()
    {
        using var bmp = TestFiles.Natural(800, 400);
        var path = TestFiles.Save(bmp, "grande.png", SKEncodedImageFormat.Png);
        var copy = FileOperations.CreateResizedCopy(path, FileOperations.ResizeMode.LongestSide, 200, "{nombre}_{ancho}", null, 1)!;
        Assert.True(copy.EndsWith("_200.png"), $"nombre: {Path.GetFileName(copy)}");
        Assert.Equal((200, 100), ThumbnailLoader.ReadSize(copy)!.Value, "tamaño de la copia");
        Assert.True(FileOperations.CreateResizedCopy(path, FileOperations.ResizeMode.LongestSide, 2000, "x", null, 1) is null, "no amplía");
    }

    [Test]
    public static void DuplicateHashGroupsVariants()
    {
        using var a = TestFiles.Natural(300, 200, seed: 1);
        using var other = TestFiles.Natural(300, 200, seed: 2);
        var png = TestFiles.Save(a, "a.png", SKEncodedImageFormat.Png);
        var jpg = TestFiles.Save(a, "a.jpg", SKEncodedImageFormat.Jpeg, 70);
        using var small = a.Resize(new SKImageInfo(150, 100), SKFilterQuality.High)!;
        var resized = TestFiles.Save(small, "a-pequena.png", SKEncodedImageFormat.Png);
        using var different = new SKBitmap(300, 200);
        using (var c = new SKCanvas(different)) { c.Clear(SKColors.Black); c.DrawCircle(150, 100, 80, new SKPaint { Color = SKColors.White }); }
        var circle = TestFiles.Save(different, "circulo.png", SKEncodedImageFormat.Png);

        var files = new[] { png, jpg, resized, circle };
        var groups = DuplicateFinder.Group(files, DuplicateFinder.Hash);
        Assert.Equal(1, groups.Count, "un grupo");
        Assert.Equal(3, groups[0].Count, "PNG, JPG y versión reducida juntas; el círculo aparte");
    }

    [Test]
    public static void NaturalSortOrdersNumbersByValue()
    {
        var names = new List<string> { "foto 10.jpg", "foto 2.jpg", "foto 1.jpg", "Foto 3.jpg" };
        names.Sort(MainWindowViewModel.Natural);
        Assert.Equal("foto 1.jpg,foto 2.jpg,Foto 3.jpg,foto 10.jpg", string.Join(",", names), "orden natural");
    }

    [Test]
    public static void UniquePathAddsCounter()
    {
        var path = TestFiles.NewPath("repetido.png");
        File.WriteAllBytes(path, [1]);
        Assert.True(FileOperations.UniquePath(path).EndsWith("repetido (2).png"), "añade (2)");
    }
}
