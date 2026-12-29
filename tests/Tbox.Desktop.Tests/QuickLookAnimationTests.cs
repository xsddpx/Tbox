using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using SkiaSharp;
using Tbox.Core;
using Tbox.Desktop.Models;
using Tbox.Desktop.Views;
using Xunit;

namespace Tbox.Desktop.Tests;

public sealed class QuickLookAnimationTests
{
    private static (byte R, byte G, byte B, byte A) Pixel(Bitmap bitmap, int x, int y)
    {
        using var pixels = Assert.IsType<WriteableBitmap>(bitmap).Lock();
        var offset = y * pixels.RowBytes + x * 4;
        return (Marshal.ReadByte(pixels.Address, offset + 2), Marshal.ReadByte(pixels.Address, offset + 1),
            Marshal.ReadByte(pixels.Address, offset), Marshal.ReadByte(pixels.Address, offset + 3));
    }

    [AvaloniaFact]
    public async Task TwoSecondFullHdWebpStreamsAcrossALoopAndStopsWhenClosed()
    {
        var folder = Directory.CreateTempSubdirectory("tbox-quicklook-large-");
        try
        {
            var path = Path.Combine(folder.FullName, "1080p.webp");
            using (var pixels = new SKBitmap(1920, 1080))
            using (var output = File.Create(path))
                new WebpAnimation(new byte[6], Enumerable.Repeat(40, 50).ToArray()).Write(output, new(1920, 1080), 100,
                    i => { pixels.Erase(i % 2 == 0 ? SKColors.Red : SKColors.Blue); return pixels; });

            using (var sequence = QuickLookAnimation.Open(path, 1920, 1080, 1, default)!)
            {
                Assert.Equal(3, sequence.BufferCount);
                var seen = new HashSet<Bitmap>();
                for (var i = 0; i < 52; i++)
                {
                    var frame = i == 0 ? sequence.First : await sequence.NextAsync(default);
                    Assert.Equal(40, frame.Duration.TotalMilliseconds);
                    Assert.InRange(frame.Bitmap.PixelSize.Width, 1000, 1536);
                    var sample = Pixel(frame.Bitmap, 100, 100);
                    Assert.Equal(255, sample.A);
                    Assert.True(i % 2 == 0 ? sample.R > 240 : sample.B > 240);
                    seen.Add(frame.Bitmap);
                }
                Assert.Equal(3, seen.Count);
            }

            var context = new QuickLookContext(new FakeQuickLook(), 1, 1920, 1080, () => throw new NotSupportedException(), new());
            using var preview = new QuickLookImage(path, context);
            await preview.MeasureAsync(default);
            await preview.LoadAsync(default);
            var image = Assert.IsType<Image>(Assert.Single(Assert.IsType<Panel>(preview.View).Children));
            var first = Assert.IsType<WriteableBitmap>(image.Source);
            Assert.False(preview.Playback.IsCompleted);
            preview.SetMinimized(true);
            var changes = 0;
            image.PropertyChanged += (_, e) => { if (e.Property == Image.SourceProperty) changes++; };
            await Task.Delay(160);
            Assert.Equal(0, changes);
            Assert.Same(first, image.Source);
            preview.SetMinimized(false);
            for (var i = 0; i < 200 && image.Source == first; i++) await Task.Delay(10);
            Assert.NotNull(image.Source);
            Assert.NotSame(first, image.Source);
            preview.SetMinimized(true);
            await Task.Delay(100);
            preview.Dispose();
            await preview.Playback.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Null(image.Source);
            using var unlocked = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally { folder.Delete(true); }
    }

    [AvaloniaFact]
    public async Task TransparentPartialUpdatesKeepTheirBaseAndRestartOnTheFirstFrame()
    {
        var folder = Directory.CreateTempSubdirectory("tbox-quicklook-partial-");
        try
        {
            var path = Path.Combine(folder.FullName, "update.webp");
            var bytes = Convert.FromBase64String(
                "UklGRo4AAABXRUJQVlA4WAoAAAASAAAABwAABQAAQU5JTQYAAAD/////AABBTk1GLAAAAAAAAAAAAAcAAAUAAMgAAAJWUDhM" +
                "FAAAAC8HQAEQBxD9jwIGAILwv20iov8hQU5NRi4AAAAAAAAAAAAHAAAFAADIAAAAVlA4TBUAAAAvB0ABAAdQwOh//wMAQfjfNhHR/xAA");
            bytes[24] = 15; // A 16 x 6 canvas, with the second 8 x 6 patch on the right.
            bytes[104] = 4;
            bytes[64] = 40;
            bytes[116] = 175;
            File.WriteAllBytes(path, bytes);
            using var sequence = QuickLookAnimation.Open(path, 1920, 1080, 1, default)!;
            Assert.Equal(2, sequence.BufferCount);
            var first = sequence.First;
            Assert.Equal(40, first.Duration.TotalMilliseconds);
            Assert.Equal(0, Pixel(first.Bitmap, 12, 2).A);
            var second = await sequence.NextAsync(default);
            Assert.Equal(175, second.Duration.TotalMilliseconds);
            var left = Pixel(second.Bitmap, 2, 2);
            Assert.InRange((int)left.A, 127, 129);
            Assert.Equal(left, Pixel(first.Bitmap, 2, 2));
            Assert.True(Pixel(second.Bitmap, 12, 2).B > 240);
            var wrapped = await sequence.NextAsync(default);
            Assert.Same(first.Bitmap, wrapped.Bitmap);
            Assert.Equal(0, Pixel(wrapped.Bitmap, 12, 2).A);
        }
        finally { folder.Delete(true); }
    }
}
