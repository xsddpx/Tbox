using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace Tbox.Desktop.Platform;

[SupportedOSPlatform("windows")]
internal static class WindowsSshReceiver
{
    public static SshReceiverAccount? Current()
    {
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is not { } sid || identity.IsSystem || identity.IsAnonymous || identity.IsGuest ||
            sid.IsWellKnown(WellKnownSidType.LocalServiceSid) || sid.IsWellKnown(WellKnownSidType.NetworkServiceSid) ||
            SshReceiverAccount.WindowsLogin(Environment.UserName) is not { } login) return null;
        return new(sid.Value, login, "Windows", RunAsync);
    }

    private static Process Start(string mode) =>
        Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Tbox.SshNetwork.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false),
            ArgumentList = { mode }
        }) ?? throw new IOException();

    private static void Stop(Process process)
    {
        if (process.HasExited) return;
        try { process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) when (process.HasExited) { }
    }

    // Check the actual receiver process once, before advertising access. Every
    // subsequent session independently checks its own identity and permissions.
    internal static async Task<bool> CanReceiveAsync(SshReceiverAccount user, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var stop = timeout.Token;
        try
        {
            stop.ThrowIfCancellationRequested();
            using var process = Start("--check-receive");
            try
            {
                var header = JsonSerializer.Serialize(new { Account = user.Id, user.Login });
                await process.StandardInput.WriteLineAsync(header.AsMemory(), stop).ConfigureAwait(false);
                process.StandardInput.Close();
                var output = process.StandardOutput.ReadToEndAsync(stop);
                var errors = process.StandardError.BaseStream.CopyToAsync(Stream.Null, stop);
                await Task.WhenAll(process.WaitForExitAsync(stop), output, errors).WaitAsync(stop).ConfigureAwait(false);
                return process.ExitCode == 0 && (await output.ConfigureAwait(false)) is "OK\n" or "OK\r\n";
            }
            finally { Stop(process); }
        }
        catch (Exception error) when (error is OperationCanceledException or IOException or
            UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            token.ThrowIfCancellationRequested();
            return false;
        }
    }

    // The helper receives one SSH transport on inherited pipes. Neither the
    // grant nor the key path goes into the command line or the environment.
    private static async Task RunAsync(Stream transport, string account, string publicKey, string hostKeyPath,
        CancellationToken token)
    {
        await using var owned = transport;
        token.ThrowIfCancellationRequested();
        if (Current() is not { } user || user.Id != account || !SshReceiverAccount.ValidName(user.Login) ||
            !Path.IsPathFullyQualified(hostKeyPath) || new FileInfo(hostKeyPath) is not { Exists: true, LinkTarget: null })
            throw new UnauthorizedAccessException();
        var header = JsonSerializer.Serialize(new { Account = account, user.Login, PublicKey = publicKey, HostKeyPath = hostKeyPath });
        if (Encoding.UTF8.GetByteCount(header) > 8190) throw new InvalidDataException();
        using var process = Start("--receive");
        try
        {
            await process.StandardInput.WriteLineAsync(header.AsMemory(), token);
            await process.StandardInput.FlushAsync(token);
            await SshReceiverProcess.BridgeAsync(process, transport, token);
        }
        finally { Stop(process); }
    }
}
