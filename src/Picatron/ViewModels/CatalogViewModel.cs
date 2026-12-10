using Picatron.Services;

namespace Picatron.ViewModels;

/// <summary>
/// Catalog list entry: an automatic collection (all, recent, by year, by format),
/// a user album or a group title, which can't be selected.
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

    /// <summary>Stable identifier to reselect the same entry after rebuilding the list.</summary>
    public string Key { get; }
    public string Name { get; }
    public int Count { get; }
    public Func<ImageItemViewModel, bool>? Filter { get; }
    public bool IsHeader { get; }
    public bool IsSelectable => !IsHeader;
    public Album? Album { get; }
    /// <summary>Font Awesome icon resource («I.…»).</summary>
    public string IconKey { get; }
    public Avalonia.Media.Geometry? Icon => Picatron.Services.Icons.Get(IconKey);
    public bool IsAlbum => Album is not null;
    public bool IsAll => Key == AllKey;
    public string CountText => IsHeader ? string.Empty : Count < 0 ? "…" : Count.ToString("N0");

    public const string AllKey = "all";
    public const string RecycleKey = "recycle";

    private static CatalogViewModel Header(string name) => new("header:" + name, name, 0, null, isHeader: true);

    /// <summary>Builds the catalog list from all indexed images and the albums.</summary>
    public static List<CatalogViewModel> Build(IReadOnlyCollection<ImageItemViewModel> images, IEnumerable<Album> albums, int recycleCount = -1)
    {
        var list = new List<CatalogViewModel>
        {
            new(AllKey, L.T("All images"), images.Count, _ => true),
        };

        var since = DateTime.Now.AddDays(-30);
        Func<ImageItemViewModel, bool> recent = i => i.Modified >= since;
        list.Add(new("recent", L.T("Last 30 days"), images.Count(recent), recent, icon: "I.Clock"));

        Func<ImageItemViewModel, bool> screenshots = IsScreenshot;
        int shots = images.Count(screenshots);
        if (shots > 0) list.Add(new("screenshots", L.T("Screenshots"), shots, screenshots, icon: "I.Desktop"));

        Func<ImageItemViewModel, bool> favorites = i => i.IsFavorite;
        list.Add(new("favorites", L.T("Favorites"), images.Count(favorites), favorites, icon: "I.Heart"));
        // The Windows recycle bin: its items aren't in the library, the gallery reads them apart (no filter here).
        if (RecycleBin.IsSupported) list.Add(new(RecycleKey, L.T("Recycle bin"), recycleCount, null, icon: "I.Delete"));

        var rated = images.Where(i => i.Rating > 0).GroupBy(i => i.Rating).OrderByDescending(g => g.Key).ToList();
        if (rated.Count > 0)
        {
            list.Add(Header(L.T("By rating")));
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
            list.Add(Header(L.T("Tags")));
            foreach (var g in tags)
            {
                string tag = g.Key;
                list.Add(new("tag:" + tag, tag, g.Count(),
                    i => i.Tags?.Contains(tag, StringComparer.CurrentCultureIgnoreCase) ?? false, icon: "I.Tag"));
            }
        }

        list.Add(Header(L.T("Albums")));
        foreach (var album in albums.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var a = album;
            Func<ImageItemViewModel, bool> inAlbum = i => a.Contains(i.Path);
            list.Add(new("album:" + a.Name, a.Name, images.Count(inAlbum), inAlbum, album: a, icon: "I.Album"));
        }

        var years = images.GroupBy(i => i.Modified.Year).OrderByDescending(g => g.Key).ToList();
        if (years.Count > 0)
        {
            list.Add(Header(L.T("By year")));
            foreach (var g in years)
            {
                int year = g.Key;
                list.Add(new("year:" + year, year.ToString(), g.Count(), i => i.Modified.Year == year, icon: "I.Calendar"));
            }
        }

        var formats = images.GroupBy(i => i.Format).OrderByDescending(g => g.Count()).ToList();
        if (formats.Count > 0)
        {
            list.Add(Header(L.T("By format")));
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
