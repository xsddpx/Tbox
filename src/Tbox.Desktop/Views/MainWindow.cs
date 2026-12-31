using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tbox.Core;
using Tbox.Desktop.Models;
using Tbox.Desktop.Platform;

namespace Tbox.Desktop.Views;

// One window hosts the panels, the temporary result workspace and modal settings.
public sealed partial class MainWindow : Window
{
    public const int DefaultWidth = 800, DefaultHeight = 600, MinimumWidth = 680, MinimumHeight = 520, RecentCount = 4;
    private static readonly IBrush Strong = Brush.Parse(DesignTokens.Text);
    private readonly DesktopController _controller;
    private readonly Dictionary<MainPage, string?> _attention = [];
    private readonly Dictionary<MainPage, ScrollViewer> _pages = [];
    private readonly ContentControl _body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly TextBlock _statusText = Ui.Description("");
    private readonly Border _status;
    private readonly record struct RecentFile(string Path, DateTime ModifiedUtc, DateTime CreatedUtc, long Length);
    private RecentFile[] _recentFiles = [];
    private Dictionary<RecentFile, Bitmap> _thumbnails = [];
    private bool _updating;
    private bool _initialSizeApplied;

    // 截图
    private readonly ToggleSwitch _captureToggle = Switch("启用截图与贴图");
    private readonly Border _capturePermission;
    private readonly Button _capturePermissionButton;
    private readonly Border _captureOff = Ui.Note("截图与贴图已关闭，快捷键已释放。打开标题旁的开关即可恢复。");
    private readonly Button _captureButton;
    private readonly Dictionary<HotkeyAction, ShortcutRow> _shortcuts = [];
    private readonly ToggleSwitch _systemScreenshotShortcutToggle = Switch("接管 macOS 全屏截图快捷键");
    private readonly SettingsLine _systemScreenshotShortcut;
    private readonly SettingsLine _cache;
    private readonly TextBlock _cachePath = new()
    {
        Foreground = Brush.Parse(DesignTokens.Hint), FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 230
    };
    private readonly StackPanel _captureContent = new();
    private readonly Grid _recent = new() { ColumnSpacing = 8, RowSpacing = 8, Margin = new Thickness(0, 10, 0, 0), IsVisible = false };
    private readonly TextBlock _recentEmpty = Ui.Description("截图后会显示在这里。");
    // 文件夹跳转
    private readonly ToggleSwitch _folderToggle = Switch("启用文件夹跳转");
    private readonly ToggleSwitch _folderBarToggle = Switch("显示文件对话框跳转栏");
    private readonly ToggleSwitch _folderHotkeyToggle = Switch("启用文件夹跳转快捷键");
    private readonly ToggleSwitch _newFolderWithSelectionToggle = Switch("用所选项目新建文件夹");
    private readonly StackPanel _dialogOptions = new();
    private readonly Button _folderPermission;
    private readonly ToolBanner _folderHero;
    // 速览 (Windows only)
    private readonly ToggleSwitch _quickLookToggle = Switch("启用速览");
    private readonly ToolBanner _quickLookHero;
    private readonly Control _quickLookSettings;
    private readonly ComboBox _quickLookMethod = new() { MinWidth = 116, Items = { "空格键", "自定义按键" } };
    private readonly Dictionary<string, ToggleSwitch> _quickLookSwitches = [];
    private readonly ToggleSwitch _quickLookWrap = Switch("自动换行");
    private readonly ComboBox _quickLookFont = new() { MinWidth = 160 };
    private readonly ComboBox _quickLookMaxSize = new() { MinWidth = 160 };
    private static readonly int[] QuickLookFontSizes = [10, 12, 13, 14, 16, 18, 20, 24];
    private static readonly int[] QuickLookMaxSizes = [1024, 5120, 10240, 51200, 102400];
    private readonly ToggleSwitch _topmostToggle = Switch("启用窗口置顶");
    private readonly ToggleSwitch _topmostBorder = Switch("显示紫色边框");
    private readonly StackPanel _topmostOptions = new();
    private readonly ContentControl _topmostList = new();
    private readonly Button _topmostClear;
    private readonly ToolBanner _topmostHero;
    private readonly Border _topmostScreenPermission;
    private readonly Border _topmostAccessPermission;
    private TopmostWindow[]? _shownTopmostWindows;
    // 保持唤醒
    private readonly StackPanel _awakeOptions = new();
    private readonly ToggleSwitch _awakeToggle = Switch("保持唤醒");
    private readonly ToggleSwitch _awakeDisplayToggle = Switch("保持屏幕常亮");
    private readonly ToggleSwitch _awakeLidToggle = Switch("合上盖子时保持唤醒");
    private readonly SettingsLine _awakeLid = new("合上盖子时保持唤醒", "");
    private readonly Button _awakeLidApproval = new() { Content = "前往系统设置", IsVisible = false };
    private readonly Button _cancelLidRequest = new() { Content = "取消开启", IsVisible = false };
    private readonly Button _restoreSleep = new() { Content = "恢复系统睡眠", IsVisible = false };
    private readonly ContentControl _awakeStatus = new();
    private readonly ToolBanner _awakeHero;
    private readonly DispatcherTimer _lidMonitor = new() { Interval = TimeSpan.FromSeconds(3) };
    private SystemSleepStatus _lastSleep;
    // 通用
    private readonly ToggleSwitch _startupToggle = Switch("开机时启动");
    private readonly ToggleSwitch _failureToggle = Switch("失败时提示");
    private readonly Button _cancelStartup;
    private readonly SettingsLine _startup;
    // 关于
    private readonly UpdateCard _update;
    private readonly ModelServicesPage _models;
    private readonly TranslationPage _translation;
    private readonly ISshPageService? _ssh;
    internal VideoConverterView Converter { get; }
    internal ImageResizerView ImageResizer { get; }

    internal static string Version => typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "";
    internal MainPage CurrentPage { get; private set; }
    internal bool SupportsPanel(MainPage page) => _pages.ContainsKey(page);
    internal ScrollViewer CurrentPageView => _pages[CurrentPage];
    internal IReadOnlyList<string> RecentPaths => _recentFiles.Select(file => file.Path).ToArray();

    public MainWindow(DesktopController controller) : this(controller, null) { }

    internal MainWindow(DesktopController controller, ISshPageService? ssh)
    {
        _ssh = ssh;
        _controller = controller;
        Ui.Configure(this, "Tbox", DefaultWidth, DefaultHeight);
        MinWidth = MinimumWidth; MinHeight = MinimumHeight;
        RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        ExtendClientAreaToDecorationsHint = true; ExtendClientAreaTitleBarHeightHint = 34;

        _capturePermissionButton = Ui.Primary("去授权", controller.RequestPermission, "允许屏幕录制");
        _capturePermission = Ui.WarningBar(IconKind.Capture, "需要屏幕录制权限",
            OperatingSystem.IsMacOS() ? "在“系统设置 › 隐私与安全性”中允许 Tbox 后即可截图" : "在系统设置中允许 Tbox 截取屏幕后即可截图", _capturePermissionButton);
        _captureButton = Ui.Primary("截图", () => controller.Run(controller.CaptureAsync), $"截图 · {ShortcutLabels.Capture}");
        _captureButton.MinHeight = 36; _captureButton.Padding = new Thickness(14, 0, 10, 0);
        foreach (var action in ShortcutPolicy.Actions.Append(HotkeyAction.QuickLook)) _shortcuts[action] = new ShortcutRow(controller, action);
        _systemScreenshotShortcut = new SettingsLine("接管 macOS 全屏截图快捷键", "", _systemScreenshotShortcutToggle)
        {
            IsVisible = controller.Platform.SupportsSystemScreenshotShortcutTakeover
        };
        controller.ShortcutsChanged += RefreshShortcutLabels;
        _cache = new SettingsLine("保存位置", "", Ui.Row(_cachePath,
            Ui.Button("更改…", () => controller.Run(controller.ChooseCacheAsync), "更改保存位置")));
        ConfigureCaptureActions();
        _folderPermission = Ui.Primary("去授权", controller.RequestFolderPermission, "允许辅助功能");
        _folderHero = new ToolBanner(IconKind.Jump, "", "", new Panel
            { Children = { _folderPermission, _shortcuts[HotkeyAction.Folder] } });
        AutomationProperties.SetName(_quickLookMethod, "激活方法");
        _quickLookHero = new ToolBanner(IconKind.QuickLook, "", "", new StackPanel { Spacing = 5, Children =
            { _quickLookMethod, _shortcuts[HotkeyAction.QuickLook] } });
        _quickLookSettings = QuickLookSettingsRows();
        _awakeHero = new ToolBanner(IconKind.Awake, "", "", action: new Panel { Children = { _restoreSleep, _cancelLidRequest } }, status: _awakeStatus);
        _topmostHero = new ToolBanner(IconKind.WindowTopmost, "", "", _shortcuts[HotkeyAction.WindowTopmost]);
        _topmostClear = Ui.Link("解除全部", () => controller.WindowTopmost?.Clear(), "解除全部窗口置顶");
        _topmostScreenPermission = Ui.WarningBar(IconKind.Warn, "需要屏幕录制权限", "允许后 Tbox 才能在浮窗中显示窗口画面",
            Ui.Primary("去授权", controller.RequestTopmostScreenPermission, "允许窗口置顶录制屏幕"));
        _topmostAccessPermission = Ui.WarningBar(IconKind.Warn, "需要辅助功能权限", "允许后 Tbox 才能识别当前窗口并从浮窗返回",
            Ui.Button("去授权", controller.RequestTopmostAccessibilityPermission, "允许窗口置顶使用辅助功能"));
        _cancelStartup = Ui.Button("取消申请", () => controller.Run(() => controller.SetStartupAsync(false)), "取消开机启动申请");
        _startup = new SettingsLine("开机时启动", "启动后只在托盘运行，不打开窗口", Ui.Row(_cancelStartup, _startupToggle));
        _update = new UpdateCard(controller);
        _models = new ModelServicesPage(controller.Models, () => this);
        _translation = new TranslationPage(controller.Models, async () =>
        {
            await controller.Models.InitializeAsync(); return controller.Models.Configuration;
        }, OpenModelSettings);
        Converter = new VideoConverterView(controller);
        ImageResizer = new ImageResizerView(controller);
        _update.AvailabilityChanged += RefreshDots;
        Shelf = new ShelfView(this, controller);
        Wire();
        BuildPages();
        RefreshShortcutLabels();

        var statusIcon = new LineIcon(IconKind.Info, brush: Brush.Parse(DesignTokens.Hint)) { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0) };
        _status = new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10), Margin = new Thickness(26, 0, 26, 16),
            Background = Brush.Parse(DesignTokens.Surface), IsVisible = false,
            Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8, Children = { statusIcon, Ui.Column(_statusText, 1) } } };
        DockPanel.SetDock(_status, Dock.Bottom);
        BuildShell();
        Navigate(MainPage.Capture);
        Refresh();

        AddHandler(PointerPressedEvent, (_, args) =>
        {
            var source = args.Source as Visual;
            foreach (var row in _shortcuts.Values)
                if (source != row.Recorder && source?.GetVisualAncestors().Contains(row.Recorder) != true)
                    row.Recorder.Stop();
        }, RoutingStrategies.Tunnel);
        _lidMonitor.Tick += (_, _) =>
        {
            if (!IsActive || !IsVisible || CurrentPage != MainPage.KeepAwake || controller.IsQuitting)
                _lidMonitor.Stop();
            else if (_lastSleep != controller.SystemSleep) RefreshKeepAwake();
        };
        Deactivated += (_, _) => { StopRecordingShortcut(); _lidMonitor.Stop(); };
        Closing += (_, args) =>
        {
            StopRecordingShortcut();
            if (!controller.IsQuitting && args.CloseReason is WindowCloseReason.WindowClosing or WindowCloseReason.Undefined)
            {
                args.Cancel = true;
                Hide();
            }
        };
        Closed += (_, _) => { ReleaseShell(); ImageResizer.CancelPendingWork(); _translation.Dispose(); _models.Dispose(); _update.Release(); ReleaseThumbnails(); };
        PropertyChanged += (_, args) =>
        {
            if (args.Property != IsVisibleProperty) return;
            if (IsVisible)
            {
                RefreshRecent();
                if (CurrentPage == MainPage.Shelf) Shelf.Open();
                if (CurrentPage == MainPage.ImageResizer) ImageResizer.ResumePreviews();
            }
            else
            {
                CloseSettings(restoreFocus: false);
                Shelf.Suspend();
                ImageResizer.ReleasePreviews();
                StopRecentRefresh();
                _models.Leave();
                _translation.Leave();
                Converter.Pause();
            }
        };
        Activated += (_, _) =>
        {
            Refresh();
            // A native modal dialog may activate its owner during a synchronous input call.
            if (_initialSizeApplied) Dispatcher.UIThread.Post(() =>
            {
                if (!IsActive || controller.IsQuitting) return;
                controller.Run(controller.RefreshStartupAsync);
                controller.Run(controller.RefreshKeepAwakeApprovalAsync);
            }, DispatcherPriority.Background);
        };
        Opened += (_, _) =>
        {
            if (_initialSizeApplied) return;
            _initialSizeApplied = true;
            if (Screens.ScreenFromWindow(this) is not { } screen) return;
            var workWidth = screen.WorkingArea.Width / screen.Scaling;
            var workHeight = screen.WorkingArea.Height / screen.Scaling;
            MinWidth = Math.Min(MinWidth, workWidth * .9);
            MinHeight = Math.Min(MinHeight, workHeight * .9);
            Width = Math.Min(Width, workWidth * .9);
            Height = Math.Min(Height, workHeight * .9);
        };
    }

    internal void Navigate(MainPage page)
    {
        if (page == MainPage.Settings) { ShowSettings(); return; }
        CloseSettings(restoreFocus: false);
        StopRecordingShortcut();
        if (page != MainPage.KeepAwake) _lidMonitor.Stop();
        if (CurrentPage == MainPage.Translation && page != MainPage.Translation) _translation.Leave();
        if (CurrentPage == MainPage.VideoConverter && page != MainPage.VideoConverter) Converter.Pause();
        if (page != MainPage.Capture) StopRecentRefresh();
        if (CurrentPage == MainPage.Shelf && page != MainPage.Shelf) Shelf.Suspend();
        CurrentPage = page;
        _body.Content = _pages[page];
        UpdateShell();
        if (page == MainPage.Shelf && IsVisible) Shelf.Open();
        SetStatus("");
        if (page == MainPage.Capture) RefreshRecent();
        if (page == MainPage.WindowTopmost) RefreshWindowTopmost();
        if (page == MainPage.KeepAwake) RefreshKeepAwake();
        if (page == MainPage.Translation) _controller.Run(_translation.OpenAsync);
    }

    private void StopRecordingShortcut()
    {
        foreach (var row in _shortcuts.Values) row.Recorder.Stop();
    }

    public void SetStatus(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) message = _controller.SettingsLoadWarning ?? "";
        _statusText.Text = message;
        _settingsMessage.Text = message;
        _settingsMessage.IsVisible = !string.IsNullOrWhiteSpace(message);
        _status.IsVisible = !string.IsNullOrWhiteSpace(message);
        _noticeTimer.Stop();
        if (_status.IsVisible && message != _controller.SettingsLoadWarning) _noticeTimer.Start();
    }

    public void Refresh()
    {
        var settings = _controller.Settings;
        var capture = settings.ScreenPasteEnabled;
        var folders = settings.FolderJumpEnabled;
        _updating = true;
        _captureToggle.IsChecked = capture; _folderToggle.IsChecked = folders;
        _folderBarToggle.IsChecked = settings.ShowFolderJumpBar;
        _folderBarToggle.IsEnabled = folders;
        _folderHotkeyToggle.IsChecked = settings.FolderJumpHotkeyEnabled;
        _folderHotkeyToggle.IsEnabled = folders;
        _newFolderWithSelectionToggle.IsChecked = settings.NewFolderWithSelectionEnabled;
        _startupToggle.IsChecked = _controller.Startup.Enabled; _failureToggle.IsChecked = settings.ShowFailureNotifications;
        _systemScreenshotShortcutToggle.IsChecked = settings.TakeOverSystemScreenshotShortcut;
        _updating = false;

        // 截图: the permission bar owns the page's single primary button while it is shown.
        var needsPermission = capture && _controller.CapturePermissionNeeded;
        _capturePermission.IsVisible = needsPermission;
        _capturePermissionButton.Content = _controller.ScreenPermissionRequested ? "打开设置" : "去授权";
        AutomationProperties.SetName(_capturePermissionButton, _controller.ScreenPermissionRequested ? "打开屏幕录制设置" : "允许屏幕录制");
        SetCaptureButton(primary: !needsPermission);
        _captureOff.IsVisible = !capture;
        _captureContent.IsVisible = capture;
        _captureButton.IsVisible = _captureButton.IsEnabled = capture;
        foreach (var row in _shortcuts.Values) row.Refresh();
        if (_systemScreenshotShortcut.IsVisible)
        {
            var canTakeOver = _controller.CanTakeOverSystemScreenshotShortcut;
            var active = _controller.Platform.IsSystemScreenshotShortcutTakeoverActive;
            _systemScreenshotShortcutToggle.IsEnabled = canTakeOver || settings.TakeOverSystemScreenshotShortcut;
            _systemScreenshotShortcut.SetDescription(!canTakeOver
                ? "启用截图与贴图，并将显隐贴图恢复为默认快捷键后可用"
                : active ? "⌘⇧3 显示或隐藏贴图。关闭开关后恢复系统截图"
                : settings.TakeOverSystemScreenshotShortcut ? "接管未生效，请检查辅助功能授权后重新开启"
                : "允许辅助功能后，用 ⌘⇧3 显示或隐藏贴图",
                error: canTakeOver && settings.TakeOverSystemScreenshotShortcut && !active);
        }
        var cache = new DirectoryInfo(_controller.CacheDirectory);
        _cachePath.Text = cache.Parent?.FullName == Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
            ? "图片 / " + cache.Name : cache.Name;
        ToolTip.SetTip(_cachePath, cache.FullName);
        AutomationProperties.SetName(_cachePath, cache.FullName);

        // 文件夹跳转
        var folderPermission = _controller.HasFolderPermission;
        _folderPermission.IsVisible = folders && !folderPermission;
        _dialogOptions.IsVisible = folders;
        _shortcuts[HotkeyAction.Folder].IsVisible = folders && !_folderPermission.IsVisible && settings.FolderJumpHotkeyEnabled;
        var directory = _controller.FolderDirectory;
        _folderHero.Title.Text = !folders ? "文件夹跳转已关闭" : !folderPermission ? "等待辅助功能授权"
            : string.IsNullOrEmpty(directory) ? "使用用户主目录" : "当前目标 · " + new DirectoryInfo(directory).Name;
        _folderHero.Title.MaxLines = 2; _folderHero.Title.TextTrimming = TextTrimming.CharacterEllipsis;
        _folderHero.Detail.Text = !folders ? "开启后可在打开或保存对话框中跳转。" : !folderPermission ? "允许 Tbox 读取访达当前打开的文件夹。"
            : string.IsNullOrEmpty(directory) ? "尚未读取到其他文件夹，跳转时会使用主目录。" : directory;
        ToolTip.SetTip(_folderHero.Detail, _folderHero.Detail.Text);

        // 速览
        var quickLook = settings.QuickLook;
        _updating = true;
        _quickLookToggle.IsChecked = quickLook.Enabled;
        _quickLookMethod.SelectedIndex = quickLook.SpaceToActivate ? 0 : 1;
        foreach (var (key, toggle) in _quickLookSwitches) toggle.IsChecked = QuickLookFlag(quickLook, key);
        _quickLookWrap.IsChecked = quickLook.WrapText;
        _quickLookFont.SelectedIndex = Nearest(QuickLookFontSizes, QuickLookPolicy.ClampFontSize(quickLook.TextFontSize));
        _quickLookMaxSize.SelectedIndex = Nearest(QuickLookMaxSizes, QuickLookPolicy.ClampMaxTextKb(quickLook.MaxTextFileSizeKb));
        _updating = false;
        _quickLookHero.Title.Text = quickLook.Enabled ? "预览所选文件" : "速览已关闭";
        _quickLookHero.Detail.Text = "在资源管理器中选中文件，按所选按键打开速览。";
        _quickLookMethod.IsVisible = quickLook.Enabled;
        _quickLookSettings.IsVisible = quickLook.Enabled;
        _shortcuts[HotkeyAction.QuickLook].IsVisible = quickLook.Enabled && !quickLook.SpaceToActivate;

        // 通用
        _startup.SetDescription(_controller.Startup.Message ?? "启动后只在托盘运行，不打开窗口");
        _cancelStartup.IsVisible = _controller.Startup.RequiresApproval;

        if (CurrentPage == MainPage.KeepAwake) RefreshKeepAwake();
        RefreshWindowTopmost();
        RefreshDots();
        RefreshShell();
        RefreshRecent();
    }

    // The Mac lid switch reports the applied state when the main switch is on.
    private void RefreshKeepAwake()
    {
        var request = KeepAwakeRequest.From(_controller.Settings);
        var applied = _controller.KeepAwake;
        var authorizing = _controller.KeepAwakeAuthorizing;
        var needsApproval = _controller.KeepAwakeLidService == LidServiceState.RequiresApproval;
        var unavailable = _controller.KeepAwakeLidService == LidServiceState.Unavailable;
        var pending = needsApproval || unavailable;
        // A successful helper reply can be followed by a separate change to the global power policy.
        // Observe it only while this page is active. Never reassert a setting from the timer.
        var verifyLid = _controller.KeepAwakeLidNeedsAuthorization && request.Lid && applied.Lid;
        var sleep = _controller.KeepAwakeHasLid && (pending || verifyLid || !request.Lid && !authorizing)
            ? _controller.SystemSleep : SystemSleepStatus.Normal;
        _lastSleep = sleep;
        if (verifyLid && IsActive && IsVisible && !_controller.IsQuitting) _lidMonitor.Start();
        else _lidMonitor.Stop();
        var unconfirmed = verifyLid && sleep != SystemSleepStatus.Disabled;
        _updating = true;
        _awakeToggle.IsChecked = request.System;
        _awakeDisplayToggle.IsChecked = request.Display;
        _awakeLidToggle.IsChecked = _controller.KeepAwakeHasLid && request.Lid
            && (!_controller.KeepAwakeLidNeedsAuthorization || applied.Lid && !unconfirmed);
        _updating = false;
        // Always keep recovery and permission controls reachable, including
        // when a system setting still needs attention after the master is off.
        _awakeOptions.IsVisible = request.System || applied.System || authorizing || pending || sleep != SystemSleepStatus.Normal;
        _awakeDisplayToggle.IsEnabled = request.System;
        _awakeLidToggle.IsEnabled = request.System && _controller.KeepAwakeHasLid && !authorizing;
        _awakeLidApproval.IsVisible = _controller.KeepAwakeHasLid && pending;
        _awakeLidApproval.IsEnabled = !authorizing;
        _cancelLidRequest.IsVisible = (pending || unconfirmed) && request.Lid;
        _cancelLidRequest.IsEnabled = !authorizing;
        _awakeLid.SetDescription(!_controller.KeepAwakeHasLid ? "这台电脑没有可合上的盖子"
            : authorizing ? "正在应用合盖设置…"
            : unconfirmed ? "点击开关重试，或取消已保存的开启请求"
            : pending && sleep != SystemSleepStatus.Normal ? "确认能睡眠后再放进包里，以免过热"
            : unavailable ? "尚未生效，返回 Tbox 后会自动重试"
            : needsApproval ? "请在「登录项与扩展」中允许 Tbox 在后台运行"
            : "笔记本合盖后继续运行。放进包里前请关闭，以免过热");
        _restoreSleep.IsVisible = sleep == SystemSleepStatus.Disabled && !pending && !request.Lid;
        if (unconfirmed)
        {
            _awakeStatus.Content = Ui.Status(authorizing ? "正在应用合盖设置…" : "合盖唤醒未确认", DesignTokens.AttentionDot);
            _awakeHero.Title.Text = sleep == SystemSleepStatus.Normal ? "系统已允许合盖睡眠" : "无法确认合盖睡眠状态";
            _awakeHero.Detail.Text = sleep == SystemSleepStatus.Normal
                ? "系统睡眠设置已更改。需要合盖后继续运行时，请重新打开下方开关。"
                : "当前无法读取系统设置。确认能睡眠后再把电脑放进包里。";
            return;
        }
        if (unavailable)
        {
            _awakeStatus.Content = Ui.Status(authorizing ? "正在重试…" : "合盖组件未连接", DesignTokens.AttentionDot);
            _awakeHero.Title.Text = sleep switch
            {
                SystemSleepStatus.Disabled => "系统仍禁止合盖睡眠",
                SystemSleepStatus.Unknown => "无法确认合盖睡眠状态",
                _ => request.Lid ? "合盖唤醒尚未开启" : "系统已允许合盖睡眠"
            };
            _awakeHero.Detail.Text = "请先另存临时素材。在「登录项」中关闭再开启 Tbox 后台活动，然后重新打开 Tbox。";
            return;
        }
        if (sleep != SystemSleepStatus.Normal && !verifyLid)
        {
            _awakeStatus.Content = Ui.Status(applied.System ? "保持唤醒已开启" : "保持唤醒已关闭", DesignTokens.AttentionDot);
            _awakeHero.Title.Text = sleep == SystemSleepStatus.Disabled ? "系统仍禁止合盖睡眠" : "无法确认合盖睡眠状态";
            _awakeHero.Detail.Text = sleep == SystemSleepStatus.Unknown ? "请检查系统电源设置，确认合盖后能睡眠再放进包里。"
                : needsApproval ? "请先允许 Tbox 在后台运行，再恢复睡眠。"
                : "恢复后，其他应用设置的全局睡眠限制也会解除。";
            return;
        }
        _awakeHero.Title.Text = applied.System ? "电脑保持唤醒中" : "电脑会按系统设置睡眠";
        _awakeStatus.Content = authorizing ? Ui.Status("正在应用合盖设置…", DesignTokens.AttentionDot)
            : needsApproval ? Ui.Status("合盖唤醒待授权", DesignTokens.AttentionDot)
            : Ui.Status(applied.Summary, applied.System ? DesignTokens.Ready : DesignTokens.Hint);
        _awakeHero.Detail.Text = applied.System ? "关闭标题旁的开关即可恢复。" : "打开标题旁的开关后，将恢复上次的屏幕与合盖设置。";
    }

    internal void RefreshWindowTopmost()
    {
        if (_controller.WindowTopmost is not { } topmost) return;
        var settings = _controller.Settings;
        var enabled = settings.WindowTopmostEnabled;
        _updating = true;
        _topmostToggle.IsChecked = enabled;
        _topmostBorder.IsChecked = settings.WindowTopmostBorder;
        _updating = false;
        _topmostOptions.IsVisible = enabled;
        _shortcuts[HotkeyAction.WindowTopmost].IsVisible = enabled;
        _topmostBorder.IsEnabled = enabled;
        _topmostScreenPermission.IsVisible = enabled && topmost.NeedsScreenPermission;
        _topmostAccessPermission.IsVisible = enabled && topmost.NeedsAccessibilityPermission;
        _attention[MainPage.WindowTopmost] = enabled && _controller.HasHotkeyConflictFor(HotkeyAction.WindowTopmost) ? DesignTokens.Recording
            : _topmostScreenPermission.IsVisible || _topmostAccessPermission.IsVisible ? DesignTokens.AttentionDot : null;
        var windows = topmost.Windows;
        _topmostHero.Title.Text = !enabled ? "窗口置顶已关闭" : windows.Count == 0 ? "暂无置顶窗口" : $"{windows.Count} 个窗口已置顶";
        _topmostHero.Detail.Text = !enabled ? $"启用后，按 {ShortcutLabels.Label(HotkeyAction.WindowTopmost)} 置顶当前窗口。"
            : OperatingSystem.IsMacOS() ? "在目标窗口按快捷键建立实时浮窗，点击浮窗可返回原窗口。" : "在目标窗口按快捷键置顶，再按一次即可解除。";
        _topmostClear.IsVisible = windows.Count > 0;
        RefreshAttention();
        if (_shownTopmostWindows?.SequenceEqual(windows) == true) return;
        _shownTopmostWindows = [.. windows];
        _topmostList.Content = windows.Count == 0 ? Spaced(Ui.Description("置顶后可以在这里逐个解除。"), 6) : Ui.Rows(windows.Select(window =>
            new SettingsLine(window.Title, "", Ui.Button("解除", () => topmost.Remove(window.Id), $"解除{window.Title}置顶"))).ToArray());
    }

    // Red = hotkey conflict, yellow = permission needed or an update is available.
    private void RefreshDots()
    {
        var capture = _controller.Settings.ScreenPasteEnabled;
        _attention[MainPage.Capture] = capture && _controller.HasConflictIn(capture: true) ? DesignTokens.Recording
            : capture && _controller.CapturePermissionNeeded ? DesignTokens.AttentionDot : null;
        var folders = _controller.Settings.FolderJumpEnabled;
        _attention[MainPage.Folders] = folders && _controller.HasConflictIn(capture: false) ? DesignTokens.Recording
            : folders && !_controller.HasFolderPermission ? DesignTokens.AttentionDot : null;
        _attention[MainPage.QuickLook] = _controller.Settings.QuickLook is { Enabled: true, SpaceToActivate: false } &&
            _controller.HasHotkeyConflictFor(HotkeyAction.QuickLook) ? DesignTokens.Recording : null;
        var otherConflict = capture && (_controller.HasHotkeyConflictFor(HotkeyAction.Pin) || _controller.HasHotkeyConflictFor(HotkeyAction.Toggle));
        _attention[MainPage.Settings] = otherConflict || _controller.HasHotkeyConflictFor(HotkeyAction.OpenMain) ? DesignTokens.Recording
            : _update.UpdateAvailable ? DesignTokens.AttentionDot : null;
        RefreshAttention();
    }

    private void Wire()
    {
        void On(ToggleSwitch toggle, Func<bool, Task> change) =>
            toggle.IsCheckedChanged += (_, _) => { if (!_updating) _controller.Run(() => change(toggle.IsChecked == true)); };
        On(_captureToggle, enabled => _controller.SetModulesAsync(enabled, null));
        On(_systemScreenshotShortcutToggle, _controller.SetSystemScreenshotShortcutTakeoverAsync);
        On(_folderToggle, enabled => _controller.SetModulesAsync(null, enabled));
        On(_folderBarToggle, _controller.SetFolderJumpBarAsync);
        On(_folderHotkeyToggle, _controller.SetFolderJumpHotkeyAsync);
        On(_newFolderWithSelectionToggle, _controller.SetNewFolderWithSelectionAsync);
        On(_startupToggle, _controller.SetStartupAsync);
        On(_failureToggle, _controller.SetFailureNotificationsAsync);
        On(_quickLookToggle, enabled => _controller.SetQuickLookAsync(current => current with { Enabled = enabled }));
        On(_topmostToggle, _controller.SetWindowTopmostEnabledAsync);
        On(_topmostBorder, _controller.SetWindowTopmostBorderAsync);
        _quickLookMethod.SelectionChanged += (_, _) =>
        {
            if (_updating || _quickLookMethod.SelectedIndex < 0) return;
            var space = _quickLookMethod.SelectedIndex == 0;
            _controller.Run(() => _controller.SetQuickLookAsync(current => current with { SpaceToActivate = space }));
        };
        foreach (var (key, toggle) in _quickLookSwitches)
            On(toggle, value => _controller.SetQuickLookAsync(current => WithQuickLookFlag(current, key, value)));
        On(_quickLookWrap, value => _controller.SetQuickLookAsync(current => current with { WrapText = value }));
        _quickLookFont.SelectionChanged += (_, _) =>
        {
            if (_updating || _quickLookFont.SelectedIndex < 0) return;
            var size = QuickLookFontSizes[_quickLookFont.SelectedIndex];
            _controller.Run(() => _controller.SetQuickLookAsync(current => current with { TextFontSize = size }));
        };
        _quickLookMaxSize.SelectionChanged += (_, _) =>
        {
            if (_updating || _quickLookMaxSize.SelectedIndex < 0) return;
            var limit = QuickLookMaxSizes[_quickLookMaxSize.SelectedIndex];
            _controller.Run(() => _controller.SetQuickLookAsync(current => current with { MaxTextFileSizeKb = limit }));
        };
        On(_awakeToggle, _controller.SetKeepAwakeAsync);
        On(_awakeDisplayToggle, _controller.SetKeepAwakeDisplayAsync);
        On(_awakeLidToggle, _controller.SetKeepAwakeLidAsync);
        _awakeLidApproval.Click += (_, _) => _controller.Run(_controller.RequestKeepAwakeApprovalAsync);
        _cancelLidRequest.Click += (_, _) => _controller.Run(() => _controller.SetKeepAwakeLidAsync(false));
        _restoreSleep.Click += (_, _) => _controller.Run(_controller.RestoreSystemSleepAsync);
    }

    private void BuildPages()
    {
        var openCache = Ui.Link(OperatingSystem.IsMacOS() ? "在访达中显示" : "打开文件夹", () => RunCommand(_controller.OpenCache));
        _recentEmpty.Margin = new Thickness(0, 6, 0, 0);
        var history = new SettingsLine("截图历史", "截图时按 , / . 翻看最近 7 天的截图，最多 50 张",
            Ui.Button("清除…", () => _controller.Run(_controller.ClearCaptureHistoryAsync), "清除截图历史"));
        var otherShortcuts = new List<Control> { _shortcuts[HotkeyAction.Pin], _shortcuts[HotkeyAction.Toggle] };
        if (_systemScreenshotShortcut.IsVisible) otherShortcuts.Add(_systemScreenshotShortcut);
        otherShortcuts.Add(history);
        _captureContent.Children.AddRange([
            Ui.GroupHeader("最近截图", openCache), _recent, _recentEmpty,
            Ui.GroupHeader("截图设置"), Ui.Rows(_shortcuts[HotkeyAction.Capture], _cache)
        ]);
        AddPage(MainPage.Capture, PageHeader("截图", _captureToggle, _captureButton),
            Spaced(_capturePermission, 12), Spaced(_captureOff, 12), _captureContent);

        _pages[MainPage.VideoConverter] = new ScrollViewer
        {
            Content = Converter, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch
        };
        _pages[MainPage.ImageResizer] = new ScrollViewer
        {
            Content = ImageResizer, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch
        };
        _dialogOptions.Children.AddRange([
            Ui.GroupHeader("文件对话框"),
            Ui.Rows(new SettingsLine("显示文件对话框跳转栏", "", _folderBarToggle),
                new SettingsLine("启用文件夹跳转快捷键", "", _folderHotkeyToggle))
        ]);
        ToolTip.SetTip(_folderBarToggle, "在打开和保存对话框旁显示可跳转的文件夹");
        ToolTip.SetTip(_folderHotkeyToggle, "直接跳到首个推荐目录。关闭后仍可点击跳转栏");
        var folderContent = new List<Control>
        {
            PageHeader("文件夹跳转", _folderToggle), Spaced(_folderHero, 14), _dialogOptions
        };
        if (_controller.SupportsNewFolderWithSelection)
        {
            folderContent.Add(Ui.GroupHeader("资源管理器右键菜单"));
            folderContent.Add(Ui.Rows(new SettingsLine("用所选项目新建文件夹", "在资源管理器右键选中文件或文件夹，直接收纳到新建文件夹", _newFolderWithSelectionToggle)));
        }
        AddPage(MainPage.Folders, folderContent.ToArray());

        if (_controller.SupportsQuickLook)
            AddPage(MainPage.QuickLook, PageHeader("速览", _quickLookToggle), Spaced(_quickLookHero, 14), _quickLookSettings);
        _awakeLid.Trailing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _awakeLidApproval, _awakeLidToggle } };
        if (_controller.WindowTopmost is not null)
        {
            _topmostOptions.Children.AddRange([
                Spaced(_topmostScreenPermission, 12), Spaced(_topmostAccessPermission, 12),
                Ui.GroupHeader("已置顶的窗口", _topmostClear), _topmostList,
                Ui.GroupHeader("外观"), Ui.Rows(new SettingsLine("显示紫色边框", "仅标记由 Tbox 置顶的窗口", _topmostBorder))
            ]);
            AddPage(MainPage.WindowTopmost, PageHeader("窗口置顶", _topmostToggle), Spaced(_topmostHero, 14), _topmostOptions);
        }
        _awakeOptions.Children.AddRange([
            Ui.GroupHeader("屏幕与合盖"), Ui.Rows(new SettingsLine("保持屏幕常亮", "关闭后屏幕可按系统设置熄灭，电脑不睡眠", _awakeDisplayToggle), _awakeLid),
            Spaced(Ui.Note("Tbox 会记住你的选择，下次启动时重新应用。退出时会请求系统恢复原来的睡眠设置。"), 18)
        ]);
        AddPage(MainPage.KeepAwake, PageHeader("保持唤醒", _awakeToggle), Spaced(_awakeHero, 14), _awakeOptions);

        AddPage(MainPage.Translation, _translation);
        AddPage(MainPage.Ssh, new SshPage(_ssh, OperatingSystem.IsWindows()));

        var feedback = new SurfaceButton("反馈问题", () => _controller.Run(async () =>
        {
            if (!await Launcher.LaunchUriAsync(new Uri("https://github.com/xsddpx/Tbox/issues"))) SetStatus("无法打开反馈页面。");
        }));
        feedback.Content = new SettingsLine("反馈问题", "在 GitHub 提交问题或建议", new LineIcon(IconKind.Chevron, brush: Brush.Parse(DesignTokens.Hint)) { Width = 16, Height = 16 });
        Hover(feedback, DesignTokens.Hover, 8);
        AddPage(MainPage.Settings, _update,
            Ui.GroupHeader("应用行为"), Ui.Rows(_startup, _shortcuts[HotkeyAction.OpenMain],
                new SettingsLine("隐藏素材预览", "隐藏最近截图和暂存台中的画面、文件名与文字。", _privacySwitch),
                new SettingsLine("自动播放素材预览", "在暂存台静音循环播放选中的视频或动图。", _playSwitch),
                new SettingsLine("贴图后收起暂存台", "从素材卡片贴图后，主窗口收起为浮动条。", _pinSwitch),
                new SettingsLine("浮动条自动收起", "指针离开后只保留图标，移入时展开。", _barSwitch),
                new SettingsLine("失败时提示", "操作失败时在屏幕角落说明原因", _failureToggle)),
            Ui.GroupHeader("贴图与截图历史"), Ui.Rows([.. otherShortcuts]),
            Spaced(_models, 24), Spaced(feedback, 20));
    }

    private static Expander Disclosure(string name, Control content)
    {
        var group = new Expander { Header = name, Content = content, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 10, 0, 0), Background = Brushes.Transparent };
        AutomationProperties.SetName(group, name);
        return group;
    }

    private void AddPage(MainPage key, params Control[] content)
    {
        var panel = new StackPanel { Margin = new Thickness(16, 4, 16, 12) };
        foreach (var child in content) panel.Children.Add(child);
        _pages[key] = new ScrollViewer
        {
            Content = panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
    }

    private static T Spaced<T>(T control, double top) where T : Control { control.Margin = new Thickness(0, top, 0, 0); return control; }

    private static Grid PageHeader(string title, ToggleSwitch? toggle, Control? action = null)
    {
        var label = Ui.Text(title, DesignTokens.PageTitle);
        label.FontWeight = FontWeight.SemiBold;
        label.VerticalAlignment = VerticalAlignment.Center;
        var group = new StackPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Spacing = 14, Children = { label }
        };
        if (toggle is not null) { toggle.VerticalAlignment = VerticalAlignment.Center; group.Children.Add(toggle); }
        var header = new Grid { ColumnDefinitions = new("*,Auto"), MinHeight = 36, Children = { group } };
        if (action is not null) header.Children.Add(Ui.Column(action, 1));
        return header;
    }

    // Secondary operations remain available on the capture command and on the
    // selection toolbar without adding more panels or a second launcher.
    private void ConfigureCaptureActions()
    {
        var menu = new ContextMenu();
        menu.Items.Add(MenuItem("贴出剪贴板", () => _controller.Run(_controller.PinClipboardAsync)));
        menu.Items.Add(MenuItem("长截图", () => _controller.Run(_controller.LongCaptureAsync)));
        menu.Items.Add(MenuItem("录屏", () => _controller.Run(_controller.RecordRegionAsync)));
        menu.Items.Add(MenuItem("识别剪贴板图片", () => _controller.Run(_controller.OcrClipboardAsync)));
        menu.Items.Add(MenuItem("选择图片识别文字…", () => _controller.Run(_controller.OpenImageForOcrAsync)));
        _captureButton.ContextMenu = menu;
    }

    private void SetCaptureButton(bool primary)
    {
        if (_captureButton.Content is StackPanel && _captureButton.Classes.Contains("accent") == primary) return;
        _captureButton.Classes.Set("accent", primary);
        _captureButton.Content = Ui.Row(new LineIcon(IconKind.Capture,
            brush: primary ? ShelfUi.OnLime : Strong) { Width = 17, Height = 17, VerticalAlignment = VerticalAlignment.Center },
            new TextBlock { Text = "开始截图", FontSize = 13, FontWeight = FontWeight.SemiBold,
                VerticalAlignment = VerticalAlignment.Center });
    }

    // Peek's settings: 激活, 行为. Titles and descriptions follow its Chinese strings.
    private static readonly (string Key, string Title, string? Description)[] QuickLookBehaviour =
    [
        ("PreviewImages", "图片", null),
        ("PreviewText", "文本", null),
        ("PreviewAudio", "音频", null),
        ("AlwaysOnTop", "“速览”窗口始终在前端显示", null),
        ("ShowInTaskbar", "在任务栏上显示速览图标", null),
        ("CloseAfterLosingFocus", "失去焦点后自动关闭“速览”窗口", null),
        ("ConfirmFileDelete", "在删除文件之前确认", "在将文件移动到回收站之前，系统将要求你确认"),
        ("ShowFileInfoTooltip", "显示文件预览工具提示", "将鼠标悬停在预览上时显示文件信息作为工具提示")
    ];

    private static int Nearest(int[] values, int value)
    {
        var best = 0;
        for (var i = 1; i < values.Length; i++) if (Math.Abs(values[i] - value) < Math.Abs(values[best] - value)) best = i;
        return best;
    }

    private static bool QuickLookFlag(QuickLookSettings settings, string key) => key switch
    {
        "PreviewImages" => settings.PreviewImages, "PreviewText" => settings.PreviewText, "PreviewAudio" => settings.PreviewAudio,
        "AlwaysOnTop" => settings.AlwaysOnTop, "ShowInTaskbar" => settings.ShowInTaskbar, "CloseAfterLosingFocus" => settings.CloseAfterLosingFocus,
        "ConfirmFileDelete" => settings.ConfirmFileDelete, _ => settings.ShowFileInfoTooltip
    };

    private static QuickLookSettings WithQuickLookFlag(QuickLookSettings settings, string key, bool value) => key switch
    {
        "PreviewImages" => settings with { PreviewImages = value }, "PreviewText" => settings with { PreviewText = value },
        "PreviewAudio" => settings with { PreviewAudio = value },
        "AlwaysOnTop" => settings with { AlwaysOnTop = value }, "ShowInTaskbar" => settings with { ShowInTaskbar = value },
        "CloseAfterLosingFocus" => settings with { CloseAfterLosingFocus = value }, "ConfirmFileDelete" => settings with { ConfirmFileDelete = value },
        _ => settings with { ShowFileInfoTooltip = value }
    };

    private Control QuickLookSettingsRows()
    {
        var types = new List<Control>();
        var behaviour = new List<Control>();
        var fileActions = new List<Control>();
        foreach (var (key, title, description) in QuickLookBehaviour)
        {
            var toggle = Switch(title);
            _quickLookSwitches[key] = toggle;
            var group = key switch
            {
                "PreviewImages" or "PreviewText" or "PreviewAudio" => types,
                "ConfirmFileDelete" => fileActions,
                _ => behaviour
            };
            group.Add(new SettingsLine(title, description ?? "", toggle));
        }
        foreach (var size in QuickLookFontSizes) _quickLookFont.Items.Add(size.ToString(CultureInfo.InvariantCulture));
        foreach (var kb in QuickLookMaxSizes) _quickLookMaxSize.Items.Add(QuickLookPolicy.ReadableSize(kb * 1024L, false));
        AutomationProperties.SetName(_quickLookFont, "字号"); AutomationProperties.SetName(_quickLookMaxSize, "可预览的最大文件大小");
        var hint = Ui.Note("关闭的类型只显示文件信息。仍可预览视频、PDF、压缩包、文件夹等。←/→ 切换，Enter 打开，Delete 删除，Esc 关闭。");
        return new StackPanel { Children =
        {
            Ui.GroupHeader("预览类型"), Ui.Rows([.. types]),
            Disclosure("预览窗口与文件操作", Ui.Rows([.. behaviour, .. fileActions])),
            Disclosure("文本和代码文件", Ui.Rows(
                new SettingsLine("自动换行", "", _quickLookWrap),
                new SettingsLine("字号", "", _quickLookFont),
                new SettingsLine("可预览的最大文件大小", "超过时只显示文件开头部分", _quickLookMaxSize))),
            Spaced(hint, 18)
        } };
    }

    private void RefreshShortcutLabels()
    {
        ToolTip.SetTip(_captureButton, $"截图 · {ShortcutLabels.Capture}\n右键可贴图、长截图、录屏或识别文字");
        AutomationProperties.SetName(_captureButton, $"截图 · {ShortcutLabels.Capture}");
        foreach (var row in _shortcuts.Values) row.Refresh();
    }

    private string? _recentDirectory;
    private bool _recentPending;
    private CancellationTokenSource? _recentStop;
    internal Task RecentRefresh { get; private set; } = Task.CompletedTask;

    private void StopRecentRefresh()
    {
        _recentPending = false;
        _recentStop?.Cancel();
    }

    private void RefreshRecent()
    {
        if (_controller.Settings.ShelfPrivate || !_controller.Settings.ScreenPasteEnabled)
        {
            ReleaseThumbnails();
            _recentEmpty.Text = "素材预览已隐藏，可在设置中恢复。";
            return;
        }
        _recentEmpty.Text = "截图后会显示在这里。";
        if (!IsVisible || CurrentPage != MainPage.Capture || _controller.IsQuitting) return;
        if (_recentDirectory != _controller.CacheDirectory)
        {
            ReleaseThumbnails();
            _recentDirectory = _controller.CacheDirectory;
        }
        _recentPending = true;
        if (RecentRefresh.IsCompleted) RecentRefresh = RefreshRecentAsync();
    }

    // Coalesce activation, settings and save notifications into one worker plus one pending refresh.
    // Only the UI thread owns existing bitmaps. The worker receives file identities, never controls.
    private async Task RefreshRecentAsync()
    {
        await Task.Yield();
        while (_recentPending && IsVisible && CurrentPage == MainPage.Capture && !_controller.IsQuitting)
        {
            _recentPending = false;
            var cache = _controller.Cache;
            var known = _thumbnails.Keys.ToHashSet();
            var decoded = new Dictionary<RecentFile, Bitmap>();
            using var stop = _recentStop = new CancellationTokenSource();
            try
            {
                var files = await Task.Run(() => ReadRecent(cache, known, decoded, stop.Token));
                if (stop.IsCancellationRequested || cache != _controller.Cache || _controller.IsQuitting) continue;
                if (files.AsSpan().SequenceEqual(_recentFiles)) continue;
                _recentFiles = files;
                _recent.Children.Clear();
                var previous = _thumbnails;
                _thumbnails = [];
                foreach (var file in files)
                {
                    if (!previous.Remove(file, out var bitmap) && !decoded.Remove(file, out bitmap)) continue;
                    _thumbnails.Add(file, bitmap);
                    _recent.Children.Add(RecentThumbnail(file, bitmap));
                }
                foreach (var bitmap in previous.Values) bitmap.Dispose();
                LayoutRecent();
                _recent.IsVisible = _recent.Children.Count > 0;
                _recentEmpty.IsVisible = !_recent.IsVisible;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                AppLog.Write("Reading recent captures failed: " + error.GetType().Name);
            }
            finally
            {
                _recentStop = null;
                foreach (var bitmap in decoded.Values) bitmap.Dispose();
            }
        }
    }

    private static RecentFile[] ReadRecent(CaptureCache cache, HashSet<RecentFile> known,
        Dictionary<RecentFile, Bitmap> decoded, CancellationToken token)
    {
        var ready = new List<RecentFile>(RecentCount);
        foreach (var info in cache.GetRecentFiles(RecentCount, token))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var file = new RecentFile(info.FullName, info.LastWriteTimeUtc, info.CreationTimeUtc, info.Length);
                if (!known.Contains(file))
                {
                    using var stream = ShelfMedia.OpenSource(file.Path);
                    using var codec = SkiaSharp.SKCodec.Create(stream);
                    if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0) continue;
                    var size = ShelfMedia.Fit(codec.Info.Width, codec.Info.Height, ready.Count == 0 ? 1024 : 440);
                    using var pixels = ShelfMedia.OpenSource(file.Path);
                    decoded.Add(file, codec.Info.Width >= codec.Info.Height ?
                        Bitmap.DecodeToWidth(pixels, size.Width) : Bitmap.DecodeToHeight(pixels, size.Height));
                    info.Refresh();
                    if (!info.Exists || info.LastWriteTimeUtc != file.ModifiedUtc ||
                        info.CreationTimeUtc != file.CreatedUtc || info.Length != file.Length) continue;
                }
                ready.Add(file);
            }
            // Only successful decodes are reusable. Even an unchanged file may be readable on retry.
            // Avalonia.Skia 11.3 throws NullReferenceException for some unrecognized formats.
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException
                or InvalidOperationException or NullReferenceException or InvalidDataException) { }
        }
        return ready.ToArray();
    }

    private void LayoutRecent()
    {
        int count = _recent.Children.Count;
        _recent.ColumnDefinitions = new(count switch { 0 or 1 => "*", 2 => "*,*", _ => "3.18*,*" });
        _recent.RowDefinitions = new(count switch { 4 => "*,*,*", 3 => "*,*", _ => "*" });
        for (var index = 0; index < count; index++)
        {
            var tile = _recent.Children[index];
            Grid.SetColumn(tile, index == 0 ? 0 : 1);
            Grid.SetRow(tile, Math.Max(0, index - 1));
            Grid.SetRowSpan(tile, index == 0 ? _recent.RowDefinitions.Count : 1);
        }
    }

    private Control RecentThumbnail(RecentFile file, Bitmap bitmap)
    {
        var path = file.Path;
        var label = RecentCaptureLabel.Format(file.ModifiedUtc.ToLocalTime(), DateTime.Now);
        var time = Ui.Caption(label);
        time.Foreground = Brushes.White;
        var stamp = new Border
        {
            VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(6), Background = Brush.Parse("#88080912"), Padding = new Thickness(5, 1),
            CornerRadius = new CornerRadius(5), Child = time, IsHitTestVisible = false
        };
        var pin = OverlayButton(IconKind.Pin, $"贴到屏幕 · {label}", () => _controller.Run(() => _controller.PinFileAsync(path)));
        var copy = OverlayButton(IconKind.Copy, $"复制截图 · {label}", () => _controller.Run(() => _controller.CopyFileAsync(path)));
        var actions = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(87, 12, 14, 24)), IsVisible = false,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6), Children = { pin, copy } }
        };
        var frame = new Border
        {
            CornerRadius = new CornerRadius(10), ClipToBounds = true, BorderThickness = new Thickness(1), BorderBrush = Brush.Parse(DesignTokens.Border),
            Child = new Grid { Children = { new Image { Source = bitmap, Stretch = Stretch.UniformToFill }, stamp, actions } }
        };
        var card = new SurfaceButton($"打开截图 · {label}", () => _controller.Run(() => _controller.OpenCachedAsync(path))) { Content = frame, CornerRadius = new CornerRadius(10) };
        ToolTip.SetTip(card, $"{label} · {System.IO.Path.GetFileName(path)}");
        card.Resources["ButtonBackgroundPointerOver"] = Brushes.Transparent; card.Resources["ButtonBackgroundPressed"] = Brushes.Transparent;
        void Show(bool visible) { actions.IsVisible = visible; frame.BorderThickness = new Thickness(visible ? 2 : 1); frame.BorderBrush = visible ? Brush.Parse(DesignTokens.Accent) : Brush.Parse(DesignTokens.Border); }
        card.PointerEntered += (_, _) => Show(true);
        card.PointerExited += (_, _) => Show(false);
        // Keyboard users reach the two actions directly, so focus also reveals them.
        foreach (var button in new[] { card, pin, copy }) { button.GotFocus += (_, _) => Show(true); button.LostFocus += (_, _) => Show(card.IsPointerOver); }
        card.VerticalAlignment = VerticalAlignment.Stretch;
        return card;
    }

    private static Button OverlayButton(IconKind icon, string label, Action action)
    {
        var button = Ui.Button(label, action, label);
        button.Content = new LineIcon(icon, brush: Strong) { Width = 16, Height = 16 };
        button.Padding = new Thickness(6); button.MinHeight = 0; button.Width = button.Height = 28; button.MinWidth = 28;
        button.CornerRadius = new CornerRadius(7); button.BorderThickness = default;
        button.Background = Brush.Parse(DesignTokens.Surface);
        button.Resources["ButtonBackgroundPointerOver"] = Brush.Parse(DesignTokens.Hover);
        button.Resources["ButtonBackgroundPressed"] = Brush.Parse(DesignTokens.Hover);
        return button;
    }

    private void ReleaseThumbnails()
    {
        StopRecentRefresh();
        _recentFiles = [];
        _recent.Children.Clear();
        _recent.IsVisible = false;
        _recentEmpty.IsVisible = true;
        foreach (var bitmap in _thumbnails.Values) bitmap.Dispose();
        _thumbnails.Clear();
    }

    private static void Hover(Button button, string color, double radius)
    {
        button.CornerRadius = new CornerRadius(radius);
        button.Resources["ButtonBackgroundPointerOver"] = Brush.Parse(color);
        button.Resources["ButtonBackgroundPressed"] = Brush.Parse(DesignTokens.Hover);
        foreach (var state in new[] { "", "PointerOver", "Pressed", "Disabled" }) button.Resources["ButtonForeground" + state] = Strong;
        button.Resources["ButtonBackgroundDisabled"] = Brushes.Transparent;
    }

    private static ToggleSwitch Switch(string label)
    {
        var toggle = new ToggleSwitch { OnContent = null, OffContent = null, MinWidth = 0 };
        AutomationProperties.SetName(toggle, label);
        return toggle;
    }

    private static MenuItem MenuItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private void RunCommand(Action action)
    {
        SetStatus("");
        _controller.Run(() => { action(); return Task.CompletedTask; });
    }

}

// A 46 px settings row: name, one-line description and a trailing control or status.
internal class SettingsLine : Grid
{
    private readonly TextBlock _description = Ui.Description("");
    private Control? _trailing;
    private readonly bool _stacked;
    public SettingsLine(string title, string description, Control? trailing = null, bool stacked = false)
    {
        _stacked = stacked;
        if (stacked)
        {
            RowDefinitions = new("Auto,Auto,Auto"); RowSpacing = 3;
            Children.Add(Ui.Description(title));
            SetRow(_description, 2); Children.Add(_description);
            _description.MaxWidth = 185; _description.FontSize = DesignTokens.Caption;
            SetDescription(description);
            Trailing = trailing;
            return;
        }
        MinHeight = 46; ColumnSpacing = 14; ColumnDefinitions = new ColumnDefinitions("*,Auto");
        _description.FontSize = DesignTokens.Caption; _description.LineHeight = 16; _description.TextWrapping = TextWrapping.NoWrap;
        _description.TextTrimming = TextTrimming.CharacterEllipsis;
        Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 6), Children =
        {
            new TextBlock { Text = title, FontSize = DesignTokens.Body, Foreground = Brush.Parse(DesignTokens.Text) }, _description
        } });
        SetDescription(description);
        Trailing = trailing;
    }
    public Control? Trailing
    {
        get => _trailing;
        set
        {
            if (_trailing is not null) Children.Remove(_trailing);
            _trailing = value;
            if (value is null) return;
            value.VerticalAlignment = VerticalAlignment.Center;
            if (_stacked) SetRow(value, 1); else SetColumn(value, 1);
            Children.Add(value);
        }
    }
    public string Description => _description.Text ?? "";
    public void SetDescription(string text, bool error = false)
    {
        _description.Text = text; _description.IsVisible = text.Length > 0;
        _description.Foreground = Brush.Parse(error ? DesignTokens.Error : DesignTokens.Hint);
        ToolTip.SetTip(_description, text.Length > 0 ? text : null);
    }
}
