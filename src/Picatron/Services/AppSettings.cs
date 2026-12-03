using System.Text.Json;

namespace Picatron.Services;

/// <summary>Preferencias del usuario, guardadas en %APPDATA%\Picatron\settings.json.</summary>
public class AppSettings
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Picatron", "settings.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Carpetas a indexar. Vacía = todas las unidades del equipo.</summary>
    public List<string> IndexedFolders { get; set; } = new();

    /// <summary>Nombres de carpeta que no se recorren (sistema, programas, desarrollo…).</summary>
    public List<string> ExcludedFolders { get; set; } = ImageScanner.DefaultSkippedFolders.Order().ToList();

    /// <summary>Indexar también vídeos (miniatura de Windows; se abren con el reproductor del sistema).</summary>
    public bool IncludeVideos { get; set; } = true;

    /// <summary>Dibujar con la GPU (más fluido, más memoria) o con la CPU. Se aplica al reiniciar.</summary>
    public bool UseGpu { get; set; }

    // Estado de la ventana y de la galería, para volver a abrirla igual.
    public double SizeLevel { get; set; } = 1;
    public double PanelWidth { get; set; } = 280;
    public double WindowWidth { get; set; } = 1360;
    public double WindowHeight { get; set; } = 840;
    public bool WindowMaximized { get; set; }
    public bool DevMode { get; set; }
    public string SortMode { get; set; } = "date-desc";
    public bool GroupByMonth { get; set; } = true;
    public int SlideshowSeconds { get; set; } = 4;
    public string ThemeId { get; set; } = "luna";
    public int VideoVolume { get; set; } = 80;

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new();
        }
        catch { /* archivo dañado: valores por defecto */ }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch { /* no poder guardar preferencias no debe cerrar la aplicación */ }
    }

    public HashSet<string> ExcludedSet() => new(ExcludedFolders.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()), StringComparer.OrdinalIgnoreCase);
}
