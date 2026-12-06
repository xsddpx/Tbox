using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Tbox.Core;

namespace Tbox.Desktop.Models;

public sealed class Picture : IDisposable
{
    private byte[]? _png;
    public byte[] Png
    {
        get
        {
            if (_png is not null) return _png;
            using var output = new MemoryStream();
            Bitmap.Save(output);
            return _png = output.ToArray();
        }
    }
    internal bool HasEncodedPng => _png is not null;
    internal bool IsKnownOpaque { get; private set; }
    public Bitmap Bitmap { get; }
    public string? CachePath { get; set; }
    private byte[]? _pixels;

    public Picture(byte[] png)
    {
        _png = png;
        Bitmap = new Bitmap(new MemoryStream(png, writable: false));
    }

    private Picture(Bitmap bitmap, bool isKnownOpaque = false)
    {
        Bitmap = bitmap;
        IsKnownOpaque = isKnownOpaque;
    }

    internal Picture Clone() => new Picture(CopyBitmap(Bitmap), IsKnownOpaque) { CachePath = CachePath };

    internal static Picture FromBitmap(Bitmap source) => new(CopyBitmap(source));

    private static Bitmap CopyBitmap(Bitmap source)
    {
        var bitmap = new WriteableBitmap(source.PixelSize, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        try
        {
            using (var target = bitmap.Lock()) source.CopyPixels(target, AlphaFormat.Premul);
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    public Picture Crop(PixelRegion region)
    {
        if (region.Left < 0 || region.Top < 0 || region.Width <= 0 || region.Height <= 0 ||
            (long)region.Left + region.Width > Bitmap.PixelSize.Width ||
            (long)region.Top + region.Height > Bitmap.PixelSize.Height)
            throw new ArgumentOutOfRangeException(nameof(region));
        if (Bitmap.Format is { } format && (format == PixelFormat.Bgra8888 || format == PixelFormat.Rgba8888) &&
            Bitmap.AlphaFormat is { } alpha)
        {
            try { return CopyRegion(Bitmap, region, format, alpha, IsKnownOpaque); }
            catch (NotSupportedException) { /* A transcoded bitmap may only support full-frame conversion. */ }
        }
        using var converted = CopyBitmap(Bitmap);
        return CopyRegion(converted, region, PixelFormat.Bgra8888, AlphaFormat.Premul, IsKnownOpaque);
    }

    private static Picture CopyRegion(Bitmap bitmap, PixelRegion region, PixelFormat format, AlphaFormat alpha, bool isKnownOpaque)
    {
        var target = new WriteableBitmap(new PixelSize(region.Width, region.Height), new Vector(96, 96), format, alpha);
        try
        {
            using (var frame = target.Lock())
                bitmap.CopyPixels(new PixelRect(region.Left, region.Top, region.Width, region.Height),
                    frame.Address, checked(frame.RowBytes * region.Height), frame.RowBytes);
            return new Picture(target, isKnownOpaque);
        }
        catch { target.Dispose(); throw; }
    }

    public void Dispose() => Bitmap.Dispose();

    public static Picture FromPixels(byte[] pixels, int width, int height) => FromPixels(pixels, width, height, opaque: false);

    // Screen and video frames are fully opaque. Declaring that lets the bitmap use premultiplied alpha,
    // which is what the compositor draws with; an unpremultiplied bitmap needs a per-pixel conversion.
    public static Picture FromPixels(byte[] pixels, int width, int height, bool opaque)
    {
        if (width < 1 || height < 1 || pixels.LongLength != (long)width * height * 4)
            throw new ArgumentException("图像尺寸与像素数据不匹配。");
        var format = opaque ? AlphaFormat.Premul : AlphaFormat.Unpremul;
        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, format);
        try
        {
            using (var target = bitmap.Lock())
            {
                var rowBytes = checked(width * 4);
                unsafe
                {
                    fixed (byte* srcBase = pixels)
                    {
                        var dstBase = (byte*)target.Address;
                        if (target.RowBytes == rowBytes)
                        {
                            var totalBytes = (long)rowBytes * height;
                            Buffer.MemoryCopy(srcBase, dstBase, totalBytes, totalBytes);
                        }
                        else
                        {
                            for (var y = 0; y < height; y++)
                                Buffer.MemoryCopy(srcBase + (long)y * rowBytes, dstBase + (long)y * target.RowBytes, target.RowBytes, rowBytes);
                        }
                    }
                }
            }
            return new Picture(bitmap, opaque);
        }
        catch { bitmap.Dispose(); throw; }
    }

    public byte[] GetPixels() => _pixels ??= CopyPixels();

    internal byte[] CopyPixels()
    {
        using var decoded = new WriteableBitmap(Bitmap.PixelSize, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using var frame = decoded.Lock();
        Bitmap.CopyPixels(frame, AlphaFormat.Unpremul);
        var width = Bitmap.PixelSize.Width;
        var height = Bitmap.PixelSize.Height;
        var stride = checked(width * 4);
        var pixels = GC.AllocateUninitializedArray<byte>(checked(stride * height));
        unsafe
        {
            fixed (byte* dstBase = pixels)
            {
                var srcBase = (byte*)frame.Address;
                if (frame.RowBytes == stride)
                {
                    var totalBytes = (long)stride * height;
                    Buffer.MemoryCopy(srcBase, dstBase, totalBytes, totalBytes);
                }
                else
                {
                    for (var y = 0; y < height; y++)
                        Buffer.MemoryCopy(srcBase + (long)y * frame.RowBytes, dstBase + (long)y * stride, stride, stride);
                }
            }
        }
        return pixels;
    }
}
