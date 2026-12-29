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
    private readonly StackPanel _list = new() { Spacing = 8, Margin = new Thickness(0, 0, 8, 12) };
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
        var info = Label("全部工具", 18, bold: true);
        var escape = Button("退出搜索", IconKind.Close, owner.BackFromTools, false);
        escape.Content = KeyCap("Esc");
        var header = new Grid
        {
            ColumnDefinitions = new("Auto,Auto,*,Auto"),
            ColumnSpacing = 9,
            Margin = new Thickness(0, 0, 0, 8),
            Children = { info, At(Glyph(IconKind.Search, 19, Muted), column: 1), At(_search, column: 2), At(escape, column: 3) }
        };
        _scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _list };
        var note = Label("收藏的工具排在前面，前 3 项也会显示在浮动条上。", 12, Muted);
        note.Margin = new Thickness(0, 8, 0, 0);
        Content = new Grid
        {
            RowDefinitions = new("Auto,*,Auto"),
            Margin = new Thickness(26, 8, 22, 17),
            MaxWidth = 1080,
            Children = { header, At(_scroll, 1), At(note, 2) }
        };
        _search.TextChanged += (_, _) => Refresh();
    }

    public IEnumerable<ShelfTool> Favorites()
    {
        foreach (var id in (_controller.Settings.FavoriteTools ?? []).Distinct(StringComparer.Ordinal))
            if (_tools.FirstOrDefault(t => t.Action.ToString() == id) is { } tool) yield return tool;
    }

    internal void Open()
    {
        _search.Text = "";
        _lastContent = null;
        _scroll.Offset = default;
        Refresh();
        Dispatcher.UIThread.Post(() => { if (IsLoaded) _search.Focus(); }, DispatcherPriority.Loaded);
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
                star.Content = Glyph(IconKind.Star, 15, favorite ? Lime : Muted);
                var entry = new SurfaceButton(tool.Title, () => Execute(tool))
                {
                    Padding = new Thickness(9, 9, 0, 9),
                    CornerRadius = new CornerRadius(9),
                    IsEnabled = !tool.RequiresCapture || enabled,
                    Content = Row(Glyph(tool.Icon, 17, Muted), Label(tool.Title))
                };
                if (!entry.IsEnabled) ToolTip.SetTip(entry, "请先在「截图与贴图」中启用模块");
                if (_owner.Attention(tool.Page) is { } attention && entry.Content is StackPanel content)
                    content.Children.Add(new Border { Width = 6, Height = 6, Background = Brush.Parse(attention), CornerRadius = new CornerRadius(3) });
                var host = new Border
                {
                    CornerRadius = new CornerRadius(11),
                    Background = ShelfUi.Panel,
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

    private void Execute(ShelfTool tool)
    {
        if (tool.RequiresCapture && !_controller.Settings.ScreenPasteEnabled)
        {
            _owner.Navigate(MainPage.Capture);
            return;
        }
        _controller.Run(() => _owner.Shelf.RunToolAsync(tool.Action, fromTools: true));
    }

    private void Highlight(bool scroll)
    {
        for (var i = 0; i < _buttons.Count; i++)
            _buttons[i].Host.BorderBrush = i == _active ? Lime : Brushes.Transparent;
        if (scroll && _buttons.Count != 0) _buttons[_active].Host.BringIntoView();
    }

    internal void HandleKey(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { e.Handled = true; _owner.BackFromTools(); return; }
        if (!_search.IsFocused || _buttons.Count == 0 || e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Enter) { e.Handled = true; Execute(_buttons[_active].Tool); return; }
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
