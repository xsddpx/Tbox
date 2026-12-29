using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;
using Tbox.Core;

namespace Tbox.Desktop.Models;

// Only one frame is decoded ahead of the UI. Small animations can reuse a complete loop;
// larger ones cycle through three display buffers and a single full-size composition surface.
internal sealed class QuickLookAnimation : IDisposable
{
    internal readonly record struct Frame(Bitmap Bitmap, TimeSpan Duration);
    private const long MaximumBytes = 384L * 1024 * 1024;
    private const long LoopCacheBytes = 64L * 1024 * 1024;
    private readonly Stream _input;
    private readonly SKCodec _codec;
    private readonly SKCodecFrameInfo[] _frames;
    private readonly SKBitmap _composite;
    private readonly SKImageInfo _preview;
    private readonly WriteableBitmap?[] _buffers;
    private readonly bool _cacheLoop;
    private int _next;
    private int _slot;
    private bool _decoderReleased;

    private QuickLookAnimation(Stream input, SKCodec codec, SKImageInfo source, SKImageInfo preview, bool cacheLoop)
    {
        _input = input;
        _codec = codec;
        _frames = codec.FrameInfo;
        _preview = preview;
        _cacheLoop = cacheLoop;
        _buffers = new WriteableBitmap?[cacheLoop ? _frames.Length : 3];
        _composite = new SKBitmap(source);
    }

    public int BufferCount => _buffers.Length;
    public Frame First { get; private set; }

    public static QuickLookAnimation? Open(string path, int monitorWidth, int monitorHeight, double scale, CancellationToken token)
    {
        var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        SKCodec? codec = null;
        QuickLookAnimation? sequence = null;
        try
        {
            codec = SKCodec.Create(input);
            if (codec is null || codec.FrameCount < 2) return null;
            var width = codec.Info.Width;
            var height = codec.Info.Height;
            if (width <= 0 || height <= 0 || (long)width * height >= MaximumBytes / 4) return null;
            var sourceBytes = (long)width * height * 4;
            var window = QuickLookPolicy.WindowSize((width, height), false, monitorWidth, monitorHeight, scale);
            var fit = Math.Min(window.Width / width, (window.Height - QuickLookPolicy.TitleBarHeight) / height) * scale;
            var ratio = Math.Min(1, Math.Min(fit, Math.Sqrt((MaximumBytes - sourceBytes) / (3.0 * sourceBytes))));
            var source = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            var preview = new SKImageInfo(Math.Max(1, (int)(width * ratio)), Math.Max(1, (int)(height * ratio)),
                source.ColorType, source.AlphaType);
            if (sourceBytes + 3L * preview.BytesSize > MaximumBytes) return null;
            var cacheLoop = codec.FrameCount <= 256 &&
                (long)preview.BytesSize * codec.FrameCount <= Math.Min(LoopCacheBytes, MaximumBytes - sourceBytes);
            token.ThrowIfCancellationRequested();
            sequence = new QuickLookAnimation(input, codec, source, preview, cacheLoop);
            sequence.First = sequence.DecodeNext(token);
            return sequence;
        }
        catch
        {
            sequence?.Dispose();
            throw;
        }
        finally
        {
            if (sequence is null) { codec?.Dispose(); input.Dispose(); }
        }
    }

    public Task<Frame> NextAsync(CancellationToken token)
    {
        if (_cacheLoop && _buffers[_next] is { } ready)
            return Task.FromResult(Advance(ready));
        return Task.Run(() =>
        {
            var frame = DecodeNext(token);
            if (_cacheLoop && _next == 0) ReleaseDecoder();
            return frame;
        }, token);
    }

    private Frame DecodeNext(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        // The last composited canvas is valid until a GIF requests restore-to-previous.
        // In that case let Skia reconstruct the required frame, including any transparency.
        var prior = _next > 0 && _frames[_next].RequiredFrame >= 0 &&
            _frames[_next - 1].DisposalMethod != SKCodecAnimationDisposalMethod.RestorePrevious ? _next - 1 : -1;
        if (prior < 0) _composite.Erase(SKColors.Transparent);
        if (_codec.GetPixels(_composite.Info, _composite.GetPixels(), new SKCodecOptions(_next, prior)) != SKCodecResult.Success)
            throw new InvalidDataException($"无法读取动图的第 {_next + 1} 帧。");
        token.ThrowIfCancellationRequested();
        var bitmap = _buffers[_slot] ??= new WriteableBitmap(new PixelSize(_preview.Width, _preview.Height),
            new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var target = bitmap.Lock();
        using var destination = new SKPixmap(_preview, target.Address, target.RowBytes);
        using var pixels = _composite.PeekPixels();
        if (!pixels.ScalePixels(destination, SKFilterQuality.Low))
            throw new InvalidDataException("无法缩放动图预览。");
        return Advance(bitmap);
    }

    private Frame Advance(Bitmap bitmap)
    {
        var duration = _frames[_next].Duration;
        _next = (_next + 1) % _frames.Length;
        _slot = (_slot + 1) % _buffers.Length;
        // Keep the existing preview compatibility rule separate from video conversion timing.
        return new Frame(bitmap, TimeSpan.FromMilliseconds(duration <= 10 ? 100 : duration));
    }

    private void ReleaseDecoder()
    {
        if (_decoderReleased) return;
        _decoderReleased = true;
        _composite.Dispose();
        _codec.Dispose();
        _input.Dispose();
    }

    public void Dispose()
    {
        foreach (var bitmap in _buffers) bitmap?.Dispose();
        ReleaseDecoder();
    }
}
