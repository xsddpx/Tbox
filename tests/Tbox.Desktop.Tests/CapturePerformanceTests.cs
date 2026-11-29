using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Headless.XUnit;
using Tbox.Desktop.Models;
using Xunit;

namespace Tbox.Desktop.Tests;

public sealed class CapturePerformanceTests
{
    [AvaloniaFact]
    public void ComparePngRoundTripWithDirectPixelPresentationWhenRequested()
    {
        // Opt-in local benchmark; no timing thresholds or screen/personal data in normal CI tests.
        var reportPath = Environment.GetEnvironmentVariable("TBOX_CAPTURE_BENCHMARK");
        if (string.IsNullOrEmpty(reportPath)) return;
        var results = new List<object>();
        foreach (var (width, height) in new[] { (1920, 1080), (3840, 2160) })
        {
            var pixels = new byte[width * height * 4];
            new Random(42).NextBytes(pixels);
            for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            Action roundTrip = () =>
            {
                using var raw = Picture.FromPixels(pixels, width, height);
                using var decoded = new Picture(raw.Png);
                Assert.Equal(width, decoded.Bitmap.PixelSize.Width);
            };
            Action direct = () =>
            {
                using var picture = Picture.FromPixels(pixels, width, height);
                Assert.False(picture.HasEncodedPng);
                Assert.Equal(width, picture.Bitmap.PixelSize.Width);
            };
            roundTrip(); direct();
            results.Add(new { width, height, iterations = 7, pngRoundTrip = Measure(roundTrip), directPixels = Measure(direct) });
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        File.WriteAllText(reportPath, JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
    }

    [AvaloniaFact]
    public void CompareFullAndBoundedLongCapturePreviewWhenRequested()
    {
        var reportPath = Environment.GetEnvironmentVariable("TBOX_LONG_PREVIEW_BENCHMARK");
        if (string.IsNullOrEmpty(reportPath)) return;
        const int width = 2000;
        const int height = 10_000;
        var buffer = new LongCaptureBuffer(width, height);
        var pixels = new byte[width * height * 4];
        new Random(42).NextBytes(pixels);
        buffer.Add(pixels);
        Action full = () =>
        {
            using var preview = Picture.FromPixels(buffer.Complete(), width, height);
            Assert.Equal(height, preview.Bitmap.PixelSize.Height);
        };
        Action bounded = () =>
        {
            var previewPixels = buffer.CreatePreview(270, 1080);
            using var preview = Picture.FromPixels(previewPixels.Pixels, previewPixels.Width, previewPixels.Height);
            Assert.Equal(1080, preview.Bitmap.PixelSize.Height);
        };
        full(); bounded();
        var result = new { width, height, full = Measure(full), bounded = Measure(bounded) };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        File.WriteAllText(reportPath, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
    }

    [AvaloniaFact]
    public void CompareUnpremultipliedAndOpaqueFullScreenDrawWhenRequested()
    {
        // Opt-in local benchmark: does declaring screen frames opaque change the draw cost?
        var reportPath = Environment.GetEnvironmentVariable("TBOX_DRAW_BENCHMARK");
        if (string.IsNullOrEmpty(reportPath)) return;
        const int width = 3024, height = 1964;
        var pixels = new byte[width * height * 4];
        new Random(11).NextBytes(pixels);
        for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        using var unpremultiplied = Picture.FromPixels(pixels, width, height);
        using var opaque = Picture.FromPixels(pixels, width, height, opaque: true);
        Action drawUnpremultiplied = () => Draw(unpremultiplied, width, height);
        Action drawOpaque = () => Draw(opaque, width, height);
        drawUnpremultiplied(); drawOpaque();
        var result = new { width, height, iterations = 7,
            unpremultiplied = Measure(drawUnpremultiplied), opaque = Measure(drawOpaque) };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        File.WriteAllText(reportPath, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void Draw(Picture picture, int width, int height)
    {
        using var target = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
        using var context = target.CreateDrawingContext();
        context.DrawImage(picture.Bitmap, new Rect(0, 0, width, height));
    }

    private static object Measure(Action action)
    {
        var times = new List<double>();
        var allocations = new List<long>();
        for (var i = 0; i < 7; i++)
        {
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var timer = Stopwatch.StartNew();
            action();
            times.Add(timer.Elapsed.TotalMilliseconds);
            allocations.Add(GC.GetAllocatedBytesForCurrentThread() - allocated);
        }
        times.Sort(); allocations.Sort();
        return new { medianMs = times[3], maxMs = times[^1], medianManagedBytes = allocations[3] };
    }
}
