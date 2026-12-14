using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Picatron.Controls;

/// <summary>
/// Virtualized mosaic gallery: computes the position of every image (with its known
/// aspect ratio) but only creates controls for those near the visible area, and reuses them while
/// scrolling. That way it can show tens of thousands of images with stable memory.
/// Optionally interleaves full-width group headers (month, folder).
/// </summary>
public class VirtualGallery : Panel
{
    public static readonly StyledProperty<IList?> ItemsProperty =
        AvaloniaProperty.Register<VirtualGallery, IList?>(nameof(Items));

    public static readonly StyledProperty<double> ColumnWidthProperty =
        AvaloniaProperty.Register<VirtualGallery, double>(nameof(ColumnWidth), 236);

    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<VirtualGallery, double>(nameof(Spacing), 14);

    public IList? Items { get => GetValue(ItemsProperty); set => SetValue(ItemsProperty, value); }
    public double ColumnWidth { get => GetValue(ColumnWidthProperty); set => SetValue(ColumnWidthProperty, value); }
    public double Spacing { get => GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    /// <summary>Template for each card.</summary>
    public IDataTemplate? ItemTemplate { get; set; }

    /// <summary>Text of the group an item belongs to; null = no headers.</summary>
    public Func<object, string?>? GroupSelector { get; set; }

    /// <summary>Height/width ratio of an item.</summary>
    public Func<object, double> AspectSelector { get; set; } = _ => 0.75;

    /// <summary>Called when a card is no longer near the view (to release its thumbnail).</summary>
    public Action<object>? ItemRecycled { get; set; }

    /// <summary>Called when an item gets a card (it's within a screen of the view).</summary>
    public Action<object, Control>? ItemRealized { get; set; }

    private const double HeaderHeight = 52;

    private record struct Entry(object? Item, string? Header, int Count, Rect Rect);

    private readonly List<Entry> _entries = new();
    private readonly Dictionary<object, int> _indexOf = new();
    private readonly Dictionary<object, Control> _realized = new();
    private readonly Dictionary<int, Control> _realizedHeaders = new();
    private readonly Stack<Control> _cardPool = new();
    private readonly Stack<GalleryHeader> _headerPool = new();
    private bool _layoutDirty = true;
    private double _layoutWidth = -1;
    private double _totalHeight;
    private Rect _viewport;
    private INotifyCollectionChanged? _subscribed;

    static VirtualGallery()
    {
        AffectsMeasure<VirtualGallery>(ColumnWidthProperty, SpacingProperty);
    }

    public VirtualGallery()
    {
        Focusable = true;
        // On receiving focus, Avalonia asks the ScrollViewer to "bring the control into view"; since the gallery is a
        // single huge control, that would take it to its beginning. The gallery already decides what to show.
        AddHandler(RequestBringIntoViewEvent, (_, e) =>
        {
            if (ReferenceEquals(e.TargetObject, this)) e.Handled = true;
        });
        EffectiveViewportChanged += (_, e) =>
        {
            var old = _viewport;
            _viewport = e.EffectiveViewport;
            // Only recompute what's visible if the view really moved.
            if (Math.Abs(old.Y - _viewport.Y) > 1 || Math.Abs(old.Height - _viewport.Height) > 1 || Math.Abs(old.Width - _viewport.Width) > 1)
                InvalidateMeasure();
        };
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ItemsProperty)
        {
            if (_subscribed is not null) _subscribed.CollectionChanged -= OnCollectionChanged;
            _subscribed = change.NewValue as INotifyCollectionChanged;
            if (_subscribed is not null) _subscribed.CollectionChanged += OnCollectionChanged;
            RecycleAll();
            InvalidateLayout();
        }
        else if (change.Property == ColumnWidthProperty || change.Property == SpacingProperty)
        {
            _layoutDirty = true;
        }
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action is NotifyCollectionChangedAction.Remove or NotifyCollectionChangedAction.Replace && e.OldItems is not null)
            foreach (var old in e.OldItems) Recycle(old);
        if (e.Action == NotifyCollectionChangedAction.Reset) RecycleAll();
        InvalidateLayout();
    }

    /// <summary>Recomputes the mosaic (e.g. when ratios, order or grouping change).</summary>
    public void InvalidateLayout()
    {
        _layoutDirty = true;
        foreach (var header in _realizedHeaders.Values) Hide(header);
        foreach (var kv in _realizedHeaders) _headerPool.Push((GalleryHeader)kv.Value);
        _realizedHeaders.Clear();
        InvalidateMeasure();
    }

    // ── Mosaic computation ──

    private (int Columns, double Width) Columns(double available)
    {
        int columns = Math.Max(1, (int)((available + Spacing) / (ColumnWidth + Spacing)));
        return (columns, (available - Spacing * (columns - 1)) / columns);
    }

    private void BuildLayout(double width)
    {
        _entries.Clear();
        _indexOf.Clear();
        _layoutWidth = width;
        _layoutDirty = false;
        var items = Items;
        if (items is null || items.Count == 0 || width <= 0) { _totalHeight = 0; return; }

        var (columns, cw) = Columns(width);
        var heights = new double[columns];
        string? currentGroup = null;
        int headerIndex = -1;

        for (int i = 0; i < items.Count; i++)
        {
            var item = items[i]!;
            if (GroupSelector is { } group)
            {
                var key = group(item);
                if (key != currentGroup || headerIndex < 0)
                {
                    double top = headerIndex < 0 ? 0 : heights.Max() + 8;
                    headerIndex = _entries.Count;
                    _entries.Add(new Entry(null, key ?? string.Empty, 0, new Rect(0, top, width, HeaderHeight)));
                    Array.Fill(heights, top + HeaderHeight);
                    currentGroup = key;
                }
                var h = _entries[headerIndex];
                _entries[headerIndex] = h with { Count = h.Count + 1 };
            }
            int col = 0;
            for (int c = 1; c < columns; c++) if (heights[c] < heights[col]) col = c;
            double height = cw * Math.Clamp(AspectSelector(item), 0.1, 10);
            _indexOf[item] = _entries.Count;
            _entries.Add(new Entry(item, null, 0, new Rect(col * (cw + Spacing), heights[col], cw, height)));
            heights[col] += height + Spacing;
        }
        _totalHeight = Math.Max(0, heights.Max() - Spacing);
    }

    // ── Measure and arrange ──

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = double.IsInfinity(availableSize.Width) ? ColumnWidth : availableSize.Width;
        if (_layoutDirty || Math.Abs(width - _layoutWidth) > 0.5) BuildLayout(width);
        Realize();
        foreach (var (item, control) in _realized)
            if (_indexOf.TryGetValue(item, out var i)) control.Measure(_entries[i].Rect.Size);
        foreach (var (i, header) in _realizedHeaders) header.Measure(_entries[i].Rect.Size);
        return new Size(width, _totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (item, control) in _realized)
            if (_indexOf.TryGetValue(item, out var i)) control.Arrange(_entries[i].Rect);
        foreach (var (i, header) in _realizedHeaders) header.Arrange(_entries[i].Rect);
        return finalSize;
    }

    /// <summary>Creates or reuses controls for whatever is less than one screen away from the view.</summary>
    private void Realize()
    {
        double margin = Math.Max(_viewport.Height, 400);
        double top = _viewport.Y - margin, bottom = _viewport.Bottom + margin;
        if (_viewport.Height <= 0) { top = 0; bottom = 2000; }

        var wanted = new HashSet<object>();
        var wantedHeaders = new HashSet<int>();
        for (int i = 0; i < _entries.Count; i++)
        {
            var r = _entries[i].Rect;
            if (r.Bottom < top || r.Y > bottom) continue;
            if (_entries[i].Item is { } item) wanted.Add(item);
            else wantedHeaders.Add(i);
        }

        foreach (var item in _realized.Keys.Where(k => !wanted.Contains(k)).ToList()) Recycle(item);
        foreach (var i in _realizedHeaders.Keys.Where(k => !wantedHeaders.Contains(k)).ToList())
        {
            var h = _realizedHeaders[i];
            Hide(h);
            _headerPool.Push((GalleryHeader)h);
            _realizedHeaders.Remove(i);
        }

        foreach (var item in wanted)
        {
            if (_realized.ContainsKey(item)) continue;
            var control = _cardPool.Count > 0 ? _cardPool.Pop() : CreateCard(item);
            if (control is null) continue;
            control.DataContext = item;
            control.IsVisible = true;
            _realized[item] = control;
            if (item is INotifyPropertyChanged npc) npc.PropertyChanged += OnItemChanged;
            // A reused card that lands where it already was gets no viewport change: say it's here now.
            ItemRealized?.Invoke(item, control);
        }
        foreach (var i in wantedHeaders)
        {
            if (_realizedHeaders.ContainsKey(i)) continue;
            var header = _headerPool.Count > 0 ? _headerPool.Pop() : CreateHeader();
            var e = _entries[i];
            header.Set(e.Header ?? string.Empty, e.Count);
            header.IsVisible = true;
            _realizedHeaders[i] = header;
        }
    }

    private Control? CreateCard(object item)
    {
        var control = ItemTemplate?.Build(item);
        if (control is null) return null;
        Children.Add(control);
        return control;
    }

    private GalleryHeader CreateHeader()
    {
        var header = new GalleryHeader();
        Children.Add(header);
        return header;
    }

    private static void Hide(Control c) => c.IsVisible = false;

    private void Recycle(object item)
    {
        if (!_realized.Remove(item, out var control)) return;
        if (item is INotifyPropertyChanged npc) npc.PropertyChanged -= OnItemChanged;
        control.IsVisible = false;
        control.DataContext = null;
        _cardPool.Push(control);
        ItemRecycled?.Invoke(item);
    }

    private void RecycleAll()
    {
        foreach (var item in _realized.Keys.ToList()) Recycle(item);
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        // When a thumbnail reveals the real aspect ratio, the mosaic is rearranged.
        if (e.PropertyName == "AspectRatio" && sender is not null && _indexOf.TryGetValue(sender, out var i)
            && Math.Abs(_entries[i].Rect.Height - _entries[i].Rect.Width * AspectSelector(sender)) > 1)
            InvalidateLayout();
    }

    // ── Navigation ──

    /// <summary>Scrolls the view so the item is visible.</summary>
    public void ScrollIntoView(object item)
    {
        if (_layoutDirty) BuildLayout(Bounds.Width > 0 ? Bounds.Width : _layoutWidth);
        if (!_indexOf.TryGetValue(item, out var i)) return;
        var rect = _entries[i].Rect;
        if (this.FindAncestorOfType<ScrollViewer>() is not { } sv) return;
        double y = sv.Offset.Y;
        if (rect.Y < y + 8) y = rect.Y - 8 - (GroupSelector is null ? 0 : HeaderHeight);
        else if (rect.Bottom > y + sv.Viewport.Height - 8) y = rect.Bottom - sv.Viewport.Height + 8;
        sv.Offset = new Vector(sv.Offset.X, Math.Max(0, y));
    }

    /// <summary>
    /// Items whose card touches an area (in this control's coordinates), in gallery order. Works from the layout,
    /// so cards far from the view, which don't exist as controls, count too (drag selection).
    /// </summary>
    public List<object> ItemsIn(Rect area)
    {
        if (_layoutDirty) BuildLayout(Bounds.Width > 0 ? Bounds.Width : _layoutWidth);
        var items = new List<object>();
        foreach (var e in _entries)
            if (e.Item is not null && e.Rect.Intersects(area)) items.Add(e.Item);
        return items;
    }

    /// <summary>Neighboring item in a direction (for moving with the arrow keys).</summary>
    public object? Neighbor(object item, int dx, int dy)
    {
        if (!_indexOf.TryGetValue(item, out var i)) return null;
        var from = _entries[i].Rect;
        var center = from.Center;
        object? best = null;
        double bestScore = double.MaxValue;
        foreach (var e in _entries)
        {
            if (e.Item is null || ReferenceEquals(e.Item, item)) continue;
            var c = e.Rect.Center;
            double ddx = c.X - center.X, ddy = c.Y - center.Y;
            // Only candidates in the requested direction.
            if (dx > 0 && ddx < 1 || dx < 0 && ddx > -1 || dy > 0 && ddy < 1 || dy < 0 && ddy > -1) continue;
            double along = dx != 0 ? Math.Abs(ddx) : Math.Abs(ddy);
            double across = dx != 0 ? Math.Abs(ddy) : Math.Abs(ddx);
            double score = along + across * 3;
            if (score < bestScore) { bestScore = score; best = e.Item; }
        }
        return best;
    }
}

/// <summary>
/// Gallery group header: large title, a counter in a pill and a theme-colored light line
/// that fades out to the right.
/// </summary>
internal sealed class GalleryHeader : Grid
{
    private readonly TextBlock _title;
    private readonly TextBlock _count;

    public GalleryHeader()
    {
        ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*");
        VerticalAlignment = VerticalAlignment.Bottom;
        Margin = new Thickness(2, 0, 0, 12);

        _title = new TextBlock { FontSize = 21, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };
        _title.Bind(TextBlock.ForegroundProperty, _title.GetResourceObservable("T.Text"));

        _count = new TextBlock { FontSize = 11.5, FontWeight = FontWeight.SemiBold };
        _count.Bind(TextBlock.ForegroundProperty, _count.GetResourceObservable("T.AccentText"));
        var pill = new Border
        {
            Child = _count, CornerRadius = new CornerRadius(10), Padding = new Thickness(9, 2),
            Margin = new Thickness(12, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center,
        };
        pill.Bind(Border.BackgroundProperty, pill.GetResourceObservable("T.AccentSoft"));
        SetColumn(pill, 1);

        var line = new Border
        {
            Height = 1.5, Margin = new Thickness(16, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            OpacityMask = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.FromArgb(160, 0, 0, 0), 0), new GradientStop(Colors.Transparent, 0.7) },
            },
        };
        line.Bind(Border.BackgroundProperty, line.GetResourceObservable("T.Accent"));
        SetColumn(line, 2);

        Children.Add(_title);
        Children.Add(pill);
        Children.Add(line);
    }

    public void Set(string title, int count)
    {
        _title.Text = title;
        _count.Text = count.ToString("N0");
    }
}