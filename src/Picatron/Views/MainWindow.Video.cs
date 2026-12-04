using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using LibVLCSharp.Shared;
using Picatron.ViewModels;

namespace Picatron.Views;

// Video player built into the viewer (LibVLC).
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
            // Only when the user moves it (not when the timer updates it).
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

    /// <summary>The viewer changed item: if it's a video it plays, otherwise it stops.</summary>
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

    // async void on purpose (fire and forget); the whole body is inside the try so an exception
    // never escapes and closes the app.
    private async void PlayVideo(ImageItemViewModel item) // nosemgrep: async-void-no-handler
    {
        _playing = item;
        try
        {
            InitVideo();
            if (_libVlc is null)
            {
                // Usually it's already ready (prepared at startup); if not, wait without freezing the window.
                if (!Services.VideoEngine.IsReady) VideoTime.Text = L.T("Loading…");
                _libVlc = await Services.VideoEngine.Get();
                if (_libVlc is null)
                {
                    if (Vm is { } v) v.Status = L.T("Couldn't load the video player (LibVLC).");
                    return;
                }
                if (!ReferenceEquals(_playing, item)) return;   // meanwhile the user moved to another image
                _player = new MediaPlayer(_libVlc);
                _player.EndReached += (_, _) => Dispatcher.UIThread.Post(() => VideoPlayIcon.Data = IconOf("I.Play"));
                _player.Playing += (_, _) => Dispatcher.UIThread.Post(() => VideoPlayIcon.Data = IconOf("I.Pause"));
                _player.Paused += (_, _) => Dispatcher.UIThread.Post(() => VideoPlayIcon.Data = IconOf("I.Play"));
                VideoView.MediaPlayer = _player;
            }
            if (Vm is { IsSlideshow: true } vm) vm.IsSlideshow = false; // a video isn't cut off after a few seconds
            using var media = new Media(_libVlc, new Uri(item.Path));
            _player!.Volume = (int)VideoVolume.Value;
            _player.Play(media);
            _videoTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => UpdateVideoTime());
            _videoTimer.Start();
        }
        catch (Exception ex)
        {
            if (Vm is { } v) v.Status = L.F($"Couldn't play the video: {ex.Message}");
        }
    }

    private void StopVideo()
    {
        _playing = null;
        _videoTimer?.Stop();
        // Stop blocks while LibVLC releases the video: off the UI thread.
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
        p.Pause(); // toggles pause and play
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

    /// <summary>Viewer keys while showing a video. Returns true if the key was handled.</summary>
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
