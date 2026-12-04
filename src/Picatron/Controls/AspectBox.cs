using Avalonia;
using Avalonia.Controls;

namespace Picatron.Controls;

/// <summary>
/// Container that takes the full available width and a height = width × <see cref="Ratio"/>.
/// Lets a card keep its size even when its thumbnail is released from memory.
/// </summary>
public class AspectBox : Decorator
{
    /// <summary>Height / width.</summary>
    public static readonly StyledProperty<double> RatioProperty =
        AvaloniaProperty.Register<AspectBox, double>(nameof(Ratio), 0.75);

    static AspectBox()
    {
        AffectsMeasure<AspectBox>(RatioProperty);
    }

    public double Ratio
    {
        get => GetValue(RatioProperty);
        set => SetValue(RatioProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (double.IsInfinity(availableSize.Width) || Ratio <= 0 || double.IsNaN(Ratio))
            return base.MeasureOverride(availableSize);
        var size = new Size(availableSize.Width, availableSize.Width * Ratio);
        Child?.Measure(size);
        return size;
    }
}
