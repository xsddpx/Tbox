using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Tbox.Core;
using Tbox.Desktop.Models;
using Tbox.Desktop.Platform;

namespace Tbox.Desktop.Views;

internal sealed class LongCaptureSession
{
    private readonly DesktopController _controller;
    private readonly DesktopPlacement _region;
    private readonly Action _closed;
    private readonly Action? _restoreForeground;
    private readonly CancellationTokenSource _stop = new();
    private readonly Window _border;
    private readonly Window _toolbar;
    private readonly Window _preview;
    private readonly LongPreview _surface = new();
    private readonly TextBlock _size = Ui.ToolbarLabel("…");
    private readonly TextBlock _progress = new() { Text = "向下滚动开始拼接", FontSize = 11, FontWeight = FontWeight.SemiBold,
        Foreground = Brush.Parse(DesignTokens.TaskSecondaryText), Margin = new Thickness(4, 8, 4, 2) };
    private int _frames;
    private readonly List<Button> _actions = [];
    private Task _loop = Task.CompletedTask;
    private LongCaptureBuffer? _buffer;
    private Picture? _previewPicture;
    private PixelSize _previewLimit;
    private bool _finished;

    public LongCaptureSession(DesktopController controller, DesktopPlacement region, Action closed, Action? restoreForeground = null)
    {
        _controller = controller; _region = region; _closed = closed; _restoreForeground = restoreForeground;
        // Yellow selection; the area is fixed once scrolling starts, so no resize handles.
        _border = Floating("Tbox 长截图区域", new SelectionOutline(Ui.LongYellow, handles: false));
        _border.Background = Brushes.Transparent; _border.ShowActivated = false;
        // Size | pin, full-screen preview, save, copy | cancel (spec ⑤).
        var bar = Ui.Toolbar([_size],
            [Action(IconKind.Pin, $"贴图 · {ShortcutLabels.Command}T", CaptureAction.Pin), Action(IconKind.FullScreen, "全屏预览", null),
             Action(IconKind.Save, $"保存 · {ShortcutLabels.Command}S", CaptureAction.Save), Action(IconKind.Copy, $"复制 · {ShortcutLabels.Command}C / Enter", CaptureAction.Copy)],
            [AnnotationToolbar.IconButton(IconKind.Close, "取消 · Esc", Stop)]);
        // The window is measured before the first frame. Reserve space for the final
        // dimensions so longer numbers never push Copy or Cancel outside the window.
        _size.Width = 88; _size.Margin = new Thickness(2, 0);
        _size.TextAlignment = TextAlignment.Center; _size.TextTrimming = TextTrimming.CharacterEllipsis;
        bar.Measure(Size.Infinity);
        _toolbar = Floating("Tbox 长截图工具条", bar);
        _toolbar.Width = bar.DesiredSize.Width; _toolbar.Height = bar.DesiredSize.Height;
        _toolbar.KeyDown += (_, e) =>
        {
            var command = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
            if (e.Key == Key.Escape) Stop();
            else if (e.Key == Key.Enter || command && e.Key == Key.C) _controller.Run(() => FinishAsync(CaptureAction.Copy));
            else if (command && e.Key == Key.S) _controller.Run(() => FinishAsync(CaptureAction.Save));
            else if (command && e.Key == Key.T) _controller.Run(() => FinishAsync(CaptureAction.Pin));
            else return;
            e.Handled = true;
        };
        var frame = new Border { CornerRadius = new CornerRadius(6), Background = Brush.Parse(DesignTokens.MediaCanvas), ClipToBounds = true, Child = _surface };
        var preview = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), Children = { frame, _progress } };
        Grid.SetRow(_progress, 1);
        _preview = Floating("Tbox 长截图实时预览", new Border
        {
            Background = Ui.ToolbarBackground, BorderBrush = Ui.ToolbarBorder, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(DesignTokens.TaskRadius), Padding = new Thickness(6), Child = preview
        });
        _preview.Width = 180; _preview.Height = 360; _preview.ShowActivated = false;
        _border.Closed += (_, _) => Stop();
        _toolbar.Closed += (_, _) => Stop();
        _preview.Closed += (_, _) => Stop();
    }

    public void Start()
    {
        var platform = _controller.Platform;
        platform.PrepareFloatingWindow(_border);
        _border.Show();
        var borderHandle = _border.TryGetPlatformHandle()!.Handle;
        var scale = platform.DesktopUnitsPerDip(borderHandle); var margin = 4 * scale;
        platform.PrepareCaptureOverlay(borderHandle, true);
        platform.PlaceWindow(borderHandle, new DesktopPlacement(_region.Left - margin, _region.Top - margin,
            _region.Width + margin * 2, _region.Height + margin * 2), false);
        platform.PrepareFloatingWindow(_toolbar);
        _toolbar.Show();
        var work = platform.GetWorkArea(borderHandle);
        var placement = PinToolbarPlacementPolicy.PlaceTaskToolbar(new PinWindowBounds((int)_region.Left, (int)_region.Top, (int)_region.Width, (int)_region.Height),
            new PinWindowBounds((int)work.Left, (int)work.Top, (int)work.Width, (int)work.Height),
            (int)Math.Ceiling(_toolbar.Width * scale), (int)Math.Ceiling(_toolbar.Height * scale));
        var toolbarHandle = _toolbar.TryGetPlatformHandle()!.Handle;
        platform.PrepareCaptureOverlay(toolbarHandle, false);
        platform.PlaceWindow(toolbarHandle,
            new DesktopPlacement(placement.X, placement.Y, placement.Width, placement.Height), false);
        platform.PrepareFloatingWindow(_preview);
        _preview.Show();
        var width = Math.Min(180 * scale, work.Width); var height = Math.Min(Math.Max(300 * scale, _region.Height), work.Height);
        var left = _region.Left + _region.Width + 12 * scale;
        if (left + width > work.Left + work.Width) left = _region.Left - width - 12 * scale;
        left = Math.Clamp(left, work.Left, work.Left + work.Width - width);
        var top = Math.Clamp(_region.Top, work.Top, work.Top + work.Height - height);
        // A full-width region can leave neither side free for the preview. Keep the toolbar clickable.
        if (left < placement.X + placement.Width && left + width > placement.X &&
            top < placement.Y + placement.Height && top + height > placement.Y)
        {
            var above = placement.Y - work.Top - 6 * scale;
            var below = work.Top + work.Height - placement.Y - placement.Height - 6 * scale;
            height = Math.Min(height, Math.Max(1, Math.Max(above, below)));
            top = above >= below ? work.Top + above - height : work.Top + work.Height - below;
        }
        var previewHandle = _preview.TryGetPlatformHandle()!.Handle;
        platform.PrepareCaptureOverlay(previewHandle, false);
        platform.PlaceWindow(previewHandle, new DesktopPlacement(left, top, width, height), false);
        var pixelScale = _preview.RenderScaling / platform.DesktopUnitsPerDip(_preview.TryGetPlatformHandle()!.Handle);
        _previewLimit = new PixelSize(Math.Max(1, (int)Math.Ceiling(width * pixelScale)),
            Math.Max(1, (int)Math.Ceiling(height * pixelScale)));
        _loop = CaptureLoopAsync();
        _restoreForeground?.Invoke();
    }

    private async Task CaptureLoopAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var frame = await _controller.Platform.CaptureRegionAsync(_region, _stop.Token);
                var buffer = _buffer ??= new LongCaptureBuffer(frame.Width, frame.Height);
                if (frame.Width != buffer.Width || frame.Height != buffer.FrameHeight)
                    throw new InvalidOperationException("捕获尺寸已变化，可保存当前结果后重新框选。");
                var pixels = frame.Pixels;
                var (result, preview) = await Task.Run(() =>
                {
                    var accepted = buffer.Add(pixels);
                    var thumbnail = accepted is { AddedRows: > 0 }
                        ? buffer.CreatePreview(_previewLimit.Width, _previewLimit.Height)
                        : ((byte[] Pixels, int Width, int Height)?)null;
                    return (accepted, thumbnail);
                }, _stop.Token);
                if (_finished) return;
                if (result is { Decision: ScrollCaptureFrameDecision.Started or ScrollCaptureFrameDecision.Appended or ScrollCaptureFrameDecision.Moved or ScrollCaptureFrameDecision.LimitReached })
                {
                    if (preview is { } thumbnail)
                    {
                        var next = Picture.FromPixels(thumbnail.Pixels, thumbnail.Width, thumbnail.Height, opaque: true);
                        var old = _previewPicture;
                        _previewPicture = next;
                        _surface.Picture = next;
                        old?.Dispose();
                    }
                    _surface.SourceSize = new PixelSize(buffer.Width, buffer.Height);
                    _surface.ViewportTop = buffer.ViewportTop;
                    _surface.ViewportHeight = buffer.FrameHeight;
                    _surface.InvalidateVisual();
                    _size.Text = $"{buffer.Width} × {buffer.Height}";
                    ToolTip.SetTip(_size, _size.Text);
                    if (result is { Decision: ScrollCaptureFrameDecision.Started or ScrollCaptureFrameDecision.Appended }) _frames++;
                    _progress.Text = result is { Decision: ScrollCaptureFrameDecision.LimitReached } ? $"已拼接 {_frames} 屏 · 已达上限" : $"已拼接 {_frames} 屏 · 继续滚动";
                    foreach (var button in _actions) button.IsEnabled = true;
                }
                if (result is { Decision: ScrollCaptureFrameDecision.LimitReached })
                {
                    Dispatcher.UIThread.Post(() => _controller.Run(() => FinishAsync(null))); break;
                }
                await Task.Delay(180, _stop.Token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (!_finished) _size.Text = "采集已停止";
                _controller.Main.SetStatus(error.Message);
                ToolTip.SetTip(_size, error.Message);
            });
        }
    }

    private async Task FinishAsync(CaptureAction? action)
    {
        if (_finished || _buffer?.HasFrame != true) return;
        _finished = true;
        byte[] pixels;
        int width, height;
        DesktopPlacement? pinPlacement;
        try
        {
            _stop.Cancel();
            await _loop;
            pinPlacement = action == CaptureAction.Pin
                ? LongCapturePinPlacement.Fit(
                    _region,
                    _border.TryGetPlatformHandle() is { } borderHandle
                        ? _controller.Platform.GetWorkArea(borderHandle.Handle)
                        : _controller.Platform.GetWorkAreaFor(_region),
                    _buffer.Width,
                    _buffer.Height)
                : null;
            var buffer = _buffer;
            _buffer = null;
            width = buffer.Width;
            height = buffer.Height;
            pixels = await Task.Run(buffer.Complete);
        }
        finally
        {
            CloseWindows();
        }
        var picture = Picture.FromPixels(pixels, width, height, opaque: true);
        if (action is { } requested) await _controller.CompleteCaptureAsync(picture, _region, requested, pinPlacement: pinPlacement, restoreForeground: _restoreForeground);
        else
        {
            _controller.CaptureHistory.Remember(_region);
            _controller.ShowImageResult(picture, true);
        }
    }

    public void Stop()
    {
        if (_finished) return;
        _finished = true; _stop.Cancel(); CloseWindows();
        if (!_controller.IsQuitting) _restoreForeground?.Invoke();
    }

    private bool _windowsClosed;

    private void CloseWindows()
    {
        if (_windowsClosed) return;
        _windowsClosed = true;
        _border.Close(); _toolbar.Close(); _preview.Close();
        _surface.Picture = null; _previewPicture?.Dispose(); _previewPicture = null;
        _closed();
        _ = _loop.ContinueWith(_ => _stop.Dispose(), TaskScheduler.Default);
    }

    // Outputs stay disabled until the first frame arrives; null opens the full-screen preview.
    private Button Action(IconKind icon, string label, CaptureAction? action)
    {
        var button = AnnotationToolbar.IconButton(icon, label, () => _controller.Run(() => FinishAsync(action)));
        button.IsEnabled = false; _actions.Add(button);
        return button;
    }

    private static Window Floating(string title, Control content) => new()
    {
        Title = title, Content = content, SystemDecorations = SystemDecorations.None, CanResize = false,
        ShowInTaskbar = false, Topmost = true, RequestedThemeVariant = ThemeVariant.Dark,
        Background = Brushes.Transparent, TransparencyLevelHint = [WindowTransparencyLevel.Transparent]
    };
}

internal sealed class LongPreview : Control
{
    private static readonly IPen ViewportPen = new Pen(Ui.LongYellow, 2);
    public Picture? Picture { get; set; }
    public PixelSize SourceSize { get; set; }
    public int ViewportTop { get; set; }
    public int ViewportHeight { get; set; }
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (Picture is not { } picture || SourceSize.Width <= 0 || SourceSize.Height <= 0 || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var ratio = Math.Min(Bounds.Width / SourceSize.Width, Bounds.Height / SourceSize.Height);
        var size = new Size(SourceSize.Width * ratio, SourceSize.Height * ratio);
        var left = (Bounds.Width - size.Width) / 2;
        context.DrawImage(picture.Bitmap, new Rect(left, 0, size.Width, size.Height));
        context.DrawRectangle(null, ViewportPen,
            new Rect(left, ViewportTop * ratio, size.Width, Math.Min(ViewportHeight * ratio, size.Height)));
    }
}
