using System.Globalization;

namespace Tbox.Core;

public sealed class CaptureCache
{
    public const int DefaultMaximumFileCount = 200;
    public const long DefaultMaximumTotalBytes = 512L * 1024 * 1024;
    public static readonly TimeSpan DefaultMaximumAge = TimeSpan.FromDays(30);

    private readonly Func<DateTime> _getLocalNow;

    public string DirectoryPath { get; }

    public CaptureCache(string directoryPath)
        : this(directoryPath, () => DateTime.Now)
    {
    }

    internal CaptureCache(string directoryPath, Func<DateTime> getLocalNow)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            throw new ArgumentException("缓存目录不能为空。", nameof(directoryPath));
        }

        ArgumentNullException.ThrowIfNull(getLocalNow);
        DirectoryPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directoryPath));
        _getLocalNow = getLocalNow;
    }

    public async Task<string> SaveAsync(ReadOnlyMemory<byte> pngBytes, CancellationToken cancellationToken = default)
    {
        if (pngBytes.IsEmpty) throw new ArgumentException("截图内容不能为空。", nameof(pngBytes));

        Directory.CreateDirectory(DirectoryPath);
        var stem = _getLocalNow().ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        for (var sequence = 0; ; sequence++)
        {
            var suffix = sequence == 0
                ? string.Empty
                : $"_{sequence.ToString("D3", CultureInfo.InvariantCulture)}";
            var filePath = Path.Combine(DirectoryPath, $"{stem}{suffix}.png");
            var temporaryPath = filePath + ".tmp";
            var ownsTemporaryFile = false;

            if (File.Exists(filePath) || File.Exists(temporaryPath)) continue;

            try
            {
                FileStream output;
                try
                {
                    output = new FileStream(
                        temporaryPath,
                        FileMode.CreateNew,
                        FileAccess.Write,
                        FileShare.None,
                        bufferSize: 81920,
                        FileOptions.Asynchronous);
                }
                catch (IOException) when (File.Exists(temporaryPath) || File.Exists(filePath))
                {
                    continue;
                }

                ownsTemporaryFile = true;
                await using (output)
                {
                    await output.WriteAsync(pngBytes, cancellationToken);
                    await output.FlushAsync(cancellationToken);
                }

                try
                {
                    File.Move(temporaryPath, filePath);
                    return filePath;
                }
                catch (IOException) when (File.Exists(filePath))
                {
                    continue;
                }
            }
            finally
            {
                try { if (ownsTemporaryFile && File.Exists(temporaryPath)) File.Delete(temporaryPath); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    public string? GetLatestFilePath() => GetRecentFiles(1).FirstOrDefault()?.FullName;

    public IReadOnlyList<FileInfo> GetRecentFiles(int count)
    {
        if (count < 1) throw new ArgumentOutOfRangeException(nameof(count));
        if (!Directory.Exists(DirectoryPath)) return [];

        var candidates = new List<(FileInfo Info, DateTime LastWriteUtc)>();
        foreach (var path in Directory.EnumerateFiles(DirectoryPath, "*.png", SearchOption.TopDirectoryOnly))
        {
            var info = new FileInfo(path);
            try { candidates.Add((info, info.LastWriteTimeUtc)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }

        return candidates
            .OrderByDescending(item => item.LastWriteUtc)
            .ThenByDescending(item => item.Info.Name, StringComparer.Ordinal)
            .Take(count)
            .Select(item => item.Info)
            .ToList();
    }

    public int Prune(
        IEnumerable<string>? protectedFilePaths = null,
        int maximumFileCount = DefaultMaximumFileCount,
        long maximumTotalBytes = DefaultMaximumTotalBytes,
        TimeSpan? maximumAge = null)
    {
        if (maximumFileCount < 1) throw new ArgumentOutOfRangeException(nameof(maximumFileCount));
        if (maximumTotalBytes < 1) throw new ArgumentOutOfRangeException(nameof(maximumTotalBytes));
        if (!Directory.Exists(DirectoryPath)) return 0;

        var protectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (protectedFilePaths is not null)
        {
            foreach (var path in protectedFilePaths)
            {
                if (!string.IsNullOrWhiteSpace(path)) protectedPaths.Add(Path.GetFullPath(path));
            }
        }

        var entries = new List<(FileInfo Info, DateTime LastWriteUtc, long Length)>();
        foreach (var file in new DirectoryInfo(DirectoryPath).EnumerateFiles("*.png", SearchOption.TopDirectoryOnly))
        {
            try { entries.Add((file, file.LastWriteTimeUtc, file.Length)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        entries.Sort((a, b) =>
        {
            var timeOrder = b.LastWriteUtc.CompareTo(a.LastWriteUtc);
            return timeOrder != 0 ? timeOrder : StringComparer.Ordinal.Compare(b.Info.Name, a.Info.Name);
        });
        var retainedCount = entries.Count;
        long retainedBytes = 0;
        foreach (var entry in entries) retainedBytes += entry.Length;
        var cutoff = DateTime.UtcNow - (maximumAge ?? DefaultMaximumAge);
        var removed = 0;

        for (var i = entries.Count - 1; i >= 0; i--)
        {
            var (file, lastWriteUtc, length) = entries[i];
            if (protectedPaths.Contains(file.FullName)) continue;
            var expired = lastWriteUtc < cutoff;
            var exceedsLimits = retainedCount > maximumFileCount || retainedBytes > maximumTotalBytes;
            if (!expired && !exceedsLimits) continue;

            try
            {
                file.Delete();
                retainedCount--;
                retainedBytes -= length;
                removed++;
            }
            catch (IOException)
            {
                // A pinned image or another process may still be using the file.
            }
            catch (UnauthorizedAccessException)
            {
                // Cache cleanup is best effort and must not break capture.
            }
        }
        return removed;
    }

    public bool Delete(string filePath)
    {
        var validatedPath = ValidateCacheFilePath(filePath);
        if (!File.Exists(validatedPath)) return false;

        File.Delete(validatedPath);
        return true;
    }

    private string ValidateCacheFilePath(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var fullPath = Path.GetFullPath(filePath);
        var parent = Path.GetDirectoryName(fullPath);
        if (!string.Equals(parent, DirectoryPath, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetExtension(fullPath), ".png", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("只能操作截图缓存目录内的 PNG 文件。", nameof(filePath));
        }

        return fullPath;
    }
}
