using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using Tbox.Core.Ssh;
using Tbox.Desktop.Platform;
using Tbox.Desktop.Ssh;
using Xunit;

namespace Tbox.Desktop.Tests.Ssh;

public sealed class SshChannelTests
{
    [Fact]
    public async Task RevocationsApplyWhileHeadscaleDirectoryIsDownAndOtherChannelsSurvive()
    {
        using var host = new Host();
        await host.RefreshAsync();
        var terminal = host.Connect(host.A);
        var editor = host.Connect(host.A);
        var other = host.Connect(host.B);
        Assert.True(host.Channels.IsActive(host.A.DeviceId));
        Assert.True(host.Channels.IsActive(host.B.DeviceId));

        host.Channels.Offline();
        host.DirectoryDown = true;
        host.Snapshot = host.Snapshot with { Revision = 2, Sources = [host.B] };
        host.Requests.Clear();
        await Assert.ThrowsAsync<HttpRequestException>(host.RefreshAsync);
        Assert.Equal(["/device/snapshot", "/device/list"], host.Requests);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => terminal);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => editor);
        Assert.False(host.Channels.IsActive(host.A.DeviceId));
        Assert.False(other.IsCompleted);
        await host.Connect(host.B).WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(3, host.Started);

        host.DirectoryDown = false;
        await host.RefreshAsync();
        await host.Connect(host.A).WaitAsync(TimeSpan.FromSeconds(1));
        Assert.False(other.IsCompleted);
        host.Channels.Disconnect(host.B.DeviceId);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => other);
    }

    [Fact]
    public async Task LateDenialFromACancelledCheckCannotStopARevalidatedReceiver()
    {
        using var host = new Host();
        await host.RefreshAsync();
        var delayed = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.NextSnapshot = delayed.Task;
        var stale = host.Connect(host.A);
        Assert.Null(host.NextSnapshot);
        host.Channels.Offline();
        await host.RefreshAsync();
        var current = host.Connect(host.B);
        delayed.SetResult(Denied());
        await stale;

        Assert.True(host.Channels.Receiving);
        Assert.True(host.Enabled);
        Assert.False(current.IsCompleted);
        Assert.Equal(1, host.Started);
        host.Channels.Disconnect(host.B.DeviceId);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => current);
    }

    [Fact]
    public async Task CurrentReceiverDenialStopsEveryStreamEvenWithoutADirectoryResponse()
    {
        using var host = new Host();
        await host.RefreshAsync();
        var first = host.Connect(host.A);
        var second = host.Connect(host.B);
        host.DirectoryDown = true;
        host.NextSnapshot = Task.FromResult(Denied());
        await Assert.ThrowsAsync<HttpRequestException>(host.RefreshAsync);

        Assert.False(host.Channels.Receiving);
        Assert.False(host.Enabled);
        Assert.Null(host.Incoming);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("include")]
    [InlineData("write")]
    public async Task AliasFailureDisablesOnlyOutgoingConnectionsAndRecoversOnRefresh(string failure)
    {
        using var host = new Host();
        host.Devices = [host.Remote];
        await host.RefreshAsync();
        Assert.True(host.Channels.HasAlias(host.A.DeviceId));
        var active = host.Connect(host.A);
        var config = Path.Combine(host.Home.FullName, ".ssh", "config");
        var aliases = Path.Combine(host.Home.FullName, ".ssh", "tbox-hosts.conf");
        var original = File.ReadAllText(config);
        host.Devices = [host.Remote with { Alias = "updated" }];
        switch (failure)
        {
            case "duplicate": File.AppendAllText(config, "Host updated\n"); break;
            case "include": File.AppendAllText(config, "Include other.conf\n"); break;
            case "write":
                // An existing directory cannot be atomically replaced with a file, even as administrator.
                File.Delete(aliases);
                Directory.CreateDirectory(aliases);
                break;
        }
        var before = File.ReadAllText(config);
        await host.RefreshAsync();
        Assert.Equal(before, File.ReadAllText(config));
        Assert.Contains("已暂停从本机发起 SSH 连接", host.Channels.AliasWarning);
        Assert.False(host.Channels.HasAlias(host.A.DeviceId));
        Assert.True(host.Channels.Receiving);
        Assert.True(host.Enabled);
        Assert.False(active.IsCompleted);
        var another = host.Connect(host.A);
        Assert.Equal(2, host.Started);
        Assert.False(another.IsCompleted);

        if (failure == "write") Directory.Delete(aliases);
        else File.WriteAllText(config, original);
        await host.RefreshAsync();
        Assert.Null(host.Channels.AliasWarning);
        Assert.True(host.Channels.HasAlias(host.A.DeviceId));
        Assert.Contains("Host updated", File.ReadAllText(aliases));
        host.Channels.Disconnect(host.A.DeviceId);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => active);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => another);
    }

    [Fact]
    public async Task ExistingSshConfigNeverPreventsFirstAuthorizedIncomingConnectionOrRevocation()
    {
        using var host = new Host();
        host.Devices = [host.Remote];
        var config = Path.Combine(host.Home.CreateSubdirectory(".ssh").FullName, "config");
        File.WriteAllText(config, "Include existing.conf\n");
        await host.RefreshAsync();
        Assert.Contains("已暂停从本机发起 SSH 连接", host.Channels.AliasWarning);
        Assert.False(host.Channels.HasAlias(host.A.DeviceId));
        var incoming = host.Connect(host.A);
        Assert.False(incoming.IsCompleted);
        host.Snapshot = host.Snapshot with { Revision = 2, Sources = [host.B] };
        await host.RefreshAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => incoming);
        await host.Connect(host.A).WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(1, host.Started);
        Assert.Equal("Include existing.conf\n", File.ReadAllText(config));
    }

    [Fact]
    public async Task PeerDisablingItsOwnReceiverKeepsItsAuthorizedIncomingSessionsUntilRevoked()
    {
        using var host = new Host();
        host.Devices = [host.Remote];
        await host.RefreshAsync();
        var active = host.Connect(host.A);
        Assert.True(host.Channels.HasAlias(host.A.DeviceId));
        host.Devices = [host.Remote with { HostKey = null, LoginName = null }];
        host.Snapshot = host.Snapshot with { Revision = 2 };
        await host.RefreshAsync();
        Assert.False(host.Channels.HasAlias(host.A.DeviceId));
        Assert.False(active.IsCompleted);
        var second = host.Connect(host.A);
        Assert.Equal(2, host.Started);
        host.Devices = [];
        host.Snapshot = host.Snapshot with { Revision = 3, Sources = [host.B] };
        await host.RefreshAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => active.WaitAsync(TimeSpan.FromSeconds(1)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.WaitAsync(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task LocalDisableRevokesBeforeTheNetworkHelperAcknowledgesIt()
    {
        using var host = new Host();
        await host.RefreshAsync();
        var active = host.Connect(host.A);
        var stale = host.Incoming!;
        var delay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.NextDisable = delay.Task;
        var stopping = host.Channels.StopReceiverAsync();
        Assert.False(stopping.IsCompleted);
        Assert.False(host.Channels.Receiving);
        Assert.Null(host.Incoming);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => active.WaitAsync(TimeSpan.FromSeconds(1)));
        await stale(host.A.Peer.NetworkNodeId, Stream.Null);
        Assert.Equal(1, host.Started);
        delay.SetResult();
        await stopping;
        Assert.False(host.Enabled);
    }

    [Fact]
    public async Task FailedNetworkDisableRemainsLocallyBlockedAndRetriesOnRefresh()
    {
        using var host = new Host();
        await host.RefreshAsync();
        host.NextDisable = Task.FromException(new IOException());
        await Assert.ThrowsAsync<IOException>(host.Channels.StopReceiverAsync);
        Assert.True(host.Enabled);
        Assert.False(host.Channels.Receiving);
        Assert.Null(host.Incoming);
        host.Receive = false;
        await host.RefreshAsync();
        Assert.False(host.Enabled);
        Assert.Null(host.Incoming);
    }

    private static HttpResponseMessage Denied() => new(HttpStatusCode.Forbidden)
    {
        Content = new StringContent("{\"denied\":true}")
    };

    // Exercise the desktop coordinator with the production wire parser and
    // simulated transports. No live network, OS credentials or SSH config.
    private sealed class Host : HttpMessageHandler, ISshTransport
    {
        private readonly SshApi _api;
        private readonly SshTarget _target = new(Guid.NewGuid(), Guid.NewGuid(), "501");
        public readonly SshGrant A;
        public readonly SshGrant B;
        public readonly SshChannels Channels;
        public readonly List<string> Requests = [];
        public readonly DirectoryInfo Home = Directory.CreateTempSubdirectory("tbox-ssh-channel-");
        public SshDevice[] Devices = [];
        public SshDevice Remote => new(A.DeviceId, A.Peer.NetworkNodeId, false, "macOS", "home", "Home", true,
            "100.64.0.5", "tester", "ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAI" + new string('A', 43), null);
        public SshSnapshot Snapshot;
        public bool DirectoryDown;
        public bool Receive = true;
        public Task? NextDisable;
        public Task<HttpResponseMessage>? NextSnapshot;
        public int Started;
        public bool Enabled;
        public Func<string, Stream, Task>? Incoming { get; set; }

        public Host()
        {
            A = new(_target.OwnerId, Guid.NewGuid(), new("1", "test-key-a"));
            B = new(_target.OwnerId, Guid.NewGuid(), new("2", "test-key-b"));
            Snapshot = new(_target, 1, [A, B]);
            var path = Home.FullName;
            _api = new SshApi(new("https://test.invalid"), CancellationToken.None, this);
            Channels = new SshChannels(this, _api, new(_target.DeviceId, "3", "test-token"),
                _target.OwnerId, new SshOpenSsh(path, path), (_, _, _, _, token) =>
                {
                    Started++;
                    return Task.Delay(Timeout.Infinite, token);
                });
        }

        public Task Connect(SshGrant source) => Incoming!(source.Peer.NetworkNodeId, Stream.Null);

        public async Task RefreshAsync()
        {
            try
            {
                var list = await Channels.ReadDirectoryAsync();
                await Channels.UpdateAsync(list, Receive ? _target.SystemAccountId : null);
            }
            catch
            {
                Channels.Offline();
                throw;
            }
        }

        public async Task ReceiveAsync(bool enabled)
        {
            if (!enabled && NextDisable is { } delay)
            {
                NextDisable = null;
                await delay;
            }
            Enabled = enabled;
        }

        public Task<NetworkStream> DialAsync(SshDevice target, CancellationToken ct) => throw new NotSupportedException();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var route = request.RequestUri!.AbsolutePath;
            Requests.Add(route);
            if (route == "/device/snapshot")
            {
                var next = NextSnapshot;
                NextSnapshot = null;
                return next ?? Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(Snapshot) });
            }
            Assert.Equal("/device/list", route);
            if (DirectoryDown) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            var directory = new SshDirectory(Snapshot.Revision, Devices, new(_target.OwnerId, "owner", false, false));
            return Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(directory) });
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Channels.Dispose();
                Home.Delete(true);
            }
            base.Dispose(disposing);
        }
    }
}
