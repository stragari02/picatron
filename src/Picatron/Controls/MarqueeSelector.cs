using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Picatron.Controls;

/// <summary>
/// Drag selection like Windows Explorer: press on an empty spot of a scrollable list of cards and drag; a translucent
/// rectangle follows the pointer and every card it touches is selected. Ctrl toggles the cards touched against the
/// selection there was before, Shift adds them to it. The list scrolls by itself when the pointer goes past its top or
/// bottom edge. A plain click on an empty spot clears the selection.
/// </summary>
public sealed class MarqueeSelector
{
    private const double StartDistance = 5;
    private const double AutoScrollStep = 24;

    private readonly ScrollViewer _scroller;
    private readonly Visual _content;
    private readonly Canvas _overlay;
    private readonly Border _rectangle;
    private readonly Func<Rect, IReadOnlyList<object>> _itemsIn;
    private readonly Action<IReadOnlyList<object>, KeyModifiers> _select;
    private readonly DispatcherTimer _autoScroll;

    private Point? _anchor;          // in content coordinates (they don't change when scrolling)
    private Point _pointer;          // last pointer position, in scroller coordinates
    private IPointer? _captured;
    private KeyModifiers _modifiers;
    private bool _dragging;
    private int _lastHash;

    /// <param name="scroller">The scrollable area; presses anywhere on it (except on cards and scroll bars) start a selection.</param>
    /// <param name="content">The control that holds the cards; areas are given in its coordinates.</param>
    /// <param name="overlay">A canvas laid over the scroller, not hit-testable, where the rectangle is drawn.</param>
    /// <param name="itemsIn">The items whose cards touch an area.</param>
    /// <param name="select">Applies the selection: the items touched and the modifiers held when the drag started.</param>
    public MarqueeSelector(ScrollViewer scroller, Visual content, Canvas overlay,
        Func<Rect, IReadOnlyList<object>> itemsIn, Action<IReadOnlyList<object>, KeyModifiers> select)
    {
        _scroller = scroller;
        _content = content;
        _overlay = overlay;
        _itemsIn = itemsIn;
        _select = select;
        // Accent outline with a faint accent fill, like Explorer's selection rectangle.
        var fill = new Border { Opacity = 0.18 };
        fill.Bind(Border.BackgroundProperty, fill.GetResourceObservable("T.Accent"));
        _rectangle = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Child = fill, IsVisible = false, IsHitTestVisible = false };
        _rectangle.Bind(Border.BorderBrushProperty, _rectangle.GetResourceObservable("T.Accent"));
        overlay.Children.Add(_rectangle);
        overlay.ClipToBounds = true;
        overlay.IsHitTestVisible = false;
        _autoScroll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
        _autoScroll.Tick += (_, _) => AutoScroll();

        scroller.AddHandler(InputElement.PointerPressedEvent, OnPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        scroller.AddHandler(InputElement.PointerMovedEvent, OnMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        scroller.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        scroller.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => End(apply: false), RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>A press on an empty spot: the selection there was before is the base for Ctrl and Shift.</summary>
    public event Action? Started;

    /// <summary>True while a rectangle is being dragged.</summary>
    public bool IsSelecting => _dragging;

    /// <summary>Does the press land on an empty spot, not on a card, a button or a scroll bar?</summary>
    private bool IsEmptySpot(object? source)
    {
        for (var v = source as Visual; v is not null && v != _scroller; v = v.GetVisualParent())
        {
            if (v is ScrollBar or Button or TextBox) return false;
            // A card: something whose data isn't the list's own (an image, a result…).
            if (v != _content && v is StyledElement { DataContext: { } dc } && !ReferenceEquals(dc, _scroller.DataContext)) return false;
        }
        return true;
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(_scroller);
        if (!point.Properties.IsLeftButtonPressed || e.ClickCount > 1 || !IsEmptySpot(e.Source)) return;
        _anchor = e.GetPosition(_content);
        _pointer = point.Position;
        _modifiers = e.KeyModifiers;
        _dragging = false;
        _lastHash = 0;
        _captured = e.Pointer;
        e.Pointer.Capture(_scroller);
        Started?.Invoke();
        e.Handled = true;
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_anchor is not { } anchor) return;
        _pointer = e.GetPosition(_scroller);
        var now = e.GetPosition(_content);
        if (!_dragging)
        {
            if (Math.Abs(now.X - anchor.X) + Math.Abs(now.Y - anchor.Y) < StartDistance) return;
            _dragging = true;
            _rectangle.IsVisible = true;
            _autoScroll.Start();
        }
        Update();
        e.Handled = true;
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_anchor is null) return;
        bool wasClick = !_dragging;
        var modifiers = _modifiers;
        End(apply: true);
        // A plain click on an empty spot unselects everything, as in Explorer.
        if (wasClick && (modifiers & (KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Meta)) == 0) _select([], KeyModifiers.None);
        e.Handled = true;
    }

    private void End(bool apply)
    {
        if (_anchor is null) return;
        _anchor = null;
        _dragging = false;
        _rectangle.IsVisible = false;
        _autoScroll.Stop();
        var p = _captured;
        _captured = null;
        if (p?.Captured == _scroller) p.Capture(null);
    }

    /// <summary>Redraws the rectangle and selects what it touches.</summary>
    private void Update()
    {
        if (_anchor is not { } anchor) return;
        if (_scroller.TranslatePoint(_pointer, _content) is not { } now) return;
        var area = new Rect(anchor, now).Normalize();

        if (_content.TranslatePoint(area.TopLeft, _overlay) is { } tl)
        {
            Canvas.SetLeft(_rectangle, tl.X);
            Canvas.SetTop(_rectangle, tl.Y);
            _rectangle.Width = area.Width;
            _rectangle.Height = area.Height;
        }

        var items = _itemsIn(area);
        // Only when what's touched changes (moving inside the same cards does nothing).
        var hash = new HashCode();
        hash.Add(items.Count);
        foreach (var i in items) hash.Add(i);
        int h = hash.ToHashCode();
        if (h == _lastHash) return;
        _lastHash = h;
        _select(items, _modifiers);
    }

    /// <summary>With the pointer past the top or bottom edge the list scrolls, faster the further away it is.</summary>
    private void AutoScroll()
    {
        if (!_dragging) return;
        double height = _scroller.Viewport.Height, dy = 0;
        if (_pointer.Y < 0) dy = -Math.Min(AutoScrollStep * 3, AutoScrollStep + -_pointer.Y / 2);
        else if (_pointer.Y > height) dy = Math.Min(AutoScrollStep * 3, AutoScrollStep + (_pointer.Y - height) / 2);
        if (dy == 0) return;
        double max = Math.Max(0, _scroller.Extent.Height - height);
        var y = Math.Clamp(_scroller.Offset.Y + dy, 0, max);
        if (Math.Abs(y - _scroller.Offset.Y) < 0.5) return;
        _scroller.Offset = new Vector(_scroller.Offset.X, y);
        Dispatcher.UIThread.Post(Update, DispatcherPriority.Render); // after the content has moved
    }
}
