using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Picatron.Services;
using Picatron.Services.Analysis;
using SkiaSharp;

namespace Picatron.ViewModels;

// Duplicados, editor básico y mapa.
public partial class MainWindowViewModel
{
    // ── Duplicados ──

    [ObservableProperty] private bool _isDuplicatesMode;
    [ObservableProperty] private string _duplicatesSummary = string.Empty;
    private Dictionary<ImageItemViewModel, int>? _duplicateGroup;
    private List<List<ImageItemViewModel>> _duplicateGroups = new();

    [RelayCommand]
    private async Task FindDuplicates()
    {
        var scope = SelectionCount >= 2 ? GetSelectedItems() : Images.ToList();
        if (scope.Count < 2) { Status = "Hacen falta al menos 2 imágenes para buscar duplicados."; return; }
        if (scope.Count > 25_000) { Status = "Demasiadas imágenes: elige una carpeta o una selección más pequeña."; return; }

        await RunBusy($"Buscando duplicados entre {Count(scope.Count)}…", async () =>
        {
            var missing = scope.Where(i => i.Hash == 0).ToList();
            int done = 0;
            await Task.Run(() => Parallel.ForEach(missing, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2) }, item =>
            {
                item.Hash = DuplicateFinder.Hash(item.Path);
                int n = Interlocked.Increment(ref done);
                if (n % 50 == 0) Dispatcher.UIThread.Post(() => Status = $"Calculando huellas: {n:N0} de {missing.Count:N0}…");
            }));
            if (missing.Count > 0) _indexDirty = true;

            var groups = await Task.Run(() => DuplicateFinder.Group(scope, i => i.Hash));
            if (groups.Count == 0)
            {
                Status = $"No hay duplicados entre {Count(scope.Count)}.";
                return;
            }
            // En cada grupo, primero la "mejor" copia: más resolución, luego más peso.
            _duplicateGroups = groups
                .Select(g => g.OrderByDescending(i => (long)i.PixelWidth * i.PixelHeight).ThenByDescending(i => i.Size).ToList())
                .OrderByDescending(g => g.Count).ToList();
            _duplicateGroup = new Dictionary<ImageItemViewModel, int>();
            for (int i = 0; i < _duplicateGroups.Count; i++)
                foreach (var item in _duplicateGroups[i]) _duplicateGroup[item] = i;

            int copies = _duplicateGroups.Sum(g => g.Count - 1);
            long wasted = _duplicateGroups.Sum(g => g.Skip(1).Sum(i => i.Size));
            var groupsText = _duplicateGroups.Count == 1 ? "1 grupo" : $"{_duplicateGroups.Count:N0} grupos";
            var copiesText = copies == 1 ? "1 copia sobrante" : $"{copies:N0} copias sobrantes";
            DuplicatesSummary = $"{groupsText} de imágenes iguales o casi iguales · {copiesText} ({Bytes.Size(wasted)})";
            IsDuplicatesMode = true;
            SetSelection([], null);
            Images = new ObservableCollection<ImageItemViewModel>(_duplicateGroups.SelectMany(g => g));
            GalleryLayoutChanged?.Invoke();
            Status = DuplicatesSummary;
        });
    }

    /// <summary>Encabezado de grupo en modo duplicados.</summary>
    private string? DuplicateGroupName(object o)
    {
        if (_duplicateGroup is null || o is not ImageItemViewModel i || !_duplicateGroup.TryGetValue(i, out var g)) return null;
        bool identical = _duplicateGroups[g].Select(x => x.Hash).Distinct().Count() == 1;
        return $"Grupo {g + 1}" + (identical ? " · idénticas a la vista" : " · muy parecidas");
    }

    /// <summary>Selecciona todas las copias menos la mejor de cada grupo (para revisarlas o eliminarlas).</summary>
    [RelayCommand]
    private void SelectDuplicateCopies()
    {
        var visible = Images.ToHashSet();
        var copies = _duplicateGroups.SelectMany(g => g.Where(visible.Contains).Skip(1)).ToList();
        SetSelection(copies, copies.FirstOrDefault());
        Status = $"{Count(copies.Count)} seleccionada(s): todas menos la de mayor resolución de cada grupo. Revisa y pulsa Eliminar si quieres.";
    }

    [RelayCommand]
    private void ExitDuplicates()
    {
        IsDuplicatesMode = false;
        _duplicateGroup = null;
        _duplicateGroups = new();
        ApplyFilter();
        GalleryLayoutChanged?.Invoke();
    }

    // ── Editor ──

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditorOpen))]
    private ImageItemViewModel? _editorItem;

    public bool IsEditorOpen => EditorItem is not null;

    [ObservableProperty] private Bitmap? _editorPreview;
    [ObservableProperty] private double _editBrightness;
    [ObservableProperty] private double _editContrast;
    [ObservableProperty] private double _editSaturation;

    /// <summary>Recorte en fracciones de la imagen (0–1); null = sin recorte. Lo pone la vista al arrastrar.</summary>
    [ObservableProperty] private Rect? _editCrop;

    public string[] CropAspects { get; } = ["Recorte libre", "1:1 (cuadrado)", "4:3", "3:2", "16:9", "3:4 (vertical)", "9:16 (vertical)"];
    [ObservableProperty] private int _cropAspectIndex;

    /// <summary>Proporción ancho/alto exigida al recorte, o null si es libre.</summary>
    public double? CropAspect => CropAspectIndex switch
    {
        1 => 1, 2 => 4.0 / 3, 3 => 3.0 / 2, 4 => 16.0 / 9, 5 => 3.0 / 4, 6 => 9.0 / 16, _ => null,
    };

    private SKBitmap? _editorSource;
    private DispatcherTimer? _editorRender;

    private bool CanEdit() => SelectionCount == 1 && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task OpenEditor()
    {
        var item = FirstSelected();
        if (item is null) return;
        CloseEditor();
        EditBrightness = EditContrast = EditSaturation = 0;
        EditCrop = null;
        CropAspectIndex = 0;
        var source = await Task.Run(() => ThumbnailLoader.DecodeOriented(item.Path, maxSide: 1400));
        if (source is null) { Status = "No se pudo abrir la imagen para editarla."; return; }
        _editorSource = source;
        EditorItem = item;
        RenderEditorPreview();
    }

    partial void OnEditBrightnessChanged(double value) => ScheduleEditorRender();
    partial void OnEditContrastChanged(double value) => ScheduleEditorRender();
    partial void OnEditSaturationChanged(double value) => ScheduleEditorRender();

    private void ScheduleEditorRender()
    {
        if (_editorSource is null) return;
        _editorRender ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        _editorRender.Tick -= OnEditorRenderTick;
        _editorRender.Tick += OnEditorRenderTick;
        _editorRender.Stop();
        _editorRender.Start();
    }

    private void OnEditorRenderTick(object? sender, EventArgs e)
    {
        _editorRender?.Stop();
        RenderEditorPreview();
    }

    private EditSettings CurrentEdit(bool withCrop) => new(EditBrightness / 100, EditContrast / 100, EditSaturation / 100,
        withCrop && EditCrop is { } c ? new SKRect((float)c.X, (float)c.Y, (float)c.Right, (float)c.Bottom) : null);

    private void RenderEditorPreview()
    {
        if (_editorSource is null) return;
        var previous = EditorPreview;
        // La vista previa no aplica el recorte: se dibuja encima como un rectángulo.
        EditorPreview = ThumbnailLoader.ToAvalonia(ImageEditor.Apply(_editorSource, CurrentEdit(withCrop: false)));
        previous?.Dispose();
    }

    [RelayCommand]
    private void AutoAdjust()
    {
        if (_editorSource is null) return;
        var (b, c) = ImageEditor.Auto(_editorSource);
        EditBrightness = Math.Round(b * 100);
        EditContrast = Math.Round(c * 100);
    }

    [RelayCommand]
    private void ResetEdits()
    {
        EditBrightness = EditContrast = EditSaturation = 0;
        EditCrop = null;
    }

    [RelayCommand]
    private void ClearCrop() => EditCrop = null;

    [RelayCommand]
    private async Task SaveEdit()
    {
        if (EditorItem is not { } item) return;
        var settings = CurrentEdit(withCrop: true);
        CloseEditor();
        await RunBusy($"Guardando la copia editada de {item.Name}…", async () =>
        {
            var path = await Task.Run(() => ImageEditor.SaveCopy(item.Path, settings));
            AddNewFiles([path]);
            PushUndo($"editar {item.Name}", async () =>
            {
                var removed = await Task.Run(() => FileOperations.MoveToRecycleBin([path]));
                ApplyFileChanges(removed.Select(ItemByPath).Where(i => i is not null).Select(i => (i!, (string?)null)));
                return "Deshecho: copia editada enviada a la papelera.";
            });
            if (ItemByPath(path) is { } created && Images.Contains(created)) Select(created);
            Status = $"Guardada como «{Path.GetFileName(path)}». El original no cambió.";
        });
    }

    [RelayCommand]
    private void CloseEditor()
    {
        EditorItem = null;
        // Primero se quita de la pantalla y después se libera: liberar una imagen que aún se muestra falla.
        var preview = EditorPreview;
        EditorPreview = null;
        preview?.Dispose();
        _editorSource?.Dispose();
        _editorSource = null;
    }

    // ── Mapa ──

    [RelayCommand(CanExecute = nameof(CanAct))]
    private async Task ShowOnMap()
    {
        var items = GetSelectedItems().Take(50).ToList();
        var located = await Task.Run(() =>
        {
            foreach (var item in items)
            {
                var r = ImageInspector.Inspect(item.Path, devMode: false);
                if (r.Metadata.FirstOrDefault(m => m.Name == "Coordenadas (decimal)") is { } m) return (item, m.Value);
            }
            return default((ImageItemViewModel, string)?);
        });
        if (located is not { } found)
        {
            Status = items.Count == 1 ? "Esta imagen no tiene ubicación GPS." : "Ninguna de las imágenes seleccionadas tiene ubicación GPS.";
            return;
        }
        var parts = found.Item2.Split(',', StringSplitOptions.TrimEntries);
        var lat = parts[0];
        var lon = parts[1];
        // Lo abre el navegador predeterminado; las coordenadas viajan a OpenStreetMap porque lo pide el usuario.
        var url = $"https://www.openstreetmap.org/?mlat={lat}&mlon={lon}#map=16/{lat}/{lon}";
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            Status = $"Abriendo el mapa de «{found.Item1.Name}» ({lat}, {lon}).";
        }
        catch (Exception ex) { Status = $"No se pudo abrir el navegador: {ex.Message}"; }
    }
}
