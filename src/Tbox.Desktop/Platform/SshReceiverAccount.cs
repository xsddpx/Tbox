using Tbox.Desktop.Platform.MacOS.Ssh;
using Tbox.Desktop.Ssh;

namespace Tbox.Desktop.Platform;

internal sealed record SshReceiverAccount(string Id, string Login, string Platform, SshReceiver Run)
{
    // Match the control service's account grammar before publishing a receiver.
    internal static bool ValidName(string text) => text.Length is > 0 and <= 64 &&
        (char.IsAsciiLetterOrDigit(text[0]) || text[0] == '_') &&
        text.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.') && text != "0" &&
        !text.Equals("root", StringComparison.OrdinalIgnoreCase) &&
        !text.Equals("administrator", StringComparison.OrdinalIgnoreCase);

    // A Windows display name can contain spaces or non-ASCII characters.
    // The protocol name is scoped to this one endpoint. The grant still binds the full SID.
    internal static string? WindowsLogin(string name) =>
        string.IsNullOrWhiteSpace(name) || name == "0" ||
        name.Equals("root", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("administrator", StringComparison.OrdinalIgnoreCase)
            ? null : ValidName(name) ? name : "tbox-user";

    internal static async Task<SshReceiverAccount?> ResolveAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var user = Current();
        if (user != null && OperatingSystem.IsWindows() &&
            !await WindowsSshReceiver.CanReceiveAsync(user, token)) return null;
        return user;
    }

    internal static SshReceiverAccount? Current()
    {
        try
        {
            SshReceiverAccount? user = OperatingSystem.IsMacOS()
                ? new(MacSshReceiver.CurrentAccountId, MacSshReceiver.CurrentUserName, "macOS", MacSshReceiver.RunAsync)
                : OperatingSystem.IsWindows() ? WindowsSshReceiver.Current() : null;
            return user != null && ValidName(user.Id) && ValidName(user.Login) ? user : null;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException
            or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }
}
