using System.Text.Json;

namespace Picatron.Services;

/// <summary>Álbum creado por el usuario: un nombre y las rutas de sus imágenes (las imágenes no se copian).</summary>
public class Album
{
    public string Name { get; set; } = string.Empty;
    public HashSet<string> Paths { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public bool Contains(string path) => Paths.Contains(path);
}

/// <summary>Guarda los álbumes en %APPDATA%\Picatron\albums.json (o su equivalente en macOS/Linux).</summary>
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
            return new(); // archivo dañado: se empieza sin álbumes, sin cerrar la aplicación
        }
    }

    public static void Save(IEnumerable<Album> albums)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var stored = albums.Select(a => new StoredAlbum(a.Name, a.Paths.Order().ToList())).ToList();
        // Escribe en un archivo temporal y lo reemplaza, para no dejar el JSON a medias si algo falla.
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(stored, Json));
        File.Move(tmp, FilePath, overwrite: true);
    }
}
