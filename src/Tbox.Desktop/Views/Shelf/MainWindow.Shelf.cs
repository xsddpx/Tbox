using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tbox.Core;
using Tbox.Desktop.Models;
using static Tbox.Desktop.Views.ShelfUi;

namespace Tbox.Desktop.Views;

public sealed partial class MainWindow
{
    internal ShelfView Shelf { get; }
    internal ShelfToolPicker Tools { get; }
    private readonly ThemeVariantScope _surfaceTheme = new();
    private readonly Border _workSurface = new() { ClipToBounds = true };
    private readonly ToggleSwitch _privacySwitch = Switch("隐藏素材预览");
    private readonly ToggleSwitch _playSwitch = Switch("自动播放素材预览");
    private readonly ToggleSwitch _pinSwitch = Switch("贴图后收起暂存台");
    private readonly ToggleSwitch _barSwitch = Switch("浮动条自动收起");
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly Border _attentionDot = new()
    {
        Width = 7,
        Height = 7,
        CornerRadius = new CornerRadius(4),
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false
    };
    private readonly StackPanel _tasks = Row();
    private SurfaceButton _back = null!, _take = null!, _record = null!, _allTools = null!, _preferences = null!;
    private ShelfBar? _bar;
    private MainPage _previousPage;
    private string? _activityKey;
    private int? _exportPercent, _resizePercent;
    private bool _shellReleased;

    internal string? Attention(MainPage? page) => page.HasValue ? _attention.GetValueOrDefault(page.Value) : null;
    internal bool BarVisible => _bar?.IsVisible == true;
    internal bool ShelfIsActive => CurrentPage == MainPage.Shelf && IsVisible && !_controller.IsQuitting;

    private void AdjustHeader()
    {
        if (_allTools.Content is StackPanel { Children.Count: > 2 } content)
            content.Children[2].IsVisible = ClientSize.Width >= 750 || _tasks.Children.Count < 3;
    }

    private void BuildShell()
    {
        _noticeTimer.Tick += (_, _) => SetStatus("");
        _statusText.Foreground = ShelfUi.Text;
        _status.Background = ShelfUi.Raised;
        _status.Margin = new Thickness(18, 6, 18, 10);
        _status.Padding = new Thickness(12, 7);
        if (_status.Child is Grid grid && grid.Children[0] is LineIcon statusIcon) statusIcon.Stroke = Muted;
        _status.PointerPressed += (_, _) => SetStatus("");
        _privacySwitch.IsCheckedChanged += (_, _) =>
        {
            if (!_updating) _controller.Run(() => _controller.SetShelfPrivacyAsync(_privacySwitch.IsChecked == true));
        };
        _playSwitch.IsCheckedChanged += (_, _) =>
        {
            if (!_updating) _controller.Run(() => _controller.SetShelfAutoPlayAsync(_playSwitch.IsChecked == true));
        };
        _pinSwitch.IsCheckedChanged += (_, _) =>
        {
            if (!_updating) _controller.Run(() => _controller.SetShelfCollapseAfterPinAsync(_pinSwitch.IsChecked == true));
        };
        Activated += (_, _) => Shelf.RefreshPlayback();
        Deactivated += (_, _) => { Shelf.CancelCardGesture(); Shelf.PausePlayback(); };
        PropertyChanged += (_, e) => { if (e.Property == WindowStateProperty) Shelf.RefreshPlayback(); };
        _barSwitch.IsCheckedChanged += (_, _) =>
        {
            if (!_updating) _controller.Run(() => _controller.SetShelfBarAutoHideAsync(_barSwitch.IsChecked == true));
        };
        _pages[MainPage.Shelf] = Page(Shelf);
        _pages[MainPage.Tools] = Page(Tools);
        var version = Label("v" + Version, 10.5, Muted);
        var brand = Row(new Image { Source = _brand, Width = 34, Height = 34 },
            new StackPanel { Spacing = 0, Children = { Label("Tbox", 18, bold: true), version } });
        _back = ShelfUi.Button("返回暂存台", IconKind.Back, ShowShelf, false);
        _take = ShelfUi.Button("区域截图", IconKind.Capture, () => _controller.Run(() => Shelf.RunToolAsync(ShelfAction.Capture)), caption: "截图");
        _record = ShelfUi.Button("区域录屏", IconKind.Record, () => _controller.Run(() => Shelf.RunToolAsync(ShelfAction.Record)), caption: "录屏");
        _allTools = ShelfUi.Button("全部工具", IconKind.Grid, OpenTools, raised: true);
        ((StackPanel)_allTools.Content!).Children.Add(KeyCap(ShortcutLabels.Command + "K"));
        var search = new Grid { Children = { _allTools, _attentionDot } };
        _preferences = ShelfUi.Button("设置", IconKind.Sliders, () => Navigate(MainPage.Settings), false);
        var collapse = ShelfUi.Button("收起为浮动工具条", IconKind.Collapse, CollapseToBar, false);
        var actions = Row(_take, _record, Separator(), search, _preferences, collapse);
        actions.Spacing = 3;
        var header = new Grid
        {
            ColumnDefinitions = new("Auto,Auto,*,Auto,Auto"),
            Margin = new Thickness(18, 29, 14, 5),
            Height = 46,
            Children = { _back, At(Ui.WindowDragRegion(brand), column: 1), At(Ui.WindowDragRegion(), column: 2),
                At(_tasks, column: 3), At(actions, column: 4) }
        };
        _tasks.Margin = new Thickness(0, 0, 6, 0);
        _tasks.Spacing = 2;
        DockPanel.SetDock(header, Dock.Top);
        _surfaceTheme.Child = _body;
        _workSurface.Child = _surfaceTheme;
        Content = new Grid
        {
            Background = ShelfUi.Canvas,
            Children = { new DockPanel { Children = { header, _status, _workSurface } }, Ui.TitleBarDragRegion() }
        };
        SizeChanged += (_, _) => AdjustHeader();
        AddHandler(KeyDownEvent, ShellKeys, RoutingStrategies.Tunnel);
        if (_ssh is not null) _ssh.Changed += OnDeviceChanged;
        _translation.SendResultToShelf = (text, incomplete) => Shelf.AddText(text, incomplete ? "部分译文" : "译文", _translationParent);
        static ScrollViewer Page(Control content) => new()
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Content = content
        };
    }

    private void UpdateShell()
    {
        var shelf = CurrentPage == MainPage.Shelf;
        var tools = CurrentPage == MainPage.Tools;
        _back.IsVisible = !shelf;
        _allTools.IsEnabled = !tools;
        _preferences.IsVisible = !shelf;
        _workSurface.Background = shelf || tools ? ShelfUi.Canvas : Brush.Parse("#FCFDFE");
        _workSurface.CornerRadius = new CornerRadius(shelf || tools ? 0 : 14);
        _workSurface.Margin = shelf || tools ? default : new Thickness(10, 3, 10, 10);
        _surfaceTheme.RequestedThemeVariant = shelf || tools ? ThemeVariant.Dark : ThemeVariant.Light;
        _body.Foreground = shelf || tools ? ShelfUi.Text : Strong;
    }

    private void RefreshShell()
    {
        _updating = true;
        _privacySwitch.IsChecked = _controller.Settings.ShelfPrivate;
        _barSwitch.IsChecked = _controller.Settings.ShelfBarAutoHide;
        _playSwitch.IsChecked = _controller.Settings.ShelfAutoPlay;
        _pinSwitch.IsChecked = _controller.Settings.ShelfCollapseAfterPin;
        _updating = false;
        var enabled = _controller.Settings.ScreenPasteEnabled;
        if (_take.Content is StackPanel panel && panel.Children[1] is TextBlock label)
        {
            label.Text = enabled ? "截图" : "截图已关";
            label.Foreground = enabled ? ShelfUi.Text : ShelfUi.Muted;
        }
        AutomationProperties.SetName(_take, enabled ? "区域截图" : "截图已关，打开截图与贴图设置");
        ToolTip.SetTip(_take, enabled ? $"截图 · {ShortcutLabels.Capture}" : ShelfTool.EnableHint);
        ToolTip.SetTip(_record, enabled ? "录屏" : ShelfTool.EnableHint);
        Shelf.SettingsChanged();
        if (CurrentPage == MainPage.Tools) Tools.Refresh();
        RefreshActivities();
        if (BarVisible) _bar!.Sync();
    }

    private void RefreshAttention()
    {
        _attentionDot.IsVisible = _attention.Values.Any(color => color is not null);
        _attentionDot.Background = Brush.Parse(_attention.Values.Contains(DesignTokens.Recording)
            ? DesignTokens.Recording : DesignTokens.AttentionDot);
    }

    private void OnDeviceChanged() => Dispatcher.UIThread.Post(RefreshActivities);

    internal void ReportProgress(MainPage page, int? value)
    {
        if (page == MainPage.VideoConverter) _exportPercent = value;
        else if (page == MainPage.ImageResizer) _resizePercent = value;
        RefreshActivities();
    }

    internal IEnumerable<(MainPage Page, string Label, IconKind Icon)> Activities()
    {
        if (_exportPercent is { } video) yield return (MainPage.VideoConverter, $"视频导出 {video}%", IconKind.Film);
        if (_resizePercent is { } image) yield return (MainPage.ImageResizer, $"图片缩放 {image}%", IconKind.ImageResize);
        if (_controller.KeepAwake.System) yield return (MainPage.KeepAwake, "保持唤醒已开启", IconKind.Awake);
        if (_ssh?.State is { SignedIn: true, Online: true } state)
        {
            var count = state.Devices.Count(d => !string.IsNullOrEmpty(d.Session));
            if (count > 0) yield return (MainPage.Ssh, $"SSH 活跃通道 · {count} 台设备", IconKind.Ssh);
            else if (state.Local.Receive) yield return (MainPage.Ssh, "SSH 接收已开启", IconKind.Ssh);
        }
    }

    private void RefreshActivities()
    {
        if (_shellReleased) return;
        var active = Activities().ToArray();
        var key = string.Join('|', active.Select(item => item.Label));
        if (key == _activityKey) return;
        _activityKey = key;
        _tasks.Children.Clear();
        foreach (var (page, label, icon) in active)
        {
            var button = ShelfUi.Button(label, icon, () => Navigate(page), false);
            button.Content = Glyph(icon, 16, Lime);
            _tasks.Children.Add(button);
        }
        AdjustHeader();
        if (BarVisible) _bar!.Sync();
    }

    internal void OpenTools() => Navigate(MainPage.Tools);
    internal void BackFromTools() => Navigate(_previousPage);
    internal void ShowShelf()
    {
        Shelf.Home();
        if (CurrentPage != MainPage.Shelf) Navigate(MainPage.Shelf);
    }

    internal void CollapseToBar()
    {
        if (_controller.IsQuitting) return;
        _bar ??= new ShelfBar(this, _controller);
        _bar.Present();
        Hide();
    }

    internal void RefreshBar() { if (BarVisible) _bar!.Sync(); }
    internal void HideBar() => _bar?.Hide();
    internal void RestoreBar()
    {
        if (!IsVisible && !_controller.IsQuitting) _bar?.Present();
    }

    private Guid? _translationParent;
    internal async Task PrepareTranslationAsync(string text, Guid? parent = null)
    {
        _controller.ShowMain(MainPage.Translation);
        if (text.Length > Tbox.Core.Translation.TranslationPolicy.MaximumInputLength)
        {
            SetStatus("原文超过 20000 字符，请先缩短文字。");
            return;
        }
        if (!string.IsNullOrWhiteSpace(_translation.Source.Text) && _translation.Source.Text != text &&
            !await new ConfirmWindow("替换当前翻译原文？", "替换", "已有译文将被清空。新原文只会在点击翻译后发送。").ShowDialog<bool>(this)) return;
        _translation.Leave();
        _translationParent = parent;
        _translation.Source.Text = text;
        _translation.Source.Focus();
        _translation.Source.SelectAll();
        _controller.Run(_translation.OpenAsync);
    }

    internal void OpenModelSettings()
    {
        Navigate(MainPage.Settings);
        Dispatcher.UIThread.Post(() => _models.BringIntoView(), DispatcherPriority.Loaded);
    }

    private void ShellKeys(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _shortcuts.Values.Any(row => row.Recorder.IsRecording)) return;
        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (e.Key == Key.K && e.KeyModifiers == command)
        {
            e.Handled = true;
            if (CurrentPage == MainPage.Tools) BackFromTools(); else OpenTools();
            return;
        }
        if (CurrentPage == MainPage.Tools) { Tools.HandleKey(e); return; }
        if (CurrentPage == MainPage.Shelf) { Shelf.HandleKey(e, command); return; }
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && e.Source is Visual visual &&
            !visual.GetSelfAndVisualAncestors().Any(c => c is TextBox or ComboBox or Popup or Slider))
        {
            e.Handled = true;
            ShowShelf();
        }
    }

    internal void ReleaseShell()
    {
        if (_shellReleased) return;
        _shellReleased = true;
        if (_ssh is not null) _ssh.Changed -= OnDeviceChanged;
        _noticeTimer.Stop();
        _bar?.Close();
        Shelf.Dispose();
    }
}
