using Picatron.Services;

namespace Picatron.ViewModels;

/// <summary>
/// Entrada de la lista de catálogos: una colección automática (todas, recientes, por año, por formato),
/// un álbum del usuario o un título de grupo, que no se puede seleccionar.
/// </summary>
public class CatalogViewModel
{
    private CatalogViewModel(string key, string name, int count, Func<ImageItemViewModel, bool>? filter,
        bool isHeader = false, Album? album = null, string icon = "I.Images")
    {
        IconKey = icon;
        Key = key;
        Name = name;
        Count = count;
        Filter = filter;
        IsHeader = isHeader;
        Album = album;
    }

    /// <summary>Identificador estable para volver a seleccionar la misma entrada tras reconstruir la lista.</summary>
    public string Key { get; }
    public string Name { get; }
    public int Count { get; }
    public Func<ImageItemViewModel, bool>? Filter { get; }
    public bool IsHeader { get; }
    public bool IsSelectable => !IsHeader;
    public Album? Album { get; }
    /// <summary>Recurso del icono de Font Awesome («I.…»).</summary>
    public string IconKey { get; }
    public Avalonia.Media.Geometry? Icon => Picatron.Services.Icons.Get(IconKey);
    public bool IsAlbum => Album is not null;
    public bool IsAll => Key == AllKey;
    public string CountText => IsHeader ? string.Empty : Count.ToString("N0");

    public const string AllKey = "all";

    private static CatalogViewModel Header(string name) => new("header:" + name, name, 0, null, isHeader: true);

    /// <summary>Construye la lista de catálogos a partir de todas las imágenes indexadas y los álbumes.</summary>
    public static List<CatalogViewModel> Build(IReadOnlyCollection<ImageItemViewModel> images, IEnumerable<Album> albums)
    {
        var list = new List<CatalogViewModel>
        {
            new(AllKey, "Todas las imágenes", images.Count, _ => true),
        };

        var since = DateTime.Now.AddDays(-30);
        Func<ImageItemViewModel, bool> recent = i => i.Modified >= since;
        list.Add(new("recent", "Últimos 30 días", images.Count(recent), recent, icon: "I.Clock"));

        Func<ImageItemViewModel, bool> screenshots = IsScreenshot;
        int shots = images.Count(screenshots);
        if (shots > 0) list.Add(new("screenshots", "Capturas de pantalla", shots, screenshots, icon: "I.Desktop"));

        Func<ImageItemViewModel, bool> favorites = i => i.IsFavorite;
        list.Add(new("favorites", "Favoritas", images.Count(favorites), favorites, icon: "I.Heart"));

        var rated = images.Where(i => i.Rating > 0).GroupBy(i => i.Rating).OrderByDescending(g => g.Key).ToList();
        if (rated.Count > 0)
        {
            list.Add(Header("Por valoración"));
            foreach (var g in rated)
            {
                int stars = g.Key;
                list.Add(new("rating:" + stars, new string('★', stars) + new string('☆', 5 - stars), g.Count(), i => i.Rating == stars, icon: "I.Star"));
            }
        }

        var tags = images.Where(i => i.Tags is not null).SelectMany(i => i.Tags!)
            .GroupBy(t => t, StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase).ToList();
        if (tags.Count > 0)
        {
            list.Add(Header("Etiquetas"));
            foreach (var g in tags)
            {
                string tag = g.Key;
                list.Add(new("tag:" + tag, tag, g.Count(),
                    i => i.Tags?.Contains(tag, StringComparer.CurrentCultureIgnoreCase) ?? false, icon: "I.Tag"));
            }
        }

        list.Add(Header("Álbumes"));
        foreach (var album in albums.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var a = album;
            Func<ImageItemViewModel, bool> inAlbum = i => a.Contains(i.Path);
            list.Add(new("album:" + a.Name, a.Name, images.Count(inAlbum), inAlbum, album: a, icon: "I.Album"));
        }

        var years = images.GroupBy(i => i.Modified.Year).OrderByDescending(g => g.Key).ToList();
        if (years.Count > 0)
        {
            list.Add(Header("Por año"));
            foreach (var g in years)
            {
                int year = g.Key;
                list.Add(new("year:" + year, year.ToString(), g.Count(), i => i.Modified.Year == year, icon: "I.Calendar"));
            }
        }

        var formats = images.GroupBy(i => i.Format).OrderByDescending(g => g.Count()).ToList();
        if (formats.Count > 0)
        {
            list.Add(Header("Por formato"));
            foreach (var g in formats)
            {
                string format = g.Key;
                list.Add(new("format:" + format, format, g.Count(), i => i.Format == format, icon: "I.FileImage"));
            }
        }
        return list;
    }

    private static bool IsScreenshot(ImageItemViewModel i) =>
        i.Name.Contains("captura", StringComparison.OrdinalIgnoreCase) ||
        i.Name.Contains("screenshot", StringComparison.OrdinalIgnoreCase) ||
        i.Folder.Contains("screenshot", StringComparison.OrdinalIgnoreCase);
}
