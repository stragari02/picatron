using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Picatron.ViewModels;

// Text search and filters (media type, dates, size, shape). Combined with the folder and the catalog.
public partial class MainWindowViewModel
{
    public string[] MediaFilterOptions { get; } = [L.T("All media"), L.T("Images"), L.T("Videos")];
    public string[] SizeFilterOptions { get; } = [L.T("Any size"), L.T("Over 100 KB"), L.T("Over 1 MB"), L.T("Over 5 MB"), L.T("Under 100 KB")];
    public string[] ShapeFilterOptions { get; } = [L.T("Any shape"), L.T("Landscape"), L.T("Portrait"), L.T("Square"), L.T("Large (≥ 12 MP)"), L.T("Small (< 0.5 MP)")];

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private DateTime? _dateFrom;
    [ObservableProperty] private DateTime? _dateTo;
    [ObservableProperty] private int _mediaFilter;
    [ObservableProperty] private int _sizeFilter;
    [ObservableProperty] private int _shapeFilter;

    public bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(SearchText) || DateFrom is not null || DateTo is not null || MediaFilter != 0 || SizeFilter != 0 || ShapeFilter != 0;

    private DispatcherTimer? _searchDebounce;
    private string[] _searchTerms = [];

    partial void OnSearchTextChanged(string value)
    {
        // Waits until typing pauses for a moment before filtering.
        _searchDebounce ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _searchDebounce.Stop();
        _searchDebounce.Tick -= OnSearchTick;
        _searchDebounce.Tick += OnSearchTick;
        _searchDebounce.Start();
    }

    private void OnSearchTick(object? sender, EventArgs e)
    {
        _searchDebounce?.Stop();
        _searchTerms = SearchText.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        FiltersChanged();
    }

    partial void OnDateFromChanged(DateTime? value) => FiltersChanged();
    partial void OnDateToChanged(DateTime? value) => FiltersChanged();
    partial void OnMediaFilterChanged(int value) => FiltersChanged();
    partial void OnSizeFilterChanged(int value) => FiltersChanged();
    partial void OnShapeFilterChanged(int value) => FiltersChanged();

    private void FiltersChanged()
    {
        OnPropertyChanged(nameof(HasActiveFilters));
        ApplyFilter();
    }

    [RelayCommand]
    private void ClearFilters()
    {
        _searchTerms = [];
#pragma warning disable MVVMTK0034 // all are reset to zero and it filters only once
        _searchText = string.Empty; _dateFrom = null; _dateTo = null; _mediaFilter = 0; _sizeFilter = 0; _shapeFilter = 0;
#pragma warning restore MVVMTK0034
        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(DateFrom));
        OnPropertyChanged(nameof(DateTo));
        OnPropertyChanged(nameof(MediaFilter));
        OnPropertyChanged(nameof(SizeFilter));
        OnPropertyChanged(nameof(ShapeFilter));
        FiltersChanged();
    }

    /// <summary>Does it match the search and the filters? (folder and catalog are checked separately).</summary>
    private bool MatchesFilters(ImageItemViewModel i)
    {
        foreach (var term in _searchTerms)
            if (!i.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) &&
                !i.Folder.Contains(term, StringComparison.CurrentCultureIgnoreCase) &&
                !(i.Tags?.Any(t => t.Contains(term, StringComparison.CurrentCultureIgnoreCase)) ?? false))
                return false;

        if (DateFrom is { } from && i.Modified.Date < from.Date) return false;
        if (DateTo is { } to && i.Modified.Date > to.Date) return false;

        if (MediaFilter == 1 && i.IsVideo) return false;
        if (MediaFilter == 2 && !i.IsVideo) return false;

        switch (SizeFilter)
        {
            case 1 when i.Size <= 100 * 1024: return false;
            case 2 when i.Size <= 1024 * 1024: return false;
            case 3 when i.Size <= 5 * 1024 * 1024: return false;
            case 4 when i.Size >= 100 * 1024: return false;
        }

        if (ShapeFilter != 0)
        {
            // Without known dimensions, the thumbnail's aspect ratio is used.
            double ratio = i.PixelWidth > 0 ? (double)i.PixelHeight / i.PixelWidth : i.AspectRatio;
            long pixels = (long)Math.Max(0, i.PixelWidth) * Math.Max(0, i.PixelHeight);
            bool ok = ShapeFilter switch
            {
                1 => ratio < 0.9,
                2 => ratio > 1.1,
                3 => ratio is >= 0.9 and <= 1.1,
                4 => pixels >= 12_000_000,
                5 => pixels is > 0 and < 500_000,
                _ => true,
            };
            if (!ok) return false;
        }
        return true;
    }
}
