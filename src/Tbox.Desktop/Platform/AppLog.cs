using System.Text;

namespace Tbox.Desktop.Platform;

internal static class AppLog
{
    private const long MaximumLogBytes = 2 * 1024 * 1024;
    private static readonly object Sync = new();
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Tbox",
        "tbox.log");
    private static readonly string PreviousLogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Tbox",
        "tbox.previous.log");
    private static bool _directoryCreated;
    private static long _currentBytes = -1;

    internal static void Write(string message)
    {
        try
        {
            var line = $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}";
            var byteCount = Encoding.UTF8.GetByteCount(line);
            lock (Sync)
            {
                if (!_directoryCreated)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                    _directoryCreated = true;
                }
                if (_currentBytes < 0)
                    _currentBytes = File.Exists(LogPath) ? new FileInfo(LogPath).Length : 0;
                if (_currentBytes >= MaximumLogBytes)
                {
                    File.Move(LogPath, PreviousLogPath, overwrite: true);
                    _currentBytes = 0;
                }
                File.AppendAllText(LogPath, line);
                _currentBytes += byteCount;
            }
        }
        catch
        {
            _currentBytes = -1;
            // Diagnostics must never break the utility.
        }
    }
}
