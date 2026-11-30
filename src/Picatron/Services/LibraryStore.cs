using System.Text.Json;

namespace Picatron.Services;

/// <summary>Datos que el usuario añade a una imagen: valoración, favorita y etiquetas.</summary>
public class ImageNotes
{
    public int Rating { get; set; }
    public bool Favorite { get; set; }
    public List<string> Tags { get; set; } = new();

    public bool IsEmpty => Rating == 0 && !Favorite && Tags.Count == 0;
}

/// <summary>Biblioteca del usuario en %APPDATA%\Picatron\library.json (ruta de la imagen → notas).</summary>
public class LibraryStore
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Picatron", "library.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private readonly Dictionary<string, ImageNotes> _notes;

    private LibraryStore(Dictionary<string, ImageNotes> notes) => _notes = notes;

    public static LibraryStore Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var data = JsonSerializer.Deserialize<Dictionary<string, ImageNotes>>(File.ReadAllText(FilePath), Json);
                if (data is not null) return new LibraryStore(new(data, StringComparer.OrdinalIgnoreCase));
            }
        }
        catch { /* archivo dañado: se empieza vacío */ }
        return new LibraryStore(new(StringComparer.OrdinalIgnoreCase));
    }

    public ImageNotes? Get(string path) => _notes.GetValueOrDefault(path);

    public void Set(string path, ImageNotes notes)
    {
        if (notes.IsEmpty) _notes.Remove(path);
        else _notes[path] = notes;
    }

    /// <summary>La imagen cambió de ruta (renombrada o movida): sus notas la acompañan.</summary>
    public void Move(string from, string to)
    {
        if (_notes.Remove(from, out var n)) _notes[to] = n;
    }

    public void Remove(string path) => _notes.Remove(path);

    public IEnumerable<string> AllTags() =>
        _notes.Values.SelectMany(n => n.Tags).Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase);

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_notes, Json));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch { /* se reintenta en el próximo cambio */ }
    }
}
