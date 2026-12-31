using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Tbox.Core;
using Tbox.Desktop.Models;
using static Tbox.Desktop.Views.ShelfUi;

namespace Tbox.Desktop.Views;

internal sealed partial class ShelfView
{
    private Guid? _playItem;
    private bool _playRequested;
    private TimeSpan _position;
    private CancellationTokenSource? _playback;
    private ContentControl? _playBadge;
    private WriteableBitmap? _playSurface;
    private Image? _playImage;
    internal Task PlaybackFinished { get; private set; } = Task.CompletedTask;
    internal bool IsPlaying => _playback is not null;
    internal TimeSpan PlaybackPosition => _position;

    private void UpdatePlaybackBadge()
    {
        if (_playBadge is null) return;
        _playBadge.Content = IsPlaying
            ? Row(Glyph(IconKind.Pause, 13, Brushes.White), Label("暂停", 11, Brushes.White))
            : Row(Glyph(IconKind.Play, 13, Brushes.White), Label("播放", 11, Brushes.White));
    }

    private void TogglePlayback()
    {
        _playRequested = !_playRequested;
        if (!_playRequested) PausePlayback();
        else RefreshPlayback();
    }

    internal void RefreshPlayback()
    {
        if (!Active || _private || _display != Display.Cards || !_owner.IsActive || _owner.SettingsOpen || _owner.HasPanelDetail ||
            _owner.WindowState == WindowState.Minimized || Session.Current is not { CanConvert: true } item)
        {
            PausePlayback();
            return;
        }

        if (_playItem != item.Id)
        {
            _playItem = item.Id;
            _position = default;
            _playRequested = _controller.Settings.ShelfAutoPlay && !_controller.Platform.PrefersReducedMotion;
        }
        if (!_playRequested || IsPlaying || !_loaded.TryGetValue(item.Id, out var preview)) return;
        var image = _visible.FirstOrDefault(row => row.Item.Id == item.Id).Image;
        if (image is null) return;
        _playback = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        UpdatePlaybackBadge();
        var next = PlayAsync(item, preview, image, _playback);
        PlaybackFinished = PlaybackFinished.IsCompleted ? next : Task.WhenAll(PlaybackFinished, next);
    }

    private async Task PlayAsync(ShelfItem item, ShelfPreview preview, Image target, CancellationTokenSource source)
    {
        var token = source.Token;
        var original = preview.Picture.Bitmap.PixelSize;
        var size = ShelfMedia.Fit(original.Width, original.Height, 720);
        var start = _position;
        try
        {
            // Debounce arrow-key repeats and opening/closing a window.
            await Task.Delay(130, token);
            await Task.Run(() => ShelfPlayback.PlayAsync(item, size, start, PresentAsync, token), token);
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            if (Active && !_private) _owner.SetStatus("暂时无法播放预览。可在「视频转换」中打开素材。");
        }
        finally
        {
            if (_playback == source)
            {
                _playRequested = false;
                _playback = null;
                UpdatePlaybackBadge();
            }
            source.Dispose();
        }

        async Task PresentAsync(byte[] frame, TimeSpan position)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (token.IsCancellationRequested || _playback != source) return;
                _position = preview.Duration > TimeSpan.Zero
                    ? TimeSpan.FromTicks(position.Ticks % preview.Duration.Ticks) : position;
                _playImage = target;
                _playSurface ??= new WriteableBitmap(new PixelSize(size.Width, size.Height), new Vector(96, 96),
                    PixelFormat.Bgra8888, AlphaFormat.Premul);
                using (var pixels = _playSurface.Lock())
                {
                    var stride = size.Width * 4;
                    if (pixels.RowBytes == stride) Marshal.Copy(frame, 0, pixels.Address, frame.Length);
                    else for (var y = 0; y < size.Height; y++)
                        Marshal.Copy(frame, y * stride, pixels.Address + y * pixels.RowBytes, stride);
                }
                target.Source = _playSurface;
                target.InvalidateVisual();
            }, DispatcherPriority.Render, token);
        }
    }

    internal void PausePlayback()
    {
        _playback?.Cancel();
        _playback = null;
        UpdatePlaybackBadge();
    }

    private void ReleasePlayback()
    {
        PausePlayback();
        if (_playImage is not null) _playImage.Source = null;
        _playImage = null;
        _playSurface?.Dispose();
        _playSurface = null;
        _playBadge = null;
    }
}
