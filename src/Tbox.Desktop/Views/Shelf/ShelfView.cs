using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Tbox.Core;
using Tbox.Desktop.Models;
using static Tbox.Desktop.Views.ShelfUi;

namespace Tbox.Desktop.Views;

internal sealed partial class ShelfView : UserControl, IDisposable
{
    private enum Display { Cards, Grid, Add, Editor, Shortcuts, More, Info, Ocr }
    private const int PageSize = 12;
    private readonly MainWindow _owner;
    private readonly DesktopController _controller;
    private readonly HashSet<Guid> _selected = [];
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<Guid, ShelfPreview> _loaded = [];
    private readonly List<(ShelfItem Item, Image Image, TextBlock? Detail)> _visible = [];
    private readonly SemaphoreSlim _decoders = new(2);
    private CancellationTokenSource? _refresh;
    private CaptureCache? _initialCache;
    private bool _initializing, _private, _enabled = true, _disposed, _autoPlay = true;
    private bool _loadedGrid;
    private string? _cacheDirectory;
    private int _page;
    private Display _display;
    private ShelfAction? _choosing;
    private TextBox? _editor;
    private string? _draft;
    private Guid? _editing;
    private int _slide;
    private Guid? _leftOfPair;
    private ShelfDeck? _deck;
    internal ShelfSession Session { get; } = new();
    internal Task PreviewReady { get; private set; } = Task.CompletedTask;
    internal Task InitialCaptures { get; private set; } = Task.CompletedTask;
    private bool Active => !_disposed && _owner.ShelfIsActive;

    public ShelfView(MainWindow owner, DesktopController controller)
    {
        _owner = owner;
        _controller = controller;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Background = ShelfUi.Canvas;
        WireDrop(this);
    }

    internal void Open()
    {
        if (!Active) return;
        SyncSettings();
        Draw();
        StartRecent();
    }

    private void StartRecent()
    {
        if (_private || !_enabled || _initializing || !Active || ReferenceEquals(_controller.Cache, _initialCache)) return;
        InitialCaptures = LoadRecentAsync(_controller.Cache);
    }

    private async Task LoadRecentAsync(CaptureCache cache)
    {
        _initializing = true;
        try
        {
            var files = await Task.Run(() => cache.GetRecentFiles(MainWindow.RecentCount, _lifetime.Token), _lifetime.Token);
            if (!Active || _private || !_enabled || !ReferenceEquals(_controller.Cache, cache)) return;
            _initialCache = cache;
            foreach (var file in files) Session.AddFile(file.FullName, capture: true, select: false);
            if (files.Count > 0 && _display is Display.Cards or Display.Grid) Draw();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            if (Active) _owner.SetStatus("暂时无法读取最近截图。仍可添加本地素材。");
        }
        finally
        {
            _initializing = false;
            if (!ReferenceEquals(cache, _controller.Cache)) StartRecent();
        }
    }

    private void SyncSettings()
    {
        _private = _controller.Settings.ShelfPrivate;
        if (_autoPlay != _controller.Settings.ShelfAutoPlay)
        {
            _autoPlay = _controller.Settings.ShelfAutoPlay;
            _playItem = null;
        }
        _enabled = _controller.Settings.ScreenPasteEnabled;
        var directory = _controller.CacheDirectory;
        if (_cacheDirectory != directory || !_enabled)
        {
            _cacheDirectory = directory;
            Session.ForgetCaptures(_enabled ? directory : null);
            _initialCache = null;
            _selected.RemoveWhere(id => Session.Get(id) is null);
        }
    }

    internal void SettingsChanged()
    {
        if (_disposed || (_private == _controller.Settings.ShelfPrivate && _enabled == _controller.Settings.ScreenPasteEnabled &&
            _cacheDirectory == _controller.CacheDirectory && _autoPlay == _controller.Settings.ShelfAutoPlay)) return;
        SyncSettings();
        Suspend();
        if (Active) Open();
    }

    internal void CancelCardGesture() => _deck?.ResetGesture();

    internal void Home()
    {
        _choosing = null; _display = Display.Cards;
        _selected.Clear();
        Draw();
    }

    internal void Suspend()
    {
        _deck?.ResetGesture();
        _deck = null;
        ReleasePlayback();
        _refresh?.Cancel();
        _visible.Clear();
        _shortcutLabels.Clear();
        Content = null;
        _editor = null;
        foreach (var preview in _loaded.Values) preview.Dispose();
        _loaded.Clear();
    }

    private void Draw()
    {
        if (!Active) return;
        _deck?.ResetGesture();
        _deck = null;
        ReleasePlayback();
        _refresh?.Cancel();
        if (_loadedGrid && _display == Display.Cards)
        {
            foreach (var image in _loaded.Values) image.Dispose();
            _loaded.Clear();
        }
        _loadedGrid = _display == Display.Grid;
        _shortcutLabels.Clear();
        _visible.Clear();
        _editor = null;
        var dark = _private && _display is Display.Cards or Display.Grid or Display.Editor or Display.More or Display.Info;
        var view = dark ? Hidden() : _display switch
        {
            Display.Cards => Cards(),
            Display.Grid => Library(),
            Display.Editor => TextEditor(),
            Display.More => More(),
            Display.Info => Info(),
            Display.Add => AddMenu(),
            Display.Ocr => Menu("识别文字", [
                Button("识别剪贴板图片", IconKind.Ocr, () => _controller.Run(_controller.OcrClipboardAsync), primary: true),
                Button("选择图片…", IconKind.OpenFile, () => _controller.Run(_controller.OpenImageForOcrAsync), raised: true),
                Button("返回暂存台", IconKind.Back, Home)]),
            Display.Shortcuts => Shortcuts(),
            _ => throw new InvalidOperationException()
        };
        Content = new Grid { RowDefinitions = new("*,Auto"), Children = { view, At(Footer(), 1) } };
        foreach (var id in _loaded.Keys.Where(id => _visible.All(v => v.Item.Id != id)).ToArray())
        {
            _loaded[id].Dispose();
            _loaded.Remove(id);
        }
        if (_visible.Count > 0)
        {
            _refresh = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            // Cancelled decoders still have to unwind and release their streams.
            // A later draw must not lose that work from the completion signal.
            var next = FillPreviewsAsync(_visible.ToArray(), _refresh);
            PreviewReady = PreviewReady.IsCompleted ? next : Task.WhenAll(PreviewReady, next);
        }
        if (_editor is { } editor) Dispatcher.UIThread.Post(() => { if (editor == _editor && !_owner.SettingsOpen && !_owner.HasPanelDetail) editor.Focus(); }, DispatcherPriority.Loaded);
    }

    private async Task FillPreviewsAsync((ShelfItem Item, Image Image, TextBlock? Detail)[] cards, CancellationTokenSource source)
    {
        var token = source.Token;
        var grid = _display == Display.Grid;
        var cache = _controller.Cache;
        try { await Task.WhenAll(cards.OrderByDescending(c => c.Item == Session.Current).Select(Load)); }
        finally
        {
            if (_refresh == source) _refresh = null;
            source.Dispose();
        }
        async Task Load((ShelfItem Item, Image Image, TextBlock? Detail) card)
        {
            try
            {
                if (!_loaded.TryGetValue(card.Item.Id, out var preview))
                {
                    await _decoders.WaitAsync(token);
                    try
                    {
                        preview = await Task.Run(() => ShelfMedia.PreviewAsync(card.Item, cache, grid ? 384 : 1024, token), token);
                    }
                    finally { _decoders.Release(); }
                    if (token.IsCancellationRequested || _disposed || !Active) { preview.Dispose(); return; }
                    _loaded.Add(card.Item.Id, preview);
                }
                card.Image.Source = preview.Picture.Bitmap;
                if (!grid && card.Item == Session.Current) RefreshPlayback();
                if (card.Detail is not null) card.Detail.Text = Description(card.Item, preview.Detail);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception)
            {
                if (!token.IsCancellationRequested && card.Detail is not null)
                    card.Detail.Text = card.Item.Capture ? "截图已移动、清理或替换" : "预览不可用，请检查文件或格式";
            }
        }
    }

    private string Description(ShelfItem item, string value)
    {
        if (item.Temporary) value += "   ·   未另存";
        if (Session.Get(item.Parent) is { } parent) value += "   ·   来自 " + parent.Name;
        return value;
    }

    private Control Cards()
    {
        if (Session.Current is not { } current) return Empty();
        var deck = _deck = new ShelfDeck(_controller.Platform, direction =>
        {
            if (!Active || _dragging || Session.Current != current) return;
            Session.Step(direction);
            // Keep the outgoing card on the side where the swipe left it, even when wrapping.
            if (Session.Items.Count == 2) _leftOfPair = direction > 0 ? current.Id : Session.Current!.Id;
            Draw();
        });
        deck.PointerWheelChanged += (_, e) =>
        {
            if (!_dragging && _deck == deck) deck.Scroll(e);
        };
        var detail = Label(current.Text is { } raw ? Description(current, $"{raw.Length} 个字符") : "读取中…", 12.5, Muted);
        detail.HorizontalAlignment = HorizontalAlignment.Center;
        var count = Session.Items.Count;
        if (count != 2) _leftOfPair = null;
        if (count == 2)
        {
            var other = Session.Items[1 - Session.Index];
            var left = Session.Get(_leftOfPair) ?? Session.Items[0];
            var side = current == left ? 1 : -1;
            deck.Place(Card(other, side), side);
        }
        else if (count > 2)
        {
            var index = Session.Index;
            deck.Place(Card(Session.Items[(index + count - 1) % count], -1), -1);
            deck.Place(Card(Session.Items[(index + 1) % count], 1), 1);
        }
        var front = Card(current, 0, detail);
        deck.Place(front, 0);
        if (_slide != 0)
        {
            var transform = new TranslateTransform(_slide * 48, 0);
            deck.RenderTransform = transform;
            transform.Transitions = [new DoubleTransition
            {
                Property = TranslateTransform.XProperty, Duration = TimeSpan.FromMilliseconds(200), Easing = new CubicEaseOut()
            }];
            Dispatcher.UIThread.Post(() => transform.X = 0, DispatcherPriority.Render);
            _slide = 0;
        }
        var title = Label(current.Name, 18, bold: true);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        ToolTip.SetTip(title, current.Name);
        var input = Button("添加素材", IconKind.Plus, () => Show(Display.Add));
        input.HorizontalAlignment = HorizontalAlignment.Left;
        var arrows = Row(Button("上一份素材", IconKind.Left, () => Step(-1), false),
            Label($"{Session.Index + 1} / {count}", 12, Muted),
            Button("下一份素材", IconKind.Chevron, () => Step(1), false));
        arrows.Spacing = 2; arrows.HorizontalAlignment = HorizontalAlignment.Right; arrows.IsVisible = count > 1;
        var caption = new Grid
        {
            ColumnDefinitions = new("130,*,130"),
            Margin = new Thickness(22, 0, 22, 18),
            Children = { input, At(new StackPanel { Spacing = 4, Children = { title, detail } }, column: 1), At(arrows, column: 2) }
        };
        return new Grid
        {
            RowDefinitions = new("*,Auto,Auto"),
            MaxWidth = 1240,
            Children = { new ShelfBackdrop(), deck, At(caption, 1), At(Actions(current), 2) }
        };
    }

    private SurfaceButton Card(ShelfItem item, int side, TextBlock? detail = null)
    {
        var button = new SurfaceButton((side == 0 ? "预览" : "选中") + item.Name, () =>
        {
            if (_dragging) return;
            if (side != 0) Step(side);
            else if (item.CanConvert) TogglePlayback();
            else _controller.Run(() => PreviewAsync(item));
        })
        {
            CornerRadius = new CornerRadius(16),
            Background = Brush.Parse(DesignTokens.MediaCanvas),
            VerticalAlignment = VerticalAlignment.Stretch,
            Content = Artwork(item, side == 0, detail),
            ClipToBounds = true
        };
        button.Resources["ButtonBackgroundPointerOver"] = ShelfUi.Raised;
        button.Resources["ButtonBackgroundPressed"] = ShelfUi.Canvas;
        if (side == 0) WireDrag(button, item);
        return button;
    }

    private Control Artwork(ShelfItem item, bool front, TextBlock? detail)
    {
        var grid = new Grid();
        if (item.Text is { } text)
        {
            grid.Background = Brush.Parse("#FAEDC9");
            var content = Label(text.Length > 500 ? text[..500] + "…" : text, front ? 19 : 13, Brush.Parse("#332E26"), true);
            content.TextWrapping = TextWrapping.Wrap; content.MaxLines = front ? 5 : 4;
            content.Margin = new Thickness(front ? 24 : 12);
            grid.Children.Add(content);
            grid.Children.Add(new Border
            {
                Width = 38,
                Height = 4,
                VerticalAlignment = VerticalAlignment.Top,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(front ? 24 : 12, 14, 0, 0),
                Background = Brush.Parse("#F0813E")
            });
        }
        else
        {
            grid.Background = Brush.Parse(DesignTokens.MediaCanvas);
            var preview = new Image { Stretch = front ? Stretch.Uniform : Stretch.UniformToFill };
            _visible.Add((item, preview, detail));
            var icon = Glyph(item.CanConvert ? IconKind.Film : IconKind.Image, 34, Brush.Parse(DesignTokens.Hint));
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            grid.Children.Add(icon);
            preview.PropertyChanged += (_, args) => { if (args.Property == Image.SourceProperty) icon.IsVisible = preview.Source is null; };
            grid.Children.Add(preview);
            if (item.CanConvert)
            {
                var badge = new ContentControl();
                if (front) { _playBadge = badge; UpdatePlaybackBadge(); }
                else badge.Content = Row(Glyph(IconKind.Play, 13, Brushes.White),
                    Label(item.Kind == ShelfKind.Animation ? "动图" : "视频", 11, Brushes.White));
                grid.Children.Add(new Border
                {
                    Background = Brush.Parse("#B30D0D17"),
                    CornerRadius = new CornerRadius(8),
                    Margin = new Thickness(10),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Padding = new Thickness(8, 5),
                    Child = badge
                });
            }
        }
        var radius = new CornerRadius(front ? 16 : 12);
        return new Border
        {
            CornerRadius = radius,
            ClipToBounds = true,
            Child = grid,
            BorderThickness = new Thickness(1),
            BorderBrush = Stroke,
            Background = ShelfUi.Panel,
            BoxShadow = BoxShadows.Parse("0 9 21 0 #50040611")
        };
    }

    private Control Empty()
    {
        var deck = new ShelfBackdrop();
        var center = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var add = Button("添加素材", IconKind.Plus, () => Show(Display.Add), primary: true);
        add.HorizontalAlignment = HorizontalAlignment.Center;
        var hero = new Grid { Height = 108, Width = 194 };
        foreach (var (side, icon, color) in new[] { (-1, IconKind.Film, "#BEA9FC"), (1, IconKind.Text, "#85E2D9"), (0, IconKind.Image, "#D2F993") })
        {
            var glyph = Glyph(icon, side == 0 ? 29 : 23, OnLime);
            glyph.Margin = new Thickness(side * 26, 0, 0, 0);
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            hero.Children.Add(new Border
            {
                Width = 83,
                Height = 92,
                CornerRadius = new CornerRadius(16),
                Background = Brush.Parse(color),
                Child = glyph,
                Margin = new Thickness(98 * side, side == 0 ? 0 : 13, 0, 0),
                BorderBrush = ShelfUi.Canvas,
                BorderThickness = new Thickness(3),
                RenderTransform = new RotateTransform(side * 13)
            });
        }
        center.Children.Add(hero);
        var label = Label("把素材拖到这里", 20, bold: true);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        center.Children.Add(label);
        center.Children.Add(Label($"图片、视频或文字   ·   {ShortcutLabels.Command}V 粘贴", 13, Muted));
        add.Margin = new Thickness(0, 6, 0, 0); center.Children.Add(add);
        var panel = Strip([(ShelfAction.PastePin, "贴出剪贴板"), (ShelfAction.Long, "长截图"),
            (ShelfAction.Recognize, "识别文字"), (ShelfAction.Translate, "翻译")], false);
        return new Grid { RowDefinitions = new("*,Auto"), Children = { new Grid { Children = { deck, center } }, At(panel, 1) } };
    }

    private Control Hidden()
    {
        var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 16 };
        var glyph = Glyph(IconKind.EyeOff, 38, Muted);
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        content.Children.Add(glyph);
        content.Children.Add(Label("预览已隐藏", 18, bold: true));
        content.Children.Add(Button("显示预览", IconKind.Eye, TogglePrivacy, primary: true));
        return content;
    }

    private Control Actions(ShelfItem item) => item.Kind switch
    {
        ShelfKind.Video => Strip([(ShelfAction.Animation, "转动图"), (ShelfAction.Grid, "宫格图"),
            (ShelfAction.Trim, "裁剪片段"), (ShelfAction.Frame, "提取单帧")]),
        ShelfKind.Animation => Strip([(ShelfAction.Video, "视频转换"), (ShelfAction.Grid, "宫格图"),
            (ShelfAction.Frame, "提取单帧"), (ShelfAction.Pin, "贴出首帧")]),
        ShelfKind.Text => Strip([(ShelfAction.Translate, "翻译此段"), (ShelfAction.Pin, "贴到屏幕"),
            (ShelfAction.Text, "编辑"), (null, "复制")]),
        _ => Strip([(ShelfAction.Pin, "贴到屏幕"), (ShelfAction.Annotate, "标注"),
            (ShelfAction.Resize, "缩放此图"), (ShelfAction.Recognize, "识别文字"), (null, "复制")])
    };

    private Control Strip((ShelfAction? Action, string Name)[] actions, bool more = true)
    {
        var grid = new UniformGrid { Rows = 1, Columns = actions.Length };
        var first = true;
        foreach (var (action, name) in actions)
        {
            var tool = action is { } operation ? ShelfTools.Get(operation) : null;
            var enabled = _enabled || tool?.RequiresCapture != true;
            var button = Button(name, tool?.Icon ?? IconKind.Copy, () =>
            {
                if (action == ShelfAction.Text) Edit(Session.Current);
                else if (action is { } op) _controller.Run(() => RunToolAsync(op));
                else if (Session.Current is { } selected) _controller.Run(() => CopyAsync(selected));
            }, primary: first && enabled && more, stacked: true);
            if (enabled) first = false;
            button.Margin = new Thickness(2, 0);
            if (!enabled)
            {
                ToolTip.SetTip(button, ShelfTool.EnableHint);
                button.Opacity = .65;
            }
            grid.Children.Add(button);
        }
        var body = new Grid { ColumnDefinitions = new("*,Auto"), Children = { grid } };
        if (more) body.Children.Add(At(Button("更多操作", IconKind.More, () => Show(Display.More), false), column: 1));
        return new Border
        {
            Padding = new Thickness(5, 7),
            Background = ShelfUi.Panel,
            CornerRadius = new CornerRadius(18),
            BorderBrush = Stroke,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(22, 0, 22, 18),
            MaxWidth = 1024,
            Child = body
        };
    }

    private void TogglePrivacy() => _controller.Run(() => _controller.SetShelfPrivacyAsync(!_private));

    private Control Footer()
    {
        var browse = _display == Display.Cards;
        var library = ShelfTools.Get(ShelfAction.Library);
        var left = browse ? Button("查看暂存台全部素材", library.Icon, () => Show(Display.Grid),
            caption: $"{library.Title}   {Session.Items.Count}  ›") : Button("回到卡片", IconKind.Back, Home);
        var right = Row();
        if (Session.CanUndo) right.Children.Add(Button("撤销移除", IconKind.Undo, UndoRemove, false));
        right.Children.Add(Button(_private ? "恢复预览" : "隐藏预览", _private ? IconKind.EyeOff : IconKind.Eye, TogglePrivacy, false));
        right.Children.Add(Button("快捷键", IconKind.Keyboard, () => Show(Display.Shortcuts), false));
        right.Children.Add(Button("收起为浮动工具条", IconKind.Collapse, _owner.CollapseToBar, false));
        right.Spacing = 3;
        var hint = browse && Session.Current is not null && !_private
            ? Row(KeyCap("←"), KeyCap("→"), Label("切换", 12, Muted), KeyCap("Space"), Label(Session.Current.CanConvert ? "播放 / 暂停" : "预览", 12, Muted))
            : Row(Label(_private ? "隐私模式" : "仅本次运行保留暂存内容", 12, Muted));
        hint.Margin = new Thickness(12, 0, 0, 0);
        return new Border
        {
            BorderThickness = new Thickness(0, 1, 0, 0),
            BorderBrush = Stroke,
            Background = Brush.Parse("#12000000"),
            Padding = new Thickness(14, 7),
            Child = new Grid
            {
                ColumnDefinitions = new("Auto,Auto,*,Auto"),
                Children =
                { left, At(Separator(), column: 1), At(hint, column: 2), At(right, column: 3) }
            }
        };
    }

    private void Step(int direction) { Session.Step(direction); _slide = _controller.Platform.PrefersReducedMotion ? 0 : direction; Draw(); }
    private void Show(Display display)
    {
        _display = display;
        if (display == Display.Grid) _page = Math.Max(0, Session.Index / PageSize);
        Draw();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _lifetime.Cancel();
        Suspend();
        _workspace?.Dispose();
        _lifetime.Dispose();
    }
}
