using System.Text.Json;

namespace Picatron.Services;

/// <summary>User preferences, saved to %APPDATA%\Picatron\settings.json.</summary>
public class AppSettings
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Picatron", "settings.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Folders to index. Empty = all drives on the computer.</summary>
    public List<string> IndexedFolders { get; set; } = new();

    /// <summary>Folder names that are not walked (system, programs, development…).</summary>
    public List<string> ExcludedFolders { get; set; } = ImageScanner.DefaultSkippedFolders.Order().ToList();

    /// <summary>Also index videos (Windows thumbnail; they open with the system player).</summary>
    public bool IncludeVideos { get; set; } = true;

    /// <summary>Render with the GPU (smoother, more memory) or with the CPU. Applied on restart.</summary>
    public bool UseGpu { get; set; }

    // Window and gallery state, to reopen it the same way.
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

    /// <summary>UI language: "en" (default) or "es". Applied on restart.</summary>
    public string Language { get; set; } = "en";

    /// <summary>The selection bar lets the photos show through (opaque again on hover).</summary>
    public bool TranslucentSelectionBar { get; set; }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new();
        }
        catch { /* corrupted file: default values */ }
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
        catch { /* failing to save preferences must not close the app */ }
    }

    public HashSet<string> ExcludedSet() => new(ExcludedFolders.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()), StringComparer.OrdinalIgnoreCase);
}
