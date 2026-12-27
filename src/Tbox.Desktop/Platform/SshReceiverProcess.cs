using System.Diagnostics;

namespace Tbox.Desktop.Platform;

internal static class SshReceiverProcess
{
    // sshd -i may exit 255 even after a clean client disconnect and a
    // successful command. Detect failure before its banner. The SSH client
    // owns all authentication and command results after this point.
    private static async Task SendToClientAsync(Stream output, Stream transport, CancellationToken token)
    {
        var buffer = new byte[8192];
        var length = await output.ReadAsync(buffer, token);
        if (length == 0) throw new IOException("SSH 接收组件未能启动会话。");
        await transport.WriteAsync(buffer.AsMemory(0, length), token);
        await output.CopyToAsync(transport, token);
    }

    public static async Task BridgeAsync(Process process, Stream transport, CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var input = process.StandardInput.BaseStream;
        var upload = transport.CopyToAsync(input, stop.Token);
        var download = SendToClientAsync(process.StandardOutput.BaseStream, transport, stop.Token);
        var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        var grace = TimeSpan.FromSeconds(3);
        try
        {
            var first = await Task.WhenAny(upload, download).WaitAsync(token);
            await first;
            input.Close();
            await download.WaitAsync(grace, token);
            await process.WaitForExitAsync(token).WaitAsync(grace, token);
            token.ThrowIfCancellationRequested();
        }
        finally
        {
            stop.Cancel();
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync().WaitAsync(grace);
            }

            try { await Task.WhenAll(upload, download, errors).WaitAsync(grace); }
            catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException) { }
        }
    }
}
