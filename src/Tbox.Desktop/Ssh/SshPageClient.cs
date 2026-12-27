using System.Reflection;
using System.Text.Json;
using Avalonia.Threading;
using Tbox.Desktop.Platform;
using Tbox.Desktop.Platform.MacOS.Ssh;
using Tbox.Desktop.Views;

namespace Tbox.Desktop.Ssh;

// The service origin is a build setting so an untrusted deep link cannot
// redirect a password or a stored device credential to a different issuer.
internal sealed class SshPageClient : ISshPageService, IDisposable
{
    private sealed record Membership(string Origin, string Control, string Hostname,
        SshProfile Profile, string Provider, SshEnrollment Device, string? LocalAccount, bool Leaving = false)
    {
        public override string ToString() => nameof(Membership);
    }

    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Uri? _origin;
    private readonly string _root;
    private readonly SshDeviceStore _store;
    private SshApi? _api;
    private Membership? _member;
    private SshNetwork? _network;
    private SshOpenSsh? _ssh;
    private SshChannels? _channels;
    private long _revision;
    public event Action? Changed;
    public SshPageState State { get; private set; } = new();

    public SshPageClient() : this(typeof(SshPageClient).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(x => x.Key == "TboxSshOrigin")?.Value,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tbox", "ssh")) { }

    internal SshPageClient(string? origin, string directory)
    {
        _root = directory;
        _store = new(directory);
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme != "https" || endpoint.UserInfo.Length != 0 ||
            endpoint.GetLeftPart(UriPartial.Authority) != origin) return;
        _origin = endpoint;
        State = new() { Configured = true };
        Dispatcher.UIThread.Post(() => _ = MonitorAsync());
    }

    private async Task MonitorAsync()
    {
        try
        {
            await _gate.WaitAsync(_stop.Token);
            try
            {
                if (_member == null && _store.Load() is { } json &&
                    JsonSerializer.Deserialize<Membership>(json) is { } saved && saved.Origin == _origin!.AbsoluteUri)
                {
                    _member = saved;
                    _api = new(_origin, _stop.Token);
                    State = SignedIn(saved);
                }
            }
            catch (Exception) { State = State with { Message = "无法恢复本机授权，请重新登录。" }; }
            finally { _gate.Release(); Changed?.Invoke(); }
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(6));
            do
            {
                if (_member != null && _gate.CurrentCount != 0) await ExecuteAsync(new(SshPageAction.Refresh));
            } while (await timer.WaitForNextTickAsync(_stop.Token));
        }
        catch (OperationCanceledException) { }
    }

    public async Task<string?> ExecuteAsync(SshPageRequest request)
    {
        if (_origin == null || _stop.IsCancellationRequested) return "尚未配置 SSH 互连服务。";
        await _gate.WaitAsync(_stop.Token);
        try
        {
            if (_member?.Leaving == true)
            {
                await LogoutAsync();
                return null;
            }
            switch (request.Action)
            {
                case SshPageAction.Login when _member == null:
                    await LoginAsync(request);
                    break;
                case SshPageAction.Logout when _member != null:
                    await LogoutAsync();
                    return null;
                case SshPageAction.Refresh when _member != null:
                    break;
                case SshPageAction.SaveSettings when request.Settings != null && _member != null:
                    await SaveAsync(request.Settings);
                    break;
                case SshPageAction.LinkAccount when _member != null:
                    _api!.OpenAccount();
                    return null;
                case SshPageAction.Remove when Target(request.DeviceId) is { } remove:
                    var result = await RemoveAsync(remove);
                    _channels?.Disconnect(remove);
                    await RefreshAsync();
                    return result.CleanupPending ? "访问权限已撤销，组网服务恢复后会继续清理节点。" : null;
                case SshPageAction.Disconnect when Target(request.DeviceId) is { } active:
                    _channels?.Disconnect(active);
                    break;
                case SshPageAction.Connect or SshPageAction.OpenCode when Target(request.DeviceId) is { } target:
                    await RefreshAsync();
                    if (_channels?.AliasWarning is { } warning) return warning;
                    var remote = State.Devices.SingleOrDefault(d => d.Id == target.ToString());
                    if (remote is not { Online: true, Receive: true } || _channels?.HasAlias(target) != true)
                        return "该设备暂时不可连接。";
                    await SshOpenSsh.LaunchAsync(remote.Alias, request.Action == SshPageAction.OpenCode);
                    return null;
                default: return "请登录后刷新设备列表。";
            }
            await RefreshAsync();
            return null;
        }
        catch (SshDeniedException)
        {
            Forget();
            return "本机授权已失效，请重新登录。";
        }
        catch (Exception ex)
        {
            if (_member == null) ResetTransport();
            else
            {
                _channels?.Offline();
                State = State with { Online = false };
            }
            return ex switch
            {
                SshMessageException error => error.Message,
                UnauthorizedAccessException => "无法访问本机凭据或指定账户。",
                OperationCanceledException or TimeoutException => "操作超时或已取消，请重试。",
                IOException or System.ComponentModel.Win32Exception => "无法启动组网组件或读写 SSH 配置，请检查本机权限。",
                _ => "无法完成操作，请检查 SSH 互连服务。"
            };
        }
        finally { _gate.Release(); Changed?.Invoke(); }
    }

    private Guid? Target(string? id) => Guid.TryParse(id, out var value) && State.Devices.Any(d => d.Id == id) ? value : null;
    private static SshPageState SignedIn(Membership m) => new()
    {
        Configured = true, SignedIn = true, Username = m.Profile.Username, Provider = m.Provider,
        GitHubLinked = m.Profile.GitHubLinked, GoogleLinked = m.Profile.GoogleLinked,
        CanLinkAccounts = true, SupportsReceive = OperatingSystem.IsMacOS(),
        Accounts = OperatingSystem.IsMacOS() ? [MacSshReceiver.CurrentUserName] : [],
        Local = new(Environment.MachineName, m.Hostname)
    };

    private void Prepare(string hostname)
    {
        if (!SshOpenSsh.ValidAlias(hostname)) throw new InvalidDataException();
        _store.Prepare();
        var path = Path.Combine(_root, hostname);
        if (new DirectoryInfo(path).LinkTarget != null || new DirectoryInfo(_root).LinkTarget != null) throw new IOException();
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else
        {
            var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            Directory.CreateDirectory(_root, mode);
            Directory.CreateDirectory(path, mode);
            if (File.GetUnixFileMode(path) != mode || File.GetUnixFileMode(_root) != mode) throw new UnauthorizedAccessException();
        }
        _ssh = new(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path);
        _network = new();
    }

    private async Task LoginAsync(SshPageRequest request)
    {
        ResetTransport();
        _api = new(_origin!, _stop.Token);
        var profile = await _api.SignInAsync(request);
        var hostname = "tbox-" + Guid.NewGuid().ToString("N")[..12];
        Prepare(hostname);
        var publicKey = await _ssh!.GenerateAsync(false, _stop.Token);
        var ticket = await _api.PostAsync<SshTicket>("device/start", new { });
        await _network!.StartAsync(Path.Combine(_root, hostname), hostname, ticket.Control, ticket.AuthKey);
        await _api.RegisterAsync(new
        {
            name = new string(Environment.MachineName.Take(50).ToArray()), alias = hostname, publicKey,
            platform = OperatingSystem.IsWindows() ? "Windows" : "macOS"
        }, device =>
        {
            if (device.NodeId != _network.NodeId || profile.OwnerId == Guid.Empty || device.DeviceId == Guid.Empty)
                throw new InvalidDataException();
            var membership = new Membership(_origin!.AbsoluteUri, ticket.Control, hostname, profile, request.Provider!, device, null);
            _store.Save(JsonSerializer.Serialize(membership));
            _member = membership;
        });
        State = SignedIn(_member!);
    }

    private async Task RefreshAsync()
    {
        var m = _member!;
        if (_network?.Running != true)
        {
            _channels?.Dispose();
            _channels = null;
            _network?.Dispose();
            Prepare(m.Hostname);
            await _network!.StartAsync(Path.Combine(_root, m.Hostname), m.Hostname, m.Control, "");
        }
        if (_network.NodeId != m.Device.NodeId) throw new SshDeniedException();
        _channels ??= new(_network, _api!, m.Device, m.Profile.OwnerId, _ssh!,
            OperatingSystem.IsMacOS() ? MacSshReceiver.RunAsync : null);
        var directory = await _channels.ReadDirectoryAsync();
        if (directory.Profile.OwnerId != m.Profile.OwnerId) throw new SshDeniedException();
        var local = directory.Devices.Single(d => d.IsLocal);
        if (local.DeviceId != m.Device.DeviceId || local.NodeId != m.Device.NodeId) throw new SshDeniedException();
        var receive = OperatingSystem.IsMacOS() && local.HostKey != null && m.LocalAccount != null &&
            m.LocalAccount == MacSshReceiver.CurrentAccountId && local.LoginName == MacSshReceiver.CurrentUserName &&
            local.HostKey == await _ssh!.GenerateAsync(true, _stop.Token);
        _revision = directory.Revision;
        await _channels.UpdateAsync(directory, receive ? m.LocalAccount : null);
        if (directory.Profile != m.Profile)
        {
            _member = m = m with { Profile = directory.Profile };
            _store.Save(JsonSerializer.Serialize(m));
        }
        State = State with
        {
            Online = true, Message = _channels.AliasWarning, GitHubLinked = m.Profile.GitHubLinked, GoogleLinked = m.Profile.GoogleLinked,
            Local = new(local.Name, local.Alias, receive, receive ? local.LoginName! : ""),
            Devices = directory.Devices.Where(d => !d.IsLocal).Select(d => new SshRemoteDevice(d.DeviceId.ToString(),
                d.Name, d.Alias, d.Platform, d.Online, d.LoginName, _channels.IsActive(d.DeviceId) ? "SSH" : null,
                Route: _network.Route(d.NodeId)?.Path, LatencyMs: _network.Route(d.NodeId)?.Latency,
                LastSeen: d.LastSeen, Receive: d.HostKey != null && _channels.HasAlias(d.DeviceId))).ToArray()
        };
    }

    private async Task SaveAsync(SshLocalSettings settings)
    {
        var m = _member!;
        if (!SshOpenSsh.ValidAlias(settings.Alias) || settings.Unattended ||
            settings.Receive && (!OperatingSystem.IsMacOS() || settings.Account != MacSshReceiver.CurrentUserName))
            throw new SshMessageException("请选择本机可授权的账户和有效别名。");
        if (!settings.Receive && m.LocalAccount != null)
        {
            var stop = _channels?.StopReceiverAsync() ?? Task.CompletedTask;
            _member = m = m with { LocalAccount = null };
            State = State with { Local = State.Local with { Receive = false, Account = "" } };
            // Persist revocation even if the network helper is unavailable.
            try { _store.Save(JsonSerializer.Serialize(m)); }
            finally { await stop; }
        }
        string? account = settings.Receive && OperatingSystem.IsMacOS() ? MacSshReceiver.CurrentAccountId : null;
        var host = settings.Receive ? await _ssh!.GenerateAsync(true, _stop.Token) : null;
        await _api!.SendAsync("device/settings", new
        {
            revision = _revision, settings.Name, settings.Alias, settings.Receive, settings.Unattended,
            loginName = settings.Account, systemAccountId = account, hostKey = host
        }, m.Device.Token);
        var updated = m with { LocalAccount = account };
        _store.Save(JsonSerializer.Serialize(updated));
        _member = updated;
    }

    private Task<Removal> RemoveAsync(Guid id) =>
        _api!.PostAsync<Removal>("device/remove", new { revision = _revision, deviceId = id }, _member!.Device.Token);

    private async Task LogoutAsync()
    {
        _channels?.Dispose();
        _channels = null;
        _network?.Dispose();
        _network = null;
        _member = _member! with { Leaving = true, LocalAccount = null };
        State = State with { Local = State.Local with { Receive = false, Account = "" }, Online = false,
            Message = "已关闭本机连接。正在等待服务确认移除，恢复后会自动重试。" };
        _store.Save(JsonSerializer.Serialize(_member));
        await _api!.SendAsync("device/logout", new { }, _member.Device.Token);
        Forget();
    }

    private void ResetTransport()
    {
        _channels?.Dispose();
        _channels = null;
        _network?.Dispose();
        _network = null;
        _api?.Dispose();
        _api = null;
    }

    private void Forget()
    {
        ResetTransport();
        _member = null;
        State = new() { Configured = _origin != null };
        _store.Delete();
    }

    public void Dispose()
    {
        _stop.Cancel();
        ResetTransport();
    }
}
