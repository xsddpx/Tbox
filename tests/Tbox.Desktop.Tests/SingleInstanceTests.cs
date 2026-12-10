using Xunit;
using System.IO.Pipes;

namespace Tbox.Desktop.Tests;

public sealed class SingleInstanceTests
{
    [Fact]
    public async Task ImageRequestsReachRunningInstanceWithAllPathsIntact()
    {
        var pipeName = "tbox-test-" + Guid.NewGuid().ToString("N");
        var path = Path.Combine(Path.GetTempPath(), pipeName + ".lock");
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        using var server = new SingleInstance(file, pipeName);
        var received = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var listening = server.ListenAsync(_ => Task.FromResult<string?>(null), args => { received.TrySetResult(args); return Task.CompletedTask; });
        var arguments = new[] { "--explorer-pin", Path.Combine(Path.GetTempPath(), "带空格 的图.png"), Path.Combine(Path.GetTempPath(), "second.jpg") };
        try
        {
            using (var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out))
            {
                await client.ConnectAsync(2000);
                SingleInstance.WriteImageRequest(client, arguments);
            }
            Assert.Equal(arguments, await received.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        }
        finally { server.Dispose(); await listening.WaitAsync(TimeSpan.FromSeconds(5)); }
    }

    [Fact]
    public void ExplorerCommandsRequireOnlyFullyQualifiedSupportedImages()
    {
        var image = Path.Combine(Path.GetTempPath(), "image.PNG");
        Assert.True(ExplorerImageRequest.TryParse(["--explorer-resize", image], out var request));
        Assert.False(request!.Pin);
        Assert.False(ExplorerImageRequest.TryParse(["--explorer-pin", "relative.png"], out _));
        Assert.False(ExplorerImageRequest.TryParse(["--explorer-pin", image, Path.Combine(Path.GetTempPath(), "not-image.txt")], out _));
        Assert.True(ExplorerImageRequest.MatchesSelection([image], 1));
        Assert.False(ExplorerImageRequest.MatchesSelection([image], 2));
        Assert.False(ExplorerImageRequest.MatchesSelection([image, "other.txt"], 2));
    }

    [Fact]
    public async Task PermissionProbeUsesExistingServerAndCanBeRepeated()
    {
        var pipeName = "tbox-test-" + Guid.NewGuid().ToString("N");
        var path = Path.Combine(Path.GetTempPath(), pipeName + ".lock");
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        using var server = new SingleInstance(file, pipeName);
        var calls = 0;
        var listening = server.ListenAsync(command =>
        {
            Assert.Equal(3, command); calls++;
            return Task.FromResult<string?>("{\"screenPermission\":true}");
        });
        try
        {
            Assert.Equal("{\"screenPermission\":true}", await SingleInstance.RequestPermissionProbeAsync(pipeName));
            Assert.Equal("{\"screenPermission\":true}", await SingleInstance.RequestPermissionProbeAsync(pipeName));
            Assert.Equal(2, calls);
        }
        finally { server.Dispose(); await listening.WaitAsync(TimeSpan.FromSeconds(5)); }
    }
}
