using SkiaSharp;
using Tbox.Core;

namespace Tbox.Desktop.Models;

// A preview owns its pixels. Never keep the decoder (or an open file) attached to a card.
internal sealed record ShelfPreview(Picture Picture, string Detail, TimeSpan Duration = default) : IDisposable
{
    public void Dispose() => Picture.Dispose();
}

internal static class ShelfMedia
{
    // Decode the opened version of a file. Explorer can rename or replace it while
    // a thumbnail is in flight, but cannot change the bytes under this decoder.
    internal static FileStream OpenSource(string path) =>
        File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

    public static bool IsAnimatedWebP(string path)
    {
        if (!path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)) return false;
        using var input = OpenSource(path);
        Span<byte> header = stackalloc byte[21];
        if (input.Length < header.Length) return false;
        input.ReadExactly(header);
        return header[..4].SequenceEqual("RIFF"u8) && header[8..16].SequenceEqual("WEBPVP8X"u8) && (header[20] & 2) != 0;
    }

    public static async Task<ShelfPreview> PreviewAsync(ShelfItem item, CaptureCache cache, int edge, CancellationToken token)
    {
        var path = item.FilePath ?? throw new InvalidDataException("没有可读取的素材。");
        token.ThrowIfCancellationRequested();
        if (item.Kind == ShelfKind.Video)
        {
            using var workspace = new RecordingWorkspace();
            var movie = await VideoConversionSource.OpenAsync(path, workspace, token);
            var size = Fit(movie.Size.Width, movie.Size.Height, edge);
            var position = TimeSpan.FromSeconds(Math.Min(.15, movie.Duration.TotalSeconds / 4));
            var pixels = await RecordingExporter.ReadFrameAsync(movie.Path, position, size, token);
            token.ThrowIfCancellationRequested();
            var fps = movie.FramesPerSecond > 0 ? $"   ·   {movie.FramesPerSecond:0.##} FPS" : "";
            return new(Picture.FromPixels(pixels, size.Width, size.Height, opaque: true),
                $"{movie.Size.Width} × {movie.Size.Height}   ·   {movie.Duration.TotalSeconds:0.0} s{fps}", movie.Duration);
        }
        using Stream stream = item.Capture ? new MemoryStream(cache.ReadCapture(path), false) : OpenSource(path);
        return DecodeImage(stream, item, edge, token);
    }

    internal static VideoSize Fit(int width, int height, int edge)
    {
        var scale = Math.Min(1d, edge / (double)Math.Max(width, height));
        return new(Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    // Apply the same EXIF transform as the batch exporter. For formats that support scaled
    // decoding, avoid expanding the full image just to paint a small thumbnail.
    private static ShelfPreview DecodeImage(Stream input, ShelfItem item, int edge, CancellationToken token)
    {
        using var codec = SKCodec.Create(input) ?? throw new InvalidDataException("无法读取图片。");
        var info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0) throw new InvalidDataException("无法读取图片尺寸。");
        var (width, height) = ImageResizer.OrientSize(info.Width, info.Height, codec.EncodedOrigin);
        var target = Fit(width, height, edge);
        var dimensions = codec.GetScaledDimensions(Math.Min(1f, (float)edge / Math.Max(width, height)));
        if ((long)dimensions.Width * dimensions.Height > 80_000_000)
            throw new InvalidDataException("这张图片过大，请在图片缩放工作区处理。");
        token.ThrowIfCancellationRequested();
        var scaled = new SKImageInfo(dimensions.Width, dimensions.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var decoded = new SKBitmap(scaled);
        if (codec.GetPixels(scaled, decoded.GetPixels()) != SKCodecResult.Success) throw new InvalidDataException("图片不完整或格式不受支持。");
        token.ThrowIfCancellationRequested();
        var (w, h) = ImageResizer.OrientSize(decoded.Width, decoded.Height, codec.EncodedOrigin);
        using var frame = new SKBitmap(target.Width, target.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(frame))
        using (var paint = new SKPaint { FilterQuality = SKFilterQuality.Medium })
        {
            canvas.Clear(SKColors.Transparent);
            canvas.Scale(target.Width / (float)w, target.Height / (float)h);
            ImageResizer.ApplyOriginTransform(canvas, decoded.Width, decoded.Height, codec.EncodedOrigin);
            canvas.DrawBitmap(decoded, 0, 0, paint);
        }
        var format = Path.GetExtension(item.Name).TrimStart('.').ToUpperInvariant();
        var label = item.Kind == ShelfKind.Animation ? $"动态 {format}" : format;
        var picture = Picture.FromPremultipliedPixels(frame.Bytes, target.Width, target.Height);
        if (item.Capture) picture.CachePath = item.FilePath;
        return new(picture, $"{width} × {height}   ·   {label}");
    }
}
