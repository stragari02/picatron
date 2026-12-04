using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace Picatron.Controls;

/// <summary>
/// Date range with its own panel: first click = start, second click = end (swapped if earlier).
/// <see cref="From"/> and <see cref="To"/> are two-way bound; null = no limit.
/// </summary>
public partial class DateRangePicker : UserControl
{
    public static readonly StyledProperty<DateTime?> FromProperty =
        AvaloniaProperty.Register<DateRangePicker, DateTime?>(nameof(From), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<DateTime?> ToProperty =
        AvaloniaProperty.Register<DateRangePicker, DateTime?>(nameof(To), defaultBindingMode: BindingMode.TwoWay);

    public DateTime? From { get => GetValue(FromProperty); set => SetValue(FromProperty, value); }
    public DateTime? To { get => GetValue(ToProperty); set => SetValue(ToProperty, value); }

    private DateTime _month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
    private bool _waitingEnd;               // there's a start and the end is missing
    private readonly Button[] _days = new Button[42];

    public DateRangePicker()
    {
        AvaloniaXamlLoader.Load(this);
        var weekDays = this.FindControl<Avalonia.Controls.Primitives.UniformGrid>("WeekDays")!;
        foreach (var d in (L.Code == "es" ? new[] { "L", "M", "X", "J", "V", "S", "D" } : new[] { "M", "T", "W", "T", "F", "S", "S" }))
        {
            var label = new TextBlock
            {
                Text = d, Width = 38, TextAlignment = Avalonia.Media.TextAlignment.Center, FontSize = 11,
                FontWeight = Avalonia.Media.FontWeight.SemiBold,
            };
            label.Bind(TextBlock.ForegroundProperty, label.GetResourceObservable("T.TextTer"));
            weekDays.Children.Add(label);
        }
        var days = this.FindControl<Avalonia.Controls.Primitives.UniformGrid>("Days")!;
        for (int i = 0; i < 42; i++)
        {
            var b = new Button { Classes = { "day" } };
            b.Click += OnDayClick;
            _days[i] = b;
            days.Children.Add(b);
        }

        this.FindControl<Button>("PrevMonth")!.Click += (_, _) => ShowMonth(_month.AddMonths(-1));
        this.FindControl<Button>("NextMonth")!.Click += (_, _) => ShowMonth(_month.AddMonths(1));
        this.FindControl<Button>("PrevYear")!.Click += (_, _) => ShowMonth(_month.AddYears(-1));
        this.FindControl<Button>("NextYear")!.Click += (_, _) => ShowMonth(_month.AddYears(1));
        this.FindControl<Button>("ClearButton")!.Click += (_, _) => { SetRange(null, null); Close(); };
        foreach (var p in this.FindControl<WrapPanel>("Presets")!.Children.OfType<Button>())
            p.Click += OnPresetClick;

        // On open: shows the month of the chosen start (or the current one)
        Popup.Opened += (_, _) =>
        {
            _waitingEnd = false;
            var focus = From ?? To ?? DateTime.Today;
            ShowMonth(new DateTime(focus.Year, focus.Month, 1));
        };
        Refresh();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FromProperty || change.Property == ToProperty) Refresh();
    }

    private void OnDayClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: DateTime day }) return;
        if (!_waitingEnd)
        {
            SetRange(day, day);          // a single day while the end is missing
            _waitingEnd = true;
        }
        else
        {
            var start = From ?? day;
            SetRange(day < start ? day : start, day < start ? start : day);
            _waitingEnd = false;
            Close();
        }
        if (day.Month != _month.Month || day.Year != _month.Year) ShowMonth(new DateTime(day.Year, day.Month, 1));
        else Refresh();
    }

    private void OnPresetClick(object? sender, RoutedEventArgs e)
    {
        var t = DateTime.Today;
        var tag = (sender as Button)?.Tag as string;
        (DateTime, DateTime)? range = tag switch
        {
            "today" => (t, t),
            "7" => (t.AddDays(-6), t),
            "30" => (t.AddDays(-29), t),
            "month" => (new DateTime(t.Year, t.Month, 1), t),
            "year" => (new DateTime(t.Year, 1, 1), t),
            "lastyear" => (new DateTime(t.Year - 1, 1, 1), new DateTime(t.Year - 1, 12, 31)),
            _ => null,
        };
        if (range is not { } r) return;
        SetRange(r.Item1, r.Item2);
        _waitingEnd = false;
        Close();
    }

    private void SetRange(DateTime? from, DateTime? to)
    {
        From = from?.Date;
        To = to?.Date;
    }

    private Flyout Popup => (Flyout)this.FindControl<Button>("Trigger")!.Flyout!;

    private void Close() => Popup.Hide();

    private void ShowMonth(DateTime month)
    {
        _month = new DateTime(month.Year, month.Month, 1);
        Refresh();
    }

    private void Refresh()
    {
        // Toolbar button
        var trigger = this.FindControl<Button>("Trigger")!;
        var text = this.FindControl<TextBlock>("TriggerText")!;
        text.Text = (From, To) switch
        {
            (null, null) => L.T("Any date"),
            ({ } f, { } t) when f == t => Short(f),
            ({ } f, { } t) => $"{Short(f)} – {Short(t)}",
            ({ } f, null) => L.T("From ") + Short(f),
            (null, { } t) => L.T("Until ") + Short(t),
        };
        trigger.Classes.Set("active", From is not null || To is not null);

        // Month
        var title = L.Culture.DateTimeFormat.GetMonthName(_month.Month);
        this.FindControl<TextBlock>("MonthTitle")!.Text = char.ToUpper(title[0], L.Culture) + title[1..] + " " + _month.Year;
        int offset = ((int)_month.DayOfWeek + 6) % 7;     // Monday first
        var first = _month.AddDays(-offset);
        var today = DateTime.Today;
        for (int i = 0; i < 42; i++)
        {
            var d = first.AddDays(i);
            var b = _days[i];
            b.Content = d.Day.ToString(L.Culture);
            b.Tag = d;
            b.Classes.Set("out", d.Month != _month.Month);
            b.Classes.Set("today", d == today);
            b.Classes.Set("future", d > today && d.Month == _month.Month);
            bool start = From is { } f && d == f.Date;
            bool end = To is { } t && d == t.Date;
            b.Classes.Set("start", start);
            b.Classes.Set("end", end);
            b.Classes.Set("inrange", From is { } a && To is { } z && d > a.Date && d < z.Date);
        }

        string hint;
        if (_waitingEnd) hint = L.T("Pick the end day");
        else if (From is null && To is null) hint = L.T("Click a day for the start and another for the end");
        else hint = text.Text ?? string.Empty;
        this.FindControl<TextBlock>("Hint")!.Text = hint;
    }

    private static string Short(DateTime d) =>
        d.Year == DateTime.Today.Year ? d.ToString(L.T("MMM d"), L.Culture) : d.ToString(L.T("MMM d, yyyy"), L.Culture);
}
