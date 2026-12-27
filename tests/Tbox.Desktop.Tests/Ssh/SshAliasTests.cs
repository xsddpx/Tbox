using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Tbox.Desktop.Platform;
using Tbox.Desktop.Platform.MacOS.Ssh;
using Tbox.Desktop.Ssh;
using Xunit;

namespace Tbox.Desktop.Tests.Ssh;

public class SshAliasTests
{
    [Fact]
    [Trait("Category", "Loopback")]
    public async Task GeneratedAliasAndDeviceKeysAuthenticateAndWriteOnlyTheTemporaryWorkspace()
    {
        if (!OperatingSystem.IsMacOS()) return;
        var root = Directory.CreateTempSubdirectory("tbox-alias-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var ct = timeout.Token;
            var ssh = new SshOpenSsh(root.FullName, root.FullName);
            var clientKey = await ssh.GenerateAsync(false, ct);
            var hostKey = await ssh.GenerateAsync(true, ct);
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start(1);
            var mac = new SshDevice(Guid.NewGuid(), "5", false, "macOS", "home-mac", "Home", true, "100.64.1.2",
                MacSshReceiver.CurrentUserName, hostKey, null);
            ssh.Update([(mac, ((IPEndPoint)listener.LocalEndpoint).Port)]);
            var target = Path.Combine(root.FullName, "workspace.txt");
            await File.WriteAllTextAsync(target, "before", ct);
            var config = Path.Combine(root.FullName, ".ssh", "tbox-hosts.conf");
            var path = target.Replace("'", "'\\''");
            using var client = Process.Start(new ProcessStartInfo("/usr/bin/ssh")
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                RedirectStandardError = true,
                ArgumentList = { "-F", config, "-T", "home-mac",
                    $"/bin/cat '{path}' && /usr/bin/printf after > '{path}'" }
            })!;
            using var stop = ct.Register(() => { if (!client.HasExited) client.Kill(); });
            var accepted = listener.AcceptTcpClientAsync(ct).AsTask();
            var exited = client.WaitForExitAsync(ct);
            var errors = client.StandardError.ReadToEndAsync(ct);
            if (await Task.WhenAny(accepted, exited) != accepted)
                Assert.Fail(await errors);
            using var incoming = await accepted;
            listener.Stop();
            var run = MacSshReceiver.RunAsync(incoming.GetStream(), MacSshReceiver.CurrentAccountId, clientKey, ssh.HostPath, ct);
            await exited;
            Assert.True(client.ExitCode == 0, await errors);
            await run;
            Assert.Equal("before", await client.StandardOutput.ReadToEndAsync(ct));
            Assert.Equal("after", await File.ReadAllTextAsync(target, ct));
            ssh.Update([]);
        }
        finally { root.Delete(true); }
    }
}
