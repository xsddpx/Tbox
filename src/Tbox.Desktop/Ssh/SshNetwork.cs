using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Tbox.Desktop.Ssh;

internal interface ISshTransport
{
    (string Path, int Latency)? Route(string id) => null;
    Func<string, Stream, Task>? Incoming { get; set; }
    Task ReceiveAsync(bool enabled);
    Task<NetworkStream> DialAsync(SshDevice target, CancellationToken ct);
}

// The helper is confined to its own tailnet. This private bridge accepts only
// a per-process proof and a matched dial ticket or a WhoIs-verified peer.
internal sealed class SshNetwork : ISshTransport, IDisposable
{
    private sealed record Dial(string Node, TaskCompletionSource<NetworkStream> Result);
    private readonly ConcurrentDictionary<string, Dial> _pending = new();
    private readonly Dictionary<string, (string Path, int Latency, long At)> _routes = [];
    public (string Path, int Latency)? Route(string id) =>
        _routes.TryGetValue(id, out var route) && Environment.TickCount64 - route.At < 22000 ?
            (route.Path, route.Latency) : null;
    private readonly TcpListener _bridge = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly string _proof = Nonce();
    private readonly Process _helper = new();
    private readonly SemaphoreSlim _writer = new(1, 1);
    private static string Nonce() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    public Func<string, Stream, Task>? Incoming { get; set; }
    public bool Running { get; private set; }
    public string NodeId { get; private set; } = "";

    public async Task StartAsync(string dir, string hostname, string control, string authKey)
    {
        if (!Uri.TryCreate(control, UriKind.Absolute, out var url) || url.Scheme != "https" ||
            url.UserInfo != "" || url.GetLeftPart(UriPartial.Authority) != control)
            throw new SshMessageException("组网服务地址不受信任。");
        _bridge.Start(32);
        var exe = OperatingSystem.IsWindows() ? "Tbox.SshNetwork.exe" : "Tbox.SshNetwork";
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, exe))
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var setting in info.Environment.Keys.Where(k => k.StartsWith("TS_", StringComparison.OrdinalIgnoreCase)).ToArray())
            info.Environment.Remove(setting);
        _helper.StartInfo = info;
        _helper.Start();
        await WriteAsync(new { dir, hostname, control, authKey, proof = _proof, port = ((IPEndPoint)_bridge.LocalEndpoint).Port });
        var msg = await _helper.StandardOutput.ReadLineAsync(_stop.Token).AsTask().WaitAsync(TimeSpan.FromSeconds(50));
        if (msg == null) throw new SshMessageException("组网未完成，请检查自建服务。");
        using var ready = JsonDocument.Parse(msg);
        if (ready.RootElement.GetProperty("event").GetString() != "ready" ||
            ready.RootElement.GetProperty("node").GetString() is not { Length: > 0 } node) throw new InvalidDataException();
        NodeId = node;
        Running = true;
        _ = AcceptAsync();
        _ = ReadAsync();
    }

    private async Task WriteAsync(object body)
    {
        await _writer.WaitAsync(_stop.Token);
        try
        {
            await _helper.StandardInput.WriteLineAsync(JsonSerializer.Serialize(body));
            await _helper.StandardInput.FlushAsync();
        }
        finally { _writer.Release(); }
    }
    public Task ReceiveAsync(bool enabled) => WriteAsync(new { command = "receive", enabled });

    public async Task<NetworkStream> DialAsync(SshDevice target, CancellationToken ct)
    {
        if (!Running || !target.Online || target.Address == null) throw new IOException();
        var id = Nonce();
        var dial = new Dial(target.NodeId, new(TaskCreationOptions.RunContinuationsAsynchronously));
        _pending[id] = dial;
        try
        {
            await WriteAsync(new { command = "dial", id, node = target.NodeId, address = target.Address });
            return await dial.Result.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
        }
        catch
        {
            if (!dial.Result.TrySetCanceled() && dial.Result.Task.IsCompletedSuccessfully) dial.Result.Task.Result.Dispose();
            throw;
        }
        finally { _pending.TryRemove(id, out _); }
    }

    private async Task ReadAsync()
    {
        try
        {
            while (await _helper.StandardOutput.ReadLineAsync(_stop.Token) is { } msg)
            {
                using var doc = JsonDocument.Parse(msg);
                var item = doc.RootElement;
                if (item.GetProperty("event").GetString() == "route" && item.GetProperty("node").GetString() is { } node &&
                    item.GetProperty("route").GetString() is "direct" or "relay")
                {
                    _routes[node] = (item.GetProperty("route").GetString() == "direct" ? "直连" : "中继",
                        item.GetProperty("latency").GetInt32(), Environment.TickCount64);
                }
                if (doc.RootElement.GetProperty("event").GetString() == "failed" &&
                    doc.RootElement.GetProperty("id").GetString() is { } id &&
                    _pending.TryRemove(id, out var dial)) dial.Result.TrySetException(new IOException());
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or JsonException) { }
        finally
        {
            Running = false;
            foreach (var dial in _pending.Values) dial.Result.TrySetCanceled();
        }
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var socket = await _bridge.AcceptSocketAsync(_stop.Token);
                _ = HandleAsync(new NetworkStream(socket, ownsSocket: true));
            }
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ObjectDisposedException) { }
    }
    private async Task HandleAsync(NetworkStream stream)
    {
        bool retained = false;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            limit.CancelAfter(TimeSpan.FromSeconds(3));
            // Do not consume bytes from the SSH banner after the first newline.
            var header = new byte[160];
            for (int i = 0; i < header.Length; i++)
            {
                await stream.ReadExactlyAsync(header.AsMemory(i, 1), limit.Token);
                if (header[i] != '\n') continue;
                if (Encoding.ASCII.GetString(header, 0, i).Split(' ') is not [var proof, var id, var node] ||
                    !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(proof), Encoding.ASCII.GetBytes(_proof))) return;
                if (id == "incoming" && Incoming is { } handler) await handler(node, stream);
                else if (_pending.TryRemove(id, out var dial) && dial.Node == node)
                    retained = dial.Result.TrySetResult(stream);
                return;
            }
        }
        catch (Exception) { /* Each rejected or interrupted connection owns just this socket. */ }
        finally { if (!retained) stream.Dispose(); }
    }
    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        Running = false;
        _stop.Cancel();
        _bridge.Stop();
        try
        {
            _helper.StandardInput.Close();
            if (!_helper.WaitForExit(750)) _helper.Kill();
        }
        catch (InvalidOperationException) { }
        finally { _helper.Dispose(); }
    }
}
