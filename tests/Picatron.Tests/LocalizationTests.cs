using System.Text.Json;
using System.Text.RegularExpressions;
using Picatron.Services;

namespace Picatron.Tests;

public static class LocalizationTests
{
    private static Dictionary<string, string> Spanish()
    {
        using var stream = typeof(L).Assembly.GetManifestResourceStream("Picatron.i18n.es.json");
        Assert.True(stream is not null, "es.json is embedded in the app");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream!)!;
    }

    private static string[] Holes(string format) =>
        Regex.Matches(format, @"(?<!\{)\{(\d+)([,:][^}]*)?\}").Select(m => m.Value).Order().ToArray();

    [Test]
    public static void SpanishKeepsEveryPlaceholder()
    {
        var bad = Spanish()
            .Where(kv => !Holes(kv.Key).SequenceEqual(Holes(kv.Value)))
            .Select(kv => kv.Key)
            .ToList();
        Assert.True(bad.Count == 0, "translations with different placeholders: " + string.Join(" | ", bad.Take(5)));
    }

    [Test]
    public static void DesktopFoldersIncludeWindowsDesktopOnce()
    {
        var folders = ImageScanner.GetDesktopFolders();
        var main = Path.TrimEndingDirectorySeparator(ImageScanner.GetDesktopFolder());
        Assert.True(folders.Count > 0 && string.Equals(folders[0], main, StringComparison.OrdinalIgnoreCase), "the Desktop Windows uses goes first");
        Assert.True(folders.Distinct(StringComparer.OrdinalIgnoreCase).Count() == folders.Count, "no duplicates");
        Assert.True(folders.All(Directory.Exists), "only folders that exist");
    }

    [Test]
    public static void DesktopsMovedToOneDriveAreAllFound()
    {
        var root = Directory.CreateTempSubdirectory("picatron-desktops-").FullName;
        try
        {
            string Dir(params string[] parts) => Directory.CreateDirectory(Path.Combine([root, .. parts])).FullName;
            var local = Dir("profile", "Desktop");                         // stays with its old files
            var redirected = Dir("profile", "OneDrive", "Escritorio");      // where Windows points the Desktop now
            var work = Dir("profile", "OneDrive - Company", "Desktop");     // a work OneDrive also backing it up
            var pub = Dir("Public", "Desktop");
            File.WriteAllBytes(Path.Combine(pub, "shared.jpg"), [1]);
            var oneDrives = new[] { Path.Combine(root, "profile", "OneDrive"), Path.Combine(root, "profile", "OneDrive - Company") };

            var found = ImageScanner.GetDesktops(redirected, Path.Combine(root, "profile"), oneDrives, pub);
            Assert.True(found.Count == 4, "all four: " + string.Join(" | ", found));
            Assert.True(found[0] == (redirected, ImageScanner.DesktopKind.Main), "the one Windows shows first, as the main Desktop even inside OneDrive");
            Assert.True(found.Contains((local, ImageScanner.DesktopKind.Local)), "the local Desktop is still there");
            Assert.True(found.Contains((work, ImageScanner.DesktopKind.OneDrive)), "the work OneDrive Desktop");
            Assert.True(found.Contains((pub, ImageScanner.DesktopKind.Public)), "the public Desktop, since it has images");

            File.Delete(Path.Combine(pub, "shared.jpg"));
            Assert.True(!ImageScanner.GetDesktops(local, Path.Combine(root, "profile"), [], pub).Any(d => d.Kind == ImageScanner.DesktopKind.Public),
                "a public Desktop with no images (just shortcuts) isn't listed");
            Assert.True(ImageScanner.GetDesktops(local, Path.Combine(root, "profile"), [], null) is [(var only, ImageScanner.DesktopKind.Main)] && only == local,
                "without OneDrive the local Desktop is the main one, listed once");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Test]
    public static void FolderNamesAreValidated()
    {
        foreach (var ok in new[] { "Vacaciones 2026", "fotos.raw", "Año nuevo", "a" })
            Assert.True(Picatron.ViewModels.MainWindowViewModel.ValidateFolderName(ok) is null, "valid: " + ok);
        foreach (var bad in new[] { "", "..", "a/b", "a\\b", "what?", "x:y", "dots.", "CON", "nul.txt", "COM1", "LPT9", new string('x', 201) })
            Assert.True(Picatron.ViewModels.MainWindowViewModel.ValidateFolderName(bad) is not null, "rejected: " + bad);
    }

    [Test]
    public static void LanguageSwitchesTextsAndFormats()
    {
        try
        {
            L.Use("es");
            Assert.Equal("Ajustes", L.T("Settings"), "fixed text");
            int n = 1234;
            Assert.Equal("1.234 imágenes", L.F($"{n:N0} images"), "interpolated text, with Spanish number format");
            Assert.Equal("Not a known text", L.T("Not a known text"), "unknown texts stay in English");

            L.Use("en");
            Assert.Equal("Settings", L.T("Settings"), "English is the default");
            Assert.Equal("1,234 images", L.F($"{n:N0} images"), "English number format");

            L.Use("xx");
            Assert.Equal("en", L.Code, "an unknown language falls back to English");
        }
        finally { L.Use("en"); }
    }
}
