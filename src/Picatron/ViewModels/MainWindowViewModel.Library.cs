using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Picatron.Services;

namespace Picatron.ViewModels;

// Ratings, favorites and tags.
public partial class MainWindowViewModel
{
    private readonly LibraryStore _library = LibraryStore.Load();

    /// <summary>Copies into the image the notes saved for its path.</summary>
    private void ApplyNotes(ImageItemViewModel item)
    {
        if (_library.Get(item.Path) is not { } n) return;
        item.Rating = n.Rating;
        item.IsFavorite = n.Favorite;
        item.Tags = n.Tags.Count > 0 ? n.Tags.ToList() : null;
    }

    private void StoreNotes(ImageItemViewModel item) =>
        _library.Set(item.Path, new ImageNotes { Rating = item.Rating, Favorite = item.IsFavorite, Tags = item.Tags?.ToList() ?? new() });

    /// <summary>What rating, favorite and tags act on: the selection or, if none, the current image.</summary>
    private List<ImageItemViewModel> Targets()
    {
        if (_selection.Count > 0) return GetSelectedItems();
        return Current is { } c ? [c] : [];
    }

    /// <summary>After changing notes: saves, updates catalogs and, if they filter by them, the gallery.</summary>
    private void NotesChanged(string message)
    {
        _library.Save();
        bool filtering = SelectedCatalog?.Key is { } k && (k.StartsWith("rating:") || k.StartsWith("tag:") || k == "favorites");
        RebuildCatalogs(reapplyFilter: filtering);
        OnPropertyChanged(nameof(CurrentTagsText));
        Status = message;
    }

    [RelayCommand]
    private void SetRating(string stars)
    {
        int value = int.Parse(stars);
        var targets = Targets();
        if (targets.Count == 0) return;
        // Clicking the same star a single image already has removes the rating.
        if (targets.Count == 1 && targets[0].Rating == value) value = 0;
        foreach (var t in targets) { t.Rating = value; StoreNotes(t); }
        NotesChanged(value == 0 ? L.F($"Rating removed from {Count(targets.Count)}.") : L.F($"{new string('★', value)} for {Count(targets.Count)}."));
    }

    [RelayCommand]
    private void ToggleFavorite()
    {
        var targets = Targets();
        if (targets.Count == 0) return;
        bool value = !targets.All(t => t.IsFavorite);
        foreach (var t in targets) { t.IsFavorite = value; StoreNotes(t); }
        NotesChanged(value ? L.F($"{Count(targets.Count)} marked as favorite.") : L.F($"{Count(targets.Count)} removed from favorites."));
    }

    [ObservableProperty] private string _newTag = string.Empty;

    public string CurrentTagsText => Current?.Tags is { Count: > 0 } t ? string.Join(", ", t) : L.T("No tags");

    [RelayCommand]
    private void AddTag()
    {
        var tags = NewTag.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var targets = Targets();
        if (tags.Length == 0 || targets.Count == 0) return;
        foreach (var t in targets)
        {
            var list = t.Tags?.ToList() ?? new List<string>();
            foreach (var tag in tags)
                if (!list.Contains(tag, StringComparer.CurrentCultureIgnoreCase)) list.Add(tag);
            t.Tags = list;
            StoreNotes(t);
        }
        NewTag = string.Empty;
        NotesChanged(L.F($"Tag(s) «{string.Join(", ", tags)}» added to {Count(targets.Count)}."));
    }

    [RelayCommand]
    private void RemoveTag(string tag)
    {
        var targets = Targets();
        foreach (var t in targets.Where(t => t.Tags is not null))
        {
            var list = t.Tags!.Where(x => !x.Equals(tag, StringComparison.CurrentCultureIgnoreCase)).ToList();
            t.Tags = list.Count > 0 ? list : null;
            StoreNotes(t);
        }
        NotesChanged(L.F($"Tag «{tag}» removed."));
    }

    /// <summary>On rename, move or delete: notes follow the image (or are removed).</summary>
    private void MoveNotes(ImageItemViewModel old, ImageItemViewModel? fresh)
    {
        // If the file disappeared its notes are kept: it may be a disconnected drive or a
        // move that will show up in a moment. A few extra lines in the JSON, nothing is lost.
        if (fresh is null) return;
        if (!old.Path.Equals(fresh.Path, StringComparison.OrdinalIgnoreCase)) _library.Move(old.Path, fresh.Path);
        ApplyNotes(fresh);
    }

    public IEnumerable<string> AllTags => _library.AllTags();
}
