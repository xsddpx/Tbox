using System.IO.Pipes;
using System.Text.Json;

namespace Tbox.Desktop;

internal sealed class SingleInstance : IDisposable
{
    private readonly FileStream? _lock;
    private readonly CancellationTokenSource _stop = new();
    private readonly string _pipeName;
    private int _disposed;
    private static string PipeName => "tbox-desktop-" + Environment.UserName;

    internal SingleInstance(FileStream? file, string? pipeName = null)
    { _lock = file; _pipeName = pipeName ?? PipeName; }

    public static SingleInstance? Acquire(bool isolated, string[]? args = null)
    {
        if (isolated) return new SingleInstance(null);
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tbox");
        Directory.CreateDirectory(directory);
        try
        {
            return new SingleInstance(new FileStream(Path.Combine(directory, "desktop.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
        }
        catch (IOException)
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            try
            {
                pipe.Connect(2000);
                if (ExplorerImageRequest.TryParse(args ?? [], out _)) WriteImageRequest(pipe, args!);
                else pipe.WriteByte(1);
            }
            catch (Exception ex) when (ex is TimeoutException or IOException) { }
            return null;
        }
    }

    public static void RequestExit()
    {
        using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
        try { pipe.Connect(2000); pipe.WriteByte(2); }
        catch (Exception ex) when (ex is TimeoutException or IOException) { return; }
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tbox", "desktop.lock");
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            try { using var probe = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); return; }
            catch (IOException) { Thread.Sleep(100); }
        }
    }

    public static async Task<string> RequestPermissionProbeAsync(string? pipeName = null)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName ?? PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        await pipe.ConnectAsync(2000, timeout.Token);
        await pipe.WriteAsync(new byte[] { 3 }, timeout.Token);
        using var reader = new StreamReader(pipe);
        return await reader.ReadLineAsync(timeout.Token) ?? throw new IOException("Tbox 未返回权限验证结果。");
    }

    internal static void WriteImageRequest(Stream stream, string[] args)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(args);
        if (payload.Length > 1024 * 1024) throw new InvalidOperationException("选择的图片路径过多。");
        stream.WriteByte(4);
        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write(payload.Length);
        writer.Write(payload);
        writer.Flush();
    }

    public async Task ListenAsync(Func<byte, Task<string?>> command, Func<string[], Task>? imageRequest = null)
    {
        if (_lock is null) return;
        CancellationToken token;
        try { token = _stop.Token; }
        catch (ObjectDisposedException) { return; }
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = new NamedPipeServerStream(_pipeName, PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(token);
                // Handle each accepted connection concurrently so slow probes or Explorer image
                // launches cannot block subsequent reopen or --quit signals past their 2s connect timeout.
                var accepted = pipe;
                pipe = null;
                _ = HandleConnectionAsync(accepted, command, imageRequest, token);
            }
            catch (OperationCanceledException) { if (token.IsCancellationRequested) break; }
            catch (IOException)
            {
                if (token.IsCancellationRequested) break;
                try { await Task.Delay(200, token); } catch (OperationCanceledException) { break; }
            }
            catch (Exception error)
            {
                Platform.AppLog.Write("SingleInstance listen error: " + error);
                if (token.IsCancellationRequested) break;
                try { await Task.Delay(200, token); } catch (OperationCanceledException) { break; }
            }
            finally
            {
                if (pipe is not null) await pipe.DisposeAsync();
            }
        }
    }

    private static async Task HandleConnectionAsync(
        NamedPipeServerStream pipe,
        Func<byte, Task<string?>> command,
        Func<string[], Task>? imageRequest,
        CancellationToken token)
    {
        await using (pipe)
        {
            try
            {
                using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                readTimeout.CancelAfter(TimeSpan.FromSeconds(5));
                var buffer = new byte[1];
                if (await pipe.ReadAsync(buffer, readTimeout.Token) != 1) return;
                if (buffer[0] == 4)
                {
                    var lengthBytes = new byte[4];
                    await pipe.ReadExactlyAsync(lengthBytes, readTimeout.Token);
                    var length = BitConverter.ToInt32(lengthBytes);
                    if (length is <= 0 or > 1024 * 1024) return;
                    var payload = new byte[length];
                    await pipe.ReadExactlyAsync(payload, readTimeout.Token);
                    var args = JsonSerializer.Deserialize<string[]>(payload);
                    if (args is not null && ExplorerImageRequest.TryParse(args, out _) && imageRequest is not null)
                        await imageRequest(args);
                    return;
                }
                if (await command(buffer[0]) is { } response)
                {
                    await using var writer = new StreamWriter(pipe, leaveOpen: true) { AutoFlush = true };
                    await writer.WriteLineAsync(response.AsMemory(), token);
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (JsonException) { }
            catch (Exception error)
            {
                Platform.AppLog.Write("SingleInstance connection error: " + error);
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _stop.Cancel();
        _stop.Dispose();
        _lock?.Dispose();
    }
}
