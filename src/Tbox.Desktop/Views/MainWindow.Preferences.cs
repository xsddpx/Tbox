using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Tbox.Core;
using Tbox.Desktop.Models;

namespace Tbox.Desktop.Views;

public sealed partial class MainWindow
{
    private readonly ThemeChoice _appearance;
    private readonly ToggleSwitch _capturePrivacy = Switch("隐藏素材预览");
    private ScrollViewer _shelfPreferences = null!, _modelPreferences = null!;
    private ScrollViewer? _panelDetail;
    private MainPage _underSettings;
    private Control? _settingsFocus, _detailFocus;
    private (int Start, int End) _settingsSelection;

    internal bool SettingsOpen => CurrentPage == MainPage.Settings;
    internal bool HasPanelDetail => _panelDetail is not null;

    private void BuildPreferences()
    {
        AddPage(MainPage.Settings, PageHeader("设置", null),
            Ui.GroupHeader("外观"), _appearance,
            Ui.GroupHeader("通用"), Ui.Rows(_startup, _shortcuts[HotkeyAction.OpenMain],
                new SettingsLine("失败时提示", "操作失败时在屏幕角落说明原因", _failureToggle)),
            Ui.GroupHeader("关于"), Spaced(_update, 7));

        _shelfPreferences = ContentPage(DetailTitle("暂存台设置", "返回暂存台"),
            Ui.GroupHeader("素材"), Ui.Rows(
                new SettingsLine("隐藏素材预览", "同时隐藏最近截图中的内容", _privacySwitch),
                new SettingsLine("自动播放素材预览", "选中的视频或动图静音循环播放", _playSwitch)),
            Ui.GroupHeader("暂存台与浮动条"), Ui.Rows(
                new SettingsLine("贴图后收起暂存台", "从素材卡片贴图后收起为浮动条", _pinSwitch),
                new SettingsLine("浮动条自动收起", "指针离开后只保留图标，移入时展开", _barSwitch)));
        _modelPreferences = ContentPage(DetailTitle("模型服务", "返回上一页"), Spaced(_models, 12));
    }

    private StackPanel DetailTitle(string name, string backLabel) =>
        Ui.Row(Ui.IconButton(IconKind.Back, backLabel, BackFromDetail), PageHeader(name, null));

    private void Feedback() => _controller.Run(async () =>
    {
        if (!await Launcher.LaunchUriAsync(new Uri("https://github.com/xsddpx/Tbox/issues")))
            SetStatus("无法打开反馈页面。");
    });

    private void ApplyAppearance(string? name)
    {
        var light = string.Equals(name, "light", StringComparison.OrdinalIgnoreCase);
        DesignTokens.Apply(light);
        _appearance.Select(light);
    }

    internal void RememberSettingsFocus()
    {
        if (SettingsOpen) return;
        _settingsFocus = FocusManager?.GetFocusedElement() as Control;
        if (_settingsFocus is TextBox editor) _settingsSelection = (editor.SelectionStart, editor.SelectionEnd);
    }

    // A temporary visit to general preferences must not close an editor or stop a translation.
    // Only the content host changes. The sidebar, pages and controller all keep their identity.
    private void ShowSettings()
    {
        if (SettingsOpen || _controller.IsQuitting) return;
        if (_settingsFocus is null || !_settingsFocus.IsEffectivelyVisible || FocusManager?.GetFocusedElement() is TextBox)
            RememberSettingsFocus();
        StopRecordingShortcut();
        _underSettings = CurrentPage;
        _lidMonitor.Stop();
        StopRecentRefresh();
        Shelf.CancelCardGesture();
        Shelf.PausePlayback();
        Converter.Pause();
        CurrentPage = MainPage.Settings;
        _body.Content = CurrentPageView;
        UpdateShell();
    }

    internal void CloseSettings(bool restoreFocus = true)
    {
        if (!SettingsOpen) return;
        StopRecordingShortcut();
        CurrentPage = _underSettings;
        _body.Content = CurrentPageView;
        UpdateShell();
        var target = _settingsFocus;
        _settingsFocus = null;
        if (!IsVisible || !restoreFocus) return;
        var view = CurrentPageView;
        var selection = _settingsSelection;
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsVisible || CurrentPageView != view || target is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }
                || TopLevel.GetTopLevel(target) != this || !target.Focus() || target is not TextBox editor) return;
            editor.SelectionStart = Math.Min(selection.Start, editor.Text?.Length ?? 0);
            editor.SelectionEnd = Math.Min(selection.End, editor.Text?.Length ?? 0);
        }, DispatcherPriority.Loaded);
        if (HasPanelDetail) return;
        Shelf.RefreshPlayback();
        if (CurrentPage == MainPage.KeepAwake) RefreshKeepAwake();
        if (CurrentPage == MainPage.Capture) RefreshRecent();
        if (CurrentPage == MainPage.Translation && !_translation.Session.IsRunning) _controller.Run(_translation.OpenAsync);
    }

    internal void OpenShelfSettings()
    {
        if (CurrentPage == MainPage.Shelf) ShowPanelDetail(_shelfPreferences);
    }

    internal void OpenModelSettings()
    {
        if (CurrentPage is not (MainPage.Capture or MainPage.Translation)) return;
        if (ShowPanelDetail(_modelPreferences)) _controller.Run(_models.OpenAsync);
    }

    private bool ShowPanelDetail(ScrollViewer view)
    {
        if (HasPanelDetail || _controller.IsQuitting) return false;
        StopRecordingShortcut();
        StopRecentRefresh();
        Shelf.CancelCardGesture();
        Shelf.PausePlayback();
        _detailFocus = FocusManager?.GetFocusedElement() as Control;
        _panelDetail = view;
        view.Offset = default;
        _body.Content = view;
        UpdateShell();
        return true;
    }

    private void LeavePanelDetail()
    {
        if (_panelDetail is null) return;
        if (_panelDetail == _modelPreferences) _models.Leave();
        _panelDetail = null;
        _detailFocus = null;
        _body.Content = CurrentPageView;
        UpdateShell();
    }

    private void BackFromDetail()
    {
        if (_panelDetail == _modelPreferences && _models.IsEditing) { _models.CancelEdit(); return; }
        var target = _detailFocus;
        LeavePanelDetail();
        if (CurrentPage == MainPage.Shelf) Shelf.RefreshPlayback();
        if (CurrentPage == MainPage.Capture) RefreshRecent();
        if (CurrentPage == MainPage.Translation && !_translation.Session.IsRunning) _controller.Run(_translation.OpenAsync);
        Dispatcher.UIThread.Post(() =>
        {
            if (target is { IsEffectivelyVisible: true } && TopLevel.GetTopLevel(target) == this) target.Focus();
        }, DispatcherPriority.Loaded);
    }

    internal void ShowShortcut(HotkeyAction action)
    {
        var page = action switch
        {
            HotkeyAction.OpenMain => MainPage.Settings,
            HotkeyAction.Folder => MainPage.Folders,
            HotkeyAction.QuickLook => MainPage.QuickLook,
            HotkeyAction.WindowTopmost => MainPage.WindowTopmost,
            _ => MainPage.Capture
        };
        if (!SupportsPanel(page)) return;
        Navigate(page);
        Dispatcher.UIThread.Post(() =>
        {
            var row = _shortcuts[action];
            if (CurrentPage != page || !row.IsEffectivelyVisible) return;
            row.BringIntoView();
            row.Recorder.Focus(NavigationMethod.Directional);
        }, DispatcherPriority.Loaded);
    }
}
