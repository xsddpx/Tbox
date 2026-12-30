using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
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
    private readonly Border _workSurface = new() { ClipToBounds = true };
    private readonly ToggleSwitch _privacySwitch = Switch("隐藏素材预览");
    private readonly ToggleSwitch _playSwitch = Switch("自动播放素材预览");
    private readonly ToggleSwitch _pinSwitch = Switch("贴图后收起暂存台");
    private readonly ToggleSwitch _barSwitch = Switch("浮动条自动收起");
    private readonly DispatcherTimer _noticeTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly Grid _shell = new() { Background = ShelfUi.Canvas };
    private ShelfHeader _header = null!;
    internal readonly record struct ToolFocus(Control? Target, int Start = 0, int End = 0);
    private ToolFocus _focusBeforeTools;
    private ShelfBar? _bar;
    private string? _activityKey;
    private int? _exportPercent, _resizePercent;
    private bool _shellReleased;

    internal string? Attention(MainPage? page) => page.HasValue ? _attention.GetValueOrDefault(page.Value) : null;
    internal bool BarVisible => _bar?.IsVisible == true;
    internal bool ToolsOpen => Tools.Parent is not null;
    internal bool ShelfIsActive => CurrentPage == MainPage.Shelf && IsVisible && !_controller.IsQuitting;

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
        Deactivated += (_, _) => { _header.CancelDrag(); Shelf.CancelCardGesture(); Shelf.PausePlayback(); };
        PropertyChanged += (_, e) => { if (e.Property == WindowStateProperty) Shelf.RefreshPlayback(); };
        _barSwitch.IsCheckedChanged += (_, _) =>
        {
            if (!_updating) _controller.Run(() => _controller.SetShelfBarAutoHideAsync(_barSwitch.IsChecked == true));
        };
        _pages[MainPage.Shelf] = Page(Shelf);
        _header = new ShelfHeader(this);
        var header = new Border
        {
            BorderBrush = Brush.Parse(DesignTokens.Hairline),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = _header
        };
        DockPanel.SetDock(header, Dock.Top);
        _workSurface.Child = _body;
        _shell.Children.Add(new DockPanel { Children = { header, _status, _workSurface } });
        _shell.Children.Add(Ui.TitleBarDragRegion());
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
        var shelf = CurrentPage == MainPage.Shelf;
        _header.SelectPage(CurrentPage);
        _workSurface.Background = ShelfUi.Canvas;
        _workSurface.CornerRadius = new CornerRadius(shelf ? 0 : 14);
        _workSurface.Margin = shelf ? default : new Thickness(10, 3, 10, 10);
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
        _header.SetAttention(_attention.Values.Contains(DesignTokens.Recording) ? DesignTokens.Recording
            : _attention.Values.Any(color => color is not null) ? DesignTokens.AttentionDot : null);
        if (ToolsOpen) Tools.Refresh();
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
        var shortcuts = Tools.Favorites().ToArray();
        var enabled = _controller.Settings.ScreenPasteEnabled;
        var key = $"{enabled}|{ShortcutLabels.Capture}|{ShortcutLabels.Pin}|" + string.Join(',', shortcuts.Select(t => t.Action))
            + "|" + string.Join('|', active.Values);
        if (key == _activityKey) return;
        _activityKey = key;
        _header.Refresh(enabled, shortcuts, active);
        if (ToolsOpen) Tools.UpdateActivityHints(active);
        if (BarVisible) _bar!.Sync();
    }

    internal ToolFocus CaptureToolFocus() => FocusManager?.GetFocusedElement() switch
    {
        TextBox input => new(input, input.SelectionStart, input.SelectionEnd),
        Control target => new(target),
        _ => default
    };

    internal void OpenTools(ToolFocus? previous = null)
    {
        if (ToolsOpen || _controller.IsQuitting) return;
        _header.CancelDrag();
        StopRecordingShortcut();
        _focusBeforeTools = previous ?? CaptureToolFocus();
        Shelf.CancelCardGesture();
        Shelf.PausePlayback();
        _shell.Children.Add(Tools);
        Tools.Open();
    }

    internal void MoveShortcut(ShelfAction source, ShelfAction target) =>
        _controller.Run(() => _controller.MoveFavoriteToolAsync(source, target));

    internal void CloseTools(bool restoreFocus = true)
    {
        if (!ToolsOpen) return;
        _shell.Children.Remove(Tools);
        var (target, start, end) = _focusBeforeTools;
        _focusBeforeTools = default;
        if (!IsVisible) return;
        if (restoreFocus && target is { IsEffectivelyVisible: true, IsEffectivelyEnabled: true } &&
            TopLevel.GetTopLevel(target) == this && target.Focus() && target is TextBox input)
        {
            input.SelectionStart = start;
            input.SelectionEnd = end;
        }
        Shelf.RefreshPlayback();
    }

    internal void RunTool(ShelfAction action)
    {
        var dismiss = ToolsOpen;
        var tool = ShelfTools.Get(action);
        var samePage = tool.Page == CurrentPage && action != ShelfAction.Models;
        CloseTools(restoreFocus: samePage);
        if (samePage) return;
        _controller.Run(async () =>
        {
            // Give the compositor time to remove the search surface before a normal capture.
            if (dismiss && action == ShelfAction.Capture && _controller.Settings.ScreenPasteEnabled)
                await Task.Delay(100);
            if (!_controller.IsQuitting) await Shelf.RunToolAsync(action, fromTools: true);
        });
    }

    internal void ShowShelf()
    {
        CloseTools(restoreFocus: false);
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
        if (CurrentPage != MainPage.Settings) Navigate(MainPage.Settings);
        Dispatcher.UIThread.Post(() => _models.BringIntoView(), DispatcherPriority.Loaded);
    }

    private void ShellKeys(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _shortcuts.Values.Any(row => row.Recorder.IsRecording)) return;
        if (e.Key == Key.Escape && _header.CancelDrag()) { e.Handled = true; return; }
        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        if (e.Key == Key.K && e.KeyModifiers == command)
        {
            e.Handled = true;
            if (ToolsOpen) CloseTools(); else OpenTools();
            return;
        }
        if (ToolsOpen) { Tools.HandleKey(e); return; }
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
        _lidMonitor.Stop();
        _bar?.Close();
        Shelf.Dispose();
    }
}
