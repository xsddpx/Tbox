using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Tbox.Desktop.Models;

namespace Tbox.Desktop.Views;

// The navigation order belongs to the product. A saved shortcut, an export or a
// connected device can never insert, remove or rearrange a panel.
internal sealed class PanelSidebar : Border, IDisposable
{
    internal readonly record struct Item(MainPage Page, string Title, IconKind Icon);

    internal static IEnumerable<Item> Panels(bool quickLook, bool topmost)
    {
        yield return new(MainPage.Capture, "截图", IconKind.Capture);
        yield return new(MainPage.VideoConverter, "视频转换", IconKind.Film);
        yield return new(MainPage.ImageResizer, "图片缩放", IconKind.ImageResize);
        yield return new(MainPage.Folders, "文件夹跳转", IconKind.Jump);
        if (quickLook) yield return new(MainPage.QuickLook, "速览", IconKind.QuickLook);
        if (topmost) yield return new(MainPage.WindowTopmost, "窗口置顶", IconKind.WindowTopmost);
        yield return new(MainPage.Translation, "翻译", IconKind.Translate);
        yield return new(MainPage.KeepAwake, "保持唤醒", IconKind.Awake);
        yield return new(MainPage.Ssh, "SSH 互连", IconKind.Ssh);
    }

    private sealed record Entry(Item Item, SurfaceButton Button, TextBlock Label, LineIcon Icon, Border Dot);
    private readonly Image _logo = new() { Source = Ui.Brand(), Width = 32, Height = 32 };
    private readonly StackPanel _list = new();
    private readonly SurfaceButton _brand;
    private readonly List<Entry> _entries = [];
    private readonly MainWindow _owner;
    private static readonly IBrush Selected = DesignTokens.Paint(DesignTokens.SidebarSelection);
    private static readonly IBrush Hover = DesignTokens.Paint(DesignTokens.SidebarHover);
    private static readonly IBrush Normal = DesignTokens.Paint(DesignTokens.SidebarLabel);

    internal PanelSidebar(MainWindow owner, DesktopController controller)
    {
        _owner = owner;
        Background = DesignTokens.Paint(DesignTokens.Sidebar);
        BorderBrush = DesignTokens.Paint(DesignTokens.Hairline);
        BorderThickness = new Thickness(0, 0, 1, 0);
        AutomationProperties.SetName(this, "面板导航");
        _brand = new SurfaceButton("暂存台", () => owner.Navigate(MainPage.Shelf))
        {
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 9,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
                Children =
                {
                    _logo,
                    new TextBlock { Text = "Tbox", FontSize = 17, FontWeight = FontWeight.SemiBold,
                        Foreground = ShelfUi.Text, VerticalAlignment = VerticalAlignment.Center }
                }
            }
        };
        ToolTip.SetTip(_brand, "打开暂存台");
        _brand.Resources["ButtonBackgroundPointerOver"] = Brushes.Transparent;
        _brand.Resources["ButtonBackgroundPressed"] = Brushes.Transparent;
        _brand.Resources["ButtonBackgroundDisabled"] = Brushes.Transparent;
        foreach (var item in Panels(controller.SupportsQuickLook, controller.WindowTopmost is not null))
            _list.Children.Add(CreateEntry(item));
        _list.KeyDown += OnPanelKey;
        var settings = CreateEntry(new(MainPage.Settings, "设置", IconKind.Gear));
        settings.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(settings).Properties.IsLeftButtonPressed) owner.RememberSettingsFocus();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var footer = new Border
        {
            BorderBrush = BorderBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 7, 0, 0),
            Child = settings
        };
        Child = new Grid
        {
            RowDefinitions = new("Auto,*,Auto"),
            Children =
            {
                _brand,
                ShelfUi.At(new ScrollViewer
                {
                    Content = _list, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
                }, 1),
                ShelfUi.At(footer, 2)
            }
        };
        Fit(MainWindow.DefaultWidth, MainWindow.DefaultHeight);
    }

    private SurfaceButton CreateEntry(Item item)
    {
        var icon = ShelfUi.Glyph(item.Icon, 19, ShelfUi.Muted);
        var label = ShelfUi.Label(item.Title, 14);
        var dot = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), IsVisible = false };
        var button = new SurfaceButton(item.Title, () => Open(item.Page))
        {
            Content = new Grid
            {
                ColumnDefinitions = new("Auto,*,Auto"),
                ColumnSpacing = 10,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { icon, Ui.Column(label, 1), Ui.Column(dot, 2) }
            },
            CornerRadius = new CornerRadius(9)
        };
        button.Resources["ButtonBackgroundDisabled"] = Brushes.Transparent;
        button.Resources["ButtonBackgroundPressed"] = ShelfUi.Raised;
        _entries.Add(new(item, button, label, icon, dot));
        return button;
    }

    private void Open(MainPage page)
    {
        if (page != _owner.CurrentPage || _owner.HasPanelDetail) _owner.Navigate(page);
    }

    private void OnPanelKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Source is not Button current) return;
        var index = _list.Children.IndexOf(current);
        if (index < 0) return;
        var count = _list.Children.Count;
        var next = e.Key switch
        {
            Key.Down => (index + 1) % count,
            Key.Up => (index + count - 1) % count,
            Key.Home => 0,
            Key.End => count - 1,
            _ => -1
        };
        if (next < 0) return;
        e.Handled = true;
        _entries[next].Button.Focus(NavigationMethod.Directional);
        Open(_entries[next].Item.Page);
    }

    internal void Fit(double width, double height)
    {
        var compact = width <= 740;
        Width = compact ? 154 : 172;
        var padding = compact ? 9 : 11;
        Padding = new Thickness(padding, OperatingSystem.IsMacOS() ? 32 : 0, padding, 9);
        _brand.Height = height <= 545 ? 60 : height <= 610 ? 64 : 72;
        _list.Spacing = height <= 610 ? 3 : 4;
        var rowHeight = Math.Min(height <= 545 ? 36 : height <= 610 ? 38 : 42,
            Math.Max(32, Math.Floor((height - Padding.Top - _brand.Height - 51) / 10)));
        foreach (var entry in _entries)
        {
            entry.Button.Height = rowHeight;
            entry.Button.Padding = new Thickness(compact ? 10 : 13, 0);
        }
    }

    internal void Select(MainPage page)
    {
        foreach (var (item, button, label, icon, _) in _entries)
        {
            var active = item.Page == page;
            button.Background = active ? Selected : Brushes.Transparent;
            button.Resources["ButtonBackgroundPointerOver"] = active ? Selected : Hover;
            label.FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal;
            label.Foreground = active ? ShelfUi.Lime : item.Page == MainPage.Settings ? ShelfUi.Muted : Normal;
            icon.Stroke = active ? ShelfUi.Lime : ShelfUi.Muted;
            AutomationProperties.SetItemStatus(button, active ? "当前面板" : "");
        }
    }

    internal void Refresh(IReadOnlyDictionary<MainPage, string> activities, bool captureEnabled)
    {
        foreach (var (item, button, _, _, dot) in _entries)
        {
            var alert = _owner.Attention(item.Page);
            var activity = activities.GetValueOrDefault(item.Page);
            dot.IsVisible = alert is not null || activity is not null;
            dot.Background = alert is not null ? DesignTokens.Paint(alert) : ShelfUi.Lime;
            var hint = item.Page == MainPage.Capture && !captureEnabled ? ShelfTool.EnableHint : activity ?? item.Title;
            if (alert is not null) hint += alert == DesignTokens.Recording ? " · 快捷键冲突" :
                item.Page == MainPage.Settings ? " · 有可用更新" : " · 需要授权";
            ToolTip.SetTip(button, hint);
            AutomationProperties.SetHelpText(button, hint);
        }
    }

    public void Dispose()
    {
        var bitmap = _logo.Source as Bitmap;
        _logo.Source = null;
        bitmap?.Dispose();
    }
}
