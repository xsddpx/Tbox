using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Tbox.Desktop.Models;
using static Tbox.Desktop.Views.ShelfUi;

namespace Tbox.Desktop.Views;

// One persistent row for both the shelf and the detailed workspaces.
internal sealed class ShelfHeader : Grid
{
    private readonly MainWindow _owner;
    private readonly StackPanel _navigation = Row(), _tasks = Row(), _actions;
    private readonly List<Tab> _quick = [];
    private readonly Tab _home;
    private readonly Border _divider = Separator(), _actionsDivider = Separator(), _key = KeyCap(ShortcutLabels.Command + "K");
    private readonly SurfaceButton _capture, _record, _settings, _tools, _collapse;
    private readonly Border _attention = Dot();
    private bool _captureEnabled = true;

    internal ShelfHeader(MainWindow owner)
    {
        _owner = owner;
        _home = new Tab("暂存台", IconKind.Stack, () =>
        {
            if (owner.CurrentPage == MainPage.Shelf) owner.ShowShelf();
            else owner.Navigate(MainPage.Shelf);
        });
        _navigation.Spacing = 2;
        _navigation.Children.Add(_home);
        _navigation.Children.Add(_divider);
        _tasks.Spacing = 2;
        _capture = ShelfUi.Button("区域截图", IconKind.Capture, () => owner.RunTool(ShelfAction.Capture), caption: "截图");
        _record = ShelfUi.Button("区域录屏", IconKind.Record, () => owner.RunTool(ShelfAction.Record), caption: "录屏");
        // A pointer press moves focus to the button before Click. Snapshot the editor first.
        MainWindow.ToolFocus? pointerFocus = null;
        _tools = ShelfUi.Button("全部工具", IconKind.Grid, () => owner.OpenTools(pointerFocus), raised: true);
        _tools.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(_tools).Properties.IsLeftButtonPressed) pointerFocus = owner.CaptureToolFocus();
        }, RoutingStrategies.Tunnel);
        _tools.PointerCaptureLost += (_, _) => Dispatcher.UIThread.Post(() => pointerFocus = null);
        ToolTip.SetTip(_tools, $"全部工具 · {ShortcutLabels.Command}K");
        Parts(_tools).Children.Add(_key);
        _settings = ShelfUi.Button("设置", IconKind.Gear, () => owner.RunTool(ShelfAction.Settings), false);
        _collapse = ShelfUi.Button("收起为浮动工具条", IconKind.Collapse, owner.CollapseToBar, false);
        _actions = Row(_tasks, _capture, _record, _actionsDivider, new Grid { Children = { _tools, _attention } }, _settings, _collapse);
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

    private static Border Dot() => new()
    {
        Width = 7,
        Height = 7,
        CornerRadius = new CornerRadius(4),
        IsVisible = false,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false
    };

    internal void SetAttention(string? color)
    {
        _attention.IsVisible = color is not null;
        if (color is not null) _attention.Background = Brush.Parse(color);
    }

    internal void SelectPage(MainPage page)
    {
        _home.Select(page == MainPage.Shelf);
        foreach (var tab in _quick) tab.Select(tab.Tool!.Page == page && page != MainPage.Settings);
        Symbol(_settings).Stroke = page == MainPage.Settings ? Lime : Muted;
    }

    internal void Refresh(bool captureEnabled, ShelfTool[] shortcuts,
        (MainPage Page, string Label, IconKind Icon)[] activities)
    {
        var refit = _captureEnabled != captureEnabled;
        _captureEnabled = captureEnabled;
        var label = Caption(_capture);
        label.Text = captureEnabled ? "截图" : "截图已关";
        label.Foreground = captureEnabled ? ShelfUi.Text : Muted;
        AutomationProperties.SetName(_capture, captureEnabled ? "区域截图" : "截图已关，打开截图与贴图设置");
        ToolTip.SetTip(_capture, captureEnabled ? $"截图 · {ShortcutLabels.Capture}" : ShelfTool.EnableHint);
        ToolTip.SetTip(_record, captureEnabled ? "录屏" : ShelfTool.EnableHint);
        if (!_quick.Select(t => t.Tool).SequenceEqual(shortcuts))
        {
            refit = true;
            foreach (var tab in _quick) _navigation.Children.Remove(tab);
            _quick.Clear();
            _divider.IsVisible = shortcuts.Length != 0;
            foreach (var tool in shortcuts)
            {
                var tab = new Tab(tool.Title, tool.Icon, () => _owner.RunTool(tool.Action), tool);
                _quick.Add(tab);
                _navigation.Children.Add(tab);
            }
        }
        foreach (var tab in _quick)
        {
            var activity = activities.FirstOrDefault(a => a.Page == tab.Tool!.Page);
            tab.Update(captureEnabled, activity.Label);
        }
        var previousCount = _tasks.Children.Count;
        _tasks.Children.Clear();
        foreach (var (page, title, icon) in activities)
        {
            if (shortcuts.Any(t => t.Page == page)) continue;
            var button = ShelfUi.Button(title, icon, () => _owner.Navigate(page), false);
            button.Content = Glyph(icon, 16, Lime);
            _tasks.Children.Add(button);
        }
        SelectPage(_owner.CurrentPage);
        if (refit || previousCount != _tasks.Children.Count) Fit();
    }

    private static StackPanel Parts(SurfaceButton button) => (StackPanel)button.Content!;
    private static LineIcon Symbol(SurfaceButton button) => Parts(button).Children.OfType<LineIcon>().Single();
    private static TextBlock Caption(SurfaceButton button) => Parts(button).Children.OfType<TextBlock>().Single();
    private static double WidthOf(TextBlock text) => Math.Ceiling(new FormattedText(text.Text ?? "",
        System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
        new Typeface(text.FontFamily, text.FontStyle, text.FontWeight), text.FontSize, text.Foreground).Width);

    // Budget the labels independently. A visibility change doesn't update a parent panel's
    // DesiredSize until the next layout pass, so measuring the row repeatedly would over-collapse it.
    private void Fit()
    {
        if (!IsLoaded || Bounds.Width <= 0) return;
        static double Sides(Thickness t) => t.Left + t.Right;
        static double Divider(Border b) => b.Width + Sides(b.Margin);
        static double Gaps(StackPanel row, int count) => Math.Max(0, count - 1) * row.Spacing;
        static double IconWidth(SurfaceButton b) => Math.Max(b.MinWidth,
            Sides(b.Padding) + Sides(b.BorderThickness) + Symbol(b).Width);
        static double LabelWidth(SurfaceButton b) => Parts(b).Spacing + WidthOf(Caption(b));
        const double dragGap = 16;
        var fixedWidth = dragGap + _home.WidthWithLabel + Gaps(_navigation, 1 + _quick.Count + (_divider.IsVisible ? 1 : 0))
            + (_divider.IsVisible ? Divider(_divider) : 0) + Divider(_actionsDivider) + Gaps(_actions, _actions.Children.Count)
            + _tasks.Children.Sum(b => b.MinWidth) + Gaps(_tasks, _tasks.Children.Count)
            + IconWidth(_capture) + IconWidth(_record) + IconWidth(_tools) + _settings.MinWidth + _collapse.MinWidth;
        var commands = LabelWidth(_record);
        if (_captureEnabled) commands += LabelWidth(_capture);
        else fixedWidth += LabelWidth(_capture);
        var tools = LabelWidth(_tools);
        var key = WidthOf((TextBlock)_key.Child!) + Sides(_key.Padding) + Sides(_key.BorderThickness) + Parts(_tools).Spacing;
        var remaining = Bounds.Width - fixedWidth - _quick.Sum(tab => tab.WidthWithLabel);
        _key.IsVisible = remaining >= commands + tools + key;
        var showCommands = remaining >= commands + tools;
        Caption(_record).IsVisible = showCommands;
        Caption(_capture).IsVisible = showCommands || !_captureEnabled;
        var showIcons = remaining >= tools;
        if (!showIcons) remaining += _quick.Sum(tab => tab.Icon.Width + tab.Spacing);
        var compact = remaining < 0;
        if (compact) remaining += _quick.Sum(tab => WidthOf(tab.Title) - tab.Icon.Width);
        Caption(_tools).IsVisible = remaining >= tools;
        foreach (var tab in _quick)
        {
            tab.Icon.IsVisible = showIcons || compact;
            tab.Title.IsVisible = !compact;
        }
    }

    private sealed class Tab : Grid
    {
        internal ShelfTool? Tool { get; }
        internal LineIcon Icon { get; }
        internal TextBlock Title { get; }
        internal double Spacing => Parts(_button).Spacing;
        internal double WidthWithLabel => _button.Padding.Left + _button.Padding.Right + Icon.Width + Spacing + WidthOf(Title);
        private readonly SurfaceButton _button;
        private readonly Border _activity = Dot();
        private readonly Border _underline = new()
        {
            Height = 2,
            Background = Lime,
            CornerRadius = new CornerRadius(1),
            Margin = new Thickness(8, 0),
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false
        };

        internal Tab(string title, IconKind icon, Action run, ShelfTool? tool = null)
        {
            Tool = tool;
            Height = 46;
            _button = ShelfUi.Button(title, icon, run);
            _button.Padding = new Thickness(8, 4);
            _button.VerticalAlignment = VerticalAlignment.Center;
            Icon = Symbol(_button);
            Title = Caption(_button);
            _activity.Background = Lime;
            _activity.Margin = new Thickness(0, 5, 1, 0);
            Children.Add(_button);
            Children.Add(_underline);
            Children.Add(_activity);
        }

        internal void Select(bool selected)
        {
            _underline.IsVisible = selected;
            Icon.Stroke = Title.Foreground = selected ? Lime : Muted;
        }

        internal void Update(bool captureEnabled, string? activity)
        {
            var disabled = Tool!.RequiresCapture && !captureEnabled;
            _button.Opacity = disabled ? .65 : 1;
            _activity.IsVisible = activity is not null;
            var hint = disabled ? ShelfTool.EnableHint : activity ?? Tool.Title;
            ToolTip.SetTip(_button, hint);
            AutomationProperties.SetHelpText(_button, hint);
        }
    }
}
