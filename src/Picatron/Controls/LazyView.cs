using Avalonia;
using Avalonia.Controls;

namespace Picatron.Controls;

/// <summary>
/// Container that creates its content (a view of type <see cref="ViewType"/>) the first time it becomes visible.
/// This way parts that are rarely opened at startup (dialogs, analysis…) don't delay the main window.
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

    /// <summary>The view already created, or null if it has never been shown yet.</summary>
    public T? Get<T>() where T : Control => Child as T;

    /// <summary>Creates the view now if it doesn't exist yet.</summary>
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
