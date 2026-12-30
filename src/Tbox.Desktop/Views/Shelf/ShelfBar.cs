using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Tbox.Desktop.Models;
using static Tbox.Desktop.Views.ShelfUi;

namespace Tbox.Desktop.Views;

// A separate tool window keeps the user's original window size, monitor and workspace untouched.
internal sealed class ShelfBar : Window
{
    private readonly MainWindow _owner;
    private readonly DesktopController _controller;
    private readonly StackPanel _row = Row();
    private readonly DispatcherTimer _hide = new() { Interval = TimeSpan.FromMilliseconds(900) };
    private bool _small, _positioned, _dragging, _keyboardNavigation;
    private string? _key;
    private readonly Bitmap _logo = Ui.Brand();

    public ShelfBar(MainWindow owner, DesktopController controller)
    {
        _owner = owner;
        _controller = controller;
        Title = "Tbox · 浮动工具条";
        SystemDecorations = SystemDecorations.None;
        RequestedThemeVariant = ThemeVariant.Dark;
        ShowInTaskbar = false; ShowActivated = false; Topmost = true; CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        _row.Spacing = 2;
        Content = new Border
        {
            CornerRadius = new CornerRadius(17),
            BorderBrush = Stroke,
            BorderThickness = new Thickness(1),
            Background = ShelfUi.Canvas,
            Padding = new Thickness(7),
            Child = _row
        };
        _hide.Tick += (_, _) =>
        {
            _hide.Stop();
            if (IsVisible && !IsPointerOver && !_dragging && !(_keyboardNavigation && IsKeyboardFocusWithin) && _controller.Settings.ShelfBarAutoHide)
            { _small = true; Sync(); }
        };
        PointerEntered += (_, _) => { _hide.Stop(); if (_small) { _small = false; Sync(); } };
        PointerExited += (_, _) => Schedule();
        GotFocus += (_, e) => _keyboardNavigation = e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
        Deactivated += (_, _) => { _keyboardNavigation = false; Schedule(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Hide(); } };
        Closed += (_, _) => { _hide.Stop(); _logo.Dispose(); };
        PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty && !IsVisible) _hide.Stop(); };
    }

    internal void Present()
    {
        _small = false;
        Sync();
        if (!_positioned && Screens.ScreenFromWindow(_owner) is { } screen)
        {
            var area = screen.WorkingArea;
            Position = new PixelPoint(area.X + Math.Max(0, (area.Width - (int)(360 * screen.Scaling)) / 2),
                area.Y + (int)(18 * screen.Scaling));
            _positioned = true;
        }
        Show();
        Schedule();
        Dispatcher.UIThread.Post(Constrain, DispatcherPriority.Loaded);
    }

    private void Schedule()
    {
        _hide.Stop();
        if (IsVisible && _controller.Settings.ShelfBarAutoHide) _hide.Start();
    }

    internal void Sync()
    {
        if (!_controller.Settings.ShelfBarAutoHide) _small = false;
        // Preserve the original floating bar until the user customizes favorites.
        var favorites = _controller.Settings.FavoriteTools is null ? [] : _owner.Tools.Favorites().Take(3).ToArray();
        var actions = favorites.Length == 0 ? new[] { ShelfAction.Capture, ShelfAction.Record, ShelfAction.Import }
            : favorites.Select(tool => tool.Action).ToArray();
        var activities = _owner.Activities().ToArray();
        var key = $"{_small}|{_owner.Shelf.Session.Items.Count}|{_controller.Settings.ScreenPasteEnabled}|" +
            string.Join(',', actions) + string.Join(',', activities.Select(a => a.Label));
        if (key == _key) return;
        _key = key;
        _row.Children.Clear();
        var home = ShelfUi.Button("展开暂存台", IconKind.Expand, () => Open(MainPage.Shelf), false);
        var image = new Image { Source = _logo, Width = 27, Height = 27 };
        home.Content = _small ? image : Row(image, Label("暂存台", 13, bold: true), Label(_owner.Shelf.Session.Items.Count.ToString(), 12, Lime));
        if (!_small)
        {
            var grip = Ui.WindowDragRegion(Glyph(IconKind.Grip, 16, Muted));
            grip.Height = 32;
            grip.Cursor = new Cursor(StandardCursorType.SizeAll);
            grip.AddHandler(PointerPressedEvent, (_, e) =>
                _dragging = e.GetCurrentPoint(grip).Properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed,
                Avalonia.Interactivity.RoutingStrategies.Tunnel);
            grip.PointerCaptureLost += (_, _) => { _dragging = false; Constrain(); Schedule(); };
            _row.Children.Add(grip);
        }
        _row.Children.Add(home);
        if (_small) return;
        _row.Children.Add(Separator());
        foreach (var action in actions)
        {
            var tool = ShelfTools.Get(action);
            var run = ShelfUi.Button(tool.Title, tool.Icon, () =>
            {
                if (action is not (ShelfAction.Capture or ShelfAction.Long or ShelfAction.Record or ShelfAction.PastePin))
                    Open(MainPage.Shelf);
                _controller.Run(() => _owner.Shelf.RunToolAsync(action, fromTools: true));
            }, false);
            if (tool.RequiresCapture && !_controller.Settings.ScreenPasteEnabled)
            {
                ToolTip.SetTip(run, ShelfTool.EnableHint);
                run.Opacity = .65;
            }
            _row.Children.Add(run);
        }
        foreach (var task in activities)
        {
            var button = ShelfUi.Button(task.Label, task.Icon, () => Open(task.Page), false);
            button.Content = Glyph(task.Icon, 16, Lime);
            _row.Children.Add(button);
        }
        _row.Children.Add(ShelfUi.Button("全部工具", IconKind.Grid, () =>
        {
            Open(MainPage.Shelf);
            _owner.OpenTools();
        }, false));
        _row.Children.Add(ShelfUi.Button("隐藏浮动工具条", IconKind.Close, Hide, false));
        Dispatcher.UIThread.Post(Constrain, DispatcherPriority.Loaded);
    }

    private void Open(MainPage page) => _controller.ShowMain(page);

    private void Constrain()
    {
        if (!IsVisible || _dragging || (Screens.ScreenFromWindow(this) ?? Screens.Primary) is not { } screen) return;
        var area = screen.WorkingArea;
        var right = Math.Max(area.X, area.Right - (int)Math.Ceiling(Bounds.Width * screen.Scaling));
        var bottom = Math.Max(area.Y, area.Bottom - (int)Math.Ceiling(Bounds.Height * screen.Scaling));
        int Snap(int value, int start, int end) =>
            value < start + 14 * screen.Scaling ? start : value > end - 14 * screen.Scaling ? end : value;
        Position = new PixelPoint(Snap(Position.X, area.X, right), Snap(Position.Y, area.Y, bottom));
    }
}
