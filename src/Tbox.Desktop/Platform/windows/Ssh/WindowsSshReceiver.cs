using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Tbox.Desktop.Platform.Windows.Ssh;

[SupportedOSPlatform("windows")]
internal static class WindowsSshReceiver
{
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int infoClass,
        out int data, int length, out int returned);

    public static SshReceiverAccount? Current()
    {
        const int tokenElevation = 20;
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User is not { } sid || identity.IsSystem || identity.IsAnonymous || identity.IsGuest ||
            !GetTokenInformation(identity.AccessToken, tokenElevation, out var elevated, sizeof(int), out var size) ||
            size != sizeof(int) || elevated != 0 ||
            new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return null;
        return new(sid.Value, Environment.UserName, "Windows", RunAsync);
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
        var helper = Path.Combine(AppContext.BaseDirectory, "Tbox.SshNetwork.exe");
        var header = JsonSerializer.Serialize(new { Account = account, user.Login, PublicKey = publicKey, HostKeyPath = hostKeyPath });
        if (Encoding.UTF8.GetByteCount(header) > 8190) throw new InvalidDataException();
        var info = new ProcessStartInfo(helper)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false),
            ArgumentList = { "--receive" }
        };
        using var process = Process.Start(info) ?? throw new IOException();
        try
        {
            await process.StandardInput.WriteLineAsync(header.AsMemory(), token);
            await process.StandardInput.FlushAsync(token);
            await SshReceiverProcess.BridgeAsync(process, transport, token);
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
        }
    }
}
