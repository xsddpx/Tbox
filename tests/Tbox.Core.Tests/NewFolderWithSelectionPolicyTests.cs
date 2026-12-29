using Tbox.Core;
using Xunit;

namespace Tbox.Core.Tests;

public sealed class NewFolderWithSelectionPolicyTests
{
    [Fact]
    public void FormatsMenuTitleWithItemCountOnlyWhenMultipleItemsSelected()
    {
        Assert.Equal("用所选项目新建文件夹", NewFolderWithSelectionPolicy.FormatMenuTitle(0));
        Assert.Equal("用所选项目新建文件夹", NewFolderWithSelectionPolicy.FormatMenuTitle(1));
        Assert.Equal("用所选项目新建文件夹 (3 个项目)", NewFolderWithSelectionPolicy.FormatMenuTitle(3));
    }

    [Fact]
    public void PlansUniqueFolderNameWhenDefaultAlreadyExists()
    {
        var root = Path.Combine(Path.GetTempPath(), "tbox-plan-test");
        var fileA = Path.Combine(root, "a.txt");
        var fileB = Path.Combine(root, "b.txt");
        var existingFolder = Path.Combine(root, "新建文件夹");
        var existingFile = Path.Combine(root, "新建文件夹 (2)");

        var plan = NewFolderWithSelectionPolicy.Plan(
            [fileA, fileB, fileA],
            dir => string.Equals(dir, existingFolder, StringComparison.Ordinal),
            file => string.Equals(file, fileA, StringComparison.Ordinal) ||
                    string.Equals(file, fileB, StringComparison.Ordinal) ||
                    string.Equals(file, existingFile, StringComparison.Ordinal),
            pathComparer: StringComparer.Ordinal);

        Assert.NotNull(plan);
        Assert.Equal(root, plan.ParentDirectory);
        Assert.Equal(Path.Combine(root, "新建文件夹 (3)"), plan.TargetFolderPath);
        Assert.Equal([fileA, fileB], plan.SourcePaths);
    }

    [Fact]
    public void RejectsMissingOrCrossDirectorySelections()
    {
        var dir1 = Path.Combine(Path.GetTempPath(), "tbox-dir1");
        var dir2 = Path.Combine(Path.GetTempPath(), "tbox-dir2");
        var file1 = Path.Combine(dir1, "a.txt");
        var file2 = Path.Combine(dir2, "b.txt");

        Assert.Null(NewFolderWithSelectionPolicy.Plan([], _ => false, _ => false));
        Assert.Null(NewFolderWithSelectionPolicy.Plan([file1], _ => false, _ => false));
        Assert.Null(NewFolderWithSelectionPolicy.Plan(
            [file1, file2],
            _ => false,
            path => path == file1 || path == file2,
            pathComparer: StringComparer.Ordinal));
    }

    [Fact]
    public void StalePlansNeverMergeOrTakeOverAnExistingDirectory()
    {
        var root = Directory.CreateTempSubdirectory("tbox-folders-");
        try
        {
            var a = Path.Combine(root.FullName, "a.txt");
            var b = Path.Combine(root.FullName, "b.txt");
            File.WriteAllText(a, "first");
            File.WriteAllText(b, "second");
            var first = NewFolderWithSelectionPolicy.Plan([a], Directory.Exists, File.Exists, "素材")!;
            var second = NewFolderWithSelectionPolicy.Plan([b], Directory.Exists, File.Exists, "素材")!;
            Assert.Equal(first.TargetFolderPath, second.TargetFolderPath);
            Directory.CreateDirectory(first.TargetFolderPath);
            var one = NewFolderWithSelectionPolicy.Execute(first);
            var two = NewFolderWithSelectionPolicy.Execute(second);
            Assert.True(one.Succeeded && two.Succeeded);
            Assert.Empty(Directory.EnumerateFileSystemEntries(first.TargetFolderPath));
            Assert.Equal("素材 (2)", Path.GetFileName(one.TargetFolderPath));
            Assert.Equal("素材 (3)", Path.GetFileName(two.TargetFolderPath));
            Assert.Equal("first", File.ReadAllText(Assert.Single(Directory.GetFiles(one.TargetFolderPath))));
            Assert.Equal("second", File.ReadAllText(Assert.Single(Directory.GetFiles(two.TargetFolderPath))));
            Assert.Equal(3, root.GetDirectories().Length);
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFailedMoveIsReportedEvenWhenAnotherItemMoved(bool partial)
    {
        var root = Directory.CreateTempSubdirectory("tbox-partial-");
        try
        {
            var a = Path.Combine(root.FullName, "free.txt");
            var b = Path.Combine(root.FullName, "locked.txt");
            File.WriteAllText(a, "first");
            File.WriteAllText(b, "second");
            var plan = NewFolderWithSelectionPolicy.Plan(partial ? [a, b] : [b], Directory.Exists, File.Exists)!;
            using var held = OperatingSystem.IsWindows() ? File.Open(b, FileMode.Open, FileAccess.Read, FileShare.None) : null;
            if (held is null) File.Delete(b); // A missing item exercises the same path where open files can be moved.
            var result = NewFolderWithSelectionPolicy.Execute(plan);
            Assert.False(result.Succeeded);
            Assert.Equal(partial ? 1 : 0, result.MovedCount);
            Assert.Equal(b, Assert.Single(result.FailedPaths));
            Assert.Contains("未能移动 1 项", result.FailureMessage());
            Assert.Contains("locked.txt", result.FailureMessage());
            Assert.Equal(partial, Directory.Exists(result.TargetFolderPath));
            if (partial) Assert.Equal("first", File.ReadAllText(Path.Combine(result.TargetFolderPath, "free.txt")));
            if (held is not null) Assert.True(File.Exists(b));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void ExecutesMoveForFilesAndSubdirectoriesIntoNewFolder()
    {
        var sandbox = Path.Combine(Path.GetTempPath(), "tbox-newfolder-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sandbox);
        try
        {
            var filePath = Path.Combine(sandbox, "notes.txt");
            File.WriteAllText(filePath, "hello");
            var subDirPath = Path.Combine(sandbox, "images");
            Directory.CreateDirectory(subDirPath);
            var nestedFile = Path.Combine(subDirPath, "photo.png");
            File.WriteAllText(nestedFile, "png");

            var plan = NewFolderWithSelectionPolicy.Plan(
                [filePath, subDirPath],
                Directory.Exists,
                File.Exists);

            Assert.NotNull(plan);
            var result = NewFolderWithSelectionPolicy.Execute(plan);

            Assert.Equal(2, result.MovedCount);
            Assert.Empty(result.FailedPaths);
            Assert.True(Directory.Exists(result.TargetFolderPath));
            Assert.False(File.Exists(filePath));
            Assert.False(Directory.Exists(subDirPath));
            Assert.True(File.Exists(Path.Combine(result.TargetFolderPath, "notes.txt")));
            Assert.True(File.Exists(Path.Combine(result.TargetFolderPath, "images", "photo.png")));
        }
        finally
        {
            if (Directory.Exists(sandbox)) Directory.Delete(sandbox, recursive: true);
        }
    }
}
