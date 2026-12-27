using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using Tbox.Desktop.Platform.MacOS.Ssh;
using Xunit;

namespace Tbox.Desktop.Tests;

[SupportedOSPlatform("macos")]
public sealed class SshMacReceiverTests
{
    private sealed class MacFactAttribute : FactAttribute
    {
        public MacFactAttribute()
        {
            if (!OperatingSystem.IsMacOS()) Skip = "Requires macOS OpenSSH.";
        }
    }

    [MacFact]
    public async Task RejectsAccountSubstitutionAndMultipleKeysBeforeSendingABanner()
    {
        using var fixture = new Fixture();
        using var stream = new MemoryStream();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            MacSshReceiver.RunAsync(stream, "0", fixture.ClientKey, fixture.Host, CancellationToken.None));
        Assert.Empty(stream.ToArray());
        Assert.False(stream.CanRead);
        foreach (var malformed in new[]
        {
            "ssh-ed25519 invalid", "ssh-ed25519 " + new string('A', 68),
            "cert-authority " + fixture.ClientKey, fixture.ClientKey + "\n" + fixture.ClientKey
        })
        {
            using var channel = new MemoryStream();
            await Assert.ThrowsAsync<ArgumentException>(() =>
                MacSshReceiver.RunAsync(channel, MacSshReceiver.CurrentAccountId, malformed, fixture.Host, CancellationToken.None));
            Assert.Empty(channel.ToArray());
        }
    }

    [MacFact]
    public async Task RejectsSymlinkAndOverlyAccessibleHostIdentity()
    {
        using var fixture = new Fixture();
        var link = File.CreateSymbolicLink(fixture.Host + ".link", fixture.Host);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => MacSshReceiver.RunAsync(new MemoryStream(),
            MacSshReceiver.CurrentAccountId, fixture.ClientKey, link.FullName, CancellationToken.None));
        File.SetUnixFileMode(fixture.Host, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => MacSshReceiver.RunAsync(new MemoryStream(),
            MacSshReceiver.CurrentAccountId, fixture.ClientKey, fixture.Host, CancellationToken.None));
    }

    [MacFact]
    [Trait("Category", "Loopback")]
    public async Task OpenSshAuthenticatesOnlyTheGrantedKeyAndCurrentUser()
    {
        using var fixture = new Fixture();
        foreach (var (identity, account, allowed) in new[]
        {
            ("client", MacSshReceiver.CurrentUserName, true),
            ("other", MacSshReceiver.CurrentUserName, false),
            ("client", "root", false)
        })
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var listener = Listen();
            using var client = fixture.StartClient(Port(listener), identity, account, "/usr/bin/printf tbox-ok");
            using var kill = timeout.Token.Register(() => { if (!client.HasExited) client.Kill(); });
            client.StandardInput.Close();
            using var incoming = await listener.AcceptTcpClientAsync(timeout.Token);
            listener.Stop();
            var run = fixture.Receive(incoming, timeout.Token);
            await client.WaitForExitAsync(timeout.Token);
            var output = await client.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = await client.StandardError.ReadToEndAsync(timeout.Token);
            if (allowed)
            {
                Assert.True(client.ExitCode == 0, errors);
                Assert.Equal("tbox-ok", output);
                await run;
            }
            else
            {
                Assert.NotEqual(0, client.ExitCode);
                Assert.Empty(output);
                Assert.Contains("Permission denied (publickey)", errors);
                try { await run; } catch (IOException) { }
            }
        }
    }

    [MacFact]
    [Trait("Category", "Loopback")]
    public async Task GrantCancellationDisconnectsAnActiveLoopbackForward()
    {
        using var fixture = new Fixture();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var grant = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        using var listener = Listen();
        using var destination = Listen();
        using var client = fixture.StartClient(Port(listener), "client", MacSshReceiver.CurrentUserName,
            "-W", $"127.0.0.1:{Port(destination)}");
        using var kill = timeout.Token.Register(() => { if (!client.HasExited) client.Kill(); });
        using var incoming = await listener.AcceptTcpClientAsync(timeout.Token);
        listener.Stop();
        var run = fixture.Receive(incoming, grant.Token);
        var forward = destination.AcceptTcpClientAsync(timeout.Token).AsTask();
        var exited = client.WaitForExitAsync(timeout.Token);
        if (await Task.WhenAny(forward, exited, run) != forward)
        {
            if (run.IsCompleted) await run;
            Assert.Fail(await client.StandardError.ReadToEndAsync(timeout.Token));
        }
        using var forwarded = await forward;
        destination.Stop();
        var marker = "tbox-forward"u8.ToArray();
        await client.StandardInput.BaseStream.WriteAsync(marker, timeout.Token);
        var received = new byte[marker.Length];
        await forwarded.GetStream().ReadExactlyAsync(received, timeout.Token);
        Assert.Equal(marker, received);
        grant.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        await client.WaitForExitAsync(timeout.Token);
        Assert.Equal(0, await forwarded.GetStream().ReadAsync(received, timeout.Token));
    }

    private static TcpListener Listen()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(1);
        return listener;
    }

    private static int Port(TcpListener listener) => ((IPEndPoint)listener.LocalEndpoint).Port;

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("tbox-ssh-test-");
        public string Host => Path.Combine(folder.FullName, "host");
        public string ClientKey => File.ReadAllText(Path.Combine(folder.FullName, "client.pub")).TrimEnd();

        public Fixture()
        {
            foreach (var name in new[] { "client", "other", "host" })
            {
                using var keygen = Process.Start(new ProcessStartInfo("/usr/bin/ssh-keygen")
                {
                    UseShellExecute = false,
                    ArgumentList = { "-q", "-t", "ed25519", "-N", "", "-C", "tbox-test", "-f", Path.Combine(folder.FullName, name) }
                })!;
                Assert.True(keygen.WaitForExit(5000));
                Assert.Equal(0, keygen.ExitCode);
            }
            File.WriteAllText(Path.Combine(folder.FullName, "known"), "test-host " + File.ReadAllText(Host + ".pub"));
        }

        public Task Receive(TcpClient incoming, CancellationToken token) =>
            MacSshReceiver.RunAsync(incoming.GetStream(), MacSshReceiver.CurrentAccountId, ClientKey, Host, token);

        public Process StartClient(int port, string identity, string account, params string[] arguments)
        {
            var start = new ProcessStartInfo("/usr/bin/ssh")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                ArgumentList =
                {
                    "-F", "/dev/null", "-T", "-o", "StrictHostKeyChecking=yes", "-o", "IdentitiesOnly=yes",
                    "-o", "BatchMode=yes", "-o", "IdentityAgent=none", "-o", "HostKeyAlias=test-host",
                    "-o", "GlobalKnownHostsFile=/dev/null", "-o", $"UserKnownHostsFile={Path.Combine(folder.FullName, "known")}",
                    "-i", Path.Combine(folder.FullName, identity), "-p", port.ToString(), "-l", account
                }
            };
            if (arguments[0] != "-W") start.ArgumentList.Add("127.0.0.1");
            foreach (var arg in arguments) start.ArgumentList.Add(arg);
            if (arguments[0] == "-W") start.ArgumentList.Add("127.0.0.1");
            return Process.Start(start)!;
        }

        public void Dispose() => folder.Delete(recursive: true);
    }
}
