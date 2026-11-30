using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Picatron.Controls;

/// <summary>
/// Mapa de entropía del archivo: una barra por tramo, de principio a fin. Alto y color según la entropía
/// (azul = datos regulares, rojo = comprimido o cifrado). Una línea amarilla marca dónde termina la imagen:
/// lo que queda a su derecha no lo muestra ningún visor.
/// </summary>
public class EntropyChart : Control
{
    public static readonly StyledProperty<double[]?> ValuesProperty =
        AvaloniaProperty.Register<EntropyChart, double[]?>(nameof(Values));

    /// <summary>Fin de la imagen como fracción del archivo (0–1), o null.</summary>
    public static readonly StyledProperty<double?> EndFractionProperty =
        AvaloniaProperty.Register<EntropyChart, double?>(nameof(EndFraction));

    public double[]? Values { get => GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public double? EndFraction { get => GetValue(EndFractionProperty); set => SetValue(EndFractionProperty, value); }

    static EntropyChart()
    {
        AffectsRender<EntropyChart>(ValuesProperty, EndFractionProperty);
    }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        context.FillRectangle(new SolidColorBrush(Color.Parse("#101114")), new Rect(size));
        if (Values is not { Length: > 0 } values) return;
        double w = size.Width / values.Length;
        for (int i = 0; i < values.Length; i++)
        {
            double t = Math.Clamp(values[i] / 8, 0, 1);
            double h = Math.Max(1, t * (size.Height - 4));
            // De azul (0) a rojo (8 bits/byte), pasando por verde.
            var color = Color.FromRgb((byte)(255 * Math.Clamp(2 * t - 1, 0, 1)), (byte)(200 * (1 - Math.Abs(2 * t - 1))), (byte)(255 * Math.Clamp(1 - 2 * t, 0, 1)));
            context.FillRectangle(new SolidColorBrush(color), new Rect(i * w, size.Height - h, Math.Max(1, w - 1), h));
        }
        var pen = new Pen(new SolidColorBrush(Color.Parse("#40FFFFFF")), 1, dashStyle: DashStyle.Dash);
        double y7 = size.Height - 4 - 7.0 / 8 * (size.Height - 4);
        context.DrawLine(pen, new Point(0, y7), new Point(size.Width, y7)); // referencia: 7 bits/byte
        if (EndFraction is { } end and > 0 and < 1)
        {
            double x = end * size.Width;
            context.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#F2C94C")), 2), new Point(x, 0), new Point(x, size.Height));
        }
    }
}
