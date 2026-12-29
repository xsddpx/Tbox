using System.Reflection;
using System.Text.Json;
using Avalonia.Threading;
using Tbox.Desktop.Platform;
using Tbox.Desktop.Views;

namespace Tbox.Desktop.Ssh;

// The service origin is a build setting so an untrusted deep link cannot
// redirect a password or a stored device credential to a different issuer.
internal sealed class SshPageClient : ISshPageService, IDisposable
{
    internal sealed record Membership(string Origin, string Control, string Hostname,
        SshProfile Profile, string Provider, SshEnrollment Device, string? LocalAccount, bool Leaving = false,
        bool FirstSync = false)
    {
        public override string ToString() => nameof(Membership);

        // Older grants cannot distinguish an unsupported receiver from an explicit opt-out.
        // A fresh sign-in opts in for the current account. Publishing still requires a successful probe.
        public static Membership Enroll(string origin, string control, string hostname, SshProfile profile,
            string provider, SshEnrollment device, SshReceiverAccount? candidate) =>
            new(origin, control, hostname, profile, provider, device, candidate?.Id, FirstSync: candidate != null);

        public SshDevice LocalDevice(SshDirectory directory)
        {
            if (directory.Profile.OwnerId != Profile.OwnerId) throw new SshDeniedException();
            var local = directory.Devices.Single(d => d.IsLocal);
            if (local.DeviceId != Device.DeviceId || local.NodeId != Device.NodeId) throw new SshDeniedException();
            return local;
        }

        public bool Matches(SshReceiverAccount? user) => !Leaving && user != null && LocalAccount == user.Id;

        private SshDevice? Pending(SshDirectory directory, SshReceiverAccount? user)
        {
            if (!FirstSync || user == null || !Matches(user)) return null;
            var local = LocalDevice(directory);
            // An interrupted request may already have succeeded. Never replace an existing identity.
            return local.Platform == user.Platform && local is { HostKey: null, LoginName: null } ? local : null;
        }

        public SshLocalSettings? InitialReceiver(SshDirectory directory, SshReceiverAccount? verified) =>
            verified != null && Pending(directory, verified) is { } local
                ? new(local.Name, local.Alias, true, verified.Login) : null;

        // Keep pending consent across a failed probe, but only for its original local account.
        public Membership AfterRefresh(SshDirectory directory, SshReceiverAccount? candidate)
        {
            var retry = candidate == null
                ? FirstSync && !Leaving && LocalAccount != null && LocalDevice(directory) is { HostKey: null, LoginName: null }
                : Pending(directory, candidate) != null;
            return this with { Profile = directory.Profile, FirstSync = retry };
        }

        public Membership WithReceiver(string? account) => this with { LocalAccount = account, FirstSync = false };
    }

    private readonly CancellationTokenSource _stop = new();
    // Startup owns the gate until both the receiver probe and grant restore finish.
    private readonly SemaphoreSlim _gate = new(0, 1);
    private readonly Uri? _origin;
    private readonly string _root;
    private readonly SshDeviceStore _store;
    private readonly SshReceiverAccount? _candidate = SshReceiverAccount.Current();
    private SshReceiverAccount? _user;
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

    internal SshPageClient(string? origin, string directory,
        Func<CancellationToken, Task<SshReceiverAccount?>>? resolve = null, Func<string?>? readSavedDevice = null)
    {
        _root = directory;
        _store = new(directory);
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme != "https" || endpoint.UserInfo.Length != 0 ||
            endpoint.GetLeftPart(UriPartial.Authority) != origin) return;
        _origin = endpoint;
        State = new() { Configured = true, Restoring = true, SupportsReceive = _candidate != null };
        Dispatcher.UIThread.Post(() => _ = MonitorAsync(resolve ?? SshReceiverAccount.ResolveAsync, readSavedDevice ?? _store.Load));
    }

    private async Task MonitorAsync(Func<CancellationToken, Task<SshReceiverAccount?>> resolve, Func<string?> readSavedDevice)
    {
        try
        {
            try
            {
                _stop.Token.ThrowIfCancellationRequested();
                var verified = await resolve(_stop.Token);
                _stop.Token.ThrowIfCancellationRequested();
                if (verified != null && _candidate != null && verified.Id == _candidate.Id &&
                    verified.Login == _candidate.Login && verified.Platform == _candidate.Platform) _user = verified;
                State = State with { SupportsReceive = _user != null };
                // A system credential dialog can remain open indefinitely after an upgrade.
                // Keep the startup gate, but never hold the UI thread while the user decides.
                var json = await Task.Run(readSavedDevice, _stop.Token);
                _stop.Token.ThrowIfCancellationRequested();
                if (_member == null && json != null &&
                    JsonSerializer.Deserialize<Membership>(json) is { } saved && saved.Origin == _origin!.AbsoluteUri)
                {
                    _member = saved;
                    _api = new(_origin, _stop.Token);
                    State = SignedIn(saved);
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
            catch (Exception) { State = State with { SupportsReceive = _user != null, Message = "无法恢复本机授权，请重新登录。" }; }
            finally
            {
                // On shutdown, let the cancellation token wake queued logins without granting the gate.
                if (!_stop.IsCancellationRequested)
                {
                    State = State with { Restoring = false };
                    _gate.Release();
                    Changed?.Invoke();
                }
            }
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
                    if (remote is not { Online: true, Receive: true, LocalAliasReady: true } || _channels?.HasAlias(target) != true)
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
    private SshPageState SignedIn(Membership m) => new()
    {
        Configured = true, SignedIn = true, Username = m.Profile.Username, Provider = m.Provider,
        GitHubLinked = m.Profile.GitHubLinked, GoogleLinked = m.Profile.GoogleLinked,
        CanLinkAccounts = true, SupportsReceive = _user != null,
        Accounts = _candidate != null && (_user != null || m.Matches(_candidate)) ? [_candidate.Login] : [],
        Local = _candidate != null && m.Matches(_candidate)
            ? new(Environment.MachineName, m.Hostname, true, _candidate.Login)
            : new(Environment.MachineName, m.Hostname)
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
            var membership = Membership.Enroll(_origin!.AbsoluteUri, ticket.Control, hostname, profile, request.Provider!,
                device, _candidate);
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
        _channels ??= new(_network, _api!, m.Device, m.Profile.OwnerId, _ssh!, _user?.Run);
        var directory = await _channels.ReadDirectoryAsync();
        string? notice = null;
        if (m.InitialReceiver(directory, _user) is { } initial)
        {
            _revision = directory.Revision;
            try
            {
                await SaveAsync(initial);
                m = _member!;
                directory = await _channels.ReadDirectoryAsync();
            }
            catch (SshMessageException error) when (error.InvalidSettings)
            {
                // A permanent refusal must not prevent using this computer as a client.
                m = m.WithReceiver(null);
                _store.Save(JsonSerializer.Serialize(m));
                _member = m;
                notice = "未能自动开启接收，请在本机设置中检查账户和别名。";
            }
        }
        var local = m.LocalDevice(directory);
        var receive = _user != null && local.Platform == _user.Platform && local.HostKey != null &&
            m.LocalAccount == _user.Id && local.LoginName == _user.Login &&
            local.HostKey == await _ssh!.GenerateAsync(true, _stop.Token);
        _revision = directory.Revision;
        await _channels.UpdateAsync(directory, receive ? m.LocalAccount : null);
        var synced = m.AfterRefresh(directory, _candidate);
        if (synced != m)
        {
            _store.Save(JsonSerializer.Serialize(synced));
            _member = m = synced;
        }
        var retained = _user == null && _candidate != null && m.Matches(_candidate) && local.Platform == _candidate.Platform;
        if (retained) notice = "本机暂时无法接收，已保留接收设置。重新打开 Tbox 后将再次核验。";
        State = State with
        {
            Online = true, Message = _channels.AliasWarning ?? notice, GitHubLinked = m.Profile.GitHubLinked, GoogleLinked = m.Profile.GoogleLinked,
            Local = new(local.Name, local.Alias, receive || retained, receive || retained ? _candidate!.Login : ""),
            Devices = directory.Devices.Where(d => !d.IsLocal).Select(d => new SshRemoteDevice(d.DeviceId.ToString(),
                d.Name, d.Alias, d.Platform, d.Online, d.LoginName, _channels.IsActive(d.DeviceId) ? "SSH" : null,
                Route: _network.Route(d.NodeId)?.Path, LatencyMs: _network.Route(d.NodeId)?.Latency,
                LastSeen: d.LastSeen, Receive: d.HostKey != null, LocalAliasReady: _channels.HasAlias(d.DeviceId))).ToArray()
        };
    }

    private async Task SaveAsync(SshLocalSettings settings)
    {
        var m = _member!;
        if (settings.Receive && _user == null && m.Matches(_candidate))
            throw new SshMessageException("接收权限暂时无法核验。请重新打开 Tbox 后修改设置，或先关闭接收。");
        if (!SshOpenSsh.ValidAlias(settings.Alias) ||
            settings.Receive && (_user == null || settings.Account != _user.Login))
            throw new SshMessageException("请选择本机可授权的账户和有效别名。");
        if (!settings.Receive && m.LocalAccount != null)
        {
            var stop = _channels?.StopReceiverAsync() ?? Task.CompletedTask;
            _member = m = m.WithReceiver(null);
            State = State with { Local = State.Local with { Receive = false, Account = "" } };
            await PersistRevocationAsync(_store, m, stop, () => SendSettingsAsync(settings, m, null, null));
            return;
        }
        var account = settings.Receive ? _user!.Id : null;
        var host = settings.Receive ? await _ssh!.GenerateAsync(true, _stop.Token) : null;
        await SendSettingsAsync(settings, m, account, host);
        var updated = m.WithReceiver(account);
        _store.Save(JsonSerializer.Serialize(updated));
        _member = updated;
    }

    private Task SendSettingsAsync(SshLocalSettings settings, Membership m, string? account, string? host) =>
        _api!.SendAsync("device/settings", new
        {
            revision = _revision, settings.Name, settings.Alias, settings.Receive, unattended = false,
            loginName = settings.Account, systemAccountId = account, hostKey = host
        }, m.Device.Token);

    private Task<Removal> RemoveAsync(Guid id) =>
        _api!.PostAsync<Removal>("device/remove", new { revision = _revision, deviceId = id }, _member!.Device.Token);

    private async Task LogoutAsync()
    {
        _channels?.Dispose();
        _channels = null;
        _network?.Dispose();
        _network = null;
        _member = _member!.WithReceiver(null) with { Leaving = true };
        State = State with { Local = State.Local with { Receive = false, Account = "" }, Online = false,
            Message = "已关闭本机连接。正在等待服务确认移除，恢复后会自动重试。" };
        await PersistRevocationAsync(_store, _member, Task.CompletedTask,
            () => _api!.SendAsync("device/logout", new { }, _member.Device.Token));
        Forget();
    }

    internal static async Task PersistRevocationAsync(SshDeviceStore store, Membership revoked, Task stop, Func<Task> publish)
    {
        if (revoked.LocalAccount != null || revoked.FirstSync) throw new InvalidOperationException();
        var durable = false;
        try
        {
            store.MarkRevocation(revoked.Leaving);
            durable = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        try
        {
            store.Save(JsonSerializer.Serialize(revoked));
            durable = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

        // A failed local write or helper command must not prevent the remote revocation.
        const string warning = "本次运行已停止接收，但无法保存关闭状态。重启后可能重新接收，请检查本机凭据权限并重试。";
        var request = publish();
        try { await Task.WhenAll(request, stop); }
        catch (Exception error) when (!durable && error is not SshDeniedException)
        {
            throw new SshMessageException(request.IsCompletedSuccessfully ? warning : "未能确认服务端撤销。" + warning);
        }
        // Successful logout invalidates the entire token. Disabling just the receiver
        // does not, so a stale, unsaved FirstSync flag is still a risk on restart.
        if (!durable && !revoked.Leaving) throw new SshMessageException(warning);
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
        State = new() { Configured = _origin != null, SupportsReceive = _user != null };
        _store.Delete();
    }

    public void Dispose()
    {
        _stop.Cancel();
        ResetTransport();
    }
}
