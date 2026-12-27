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
        public SshSnapshot Snapshot;
        public bool DirectoryDown;
        public Task<HttpResponseMessage>? NextSnapshot;
        public int Started;
        public bool Enabled;
        public Func<string, Stream, Task>? Incoming { get; set; }

        public Host()
        {
            A = new(_target.OwnerId, Guid.NewGuid(), new("1", "test-key-a"));
            B = new(_target.OwnerId, Guid.NewGuid(), new("2", "test-key-b"));
            Snapshot = new(_target, 1, [A, B]);
            var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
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
                await Channels.UpdateAsync(list, _target.SystemAccountId);
            }
            catch
            {
                Channels.Offline();
                throw;
            }
        }

        public Task ReceiveAsync(bool enabled)
        {
            Enabled = enabled;
            return Task.CompletedTask;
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
            var directory = new SshDirectory(Snapshot.Revision, [], new(_target.OwnerId, "owner", false, false));
            return Task.FromResult(new HttpResponseMessage { Content = JsonContent.Create(directory) });
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Channels.Dispose();
            base.Dispose(disposing);
        }
    }
}
