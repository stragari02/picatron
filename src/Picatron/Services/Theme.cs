using Avalonia;
using Avalonia.Media;

namespace Picatron.Services;

/// <summary>
/// Una paleta de la app (las mismas que des-telemetria). Solo se definen los colores base; superficies,
/// bordes y estados se derivan en <see cref="Theme"/> para que todos los temas sean coherentes.
/// Todas son oscuras: el texto claro sobre fondo oscuro deja ver bien las fotos.
/// </summary>
public sealed record Palette(
    string Id, string Name, string Description,
    Color[] Swatches,              // los colores de la imagen de inspiración, tal cual
    Color[] Background,            // 4 paradas del degradado de la ventana (resplandor → noche)
    Color Text, Color TextSec, Color TextTer, Color TextOff,
    Color Accent, Color OnAccent, Color AccentText,
    Color Card, Color Border, Color Surface,
    Color[] Logo)                  // 3 colores del logo (degradado)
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
/// Temas con cambio en vivo: las vistas usan los recursos «T.*» con DynamicResource; al cambiar de tema
/// se sustituyen esos recursos en la aplicación y todas las ventanas se repintan al instante.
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
        new Palette("luna", "Luna de Ciruela",
            "Rosa luna y lavanda sobre una noche violeta.",
            Hs("#F5D5E0", "#6667AB", "#7B337E", "#420D4B", "#210635"),
            Hs("#332558", "#2E0F4A", "#250839", "#210635"),
            H("#F5D5E0"), H("#CDB9D8"), H("#A08FBA"), H("#6E5F86"),
            H("#F5D5E0"), H("#210635"), H("#B9BAEB"),
            H("#420D4B"), H("#6667AB"), H("#2A0A3F"), Hs("#6667AB", "#7B337E", "#420D4B")),

        new Palette("fiordo", "Niebla de Fiordo",
            "Acero, pizarra y agua helada al amanecer.",
            Hs("#5B646B", "#ABAFB5", "#677E8A", "#2C4A52", "#122E34", "#0E1D21"),
            Hs("#22414A", "#183439", "#122A30", "#0E1D21"),
            H("#E6E9EC"), H("#B9BEC4"), H("#8796A0"), H("#566269"),
            H("#ABAFB5"), H("#0E1D21"), H("#A9C3CF"),
            H("#2C4A52"), H("#677E8A"), H("#13282D"), Hs("#ABAFB5", "#677E8A", "#2C4A52")),

        new Palette("ambar", "Brote de Ámbar",
            "Una hoja dorada sobre aguas profundas de jade.",
            Hs("#DAA112", "#809276", "#666E51", "#10383A", "#768886"),
            Hs("#1D5558", "#154245", "#10383A", "#0A2628"),
            H("#F1ECDA"), H("#C6D0BB"), H("#97A694"), H("#5F6F63"),
            H("#DAA112"), H("#10383A"), H("#EBC04A"),
            H("#2C5151"), H("#809276"), H("#0F3436"), Hs("#EBC04A", "#DAA112", "#666E51")),

        new Palette("grulla", "Grulla de Papel",
            "Grullas de papel bajo una luna de arena, en noche índigo.",
            Hs("#071739", "#4B6382", "#A4B5C4", "#CDD5DB", "#A68868", "#E3C39D"),
            Hs("#2B4469", "#162B52", "#0D1F45", "#071739"),
            H("#DDE3E8"), H("#A4B5C4"), H("#8296AB"), H("#4E6585"),
            H("#E3C39D"), H("#071739"), H("#E3C39D"),
            H("#4B6382"), H("#A4B5C4"), H("#0E2149"), Hs("#E3C39D", "#A68868", "#4B6382")),
    };

    public static Palette Current { get; private set; } = All[0];

    public static event Action<Palette>? Changed;

    public static Palette Find(string? id) => All.FirstOrDefault(p => p.Id == id) ?? All[0];

    /// <summary>Aplica una paleta a los recursos de la aplicación (en vivo).</summary>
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

        // Acento de los controles de Fluent (deslizadores, casillas, selección de listas, botones de acento…).
        r["SystemAccentColor"] = Mix(p.Accent, p.Card, 0.3);
        r["SystemAccentColorLight1"] = Mix(p.Accent, p.Card, 0.15);
        r["SystemAccentColorLight2"] = p.Accent;
        r["SystemAccentColorLight3"] = Mix(p.Accent, Colors.White, 0.4);
        r["SystemAccentColorDark1"] = Mix(p.Accent, night, 0.35);
        r["SystemAccentColorDark2"] = Mix(p.Accent, night, 0.6);
        r["SystemAccentColorDark3"] = Mix(p.Accent, night, 0.8);
        // Texto sobre el acento (botón «accent») legible con acentos claros como el rosa luna o el arena.
        B("AccentButtonForeground", p.OnAccent);
        B("AccentButtonForegroundPointerOver", p.OnAccent);
        B("AccentButtonForegroundPressed", p.OnAccent);

        Changed?.Invoke(p);
    }
}
