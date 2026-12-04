using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Picatron.ViewModels;

// Orden y agrupación de la galería (línea de tiempo por meses o por carpeta).
public partial class MainWindowViewModel
{
    public static readonly string[] SortNames =
    [
        "Fecha: recientes primero",
        "Fecha: antiguas primero",
        "Nombre",
        "Tamaño: más grandes primero",
        "Carpeta",
    ];

    private static readonly string[] SortKeys = ["date-desc", "date-asc", "name", "size-desc", "folder"];

    public string[] SortOptions => SortNames;

    [ObservableProperty] private int _sortIndex;
    [ObservableProperty] private bool _groupByMonth = true;

    /// <summary>Avisa a la vista de que cambió el orden o la agrupación (hay que recalcular el mosaico).</summary>
    public event Action? GalleryLayoutChanged;

    private void InitBrowsing()
    {
#pragma warning disable MVVMTK0034 // al arrancar no hay nada que reordenar: se asignan los campos directamente
        _sortIndex = Math.Max(0, Array.IndexOf(SortKeys, Settings.SortMode));
        _groupByMonth = Settings.GroupByMonth;
#pragma warning restore MVVMTK0034
    }

    partial void OnSortIndexChanged(int value)
    {
        Settings.SortMode = SortKeys[Math.Clamp(value, 0, SortKeys.Length - 1)];
        OnPropertyChanged(nameof(CanGroup));
        Images = new ObservableCollection<ImageItemViewModel>(Sorted(Images));
        GalleryLayoutChanged?.Invoke();
    }

    partial void OnGroupByMonthChanged(bool value)
    {
        Settings.GroupByMonth = value;
        GalleryLayoutChanged?.Invoke();
    }

    /// <summary>Agrupar tiene sentido al ordenar por fecha (meses) o por carpeta.</summary>
    public bool CanGroup => SortIndex is 0 or 1 or 4;

    private static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es-ES");

    /// <summary>Texto del encabezado de grupo de una imagen, o null si no se agrupa.</summary>
    public Func<object, string?>? GroupKey
    {
        get
        {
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
        var s = d.ToString("MMMM 'de' yyyy", Spanish);
        return char.ToUpper(s[0], Spanish) + s[1..];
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

    /// <summary>Orden natural: «foto 2» antes que «foto 10» (los números se comparan por su valor).</summary>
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
                int c = string.Compare(a, i, b, j, 1, Spanish, CompareOptions.IgnoreCase);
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

    /// <summary>Inserta en su sitio según el orden actual (búsqueda binaria).</summary>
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
