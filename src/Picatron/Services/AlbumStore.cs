using System.Text.Json;

namespace Picatron.Services;

/// <summary>User-created album: a name and the paths of its images (images are not copied).</summary>
public class Album
{
    public string Name { get; set; } = string.Empty;
    public HashSet<string> Paths { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool Contains(string path) => Paths.Contains(path);
}

/// <summary>Saves albums to %APPDATA%\Picatron\albums.json (or its equivalent on macOS/Linux).</summary>
public static class AlbumStore
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Picatron", "albums.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private record StoredAlbum(string Name, List<string> Paths);

    public static List<Album> Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return new();
            var stored = JsonSerializer.Deserialize<List<StoredAlbum>>(File.ReadAllText(FilePath), Json) ?? new();
            return stored.Select(s => new Album
            {
                Name = s.Name,
                Paths = new HashSet<string>(s.Paths, StringComparer.OrdinalIgnoreCase),
            }).ToList();
        }
        catch
        {
            return new(); // corrupted file: start with no albums, without closing the app
        }
    }

    public static void Save(IEnumerable<Album> albums)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var stored = albums.Select(a => new StoredAlbum(a.Name, a.Paths.Order().ToList())).ToList();
        // Writes to a temporary file and replaces it, so the JSON isn't left half-written if something fails.
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(stored, Json));
        File.Move(tmp, FilePath, overwrite: true);
    }
}
