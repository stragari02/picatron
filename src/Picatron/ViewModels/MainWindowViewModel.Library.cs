using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Picatron.Services;

namespace Picatron.ViewModels;

// Valoraciones, favoritas y etiquetas.
public partial class MainWindowViewModel
{
    private readonly LibraryStore _library = LibraryStore.Load();

    /// <summary>Copia en la imagen las notas guardadas para su ruta.</summary>
    private void ApplyNotes(ImageItemViewModel item)
    {
        if (_library.Get(item.Path) is not { } n) return;
        item.Rating = n.Rating;
        item.IsFavorite = n.Favorite;
        item.Tags = n.Tags.Count > 0 ? n.Tags.ToList() : null;
    }

    private void StoreNotes(ImageItemViewModel item) =>
        _library.Set(item.Path, new ImageNotes { Rating = item.Rating, Favorite = item.IsFavorite, Tags = item.Tags?.ToList() ?? new() });

    /// <summary>Sobre qué actúan valoración, favorito y etiquetas: la selección o, si no hay, la imagen actual.</summary>
    private List<ImageItemViewModel> Targets()
    {
        if (_selection.Count > 0) return GetSelectedItems();
        return Current is { } c ? [c] : [];
    }

    /// <summary>Tras cambiar notas: guarda, actualiza catálogos y, si filtran por ellas, la galería.</summary>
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
        // Pulsar la misma estrella que ya tiene una sola imagen quita la valoración.
        if (targets.Count == 1 && targets[0].Rating == value) value = 0;
        foreach (var t in targets) { t.Rating = value; StoreNotes(t); }
        NotesChanged(value == 0 ? $"Valoración quitada a {Count(targets.Count)}." : $"{new string('★', value)} para {Count(targets.Count)}.");
    }

    [RelayCommand]
    private void ToggleFavorite()
    {
        var targets = Targets();
        if (targets.Count == 0) return;
        bool value = !targets.All(t => t.IsFavorite);
        foreach (var t in targets) { t.IsFavorite = value; StoreNotes(t); }
        NotesChanged(value ? $"{Count(targets.Count)} marcada(s) como favorita(s)." : $"{Count(targets.Count)} quitada(s) de favoritas.");
    }

    [ObservableProperty] private string _newTag = string.Empty;

    public string CurrentTagsText => Current?.Tags is { Count: > 0 } t ? string.Join(", ", t) : "Sin etiquetas";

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
        NotesChanged($"Etiqueta(s) «{string.Join(", ", tags)}» añadida(s) a {Count(targets.Count)}.");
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
        NotesChanged($"Etiqueta «{tag}» quitada.");
    }

    /// <summary>Al renombrar, mover o borrar: las notas siguen a la imagen (o se eliminan).</summary>
    private void MoveNotes(ImageItemViewModel old, ImageItemViewModel? fresh)
    {
        // Si el archivo desapareció se conservan sus notas: puede ser una unidad desconectada o un
        // traslado que se verá en un momento. Sobran unas líneas en el JSON, no se pierde nada.
        if (fresh is null) return;
        if (!old.Path.Equals(fresh.Path, StringComparison.OrdinalIgnoreCase)) _library.Move(old.Path, fresh.Path);
        ApplyNotes(fresh);
    }

    public IEnumerable<string> AllTags => _library.AllTags();
}
