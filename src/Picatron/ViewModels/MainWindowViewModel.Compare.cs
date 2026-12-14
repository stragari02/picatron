using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Picatron.Services;

namespace Picatron.ViewModels;

// Comparing two folders: the gallery shows both, one group each, with the files the other folder
// also has (same name, identical content or visually the same image) highlighted.
public partial class MainWindowViewModel
{
    [ObservableProperty] private string? _compareFolderA;
    [ObservableProperty] private string? _compareFolderB;
    [ObservableProperty] private bool _compareSubfolders = true;
    [ObservableProperty] private bool _compareByContent = true;

    public bool IsCompareDialog => Dialog == DialogKind.Compare;

    [ObservableProperty] private bool _isCompareMode;
    [ObservableProperty] private string _compareSummary = string.Empty;

    /// <summary>Side (0 = A, 1 = B) of each image shown in compare mode.</summary>
    private Dictionary<ImageItemViewModel, int>? _compareSide;
    private string[] _compareHeaders = ["", ""];

    /// <summary>Opens the compare dialog with <paramref name="folder"/> (or the selected folder) as the first one.</summary>
    [RelayCommand]
    private void OpenCompare(FolderNodeViewModel? folder)
    {
        var a = folder?.Path ?? SelectedFolder?.Path ?? CompareFolderA;
        if (a is not null && CompareFolderB is { } b && SamePath(a, b)) (CompareFolderA, CompareFolderB) = (a, CompareFolderA);
        else CompareFolderA = a;
        DialogError = null;
        Dialog = DialogKind.Compare;
    }

    [RelayCommand]
    private async Task PickCompareA()
    {
        if (PickFolder is not null && await PickFolder(L.T("First folder to compare")) is { } f) CompareFolderA = f;
    }

    [RelayCommand]
    private async Task PickCompareB()
    {
        if (PickFolder is not null && await PickFolder(L.T("Second folder to compare")) is { } f) CompareFolderB = f;
    }

    [RelayCommand]
    private void SwapCompareFolders() => (CompareFolderA, CompareFolderB) = (CompareFolderB, CompareFolderA);

    /// <summary>Null if the two folders can be compared; otherwise why not.</summary>
    internal static string? CheckCompare(string? a, string? b, bool subfolders)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return L.T("Choose both folders.");
        if (!Directory.Exists(a) || !Directory.Exists(b)) return L.T("One of the folders doesn't exist.");
        if (SamePath(Path.GetFullPath(a), Path.GetFullPath(b))) return L.T("Choose two different folders.");
        if (subfolders && (FolderOperations.IsSameOrInside(a, b) || FolderOperations.IsSameOrInside(b, a)))
            return L.T("One folder is inside the other: turn off «Include subfolders» to compare them.");
        return null;
    }

    [RelayCommand]
    private async Task ConfirmCompare()
    {
        if (CheckCompare(CompareFolderA, CompareFolderB, CompareSubfolders) is { } problem)
        {
            DialogError = problem;
            return;
        }
        Dialog = DialogKind.None;
        var folders = new[] { Path.TrimEndingDirectorySeparator(CompareFolderA!), Path.TrimEndingDirectorySeparator(CompareFolderB!) };
        bool subfolders = CompareSubfolders, byContent = CompareByContent;

        await RunBusy(L.T("Comparing the folders…"), async () =>
        {
            var excluded = _excluded;
            var files = await Task.Run(() => folders.Select(f => ImageScanner.Scan(f, excluded)
                .Where(fi => subfolders || SamePath(fi.DirectoryName ?? string.Empty, f)).ToList()).ToArray());
            // Indexed images are reused (ratings, tags, cached fingerprints); the rest are shown just for the comparison.
            var sides = files.Select(list => list.Select(fi =>
            {
                if (_byPath.TryGetValue(fi.FullName, out var known)) return known;
                var item = new ImageItemViewModel(fi);
                ApplyNotes(item);
                return item;
            }).ToList()).ToArray();
            if (sides[0].Count + sides[1].Count == 0)
            {
                Status = L.T("Neither folder has images or videos.");
                return;
            }

            if (byContent)
            {
                var missing = sides.SelectMany(s => s).Where(i => !i.IsVideo && i.Hash == 0).Distinct().ToList();
                int done = 0;
                await Task.Run(() => Parallel.ForEach(missing, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2) }, item =>
                {
                    item.Hash = DuplicateFinder.Hash(item.Path);
                    int n = Interlocked.Increment(ref done);
                    if (n % 50 == 0) Dispatcher.UIThread.Post(() => Status = L.F($"Computing fingerprints: {n:N0} of {missing.Count:N0}…"));
                }));
                if (missing.Any(i => _byPath.ContainsKey(i.Path))) _indexDirty = true;
            }

            var byPath = sides.SelectMany(s => s).GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase)
                              .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            Status = L.T("Comparing the folders…");
            var matches = await Task.Run(() => FolderCompare.Compare(
                sides[0].Select(i => i.Path).ToList(), sides[1].Select(i => i.Path).ToList(),
                byContent, byContent ? p => byPath[p].Hash : null));

            ClearCompareMarks();
            if (IsDuplicatesMode) ExitDuplicates();
            _compareSide = new Dictionary<ImageItemViewModel, int>();
            for (int s = 0; s < 2; s++)
            {
                // By name, so files with the same name sit at the same place in both groups.
                sides[s].Sort((x, y) => Natural(x.Name, y.Name));
                foreach (var item in sides[s])
                {
                    item.CompareMatch = matches.GetValueOrDefault(item.Path);
                    _compareSide[item] = s;
                }
            }

            int dupA = sides[0].Count(i => i.IsCompareMatch), dupB = sides[1].Count(i => i.IsCompareMatch);
            for (int s = 0; s < 2; s++)
            {
                int dup = s == 0 ? dupA : dupB;
                _compareHeaders[s] = $"{(s == 0 ? "A" : "B")} · {folders[s]} · " +
                                     L.F($"{sides[s].Count:N0} files, {dup:N0} also in the other folder");
            }
            var all = sides.SelectMany(s => s).ToList();
            int byName = all.Count(i => i.CompareMatch.HasFlag(CompareMatch.Name));
            int identical = all.Count(i => i.CompareMatch.HasFlag(CompareMatch.Content));
            int similar = all.Count(i => i.CompareMatch.HasFlag(CompareMatch.Similar));
            CompareSummary = dupA + dupB == 0
                ? L.F($"A ({sides[0].Count:N0}) and B ({sides[1].Count:N0}) share no files.")
                : L.F($"Duplicated: {dupA:N0} of {sides[0].Count:N0} in A and {dupB:N0} of {sides[1].Count:N0} in B") +
                  (byContent ? L.F($" · same name {byName:N0} · identical {identical:N0} · similar {similar:N0}") : string.Empty);

            IsCompareMode = true;
            SetSelection([], null);
            Images = new ObservableCollection<ImageItemViewModel>(all);
            GalleryLayoutChanged?.Invoke();
            Status = CompareSummary;
        });
    }

    /// <summary>Group header in compare mode: which folder.</summary>
    private string? CompareGroupName(object o) =>
        _compareSide is not null && o is ImageItemViewModel i && _compareSide.TryGetValue(i, out var s) ? _compareHeaders[s] : null;

    /// <summary>Selects the duplicated files of one side (0 = A, 1 = B), e.g. to delete or move them.</summary>
    [RelayCommand]
    private void SelectCompareDuplicates(string side)
    {
        if (_compareSide is null) return;
        int s = side == "B" ? 1 : 0;
        var picked = Images.Where(i => i.IsCompareMatch && _compareSide.TryGetValue(i, out var x) && x == s).ToList();
        SetSelection(picked, picked.FirstOrDefault());
        Status = L.F($"{Count(picked.Count)} selected in folder {side}: the ones the other folder also has.");
    }

    [RelayCommand]
    private void ExitCompare()
    {
        LeaveCompareMode();
        ApplyFilter();
    }

    private void LeaveCompareMode()
    {
        if (!IsCompareMode) return;
        IsCompareMode = false;
        ClearCompareMarks();
        _compareSide = null;
        GalleryLayoutChanged?.Invoke();
    }

    private void ClearCompareMarks()
    {
        if (_compareSide is null) return;
        foreach (var item in _compareSide.Keys) item.CompareMatch = CompareMatch.None;
    }
}
