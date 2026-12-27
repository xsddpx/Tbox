using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Tbox.Desktop.Platform.MacOS.Ssh;

// One already authorized transport per process. OpenSSH verifies possession of
// that peer's key. No system service or user SSH configuration is involved.
[SupportedOSPlatform("macos")]
internal static class MacSshReceiver
{
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    [DllImport("libc")] private static extern uint getuid();
    [DllImport("libc")] private static extern uint geteuid();

    public static string CurrentAccountId
    {
        get
        {
            var id = geteuid();
            if (id == 0 || id != getuid())
                throw new UnauthorizedAccessException("仅支持当前非 root 用户接收 SSH 连接。");
            return id.ToString(CultureInfo.InvariantCulture);
        }
    }

    public static string CurrentUserName
    {
        get
        {
            _ = CurrentAccountId;
            var name = Environment.UserName;
            if (name is "" or "root" || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.')))
                throw new UnauthorizedAccessException("当前账户短名称无法用于 SSH。");
            return name;
        }
    }

    // The caller pins hostPrivateKeyPath to Tbox's own device identity and
    // cancels this task when the corresponding grant or receiver is revoked.
    public static async Task RunAsync(Stream transport, string systemAccountId, string authorizedPublicKey,
        string hostPrivateKeyPath, CancellationToken cancellationToken)
    {
        await using var owned = transport;
        cancellationToken.ThrowIfCancellationRequested();
        if (systemAccountId != CurrentAccountId)
            throw new UnauthorizedAccessException("接收账户与当前系统用户不一致。");
        if (!transport.CanRead || !transport.CanWrite)
            throw new ArgumentException("SSH 需要双向连接。", nameof(transport));
        var key = PublicKey(authorizedPublicKey);
        if (!Path.IsPathFullyQualified(hostPrivateKeyPath) ||
            new FileInfo(hostPrivateKeyPath) is not { Exists: true, LinkTarget: null, UnixFileMode: PrivateFile })
            throw new UnauthorizedAccessException("需要权限为 0600 的 Tbox 专用主机密钥。");

        var folder = Directory.CreateTempSubdirectory("tbox-sshd-");
        var keys = Path.Combine(folder.FullName, "keys");
        var receiver = Path.Combine(AppContext.BaseDirectory, "sshd");
        var session = Path.Combine(AppContext.BaseDirectory, "sshd-session");
        var auth = Path.Combine(AppContext.BaseDirectory, "sshd-auth");
        var config = Path.Combine(folder.FullName, "config");
        try
        {
            if (folder.UnixFileMode != (PrivateFile | UnixFileMode.UserExecute) ||
                (keys + session + auth).Any(c => char.IsControl(c) || c is '"' or '\\' or '%'))
                throw new UnauthorizedAccessException("无法创建独立的 SSH 临时目录。");

            if (new[] { receiver, session, auth }.Any(file =>
                    new FileInfo(file) is not { Exists: true, LinkTarget: null }))
                throw new IOException("安装包缺少 OpenSSH 接收组件。");

            await WritePrivateAsync(keys, $"restrict,pty,port-forwarding {key}\n", cancellationToken);
            await WritePrivateAsync(config, $"""
                SshdSessionPath "{session}"
                SshdAuthPath "{auth}"
                AuthorizedKeysFile "{keys}"
                AllowUsers {CurrentUserName}
                AuthenticationMethods publickey
                PubkeyAuthentication yes
                PubkeyAcceptedAlgorithms ssh-ed25519
                HostKeyAlgorithms ssh-ed25519
                PasswordAuthentication no
                KbdInteractiveAuthentication no
                PermitEmptyPasswords no
                PermitRootLogin no
                StrictModes yes
                AllowAgentForwarding no
                AllowStreamLocalForwarding no
                AllowTcpForwarding local
                PermitOpen 127.0.0.1:* localhost:* [::1]:*
                PermitListen none
                PermitTunnel no
                PermitUserRC no
                PermitUserEnvironment no
                X11Forwarding no
                UseDNS no
                LoginGraceTime 15
                LogLevel ERROR
                Subsystem sftp internal-sftp

                """, cancellationToken);

            var start = new ProcessStartInfo(receiver)
            {
                UseShellExecute = false,
                WorkingDirectory = "/",
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                ArgumentList = { "-i", "-e", "-f", config, "-h", hostPrivateKeyPath }
            };
            start.Environment.Clear();
            start.Environment["PATH"] = "/usr/bin:/bin:/usr/sbin:/sbin";
            cancellationToken.ThrowIfCancellationRequested();
            using var process = Process.Start(start) ?? throw new IOException("无法启动系统 OpenSSH。");
            await BridgeAsync(process, transport, cancellationToken);
        }
        finally
        {
            File.Delete(config);
            File.Delete(keys);
            folder.Delete();
        }
    }

    private static string PublicKey(string text)
    {
        // Never copy comments, options, or additional keys into the grant.
        var parts = text.Split(' ', 3);
        Span<byte> blob = stackalloc byte[51];
        if (text.Any(char.IsControl) || parts.Length < 2 || parts[0] != "ssh-ed25519" ||
            parts[1].Length != 68 || !Convert.TryFromBase64String(parts[1], blob, out var length) ||
            length != blob.Length || !blob.StartsWith("\0\0\0\u000bssh-ed25519\0\0\0\u0020"u8))
            throw new ArgumentException("需要单个 Ed25519 公钥。", nameof(text));
        return $"ssh-ed25519 {Convert.ToBase64String(blob)}";
    }

    private static async Task WritePrivateAsync(string path, string text, CancellationToken token)
    {
        await using var file = new FileStream(path, new FileStreamOptions
        {
            Access = FileAccess.Write,
            Mode = FileMode.CreateNew,
            UnixCreateMode = PrivateFile
        });
        await file.WriteAsync(System.Text.Encoding.UTF8.GetBytes(text), token);
    }

    // sshd -i may exit 255 even after a clean client disconnect and a
    // successful command. Detect failure before its banner. The SSH client
    // owns all authentication and command results after this point.
    private static async Task SendToClientAsync(Stream output, Stream transport, CancellationToken token)
    {
        var buffer = new byte[8192];
        var length = await output.ReadAsync(buffer, token);
        if (length == 0) throw new IOException("系统 OpenSSH 未能启动会话。");
        await transport.WriteAsync(buffer.AsMemory(0, length), token);
        await output.CopyToAsync(transport, token);
    }

    private static async Task BridgeAsync(Process process, Stream transport, CancellationToken token)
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
