using Tbox.Core;
using Xunit;

namespace Tbox.Core.Tests;

public sealed class CaptureCacheTests
{
    [Fact]
    public async Task SavedCaptureBecomesLatestAndCanBeDeleted()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var cache = new CaptureCache(directory + Path.DirectorySeparatorChar);
            var filePath = await cache.SaveAsync(new byte[] { 1, 2, 3, 4 });

            Assert.Equal(filePath, cache.GetLatestFilePath());
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, await File.ReadAllBytesAsync(filePath));
            Assert.Empty(Directory.EnumerateFiles(directory, "*.tmp"));
            Assert.True(cache.Delete(filePath));
            Assert.False(cache.Delete(filePath));
            Assert.Null(cache.GetLatestFilePath());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SavingAnotherCaptureKeepsPreviousCapture()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var cache = new CaptureCache(directory);
            var firstPath = await cache.SaveAsync(new byte[] { 1 });
            var secondPath = await cache.SaveAsync(new byte[] { 2 });

            Assert.True(File.Exists(firstPath));
            Assert.True(File.Exists(secondPath));
            Assert.Equal(secondPath, cache.GetLatestFilePath());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void DeleteRejectsFilesOutsideTheCacheDirectory()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var cache = new CaptureCache(directory);
            var outsidePath = Path.Combine(Path.GetDirectoryName(directory)!, "outside.png");

            Assert.Throws<ArgumentException>(() => cache.Delete(outsidePath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task UsesLocalDateTimeAsBaseFileName()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var localTime = new DateTime(2026, 7, 13, 14, 25, 30, DateTimeKind.Local);
            var cache = new CaptureCache(directory, () => localTime);

            var filePath = await cache.SaveAsync(new byte[] { 1 });

            Assert.Equal(Path.Combine(directory, "2026-07-13_14-25-30.png"), filePath);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task UsesNumberedSuffixesWithoutOverwriting()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var localTime = new DateTime(2026, 7, 13, 14, 25, 30, DateTimeKind.Local);
            var cache = new CaptureCache(directory, () => localTime);
            var existingPath = Path.Combine(directory, "2026-07-13_14-25-30.png");
            await File.WriteAllBytesAsync(existingPath, [9]);

            var firstPath = await cache.SaveAsync(new byte[] { 1 });
            var secondPath = await cache.SaveAsync(new byte[] { 2 });

            Assert.Equal(Path.Combine(directory, "2026-07-13_14-25-30_001.png"), firstPath);
            Assert.Equal(Path.Combine(directory, "2026-07-13_14-25-30_002.png"), secondPath);
            Assert.Equal(new byte[] { 9 }, await File.ReadAllBytesAsync(existingPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task OnlyRegisteredScreenshotsAppearAndExpireInAMixedFolder()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var cache = new CaptureCache(directory);
            var names = new[] { "artwork-logo.png", "202607131425300000000-deadbeef.png", "2026-07-13_14-26-30.png" };
            foreach (var name in names)
            {
                var path = Path.Combine(directory, name);
                await File.WriteAllBytesAsync(path, [1, 2, 3, 4]);
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-40));
                Assert.False(cache.Delete(path));
            }
            for (var i = 0; i < 200; i++)
                File.WriteAllBytes(Path.Combine(directory, $"design-{i}.png"), [7]);
            var capture = await cache.SaveAsync(new byte[] { 1, 2 });
            var reopened = new CaptureCache(directory);
            Assert.Equal(capture, Assert.Single(reopened.GetRecentFiles(4)).FullName);
            Assert.Equal(0, reopened.Prune(maximumTotalBytes: 2));
            Assert.Equal(1, reopened.Prune(maximumAge: TimeSpan.FromSeconds(-1)));
            Assert.False(File.Exists(capture));
            Assert.Equal(203, Directory.EnumerateFiles(directory, "*.png").Count());
            foreach (var name in names)
                Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(Path.Combine(directory, name)));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReplacementAtTheSamePathIsNeverPrunedEvenWhenItsTimeAndSizeMatch(bool explicitDelete)
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var cache = new CaptureCache(directory);
            var path = await cache.SaveAsync(new byte[] { 1, 2, 3 });
            var saved = File.GetLastWriteTimeUtc(path);
            await File.WriteAllBytesAsync(path, [9, 8, 7]);
            File.SetLastWriteTimeUtc(path, saved);
            if (explicitDelete) Assert.False(cache.Delete(path));
            else Assert.Equal(0, cache.Prune(maximumTotalBytes: 1));
            Assert.Equal(new byte[] { 9, 8, 7 }, File.ReadAllBytes(path));
            Assert.Null(cache.GetLatestFilePath());
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task LookupRechecksAChangedFileVersionAndNeverTrustsAListingForReadsOrDeletes()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var stamp = new DateTime(2020, 1, 1, 0, 0, 0, 123, DateTimeKind.Utc);
            var cache = new CaptureCache(directory, _ => stamp);
            var path = await cache.SaveAsync(new byte[] { 1, 2, 3 });
            Assert.Equal(path, cache.GetLatestFilePath());
            Assert.Equal(new byte[] { 1, 2, 3 }, cache.ReadCapture(path));
            var modified = File.GetLastWriteTimeUtc(path);
            File.WriteAllBytes(path, [7, 8, 9]);
            File.SetLastWriteTimeUtc(path, modified);
            Assert.Throws<FileNotFoundException>(() => cache.ReadCapture(path));
            stamp = stamp.AddTicks(1);
            Assert.Null(cache.GetLatestFilePath());
            Assert.False(cache.Delete(path));
            Assert.Equal(new byte[] { 7, 8, 9 }, File.ReadAllBytes(path));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task SameSizeAndTimestampReplacementNeverAppearsOrDisplacesAnOlderCapture()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var cache = new CaptureCache(directory);
            var first = await cache.SaveAsync(new byte[] { 1, 2, 3 });
            var changed = await cache.SaveAsync(new byte[] { 4, 5, 6 });
            var saved = File.GetLastWriteTimeUtc(changed);
            File.WriteAllBytes(changed, [9, 8, 7]);
            File.SetLastWriteTimeUtc(changed, saved);

            Assert.Equal(first, new CaptureCache(directory).GetLatestFilePath());
            Assert.Equal(0, cache.Prune(maximumFileCount: 1, maximumTotalBytes: 3));
            Assert.Equal(first, Assert.Single(cache.GetRecentFiles(2)).FullName);
            Assert.Equal(new byte[] { 9, 8, 7 }, File.ReadAllBytes(changed));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task PruneHonorsLimitsAndKeepsProtectedCaptures()
    {
        var directory = CreateTemporaryDirectory();
        try
        {
            var cache = new CaptureCache(directory);
            var firstPath = await cache.SaveAsync(new byte[] { 1 });
            await Task.Delay(2);
            var secondPath = await cache.SaveAsync(new byte[] { 2 });
            await Task.Delay(2);
            var thirdPath = await cache.SaveAsync(new byte[] { 3 });

            var removed = cache.Prune([firstPath], maximumFileCount: 2, maximumTotalBytes: 2);

            Assert.Equal(1, removed);
            Assert.True(File.Exists(firstPath));
            Assert.False(File.Exists(secondPath));
            Assert.True(File.Exists(thirdPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "Tbox.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
