using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using LibVLCSharp.Shared;
using Picatron.ViewModels;

namespace Picatron.Views;

// Reproductor de vídeo integrado en el visor (LibVLC).
public partial class MainWindow
{
    private LibVLC? _libVlc;
    private MediaPlayer? _player;
    private ImageItemViewModel? _playing;
    private bool _seekFromPlayer;
    private DispatcherTimer? _videoTimer;
    private bool _videoInit;

    private void InitVideo()
    {
        if (_videoInit) return;
        _videoInit = true;
        VideoSeek.PropertyChanged += (_, e) =>
        {
            // Solo cuando lo mueve el usuario (no cuando lo actualiza el temporizador).
            if (e.Property == Avalonia.Controls.Primitives.RangeBase.ValueProperty && !_seekFromPlayer && _player is { IsSeekable: true } p)
                p.Position = (float)(VideoSeek.Value / 1000);
        };
        VideoVolume.Value = Vm?.Settings.VideoVolume ?? 80;
        VideoVolume.PropertyChanged += (_, e) =>
        {
            if (e.Property != Avalonia.Controls.Primitives.RangeBase.ValueProperty) return;
            if (_player is { } p) p.Volume = (int)VideoVolume.Value;
            if (Vm is { } vm) vm.Settings.VideoVolume = (int)VideoVolume.Value;
            UpdateVolumeIcon();
        };
    }

    /// <summary>El visor cambió de elemento: si es un vídeo se reproduce, si no, se para.</summary>
    private void SyncVideo(ImageItemViewModel? selected)
    {
        bool isVideo = selected is { IsVideo: true };
        ViewerArea.IsVisible = !isVideo;
        VideoView.IsVisible = isVideo;
        VideoControls.IsVisible = isVideo;
        if (!isVideo) { StopVideo(); return; }
        if (ReferenceEquals(selected, _playing)) return;
        PlayVideo(selected!);
    }

    // async void a propósito (se lanza y no se espera); todo el cuerpo va dentro del try para que una excepción
    // nunca escape y cierre la aplicación.
    private async void PlayVideo(ImageItemViewModel item) // nosemgrep: async-void-no-handler
    {
        _playing = item;
        try
        {
            InitVideo();
            if (_libVlc is null)
            {
                // Normalmente ya está listo (se prepara al arrancar); si no, se espera sin congelar la ventana.
                if (!Services.VideoEngine.IsReady) VideoTime.Text = "Cargando…";
                _libVlc = await Services.VideoEngine.Get();
                if (_libVlc is null)
                {
                    if (Vm is { } v) v.Status = "No se pudo cargar el reproductor de vídeo (LibVLC).";
                    return;
                }
                if (!ReferenceEquals(_playing, item)) return;   // mientras tanto se pasó a otra imagen
                _player = new MediaPlayer(_libVlc);
                _player.EndReached += (_, _) => Dispatcher.UIThread.Post(() => VideoPlayIcon.Data = IconOf("I.Play"));
                _player.Playing += (_, _) => Dispatcher.UIThread.Post(() => VideoPlayIcon.Data = IconOf("I.Pause"));
                _player.Paused += (_, _) => Dispatcher.UIThread.Post(() => VideoPlayIcon.Data = IconOf("I.Play"));
                VideoView.MediaPlayer = _player;
            }
            if (Vm is { IsSlideshow: true } vm) vm.IsSlideshow = false; // un vídeo no se corta a los pocos segundos
            using var media = new Media(_libVlc, new Uri(item.Path));
            _player!.Volume = (int)VideoVolume.Value;
            _player.Play(media);
            _videoTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => UpdateVideoTime());
            _videoTimer.Start();
        }
        catch (Exception ex)
        {
            if (Vm is { } v) v.Status = $"No se pudo reproducir el vídeo: {ex.Message}";
        }
    }

    private void StopVideo()
    {
        _playing = null;
        _videoTimer?.Stop();
        // Stop bloquea mientras LibVLC libera el vídeo: fuera del hilo de la interfaz.
        if (_player is { } p) ThreadPool.QueueUserWorkItem(_ => p.Stop());
    }

    private void UpdateVideoTime()
    {
        if (_player is not { } p) return;
        long length = p.Length, time = p.Time;
        VideoTime.Text = Format(time);
        VideoLength.Text = Format(length);
        _seekFromPlayer = true;
        VideoSeek.Value = Math.Clamp(p.Position, 0, 1) * 1000;
        _seekFromPlayer = false;
    }

    private static string Format(long ms)
    {
        if (ms <= 0) return "0:00";
        var t = TimeSpan.FromMilliseconds(ms);
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }

    private void OnVideoPlayPause(object? sender, RoutedEventArgs e) => ToggleVideo();

    private void ToggleVideo()
    {
        if (_player is not { } p) return;
        if (p.State == VLCState.Ended && _playing is { } item) { _playing = null; PlayVideo(item); return; }
        p.Pause(); // alterna pausa y reproducción
    }

    private void OnVideoMute(object? sender, RoutedEventArgs e)
    {
        if (_player is not { } p) return;
        p.Mute = !p.Mute;
        UpdateVolumeIcon();
    }

    private void UpdateVolumeIcon() =>
        VideoVolumeIcon.Data = IconOf(_player is { Mute: true } || VideoVolume.Value < 1 ? "I.Mute" : "I.Volume");

    private static Geometry? IconOf(string key) => Services.Icons.Get(key);

    /// <summary>Teclas del visor cuando muestra un vídeo. Devuelve true si la tecla se usó.</summary>
    private bool HandleVideoKey(Avalonia.Input.Key key)
    {
        if (_playing is null || _player is not { } p) return false;
        switch (key)
        {
            case Avalonia.Input.Key.Space: ToggleVideo(); return true;
            case Avalonia.Input.Key.M: p.Mute = !p.Mute; UpdateVolumeIcon(); return true;
            case Avalonia.Input.Key.Up: VideoVolume.Value = Math.Min(100, VideoVolume.Value + 10); return true;
            case Avalonia.Input.Key.Down: VideoVolume.Value = Math.Max(0, VideoVolume.Value - 10); return true;
            default: return false;
        }
    }

    private void DisposeVideo()
    {
        _videoTimer?.Stop();
        var player = _player;
        var lib = _libVlc;
        _player = null;
        _libVlc = null;
        player?.Stop();
        player?.Dispose();
        lib?.Dispose();
    }
}
