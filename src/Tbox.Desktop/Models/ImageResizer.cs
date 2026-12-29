using System.Buffers.Binary;
using System.IO.Enumeration;
using SkiaSharp;
using Tbox.Core;

namespace Tbox.Desktop.Models;

internal sealed record ImageQueueItem(
    string SourcePath,
    string FileName,
    int Width,
    int Height,
    long FileSizeBytes,
    bool NeedsOrientation = false);

internal sealed record ImageResizeItemResult(
    string SourcePath,
    string? OutputPath,
    ImagePixelSize? TargetSize,
    bool Succeeded,
    string? ErrorMessage = null,
    long OutputBytes = 0);

internal sealed record ImageBatchProgress(
    int Completed,
    int Total,
    ImageResizeItemResult LastResult);

internal static class ImageResizer
{
    public static IReadOnlyList<string> CollectImageFiles(IEnumerable<string> paths)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddIfSupported(string file)
        {
            if (ImageResizePolicy.IsSupportedImageFile(file) && File.Exists(file) && seen.Add(file))
                result.Add(file);
        }

        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (Directory.Exists(path))
            {
                try
                {
                    var enumeration = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
                    // A linked subdirectory can point back to its parent or into an unrelated tree.
                    var files = new FileSystemEnumerable<string>(path, (ref FileSystemEntry file) => file.ToFullPath(), enumeration)
                    {
                        ShouldIncludePredicate = (ref FileSystemEntry file) => !file.IsDirectory,
                        ShouldRecursePredicate = (ref FileSystemEntry folder) => (folder.Attributes & FileAttributes.ReparsePoint) == 0 ||
                            new DirectoryInfo(folder.ToFullPath()).LinkTarget is null
                    };
                    foreach (var file in files)
                        AddIfSupported(file);
                }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
            else
            {
                AddIfSupported(path);
            }
        }

        return result;
    }

    public static ImageQueueItem? TryReadItem(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var bytes = stream.Length;
            using var codec = SKCodec.Create(stream);
            if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0) return null;

            var (width, height) = OrientSize(codec.Info.Width, codec.Info.Height, codec.EncodedOrigin);
            return new ImageQueueItem(path, Path.GetFileName(path), width, height, bytes,
                codec.EncodedOrigin != SKEncodedOrigin.TopLeft);
        }
        catch
        {
            return null;
        }
    }

    // Budget the simultaneously live 32-bit pixel buffers in 64 MiB units. An image
    // larger than the shared budget still runs, but it gets the worker pool to itself.
    private const int PixelSlots = 4;
    internal static int RequiredSlots(ImageQueueItem item, ImageResizeOptions options)
    {
        const long pixelsPerSlot = 64L * 1024 * 1024 / 4;
        var source = (long)item.Width * item.Height;
        if (item.Width <= 0 || item.Height <= 0 || source >= PixelSlots * pixelsPerSlot) return PixelSlots;
        var target = ImageResizePolicy.CalculateTargetSize(item.Width, item.Height, options, item.SourcePath);
        var pixels = item.NeedsOrientation ? source * 2 : source;
        if (target.Width != item.Width || target.Height != item.Height) pixels += (long)target.Width * target.Height;
        return (int)Math.Min(PixelSlots, (pixels + pixelsPerSlot - 1) / pixelsPerSlot);
    }

    public static async Task<IReadOnlyList<ImageResizeItemResult>> ResizeBatchAsync(
        IReadOnlyList<ImageQueueItem> items,
        ImageResizeOptions options,
        IProgress<ImageBatchProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (items.Count == 0) return [];
        var results = new ImageResizeItemResult[items.Count];
        var reservedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var completed = 0;

        // Bound concurrency to balance multi-core throughput against Skia bitmap memory usage.
        var maxParallelism = options.Destination == ImageOutputDestination.OverwriteOriginal
            ? 1
            : Math.Clamp(Environment.ProcessorCount, 1, PixelSlots);
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = maxParallelism,
            CancellationToken = cancellationToken
        };

        using var slots = new SemaphoreSlim(PixelSlots, PixelSlots);
        using var admission = new SemaphoreSlim(1, 1);
        await Parallel.ForEachAsync(Enumerable.Range(0, items.Count), parallelOptions, async (index, ct) =>
        {
            var required = RequiredSlots(items[index], options);
            var acquired = 0;
            try
            {
                // Only one waiter may reserve a partial set. Otherwise two large jobs
                // can each hold half the slots and wait forever for the other half.
                await admission.WaitAsync(ct);
                try
                {
                    for (; acquired < required; acquired++) await slots.WaitAsync(ct);
                }
                finally { admission.Release(); }

                ct.ThrowIfCancellationRequested();
                var result = ResizeSingle(items[index].SourcePath, options, reservedPaths, ct);
                results[index] = result;
                var done = Interlocked.Increment(ref completed);
                progress?.Report(new ImageBatchProgress(done, items.Count, result));
            }
            finally { if (acquired > 0) slots.Release(acquired); }
        });

        return results;
    }

    private static ImageResizeItemResult ResizeSingle(
        string sourcePath, ImageResizeOptions options, HashSet<string> reservedPaths, CancellationToken token)
    {
        try
        {
            var format = ImageResizePolicy.ResolveOutputFormat(sourcePath, options.OutputFormat);
            string outputPath;
            lock (reservedPaths)
            {
                outputPath = ImageResizePolicy.ResolveOutputPath(sourcePath, options,
                    candidate => File.Exists(candidate) || reservedPaths.Contains(candidate));
                reservedPaths.Add(outputPath);
            }
            var outDir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

            var replace = options.Destination == ImageOutputDestination.OverwriteOriginal && outputPath == sourcePath;
            var (targetSize, bytes) = WriteAtomically(outputPath, replace,
                file => ResizeToStream(sourcePath, options, format, file, token), token);
            return new ImageResizeItemResult(sourcePath, outputPath, targetSize, true, OutputBytes: bytes);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            return new ImageResizeItemResult(sourcePath, null, null, false, ex.Message);
        }
    }

    private static ImagePixelSize ResizeToStream(string sourcePath, ImageResizeOptions options, ImageOutputFormat format,
        Stream output, CancellationToken token)
    {
        using var input = File.OpenRead(sourcePath);
        RejectAnimatedPng(input);
        input.Position = 0;
        var animation = WebpAnimation.Read(input);
        input.Position = 0;
        using var codec = SKCodec.Create(input) ?? throw new InvalidDataException("无法解码图片。");
        if (animation is not null && format != ImageOutputFormat.Webp)
            throw new InvalidDataException("动图请选择原格式或 WebP，已保留原文件。");
        if (animation is null ? codec.FrameCount > 1 :
            codec.EncodedFormat != SKEncodedImageFormat.Webp || codec.FrameCount != animation.Durations.Count)
            throw new InvalidDataException("无法完整读取动图，已保留原文件。");

        var origin = codec.EncodedOrigin;
        var (width, height) = OrientSize(codec.Info.Width, codec.Info.Height, origin);
        var size = ImageResizePolicy.CalculateTargetSize(width, height, options, sourcePath);
        var quality = Math.Clamp(options.Quality, ImageResizePolicy.MinQuality, ImageResizePolicy.MaxQuality);
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var decoded = new SKBitmap(info);
        using var oriented = origin is SKEncodedOrigin.TopLeft or SKEncodedOrigin.Default
            ? null : new SKBitmap(width, height, info.ColorType, info.AlphaType);
        using var scaled = size.Width == width && size.Height == height
            ? null : new SKBitmap(size.Width, size.Height, info.ColorType, info.AlphaType);
        var frames = animation is null ? null : codec.FrameInfo;
        SKBitmap FrameAt(int index)
        {
            token.ThrowIfCancellationRequested();
            // WebP disposes to background or keeps the previous frame. Reuse the composited
            // source pixels for dependent frames, before orientation and resampling.
            var prior = index > 0 && frames![index].RequiredFrame >= 0 ? index - 1 : -1;
            if (prior < 0 && animation is not null) decoded.Erase(SKColors.Transparent);
            var result = codec.GetPixels(info, decoded.GetPixels(), new SKCodecOptions(index, prior));
            if (result != SKCodecResult.Success)
                throw new InvalidDataException($"无法读取第 {index + 1} 帧，已保留原文件。");
            if (oriented is not null)
            {
                using var canvas = new SKCanvas(oriented);
                canvas.Clear(SKColors.Transparent);
                ApplyOriginTransform(canvas, decoded.Width, decoded.Height, origin);
                canvas.DrawBitmap(decoded, 0, 0);
            }
            var source = oriented ?? decoded;
            if (scaled is null) return source;
            if (!source.ScalePixels(scaled, SKFilterQuality.High))
                throw new InvalidOperationException("缩放图片失败。");
            return scaled;
        }

        if (animation is null) Encode(FrameAt(0), output, format, quality);
        else animation.Write(output, size, quality, FrameAt);
        return size;
    }

    // Skia can report zero frames for APNG and successfully decode only the default image.
    // acTL is a top-level PNG chunk preceding the first IDAT, never a substring of pixel data.
    private static void RejectAnimatedPng(Stream input)
    {
        Span<byte> header = stackalloc byte[8];
        if (input.Length < 8) return;
        input.ReadExactly(header);
        if (header[0] != 137 || !header[1..].SequenceEqual("PNG\r\n\u001a\n"u8)) return;
        while (input.Position < input.Length)
        {
            input.ReadExactly(header);
            var type = header[4..];
            if (type.SequenceEqual("acTL"u8))
                throw new InvalidDataException("暂不支持缩放动画 PNG，已保留原文件。");
            if (type.SequenceEqual("IDAT"u8) || type.SequenceEqual("IEND"u8)) return;
            var next = input.Position + BinaryPrimitives.ReadUInt32BigEndian(header) + 4L;
            if (next > input.Length) throw new InvalidDataException("PNG 数据不完整，已保留原文件。");
            input.Position = next;
        }
    }

    internal static (int width, int height) OrientSize(int width, int height, SKEncodedOrigin origin) => origin switch
    {
        SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom
            => (height, width),
        _ => (width, height)
    };

    internal static void ApplyOriginTransform(SKCanvas canvas, int w, int h, SKEncodedOrigin origin)
    {
        switch (origin)
        {
            case SKEncodedOrigin.TopRight:
                canvas.Scale(-1, 1);
                canvas.Translate(-w, 0);
                break;
            case SKEncodedOrigin.BottomRight:
                canvas.Translate(w, h);
                canvas.RotateDegrees(180);
                break;
            case SKEncodedOrigin.BottomLeft:
                canvas.Scale(1, -1);
                canvas.Translate(0, -h);
                break;
            case SKEncodedOrigin.LeftTop:
                canvas.Translate(0, w);
                canvas.RotateDegrees(-90);
                canvas.Scale(-1, 1);
                canvas.Translate(-w, 0);
                break;
            case SKEncodedOrigin.RightTop:
                canvas.Translate(h, 0);
                canvas.RotateDegrees(90);
                break;
            case SKEncodedOrigin.RightBottom:
                canvas.Translate(h, w);
                canvas.RotateDegrees(90);
                canvas.Scale(-1, 1);
                break;
            case SKEncodedOrigin.LeftBottom:
                canvas.Translate(0, w);
                canvas.RotateDegrees(-90);
                break;
        }
    }

    private static void Encode(SKBitmap bitmap, Stream file, ImageOutputFormat format, int quality)
    {
        if (format == ImageOutputFormat.Bmp)
        {
            WriteBitmap(bitmap, file);
            return;
        }
        var skFormat = format switch
        {
            ImageOutputFormat.Jpeg => SKEncodedImageFormat.Jpeg,
            ImageOutputFormat.Webp => SKEncodedImageFormat.Webp,
            ImageOutputFormat.Png => SKEncodedImageFormat.Png,
            _ => throw new InvalidDataException("不支持这种图片格式。")
        };

        // A static output is never drawn into again. Skia can share the pixels during encoding.
        bitmap.SetImmutable();
        using var image = SKImage.FromBitmap(bitmap) ?? throw new InvalidOperationException("无法创建输出图像。");
        using var data = image.Encode(skFormat, quality) ?? throw new InvalidOperationException("编码输出图像失败。");
        data.SaveTo(file);
    }

    // Skia decodes BMP but does not encode it. BITMAPV4HEADER specifies straight alpha and
    // channel masks, with a negative height so rows can be streamed in their natural order.
    private static void WriteBitmap(SKBitmap bitmap, Stream file)
    {
        const int header = 14 + 108;
        var bytes = checked(bitmap.Width * bitmap.Height * 4);
        using var writer = new BinaryWriter(file, System.Text.Encoding.UTF8, leaveOpen: true);
        writer.Write("BM"u8);
        writer.Write(header + bytes);
        writer.Write(0);
        writer.Write(header);
        writer.Write(108);
        writer.Write(bitmap.Width);
        writer.Write(-bitmap.Height);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(3); // BI_BITFIELDS
        writer.Write(bytes);
        writer.Write(new byte[16]);
        writer.Write(0x00ff0000);
        writer.Write(0x0000ff00);
        writer.Write(0x000000ff);
        writer.Write(0xff000000u);
        writer.Write(0x73524742); // sRGB
        writer.Write(new byte[48]);
        using var pixels = bitmap.PeekPixels();
        using var row = new SKBitmap(bitmap.Width, 1, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var target = row.PeekPixels();
        for (var y = 0; y < bitmap.Height; y++)
        {
            if (!pixels.ReadPixels(target, 0, y)) throw new InvalidOperationException("无法读取位图像素。");
            writer.Write(row.GetPixelSpan());
        }
    }

    private static (ImagePixelSize Size, long Bytes) WriteAtomically(string outputPath, bool replace,
        Func<Stream, ImagePixelSize> encode, CancellationToken token)
    {
        var tempPath = outputPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            ImagePixelSize size;
            long bytes;
            using (var file = File.Create(tempPath))
            {
                size = encode(file);
                bytes = file.Length;
            }
            token.ThrowIfCancellationRequested();
            File.Move(tempPath, outputPath, overwrite: replace);
            return (size, bytes);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }
}
