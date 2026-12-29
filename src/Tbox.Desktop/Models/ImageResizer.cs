using SkiaSharp;
using Tbox.Core;

namespace Tbox.Desktop.Models;

internal sealed record ImageQueueItem(
    string SourcePath,
    string FileName,
    int Width,
    int Height,
    long FileSizeBytes);

internal sealed record ImageResizeItemResult(
    string SourcePath,
    string? OutputPath,
    ImagePixelSize? TargetSize,
    bool Succeeded,
    string? ErrorMessage = null);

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
                    foreach (var file in Directory.EnumerateFiles(path, "*.*", enumeration))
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
            return new ImageQueueItem(path, Path.GetFileName(path), width, height, bytes);
        }
        catch
        {
            return null;
        }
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
        var pathLock = new object();
        var completed = 0;

        // Bound concurrency to balance multi-core throughput against Skia bitmap memory usage.
        var maxParallelism = options.Destination == ImageOutputDestination.OverwriteOriginal
            ? 1
            : Math.Clamp(Environment.ProcessorCount, 1, 4);
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = maxParallelism,
            CancellationToken = cancellationToken
        };

        await Parallel.ForEachAsync(Enumerable.Range(0, items.Count), parallelOptions, (index, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var result = ResizeSingle(items[index].SourcePath, options, reservedPaths, pathLock);
            results[index] = result;
            var done = Interlocked.Increment(ref completed);
            progress?.Report(new ImageBatchProgress(done, items.Count, result));
            return ValueTask.CompletedTask;
        });

        return results;
    }

    internal static ImageResizeItemResult ResizeSingle(
        string sourcePath,
        ImageResizeOptions options,
        ISet<string>? reservedPaths = null,
        object? pathLock = null)
    {
        try
        {
            using var decoded = DecodeOriented(sourcePath);
            if (decoded is null)
                return new ImageResizeItemResult(sourcePath, null, null, false, "无法解码图片");

            var targetSize = ImageResizePolicy.CalculateTargetSize(decoded.Width, decoded.Height, options);
            var format = ImageResizePolicy.ResolveOutputFormat(sourcePath, options.OutputFormat);
            string outputPath;
            if (pathLock is not null)
            {
                lock (pathLock)
                {
                    outputPath = ImageResizePolicy.ResolveOutputPath(
                        sourcePath,
                        options,
                        candidate => File.Exists(candidate) || (reservedPaths?.Contains(candidate) ?? false));
                    reservedPaths?.Add(outputPath);
                }
            }
            else
            {
                outputPath = ImageResizePolicy.ResolveOutputPath(
                    sourcePath,
                    options,
                    candidate => File.Exists(candidate) || (reservedPaths?.Contains(candidate) ?? false));
                reservedPaths?.Add(outputPath);
            }

            var outDir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

            SKBitmap? scaled = null;
            try
            {
                var toEncode = decoded;
                if (decoded.Width != targetSize.Width || decoded.Height != targetSize.Height)
                {
                    scaled = ScaleBitmap(decoded, targetSize.Width, targetSize.Height);
                    if (scaled is null)
                        return new ImageResizeItemResult(sourcePath, null, targetSize, false, "缩放图片失败");
                    toEncode = scaled;
                }

                var replace = options.Destination == ImageOutputDestination.OverwriteOriginal && outputPath == sourcePath;
                WriteAtomically(outputPath, replace, file => Encode(toEncode, file, format,
                    Math.Clamp(options.Quality, ImageResizePolicy.MinQuality, ImageResizePolicy.MaxQuality)));
                return new ImageResizeItemResult(sourcePath, outputPath, targetSize, true);
            }
            finally
            {
                scaled?.Dispose();
            }
        }
        catch (Exception ex)
        {
            return new ImageResizeItemResult(sourcePath, null, null, false, ex.Message);
        }
    }

    private static SKBitmap? DecodeOriented(string path)
    {
        using var stream = File.OpenRead(path);
        using var codec = SKCodec.Create(stream);
        if (codec is null) return null;
        if (codec.FrameCount > 1)
            throw new InvalidDataException("无法按静态图片缩放动图，已保留原文件。");

        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var bitmap = new SKBitmap(info);
        var pixelPtr = bitmap.GetPixels();
        if (pixelPtr == nint.Zero || codec.GetPixels(info, pixelPtr) != SKCodecResult.Success)
        {
            bitmap.Dispose();
            return null;
        }

        var origin = codec.EncodedOrigin;
        if (origin is SKEncodedOrigin.TopLeft or SKEncodedOrigin.Default)
            return bitmap;

        var (w, h) = OrientSize(bitmap.Width, bitmap.Height, origin);
        SKBitmap? oriented = null;
        try
        {
            oriented = new SKBitmap(new SKImageInfo(w, h, bitmap.ColorType, bitmap.AlphaType));
            using (var canvas = new SKCanvas(oriented))
            {
                ApplyOriginTransform(canvas, bitmap.Width, bitmap.Height, origin);
                canvas.DrawBitmap(bitmap, 0, 0);
            }
            var result = oriented;
            oriented = null;
            return result;
        }
        finally
        {
            bitmap.Dispose();
            oriented?.Dispose();
        }
    }

    private static (int width, int height) OrientSize(int width, int height, SKEncodedOrigin origin) => origin switch
    {
        SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom
            => (height, width),
        _ => (width, height)
    };

    private static void ApplyOriginTransform(SKCanvas canvas, int w, int h, SKEncodedOrigin origin)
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
                canvas.Translate(-w, 0);
                break;
            case SKEncodedOrigin.LeftBottom:
                canvas.Translate(0, w);
                canvas.RotateDegrees(-90);
                break;
        }
    }

    private static SKBitmap? ScaleBitmap(SKBitmap source, int targetWidth, int targetHeight)
    {
        if (source.Width == targetWidth && source.Height == targetHeight)
            return source.Copy();

        var info = new SKImageInfo(targetWidth, targetHeight, source.ColorType, source.AlphaType);
#pragma warning disable CS0618 // SkiaSharp 2.88 keeps SKFilterQuality on SKBitmap.Resize.
        return source.Resize(info, SKFilterQuality.High);
#pragma warning restore CS0618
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

    private static void WriteAtomically(string outputPath, bool replace, Action<Stream> encode)
    {
        var tempPath = outputPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var file = File.Create(tempPath))
                encode(file);
            File.Move(tempPath, outputPath, overwrite: replace);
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
