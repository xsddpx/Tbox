namespace Tbox.Core;

public sealed record NewFolderPlan(
    string ParentDirectory,
    string TargetFolderPath,
    IReadOnlyList<string> SourcePaths)
{
    internal string BaseName { get; init; } = NewFolderWithSelectionPolicy.DefaultFolderBaseName;
}

public sealed record NewFolderExecutionResult(
    string TargetFolderPath,
    int MovedCount,
    IReadOnlyList<string> FailedPaths,
    string? ErrorMessage)
{
    public bool Succeeded => MovedCount > 0 && FailedPaths.Count == 0;

    public string FailureMessage()
    {
        var names = string.Join("、", FailedPaths.Take(3).Select(Path.GetFileName));
        if (FailedPaths.Count > 3) names += " 等";
        var moved = MovedCount > 0 ? $"已移入“{Path.GetFileName(TargetFolderPath)}” {MovedCount} 项。" : "";
        return $"{moved}未能移动 {FailedPaths.Count} 项。\n{names}\n{ErrorMessage}";
    }
}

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
        return target is null ? null : new NewFolderPlan(commonParent, target, normalized) { BaseName = baseName };
    }

    public static NewFolderExecutionResult Execute(NewFolderPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        try { plan = plan with { TargetFolderPath = ReserveTarget(plan) }; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new(plan.TargetFolderPath, 0, plan.SourcePaths, error.Message);
        }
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

    private static string ReserveTarget(NewFolderPlan plan)
    {
        // A second Explorer invocation can claim the planned name before we move anything.
        // A same-directory rename fails on collision instead of merging two selections.
        if (!Directory.Exists(plan.ParentDirectory)) throw new DirectoryNotFoundException("原文件夹已不可用。");
        var temporary = Path.Combine(plan.ParentDirectory, ".tbox-folder-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        var claimed = false;
        try
        {
            var target = plan.TargetFolderPath;
            for (var attempt = 0; attempt < 10000; attempt++)
            {
                try
                {
                    Directory.Move(temporary, target);
                    claimed = true;
                    return target;
                }
                catch (IOException) when (Directory.Exists(target) || File.Exists(target))
                {
                    var next = FindAvailableFolderPath(plan.ParentDirectory, plan.BaseName, Directory.Exists, File.Exists);
                    if (next is null) break;
                    target = next;
                }
            }
            throw new IOException("找不到可用的新文件夹名称。");
        }
        finally
        {
            if (!claimed)
            {
                try { Directory.Delete(temporary, recursive: false); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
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
