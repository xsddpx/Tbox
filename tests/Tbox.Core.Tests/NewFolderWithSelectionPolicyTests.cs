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
