using Tbox.Desktop.Platform;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Tbox.Desktop.Views;

internal sealed partial class SshPage : UserControl
{
    private const string Unconfigured = "尚未配置 SSH 互连服务，暂时无法登录。";
    private readonly ISshPageService? _service;
    private readonly bool _isWindows;
    private readonly TextBlock _notice = Ui.Description("");
    private SshPageState _state = new();
    private bool _attached, _busy, _choosingProvider;
    private MenuFlyout? _menu;
    private Control? _localEditor;

    public SshPage(ISshPageService? service, bool isWindows)
    {
        _service = service;
        _isWindows = isWindows;
        Render();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        if (_service is not null) _service.Changed += OnChanged;
        Render();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        _choosingProvider = false;
        if (_service is not null) _service.Changed -= OnChanged;
        _menu?.Hide(); _menu = null;
        CloseDialog();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnChanged()
    {
        // A command renders its own result. Do not enqueue another render
        // that clears a failure notice immediately after that command.
        if (!Dispatcher.UIThread.CheckAccess()) Dispatcher.UIThread.Post(OnChanged);
        else if (_attached && !_busy && _service is { } service)
        {
            // Refresh builds new arrays even when every account and device is unchanged.
            // Keep the current controls, focus and open menu for an identical snapshot.
            var next = service.State;
            if (_state == (next with { Accounts = _state.Accounts, Devices = _state.Devices }) &&
                _state.Accounts.SequenceEqual(next.Accounts) && _state.Devices.SequenceEqual(next.Devices)) return;
            Render();
        }
    }

    private void Render()
    {
        var state = _service?.State ?? new();
        // A device-list refresh must not erase edits. Discard a stale draft if the active
        // account, the local device, or its available receive permissions have changed.
        if (!state.SignedIn || !state.Configured || state.Restoring || state.Username != _state.Username ||
            state.Local != _state.Local || state.SupportsReceive != _state.SupportsReceive ||
            !state.Accounts.SequenceEqual(_state.Accounts))
            _localEditor = null;
        if (_state.SignedIn != state.SignedIn || _state.Configured != state.Configured ||
            _state.Username != state.Username || _state.Online != state.Online ||
            _state.Local != state.Local || _dialogDevice is { } device && !state.Devices.Contains(device))
            CloseDialog();
        _menu?.Hide(); _menu = null;
        _state = state;
        if (state.Restoring || (state.Configured && state.SignedIn)) _choosingProvider = false;
        if (_localEditor is not null)
        {
            Content = _localEditor;
            return;
        }
        var title = Strong("SSH 互连", DesignTokens.PageTitle);
        var header = new Grid { ColumnDefinitions = new("*,Auto"), MinHeight = 36, Children = { title } };
        var panel = new StackPanel { Spacing = 10, Children = { header } };
        if (state.Restoring)
        {
            panel.Children.Add(Ui.Note("正在恢复本机连接。若系统提示访问凭据，请在系统窗口中处理。等待时可使用其他工具。"));
        }
        else if (state is { Configured: true, SignedIn: true })
        {
            var profile = Ui.Link("我的账号", ShowProfile, accent: false);
            var username = SingleLine(state.Username, 13);
            username.MaxWidth = 180;
            profile.Content = Ui.Row(Icon(IconKind.User), username);
            header.Children.Add(Ui.Column(profile, 1));
            AddDevices(panel);
        }
        else panel.Children.Add(SignIn());
        Content = null;
        if (_notice.Parent is Panel old) old.Children.Remove(_notice);
        panel.Children.Add(_notice);
        Content = panel;
        SetNotice(state.Message);
    }

    private Control SignIn()
    {
        var login = Ui.Button(_choosingProvider ? "收起" : "登录", () =>
        {
            _choosingProvider = !_choosingProvider;
            Render();
        }, _choosingProvider ? "收起登录方式" : "选择登录方式");
        login.MinWidth = 96;
        login.HorizontalContentAlignment = HorizontalAlignment.Center;
        login.Classes.Set("accent", !_choosingProvider);
        var description = !_state.SupportsReceive
            ? "本机暂时无法接收。重新打开 Tbox 并通过核验后，你已绑定的电脑即可连接。"
            : "登录后，你已绑定的电脑即可连接本机。\n可在「本机设置」中关闭。";
        var panel = new StackPanel { Children =
        {
            new ToolBanner(IconKind.Ssh, "连接你的设备", description, login),
            Ui.GroupHeader(_choosingProvider ? "登录方式" : "设备")
        } };
        if (!_choosingProvider)
        {
            var device = Ui.Row(Icon(IconKind.Display, 18), Ui.Text("当前电脑", 14));
            var label = Ui.Description("未登录");
            device.VerticalAlignment = label.VerticalAlignment = VerticalAlignment.Center;
            panel.Children.Add(Ui.Rows(new Grid
            {
                ColumnDefinitions = new("*,Auto"), Children = { device, Ui.Column(label, 1) }
            }));
            if (!_state.Configured)
            {
                var warning = Ui.Note(Unconfigured);
                warning.Margin = new Thickness(0, 14, 0, 0);
                panel.Children.Add(warning);
            }
            return panel;
        }
        var providers = new StackPanel { Spacing = 8, Margin = new Thickness(0, 7, 0, 0) };
        panel.Children.Add(providers);
        foreach (var provider in new[] { "Tbox", "GitHub", "Google" })
        {
            var button = provider == "Tbox" ? Ui.Primary("使用 Tbox 账号登录", ShowCredentials)
                : Ui.Button($"使用 {provider} 登录", () => Run(new(SshPageAction.Login, Provider: provider)));
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.MinHeight = 36;
            button.FontSize = 14;
            providers.Children.Add(button);
        }
        var note = Ui.Description("仅限本人已关联的账号，无需注册。");
        note.TextAlignment = TextAlignment.Center;
        note.Margin = new(0, 8, 0, 0);
        panel.Children.Add(_state.Configured ? note : Ui.Note(Unconfigured));
        return panel;
    }

    private void AddDevices(StackPanel panel)
    {
        var local = _state.Local;
        var settings = Ui.Button("本机设置", () => ShowSettings(local));
        settings.Content = Ui.Row(Icon(IconKind.Sliders), Ui.Text("本机设置", 13));
        settings.Padding = new(11, 0);
        var status = Status(_isWindows ? "本机 · Windows" : "本机 · macOS", local.Receive && _state.SupportsReceive, !_state.Online);
        var account = _isWindows && local.Account == "tbox-user" ? "当前用户" : local.Account;
        var detail = !_state.SupportsReceive
            ? local.Receive ? "暂时无法接收，已保留接收设置" : "暂时只能连接其他电脑"
            : local.Receive && !_state.Online ? "等待核验接收权限 · " + account
            : local.Receive ? $"允许连接 · {account}"
            : "仅发起连接，未允许远程登录";
        var banner = new ToolBanner(_isWindows ? IconKind.Display : IconKind.Laptop, local.Name, detail, settings, status);
        banner.Title.MaxLines = 1;
        banner.Title.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(banner.Title, local.Name);
        panel.Children.Add(banner);
        if (!_state.Online)
        {
            var warning = Ui.Note("控制服务暂时不可用。保留已有直连，暂停新连接和中继。");
            warning.Background = DesignTokens.Paint(DesignTokens.WarningSurface);
            panel.Children.Add(warning);
        }

        var devices = _state.Devices;
        var count = _state.Online ? $"{devices.Count(d => d.Online && !d.PendingRemoval)} 台在线" : "上次同步的设备";
        var refresh = Ui.Link("刷新", () => Run(new(SshPageAction.Refresh)), accent: false);
        refresh.Content = Ui.Row(Icon(IconKind.Update, 14), Ui.Text("刷新", 12));
        refresh.MinHeight = 28;
        var list = new StackPanel { Children = { new Grid { ColumnDefinitions = new("*,Auto"),
            Children = { Ui.Row(Ui.GroupTitle("其他电脑"), Ui.Description(count)), Ui.Column(refresh, 1) } } } };
        foreach (var remote in devices)
        {
            if (list.Children.Count > 1) list.Children.Add(new Border { Height = 1, Background = DesignTokens.Paint(DesignTokens.Hairline) });
            list.Children.Add(DeviceRow(remote));
        }
        if (devices.Count == 0)
        {
            var blank = Ui.Description("还没有其他电脑。在另一台电脑上登录同一账号即可加入。");
            blank.Margin = new(0, 36);
            blank.TextAlignment = TextAlignment.Center;
            list.Children.Add(blank);
        }
        panel.Children.Add(list);
        if (devices.Any(CanConnect)) panel.Children.Add(Ui.Note("点击「连接」打开系统终端。更多操作中可以复制 SSH 命令或使用 VS Code。"));
    }

    private bool Active(SshRemoteDevice d) => d.Session is { Length: > 0 } && (_state.Online || d.Route == "直连");

    private static bool ValidAlias(string alias) => SshOpenSsh.ValidAlias(alias);
    private static bool HasManagedAlias(SshRemoteDevice d) => d.Receive && d.LocalAliasReady && !d.PendingRemoval && ValidAlias(d.Alias);
    private bool CanConnect(SshRemoteDevice d) => _state.Online && d.Online && HasManagedAlias(d);

    // A device may go offline without losing its alias. Never use a stale grant after a refresh or logout.
    private bool CanCopy(SshRemoteDevice d) => _service?.State is { Configured: true, SignedIn: true, Online: true } current &&
        current.Username == _state.Username && current.Devices.Contains(d) && HasManagedAlias(d);

    private Grid DeviceRow(SshRemoteDevice d)
    {
        var active = Active(d);
        var canConnect = CanConnect(d);
        var localProblem = d.Online && d.Receive && !d.LocalAliasReady;
        var state = d.PendingRemoval ? "待移除" : active ? d.Route ?? "已连接" : !_state.Online ? "待核验" :
            !d.Online ? "离线" : !d.Receive ? "未允许连接" : !ValidAlias(d.Alias) ? "别名无效" :
            localProblem ? "本机配置异常" : "在线";
        var status = Status(state, active || canConnect, d.PendingRemoval || !active && (!_state.Online || localProblem));
        status.Width = 96;
        var connect = active ? Ui.Button("已连接", () => ShowDetails(d))
            : canConnect ? Ui.Primary("连接", () => Run(new(SshPageAction.Connect, d.Id))) : Ui.Button("连接", () => { });
        connect.Width = 70;
        connect.Padding = new(4, 0);
        connect.HorizontalContentAlignment = HorizontalAlignment.Center;
        connect.IsEnabled = active || canConnect;
        AutomationProperties.SetName(connect, (active ? "查看会话 " : "连接 ") + d.Name);
        var menu = Ui.IconButton(IconKind.More, d.Name + " 更多操作", () => { });
        menu.Click += (_, _) => ShowMenu(d, menu);
        var description = active && d.LatencyMs is int ms ? $"{ms} ms" : !d.Online ? d.LastSeen : null;
        return new Grid { ColumnDefinitions = new("Auto,*,Auto,Auto"), ColumnSpacing = 12, MinHeight = 68,
            Children = { DeviceIcon(d), Ui.Column(DeviceLabel(d, description), 1), Ui.Column(status, 2),
                Ui.Column(Ui.Row(connect, menu), 3) } };
    }

    private static Border DeviceIcon(SshRemoteDevice d)
    {
        var chip = Ui.IconChip(d.Platform.StartsWith("Windows", StringComparison.OrdinalIgnoreCase)
            ? IconKind.Display : IconKind.Laptop, ToolTone.Grey, 38, 22);
        chip.Background = DesignTokens.Paint(DesignTokens.Surface);
        chip.Opacity = d.Online ? 1 : .68;
        return chip;
    }

    private static StackPanel DeviceLabel(SshRemoteDevice d, string? extra = null)
    {
        var title = SingleLine(d.Name, 14);
        title.FontWeight = FontWeight.SemiBold;
        var detail = SingleLine($"{d.Platform} · {d.Alias}" + (extra == null ? "" : $" · {extra}"), 12.5);
        detail.Foreground = DesignTokens.Paint(DesignTokens.Hint);
        return new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Children = { title, detail } };
    }

    private void ShowMenu(SshRemoteDevice d, Control anchor)
    {
        _menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        void Item(string label, IconKind icon, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = label, Icon = Icon(icon), IsEnabled = enabled };
            if (icon == IconKind.Trash) item.Foreground = DesignTokens.Paint(DesignTokens.Error);
            item.Click += (_, _) => action();
            _menu.Items.Add(item);
        }
        Item("用系统终端连接", IconKind.Ssh, () => Run(new(SshPageAction.Connect, d.Id)), CanConnect(d));
        Item("用 VS Code 打开", IconKind.Code, () => Run(new(SshPageAction.OpenCode, d.Id)), CanConnect(d));
        Item("复制 SSH 命令", IconKind.Copy, () => Copy(d), CanCopy(d));
        _menu.Items.Add(new Separator());
        Item("设备详情", IconKind.Info, () => ShowDetails(d));
        Item("移除设备", IconKind.Trash, () => ConfirmRemove(d), _state.Online && !d.PendingRemoval);
        FlyoutBase.SetAttachedFlyout(anchor, _menu);
        FlyoutBase.ShowAttachedFlyout(anchor);
    }

    private async void Copy(SshRemoteDevice d)
    {
        if (!_attached || !CanCopy(d)) return;
        string command = "ssh " + d.Alias;
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard ?? throw new InvalidOperationException();
            await clipboard.SetTextAsync(command);
            SetNotice("已复制 " + command);
        }
        catch { SetNotice("无法访问剪贴板，请从设备详情中手动复制命令。", true); }
    }

    private async void Run(SshPageRequest request)
    {
        if (_busy || !_attached) return;
        if (_service is null || !_service.State.Configured) { SetNotice(Unconfigured, true); return; }
        _busy = true;
        IsEnabled = false;
        if (_dialog != null) _dialog.IsEnabled = false;
        SetNotice(request is { Provider: "GitHub" or "Google" } ? "请在系统浏览器中完成授权…" : "正在处理…");
        string? error;
        try { error = await _service.ExecuteAsync(request); }
        catch { error = "操作未完成，请检查服务状态后重试。"; }
        _busy = false;
        IsEnabled = true;
        if (error is null && request.Action == SshPageAction.SaveSettings) _localEditor = null;
        if (!_attached) return;
        if (_dialog != null) _dialog.IsEnabled = true;
        if (error == null) CloseDialog();
        Render();
        if (error != null) SetNotice(error, true);
    }

    private void SetNotice(string? message, bool error = false)
    {
        var label = _dialogNotice ?? _notice;
        label.Text = message;
        label.Foreground = DesignTokens.Paint(error ? DesignTokens.Error : DesignTokens.Hint);
        label.IsVisible = !string.IsNullOrWhiteSpace(message);
    }

    private static LineIcon Icon(IconKind kind, double size = 16) => new(kind) { Width = size, Height = size };

    private static TextBlock Strong(string text, double size = 14) => new() { Text = text, FontSize = size,
        FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };

    private static TextBlock SingleLine(string text, double size)
    {
        var line = Ui.Text(text, size);
        line.TextWrapping = TextWrapping.NoWrap;
        line.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTip.SetTip(line, text);
        return line;
    }

    private static StackPanel Status(string text, bool enabled, bool warn = false)
    {
        var status = Ui.Status(text, warn ? DesignTokens.AttentionDot : enabled ? DesignTokens.Ready : DesignTokens.Hint);
        ((TextBlock)status.Children[1]).Foreground = DesignTokens.Paint(DesignTokens.Hint);
        return status;
    }
}
