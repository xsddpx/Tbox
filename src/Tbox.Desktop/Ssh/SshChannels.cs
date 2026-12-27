using System.Net;
using System.Net.Sockets;
using Tbox.Core.Ssh;
using Tbox.Desktop.Platform;

namespace Tbox.Desktop.Ssh;

internal delegate Task SshReceiver(Stream transport, string account, string publicKey,
    string hostKeyPath, CancellationToken token);

// This coordinator is called on the UI synchronization context. Awaited
// network checks may resume after logout or revocation, so recheck ownership.
internal sealed class SshChannels(ISshTransport network, SshApi api, SshEnrollment enrollment,
    Guid ownerId, SshOpenSsh ssh, SshReceiver? receiver) : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Dictionary<Guid, (SshDevice Device, TcpListener Listener)> _listeners = [];
    private readonly Dictionary<Guid, (Guid Device, CancellationTokenSource Stop, TcpListener? Listener)> _open = [];
    private SshAccessPolicy? _policy;
    public bool Receiving => _policy != null;
    public string? AliasWarning { get; private set; }
    public bool IsActive(Guid device) => _open.Values.Any(pair => pair.Device == device);
    public bool HasAlias(Guid device) => _listeners.ContainsKey(device);
    private long _revision;
    private bool _online;
    private bool _disablePending;
    private bool _wroteAliases;

    public void Offline()
    {
        _online = false;
        _policy?.ControlUnavailable();
    }

    public void Disconnect(Guid device)
    {
        foreach (var pair in _open.Values.Where(p => p.Device == device).ToArray()) pair.Stop.Cancel();
    }

    private void DisableReceiver()
    {
        _policy?.DisableReceiver();
        CancelRevoked();
        _policy = null;
        network.Incoming = null;
    }

    public async Task StopReceiverAsync()
    {
        // Block incoming channels and cancel existing grants before waiting for the helper.
        DisableReceiver();
        _disablePending = true;
        await network.ReceiveAsync(false);
        _disablePending = false;
    }

    private void CancelRevoked()
    {
        if (_policy == null) return;
        foreach (var channel in _policy.PendingClosures)
            if (_open.TryGetValue(channel, out var pair)) pair.Stop.Cancel();
    }

    public async Task<SshDirectory> ReadDirectoryAsync()
    {
        // Directory availability depends on Headscale. Process any revocations
        // from the independent authorization database even when that service is down.
        if (_policy is { LastAccepted: { } last } policy)
        {
            var decision = await CheckAsync(policy, policy.BeginRefresh(), last.Target.SystemAccountId);
            if (decision is not (SshDecision.Synchronized or SshDecision.ReceiverDenied))
                throw new InvalidDataException();
        }
        _stop.Token.ThrowIfCancellationRequested();
        return await api.PostAsync<SshDirectory>("device/list", new { }, enrollment.Token);
    }

    public async Task UpdateAsync(SshDirectory list, string? account)
    {
        if (_stop.IsCancellationRequested || list.Revision < _revision) throw new InvalidDataException();
        _revision = list.Revision;
        if (_disablePending || account == null && _policy != null) await StopReceiverAsync();
        if (account != null)
        {
            if (receiver == null) throw new PlatformNotSupportedException();
            var policy = _policy ??= new SshAccessPolicy(new(ownerId, enrollment.DeviceId, account));
            // A newly enabled receiver, or a change during the directory request,
            // needs a fresh snapshot before the transport may accept connections.
            if (policy.LastAccepted?.Revision != list.Revision &&
                (await CheckAsync(policy, policy.BeginRefresh(), account) != SshDecision.Synchronized || policy != _policy))
                throw new InvalidDataException();
            if (policy.LastAccepted?.Target.SystemAccountId != account || policy.LastAccepted.Revision < list.Revision)
                throw new InvalidDataException();
            network.Incoming = IncomingAsync;
            await network.ReceiveAsync(true);
        }
        _stop.Token.ThrowIfCancellationRequested();
        // Alias storage is local to the initiating side. Its failure must not
        // invalidate an independently authorized receiver or its active sessions.
        try
        {
            UpdateAliases(list);
            _wroteAliases = _listeners.Count > 0;
            AliasWarning = null;
        }
        catch (Exception error) when (IsAliasError(error))
        {
            foreach (var id in _listeners.Keys.ToArray()) CloseAlias(id);
            var reason = error is SshMessageException ? error.Message : "无法读写本机 SSH 配置，请检查文件和权限。";
            AliasWarning = "已暂停从本机发起 SSH 连接。" + reason;
        }
        _online = true;
    }

    private static bool IsAliasError(Exception error) =>
        error is SshMessageException or IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException;

    private void CloseAlias(Guid id)
    {
        if (!_listeners.Remove(id, out var alias)) return;
        alias.Listener.Stop();
        foreach (var pair in _open.Values.Where(p => p.Listener == alias.Listener).ToArray()) pair.Stop.Cancel();
    }

    private void UpdateAliases(SshDirectory list)
    {
        var remote = list.Devices.Where(d => !d.IsLocal).ToDictionary(d => d.DeviceId);
        foreach (var (id, old) in _listeners.ToArray())
        {
            if (!remote.TryGetValue(id, out var next) || next.NodeId != old.Device.NodeId)
            {
                CloseAlias(id);
                Disconnect(id);
            }
            // A peer disabling its receiver can still initiate connections to us.
            // Its right to do so is checked separately against the source grants.
            else if (next.HostKey != old.Device.HostKey || next.LoginName != old.Device.LoginName ||
                next.Alias != old.Device.Alias) CloseAlias(id);
        }
        foreach (var (id, device) in remote)
        {
            if (device.HostKey == null || device.LoginName == null || _listeners.ContainsKey(id)) continue;
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start(8);
            _listeners.Add(id, (device, listener));
            _ = AcceptAsync(device, listener);
        }
        ssh.Update(_listeners.Values.Select(x => (x.Device, ((IPEndPoint)x.Listener.LocalEndpoint).Port)).ToList());
    }

    private async Task<SshDecision> CheckAsync(SshAccessPolicy policy, Guid check, string account)
    {
        try
        {
            var raw = await api.SendAsync("device/snapshot", new { systemAccountId = account }, enrollment.Token);
            if (policy != _policy) return SshDecision.Denied;
            var result = policy.CompleteCheck(check, SshSnapshotJson.Read(raw));
            CancelRevoked();
            return result;
        }
        catch (SshDeniedException)
        {
            if (policy != _policy || policy.ReceiverDenied(check) != SshDecision.ReceiverDenied)
                return SshDecision.UnknownCheck;
            await StopReceiverAsync();
            // Only a separate denial of device/list invalidates the whole membership.
            return SshDecision.ReceiverDenied;
        }
        catch
        {
            policy.CancelCheck(check);
            policy.ControlUnavailable();
            throw;
        }
    }

    private async Task IncomingAsync(string node, Stream transport)
    {
        if (!_online || receiver == null || _policy is not { LastAccepted: { } snapshot } policy) return;
        var grant = snapshot.Sources.SingleOrDefault(s => s.Peer.NetworkNodeId == node);
        if (grant == null) return;
        var id = Guid.NewGuid();
        var account = snapshot.Target.SystemAccountId;
        var check = policy.BeginOpen(id, grant.Peer, enrollment.DeviceId, account);
        if (check == null || await CheckAsync(policy, check.Value, account) != SshDecision.Granted) return;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        try
        {
            if (_policy != policy || !policy.CanForward(id)) return;
            _open.Add(id, (grant.DeviceId, stop, null));
            // Grant identifies the only acceptable *public* key. OpenSSH still
            // requires proof of possession before creating a local session.
            await receiver(transport, account, grant.Peer.CredentialId, ssh.HostPath, stop.Token);
        }
        finally { _open.Remove(id); policy.ChannelClosed(id); }
    }

    private async Task AcceptAsync(SshDevice target, TcpListener listener)
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var socket = await listener.AcceptSocketAsync(_stop.Token);
                _ = ConnectAsync(target, listener, socket);
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
    }

    private async Task ConnectAsync(SshDevice target, TcpListener listener, Socket socket)
    {
        using var client = new NetworkStream(socket, ownsSocket: true);
        if (!_online || _open.Count >= 32) return;
        var id = Guid.NewGuid();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _open.Add(id, (target.DeviceId, stop, listener));
        try
        {
            var list = await api.PostAsync<SshDirectory>("device/list", new { }, enrollment.Token);
            var peer = list.Devices.SingleOrDefault(d => !d.IsLocal && d.DeviceId == target.DeviceId);
            if (list.Revision < _revision || peer == null || !peer.Online || target.HostKey != peer.HostKey ||
                peer.NodeId != target.NodeId || peer.Alias != target.Alias || peer.LoginName != target.LoginName ||
                !_listeners.TryGetValue(peer.DeviceId, out var active) || active.Listener != listener) return;
            using var remote = await network.DialAsync(peer, stop.Token);
            if (list.ChannelHistory)
                _ = SshChannelHistory.TrackAsync(api, enrollment.Token, id, peer.DeviceId,
                    () => network.Route(peer.NodeId), stop.Token, () => stop.Cancel());
            var up = client.CopyToAsync(remote, stop.Token);
            var down = remote.CopyToAsync(client, stop.Token);
            await Task.WhenAny(up, down);
            stop.Cancel();
            await Task.WhenAll(up, down);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or TimeoutException or
            SshDeniedException or HttpRequestException or SshMessageException or ObjectDisposedException or System.Text.Json.JsonException) { }
        finally
        {
            stop.Cancel();
            _open.Remove(id);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        DisableReceiver();
        foreach (var value in _listeners.Values) value.Listener.Stop();
        if (_wroteAliases) try { ssh.Update([]); } catch (Exception error) when (IsAliasError(error)) { }
        _listeners.Clear();
    }
}
