using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tbox.Desktop.Views;
using Xunit;

namespace Tbox.Desktop.Tests.Ssh;

public sealed class SshPageTests
{
    [AvaloniaFact]
    public void EquivalentBackgroundRefreshPreservesControlsButAChangedDeviceIsUpdated()
    {
        using var view = new Page(SignedIn());
        var connect = view.Find<Button>("连接 书房");
        view.Update(SignedIn());
        Assert.Same(connect, view.Find<Button>("连接 书房"));
        var updated = SignedIn();
        view.Update(updated with { Devices = updated.Devices.Select(d => d.Id == "office" ? d with { Online = false } : d).ToArray() });
        Assert.False(view.Find<Button>("连接 书房").IsEnabled);
        view.Update(SignedIn() with { Online = false });
        Assert.False(view.Find<Button>("连接 书房").IsEnabled);
        view.Update(SignedIn());
        Assert.True(view.Find<Button>("连接 书房").IsEnabled);
    }

    [AvaloniaFact]
    public void WaitingForDeviceRestoreDoesNotOfferASecondLogin()
    {
        using var view = new Page(new() { Configured = true, Restoring = true });
        Assert.True(view.HasText("正在恢复本机连接。若系统提示访问凭据，请在系统窗口中处理。等待时可使用其他工具。"));
        Assert.False(view.HasText("连接你的设备"));
        view.Update(new() { Configured = true });
        Assert.True(view.HasText("连接你的设备"));
        Assert.Empty(view.Requests);
    }

    [AvaloniaFact]
    public void LoginAndDeviceFieldsCenterTheEmptyCaretAndTypedText()
    {
        static void CheckLine(TextBox input)
        {
            var presenter = Assert.Single(input.GetVisualDescendants().OfType<TextPresenter>());
            var center = presenter.TranslatePoint(new Point(0, presenter.TextLayout.Height / 2), input)!.Value.Y;
            Assert.InRange(center, input.Bounds.Height / 2 - 1, input.Bounds.Height / 2 + 1);
        }

        using var view = new Page(new() { Configured = true });
        view.Click("选择登录方式");
        view.Click("使用 Tbox 账号登录");
        view.Find<TextBox>("Tbox 账号").Focus();
        view.CheckWidth("ssh-login-empty");
        foreach (var name in new[] { "Tbox 账号", "密码" })
        {
            var input = view.Find<TextBox>(name);
            CheckLine(input);
            view.Type(input, "test");
            CheckLine(input);
        }
        view.Click("取消");
        using var settings = new Page(SignedIn());
        settings.Click("本机设置");
        CheckLine(settings.Find<TextBox>("设备名称"));
        CheckLine(settings.Find<TextBox>("SSH 别名"));
    }

    [AvaloniaFact]
    public void UnconfiguredServiceNeverAcceptsCredentialsOrDisplaysPrivateDevices()
    {
        using var view = new Page(SignedIn() with { Configured = false });
        view.CheckWidth("ssh-unconfigured");
        Assert.False(view.HasText("其他电脑"));
        view.Click("选择登录方式");
        view.Click("使用 Google 登录");
        Assert.True(view.HasText("尚未配置 SSH 互连服务，暂时无法登录。"));
        view.Click("使用 Tbox 账号登录");
        Assert.False(view.Find<TextBox>("密码").IsEnabled);
        Assert.False(view.Find<Button>("登录").IsEnabled);
        Assert.Empty(view.Requests);
    }

    [AvaloniaFact]
    public void LoginMasksAndClearsThePasswordAndOnlyRequiresNonEmptyInput()
    {
        using var view = new Page(new() { Configured = true });
        view.CheckWidth("ssh-login");
        Assert.True(view.HasText("当前电脑"));
        Assert.True(view.HasText("未登录"));
        view.Click("选择登录方式");
        view.CheckWidth("ssh-providers");
        view.Click("收起登录方式");
        Assert.Empty(view.Requests);
        view.Click("选择登录方式");
        view.Click("使用 Tbox 账号登录");
        var username = view.Find<TextBox>("Tbox 账号");
        var password = view.Find<TextBox>("密码");
        Assert.NotEqual('\0', password.PasswordChar);
        Assert.False(password.IsUndoEnabled);
        username.Text = "owner";
        view.Click("登录");
        Assert.Empty(view.Requests);
        view.Type(password, "!");
        view.Update(view.State);
        Assert.Same(password, view.Find<TextBox>("密码"));
        Assert.Equal("!", password.Text);
        view.CheckWidth("ssh-password");
        view.Error = "登录失败";
        view.Click("登录");
        var request = Assert.Single(view.Requests);
        Assert.Equal(new SshPageRequest(SshPageAction.Login, Provider: "Tbox", Username: "owner", Password: "!"), request);
        Assert.DoesNotContain("!", request.ToString());
        Assert.True(string.IsNullOrEmpty(password.Text));
        Assert.True(view.HasText("登录失败"));
        Assert.False(view.HasText("其他电脑"));
        password.Text = "fixture";
        view.Click("取消");
        Assert.True(string.IsNullOrEmpty(password.Text));
    }

    [AvaloniaFact]
    public void ExternalLoginSendsOnlyTheSelectedProviderAndWaitsForTheService()
    {
        using var view = new Page(new() { Configured = true });
        view.Click("选择登录方式");
        foreach (var provider in new[] { "GitHub", "Google" })
        {
            view.Click($"使用 {provider} 登录");
            Assert.Equal(new SshPageRequest(SshPageAction.Login, Provider: provider), view.Requests.Last());
            Assert.True(view.HasText("连接你的设备"));
        }
        view.Update(SignedIn());
        Assert.True(view.HasText("其他电脑"));
        view.Click("我的账号");
        Assert.True(view.HasText("未关联"));
        view.Click("退出登录");
        Assert.Equal(2, view.Requests.Count);
        view.Click("退出登录");
        Assert.Equal(SshPageAction.Logout, view.Requests.Last().Action);
    }

    [AvaloniaFact]
    public void NarrowDeviceListPreservesOnlyExistingDirectSessionsDuringOutage()
    {
        var state = SignedIn();
        using var view = new Page(state);
        view.CheckWidth("ssh-devices");
        Assert.True(view.Find<Button>("连接 书房").IsEnabled);
        Assert.False(view.Find<Button>("连接 备用").IsEnabled);
        Assert.False(view.Find<Button>("连接 未授权").IsEnabled);
        view.Click("连接 书房");
        Assert.Equal(new SshPageRequest(SshPageAction.Connect, "office"), Assert.Single(view.Requests));
        view.Update(state with { Online = false });
        view.CheckWidth("ssh-outage");
        Assert.True(view.HasText("上次同步的设备"));
        Assert.True(view.HasText("待核验"));
        Assert.False(view.Find<Button>("连接 书房").IsEnabled);
        Assert.False(view.Find<Button>("连接 中继设备").IsEnabled);
        view.Click("查看会话 直连设备");
        view.CheckWidth("ssh-session");
        Assert.False(view.HasText("ssh home"));
        Assert.True(view.HasText("控制服务恢复并核验授权后才能复制 SSH 命令。"));
        view.Click("断开连接");
        Assert.Equal(new SshPageRequest(SshPageAction.Disconnect, "direct"), view.Requests.Last());
        view.Click("刷新");
        Assert.Equal(SshPageAction.Refresh, view.Requests.Last().Action);
    }

    [AvaloniaFact]
    public async Task CopyRequiresCurrentAuthorizationAndAManagedAlias()
    {
        var state = SignedIn();
        var remote = state.Devices.Single(d => d.Id == "direct");
        using var view = new Page(state);
        var copy = view.MenuItem(remote, "复制 SSH 命令");
        Assert.True(copy.IsEnabled);
        copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal("ssh home", await view.Clipboard.TryGetTextAsync());
        view.Click("查看会话 直连设备");
        Assert.True(view.HasText("ssh home"));
        view.Click("完成");
        var sleeping = remote with { Online = false, Session = null };
        view.Update(state with { Devices = [sleeping] });
        Assert.True(view.MenuItem(sleeping, "复制 SSH 命令").IsEnabled);
        Assert.False(view.Find<Button>("连接 直连设备").IsEnabled);
        await view.Clipboard.SetTextAsync("unchanged");
        foreach (var blocked in new[]
        {
            remote with { Receive = false }, remote with { LocalAliasReady = false },
            remote with { PendingRemoval = true }, remote with { Alias = "-bad" }
        })
        {
            view.Update(state with { Devices = [blocked] });
            Assert.False(view.MenuItem(blocked, "复制 SSH 命令").IsEnabled);
            view.Click("查看会话 直连设备");
            Assert.False(view.HasText("ssh " + blocked.Alias));
            view.Click("完成");
            copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Equal("unchanged", await view.Clipboard.TryGetTextAsync());
        }
        view.Update(state with { Online = false });
        Assert.False(view.MenuItem(remote, "复制 SSH 命令").IsEnabled);
        view.Update(state with { SignedIn = false });
        copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal("unchanged", await view.Clipboard.TryGetTextAsync());
    }

    [AvaloniaFact]
    public void AliasWarningKeepsTheReceiverOnlineButBlocksOutgoingActions()
    {
        const string warning = "已暂停从本机发起 SSH 连接。无法读写本机 SSH 配置，请检查文件和权限。";
        var state = SignedIn();
        var remote = state.Devices[0] with { LocalAliasReady = false };
        using var view = new Page(state with
        {
            Local = state.Local with { Receive = true, Account = "owner" },
            Message = warning,
            Devices = [remote]
        });
        Assert.True(view.HasText(warning));
        Assert.True(view.HasText("本机配置异常"));
        Assert.False(view.HasText("未允许连接"));
        view.CheckWidth("ssh-local-alias");
        Assert.True(view.HasText("允许连接 · owner"));
        Assert.False(view.HasText("上次同步的设备"));
        Assert.False(view.Find<Button>("连接 书房").IsEnabled);
        Assert.False(view.MenuItem(remote, "用 VS Code 打开").IsEnabled);
        Assert.False(view.MenuItem(remote, "复制 SSH 命令").IsEnabled);
        view.MenuItem(remote, "设备详情").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        view.CheckWidth("ssh-local-alias-detail");
        Assert.True(view.HasText("本机 SSH 别名不可用，请检查配置后刷新列表。"));
        view.Click("关闭");
        view.Update(state with { Devices = [remote with { Receive = false }] });
        Assert.True(view.HasText("未允许连接"));
        Assert.False(view.HasText("本机配置异常"));
        view.Update(state);
        Assert.False(view.HasText(warning));
        Assert.True(view.Find<Button>("连接 书房").IsEnabled);
    }

    [AvaloniaFact]
    public void BothPlatformsExplainDefaultAccessBeforeLoginAndOpenDevicesWithoutAnExtraPrompt()
    {
        foreach (var windows in new[] { true, false })
        foreach (var receive in new[] { true, false })
        {
            var state = SignedIn();
            using var view = new Page(new() { Configured = true }, isWindows: windows)
            {
                LoginResult = state with { Local = state.Local with { Receive = receive, Account = receive ? "owner" : "" } }
            };
            Assert.True(view.HasText("登录后，你已绑定的电脑即可连接本机。\n可在「本机设置」中关闭。"));
            view.Click("选择登录方式");
            view.Click("使用 GitHub 登录");
            Assert.True(view.HasText("其他电脑"));
            Assert.True(view.HasText(receive ? "允许连接 · owner" : "仅发起连接，未允许远程登录"));
            Assert.False(view.HasText("允许其他电脑连接本机？"));
            Assert.Single(view.Requests);
        }
    }

    [AvaloniaFact]
    public void MacCanStopReceivingWithoutChangingOutgoingConnections()
    {
        var state = SignedIn();
        using var view = new Page(state with { Local = state.Local with { Receive = true, Account = "owner" } });
        view.Click("本机设置");
        var toggle = view.Find<ToggleSwitch>("允许连接本机");
        Assert.True(toggle.IsChecked);
        Assert.False(view.HasText("允许登录的系统账户"));
        Assert.True(view.HasText("仅限你已绑定的电脑。退出 Tbox 即停止接收。"));
        Assert.Equal(1, view.VisibleSwitchCount);
        view.CheckWidth("ssh-settings-enabled");
        toggle.IsChecked = false;
        view.Click("保存");
        Assert.Empty(view.Requests);
        view.Click("确认停止");
        Assert.Equal(new SshPageRequest(SshPageAction.SaveSettings, Settings: state.Local), Assert.Single(view.Requests));
        view.Update(state);
        Assert.True(view.HasText("仅发起连接，未允许远程登录"));
        Assert.True(view.Find<Button>("连接 书房").IsEnabled);
    }

    [AvaloniaFact]
    public void FailedReceiverCheckKeepsOutgoingConnectionsAvailable()
    {
        using var view = new Page(new() { Configured = true, SupportsReceive = false }, isWindows: true);
        Assert.True(view.HasText("本机暂时无法接收。重新打开 Tbox 并通过核验后，你已绑定的电脑即可连接。"));
        view.Update(SignedIn() with { SupportsReceive = false, Accounts = [] });
        Assert.True(view.HasText("暂时只能连接其他电脑"));
        Assert.True(view.Find<Button>("连接 书房").IsEnabled);
        view.Click("本机设置");
        Assert.False(view.Find<ToggleSwitch>("允许连接本机").IsEnabled);
        Assert.True(view.HasText("暂时无法接收连接，请重新打开 Tbox。"));
        Assert.Equal(1, view.VisibleSwitchCount);
    }

    [AvaloniaFact]
    public void FailedWindowsProbeRetainsTheSwitchAndStillAllowsStopping()
    {
        var state = SignedIn() with { SupportsReceive = false, Accounts = ["tbox-user"],
            Local = new("PC", "desk", true, "tbox-user") };
        using var view = new Page(state, isWindows: true);
        Assert.True(view.HasText("暂时无法接收，已保留接收设置"));
        Assert.False(view.HasText("允许连接 · 当前用户"));
        Assert.True(view.Find<Button>("连接 书房").IsEnabled);
        view.Click("本机设置");
        var toggle = view.Find<ToggleSwitch>("允许连接本机");
        Assert.True(toggle.IsChecked);
        Assert.True(toggle.IsEffectivelyEnabled);
        toggle.IsChecked = false;
        view.Click("保存");
        Assert.Empty(view.Requests);
        view.Click("确认停止");
        Assert.Equal(new SshPageRequest(SshPageAction.SaveSettings, Settings: new("PC", "desk")),
            Assert.Single(view.Requests));
        view.Update(state with { Local = new("PC", "desk") });
        view.Click("本机设置");
        Assert.False(view.Find<ToggleSwitch>("允许连接本机").IsEnabled);
    }

    [AvaloniaFact]
    public void WindowsSettingsSaveMappedLoginOnceWithoutASecondConfirmation()
    {
        var state = SignedIn() with { Accounts = ["tbox-user"], Local = new("PC", "desk") };
        using var view = new Page(state, isWindows: true);
        view.Click("本机设置");
        var toggle = view.Find<ToggleSwitch>("允许连接本机");
        Assert.True(toggle.IsEffectivelyEnabled);
        Assert.False(toggle.IsChecked);
        toggle.IsChecked = true;
        view.Click("保存");
        var enabled = new SshLocalSettings("PC", "desk", true, "tbox-user");
        Assert.Equal(new SshPageRequest(SshPageAction.SaveSettings, Settings: enabled), Assert.Single(view.Requests));
        view.Update(state with { Local = enabled });
        Assert.True(view.HasText("允许连接 · 当前用户"));
        Assert.False(view.HasText("允许连接 · tbox-user"));
    }

    [AvaloniaFact]
    public void PendingReceiverCanBeCancelledBeforeTheFirstRefresh()
    {
        var state = SignedIn();
        using var view = new Page(state with { Online = false,
            Local = state.Local with { Receive = true, Account = "owner" } }, isWindows: true);
        Assert.True(view.HasText("等待核验接收权限 · owner"));
        view.Click("本机设置");
        view.Find<ToggleSwitch>("允许连接本机").IsChecked = false;
        view.Click("保存");
        view.Click("确认停止");
        Assert.False(Assert.Single(view.Requests).Settings!.Receive);
    }

    [AvaloniaFact]
    public void LocalSettingsStayInsideThePanelAndSurviveRemoteDeviceRefresh()
    {
        var state = SignedIn();
        using var view = new Page(state);
        view.Click("本机设置");
        var alias = view.Find<TextBox>("SSH 别名");
        Assert.Contains(alias.GetVisualAncestors(), parent => parent is SshPage);
        Assert.DoesNotContain(alias.GetVisualAncestors(), parent => parent is OverlayLayer);
        alias.Text = "my-draft";
        view.Update(state with { Devices = [] });
        Assert.Same(alias, view.Find<TextBox>("SSH 别名"));
        Assert.Equal("my-draft", alias.Text);
        view.Click("取消");
        Assert.Empty(view.Requests);
        view.Click("本机设置");
        Assert.Equal(state.Local.Alias, view.Find<TextBox>("SSH 别名").Text);
        view.Update(state with { SupportsReceive = false });
        Assert.True(view.Find<Button>("本机设置").IsEnabled);
    }

    [AvaloniaFact]
    public void SettingsRejectDuplicateAliasesAndSaveTheOnlyAccountWithoutAnExtraPrompt()
    {
        using var view = new Page(SignedIn());
        view.Click("本机设置");
        var alias = view.Find<TextBox>("SSH 别名");
        foreach (var invalid in new[] { "OFFICE", "localhost", "123", "-option", "bad alias" })
        {
            alias.Text = invalid;
            view.Click("保存");
            Assert.True(view.HasText("别名限字母、数字和连字符，不能重复、以连字符开头、全为数字或使用 localhost。"));
        }
        alias.Text = "My-Mac";
        view.Find<ToggleSwitch>("允许连接本机").IsChecked = true;
        Assert.False(view.HasText("允许登录的系统账户"));
        Assert.Equal(1, view.VisibleSwitchCount);
        view.CheckWidth("ssh-settings");
        view.Click("保存");
        Assert.False(view.HasText("确认本机授权"));
        var request = Assert.Single(view.Requests);
        Assert.Equal(new SshPageRequest(SshPageAction.SaveSettings,
            Settings: new("MacBook", "my-mac", true, "owner")), request);
    }

    private static SshPageState SignedIn() => new()
    {
        Configured = true, Online = true, SignedIn = true, Username = "owner", Accounts = ["owner"],
        Local = new("MacBook", "laptop"), Devices =
        [
            new("office", "书房", "office", "Windows", true),
            new("direct", "直连设备", "home", "macOS", true, "owner", "SSH", "直连", 20),
            new("relay", "中继设备", "studio", "Windows", true, "owner", "SSH", "中继", 110),
            new("other", "备用", "spare", "macOS", false),
            new("locked", "未授权", "locked", "macOS", true, Receive: false)
        ]
    };

    private sealed class Page : ISshPageService, IDisposable
    {
        private readonly Window _window;
        private readonly SshPage _page;
        public SshPageState State { get; private set; }
        public SshPageState? LoginResult { get; init; }
        public string? Error { get; set; }
        public List<SshPageRequest> Requests { get; } = [];
        public event Action? Changed;

        public IClipboard Clipboard => _window.Clipboard!;

        public Page(SshPageState state, bool isWindows = false)
        {
            if (!Application.Current!.Styles.OfType<FluentTheme>().Any()) Application.Current.Styles.Add(DesignTokens.CreateTheme());
            State = state;
            _page = new SshPage(this, isWindows);
            // Match the narrowest main window, excluding the sidebar and title strip.
            _window = new Window
            {
                Width = MainWindow.MinimumWidth - 172, Height = MainWindow.MinimumHeight - 34,
                Content = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = new StackPanel { Margin = new Thickness(26, 20), Children = { _page } } }
            };
            _window.Show();
            Layout();
        }

        public Task<string?> ExecuteAsync(SshPageRequest request)
        {
            Requests.Add(request);
            if (request.Action == SshPageAction.Login && LoginResult is not null) State = LoginResult;
            Changed?.Invoke();
            return Task.FromResult(Error);
        }

        public void Update(SshPageState state) { State = state; Changed?.Invoke(); Layout(); }
        public void Dispose() => _window.Close();
        private void Layout() { _window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); _window.UpdateLayout(); }
        private IEnumerable<T> Visible<T>() where T : Control =>
            _window.GetVisualDescendants().OfType<T>().Where(item => item.IsEffectivelyVisible);
        public T Find<T>(string name) where T : Control =>
            Assert.Single(Visible<T>(), item => AutomationProperties.GetName(item) == name);
        public int VisibleSwitchCount => Visible<ToggleSwitch>().Count();
        public bool HasText(string text) => Visible<TextBlock>().Any(label => label.Text == text);

        public MenuItem MenuItem(SshRemoteDevice device, string label)
        {
            var title = device.Name + " 更多操作";
            var anchor = Find<Button>(title);
            Click(title);
            var menu = Assert.IsType<MenuFlyout>(FlyoutBase.GetAttachedFlyout(anchor));
            var item = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Header, label));
            menu.Hide();
            return item;
        }

        public void Type(TextBox input, string text)
        {
            input.Focus();
            _window.KeyTextInput(text);
            Layout();
        }

        public void Click(string label)
        {
            var button = Find<Button>(label);
            Assert.True(button.IsEffectivelyEnabled);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout();
        }

        public void CheckWidth(string name)
        {
            Layout();
            TaskToolbarTests.Preview(_window, name);
            Assert.InRange(_page.Bounds.Width, 400, MainWindow.MinimumWidth - 172 - 52);
            Assert.All(Visible<Button>().Where(b => b.GetType() == typeof(Button)), button =>
            {
                var origin = button.TranslatePoint(default, _window)!.Value;
                Assert.InRange(origin.X, 0, _window.Bounds.Width - button.Bounds.Width);
                Assert.True(button.Bounds.Height > 0);
            });
        }
    }
}
