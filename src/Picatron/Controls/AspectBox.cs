using Avalonia;
using Avalonia.Controls;

namespace Picatron.Controls;

/// <summary>
/// Contenedor que ocupa todo el ancho disponible y una altura = ancho × <see cref="Ratio"/>.
/// Permite que una tarjeta conserve su tamaño aunque su miniatura se libere de memoria.
/// </summary>
public class AspectBox : Decorator
{
    /// <summary>Alto / ancho.</summary>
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
