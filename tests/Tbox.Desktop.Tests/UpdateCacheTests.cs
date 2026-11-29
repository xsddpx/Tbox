using Tbox.Desktop.Updates;
using Xunit;

namespace Tbox.Desktop.Tests;

public sealed class UpdateCacheTests
{
    [Fact]
    public void ExpiredDownloadFoldersAreRemovedAndDownloadsStillInUseAreKept()
    {
        using var root = new TemporaryFolder();
        var now = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        var expired = CreateFolder(root.Path, "expired", now.AddHours(-UpdateCache.DownloadRetentionHours - 1));
        var live = CreateFolder(root.Path, "live", now.AddHours(-1));

        UpdateCache.CleanupDownloads(root.Path, now);

        Assert.False(Directory.Exists(expired));
        Assert.True(Directory.Exists(live));
    }

    [Fact]
    public void MissingDownloadRootIsNotAnError()
    {
        using var root = new TemporaryFolder();
        UpdateCache.CleanupDownloads(Path.Combine(root.Path, "absent"));
        Assert.False(Directory.Exists(Path.Combine(root.Path, "absent")));
    }

    [Fact]
    public void OnlyTheNewestMacUpdateStageSurvivesSoRollbackStaysPossible()
    {
        using var parent = new TemporaryFolder();
        var app = Directory.CreateDirectory(Path.Combine(parent.Path, "Tbox.app")).FullName;
        var oldest = CreateFolder(parent.Path, ".tbox-update-aaa.noindex", new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc));
        var middle = CreateFolder(parent.Path, ".tbox-update-bbb.noindex", new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc));
        var newest = CreateFolder(parent.Path, ".tbox-update-ccc.noindex", new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc));
        var unrelated = CreateFolder(parent.Path, "Other.app", new DateTime(2026, 11, 4, 0, 0, 0, DateTimeKind.Utc));

        UpdateCache.CleanupMacStages(app);

        Assert.False(Directory.Exists(oldest));
        Assert.False(Directory.Exists(middle));
        Assert.True(Directory.Exists(newest));
        // Only directories Tbox itself names are ever touched.
        Assert.True(Directory.Exists(unrelated));
    }

    [Fact]
    public void MissingAppParentIsNotAnError()
    {
        using var parent = new TemporaryFolder();
        UpdateCache.CleanupMacStages(Path.Combine(parent.Path, "absent", "Tbox.app"));
    }

    private static string CreateFolder(string root, string name, DateTime lastWriteUtc)
    {
        var path = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
        Directory.SetLastWriteTimeUtc(path, lastWriteUtc);
        return path;
    }

    private sealed class TemporaryFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateDirectory(System.IO.Path.Combine(System.IO.Path.GetTempPath(),
            "tbox-update-cache-" + Guid.NewGuid().ToString("N"))).FullName;
        public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, true); }
    }
}
