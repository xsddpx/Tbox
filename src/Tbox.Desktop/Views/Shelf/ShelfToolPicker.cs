using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Tbox.Desktop.Models;
using static Tbox.Desktop.Views.ShelfUi;

namespace Tbox.Desktop.Views;

internal sealed class ShelfToolPicker : UserControl
{
    private readonly MainWindow _owner;
    private readonly DesktopController _controller;
    private readonly ShelfTool[] _tools;
    private readonly TextBox _search = new()
    {
        Watermark = "搜索工具或操作",
        FontSize = 16,
        BorderThickness = default,
        Background = Brushes.Transparent,
        Padding = new Thickness(8, 7),
        VerticalContentAlignment = VerticalAlignment.Center,
        MinHeight = 38
    };
    private readonly StackPanel _list = new() { Spacing = 5, Margin = new Thickness(0, 0, 8, 6) };
    private readonly ScrollViewer _scroll;
    private readonly List<(ShelfTool Tool, Border Host)> _buttons = [];
    private int _active;
    private string? _lastContent;

    internal ShelfToolPicker(MainWindow owner, DesktopController controller)
    {
        _owner = owner;
        _controller = controller;
        _tools = ShelfTools.ForPlatform(controller.SupportsQuickLook, controller.WindowTopmost is not null);
        AutomationProperties.SetName(_search, "搜索工具或操作");
        AutomationProperties.SetName(this, "全部工具");
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        var escape = Button("退出搜索", IconKind.Close, () => owner.CloseTools(), false);
        escape.Content = KeyCap("Esc");
        var header = new Border
        {
            Background = ShelfUi.Canvas,
            BorderBrush = Stroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Margin = new Thickness(0, 0, 0, 8),
            Padding = new Thickness(12, 2, 4, 2),
            Child = new Grid
            {
                ColumnDefinitions = new("Auto,*,Auto"),
                ColumnSpacing = 5,
                Children = { Glyph(IconKind.Search, 19, Muted), At(_search, column: 1), At(escape, column: 2) }
            }
        };
        _scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _list };
        var note = Label("点星标可把工具放到最前。顶部最多显示 3 个收藏，截图、录屏和设置单独保留。", 12, Muted);
        note.Margin = new Thickness(0, 8, 0, 0);
        var shade = new Border { Background = Brush.Parse("#93090911") };
        shade.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            owner.CloseTools();
        };
        var dialog = new Border
        {
            Background = ShelfUi.Panel,
            BorderBrush = Stroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Margin = new Thickness(20, 38, 20, 24),
            MaxWidth = 620,
            MaxHeight = 600,
            Padding = new Thickness(14),
            Child = new Grid
            {
                RowDefinitions = new("Auto,*,Auto"),
                Children = { header, At(_scroll, 1), At(note, 2) }
            }
        };
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Content = new Grid { Children = { shade, dialog } };
        _search.TextChanged += (_, _) => Refresh();
    }

    public IEnumerable<ShelfTool> Favorites()
    {
        foreach (var id in ShelfTools.FavoriteIds(_controller.Settings.FavoriteTools))
            if (_tools.FirstOrDefault(t => t.Action.ToString() == id) is { } tool) yield return tool;
    }

    internal void Open()
    {
        _search.Text = "";
        _lastContent = null;
        _scroll.Offset = default;
        Refresh();
        Dispatcher.UIThread.Post(() => { if (IsLoaded && _owner.ToolsOpen) _search.Focus(); }, DispatcherPriority.Loaded);
    }

    internal void Refresh()
    {
        var query = _search.Text?.Trim() ?? "";
        var favorites = Favorites().ToArray();
        var enabled = _controller.Settings.ScreenPasteEnabled;
        var key = query + "|" + enabled + "|" + string.Join(',', favorites.Select(t => t.Action))
            + "|" + string.Join(',', _tools.Select(t => _owner.Attention(t.Page)));
        if (_lastContent == key) return;
        _lastContent = key;
        var offset = _scroll.Offset;
        _active = 0; _buttons.Clear(); _list.Children.Clear();
        var matches = _tools.Where(t => t.Matches(query));
        if (query.Length > 0)
            Group("搜索结果", matches.OrderByDescending(t => t.Title.Equals(query, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(t => t.Title.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(favorites.Contains));
        else
        {
            if (favorites.Length > 0) Group("收藏", favorites);
            foreach (var group in matches.Except(favorites).GroupBy(t => t.Category)) Group(group.Key, group);
        }
        if (_buttons.Count == 0) _list.Children.Add(Label("没有匹配的工具", 14, Muted));
        _scroll.Offset = query.Length == 0 ? offset : default;
        Highlight(false);

        void Group(string name, IEnumerable<ShelfTool> tools)
        {
            var section = Label(name, 12, Muted);
            section.Margin = new Thickness(4, 6, 0, 0);
            var grid = new UniformGrid { Columns = 3 };
            foreach (var tool in tools)
            {
                var favorite = favorites.Contains(tool);
                var star = Button((favorite ? "取消收藏" : "收藏") + tool.Title, IconKind.Star,
                    () => _controller.Run(() => _controller.ToggleFavoriteToolAsync(tool.Action)), false);
                star.Content = Glyph(favorite ? IconKind.Favorite : IconKind.Star, 15, favorite ? Lime : Muted);
                var entry = new SurfaceButton(tool.Title, () => _owner.RunTool(tool.Action))
                {
                    Padding = new Thickness(8, 7, 0, 7),
                    CornerRadius = new CornerRadius(9),
                    Content = Row(Glyph(tool.Icon, 17, Muted), Label(tool.Title))
                };
                entry.Resources["ButtonBackgroundPointerOver"] = Brush.Parse(DesignTokens.Hover);
                entry.Resources["ButtonBackgroundPressed"] = Brush.Parse(DesignTokens.ActiveSurface);
                star.Resources["ButtonBackgroundPointerOver"] = Brush.Parse(DesignTokens.Hover);
                if (tool.RequiresCapture && !enabled)
                {
                    ToolTip.SetTip(entry, ShelfTool.EnableHint);
                    entry.Content = Row(Glyph(tool.Icon, 17, Muted), Label(tool.Title), Label("已关", 12, Muted));
                }
                if (_owner.Attention(tool.Page) is { } attention && entry.Content is StackPanel content)
                    content.Children.Add(new Border { Width = 6, Height = 6, Background = Brush.Parse(attention), CornerRadius = new CornerRadius(3) });
                var host = new Border
                {
                    CornerRadius = new CornerRadius(11),
                    Background = Raised,
                    Margin = new Thickness(3),
                    BorderBrush = Brushes.Transparent,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(1),
                    Child = new Grid { ColumnDefinitions = new("*,Auto"), Children = { entry, At(star, column: 1) } }
                };
                grid.Children.Add(host);
                _buttons.Add((tool, host));
            }
            if (grid.Children.Count == 0) return;
            _list.Children.Add(section);
            _list.Children.Add(grid);
        }
    }

    private void Highlight(bool scroll)
    {
        for (var i = 0; i < _buttons.Count; i++)
            _buttons[i].Host.BorderBrush = i == _active ? Lime : Brushes.Transparent;
        if (scroll && _buttons.Count != 0) _buttons[_active].Host.BringIntoView();
    }

    internal void HandleKey(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; _owner.CloseTools(); return; }
        if (!_search.IsFocused || _buttons.Count == 0 || e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Enter) { e.Handled = true; _owner.RunTool(_buttons[_active].Tool.Action); return; }
        var delta = e.Key switch
        {
            Key.Up => -1,
            Key.Down => 1,
            Key.Left when string.IsNullOrEmpty(_search.Text) => -1,
            Key.Right when string.IsNullOrEmpty(_search.Text) => 1,
            _ => 0
        };
        if (delta == 0) return;
        _active = (_active + delta + _buttons.Count) % _buttons.Count;
        e.Handled = true;
        Highlight(true);
    }
}
