using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Tbox.Desktop.Views;

internal sealed partial class SshPage
{
    private Border? _dialog;
    private TextBlock? _dialogNotice;
    private SshRemoteDevice? _dialogDevice;
    private TextBox? _password;
    private IInputElement? _returnFocus;

    private void ShowCredentials()
    {
        var username = Input("Tbox 账号", "");
        var password = Input("密码", "");
        password.PasswordChar = '●';
        password.IsUndoEnabled = false;
        var login = Ui.Primary("登录", () =>
        {
            var name = username.Text?.Trim();
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(password.Text))
            {
                SetNotice("请输入 Tbox 账号和密码。", true);
                return;
            }
            var request = new SshPageRequest(SshPageAction.Login, Provider: "Tbox", Username: name, Password: password.Text);
            password.Clear();
            Run(request);
        });
        login.IsDefault = true;
        var form = Fields(Field("Tbox 账号", username), Field("密码", password));
        if (!_state.Configured)
        {
            username.IsEnabled = password.IsEnabled = login.IsEnabled = false;
            form.Children.Add(Ui.Note(Unconfigured));
        }
        Dialog("使用 Tbox 登录", form, Cancel(), login);
        _password = password;
        if (username.IsEnabled) username.Focus();
    }

    private void ShowOnboarding() => Dialog("允许其他电脑连接本机？",
        Ui.Description("你可以先只连接其他电脑。允许远程登录时，需选择本机的系统账户。"),
        Ui.Button("仅发起连接", CloseDialog), Ui.Primary("设置本机", () => ShowSettings(_state.Local with { Receive = true })));

    private void ShowProfile()
    {
        Control Provider(string name, bool linked)
        {
            if (linked || !_state.CanLinkAccounts)
                return Row(name, Status(linked ? "已关联" : "未关联", linked));
            var link = Ui.Button("关联", () => Run(new(SshPageAction.LinkAccount, Provider: name)), "关联 " + name);
            link.IsEnabled = _state.Online;
            return Row(name, link);
        }
        var chip = Ui.IconChip(IconKind.User, ToolTone.Grey, 44, 24);
        var account = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 12, Children = { chip,
            Ui.Column(Fields(Strong(_state.Username), Ui.Description($"通过 {_state.Provider} 登录")), 1) } };
        Dialog("我的账号", Fields(account, Row("Tbox 账号", Status("本人账号", true)),
            Provider("GitHub", _state.GitHubLinked), Provider("Google", _state.GoogleLinked),
            Ui.Note("只有你已关联的身份才能加入。三种登录方式共用同一份设备列表。")),
            Danger("退出登录", () => Dialog("退出本机登录？",
                Ui.Description("断开本机当前会话并停止接收连接。其他电脑仍可互相连接。"), Cancel(),
                Danger("退出登录", () => Run(new(SshPageAction.Logout)), true))),
            Ui.Primary("完成", CloseDialog));
    }

    private void ShowSettings(SshLocalSettings draft)
    {
        var name = Input("设备名称", draft.Name, 50);
        var alias = Input("SSH 别名", draft.Alias, 48);
        var receive = Switch("允许连接本机", draft.Receive);
        var unattended = Switch("无人值守", draft.Unattended);
        var accounts = new ComboBox { ItemsSource = _state.Accounts, HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = "请选择系统账户", SelectedItem = draft.Account, FontSize = 13 };
        AutomationProperties.SetName(accounts, "允许登录的系统账户");
        var accountField = Field("允许登录的系统账户", accounts);
        var note = Ui.Note("启用时需要系统授权。睡眠或关机时无法保证连接。");
        var save = Ui.Primary("保存", () =>
        {
            var value = new SshLocalSettings(name.Text?.Trim() ?? "", alias.Text?.Trim().ToLowerInvariant() ?? "",
                receive.IsChecked == true, accounts.SelectedItem as string ?? "", unattended.IsChecked == true);
            Save(value);
        });
        void UpdateChoices()
        {
            receive.IsEnabled = _state.SupportsReceive || _state.Local.Receive;
            accountField.IsVisible = receive.IsChecked == true;
            unattended.IsEnabled = accountField.IsVisible && (_state.SupportsUnattended || _state.Local.Unattended);
            if (!accountField.IsVisible) unattended.IsChecked = false;
            note.IsVisible = unattended.IsChecked == true;
            save.Content = note.IsVisible && !_state.Local.Unattended ? "授权并保存" : "保存";
            AutomationProperties.SetName(save, (string)save.Content);
        }
        receive.IsCheckedChanged += (_, _) => UpdateChoices();
        unattended.IsCheckedChanged += (_, _) => UpdateChoices();
        UpdateChoices();
        var receiveHint = _state.SupportsReceive
            ? "仅允许我已绑定的电脑登录。关闭窗口后仍可接收，需保持系统登录、电脑唤醒且 Tbox 运行。"
            : "此电脑暂不支持接收远程登录。";
        var unattendedHint = _state.SupportsUnattended ? "重启后无需登录桌面。需系统盘已解锁且已联网。" : "此电脑暂不支持无人值守。";
        Dialog("本机设置", Fields(Field("设备名称", name), Field("SSH 别名", alias),
            Row("允许连接本机", receive, receiveHint), accountField,
            Row("无人值守", unattended, unattendedHint), note), Cancel(), save);
    }

    private void Save(SshLocalSettings value)
    {
        var local = _state.Local;
        if (string.IsNullOrWhiteSpace(value.Name)) { SetNotice("设备名称不能为空。", true); return; }
        if (!ValidAlias(value.Alias) || _state.Devices.Any(d => string.Equals(d.Alias, value.Alias, StringComparison.OrdinalIgnoreCase)))
        {
            SetNotice("别名限字母、数字和连字符，不能重复、以连字符开头、全为数字或使用 localhost。", true);
            return;
        }
        if (value.Receive && !_state.Accounts.Contains(value.Account)) { SetNotice("请选择允许登录的系统账户。", true); return; }
        void Apply() => Run(new(SshPageAction.SaveSettings, Settings: value));
        var back = Ui.Button("返回", () => ShowSettings(value));
        if (value.Receive && (!local.Receive || value.Account != local.Account || value.Unattended && !local.Unattended))
        {
            Dialog("确认本机授权", Ui.Description($"仅允许你的设备以「{value.Account}」身份登录此电脑。" +
                (value.Unattended ? "无人值守需要启用后台服务。" : "")), back, Ui.Primary("确认允许", Apply));
        }
        else if (!value.Receive && local.Receive)
            Dialog("停止接收连接？", Ui.Description("本机将停止接受远程登录并关闭无人值守。仍可从本机连接其他电脑。"),
                back, Danger("确认停止", Apply, true));
        else Apply();
    }

    private void ShowDetails(SshRemoteDevice d)
    {
        var active = Active(d);
        var device = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 12,
            Children = { DeviceIcon(d), Ui.Column(DeviceLabel(d), 1) } };
        var body = Fields(device, Row("远端系统账户", Strong(d.Account ?? "未指定")));
        if (active)
        {
            var route = string.Join(" · ", new[] { d.Session, d.Route, d.LatencyMs is int ms ? $"{ms} ms" : null }
                .Where(value => !string.IsNullOrEmpty(value)));
            body.Children.Add(Row("连接方式", Ui.Text(route, 13)));
        }
        if (CanCopy(d))
        {
            var copy = Ui.Button("复制", () => Copy(d));
            copy.Content = Ui.Row(Icon(IconKind.Copy), Ui.Text("复制", 13));
            body.Children.Add(new Border { Background = Brush.Parse("#F2F5F8"), Padding = new(12, 8), CornerRadius = new(10),
                Child = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8, Children =
                {
                    new SelectableTextBlock { Text = "ssh " + d.Alias, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center },
                    Ui.Column(copy, 1)
                } } });
        }
        else if (d.PendingRemoval) body.Children.Add(Ui.Note("正在等待确认移除，此电脑暂时无法连接。"));
        else if (!_state.Online) body.Children.Add(Ui.Note("控制服务恢复并核验授权后才能复制 SSH 命令。"));
        else body.Children.Add(Ui.Note("这台电脑未允许接收连接，或本机尚未配置对应的 SSH 别名。"));
        if (active)
            Dialog("连接详情", body, Danger("断开连接", () => Run(new(SshPageAction.Disconnect, d.Id))), Ui.Primary("完成", CloseDialog));
        else
        {
            var connect = Ui.Primary("连接", () => Run(new(SshPageAction.Connect, d.Id)));
            connect.IsEnabled = CanConnect(d);
            Dialog("设备详情", body, Ui.Button("关闭", CloseDialog), connect);
        }
        _dialogDevice = d;
    }

    private void ConfirmRemove(SshRemoteDevice d)
    {
        Dialog($"移除「{d.Name}」？", Ui.Description("这台电脑将无法再通过 Tbox 访问其他设备。确认移除后将断开相关会话，其他电脑不受影响。"),
            Cancel(), Danger("移除设备", () => Run(new(SshPageAction.Remove, d.Id)), true));
        _dialogDevice = d;
    }

    private static TextBox Input(string label, string value, int maxLength = 0)
    {
        var input = new TextBox { Text = value, MaxLength = maxLength, MinHeight = 36, FontSize = 13 };
        AutomationProperties.SetName(input, label);
        return input;
    }

    private static ToggleSwitch Switch(string label, bool value)
    {
        var toggle = new ToggleSwitch { OnContent = null, OffContent = null, MinWidth = 0, IsChecked = value };
        AutomationProperties.SetName(toggle, label);
        return toggle;
    }

    private static StackPanel Fields(params Control[] controls)
    {
        var fields = new StackPanel { Spacing = 10 };
        fields.Children.AddRange(controls);
        return fields;
    }

    private static StackPanel Field(string label, Control input) => new() { Spacing = 4, Children = { Ui.Description(label), input } };

    private static Grid Row(string label, Control action, string? hint = null)
    {
        var caption = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { Ui.Text(label) } };
        if (hint != null) caption.Children.Add(Ui.Description(hint));
        action.VerticalAlignment = VerticalAlignment.Center;
        return new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 14, MinHeight = 42,
            Children = { caption, Ui.Column(action, 1) } };
    }

    private Button Cancel() => Ui.Button("取消", CloseDialog);

    private static Button Danger(string label, Action action, bool fill = false)
    {
        var button = Ui.Button(label, action);
        var red = Brush.Parse("#B6343D");
        button.Foreground = fill ? Brushes.White : red;
        if (fill)
        {
            button.Background = button.BorderBrush = red;
            button.Resources["ButtonBackgroundPointerOver"] = Brush.Parse("#9C3039");
            button.Resources["ButtonForegroundPointerOver"] = Brushes.White;
        }
        return button;
    }

    // The overlay belongs to the host window, so the dialog remains centered while the page scrolls.
    private void Dialog(string title, Control body, params Button[] buttons)
    {
        if (OverlayLayer.GetOverlayLayer(this) is not { } layer) return;
        CloseDialog(restoreFocus: false);
        _returnFocus ??= TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        var close = Ui.IconButton(IconKind.Close, "关闭对话框", CloseDialog);
        var header = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8,
            Children = { Strong(title, 17), Ui.Column(close, 1) } };
        var actions = Ui.Row(buttons);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        actions.Margin = new(0, 6, 0, 0);
        _dialogNotice = Ui.Description("");
        _dialogNotice.IsVisible = false;
        var card = new Border { Width = 424, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
            CornerRadius = new(15), Background = Brushes.White, Padding = new(22, 18),
            Child = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = Fields(header, body, _dialogNotice, actions) } };
        _dialog = new Border { Child = card, Focusable = true, Padding = new(12),
            Background = Brush.Parse("#471C2833"), Width = layer.Bounds.Width, Height = layer.Bounds.Height };
        KeyboardNavigation.SetTabNavigation(_dialog, KeyboardNavigationMode.Cycle);
        AutomationProperties.SetName(_dialog, title);
        _dialog.KeyDown += (_, e) => { if (e.Key == Key.Escape && !_busy) { CloseDialog(); e.Handled = true; } };
        _dialog.PointerPressed += (_, e) => { if (e.Source == _dialog && !_busy) CloseDialog(); };
        layer.SizeChanged += OnOverlaySize;
        layer.Children.Add(_dialog);
        close.Focus();
    }

    private void OnOverlaySize(object? sender, SizeChangedEventArgs e)
    {
        if (_dialog is null) return;
        _dialog.Width = e.NewSize.Width;
        _dialog.Height = e.NewSize.Height;
    }

    private void CloseDialog() => CloseDialog(restoreFocus: true);

    private void CloseDialog(bool restoreFocus)
    {
        _password?.Clear();
        _password = null;
        if (_dialog?.Parent is OverlayLayer layer)
        {
            layer.SizeChanged -= OnOverlaySize;
            layer.Children.Remove(_dialog);
        }
        _dialog = null;
        _dialogDevice = null;
        _dialogNotice = null;
        if (!restoreFocus) return;
        if (_attached) _returnFocus?.Focus();
        _returnFocus = null;
    }
}
