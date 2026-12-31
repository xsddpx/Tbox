using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Tbox.Core;
using Tbox.Desktop.Models;
using static Tbox.Desktop.Views.ShelfUi;

namespace Tbox.Desktop.Views;

public sealed partial class MainWindow
{
    internal ShelfView Shelf { get; }
    internal PanelSidebar Sidebar { get; private set; } = null!;
    private readonly Border _workSurface = new() { ClipToBounds = true };
    private readonly ToggleSwitch _privacySwitch = Switch("隐藏素材预览");
    private readonly ToggleSwitch _playSwitch = Switch("自动播放素材预览");
    private readonly ToggleSwitch _pinSwitch = Switch("贴图后收起暂存台");
    private readonly ToggleSwitch _barSwitch = Switch("浮动条自动收起");
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly Grid _shell = new() { Background = ShelfUi.Canvas };
    private readonly Grid _workspace = new() { ColumnDefinitions = new("Auto,*") };
    private readonly TextBlock _settingsMessage = Ui.Description("");
    private Grid? _settingsLayer;
    private MainPage _underSettings;
    private Control? _settingsFocus;
    private (int Start, int End) _settingsSelection;
    private ShelfBar? _bar;
    private string? _activityKey;
    private int? _exportPercent, _resizePercent;
    private bool _shellReleased;

    internal string? Attention(MainPage? page) => page.HasValue ? _attention.GetValueOrDefault(page.Value) : null;
    internal bool BarVisible => _bar?.IsVisible == true;
    internal bool SettingsOpen => _settingsLayer is not null;
    internal bool ShelfIsActive => (SettingsOpen ? _underSettings : CurrentPage) == MainPage.Shelf && IsVisible && !_controller.IsQuitting;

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
        Sidebar = new PanelSidebar(this, _controller);
        _workSurface.Child = _body;
        _workspace.Children.Add(Sidebar);
        _workspace.Children.Add(Ui.Column(new DockPanel
        {
            Margin = new Thickness(0, 34, 0, 0), Children = { _status, _workSurface }
        }, 1));
        _shell.Children.Add(_workspace);
        var drag = Ui.TitleBarDragRegion();
        _shell.Children.Add(drag);
        void Fit()
        {
            Sidebar.Fit(ClientSize.Width, ClientSize.Height);
            drag.Margin = new Thickness(Sidebar.Width, 0, OperatingSystem.IsMacOS() ? 0 : 150, 0);
            UpdateShell();
        }
        SizeChanged += (_, _) => Fit();
        Fit();
        Content = _shell;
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
        var page = SettingsOpen ? _underSettings : CurrentPage;
        var shelf = page == MainPage.Shelf;
        Sidebar.Select(page);
        _workSurface.Background = ShelfUi.Canvas;
        var media = page is MainPage.ImageResizer or MainPage.VideoConverter;
        var inset = ClientSize.Width <= 740 ? 18 : 28;
        var mediaMargin = new Thickness(inset, 5, inset, 10);
        Converter.Margin = mediaMargin;
        ImageResizer.Margin = mediaMargin;
        _workSurface.Margin = shelf || media ? default :
            new Thickness(ClientSize.Width <= 740 ? 2 : 12, 0, ClientSize.Width <= 740 ? 2 : 12, 0);
        _recent.Height = Math.Max(156, Math.Min(Math.Min(300, ClientSize.Height - 303),
            (ClientSize.Width - Sidebar.Width - (ClientSize.Width <= 740 ? 36 : 56)) / 2.28));
        _body.Foreground = ShelfUi.Text;
    }

    private void RefreshShell()
    {
        _updating = true;
        _privacySwitch.IsChecked = _controller.Settings.ShelfPrivate;
        _barSwitch.IsChecked = _controller.Settings.ShelfBarAutoHide;
        _playSwitch.IsChecked = _controller.Settings.ShelfAutoPlay;
        _pinSwitch.IsChecked = _controller.Settings.ShelfCollapseAfterPin;
        _updating = false;
        Shelf.SettingsChanged();
        RefreshActivities();
        if (BarVisible) _bar!.Sync();
    }

    private void RefreshAttention()
    {
        Sidebar.Refresh(Activities(), _controller.Settings.ScreenPasteEnabled);
    }

    private void OnDeviceChanged() => Dispatcher.UIThread.Post(RefreshActivities);

    internal void ReportProgress(MainPage page, int? value)
    {
        if (page == MainPage.VideoConverter) _exportPercent = value;
        else if (page == MainPage.ImageResizer) _resizePercent = value;
        RefreshActivities();
    }

    internal IReadOnlyDictionary<MainPage, string> Activities()
    {
        var active = new Dictionary<MainPage, string>();
        if (_exportPercent is { } video) active[MainPage.VideoConverter] = $"视频导出 {video}%";
        if (_resizePercent is { } image) active[MainPage.ImageResizer] = $"图片缩放 {image}%";
        if (_controller.KeepAwake.System) active[MainPage.KeepAwake] = "保持唤醒已开启";
        if (_ssh?.State is { SignedIn: true, Online: true } state)
        {
            var count = state.Devices.Count(d => !string.IsNullOrEmpty(d.Session));
            if (count > 0) active[MainPage.Ssh] = $"SSH 活跃通道 · {count} 台设备";
            else if (state.Local.Receive) active[MainPage.Ssh] = "SSH 接收已开启";
        }
        return active;
    }

    private void RefreshActivities()
    {
        if (_shellReleased) return;
        var active = Activities();
        var enabled = _controller.Settings.ScreenPasteEnabled;
        var key = $"{enabled}|" + string.Join('|', active.Values);
        if (key == _activityKey) return;
        _activityKey = key;
        Sidebar.Refresh(active, enabled);
        if (BarVisible) _bar!.Sync();
    }

    internal void RememberSettingsFocus()
    {
        _settingsFocus = FocusManager?.GetFocusedElement() as Control;
        if (_settingsFocus is TextBox editor) _settingsSelection = (editor.SelectionStart, editor.SelectionEnd);
    }

    private void ShowSettings()
    {
        if (SettingsOpen || _controller.IsQuitting) return;
        if (_settingsFocus is null || !_settingsFocus.IsEffectivelyVisible || FocusManager?.GetFocusedElement() is TextBox)
            RememberSettingsFocus();
        StopRecordingShortcut();
        _underSettings = CurrentPage;
        CurrentPage = MainPage.Settings;
        _lidMonitor.Stop();
        Shelf.CancelCardGesture();
        Shelf.PausePlayback();
        Converter.Pause();
        var shade = new Border { Background = Brush.Parse("#AA080912") };
        shade.PointerPressed += (_, e) => { e.Handled = true; CloseSettings(); };
        var close = Button("关闭设置", IconKind.Close, () => CloseSettings(), label: false);
        var heading = new Grid
        {
            ColumnDefinitions = new("*,Auto"), Margin = new Thickness(18, 12, 12, 0),
            Children = { PageHeader("设置", null), Ui.Column(close, 1) }
        };
        _settingsMessage.Margin = new Thickness(18, 8, 18, 12);
        _settingsMessage.IsVisible = _status.IsVisible;
        var panel = new Border
        {
            Background = ShelfUi.Canvas, BorderBrush = Stroke, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16), Margin = new Thickness(20, 40, 20, 20),
            MaxWidth = 620, MaxHeight = 660,
            Child = new Grid { RowDefinitions = new("Auto,*,Auto"),
                Children = { heading, At(_pages[MainPage.Settings], 1), At(_settingsMessage, 2) } }
        };
        _settingsLayer = new Grid { Children = { shade, panel } };
        KeyboardNavigation.SetTabNavigation(_settingsLayer, KeyboardNavigationMode.Cycle);
        _workspace.IsEnabled = false;
        _shell.Children.Add(_settingsLayer);
        close.Focus();
        _controller.Run(_models.OpenAsync);
    }

    internal void CloseSettings(bool restoreFocus = true)
    {
        if (_settingsLayer is null) return;
        StopRecordingShortcut();
        _models.Leave();
        _shell.Children.Remove(_settingsLayer);
        if (_pages[MainPage.Settings].Parent is Grid host)
        {
            host.Children.Remove(_pages[MainPage.Settings]);
            host.Children.Remove(_settingsMessage);
        }
        _settingsLayer = null;
        _workspace.IsEnabled = true;
        CurrentPage = _underSettings;
        UpdateShell();
        var target = _settingsFocus;
        _settingsFocus = null;
        if (!IsVisible || !restoreFocus) return;
        if (target is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } && TopLevel.GetTopLevel(target) == this &&
            target.Focus() && target is TextBox editor)
        {
            editor.SelectionStart = _settingsSelection.Start;
            editor.SelectionEnd = _settingsSelection.End;
        }
        Shelf.RefreshPlayback();
        if (CurrentPage == MainPage.KeepAwake) RefreshKeepAwake();
        if (CurrentPage == MainPage.Capture) RefreshRecent();
        if (CurrentPage == MainPage.Translation && !_translation.Session.IsRunning) _controller.Run(_translation.OpenAsync);
    }

    internal void ShowShelf()
    {
        CloseSettings(false);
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

    internal void ShowShortcut(HotkeyAction action)
    {
        var page = action == HotkeyAction.Capture ? MainPage.Capture : MainPage.Settings;
        Navigate(page);
        Dispatcher.UIThread.Post(() =>
        {
            var row = _shortcuts[action];
            if (CurrentPage != page || !row.IsEffectivelyVisible) return;
            row.BringIntoView();
            row.Recorder.Focus(NavigationMethod.Directional);
        }, DispatcherPriority.Loaded);
    }

    internal void OpenModelSettings()
    {
        if (CurrentPage != MainPage.Settings) Navigate(MainPage.Settings);
        Dispatcher.UIThread.Post(() => _models.BringIntoView(), DispatcherPriority.Loaded);
    }

    private void ShellKeys(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _shortcuts.Values.Any(row => row.Recorder.IsRecording)) return;
        if (SettingsOpen)
        {
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None &&
                e.Source is not ComboBox { IsDropDownOpen: true })
            {
                e.Handled = true;
                CloseSettings();
            }
            return;
        }
        if (CurrentPage == MainPage.Shelf)
            Shelf.HandleKey(e, OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
    }

    internal void ReleaseShell()
    {
        if (_shellReleased) return;
        _shellReleased = true;
        if (_ssh is not null) _ssh.Changed -= OnDeviceChanged;
        _noticeTimer.Stop();
        _lidMonitor.Stop();
        _bar?.Close();
        Sidebar.Dispose();
        Shelf.Dispose();
    }
}
