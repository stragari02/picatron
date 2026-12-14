using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Picatron.ViewModels;

// Gallery order and grouping (timeline by month or by folder).
public partial class MainWindowViewModel
{
    public static readonly string[] SortNames =
    [
        L.T("Date: newest first"),
        L.T("Date: oldest first"),
        L.T("Name"),
        L.T("Size: largest first"),
        L.T("Folder"),
    ];

    private static readonly string[] SortKeys = ["date-desc", "date-asc", "name", "size-desc", "folder"];

    public string[] SortOptions => SortNames;

    [ObservableProperty] private int _sortIndex;
    [ObservableProperty] private bool _groupByMonth = true;

    /// <summary>Tells the view the order or grouping changed (the mosaic must be recomputed).</summary>
    public event Action? GalleryLayoutChanged;

    private void InitBrowsing()
    {
#pragma warning disable MVVMTK0034 // at startup there's nothing to reorder: the fields are assigned directly
        _sortIndex = Math.Max(0, Array.IndexOf(SortKeys, Settings.SortMode));
        _groupByMonth = Settings.GroupByMonth;
#pragma warning restore MVVMTK0034
    }

    partial void OnSortIndexChanged(int value)
    {
        Settings.SortMode = SortKeys[Math.Clamp(value, 0, SortKeys.Length - 1)];
        OnPropertyChanged(nameof(CanGroup));
        // Duplicates and folder comparison keep their own order (by group).
        if (!IsCompareMode && !IsDuplicatesMode) Images = new ObservableCollection<ImageItemViewModel>(Sorted(Images));
        GalleryLayoutChanged?.Invoke();
    }

    partial void OnGroupByMonthChanged(bool value)
    {
        Settings.GroupByMonth = value;
        GalleryLayoutChanged?.Invoke();
    }

    /// <summary>Grouping makes sense when sorting by date (months) or by folder.</summary>
    public bool CanGroup => SortIndex is 0 or 1 or 4;

    /// <summary>Group header text for an image, or null if not grouped.</summary>
    public Func<object, string?>? GroupKey
    {
        get
        {
            if (IsCompareMode) return CompareGroupName;
            if (IsDuplicatesMode) return DuplicateGroupName;
            if (!GroupByMonth) return null;
            return SortIndex switch
            {
                0 or 1 => o => MonthName(((ImageItemViewModel)o).Modified),
                4 => o => ((ImageItemViewModel)o).Folder,
                _ => null,
            };
        }
    }

    private static string MonthName(DateTime d)
    {
        var s = d.ToString(L.T("MMMM yyyy"), L.Culture);
        return char.ToUpper(s[0], L.Culture) + s[1..];
    }

    private int Compare(ImageItemViewModel a, ImageItemViewModel b)
    {
        int r = SortIndex switch
        {
            1 => a.Modified.CompareTo(b.Modified),
            2 => Natural(a.Name, b.Name),
            3 => b.Size.CompareTo(a.Size),
            4 => CompareFolderThenName(a, b),
            _ => b.Modified.CompareTo(a.Modified),
        };
        return r != 0 ? r : string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
    }

    private static int CompareFolderThenName(ImageItemViewModel a, ImageItemViewModel b)
    {
        int byFolder = string.Compare(a.Folder, b.Folder, StringComparison.OrdinalIgnoreCase);
        return byFolder != 0 ? byFolder : Natural(a.Name, b.Name);
    }

    /// <summary>Natural order: «photo 2» before «photo 10» (numbers are compared by value).</summary>
    internal static int Natural(string a, string b)
    {
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                var na = a.AsSpan(si, i - si).TrimStart('0');
                var nb = b.AsSpan(sj, j - sj).TrimStart('0');
                if (na.Length != nb.Length) return na.Length.CompareTo(nb.Length);
                int c = na.SequenceCompareTo(nb);
                if (c != 0) return c;
            }
            else
            {
                int c = string.Compare(a, i, b, j, 1, L.Culture, CompareOptions.IgnoreCase);
                if (c != 0) return c;
                i++; j++;
            }
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }

    private List<ImageItemViewModel> Sorted(IEnumerable<ImageItemViewModel> items)
    {
        var list = items.ToList();
        list.Sort(Compare);
        return list;
    }

    /// <summary>Inserts in place according to the current order (binary search).</summary>
    private void InsertSorted(ImageItemViewModel item)
    {
        int lo = 0, hi = Images.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (Compare(Images[mid], item) <= 0) lo = mid + 1;
            else hi = mid;
        }
        Images.Insert(lo, item);
    }
}
