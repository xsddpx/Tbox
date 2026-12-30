using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Tbox.Desktop.Models;
using static Tbox.Desktop.Views.ShelfUi;

namespace Tbox.Desktop.Views;

// The user owns this row. Activity can annotate an existing shortcut, never insert one.
internal sealed class ShelfHeader : Grid
{
    private readonly MainWindow _owner;
    private readonly StackPanel _navigation = Row(), _actions;
    private readonly List<ShelfShortcut> _quick = [];
    private readonly ShelfShortcut _home;
    private readonly Border _divider = Separator();
    private readonly SurfaceButton _settings, _tools;
    private sealed record Drag(IPointer Pointer, int Index, Point Start)
    {
        public bool Started { get; set; }
    }
    private Drag? _drag;
    private readonly Border _attention = new()
    {
        Width = 7,
        Height = 7,
        CornerRadius = new CornerRadius(4),
        IsVisible = false,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false
    };

    internal ShelfHeader(MainWindow owner)
    {
        _owner = owner;
        _home = new ShelfShortcut("暂存台", IconKind.Stack, () =>
        {
            if (owner.CurrentPage == MainPage.Shelf) owner.ShowShelf();
            else owner.Navigate(MainPage.Shelf);
        });
        _navigation.Spacing = 2;
        _navigation.Height = 46;
        _navigation.Children.Add(_home);
        _divider.IsVisible = false;
        _navigation.Children.Add(_divider);
        _navigation.AddHandler(PointerPressedEvent, BeginDrag, RoutingStrategies.Tunnel);
        _navigation.AddHandler(PointerMovedEvent, PreviewDrag, RoutingStrategies.Tunnel);
        _navigation.AddHandler(PointerReleasedEvent, Drop, RoutingStrategies.Tunnel);
        _navigation.PointerCaptureLost += (_, e) =>
        {
            if (e.Source == _navigation && e.Pointer == _drag?.Pointer) CancelDrag();
        };
        // A pointer press moves focus to the button before Click. Snapshot the editor first.
        MainWindow.ToolFocus? pointerFocus = null;
        _tools = ToolbarButton("全部工具", IconKind.Grid, () => owner.OpenTools(pointerFocus));
        _tools.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(_tools).Properties.IsLeftButtonPressed) pointerFocus = owner.CaptureToolFocus();
        }, RoutingStrategies.Tunnel);
        _tools.PointerCaptureLost += (_, _) => Dispatcher.UIThread.Post(() => pointerFocus = null);
        _settings = ToolbarButton("设置", IconKind.Gear, () => owner.RunTool(ShelfAction.Settings));
        var collapse = ToolbarButton("收起为浮动工具条", IconKind.Collapse, owner.CollapseToBar);
        _actions = Row(new Grid { Children = { _tools, _attention } }, _settings, collapse);
        _actions.Spacing = 2;
        ColumnDefinitions = new("Auto,*,Auto");
        Height = 46;
        Margin = new Thickness(14, 31, 14, 2);
        Children.Add(_navigation);
        Children.Add(At(Ui.WindowDragRegion(), column: 1));
        Children.Add(At(_actions, column: 2));
        Loaded += (_, _) => Fit();
        SizeChanged += (_, _) => Fit();
    }

    internal void SetAttention(string? color)
    {
        _attention.IsVisible = color is not null;
        if (color is not null) _attention.Background = Brush.Parse(color);
    }

    internal void SelectPage(MainPage page)
    {
        _home.Select(page == MainPage.Shelf);
        foreach (var shortcut in _quick) shortcut.Select(shortcut.Tool!.Page == page && page != MainPage.Settings);
        ((LineIcon)_settings.Content!).Stroke = page == MainPage.Settings ? Lime : Muted;
    }

    internal void Refresh(bool captureEnabled, ShelfTool[] shortcuts, IReadOnlyDictionary<MainPage, string> activities)
    {
        if (!_quick.Select(s => s.Tool).SequenceEqual(shortcuts))
        {
            CancelDrag();
            foreach (var shortcut in _quick) _navigation.Children.Remove(shortcut);
            _quick.Clear();
            foreach (var tool in shortcuts)
            {
                var shortcut = new ShelfShortcut(tool.Title, tool.Icon, () => _owner.RunTool(tool.Action), tool);
                _quick.Add(shortcut);
                _navigation.Children.Add(shortcut);
            }
            Fit();
        }
        foreach (var shortcut in _quick) shortcut.Update(captureEnabled, activities);
        var hint = string.Join("\n", activities.Values.Prepend($"全部工具 · {ShortcutLabels.Command}K"));
        ToolTip.SetTip(_tools, hint);
        AutomationProperties.SetHelpText(_tools, hint);
        SelectPage(_owner.CurrentPage);
    }

    private void Fit()
    {
        if (Bounds.Width <= 0) return;
        CancelDrag();
        // Reserve a drag target. Overflow stays in the same order at the top of All Tools.
        const double dragGap = 24;
        var fixedWidth = ShelfUi.ToolbarSize * (1 + _actions.Children.Count)
            + _actions.Spacing * (_actions.Children.Count - 1) + dragGap
            + _divider.Width + _divider.Margin.Left + _divider.Margin.Right + _navigation.Spacing;
        var slots = (int)((Bounds.Width - fixedWidth) / (ShelfUi.ToolbarSize + _navigation.Spacing));
        _divider.IsVisible = _quick.Count != 0 && slots > 0;
        for (var i = 0; i < _quick.Count; i++) _quick[i].IsVisible = i < slots;
    }

    private void BeginDrag(object? sender, PointerPressedEventArgs e)
    {
        if (_quick.Count < 2 || e.GetCurrentPoint(_navigation).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
        var point = e.GetPosition(_navigation);
        var index = _quick.FindIndex(s => s.IsVisible && s.Bounds.Contains(point));
        if (index >= 0) _drag = new Drag(e.Pointer, index, point);
    }

    // Let the button handle an ordinary click. Take capture only once the user drags,
    // so dropping an icon never runs its command, even if it lands back on itself.
    private void PreviewDrag(object? sender, PointerEventArgs e)
    {
        if (_drag is not { } drag || e.Pointer != drag.Pointer) return;
        if (!e.GetCurrentPoint(_navigation).Properties.IsLeftButtonPressed) { CancelDrag(); return; }
        var point = e.GetPosition(_navigation);
        var dx = point.X - drag.Start.X;
        var source = _quick[drag.Index];
        if (!drag.Started)
        {
            if (Math.Abs(dx) < 5) return;
            drag.Started = true;
            e.Pointer.Capture(_navigation);
            source.ZIndex = 1;
            source.Opacity = .75;
        }
        var target = DropIndex(point);
        var step = ToolbarSize + _navigation.Spacing;
        for (var i = 0; i < _quick.Count; i++)
        {
            var offset = target < 0 ? 0 : i == drag.Index ? dx :
                i > drag.Index && i <= target ? -step : i < drag.Index && i >= target ? step : 0;
            _quick[i].RenderTransform = offset == 0 ? null : new TranslateTransform(offset, 0);
        }
        e.Handled = true;
    }

    private int DropIndex(Point point) => _quick.FindIndex(s => s.IsVisible &&
        s.Bounds.Inflate(new Thickness(_navigation.Spacing / 2, 0)).Contains(point));

    private void Drop(object? sender, PointerReleasedEventArgs e)
    {
        if (_drag is not { } drag || e.Pointer != drag.Pointer) return;
        var target = DropIndex(e.GetPosition(_navigation));
        if (!CancelDrag()) return;
        e.Handled = true;
        if (target >= 0 && target != drag.Index)
            _owner.MoveShortcut(_quick[drag.Index].Tool!.Action, _quick[target].Tool!.Action);
    }

    internal bool CancelDrag()
    {
        var drag = _drag;
        _drag = null;
        if (drag is not { Started: true }) return false;
        _quick[drag.Index].ZIndex = 0;
        _quick[drag.Index].Opacity = 1;
        foreach (var shortcut in _quick) shortcut.RenderTransform = null;
        if (drag.Pointer.Captured == _navigation) drag.Pointer.Capture(null);
        return true;
    }
}
