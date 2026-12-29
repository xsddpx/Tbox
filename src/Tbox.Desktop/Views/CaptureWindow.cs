using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Tbox.Core;
using Tbox.Desktop.Models;
using Tbox.Desktop.Platform;

namespace Tbox.Desktop.Views;

internal sealed class CaptureWindow : Window
{
    private readonly CaptureSession _session;
    private readonly Border _toolbar;
    private readonly TextBlock _toolbarTipText = Ui.ToolbarLabel("", strong: false);
    private readonly Popup _toolbarTip;
    private AnnotationToolbar? _annotationToolbar;
    private readonly AnnotationTextEditor _text;
    private bool _toolbarHidden;
    private readonly Border _hint;
    private readonly int _topInset;
    private string _hintMessage = "";
    private readonly StackPanel _hintKeys = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly TextBlock _hintText = new() { Foreground = Brushes.White, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _modeConfirmation;
    private readonly TextBlock _modePrompt = new()
    {
        Foreground = Brush.Parse(DesignTokens.Text), FontSize = DesignTokens.Body,
        FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap
    };
    private CaptureAction _pendingMode;
    public CapturedDisplay Display { get; }
    public Picture Picture { get; private set; }
    internal CapturedDisplay Frame { get; private set; }
    public CaptureSurface Surface { get; }
    public AnnotationEditor Editor { get; } = new();

    static CaptureWindow()
    {
        ToolTip.ToolTipOpeningEvent.AddClassHandler<Button>((button, args) =>
        {
            if (GetTopLevel(button) is not CaptureWindow window || ToolTip.GetTip(button) is not string text) return;

            // The native tooltip window can open underneath the full-screen capture overlay.
            args.Cancel = true;
            window.ShowToolbarTip(button, text);
        }, RoutingStrategies.Direct);
    }

    public CaptureWindow(CaptureSession session, CapturedDisplay display, double topSafeInset)
    {
        _session = session; Display = display; Frame = display; Picture = display.CreatePicture();
        Title = session.Preset switch { CaptureAction.Record => "Tbox 录屏选区", CaptureAction.Long => "Tbox 长截图选区", _ => "Tbox 截图" };
        SystemDecorations = SystemDecorations.None;
        CanResize = false; ShowInTaskbar = false; Topmost = true;
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new Style(selector => selector.Is<Button>())
        {
            Setters = { new Setter(ToolTip.ShowDelayProperty, 1000), new Setter(ToolTip.BetweenShowDelayProperty, -1) }
        });
        Position = new PixelPoint((int)Math.Round(display.Left), (int)Math.Round(display.Top));
        Width = display.Width; Height = display.Height;
        Surface = new CaptureSurface(session, this);
        var overlay = new Canvas();
        _text = new AnnotationTextEditor(overlay, Editor,
            point => new Point(point.X * Scale.X, point.Y * Scale.Y), () => Scale, contentBounds: () =>
                session.State.ActiveDisplay == Display.Id && session.State.Selection is { } selection
                    ? new Rect(selection.Left, selection.Top, selection.Width, selection.Height)
                    : new Rect(Surface.Bounds.Size));
        _toolbar = CreateToolbar();
        _toolbar.IsVisible = false;
        overlay.Children.Add(_toolbar);
        var tipSurface = Ui.ToolbarSurface(_toolbarTipText);
        tipSurface.IsHitTestVisible = false;
        _toolbarTip = new Popup
        {
            Child = tipSurface,
            ShouldUseOverlayLayer = true, IsHitTestVisible = false, TakesFocusFromNativeControl = false,
            Placement = PlacementMode.Bottom, VerticalOffset = 6,
            PlacementConstraintAdjustment = PopupPositionerConstraintAdjustment.FlipY | PopupPositionerConstraintAdjustment.SlideX
        };
        overlay.Children.Add(_toolbarTip);
        _modeConfirmation = new Border
        {
            IsVisible = false, Background = Ui.ToolbarBackground, BorderBrush = Ui.ToolbarBorder, BorderThickness = new Thickness(1),
            Padding = new Thickness(20), CornerRadius = new CornerRadius(DesignTokens.CardRadius),
            Child = new StackPanel { Spacing = 12, Children =
            {
                _modePrompt,
                Ui.Row(Ui.Button("保留标注", DismissConfirmation),
                    Ui.Destructive("丢弃标注并继续", () => { DismissConfirmation(); Editor.Reset(); session.Finish(this, _pendingMode); }))
            } }
        };
        overlay.Children.Add(_modeConfirmation);
        _topInset = Math.Max(0, (int)Math.Ceiling(topSafeInset));
        _hint = CreateHint(topSafeInset);
        Content = new Grid { Children = { Surface, _hint, overlay } };
        Surface.SizeChanged += (_, _) => Refresh();
        Editor.Changed += () => Surface.InvalidateVisual();
        KeyDown += OnKeyDown;
        AddHandler(PointerPressedEvent, (_, _) => HideToolbarTip(), RoutingStrategies.Tunnel);
        Deactivated += (_, _) => HideToolbarTip();
        AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key != Key.Tab || _text.IsEditing || _annotationToolbar?.PropertiesPopup.IsOpen == true || _annotationToolbar?.MorePopup.IsOpen == true) return;
            _session.ToggleDetection(this); args.Handled = true;
        }, RoutingStrategies.Tunnel);
        Closed += (_, _) => { HideToolbarTip(); Picture.Dispose(); };
        Opened += (_, _) => Surface.Focus();
    }

    private void ShowToolbarTip(Button button, string text)
    {
        if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled || !button.IsPointerOver) return;
        HideToolbarTip();
        _toolbarTipText.Text = text;
        _toolbarTip.PlacementTarget = button;
        button.PointerExited += OnToolbarTipTargetExited;
        button.DetachedFromVisualTree += OnToolbarTipTargetDetached;
        _toolbarTip.IsOpen = true;
    }

    private void HideToolbarTip()
    {
        if (_toolbarTip.PlacementTarget is not Button button) return;
        button.PointerExited -= OnToolbarTipTargetExited;
        button.DetachedFromVisualTree -= OnToolbarTipTargetDetached;
        _toolbarTip.IsOpen = false;
        _toolbarTip.PlacementTarget = null;
    }

    private void OnToolbarTipTargetExited(object? sender, PointerEventArgs args) => HideToolbarTip();
    private void OnToolbarTipTargetDetached(object? sender, VisualTreeAttachmentEventArgs args) => HideToolbarTip();

    private Border CreateToolbar()
    {
        if (_session.Preset is { } preset)
        {
            // Record / long-capture area: confirm and cancel only, as icons like every other toolbar.
            var name = preset == CaptureAction.Record ? "录屏" : "长截图";
            var confirm = AnnotationToolbar.IconButton(preset == CaptureAction.Record ? IconKind.Record : IconKind.Long, $"确认{name}区域 · Enter",
                () => _session.Finish(this, preset), preset == CaptureAction.Record ? Brush.Parse("#FF6B6E") : null);
            return Ui.Toolbar([confirm], [AnnotationToolbar.IconButton(IconKind.Close, $"取消 · Esc", _session.Cancel)]);
        }

        _annotationToolbar = new AnnotationToolbar(Editor, _text.Commit);
        foreach (var popup in new[] { _annotationToolbar.PropertiesPopup, _annotationToolbar.MorePopup })
        {
            popup.Opened += (_, _) => Surface.InvalidateVisual();
            popup.Closed += (_, _) => Surface.InvalidateVisual();
        }
        _annotationToolbar.Complete(
            [
                AnnotationToolbar.IconButton(IconKind.Pin, $"贴图 · {ShortcutLabels.Command}T", () => _session.Finish(this, CaptureAction.Pin)),
                AnnotationToolbar.IconButton(IconKind.Ocr, "识别文字", () => _session.Finish(this, CaptureAction.Ocr)),
                AnnotationToolbar.IconButton(IconKind.Save, $"保存 · {ShortcutLabels.Command}S", () => _session.Finish(this, CaptureAction.Save)),
                AnnotationToolbar.IconButton(IconKind.Copy, $"复制 · {ShortcutLabels.Command}C / Enter", () => _session.Finish(this, CaptureAction.Copy))
            ],
            AnnotationToolbar.IconButton(IconKind.Close, "取消 · Esc", _session.Cancel),
            (IconKind.Long, "长截图", () => RequestMode(CaptureAction.Long)),
            (IconKind.Record, "录屏", () => RequestMode(CaptureAction.Record)));
        return _annotationToolbar;
    }

    public void Refresh()
    {
        Surface.InvalidateVisual();
        var bounds = _session.State.ActiveDisplay == Display.Id ? _session.State.Selection : null;
        var ready = bounds is { Width: > 0, Height: > 0 } && !Surface.IsDragging;
        // Space only hides the current, completed selection. A new drag, even a
        // resize or switching to another display, must bring the buttons back.
        if (!ready) _toolbarHidden = false;
        _toolbar.IsVisible = ready && !_toolbarHidden;
        _hint.IsVisible = true;
        _hintText.Text = _toolbarHidden ? "工具栏已隐藏　空格显示　Enter 复制" : _hintMessage;
        if (_hintText.Text.Length == 0 && Surface.Bounds.Width is > 0 and < 560)
            _hintText.Text = _session.Preset is null ? "拖动框选　Enter 复制　Esc 取消" : "拖动框选　Enter 确认　Esc 取消";
        _hintKeys.IsVisible = _hintText.Text.Length == 0;
        if (!_toolbar.IsVisible)
        {
            HideToolbarTip();
            _annotationToolbar?.ClosePopovers();
            return;
        }
        if (bounds is not { } selection) return;
        _annotationToolbar?.FitWidth(Surface.Bounds.Width);
        _toolbar.Measure(Size.Infinity);
        var size = _toolbar.DesiredSize;
        if (size.Width < 1 || size.Height < 1) return; // Hidden while dragging; placed once it shows.
        var placed = PinToolbarPlacementPolicy.PlaceTaskToolbar(
            new PinWindowBounds((int)selection.Left, (int)selection.Top, (int)Math.Max(1, selection.Width), (int)Math.Max(1, selection.Height)),
            new PinWindowBounds(0, _topInset, (int)Math.Max(1, Surface.Bounds.Width), (int)Math.Max(1, Surface.Bounds.Height - _topInset)),
            (int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height));
        Canvas.SetLeft(_toolbar, placed.X);
        Canvas.SetTop(_toolbar, placed.Y);
        _hint.Measure(Size.Infinity);
        _hint.IsVisible = placed.Y >= _hint.DesiredSize.Height + 6;
    }

    // All three layers use the same display coordinates. Keep the tag out of the selected pixels when possible.
    internal Rect SizeLabelBounds(Rect selection, double width)
    {
        const int height = 22, gap = 8;
        var work = new Rect(0, _topInset, Surface.Bounds.Width, Math.Max(0, Surface.Bounds.Height - _topInset));
        if (work.Width < width || work.Height < height) return default;
        var x = Math.Clamp(selection.Left, 0, work.Right - width);
        var y = Math.Clamp(selection.Top + gap, work.Top, work.Bottom - height);
        var popup = _annotationToolbar switch
        {
            { PropertiesPopup.IsOpen: true } tools => tools.PropertiesSurface,
            { MorePopup.IsOpen: true } tools => tools.MorePopup.Child,
            _ => null
        };
        var popupBounds = popup?.TranslatePoint(default, Surface) is { } origin ? new Rect(origin, popup.Bounds.Size) : default;
        bool Fits(Rect tag) => work.Contains(tag) &&
            (!_toolbar.IsVisible || !tag.Intersects(_toolbar.Bounds)) &&
            (!_hint.IsVisible || !tag.Intersects(_hint.Bounds)) && !tag.Intersects(popupBounds);

        ReadOnlySpan<Rect> candidates =
        [
            new(x, selection.Top - height - 4, width, height),
            new(x, selection.Bottom + gap, width, height),
            new(selection.Right + gap, y, width, height),
            new(selection.Left - width - gap, y, width, height),
            new(x, y, width, height),
            new(x, selection.Bottom - height - gap, width, height),
            new(x, _hint.Bounds.Bottom + gap, width, height),
            new(x, work.Bottom - height, width, height)
        ];
        foreach (var tag in candidates)
            if (Fits(tag)) return tag;
        return default;
    }

    // The hint chip: a sentence plus key caps, centred at the top. Mode messages replace the default text.
    public void SetHint(string message) { _hintMessage = message; Refresh(); }

    private Border CreateHint(double topSafeInset)
    {
        var name = _session.Preset switch { CaptureAction.Record => "录屏区域", CaptureAction.Long => "长截图区域", _ => null };
        var lead = new TextBlock { Text = name is null ? "拖动框选，单击选窗口" : $"拖动框选{name}", Foreground = Brushes.White, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        _hintKeys.Children.Add(lead);
        foreach (var (key, label) in _session.Preset is null
            ? new[] { (", / .", "截图历史"), ("R", "上次区域"), ("Tab", "元素检测"), ("Esc", "取消") }
            : new[] { ("Enter", "确认"), ("Esc", "取消") })
        {
            _hintKeys.Children.Add(HintKey(key));
            _hintKeys.Children.Add(new TextBlock { Text = label, Foreground = Brushes.White, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        }
        return new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, topSafeInset + 18, 0, 0),
            Background = Ui.ToolbarBackground, BorderBrush = Ui.ToolbarBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(DesignTokens.TaskRadius), Padding = new Thickness(12, 7),
            IsHitTestVisible = false, Child = new Panel { Children = { _hintKeys, _hintText } }
        };
    }

    private static Border HintKey(string key) => new()
    {
        Background = new SolidColorBrush(Colors.White, .16), CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 0), Height = 20, MinWidth = 20,
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = key, FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center }
    };

    private void RequestMode(CaptureAction action)
    {
        if (!CommitEditing()) return;
        if (Editor.Document.Commands.Count == 0) { _session.Finish(this, action); return; }
        _pendingMode = action;
        _modePrompt.Text = (action == CaptureAction.Record ? "录屏" : "长截图") + "会丢弃本次标注，继续吗？";
        _modeConfirmation.MaxWidth = Math.Max(1, Surface.Bounds.Width - 16);
        _modeConfirmation.IsVisible = true;
        _modeConfirmation.Measure(Size.Infinity);
        Canvas.SetLeft(_modeConfirmation, Math.Max(0, (Surface.Bounds.Width - _modeConfirmation.DesiredSize.Width) / 2));
        Canvas.SetTop(_modeConfirmation, _topInset + Math.Max(0, (Surface.Bounds.Height - _topInset - _modeConfirmation.DesiredSize.Height) / 2));
        _toolbar.IsEnabled = false; Surface.IsEnabled = false;
    }

    private void DismissConfirmation()
    { _modeConfirmation.IsVisible = false; _toolbar.IsEnabled = true; Surface.IsEnabled = true; Surface.Focus(); }

    private void OnKeyDown(object? sender, KeyEventArgs args)
    {
        HideToolbarTip();
        if (args.Key == Key.Escape && _annotationToolbar?.DismissPopover() == true) { args.Handled = true; return; }
        if (_text.IsEditing) return;
        if (_modeConfirmation.IsVisible)
        {
            if (args.Key == Key.Escape) DismissConfirmation();
            args.Handled = true; return;
        }
        if (args.Key == Key.Escape)
        {
            if (Editor.IsDrawing) Editor.CancelGesture();
            else if (Editor.Tool is not null) Editor.Select(null);
            else _session.Cancel();
            args.Handled = true;
        }
        else if (args.Key == Key.Enter)
        {
            _session.Finish(this, _session.Preset ?? CaptureAction.Copy);
            args.Handled = true;
        }
        else if (_session.Preset is not null) return;
        else if ((args.KeyModifiers & (KeyModifiers.Meta | KeyModifiers.Control)) != 0)
        {
            if (args.Key == Key.C) _session.Finish(this, CaptureAction.Copy);
            else if (args.Key == Key.S) _session.Finish(this, CaptureAction.Save);
            else if (args.Key == Key.T) _session.Finish(this, CaptureAction.Pin);
            else if (args.Key == Key.Z) { if (args.KeyModifiers.HasFlag(KeyModifiers.Shift)) Editor.Redo(); else Editor.Undo(); }
            else if (args.Key == Key.Y) Editor.Redo();
            else return;
            args.Handled = true;
        }
        else if (args.KeyModifiers == KeyModifiers.None &&
            (args.Key is Key.OemComma or Key.OemPeriod || args.PhysicalKey is PhysicalKey.Comma or PhysicalKey.Period))
        {
            _session.StepHistory(this, args.Key == Key.OemComma || args.PhysicalKey == PhysicalKey.Comma); args.Handled = true;
        }
        else if (args.Key == Key.Space && args.KeyModifiers == KeyModifiers.None && !Surface.IsDragging &&
            Surface.Selection is { Width: > 0, Height: > 0 })
        {
            _toolbarHidden = !_toolbarHidden;
            Refresh();
            args.Handled = true;
        }
        else if (args.Key == Key.R) { _session.RestoreLastRegion(this); args.Handled = true; }
        else if (args.Key == Key.B) { Editor.Select(AnnotationTool.Pen); args.Handled = true; }
        else if (args.Key == Key.T) { Editor.Select(AnnotationTool.Text); args.Handled = true; }
        else if (args.Key is Key.D1 or Key.D2) { Editor.ChangeSize(args.Key == Key.D1 ? -1 : 1); args.Handled = true; }
    }

    internal void SetFrame(CapturedDisplay frame, Picture next)
    {
        var previous = Picture; Picture = next; Frame = frame;
        Surface.InvalidateVisual(); previous.Dispose();
    }

    public Vector Scale => new(Surface.Bounds.Width / Picture.Bitmap.PixelSize.Width, Surface.Bounds.Height / Picture.Bitmap.PixelSize.Height);
    public bool CommitEditing()
    {
        if (!_text.Commit()) return false;
        Editor.FinishPolyline();
        Editor.CancelGesture();
        return true;
    }
    public void ClearEditing() { _text.Cancel(); Editor.Reset(); }
}

internal sealed class CaptureSurface : Control
{
    private static readonly Cursor CursorSizeWE = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor CursorSizeNS = new(StandardCursorType.SizeNorthSouth);
    private static readonly Cursor CursorTopLeft = new(StandardCursorType.TopLeftCorner);
    private static readonly Cursor CursorBottomRight = new(StandardCursorType.BottomRightCorner);
    private static readonly Cursor CursorTopRight = new(StandardCursorType.TopRightCorner);
    private static readonly Cursor CursorBottomLeft = new(StandardCursorType.BottomLeftCorner);
    private static readonly Cursor CursorCross = new(StandardCursorType.Cross);
    private static readonly IBrush ShadeBrush = new SolidColorBrush(Color.FromArgb(115, 0, 0, 0)).ToImmutable();
    private static readonly IBrush DarkLabelBrush = Brush.Parse("#1A1B22");
    private static readonly Typeface SizeLabelTypeface = new(Typeface.Default.FontFamily, weight: FontWeight.SemiBold);
    private readonly CaptureSession _session;
    private readonly CaptureWindow _window;
    private Point _start;
    private CaptureSelectionHandle _handle;
    private CaptureSelectionHandle? _lastCursorHandle;
    private CaptureSelectionBounds _original;
    private CaptureSelectionBounds? _clickTarget;
    private CaptureSelectionBounds? _detectedSelection;
    public CaptureSelectionBounds? DetectedSelection
    {
        get => _detectedSelection;
        set { if (_detectedSelection == value) return; _detectedSelection = value; InvalidateVisual(); }
    }
    public bool IsDragging { get; private set; }

    public CaptureSurface(CaptureSession session, CaptureWindow window)
    {
        _session = session; _window = window;
        Focusable = true; Cursor = CursorCross;
    }

    private CaptureSelectionHandle HandleAt(Point point) => Selection is { } selection
        ? CaptureSelectionAdjustmentPolicy.HitTest(selection, point.X, point.Y, tolerance: 7, cornerTolerance: 12)
        : CaptureSelectionHandle.None;

    internal CaptureSelectionBounds? Selection => _session.State.ActiveDisplay == _window.Display.Id ? _session.State.Selection : null;

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var size = new Rect(Bounds.Size);
        context.DrawImage(_window.Picture.Bitmap, size);
        if ((Selection ?? DetectedSelection) is not { Width: > 0, Height: > 0 } selection)
        {
            context.FillRectangle(ShadeBrush, size);
            // The hint chip at the top tells the user what to do.
            return;
        }
        var r = new Rect(selection.Left, selection.Top, selection.Width, selection.Height);
        using (context.PushClip(r))
        using (context.PushTransform(Matrix.CreateScale(_window.Scale.X, _window.Scale.Y)))
        {
            _window.Editor.Draw(context, _window.Picture);
        }
        context.FillRectangle(ShadeBrush, new Rect(0, 0, Bounds.Width, r.Top));
        context.FillRectangle(ShadeBrush, new Rect(0, r.Bottom, Bounds.Width, Math.Max(0, Bounds.Height - r.Bottom)));
        context.FillRectangle(ShadeBrush, new Rect(0, r.Top, r.Left, r.Height));
        context.FillRectangle(ShadeBrush, new Rect(r.Right, r.Top, Math.Max(0, Bounds.Width - r.Right), r.Height));
        var mode = Ui.ModeBrush(_session.Preset);
        SelectionOutline.Draw(context, r, mode, Selection is not null);
        var region = CaptureRegionPolicy.MapToPixels(Bounds.Width, Bounds.Height, r.X, r.Y, r.Width, r.Height,
            _window.Picture.Bitmap.PixelSize.Width, _window.Picture.Bitmap.PixelSize.Height);
        // Size tag in the mode colour; yellow takes dark text for contrast.
        var label = new FormattedText($"{region.Width} × {region.Height}", CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, SizeLabelTypeface, 12,
            _session.Preset == CaptureAction.Long ? DarkLabelBrush : Brushes.White);
        var tag = _window.SizeLabelBounds(r, Math.Ceiling(label.Width) + 14);
        if (tag.Width <= 0) return;
        context.DrawRectangle(mode, null, new RoundedRect(tag, 5));
        context.DrawText(label, tag.TopLeft + new Vector(7, 3));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var properties = e.GetCurrentPoint(this).Properties;
        if (properties.IsMiddleButtonPressed && _session.Preset is null)
        { _session.Finish(_window, CaptureAction.Pin); return; }
        if (!properties.IsLeftButtonPressed) return;
        Focus(); _window.Activate();
        _start = Clamp(e.GetPosition(this));
        _clickTarget = Selection is null ? DetectedSelection : null;
        _handle = HandleAt(_start);
        _original = Selection ?? default;
        if (_handle == CaptureSelectionHandle.None && Selection is { } selected &&
            new Rect(selected.Left, selected.Top, selected.Width, selected.Height).Contains(_start) &&
            _window.Editor.Begin(PixelPoint(_start), e.KeyModifiers.HasFlag(KeyModifiers.Shift), e.ClickCount > 1))
        {
            if (_window.Editor.Tool != AnnotationTool.Text) e.Pointer.Capture(this);
            e.Handled = true; return;
        }
        if (_handle == CaptureSelectionHandle.None) _window.ClearEditing();
        IsDragging = true;
        if (_handle == CaptureSelectionHandle.None) _session.Select(_window.Display.Id, null);
        e.Pointer.Capture(this); e.Handled = true;
        _window.Refresh();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var point = Clamp(e.GetPosition(this));
        if (_window.Editor.IsDrawing)
        {
            _window.Editor.Move(PixelPoint(point), e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            return;
        }
        if (!IsDragging)
        {
            _session.QueueDetection(_window, point);
            var handle = HandleAt(point);
            if (_lastCursorHandle != handle)
            {
                _lastCursorHandle = handle;
                Cursor = handle switch
                {
                    CaptureSelectionHandle.Left or CaptureSelectionHandle.Right => CursorSizeWE,
                    CaptureSelectionHandle.Top or CaptureSelectionHandle.Bottom => CursorSizeNS,
                    CaptureSelectionHandle.TopLeft => CursorTopLeft,
                    CaptureSelectionHandle.BottomRight => CursorBottomRight,
                    CaptureSelectionHandle.TopRight => CursorTopRight,
                    CaptureSelectionHandle.BottomLeft => CursorBottomLeft,
                    _ => CursorCross
                };
            }
            return;
        }
        UpdateSelection(point);
    }

    private void UpdateSelection(Point point)
    {
        var delta = point - _start;
        var x = (_handle is CaptureSelectionHandle.Left or CaptureSelectionHandle.TopLeft or CaptureSelectionHandle.BottomLeft
            ? _original.Left : _original.Right) + delta.X;
        var y = (_handle is CaptureSelectionHandle.Top or CaptureSelectionHandle.TopLeft or CaptureSelectionHandle.TopRight
            ? _original.Top : _original.Bottom) + delta.Y;
        var selection = _handle != CaptureSelectionHandle.None
            ? CaptureSelectionAdjustmentPolicy.Resize(_original, _handle, x, y, Bounds.Width, Bounds.Height, 1, 1)
            : new CaptureSelectionBounds(Math.Min(_start.X, point.X), Math.Min(_start.Y, point.Y), Math.Abs(point.X - _start.X), Math.Abs(point.Y - _start.Y));
        _session.Select(_window.Display.Id, selection);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_window.Editor.IsDrawing)
        {
            _window.Editor.End(PixelPoint(Clamp(e.GetPosition(this))), e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            e.Pointer.Capture(null); e.Handled = true; return;
        }
        if (!IsDragging) { e.Pointer.Capture(null); return; }
        var end = Clamp(e.GetPosition(this));
        if (_clickTarget is { } detected && Math.Abs(end.X - _start.X) < 3 && Math.Abs(end.Y - _start.Y) < 3)
            _session.Select(_window.Display.Id, detected, true);
        else if (_handle != CaptureSelectionHandle.None || end != _start || Selection is not null)
            UpdateSelection(end);
        _clickTarget = null;
        IsDragging = false; e.Pointer.Capture(null); _window.Refresh(); e.Handled = true;
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        IsDragging = false; _window.Refresh();
    }
    private Point Clamp(Point point) => new(Math.Clamp(point.X, 0, Math.Max(0, Bounds.Width)), Math.Clamp(point.Y, 0, Math.Max(0, Bounds.Height)));
    private AnnotationPoint PixelPoint(Point point)
    {
        var scale = _window.Scale;
        return new(scale.X > 0 ? point.X / scale.X : 0, scale.Y > 0 ? point.Y / scale.Y : 0);
    }
}
