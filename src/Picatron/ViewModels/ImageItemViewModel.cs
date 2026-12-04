using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Picatron.Services;
using CachedImage = Picatron.Services.CachedImage;

namespace Picatron.ViewModels;

public partial class ImageItemViewModel : ObservableObject
{
    private CancellationTokenSource? _loadCts;
    private int _loadingWidth;

    public ImageItemViewModel(FileInfo file)
        : this(file.FullName, file.Length, file.LastWriteTime, 0, 0, 0) { }

    /// <summary>Desde el índice guardado: sin tocar el disco.</summary>
    public ImageItemViewModel(CachedImage c)
        : this(c.Path, c.Size, new DateTime(c.ModifiedTicks), c.Width, c.Height, c.Hash) { }

    private ImageItemViewModel(string path, long size, DateTime modified, int width, int height, ulong hash)
    {
        Path = path;
        Name = System.IO.Path.GetFileName(path);
        Folder = System.IO.Path.GetDirectoryName(path) ?? string.Empty;
        Modified = modified;
        Size = size;
        var ext = System.IO.Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        Format = ext == "JPEG" ? "JPG" : ext;
        PixelWidth = width;
        PixelHeight = height;
        Hash = hash;
        if (width > 0 && height > 0) AspectRatio = (double)height / width;
    }

    /// <summary>Ancho y alto visibles (ya orientados); 0 mientras no se conocen.</summary>
    public int PixelWidth { get; private set; }
    public int PixelHeight { get; private set; }

    /// <summary>Etiquetas del usuario (se guardan en la biblioteca).</summary>
    [ObservableProperty] private IReadOnlyList<string>? _tags;

    /// <summary>Valoración de 0 a 5 estrellas.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RatingText), nameof(HasRating))]
    private int _rating;

    public string RatingText => new('★', Rating);
    public bool HasRating => Rating > 0;

    /// <summary>Marcada como favorita.</summary>
    [ObservableProperty] private bool _isFavorite;

    /// <summary>Huella perceptual (dHash) para encontrar duplicados; 0 = sin calcular.</summary>
    public ulong Hash { get; set; }

    public void SetPixelSize(int width, int height)
    {
        PixelWidth = width;
        PixelHeight = height;
        if (width > 0 && height > 0 && Thumbnail is null) AspectRatio = (double)height / width;
        if (Dimensions is null && width > 0) Dimensions = $"{width} × {height} px";
    }

    public CachedImage ToCache() => new(Path, Size, Modified.Ticks, PixelWidth, PixelHeight, Hash);

    /// <summary>¿El archivo en disco sigue siendo el mismo que el indexado?</summary>
    public bool SameAs(FileInfo f) => f.Length == Size && f.LastWriteTime.Ticks == Modified.Ticks;

    public string Path { get; }
    public string Name { get; }
    public string Folder { get; }
    public DateTime Modified { get; }
    public long Size { get; }
    public string Format { get; }
    public bool IsVideo => ImageScanner.IsVideo(Path);

    public string SizeText => Size switch
    {
        >= 1024 * 1024 => $"{Size / 1048576.0:N1} MB",
        _ => $"{Size / 1024.0:N0} KB",
    };

    /// <summary>Imagen seleccionada en la galería (resaltada y mostrada en el panel de información).</summary>
    [ObservableProperty] private bool _isSelected;

    /// <summary>Dimensiones en píxeles, p. ej. "1920 × 1080". Se leen de la cabecera del archivo al pedirlas.</summary>
    [ObservableProperty] private string? _dimensions;

    public async Task EnsureDimensionsAsync()
    {
        if (Dimensions is not null) return;
        var size = await Task.Run(() => ThumbnailLoader.ReadSize(Path));
        Dimensions = size is { } s ? $"{s.Width} × {s.Height} px" : "Desconocidas";
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoading))]
    private Bitmap? _thumbnail;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoading))]
    private bool _failed;

    /// <summary>Alto / ancho de la imagen; se recuerda tras la primera carga.</summary>
    [ObservableProperty] private double _aspectRatio = 0.75;

    public bool IsLoading => Thumbnail is null && !Failed;

    /// <summary>
    /// Asegura una miniatura de unos <paramref name="width"/> px de ancho: la carga si no está en memoria
    /// y la vuelve a decodificar si la actual es demasiado pequeña (borrosa) o demasiado grande (desperdicia memoria).
    /// Llamar desde el hilo de la interfaz.
    /// </summary>
    public void EnsureThumbnail(int width)
    {
        if (Failed) return;
        if (_loadCts is not null && _loadingWidth == width) return;
        if (_loadCts is null && Thumbnail is { } current && Fits(current.PixelSize.Width, width)) return;
        StartLoad(width);
    }

    /// <summary>Ajusta el tamaño de la miniatura solo si ya está cargada o cargándose.</summary>
    public void ResizeThumbnail(int width)
    {
        if (Thumbnail is null && _loadCts is null) return;
        EnsureThumbnail(width);
    }

    private static bool Fits(int have, int want) => have >= want * 0.9 && have <= want * 1.6;

    private void StartLoad(int width)
    {
        _loadCts?.Cancel();
        var cts = _loadCts = new CancellationTokenSource();
        _loadingWidth = width;
        _ = LoadAsync(cts, width);
    }

    /// <summary>Libera la miniatura (y cancela su carga). Llamar desde el hilo de la interfaz.</summary>
    public void ReleaseThumbnail()
    {
        if (_loadCts is { } cts)
        {
            _loadCts = null;
            cts.Cancel();
        }
        if (Thumbnail is { } bmp)
        {
            Thumbnail = null;
            bmp.Dispose();
        }
    }

    private async Task LoadAsync(CancellationTokenSource cts, int width)
    {
        Bitmap? bmp;
        try
        {
            bmp = await ThumbnailLoader.LoadAsync(Path, width, cts.Token);
        }
        catch
        {
            // Quien la canceló ya quitó (o sustituyó) _loadCts, así que nadie más la usa.
            if (cts.IsCancellationRequested) { cts.Dispose(); return; }
            bmp = null;
        }

        Dispatcher.UIThread.Post(() =>
        {
            // Si se liberó mientras cargaba, descarta el resultado.
            if (_loadCts != cts)
            {
                bmp?.Dispose();
                cts.Dispose();
                return;
            }
            _loadCts = null;
            cts.Dispose();

            if (bmp is null)
            {
                if (Thumbnail is null) Failed = true; // si ya había una, se conserva
                return;
            }
            AspectRatio = (double)bmp.PixelSize.Height / bmp.PixelSize.Width;
            var previous = Thumbnail; // se muestra la anterior hasta tener la nueva, sin parpadeo
            Thumbnail = bmp;
            previous?.Dispose();
        });
    }
}
