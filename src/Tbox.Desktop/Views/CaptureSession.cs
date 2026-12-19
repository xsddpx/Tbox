using Avalonia;
using Avalonia.Controls;
using Tbox.Desktop.Models;
using Tbox.Desktop.Platform;
using Tbox.Core;

namespace Tbox.Desktop.Views;

public enum CaptureAction { Copy, Save, Pin, Ocr, Long, Record }

internal sealed class CaptureSession
{
    private readonly DesktopController _controller;
    private readonly Action _closed;
    private readonly Action? _restoreForeground;
    private readonly List<CaptureWindow> _windows = [];
    internal IReadOnlyList<CaptureWindow> Windows => _windows;
    private readonly ICaptureTargetSource _targets;
    private (CaptureWindow Window, Point Point, bool Replace)? _pendingDetection;
    private bool _detecting;
    private sealed record FrameState(uint? ActiveDisplay, CaptureSelectionBounds? Selection, bool Detected,
        IReadOnlyDictionary<uint, (CapturedDisplay Frame, AnnotationDocumentSnapshot Annotations)> Displays);
    // A saved record is read from disk the first time it is shown; until then only its entry is known.
    private readonly List<(FrameState? State, CaptureFrameEntry? Entry)> _history = [];
    private int _historyIndex, _historyTarget;
    private long _historyRequest;

    public CaptureDetectionMode DetectionMode { get; private set; }
    public CaptureSessionState State { get; } = new();
    // Record or Long when the session only selects a region for that mode; null for a normal capture.
    public CaptureAction? Preset { get; }

    public CaptureSession(DesktopController controller, IReadOnlyList<CapturedDisplay> displays, Action closed,
        CaptureAction? preset = null, ICaptureTargetSource? targets = null, Action? restoreForeground = null)
    {
        _controller = controller; _closed = closed;
        _restoreForeground = restoreForeground;
        Preset = preset is CaptureAction.Record or CaptureAction.Long ? preset : null;
        _targets = targets ?? controller.Platform.CreateCaptureTargets();
        foreach (var display in displays)
            _windows.Add(new CaptureWindow(this, display, controller.Platform.GetDisplayTopSafeInset(display.Id)));
        if (Preset is null)
        {
            _history.Add((Snapshot(), null));
            foreach (var entry in controller.CaptureFrames.CompatibleWith(displays))
                _history.Add((entry.Frame is { } frame ? FromFrame(frame) : null, entry));
        }
    }

    private FrameState Snapshot() => new(State.ActiveDisplay, State.Selection, State.SelectionWasDetected,
        _windows.ToDictionary(w => w.Display.Id, w => (w.Frame, w.Editor.Document.Snapshot())));

    private FrameState FromFrame(CaptureFrame saved)
    {
        var empty = new AnnotationDocument().Snapshot();
        var displayStates = saved.Displays.ToDictionary(display => display.Id, display => (display, empty));
        displayStates[saved.ActiveDisplay] = (displayStates[saved.ActiveDisplay].Item1, saved.Annotations);
        return new FrameState(saved.ActiveDisplay, saved.Selection, false, displayStates);
    }

    internal void StepHistory(CaptureWindow origin, bool older)
    {
        if (Preset is not null || State.IsComplete || _windows.Any(w => w.Surface.IsDragging)) return;
        // Steps taken while a saved record is still loading continue from the record being loaded.
        var next = _historyTarget + (older ? 1 : -1);
        if (next < 0 || next >= _history.Count)
        {
            origin.SetHint(older ? "没有更早的截图记录" : "已经是当前截图");
            return;
        }
        _historyTarget = next;
        var request = ++_historyRequest;
        if (_history[next].State is not null) { ShowHistory(origin, next); return; }
        var entry = _history[next].Entry!;
        origin.SetHint("正在读取截图历史…");
        _controller.Run(async () =>
        {
            FrameState? state = null;
            Dictionary<uint, Picture>? predecoded = null;
            try
            {
                var loaded = await Task.Run(() => CaptureFrameHistory.Load(entry));
                if (loaded is not null && _windows.All(w => loaded.Displays.Any(display => display.Id == w.Display.Id)))
                {
                    state = FromFrame(loaded);
                    // Pre-decode full-screen PNGs off the UI thread so stepping history does not stall rendering.
                    predecoded = await Task.Run(() =>
                    {
                        var pictures = new Dictionary<uint, Picture>(loaded.Displays.Count);
                        try
                        {
                            foreach (var display in loaded.Displays)
                                pictures[display.Id] = display.CreatePicture();
                            return pictures;
                        }
                        catch
                        {
                            foreach (var picture in pictures.Values) picture.Dispose();
                            throw;
                        }
                    });
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or InvalidOperationException)
            {
                AppLog.Write("Loading capture history failed: " + error.Message);
            }
            if (State.IsComplete || _windows.Count == 0)
            {
                DisposeAll(predecoded);
                return;
            }
            var index = _history.FindIndex(item => ReferenceEquals(item.Entry, entry));
            if (index < 0)
            {
                DisposeAll(predecoded);
                return;
            }
            if (state is null)
            {
                DisposeAll(predecoded);
                _controller.CaptureFrames.Forget(entry);
                _history.RemoveAt(index);
                if (_historyIndex > index) _historyIndex--;
                if (_historyTarget > index) _historyTarget--;
                if (request == _historyRequest) { _historyTarget = _historyIndex; origin.SetHint("这条截图历史已损坏或被删除，已跳过"); }
                return;
            }
            _history[index] = (state, entry);
            if (request != _historyRequest || _windows.Any(w => w.Surface.IsDragging))
            {
                DisposeAll(predecoded);
                if (request == _historyRequest) _historyTarget = _historyIndex;
                return;
            }
            ShowHistory(origin, index, predecoded);
        });
    }

    private static void DisposeAll(Dictionary<uint, Picture>? pictures)
    {
        if (pictures is null) return;
        foreach (var picture in pictures.Values) picture.Dispose();
        pictures.Clear();
    }

    private void ShowHistory(CaptureWindow origin, int next, Dictionary<uint, Picture>? predecoded = null)
    {
        if (_windows.Any(window => !window.CommitEditing()))
        {
            DisposeAll(predecoded);
            _historyTarget = _historyIndex;
            return;
        }
        _history[_historyIndex] = (Snapshot(), _history[_historyIndex].Entry);
        _historyIndex = _historyTarget = next;
        var state = _history[next].State!;
        _pendingDetection = null;
        try
        {
            foreach (var window in _windows)
            {
                var saved = state.Displays[window.Display.Id];
                if (!ReferenceEquals(window.Frame, saved.Frame))
                {
                    Picture? picture = null;
                    if (predecoded is not null && predecoded.Remove(window.Display.Id, out var decoded))
                        picture = decoded;
                    window.SetFrame(saved.Frame, picture);
                }
                window.Editor.Restore(saved.Annotations);
                window.Surface.DetectedSelection = null;
            }
        }
        finally
        {
            DisposeAll(predecoded);
        }
        // Selecting advances the revision so an older asynchronous detection result is discarded.
        State.Select(state.ActiveDisplay ?? origin.Display.Id, state.Selection, state.Detected);
        foreach (var window in _windows) window.Refresh();
        var active = _windows.FirstOrDefault(w => w.Display.Id == state.ActiveDisplay) ?? origin;
        active.Activate(); active.Surface.Focus();
        active.SetHint(next == 0 ? "当前截图" : $"截图历史 {next} / {_history.Count - 1} · , 更早  . 更新");
    }

    public void Show()
    {
        var platform = _controller.Platform;
        var pointer = platform.GetPointerPosition();
        foreach (var window in _windows)
        {
            platform.PrepareCaptureSelectionWindow(window);
            window.Show();
            var d = window.Display;
            platform.PlaceWindow(window.TryGetPlatformHandle()!.Handle,
                new DesktopPlacement(d.Left, d.Top, d.Width, d.Height), true);
            window.UpdateLayout();
        }
        var active = _windows.FirstOrDefault(window => CaptureHistory.ContainsPointer(window.Display, pointer)) ?? _windows.FirstOrDefault();
        active?.Activate();
        if (active is not null) QueueDetection(active, new Point((pointer.X - active.Display.Left) / active.Display.Width * active.Surface.Bounds.Width,
            (pointer.Y - active.Display.Top) / active.Display.Height * active.Surface.Bounds.Height));
    }

    public void QueueDetection(CaptureWindow window, Point localPoint, bool replace = false)
    {
        if (State.IsComplete || window.Surface.IsDragging || (State.Selection is not null && !replace)) return;
        _pendingDetection = (window, localPoint, replace);
        if (!_detecting) _controller.Run(DetectAsync);
    }

    private async Task DetectAsync()
    {
        _detecting = true;
        try
        {
            while (_pendingDetection is { } request && !State.IsComplete)
            {
                _pendingDetection = null;
                var window = request.Window; var display = window.Display;
                var surfaceBounds = window.Surface.Bounds;
                if (surfaceBounds.Width <= 0 || surfaceBounds.Height <= 0 || display.Width <= 0 || display.Height <= 0) continue;
                var point = new DesktopPoint(display.Left + request.Point.X / surfaceBounds.Width * display.Width,
                    display.Top + request.Point.Y / surfaceBounds.Height * display.Height);
                var mode = DetectionMode;
                var revision = State.Revision;
                // Accessibility providers may be slow. Never block the input/render thread or build a request backlog.
                var target = await Task.Run(() => _targets.FindTarget(mode, point));
                if (State.IsComplete || _pendingDetection is not null || mode != DetectionMode || revision != State.Revision || window.Surface.IsDragging) continue;
                CaptureSelectionBounds? local = null;
                if (target is { } bounds && CaptureTargetPolicy.MapClippedToDisplay(
                    new CaptureDisplayBounds((int)display.Left, (int)display.Top, (int)display.Width, (int)display.Height), bounds) is { } clipped)
                    local = new CaptureSelectionBounds(clipped.Left / display.Width * surfaceBounds.Width,
                        clipped.Top / display.Height * surfaceBounds.Height,
                        clipped.Width / display.Width * surfaceBounds.Width, clipped.Height / display.Height * surfaceBounds.Height);
                if (request.Replace && State.SelectionWasDetected && !_windows.Any(peer => peer.Editor.Document.Commands.Count > 0 || peer.Editor.IsDrawing))
                    Select(display.Id, local, true);
                else if (State.Selection is null)
                {
                    foreach (var peer in _windows) peer.Surface.DetectedSelection = peer == window ? local : null;
                    window.Refresh();
                }
            }
        }
        finally { _detecting = false; }
    }

    public void ToggleDetection(CaptureWindow window)
    {
        DetectionMode = CaptureTargetPolicy.Toggle(DetectionMode);
        var enabled = DetectionMode != CaptureDetectionMode.InterfaceElement || _targets.EnableElementDetection();
        var hint = DetectionMode == CaptureDetectionMode.Window ? "窗口检测 · Tab 切换" :
            enabled ? "界面元素检测 · 不可用时回退到窗口" : "界面元素检测需要辅助功能权限；当前回退到窗口。";
        foreach (var peer in _windows) peer.SetHint(hint);
        var pointer = _controller.Platform.GetPointerPosition();
        var target = _windows.FirstOrDefault(peer => CaptureHistory.ContainsPointer(peer.Display, pointer)) ?? window;
        var local = new Point((pointer.X - target.Display.Left) / target.Display.Width * target.Surface.Bounds.Width,
            (pointer.Y - target.Display.Top) / target.Display.Height * target.Surface.Bounds.Height);
        var selected = _windows.FirstOrDefault(peer => peer.Display.Id == State.ActiveDisplay);
        var replace = State.SelectionWasDetected && selected?.Editor.Document.Commands.Count == 0;
        QueueDetection(target, local, replace);
    }

    public void RestoreLastRegion(CaptureWindow requestedFrom)
    {
        var display = _controller.CaptureHistory.FindDisplay(_windows.Select(window => window.Display));
        if (display is null) { requestedFrom.SetHint("没有可恢复的区域，或显示器布局已改变。"); return; }
        var target = _windows.Single(window => window.Display.Id == display.Id);
        foreach (var window in _windows) window.ClearEditing();
        Select(display.Id, _controller.CaptureHistory.MapToLocal(display, target.Surface.Bounds.Width, target.Surface.Bounds.Height));
        target.Activate(); target.Surface.Focus(); target.SetHint("已恢复上次截图区域");
    }

    public void Select(uint display, CaptureSelectionBounds? selection, bool detected = false)
    {
        if (State.ActiveDisplay != display)
            foreach (var window in _windows) if (window.Display.Id != display) window.ClearEditing();
        State.Select(display, selection, detected);
        foreach (var window in _windows) window.Surface.DetectedSelection = null;
        foreach (var window in _windows) window.Refresh();
    }

    public void Finish(CaptureWindow window, CaptureAction action)
    {
        if (!window.CommitEditing()) return;
        if (State.ActiveDisplay != window.Display.Id || State.Selection is not { } selection) return;
        var region = CaptureRegionPolicy.MapToPixels(window.Surface.Bounds.Width, window.Surface.Bounds.Height,
            selection.Left, selection.Top, selection.Width, selection.Height,
            window.Picture.Bitmap.PixelSize.Width, window.Picture.Bitmap.PixelSize.Height);
        var display = window.Display;
        var scaleX = display.Width / window.Surface.Bounds.Width;
        var scaleY = display.Height / window.Surface.Bounds.Height;
        var placement = new DesktopPlacement(display.Left + selection.Left * scaleX, display.Top + selection.Top * scaleY,
            selection.Width * scaleX, selection.Height * scaleY);
        if (action == CaptureAction.Record)
        {
            if (region.Width < 16 || region.Height < 16) { window.SetHint("录屏区域至少为 16 × 16 像素，请重新调整选区。"); return; }
            region = RecordingRegionPolicy.NormalizeForVideo(region);
            var pixelWidth = window.Picture.Bitmap.PixelSize.Width; var pixelHeight = window.Picture.Bitmap.PixelSize.Height;
            placement = new DesktopPlacement(display.Left + region.Left * display.Width / pixelWidth, display.Top + region.Top * display.Height / pixelHeight,
                region.Width * display.Width / pixelWidth, region.Height * display.Height / pixelHeight);
            if (!State.TryComplete()) return;
            _controller.Run(() => _controller.StartRecordingAsync(new RecordingArea(placement, region.Width, region.Height), _restoreForeground));
            Close();
            return;
        }
        if (action == CaptureAction.Long)
        {
            if (region.Width < 16 || region.Height < 25) { window.SetHint("长截图区域至少为 16 × 25 像素，请重新调整选区。"); return; }
            if (!State.TryComplete()) return;
            _controller.Run(() => _controller.StartLongCaptureAsync(placement, _restoreForeground));
            Close();
            return;
        }
        if (!State.TryComplete()) return;
        var picture = action is CaptureAction.Ocr or CaptureAction.Pin ? window.Picture.Crop(region)
            : AnnotationRenderer.Render(window.Picture, region, window.Editor.Document.Commands);
        try
        {
            var frame = new CaptureFrame(_windows.Select(peer => peer.Frame).ToArray(),
                window.Display.Id, selection, window.Editor.Document.Snapshot());
            var annotations = action == CaptureAction.Pin ? window.Editor.Document.Commands
                .Select(command => AnnotationTransform.Translate(command, -region.Left, -region.Top)).ToArray() : [];
            Close();
            if (_controller.IsQuitting) { picture.Dispose(); return; }
            _controller.Run(() => _controller.CompleteCaptureAsync(picture, placement, action, annotations, frame: frame,
                restoreForeground: _restoreForeground));
        }
        catch
        {
            picture.Dispose();
            throw;
        }
    }

    public void Cancel()
    {
        State.Cancel();
        Close();
        if (!_controller.IsQuitting) _restoreForeground?.Invoke();
    }
    private void Close()
    {
        foreach (var window in _windows) window.Close();
        _windows.Clear();
        _closed();
    }
}
