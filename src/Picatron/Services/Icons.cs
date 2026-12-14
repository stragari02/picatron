using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using SkiaSharp;

namespace Picatron.Services;

/// <summary>
/// Font Awesome Free 7 icons (Assets/FontAwesome). At startup the font's glyphs are read and
/// registered as «I.*» geometries in the app resources, so any PathIcon can use them
/// with whatever color and size it wants (and they look sharp at any scale).
/// </summary>
public static class Icons
{
    // Key → glyph code in fa-solid-900 (if there are several, the first one that exists is used).
    private static readonly (string Key, int[] Codes)[] Solid =
    [
        ("Undo", [0xf2ea]),            // rotate-left
        ("Grid", [0xf009]),            // table-cells-large
        ("FolderOpen", [0xf07c]),      // folder-open
        ("Folder", [0xf07b]),          // folder
        ("FolderPlus", [0xf65e]),      // folder-plus
        ("Drive", [0xf0a0]),           // hard-drive
        ("Refresh", [0xf021]),         // arrows-rotate
        ("Settings", [0xf1de]),        // sliders
        ("Code", [0xf121]),            // code
        ("Sort", [0xf160]),            // arrow-down-wide-short
        ("Group", [0xf5fd]),           // layer-group
        ("Close", [0xf00d]),           // xmark
        ("RotateLeft", [0xf2ea]),      // rotate-left
        ("RotateRight", [0xf2f9]),     // rotate-right
        ("Resize", [0xf424]),          // up-right-and-down-left-from-center
        ("Rename", [0xf246]),          // i-cursor
        ("Move", [0xf56f]),            // file-import
        ("Album", [0xf302]),           // images
        ("Compare", [0xf0db]),         // table-columns
        ("Analyze", [0xf002]),         // magnifying-glass
        ("Search", [0xf002]),          // magnifying-glass
        ("Face", [0xf2bd, 0xf007]),    // circle-user (or user)
        ("More", [0xf142]),            // ellipsis-vertical
        ("Delete", [0xf2ed]),          // trash-can
        ("SelectAll", [0xf560]),       // check-double
        ("Play", [0xf04b]),            // play
        ("Pause", [0xf04c]),           // pause
        ("Volume", [0xf028]),          // volume-high
        ("Mute", [0xf6a9]),            // volume-xmark
        ("Info", [0xf05a]),            // circle-info
        ("Fullscreen", [0xf065]),      // expand
        ("ChevronLeft", [0xf053]),     // chevron-left
        ("ChevronRight", [0xf054]),    // chevron-right
        ("ChevronDown", [0xf078]),     // chevron-down
        ("ZoomIn", [0xf00e]),          // magnifying-glass-plus
        ("ZoomOut", [0xf010]),         // magnifying-glass-minus
        ("Fit", [0xf066]),             // compress
        ("Crosshair", [0xf05b]),       // crosshairs
        ("AnglesLeft", [0xf100]),      // angles-left
        ("AnglesRight", [0xf101]),     // angles-right
        ("Export", [0xf56e]),          // file-export
        ("Print", [0xf02f]),           // print
        ("Copy", [0xf0c5]),            // copy
        ("Map", [0xf3c5]),             // location-dot
        ("Edit", [0xe2ca]),            // wand-magic-sparkles
        ("Shield", [0xf3ed]),          // shield-halved
        ("Duplicates", [0xf24d]),      // clone
        ("Add", [0x2b, 0xf067]),       // plus
        ("OpenImage", [0xf35d]),       // up-right-from-square
        ("Exit", [0xf2f5]),            // right-from-bracket
        ("Image", [0xf03e]),           // image
        ("Images", [0xf302]),          // images
        ("Clock", [0xf017]),           // clock
        ("Desktop", [0xf390]),         // desktop
        ("Heart", [0xf004]),           // heart
        ("Star", [0xf005]),            // star
        ("Tag", [0xf02b]),             // tag
        ("Calendar", [0xf133]),        // calendar
        ("FileImage", [0xf1c5]),       // file-image
        ("Video", [0xf03d]),           // video
        ("Check", [0xf00c]),           // check
        ("Layers", [0xf5fd]),          // layer-group
    ];

    // Outline variants (fa-regular-400), with the «I.R.» prefix.
    private static readonly (string Key, int[] Codes)[] Regular =
    [
        ("Heart", [0xf004]),
        ("Star", [0xf005]),
        ("Folder", [0xf07b]),
        ("Image", [0xf03e]),
    ];

    /// <summary>Keys whose glyph isn't in the font (should be empty).</summary>
    public static List<string> Missing { get; } = new();

    public static void Load(Application app)
    {
        LoadFont(app, "fa-solid-900.otf", Solid, "I.");
        LoadFont(app, "fa-regular-400.otf", Regular, "I.R.");
    }

    /// <summary>An icon's geometry by its key («I.Folder»…), or null if it doesn't exist.</summary>
    public static Geometry? Get(string key) =>
        Application.Current?.TryGetResource(key, null, out var g) == true ? g as Geometry : null;

    private static void LoadFont(Application app, string file, (string Key, int[] Codes)[] icons, string prefix)
    {
        byte[] bytes;
        using (var s = AssetLoader.Open(new Uri("avares://Picatron/Assets/FontAwesome/" + file)))
        using (var ms = new MemoryStream())
        {
            s.CopyTo(ms);
            bytes = ms.ToArray();
        }
        using var data = SKData.CreateCopy(bytes);
        using var typeface = SKTypeface.FromData(data);
        using var font = new SKFont(typeface, 512);

        foreach (var (key, codes) in icons)
        {
            ushort glyph = 0;
            foreach (var code in codes)
                if ((glyph = font.GetGlyph(code)) != 0) break;
            if (glyph == 0) { Missing.Add(prefix + key); continue; }
            using var path = font.GetGlyphPath(glyph);
            if (path is null || path.IsEmpty) { Missing.Add(prefix + key); continue; }
            // F1 = «nonzero» fill, the one fonts use for glyph holes.
            app.Resources[prefix + key] = StreamGeometry.Parse("F1 " + path.ToSvgPathData());
        }
    }
}
