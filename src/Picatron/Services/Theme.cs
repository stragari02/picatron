using Avalonia;
using Avalonia.Media;

namespace Picatron.Services;

/// <summary>
/// An app palette. Only the base colors are defined; surfaces,
/// borders and states are derived in <see cref="Theme"/> so all themes are consistent.
/// They're all dark: light text on a dark background lets the photos stand out.
/// </summary>
public sealed record Palette(
    string Id, string Name, string Description,
    Color[] Swatches,              // the colors of the inspiration image, as is
    Color[] Background,            // 4 stops of the window gradient (glow → night)
    Color Text, Color TextSec, Color TextTer, Color TextOff,
    Color Accent, Color OnAccent, Color AccentText,
    Color Card, Color Border, Color Surface,
    Color[] Logo)                  // 3 logo colors (gradient)
{
    public IBrush PreviewBrush => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops = new GradientStops
        {
            new(Background[0], 0), new(Background[1], 0.4), new(Background[2], 0.75), new(Background[3], 1),
        },
    };

    public IEnumerable<IBrush> SwatchBrushes => Swatches.Select(c => (IBrush)new SolidColorBrush(c));
    public IBrush AccentBrush => new SolidColorBrush(Accent);
    public IBrush TextBrush => new SolidColorBrush(Text);
    public IBrush TextSecBrush => new SolidColorBrush(TextSec);
}

/// <summary>
/// Themes with live switching: views use the «T.*» resources with DynamicResource; when the theme changes
/// those resources are replaced in the app and every window repaints instantly.
/// </summary>
public static class Theme
{
    private static Color H(string hex)
    {
        hex = hex.TrimStart('#');
        return Color.FromRgb(Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16));
    }

    private static Color[] Hs(params string[] h) => h.Select(H).ToArray();
    private static Color A(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    public static IReadOnlyList<Palette> All { get; } = new[]
    {
        new Palette("luna", L.T("Plum Moon"),
            L.T("Moon pink and lavender over a violet night."),
            Hs("#F5D5E0", "#6667AB", "#7B337E", "#420D4B", "#210635"),
            Hs("#332558", "#2E0F4A", "#250839", "#210635"),
            H("#F5D5E0"), H("#CDB9D8"), H("#A08FBA"), H("#6E5F86"),
            H("#F5D5E0"), H("#210635"), H("#B9BAEB"),
            H("#420D4B"), H("#6667AB"), H("#2A0A3F"), Hs("#6667AB", "#7B337E", "#420D4B")),

        new Palette("fiordo", L.T("Fjord Mist"),
            L.T("Steel, slate and icy water at dawn."),
            Hs("#5B646B", "#ABAFB5", "#677E8A", "#2C4A52", "#122E34", "#0E1D21"),
            Hs("#22414A", "#183439", "#122A30", "#0E1D21"),
            H("#E6E9EC"), H("#B9BEC4"), H("#8796A0"), H("#566269"),
            H("#ABAFB5"), H("#0E1D21"), H("#A9C3CF"),
            H("#2C4A52"), H("#677E8A"), H("#13282D"), Hs("#ABAFB5", "#677E8A", "#2C4A52")),

        new Palette("ambar", L.T("Amber Sprout"),
            L.T("A golden leaf over deep jade waters."),
            Hs("#DAA112", "#809276", "#666E51", "#10383A", "#768886"),
            Hs("#1D5558", "#154245", "#10383A", "#0A2628"),
            H("#F1ECDA"), H("#C6D0BB"), H("#97A694"), H("#5F6F63"),
            H("#DAA112"), H("#10383A"), H("#EBC04A"),
            H("#2C5151"), H("#809276"), H("#0F3436"), Hs("#EBC04A", "#DAA112", "#666E51")),

        new Palette("grulla", L.T("Paper Crane"),
            L.T("Paper cranes under a sand-colored moon, in an indigo night."),
            Hs("#071739", "#4B6382", "#A4B5C4", "#CDD5DB", "#A68868", "#E3C39D"),
            Hs("#2B4469", "#162B52", "#0D1F45", "#071739"),
            H("#DDE3E8"), H("#A4B5C4"), H("#8296AB"), H("#4E6585"),
            H("#E3C39D"), H("#071739"), H("#E3C39D"),
            H("#4B6382"), H("#A4B5C4"), H("#0E2149"), Hs("#E3C39D", "#A68868", "#4B6382")),
    };

    public static Palette Current { get; private set; } = All[0];

    public static event Action<Palette>? Changed;

    public static Palette Find(string? id) => All.FirstOrDefault(p => p.Id == id) ?? All[0];

    /// <summary>Applies a palette to the app resources (live).</summary>
    public static void Apply(Palette p)
    {
        Current = p;
        if (Application.Current is not { } app) return;
        var r = app.Resources;
        var night = p.Background[3];

        void B(string key, Color c) => r[key] = new SolidColorBrush(c);

        r["T.Window"] = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.55, 1, RelativeUnit.Relative),
            GradientStops = new GradientStops
            {
                new(p.Background[0], 0), new(p.Background[1], 0.35), new(p.Background[2], 0.7), new(p.Background[3], 1),
            },
        };
        B("T.Bar", A(night, 0xB8));
        B("T.Panel", A(night, 0x8C));
        B("T.Section", A(p.Card, 0x66));
        B("T.Card", Mix(p.Card, night, 0.45));
        B("T.Chip", A(p.Border, 0x38));
        B("T.Dialog", Mix(p.Surface, p.Card, 0.25));
        B("T.DialogGlass", A(Mix(p.Surface, p.Card, 0.25), 0x80));
        B("T.Inset", A(Mix(night, Colors.Black, 0.35), 0xE6));
        B("T.Overlay", A(Mix(night, Colors.Black, 0.45), 0xF2));
        B("T.Divider", A(p.Text, 0x22));
        B("T.Border", A(p.Border, 0x66));
        B("T.Text", p.Text);
        B("T.TextSec", p.TextSec);
        B("T.TextTer", p.TextTer);
        B("T.TextOff", p.TextOff);
        B("T.Accent", p.Accent);
        B("T.OnAccent", p.OnAccent);
        B("T.AccentText", p.AccentText);
        B("T.AccentSoft", A(p.Accent, 0x2E));
        r["T.SkeletonA"] = Mix(p.Card, Colors.White, 0.06);
        r["T.SkeletonB"] = Mix(p.Card, night, 0.5);
        r["T.Logo1"] = p.Logo[0];
        r["T.Logo2"] = p.Logo[1];
        r["T.Logo3"] = p.Logo[2];
        r["T.HaloColor"] = A(p.Accent, 0xCC);
        r["T.HaloClear"] = A(p.Accent, 0x00);

        // Accent for Fluent controls (sliders, checkboxes, list selection, accent buttons…).
        r["SystemAccentColor"] = Mix(p.Accent, p.Card, 0.3);
        r["SystemAccentColorLight1"] = Mix(p.Accent, p.Card, 0.15);
        r["SystemAccentColorLight2"] = p.Accent;
        r["SystemAccentColorLight3"] = Mix(p.Accent, Colors.White, 0.4);
        r["SystemAccentColorDark1"] = Mix(p.Accent, night, 0.35);
        r["SystemAccentColorDark2"] = Mix(p.Accent, night, 0.6);
        r["SystemAccentColorDark3"] = Mix(p.Accent, night, 0.8);
        // Text on the accent («accent» button) readable with light accents like moon pink or sand.
        B("AccentButtonForeground", p.OnAccent);
        B("AccentButtonForegroundPointerOver", p.OnAccent);
        B("AccentButtonForegroundPressed", p.OnAccent);

        Changed?.Invoke(p);
    }
}
