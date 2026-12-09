namespace Tbox.Core;

public sealed record NewFolderPlan(
    string ParentDirectory,
    string TargetFolderPath,
    IReadOnlyList<string> SourcePaths);

public sealed record NewFolderExecutionResult(
    string TargetFolderPath,
    int MovedCount,
    IReadOnlyList<string> FailedPaths,
    string? ErrorMessage);

public static class NewFolderWithSelectionPolicy
{
    public const string DefaultFolderBaseName = "新建文件夹";

    public static string FormatMenuTitle(int itemCount) =>
        itemCount > 1
            ? $"用所选项目新建文件夹 ({itemCount} 个项目)"
            : "用所选项目新建文件夹";

    public static NewFolderPlan? Plan(
        IReadOnlyList<string> selectedPaths,
        Func<string, bool> directoryExists,
        Func<string, bool> fileExists,
        string baseName = DefaultFolderBaseName,
        StringComparer? pathComparer = null)
    {
        if (selectedPaths is null || selectedPaths.Count == 0) return null;
        if (string.IsNullOrWhiteSpace(baseName)) baseName = DefaultFolderBaseName;
        pathComparer ??= OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        var seen = new HashSet<string>(pathComparer);
        var normalized = new List<string>(selectedPaths.Count);
        string? commonParent = null;

        foreach (var raw in selectedPaths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var path = TrimTrailingSeparators(raw.Trim());
            if (!seen.Add(path)) continue;
            if (!fileExists(path) && !directoryExists(path)) return null;

            var parent = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(parent)) return null;

            if (commonParent is null)
            {
                commonParent = parent;
            }
            else if (!pathComparer.Equals(commonParent, parent))
            {
                return null;
            }

            normalized.Add(path);
        }

        if (normalized.Count == 0 || commonParent is null) return null;

        var target = FindAvailableFolderPath(commonParent, baseName, directoryExists, fileExists);
        return target is null ? null : new NewFolderPlan(commonParent, target, normalized);
    }

    public static NewFolderExecutionResult Execute(NewFolderPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        Directory.CreateDirectory(plan.TargetFolderPath);
        var movedCount = 0;
        var failed = new List<string>();
        string? firstError = null;

        foreach (var source in plan.SourcePaths)
        {
            var name = Path.GetFileName(source);
            if (string.IsNullOrEmpty(name))
            {
                failed.Add(source);
                firstError ??= "无法解析项目名称。";
                continue;
            }

            var destination = Path.Combine(plan.TargetFolderPath, name);
            try
            {
                if (Directory.Exists(source))
                {
                    Directory.Move(source, destination);
                    movedCount++;
                }
                else if (File.Exists(source))
                {
                    File.Move(source, destination);
                    movedCount++;
                }
                else
                {
                    failed.Add(source);
                    firstError ??= $"找不到项目：{name}";
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                failed.Add(source);
                firstError ??= exception.Message;
            }
        }

        if (movedCount == 0)
        {
            try
            {
                if (Directory.Exists(plan.TargetFolderPath) &&
                    !Directory.EnumerateFileSystemEntries(plan.TargetFolderPath).Any())
                {
                    Directory.Delete(plan.TargetFolderPath, recursive: false);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Best-effort cleanup of empty folder when no items could be moved.
            }
        }

        return new NewFolderExecutionResult(plan.TargetFolderPath, movedCount, failed, firstError);
    }

    private static string? FindAvailableFolderPath(
        string parentDirectory,
        string baseName,
        Func<string, bool> directoryExists,
        Func<string, bool> fileExists)
    {
        var firstCandidate = Path.Combine(parentDirectory, baseName);
        if (!directoryExists(firstCandidate) && !fileExists(firstCandidate))
            return firstCandidate;

        for (var index = 2; index <= 10000; index++)
        {
            var candidate = Path.Combine(parentDirectory, $"{baseName} ({index})");
            if (!directoryExists(candidate) && !fileExists(candidate))
                return candidate;
        }

        return null;
    }

    private static string TrimTrailingSeparators(string path)
    {
        var root = Path.GetPathRoot(path);
        if (!string.IsNullOrEmpty(root) && path.Length <= root.Length)
            return path;
        return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
