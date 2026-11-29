using Tbox.Desktop.Platform;

namespace Tbox.Desktop.Updates;

// Update downloads and macOS update stages outlive the process that created them: a download that is
// installed, abandoned or superseded leaves its folder behind, and every macOS install keeps a rollback
// copy of the previous bundle. Startup prunes both so repeated updates do not accumulate on disk.
internal static class UpdateCache
{
    internal const int DownloadRetentionHours = 24;

    // Removes download folders that no live update still needs; a download in progress is younger than
    // the retention window, and the installer stage lives outside this directory.
    internal static void CleanupDownloads(string root, DateTime? now = null)
    {
        if (!Directory.Exists(root)) return;
        var expiredBefore = (now ?? DateTime.UtcNow).AddHours(-DownloadRetentionHours);
        foreach (var directory in new DirectoryInfo(root).EnumerateDirectories())
        {
            try
            {
                if (directory.LastWriteTimeUtc < expiredBefore) directory.Delete(recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                AppLog.Write("Update download cleanup failed: " + error.GetType().Name);
            }
        }
    }

    // macOS installs stage the new bundle next to the app and keep the previous one inside that stage.
    // The newest stage is retained as the rollback copy; older stages cannot be rolled back to anyway.
    internal static void CleanupMacStages(string appPath, string? parent = null, int keep = 1)
    {
        parent ??= Path.GetDirectoryName(Path.GetFullPath(appPath));
        if (parent is null || !Directory.Exists(parent)) return;
        DirectoryInfo[] stages;
        try { stages = new DirectoryInfo(parent).EnumerateDirectories(".tbox-update-*").ToArray(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("Update stage scan failed: " + error.GetType().Name);
            return;
        }
        foreach (var stage in stages.OrderByDescending(stage => stage.LastWriteTimeUtc).Skip(Math.Max(0, keep)))
        {
            try { stage.Delete(recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                AppLog.Write("Update stage cleanup failed: " + error.GetType().Name);
            }
        }
    }
}
