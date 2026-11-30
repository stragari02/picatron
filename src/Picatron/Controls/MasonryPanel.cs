using Avalonia;
using Avalonia.Controls;

namespace Picatron.Controls;

/// <summary>
/// Panel estilo Pinterest: reparte los hijos en columnas de ancho fijo,
/// colocando cada uno en la columna más corta.
/// </summary>
public class MasonryPanel : Panel
{
    public static readonly StyledProperty<double> ColumnWidthProperty =
        AvaloniaProperty.Register<MasonryPanel, double>(nameof(ColumnWidth), 240);

    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<MasonryPanel, double>(nameof(Spacing), 12);

    static MasonryPanel()
    {
        AffectsMeasure<MasonryPanel>(ColumnWidthProperty, SpacingProperty);
    }

    public double ColumnWidth
    {
        get => GetValue(ColumnWidthProperty);
        set => SetValue(ColumnWidthProperty, value);
    }

    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    private (int columns, double width) Layout(double available)
    {
        if (double.IsInfinity(available) || available <= 0) available = ColumnWidth;
        int columns = Math.Max(1, (int)((available + Spacing) / (ColumnWidth + Spacing)));
        double width = (available - Spacing * (columns - 1)) / columns;
        return (columns, width);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var (columns, width) = Layout(availableSize.Width);
        var heights = new double[columns];
        foreach (var child in Children)
        {
            child.Measure(new Size(width, double.PositiveInfinity));
            int col = Shortest(heights);
            heights[col] += child.DesiredSize.Height + Spacing;
        }
        double w = double.IsInfinity(availableSize.Width) ? columns * (width + Spacing) : availableSize.Width;
        return new Size(w, Math.Max(0, heights.Max() - Spacing));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var (columns, width) = Layout(finalSize.Width);
        var heights = new double[columns];
        foreach (var child in Children)
        {
            int col = Shortest(heights);
            // Si el ancho final difiere del medido, vuelve a medir para conservar la proporción.
            if (Math.Abs(child.DesiredSize.Width - width) > 0.5)
                child.Measure(new Size(width, double.PositiveInfinity));
            double h = child.DesiredSize.Height;
            child.Arrange(new Rect(col * (width + Spacing), heights[col], width, h));
            heights[col] += h + Spacing;
        }
        return finalSize;
    }

    private static int Shortest(double[] heights)
    {
        int best = 0;
        for (int i = 1; i < heights.Length; i++)
            if (heights[i] < heights[best]) best = i;
        return best;
    }
}
