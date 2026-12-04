using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Picatron.Controls;

/// <summary>
/// File entropy map: one bar per slice, from start to end. Height and color follow the entropy
/// (blue = regular data, red = compressed or encrypted). A yellow line marks where the image ends:
/// whatever lies to its right is not shown by any viewer.
/// </summary>
public class EntropyChart : Control
{
    public static readonly StyledProperty<double[]?> ValuesProperty =
        AvaloniaProperty.Register<EntropyChart, double[]?>(nameof(Values));

    /// <summary>End of the image as a fraction of the file (0–1), or null.</summary>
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
            // From blue (0) to red (8 bits/byte), through green.
            var color = Color.FromRgb((byte)(255 * Math.Clamp(2 * t - 1, 0, 1)), (byte)(200 * (1 - Math.Abs(2 * t - 1))), (byte)(255 * Math.Clamp(1 - 2 * t, 0, 1)));
            context.FillRectangle(new SolidColorBrush(color), new Rect(i * w, size.Height - h, Math.Max(1, w - 1), h));
        }
        var pen = new Pen(new SolidColorBrush(Color.Parse("#40FFFFFF")), 1, dashStyle: DashStyle.Dash);
        double y7 = size.Height - 4 - 7.0 / 8 * (size.Height - 4);
        context.DrawLine(pen, new Point(0, y7), new Point(size.Width, y7)); // reference: 7 bits/byte
        if (EndFraction is { } end and > 0 and < 1)
        {
            double x = end * size.Width;
            context.DrawLine(new Pen(new SolidColorBrush(Color.Parse("#F2C94C")), 2), new Point(x, 0), new Point(x, size.Height));
        }
    }
}
