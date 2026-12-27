using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using Tbox.Desktop.Views;

namespace Tbox.Desktop.Ssh;

internal sealed record SshProfile(Guid OwnerId, string Username, bool GitHubLinked, bool GoogleLinked);
internal sealed record SshTicket(string Control, string AuthKey)
{
    public override string ToString() => nameof(SshTicket);
}
internal sealed record SshEnrollment(Guid DeviceId, string NodeId, string Token)
{
    public override string ToString() => nameof(SshEnrollment);
}
internal sealed record SshDevice(Guid DeviceId, string NodeId, bool IsLocal, string Platform, string Alias,
    string Name, bool Online, string? Address, string? LoginName, string? HostKey, string? LastSeen);
internal sealed record SshDirectory(long Revision, SshDevice[] Devices, SshProfile Profile, bool ChannelHistory = false);
internal sealed record Removal(bool CleanupPending);
internal sealed class SshEnrollmentPendingException : Exception;
internal sealed class SshDeniedException : Exception;
internal sealed class SshMessageException(string safeText, bool invalidSettings = false) : Exception(safeText)
{
    public bool InvalidSettings { get; } = invalidSettings;
}

internal sealed class SshApi : IDisposable
{
    private readonly Uri _origin;
    private readonly HttpClient _http;
    private readonly CancellationToken _stop;
    internal SshApi(Uri origin, CancellationToken stop, HttpMessageHandler? handler = null)
    {
        if (origin.Scheme != Uri.UriSchemeHttps || origin.AbsoluteUri != origin.GetLeftPart(UriPartial.Authority) + "/" ||
            origin.UserInfo != "") throw new ArgumentException("SSH 登录服务需要 HTTPS 地址。");
        _origin = origin;
        _stop = stop;
        _http = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = origin, Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 1024 * 1024
        };
        _http.DefaultRequestHeaders.Add("Origin", origin.GetLeftPart(UriPartial.Authority));
    }

    public async Task<SshProfile> SignInAsync(SshPageRequest request)
    {
        if (request.Provider == "Tbox")
        {
            if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrEmpty(request.Password))
                throw new SshMessageException("请输入账号和密码。");
            await SendAsync("api/auth/sign-in/username", new { request.Username, request.Password });
        }
        else if (request.Provider is "GitHub" or "Google")
        {
            var (code, verifier) = await AuthorizeAsync(request.Provider.ToLowerInvariant());
            await SendAsync("desktop/exchange", new { code, verifier });
        }
        else throw new SshMessageException("请选择登录方式。");
        return await PostAsync<SshProfile>("device/profile", new { });
    }

    public void OpenAccount() => OpenBrowser(new Uri(_origin, "/login"));
    private static void OpenBrowser(Uri uri) => Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private async Task<(string Code, string Verifier)> AuthorizeAsync(string provider)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(4);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var verifier = Encode(RandomNumberGenerator.GetBytes(32));
        var state = Encode(RandomNumberGenerator.GetBytes(32));
        var challenge = Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(_stop);
        timer.CancelAfter(TimeSpan.FromMinutes(5));
        var start = new Uri(_origin, $"desktop/start?provider={provider}&challenge={challenge}&port={port}&state={state}");
        // GET is read-only. Do not leave the desktop waiting on a callback
        // when the owner has not configured this provider on the server.
        using (var available = await _http.GetAsync(start, timer.Token))
        {
            if (available.StatusCode == HttpStatusCode.BadRequest)
                throw new SshMessageException("服务端尚未配置该登录方式，请使用 Tbox 账号登录。");
            available.EnsureSuccessStatusCode();
        }
        OpenBrowser(start);
        while (true)
        {
            using var client = await listener.AcceptTcpClientAsync(timer.Token);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(timer.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                var stream = client.GetStream();
                var buffer = new byte[8192];
                int n = 0;
                while (n < buffer.Length && buffer.AsSpan(0, n).IndexOf("\r\n\r\n"u8) < 0)
                {
                    int size = await stream.ReadAsync(buffer.AsMemory(n), timeout.Token);
                    if (size == 0) break;
                    n += size;
                }
                var code = ParseCallback(Encoding.ASCII.GetString(buffer, 0, n), port, state);
                if (code is null) continue;
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nCache-Control: no-store\r\nConnection: close\r\n\r\nReturn to Tbox to finish signing in."u8.ToArray(), timeout.Token);
                return (code, verifier);
            }
            catch (OperationCanceledException) when (!timer.IsCancellationRequested) { }
            catch (IOException) { }
        }
    }

    internal static string? ParseCallback(string header, int port, string state)
    {
        var lines = header.Split("\r\n");
        if (lines.Length < 4 || !lines[0].StartsWith("GET /tbox-callback?", StringComparison.Ordinal) ||
            !lines[0].EndsWith(" HTTP/1.1", StringComparison.Ordinal) ||
            !lines.Contains($"Host: 127.0.0.1:{port}", StringComparer.OrdinalIgnoreCase)) return null;
        var args = HttpUtility.ParseQueryString(lines[0]["GET /tbox-callback?".Length..^9]);
        return args["state"] == state && args["code"] is { Length: 43 } code &&
            code.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? code : null;
    }

    // A successful finish consumes the one-use login. Keep only the device
    // grant. If secure local storage fails, revoke the new device immediately.
    internal async Task RegisterAsync(object registration, Action<SshEnrollment> persist)
    {
        try
        {
            var device = await FinishAsync(registration);
            try { persist(device); }
            catch
            {
                try { await SendAsync("device/logout", new { }, device.Token); }
                catch (Exception)
                {
                    throw new SshMessageException("保存设备授权失败，未能确认撤销。请从其他电脑检查并移除本次登记。");
                }
                throw;
            }
        }
        finally
        {
            try { await SendAsync("api/auth/sign-out", new { }); }
            catch (Exception) { /* The one-use enrollment cannot be repeated. */ }
        }
    }

    internal async Task<SshEnrollment> FinishAsync(object registration)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { return await PostAsync<SshEnrollment>("device/finish", registration); }
            catch (SshEnrollmentPendingException) when (attempt < 10)
            {
                await Task.Delay(500, _stop);
            }
        }
    }

    internal async Task<T> PostAsync<T>(string route, object body, string? token = null) =>
        JsonSerializer.Deserialize<T>(await SendAsync(route, body, token), JsonSerializerOptions.Web) ?? throw new JsonException();

    internal async Task<string> SendAsync(string route, object body, string? token = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = JsonContent.Create(body) };
        if (token != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await _http.SendAsync(request, _stop);
        var json = await response.Content.ReadAsStringAsync(_stop);
        switch (response.StatusCode)
        {
            case HttpStatusCode.OK: return json;
            case HttpStatusCode.Forbidden when token != null && json == "{\"denied\":true}": throw new SshDeniedException();
            case HttpStatusCode.Conflict when route == "device/finish" && json == "{\"pending\":true}":
                throw new SshEnrollmentPendingException();
            case HttpStatusCode.Conflict: throw new SshMessageException("设备信息已变化或别名已占用，请刷新后重试。");
            case HttpStatusCode.TooManyRequests: throw new SshMessageException("登录过于频繁，请稍后重试。");
            case HttpStatusCode.Unauthorized: throw new SshMessageException("账号或密码不正确，或登录已过期。");
            case HttpStatusCode.BadRequest: throw new SshMessageException("登录或设备设置无效，请检查后重试。", route == "device/settings");
            default: throw new HttpRequestException();
        }
    }

    public void Dispose() => _http.Dispose();
}
