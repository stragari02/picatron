using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Picatron.Controls;

/// <summary>Estrella encendida si la valoración llega al número de la estrella (ConverterParameter).</summary>
public class StarBrushConverter : IValueConverter
{
    private static readonly IBrush On = Brush.Parse("#F2C94C");
    private static readonly IBrush Off = Brush.Parse("#4A4E58");

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int rating && int.TryParse(parameter?.ToString(), out var star) && rating >= star ? On : Off;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Corazón rojo si es favorita, gris si no.</summary>
public class FavoriteBrushConverter : IValueConverter
{
    private static readonly IBrush On = Brush.Parse("#FF5C7A");
    private static readonly IBrush Off = Brush.Parse("#6A6E78");

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is true ? On : Off;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
