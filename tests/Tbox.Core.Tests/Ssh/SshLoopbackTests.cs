using System.Net;
using System.Net.Sockets;
using System.Text;
using Tbox.Core.Ssh;
using Xunit;

namespace Tbox.Core.Tests.Ssh;

// Uses real loopback TCP. Control connectivity, device evidence and grants are
// synthetic test inputs, never parsed from the bytes sent over these sockets.
public sealed class SshLoopbackTests
{
    [Fact]
    [Trait("Category", "Loopback")]
    public async Task RecoveryDisconnectsAllRevokedStreamsButKeepsTheOtherDeviceWorking()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var target = new SshTarget(Guid.NewGuid(), Guid.NewGuid(), "test-local-account");
        var lost = new SshGrant(target.OwnerId, Guid.NewGuid(), new("node-A", "fixture-A"));
        var retained = new SshGrant(target.OwnerId, Guid.NewGuid(), new("node-B", "fixture-B"));
        var before = new SshSnapshot(target, 1, [lost, retained]);
        var after = new SshSnapshot(target, 2, [retained]);

        using var host = new LoopbackHost(target, timeout.Token);
        host.Refresh(before);
        var terminal = await host.OpenAsync(lost.Peer, before);
        var editor = await host.OpenAsync(lost.Peer, before);
        var forwarding = await host.OpenAsync(lost.Peer, before);
        var other = await host.OpenAsync(retained.Peer, before);
        var streams = new[] { terminal, editor, forwarding, other };
        foreach (var stream in streams)
            await host.RoundTripAsync(stream, $"online-{stream.Id}");

        host.ControlUnavailable();
        foreach (var stream in streams)
            await host.RoundTripAsync(stream, $"offline-{stream.Id}");
        // A socket may connect at the TCP level, but no new data path is authorized.
        await host.ExpectEofAsync(await host.OpenAsync(retained.Peer, before));

        host.Refresh(after);
        await host.ExpectEofAsync(terminal);
        await host.ExpectEofAsync(editor);
        await host.ExpectEofAsync(forwarding);
        await host.RoundTripAsync(other, "existing B connection after revalidation");
        await host.ExpectEofAsync(await host.OpenAsync(lost.Peer, after));
        var next = await host.OpenAsync(retained.Peer, after);
        await host.RoundTripAsync(next, "new B connection after revalidation");
    }

    private sealed record Channel(Guid Id, TcpClient Client);

    private sealed class LoopbackHost(SshTarget target, CancellationToken timeout) : IDisposable
    {
        private readonly SshAccessPolicy policy = new(target);
        private readonly Dictionary<Guid, TcpClient> receivers = [];
        private readonly List<TcpClient> clients = [];

        public void ControlUnavailable() => policy.ControlUnavailable();

        public void Refresh(SshSnapshot snapshot)
        {
            Assert.Equal(SshDecision.Synchronized, policy.CompleteCheck(policy.BeginRefresh(), snapshot));
            ProcessClosures();
        }

        public async Task<Channel> OpenAsync(VerifiedPeer peer, SshSnapshot snapshot)
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start(1);
            var channel = new Channel(Guid.NewGuid(), new TcpClient(AddressFamily.InterNetwork));
            clients.Add(channel.Client);
            await channel.Client.ConnectAsync((IPEndPoint)listener.LocalEndpoint, timeout);
            var receiver = await listener.AcceptTcpClientAsync(timeout);
            receivers.Add(channel.Id, receiver);
            Assert.Equal(channel.Client.Client.LocalEndPoint, receiver.Client.RemoteEndPoint);

            var check = policy.BeginOpen(channel.Id, peer, target.DeviceId, target.SystemAccountId);
            if (check is null || policy.CompleteCheck(check.Value, snapshot) != SshDecision.Granted)
                Close(channel.Id);
            ProcessClosures();
            return channel;
        }

        public async Task RoundTripAsync(Channel channel, string payload)
        {
            Assert.True(policy.CanForward(channel.Id));
            var client = channel.Client.GetStream();
            var server = receivers[channel.Id].GetStream();
            var bytes = Encoding.UTF8.GetBytes(payload);
            var atServer = new byte[bytes.Length];
            var atClient = new byte[bytes.Length];
            await client.WriteAsync(bytes, timeout);
            await server.ReadExactlyAsync(atServer, timeout);
            Assert.Equal(bytes, atServer);
            await server.WriteAsync(atServer, timeout);
            await client.ReadExactlyAsync(atClient, timeout);
            Assert.Equal(bytes, atClient);
        }

        public async Task ExpectEofAsync(Channel channel)
        {
            // Only the receiver closes the socket. The still-open client must observe EOF.
            Assert.Equal(0, await channel.Client.GetStream().ReadAsync(new byte[1], timeout));
            Assert.False(policy.CanForward(channel.Id));
        }

        private void ProcessClosures()
        {
            foreach (var id in policy.PendingClosures)
                Close(id);
            Assert.Empty(policy.PendingClosures);
        }

        private void Close(Guid id)
        {
            var receiver = receivers[id];
            receiver.Client.Shutdown(SocketShutdown.Both);
            receiver.Dispose();
            receivers.Remove(id);
            policy.ChannelClosed(id);
        }

        public void Dispose()
        {
            foreach (var receiver in receivers.Values) receiver.Dispose();
            foreach (var client in clients) client.Dispose();
        }
    }
}
