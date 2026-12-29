using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace Tbox.Core;

public sealed class CaptureCache
{
    public const int DefaultMaximumFileCount = 200;
    public const long DefaultMaximumTotalBytes = 512L * 1024 * 1024;
    public static readonly TimeSpan DefaultMaximumAge = TimeSpan.FromDays(30);

    private readonly Func<DateTime> _getLocalNow;
    private readonly Func<SafeFileHandle, DateTime?>? _changeTimeUtc;
    private readonly ConcurrentDictionary<string, DateTime> _verified = new(StringComparer.Ordinal);

    public string DirectoryPath { get; }

    public CaptureCache(string directoryPath, Func<SafeFileHandle, DateTime?>? changeTimeUtc = null)
        : this(directoryPath, () => DateTime.Now)
    {
        _changeTimeUtc = changeTimeUtc;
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
                }
                catch (IOException) when (File.Exists(filePath))
                {
                    continue;
                }
                // A missing receipt must only cost us cache management, never the saved capture.
                try { RecordCapture(new FileInfo(filePath), pngBytes.Span); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                return filePath;
            }
            finally
            {
                try { if (ownsTemporaryFile && File.Exists(temporaryPath)) File.Delete(temporaryPath); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    public string? GetLatestFilePath() => GetRecentFiles(1).FirstOrDefault()?.FullName;

    public IReadOnlyList<FileInfo> GetRecentFiles(int count, CancellationToken cancellationToken = default)
    {
        if (count < 1) throw new ArgumentOutOfRangeException(nameof(count));
        return ManagedFiles()
            .OrderByDescending(item => item.LastWriteUtc)
            .ThenByDescending(item => item.Info.Name, StringComparer.Ordinal)
            .Where(item => MatchesReceipt(item, cancellationToken))
            .DistinctBy(item => item.Info.FullName, StringComparer.Ordinal)
            .Take(count)
            .Select(item => item.Info)
            .ToList();
    }

    // A thumbnail may remain visible after another application replaced its file.
    // Validate the bytes actually returned to preview, copy and pin.
    public byte[] ReadCapture(string filePath)
    {
        var path = ValidateCacheFilePath(filePath);
        var candidates = ManagedFiles().Where(item => item.Info.FullName == path).ToArray();
        if (candidates.Length == 0) throw new FileNotFoundException("截图已被移动或替换。", path);
        using var stream = File.OpenRead(path);
        if (stream.Length != candidates[0].Length || stream.Length > Array.MaxLength)
            throw new FileNotFoundException("截图内容已改变。", path);
        var png = GC.AllocateUninitializedArray<byte>((int)stream.Length);
        stream.ReadExactly(png);
        var digest = Convert.ToHexString(SHA256.HashData(png));
        if (!candidates.Any(item => item.Digest == digest)) throw new FileNotFoundException("截图内容已改变。", path);
        return png;
    }

    // A separate, empty receipt per capture keeps the original PNG and path unchanged. Keeping
    // the identity in the name lets a single directory scan find receipts without opening each.
    private string ReceiptDirectory => Path.Combine(DirectoryPath, ".tbox-cache");

    private void RecordCapture(FileInfo file, ReadOnlySpan<byte> png)
    {
        var directory = Directory.CreateDirectory(ReceiptDirectory);
        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) return;
        var name = FormattableString.Invariant($"{file.Name}.{png.Length:x}.{file.LastWriteTimeUtc.Ticks:x}.{Convert.ToHexString(SHA256.HashData(png))}.stamp");
        using var receipt = new FileStream(Path.Combine(directory.FullName, name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }

    private sealed record ManagedFile(FileInfo Info, DateTime LastWriteUtc, long Length, string Digest, FileInfo Receipt);

    private List<ManagedFile> ManagedFiles(bool discardStale = false)
    {
        var directory = new DirectoryInfo(ReceiptDirectory);
        if (!directory.Exists || (directory.Attributes & FileAttributes.ReparsePoint) != 0) return [];
        var files = new List<ManagedFile>();
        foreach (var receipt in directory.EnumerateFiles("*.stamp", SearchOption.TopDirectoryOnly))
        {
            var parts = receipt.Name.Split('.');
            if (parts.Length != 6 || parts[1] != "png" || parts[4].Length != 64 || !parts[4].All(char.IsAsciiHexDigit)
                || !long.TryParse(parts[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var length)
                || !long.TryParse(parts[3], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var ticks)) continue;
            var file = new FileInfo(Path.Combine(DirectoryPath, parts[0] + ".png"));
            try
            {
                if (receipt.Length != 0 || (receipt.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    file.Length != length || file.LastWriteTimeUtc.Ticks != ticks)
                {
                    if (discardStale) receipt.Delete();
                    continue;
                }
                files.Add(new(file, file.LastWriteTimeUtc, length, parts[4], receipt));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return files;
    }

    private bool MatchesReceipt(ManagedFile capture, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            using var input = File.OpenRead(capture.Info.FullName);
            if (input.Length != capture.Length) return false;
            // Limit reuse to stable high-resolution file versions. The receipt name also
            // includes the path, length, write time and expected digest. Reads and deletes
            // always verify their own bytes independently of this directory-listing cache.
            var changed = _changeTimeUtc?.Invoke(input.SafeFileHandle);
            var reusable = changed is { } stamp && stamp.Ticks % TimeSpan.TicksPerSecond != 0 &&
                stamp < DateTime.UtcNow.AddSeconds(-2);
            if (reusable && _verified.TryGetValue(capture.Receipt.Name, out var known) && known == changed) return true;
            if (Convert.ToHexString(SHA256.HashData(input)) != capture.Digest) return false;
            if (reusable && _changeTimeUtc!(input.SafeFileHandle) == changed)
            {
                if (_verified.Count >= DefaultMaximumFileCount * 2) _verified.Clear();
                _verified[capture.Receipt.Name] = changed!.Value;
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool DeleteIfUnchanged(ManagedFile capture)
    {
        var file = capture.Info;
        using (var input = File.OpenRead(file.FullName))
        {
            if (input.Length != capture.Length || Convert.ToHexString(SHA256.HashData(input)) != capture.Digest)
            {
                capture.Receipt.Delete();
                return false;
            }
        }
        file.Refresh();
        if (!file.Exists || file.Length != capture.Length || file.LastWriteTimeUtc != capture.LastWriteUtc ||
            (file.Attributes & FileAttributes.ReparsePoint) != 0) return false;
        file.Delete();
        try { capture.Receipt.Delete(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return true;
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

        var entries = ManagedFiles(discardStale: true);
        entries.Sort((a, b) =>
        {
            var timeOrder = b.LastWriteUtc.CompareTo(a.LastWriteUtc);
            return timeOrder != 0 ? timeOrder : StringComparer.Ordinal.Compare(b.Info.Name, a.Info.Name);
        });
        // When the directory is over quota, a same-size replacement must never displace
        // an older capture. Under quota only expired candidates need a content check.
        var retainedBytes = entries.Sum(entry => entry.Length);
        if (entries.Count > maximumFileCount || retainedBytes > maximumTotalBytes)
        {
            entries.RemoveAll(entry => !MatchesReceipt(entry));
            retainedBytes = entries.Sum(entry => entry.Length);
        }
        var retainedCount = entries.Count;
        var cutoff = DateTime.UtcNow - (maximumAge ?? DefaultMaximumAge);
        var removed = 0;

        for (var i = entries.Count - 1; i >= 0; i--)
        {
            var (file, lastWriteUtc, length, _, _) = entries[i];
            if (protectedPaths.Contains(file.FullName)) continue;
            var expired = lastWriteUtc < cutoff;
            var exceedsLimits = retainedCount > maximumFileCount || retainedBytes > maximumTotalBytes;
            if (!expired && !exceedsLimits) continue;

            try
            {
                if (DeleteIfUnchanged(entries[i])) removed++;
                retainedCount--;
                retainedBytes -= length;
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
        var capture = ManagedFiles().FirstOrDefault(entry => entry.Info.FullName == validatedPath);
        return capture is not null && DeleteIfUnchanged(capture);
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
