using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Tbox.Desktop.Ssh;
using Xunit;

namespace Tbox.Desktop.Tests.Ssh;

public sealed class SshChannelHistoryTests
{
    private sealed class Handler(bool fail) : HttpMessageHandler
    {
        public readonly List<JsonElement> Reports = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Reports.Add(await request.Content!.ReadFromJsonAsync<JsonElement>(token));
            if (fail) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            return new HttpResponseMessage { Content = JsonContent.Create(new { disconnect = true }) };
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyAConfirmedRequestClosesTheChannelAndNoSshContentIsSent(bool offline)
    {
        using var closed = new CancellationTokenSource();
        using var handler = new Handler(offline);
        using var api = new SshApi(new("https://test.invalid"), CancellationToken.None, handler);
        var channel = Guid.NewGuid();
        var target = Guid.NewGuid();
        var disconnected = false;
        var task = SshChannelHistory.TrackAsync(api, "device-token", channel, target,
            () => ("直连", 18), closed.Token, () => { disconnected = true; closed.Cancel(); });
        if (offline) closed.Cancel();
        await task.WaitAsync(TimeSpan.FromSeconds(4));
        Assert.Equal(!offline, disconnected);
        Assert.Equal(2, handler.Reports.Count);
        Assert.False(handler.Reports[0].GetProperty("ended").GetBoolean());
        Assert.True(handler.Reports[1].GetProperty("ended").GetBoolean());
        foreach (var item in handler.Reports)
        {
            Assert.Equal(5, item.EnumerateObject().Count());
            Assert.Equal(target, item.GetProperty("targetId").GetGuid());
            Assert.Equal(channel, item.GetProperty("channelId").GetGuid());
            Assert.Equal("direct", item.GetProperty("path").GetString());
            Assert.Equal(18, item.GetProperty("latency").GetInt32());
        }
    }
}
