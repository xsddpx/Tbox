using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Tbox.Core;
using Tbox.Desktop.Models;
using static Tbox.Desktop.Views.ShelfUi;

namespace Tbox.Desktop.Views;

internal sealed partial class ShelfView
{
    private Control Library()
    {
        _selected.RemoveWhere(id => Session.Get(id) is null);
        var items = Session.Items.Where(item => _choosing is null || Supports(item, _choosing.Value)).ToList();
        var pages = Math.Max(1, (items.Count + PageSize - 1) / PageSize);
        _page = Math.Clamp(_page, 0, pages - 1);
        var title = _choosing is { } op ? $"选择素材 · {ShelfTools.Get(op).Title}" : $"{ShelfTools.Get(ShelfAction.Library).Title}  /  {items.Count}";
        var tools = Row();
        var multi = _choosing is null;
        if (multi)
        {
            var resize = Button($"缩放 {_selected.Count} 张", IconKind.ImageResize, () =>
                _controller.Run(() => ResizeAsync(items.Where(i => _selected.Contains(i.Id)).ToList())), primary: true);
            resize.IsEnabled = _selected.Count > 0 && _selected.All(id => Session.Get(id)?.CanResize == true);
            var remove = Button("移除所选", IconKind.Trash, () => Remove(_selected.ToArray()), false);
            remove.IsEnabled = _selected.Count > 0;
            var all = Button(_selected.Count > 0 ? "取消选择" : "选择图片", IconKind.Check, () =>
            {
                if (_selected.Count > 0) _selected.Clear();
                else _selected.UnionWith(items.Where(i => i.CanResize).Select(i => i.Id));
                Draw();
            });
            tools.Children.AddRange([all, resize, remove]);
        }
        tools.Children.Add(Button("添加素材", IconKind.Plus, () => Show(Display.Add), false));
        if (pages > 1)
        {
            var previous = Button("上一页", IconKind.Left, () => { _page--; Draw(); }, false);
            previous.IsEnabled = _page > 0;
            var next = Button("下一页", IconKind.Chevron, () => { _page++; Draw(); }, false);
            next.IsEnabled = _page + 1 < pages;
            tools.Children.AddRange([previous, Label($"{_page + 1}/{pages}", 12, Muted), next]);
        }
        tools.Spacing = 3;
        var header = new Grid
        {
            ColumnDefinitions = new("*,Auto"),
            Margin = new Thickness(0, 0, 0, 12),
            Children = { Label(title, 18, bold: true), At(tools, column: 1) }
        };
        var tiles = new UniformGrid { Columns = 4, Rows = 3, Background = Brushes.Transparent };
        var tileItems = new Dictionary<Control, ShelfItem>();
        foreach (var item in items.Skip(_page * PageSize).Take(PageSize))
        {
            var active = _selected.Contains(item.Id);
            var titleLabel = Label(item.Name, 12.5, active ? Lime : ShelfUi.Text, true);
            var details = Label(item.Text is { } text ? $"{text.Length} 个字符" : "读取中…", 11, Muted);
            var card = new SurfaceButton("打开 " + item.Name, () =>
            {
                if (_dragging) return;
                Session.Select(item.Id);
                var pending = _choosing;
                Home();
                if (pending is { } action) _controller.Run(() => RunToolAsync(action));
            })
            {
                VerticalAlignment = VerticalAlignment.Stretch,
                Background = active ? ShelfUi.Raised : ShelfUi.Panel,
                BorderBrush = active ? Lime : Stroke,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(6),
                CornerRadius = new CornerRadius(12),
                Content = new Grid
                {
                    RowDefinitions = new("*,Auto,Auto"),
                    RowSpacing = 2,
                    Children = { Artwork(item, false, details), At(titleLabel, 1), At(details, 2) }
                }
            };
            card.Resources["ButtonBackgroundPointerOver"] = ShelfUi.Raised;
            card.Resources["ButtonBorderBrushPointerOver"] = Lime;
            var tile = new Grid { Margin = new Thickness(4), Children = { card } };
            if (multi)
            {
                var check = Button((active ? "取消选择 " : "选择 ") + item.Name, active ? IconKind.Check : IconKind.Ellipse,
                    () => { Toggle(item.Id); Draw(); }, false, primary: active);
                check.HorizontalAlignment = HorizontalAlignment.Right; check.VerticalAlignment = VerticalAlignment.Top;
                check.Margin = new Thickness(5); check.MinWidth = check.MinHeight = 28; check.Padding = new Thickness(4);
                check.Background = active ? DesignTokens.Fill : Brush.Parse("#D0202029");
                tile.Children.Add(check);
                card.AddHandler(PointerPressedEvent, (_, e) =>
                {
                    if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift)) == 0) return;
                    e.Handled = true; Toggle(item.Id); Draw();
                }, RoutingStrategies.Tunnel);
                WireDrag(card, item);
            }
            tiles.Children.Add(tile);
            tileItems.Add(tile, item);
        }
        var body = new Grid { Children = { tiles } };
        if (items.Count == 0)
        {
            var empty = new StackPanel
            {
                Spacing = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    Label(multi ? "暂存台是空的" : "暂时没有适用的素材", 15, Muted),
                    Button(_choosing == ShelfAction.Translate ? "输入文字" : "选择文件…", IconKind.Plus, () =>
                    {
                        if (_choosing == ShelfAction.Translate) Edit(null);
                        else _controller.Run(PickAsync);
                    }, primary: true)
                }
            };
            body.Children.Add(empty);
        }
        if (multi) WireMarquee(body, tiles, tileItems);
        return new Grid
        {
            RowDefinitions = new("Auto,*"),
            Margin = new Thickness(20, 4, 20, 12),
            Children = { header, At(body, 1) }
        };
    }

    private void Toggle(Guid id)
    {
        if (!_selected.Add(id)) _selected.Remove(id);
    }

    private void WireMarquee(Grid body, UniformGrid tiles, IReadOnlyDictionary<Control, ShelfItem> entries)
    {
        var band = new Border
        {
            IsHitTestVisible = false,
            BorderThickness = new Thickness(1),
            BorderBrush = Lime,
            Background = Brush.Parse("#25CEF78C"),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsVisible = false
        };
        body.Children.Add(band);
        Point? origin = null;
        tiles.PointerPressed += (_, e) =>
        {
            if (e.Source != tiles || !e.GetCurrentPoint(tiles).Properties.IsLeftButtonPressed) return;
            e.Pointer.Capture(tiles); origin = e.GetPosition(tiles); e.Handled = true;
        };
        tiles.PointerMoved += (_, e) =>
        {
            if (origin is not { } start) return;
            var area = new Rect(start, e.GetPosition(tiles)).Normalize();
            band.Margin = new Thickness(area.X, area.Y, 0, 0); band.Width = area.Width; band.Height = area.Height; band.IsVisible = true;
        };
        tiles.PointerReleased += (_, e) =>
        {
            if (origin is not { } start) return;
            var area = new Rect(start, e.GetPosition(tiles)).Normalize();
            origin = null; e.Pointer.Capture(null); e.Handled = true;
            if (e.KeyModifiers == KeyModifiers.None) _selected.Clear();
            foreach (var (control, item) in entries)
                if (area.Intersects(control.Bounds)) _selected.Add(item.Id);
            Draw();
        };
        tiles.PointerCaptureLost += (_, _) => { origin = null; band.IsVisible = false; };
    }

    private Control AddMenu() => Menu("添加素材", [
        Button("选择图片或视频…", IconKind.OpenFile, () => _controller.Run(PickAsync), primary: true),
        Button("粘贴剪贴板内容", IconKind.Import, () => _controller.Run(PasteAsync), raised: true),
        Button("输入文字", IconKind.Text, () => Edit(null), raised: true),
        Button("选择文件夹批量缩放…", IconKind.FolderAdd, () => _controller.Run(PickDirectoryAsync), raised: true)
    ]);

    private Control More()
    {
        if (Session.Current is not { } item) return Empty();
        var entries = new List<Control>
        {
            Button("放大预览", IconKind.Eye, () => _controller.Run(() => PreviewAsync(item)), raised: true),
            Button(item.Kind is ShelfKind.Animation or ShelfKind.Video ? "复制文件" : "复制", IconKind.Copy,
                () => _controller.Run(() => CopyAsync(item)), raised: true),
            Button("素材信息", IconKind.Info, () => Show(Display.Info), raised: true),
            Button("另存为…", IconKind.Save, () => _controller.Run(() => SaveAsync(item)), primary: item.Temporary, raised: !item.Temporary)
        };
        if (item.Kind == ShelfKind.Animation && item.CanResize)
            entries.Add(Button("图片缩放", IconKind.ImageResize, () => _controller.Run(() => ResizeAsync([item])), raised: true));
        if (Session.Get(item.Parent) is { } parent)
            entries.Add(Button("查看原素材", IconKind.Stack, () => { Session.Select(parent.Id); Home(); }, raised: true));
        entries.Add(Button("从暂存台移除", IconKind.Trash, () => Remove([item.Id]), raised: true));
        return Menu(item.Name, entries);
    }

    private Control Info()
    {
        if (Session.Current is not { } item) return Empty();
        var type = item.Kind switch
        {
            ShelfKind.Text => $"文字 · {item.Text!.Length} 个字符",
            ShelfKind.Video => "视频",
            ShelfKind.Animation => "动图",
            _ => "图片"
        };
        var location = item.Temporary ? "尚未另存，退出会清除" : item.FilePath ?? "仅保留在本次会话";
        var source = Session.Get(item.Parent)?.Name;
        var lines = new List<Control> { Label(item.Name, 15, bold: true), Label(type, 13, Muted) };
        if (source is not null) lines.Add(Label("来自 " + source, 13, Muted));
        if (item.FilePath is { } path)
        {
            try
            {
                var file = new FileInfo(path);
                lines.Add(Label(file.Exists ? $"{file.Length:N0} 字节   ·   {file.LastWriteTime:yyyy-MM-dd HH:mm}" : "文件已移动或删除", 13, Muted));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        var pathLabel = Label(location, 13, Muted);
        pathLabel.TextWrapping = TextWrapping.Wrap;
        lines.Add(pathLabel);
        lines.Add(Button("返回更多操作", IconKind.Back, () => Show(Display.More), raised: true));
        return Menu("素材信息", lines);
    }

    private static Control Menu(string heading, IEnumerable<Control> entries)
    {
        var list = new StackPanel { MaxWidth = 420, Spacing = 9, Margin = new Thickness(18, 12) };
        var label = Label(heading, 18, bold: true);
        label.HorizontalAlignment = HorizontalAlignment.Center; label.Margin = new Thickness(0, 0, 0, 6);
        list.Children.Add(label);
        foreach (var entry in entries) { entry.MinHeight = 40; list.Children.Add(entry); }
        return new ScrollViewer { Content = list, VerticalContentAlignment = VerticalAlignment.Center, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    private bool HasDraft => !string.IsNullOrWhiteSpace(_draft) && _draft != Session.Get(_editing)?.Text;

    private void Edit(ShelfItem? item)
    {
        if (!HasDraft) { _editing = item?.Id; _draft = item?.Text; }
        else if (item?.Id != _editing) _owner.SetStatus("已恢复未完成的文字。加入暂存台或取消后，可编辑其他文字。");
        Show(Display.Editor);
    }

    private Control TextEditor()
    {
        _editor = new TextBox
        {
            Watermark = "输入或粘贴文字",
            Text = _draft,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Padding = new Thickness(18),
            FontSize = 16,
            CornerRadius = new CornerRadius(14),
            VerticalAlignment = VerticalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top
        };
        AutomationProperties.SetName(_editor, "暂存文字");
        var save = Button(_editing is null ? "加入暂存台" : "保留为新文字", IconKind.Stack, () =>
        {
            if (!AddText(_draft ?? "", "文字片段", _editing)) return;
            _draft = null; _editing = null;
        }, primary: true);
        save.IsEnabled = !string.IsNullOrWhiteSpace(_draft);
        _editor.TextChanging += (sender, _) =>
        {
            if (sender != _editor) return;
            _draft = _editor.Text; save.IsEnabled = !string.IsNullOrWhiteSpace(_draft);
        };
        var finish = Row(Button("取消", IconKind.Close, () => { _draft = null; _editing = null; Home(); }), save);
        finish.HorizontalAlignment = HorizontalAlignment.Right;
        return new Grid
        {
            RowDefinitions = new("Auto,*,Auto"),
            RowSpacing = 14,
            Margin = new Thickness(28, 12, 28, 20),
            Children = { Label("文字片段", 18, bold: true), At(_editor, 1), At(finish, 2) }
        };
    }

    private readonly Dictionary<HotkeyAction, TextBlock> _shortcutLabels = [];

    // A shortcut can change while the shelf is behind general preferences.
    // Update the key caps in place to keep the focused link and its scroll position.
    internal void RefreshShortcutLabels()
    {
        foreach (var (action, label) in _shortcutLabels) label.Text = ShortcutLabels.Label(action);
    }

    private Control Shortcuts()
    {
        var command = ShortcutLabels.Command;
        var rows = new List<Control>();
        void Shortcut(string label, string keys, HotkeyAction? shortcut = null)
        {
            var cap = KeyCap(keys);
            var content = new Grid { ColumnDefinitions = new("*,Auto"), Children = { Label(label), At(cap, column: 1) } };
            if (shortcut is { } target)
            {
                _shortcutLabels[target] = (TextBlock)cap.Child!;
                rows.Add(new SurfaceButton("设置" + label, () => _owner.ShowShortcut(target))
                { Content = content, Background = ShelfUi.Panel, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 5) });
            }
            else rows.Add(new Border { Padding = new Thickness(12, 5), Child = content });
        }
        Shortcut("切换素材", "←    →");
        Shortcut("播放或预览", "Space");
        Shortcut("粘贴到暂存台", command + "V");
        Shortcut("复制素材", command + "C");
        Shortcut("另存为", command + "S");
        Shortcut("移除当前素材", "Delete");
        Shortcut("全选素材", command + "A");
        Shortcut("撤销移除", command + "Z");
        Shortcut("收起或返回", "Esc");
        Shortcut("截图", ShortcutLabels.Capture, HotkeyAction.Capture);
        Shortcut("贴出剪贴板", ShortcutLabels.Pin, HotkeyAction.Pin);
        Shortcut("显隐贴图", ShortcutLabels.Toggle, HotkeyAction.Toggle);
        Shortcut("打开主界面", ShortcutLabels.Label(HotkeyAction.OpenMain), HotkeyAction.OpenMain);
        return Menu("快捷键", rows);
    }

    private void Remove(Guid[] ids)
    {
        Session.Remove(ids);
        _selected.Clear();
        if (_display == Display.Grid) Draw(); else Home();
        _owner.SetStatus("已从暂存台移除，原文件保留。可撤销本次移除。");
    }

    private void UndoRemove()
    {
        if (!Session.UndoRemove()) { _owner.SetStatus("暂存空间不足，无法撤销移除。"); return; }
        _owner.SetStatus("");
        Draw();
    }

    internal void HandleKey(KeyEventArgs e, KeyModifiers command)
    {
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            if (_display == Display.Cards) _owner.CollapseToBar(); else Home();
            return;
        }
        if (_editor is not null || e.Source is TextBox || _private) return;
        if (e.KeyModifiers == command)
        {
            switch (e.Key)
            {
                case Key.V: _controller.Run(PasteAsync); break;
                case Key.C when Session.Current is { } current && _display == Display.Cards: _controller.Run(() => CopyAsync(current)); break;
                case Key.S when Session.Current is { } save && _display == Display.Cards: _controller.Run(() => SaveAsync(save)); break;
                case Key.Z when Session.CanUndo: UndoRemove(); break;
                case Key.A when _display == Display.Grid && _choosing is null: _selected.UnionWith(Session.Items.Select(i => i.Id)); Draw(); break;
                default: return;
            }
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.None && _display == Display.Cards && Session.Current is { } item)
        {
            switch (e.Key)
            {
                case Key.Left: Step(-1); break;
                case Key.Right: Step(1); break;
                case Key.Space:
                    if (item.CanConvert) TogglePlayback();
                    else _controller.Run(() => PreviewAsync(item));
                    break;
                case Key.Delete or Key.Back: Remove([item.Id]); break;
                default: return;
            }
            e.Handled = true;
        }
    }
}
