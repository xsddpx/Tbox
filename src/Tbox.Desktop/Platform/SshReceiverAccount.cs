using Tbox.Desktop.Platform.MacOS.Ssh;
using Tbox.Desktop.Platform.Windows.Ssh;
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
