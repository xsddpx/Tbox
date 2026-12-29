using System.Diagnostics;
using SkiaSharp;
using Tbox.Core;

namespace Tbox.Desktop.Models;

// A silent, bounded preview for a single foreground card. The consumer presents each
// frame before the buffer is reused. No queue of decoded frames or temporary movie.
internal static class ShelfPlayback
{
    internal const int Rate = 20;
    internal static async Task PlayAsync(ShelfItem item, VideoSize size, TimeSpan start,
        Func<byte[], TimeSpan, Task> present, CancellationToken token)
    {
        var path = item.FilePath ?? throw new InvalidOperationException();
        if (item.Kind == ShelfKind.Animation)
        {
            await PlayAnimationAsync(path, size, start, present, token);
            return;
        }

        var timer = new Stopwatch();
        long frame = 0;
        await RecordingExporter.ReadPreviewAsync(path, size, start, Rate, async buffer =>
        {
            if (!timer.IsRunning) timer.Start();
            var at = TimeSpan.FromSeconds(frame++ / (double)Rate);
            var wait = at - timer.Elapsed;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, token);
            token.ThrowIfCancellationRequested();
            await present(buffer, start + at);
        }, token);
    }

    private static async Task PlayAnimationAsync(string path, VideoSize size, TimeSpan start,
        Func<byte[], TimeSpan, Task> present, CancellationToken token)
    {
        using var codec = SKCodec.Create(path) ?? throw new InvalidDataException("无法预览动图。");
        if (codec.FrameCount <= 1) return;
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        if ((long)info.Width * info.Height > 16_000_000 || codec.FrameCount > 3600)
            throw new InvalidDataException("动图过大，已暂停自动播放。");
        using var source = new SKBitmap(info);
        using var scaled = new SKBitmap(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var buffer = new byte[scaled.ByteCount];
        var frames = codec.FrameInfo;
        if (frames.Length == 0) return;
        var duration = frames.Sum(f => (long)Math.Max(10, f.Duration));
        var skip = duration == 0 ? 0 : (long)start.TotalMilliseconds % duration;
        var timer = new Stopwatch();
        var next = 0L;
        while (true)
        {
            var position = 0L;
            for (var i = 0; i < frames.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var prior = i > 0 && frames[i].RequiredFrame >= 0 &&
                    frames[i - 1].DisposalMethod != SKCodecAnimationDisposalMethod.RestorePrevious ? i - 1 : -1;
                if (prior < 0) source.Erase(SKColors.Transparent);
                if (codec.GetPixels(info, source.GetPixels(), new SKCodecOptions(i, prior)) != SKCodecResult.Success)
                    throw new InvalidDataException("动图帧不完整。");
                var at = position;
                position += Math.Max(10, frames[i].Duration);
                if (position <= skip) continue;
                if (!timer.IsRunning) timer.Start();
                var delay = next - timer.ElapsedMilliseconds;
                if (delay > 0) await Task.Delay((int)Math.Min(int.MaxValue, delay), token);
                if (!source.ScalePixels(scaled, SKFilterQuality.Low)) throw new InvalidDataException("动图缩放失败。");
                scaled.GetPixelSpan().CopyTo(buffer);
                await present(buffer, TimeSpan.FromMilliseconds(at));
                next = Math.Max(next + position - Math.Max(skip, at), timer.ElapsedMilliseconds);
            }
            skip = 0;
        }
    }
}
