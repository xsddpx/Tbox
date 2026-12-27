namespace Tbox.Desktop.Ssh;

// Reports the transport lifetime only. It never reads SSH payloads or claims a successful shell login.
internal static class SshChannelHistory
{
    private sealed record Receipt(bool Disconnect);
    internal static async Task TrackAsync(SshApi api, string token, Guid channelId, Guid targetId,
        Func<(string Path, int Latency)?> sample, CancellationToken closed, Action disconnect)
    {
        async Task<bool> ReportAsync(bool ended)
        {
            try
            {
                var route = sample();
                var result = await api.PostAsync<Receipt>("device/channel", new
                {
                    channelId, targetId, ended,
                    path = route?.Path switch { "直连" => "direct", "中继" => "relay", _ => null },
                    latency = route?.Latency
                }, token);
                return result.Disconnect;
            }
            // Metadata delivery failures must not tear down an established transport.
            catch (Exception) { return false; }
        }

        while (!closed.IsCancellationRequested)
        {
            if (await ReportAsync(false) && !closed.IsCancellationRequested)
            {
                disconnect();
                break;
            }
            try { await Task.Delay(TimeSpan.FromSeconds(12), closed); }
            catch (OperationCanceledException) { break; }
        }
        await ReportAsync(true);
    }
}
