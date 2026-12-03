using Avalonia;
using Avalonia.Controls;

namespace Picatron.Controls;

/// <summary>
/// Contenedor que crea su contenido (una vista de tipo <see cref="ViewType"/>) la primera vez que se hace visible.
/// Así las partes que casi nunca se abren al arrancar (diálogos, análisis…) no retrasan la ventana principal.
/// </summary>
public sealed class LazyView : Decorator
{
    public static readonly StyledProperty<Type?> ViewTypeProperty =
        AvaloniaProperty.Register<LazyView, Type?>(nameof(ViewType));

    public Type? ViewType
    {
        get => GetValue(ViewTypeProperty);
        set => SetValue(ViewTypeProperty, value);
    }

    /// <summary>La vista ya creada, o null si todavía no se ha mostrado nunca.</summary>
    public T? Get<T>() where T : Control => Child as T;

    /// <summary>Crea la vista ahora si aún no existe.</summary>
    public T Ensure<T>() where T : Control
    {
        if (Child is null && ViewType is { } type) Child = (Control)Activator.CreateInstance(type)!;
        return (T)Child!;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsVisibleProperty && IsVisible && Child is null && ViewType is { } type)
            Child = (Control)Activator.CreateInstance(type)!;
    }
}
