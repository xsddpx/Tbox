using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Tbox.Core;
using Tbox.Desktop.Models;
using Tbox.Desktop.Views;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(Tbox.Desktop.Tests.TestApplication))]
// Headless UI tests share one dispatcher. Parallel xUnit collections can block it while queuing the next test.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Tbox.Desktop.Tests;

public sealed class TestApplication : Application
{
    public override void Initialize()
    {
        Styles.Add(DesignTokens.CreateTheme());
        DesignTokens.Apply(false);
    }
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<TestApplication>()
        .UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public sealed class PictureTests
{
    [AvaloniaFact]
    public void CroppingOffsetRowsPreservesColorAndAlphaForRawAndDecodedPictures()
    {
        var pixels = Enumerable.Range(0, 35).SelectMany(i => new byte[] { 0, 0, 255, (byte)(32 + i * 6) }).ToArray();
        using var raw = Picture.FromPixels(pixels, 7, 5);
        using var decoded = new Picture(raw.Png);
        foreach (var source in new[] { raw, decoded })
        {
            using var crop = source.Crop(new PixelRegion(3, 2, 3, 2));
            var original = source.GetPixels();
            var expected = original.Skip((2 * 7 + 3) * 4).Take(12)
                .Concat(original.Skip((3 * 7 + 3) * 4).Take(12)).ToArray();
            Assert.Equal(expected, crop.GetPixels());
        }
    }

    [AvaloniaFact]
    public void RawPixelsDisplayAndCropWithoutEncodingAndEncodeOnlyOnDemand()
    {
        byte[] pixels = [10, 20, 30, 255, 40, 50, 60, 255, 70, 80, 90, 255, 100, 110, 120, 255];
        using var picture = Picture.FromPixels(pixels, 2, 2);
        Assert.False(picture.HasEncodedPng);
        Assert.Equal(new PixelSize(2, 2), picture.Bitmap.PixelSize);
        Assert.Equal(pixels, picture.GetPixels());
        using var crop = picture.Crop(new PixelRegion(1, 0, 1, 2));
        Assert.False(picture.HasEncodedPng);
        Assert.False(crop.HasEncodedPng);
        Assert.Equal(new byte[] { 40, 50, 60, 255, 100, 110, 120, 255 }, crop.GetPixels());
        var png = crop.Png;
        Assert.True(crop.HasEncodedPng);
        Assert.Same(png, crop.Png);
        using var decoded = new Picture(png);
        Assert.Equal(crop.GetPixels(), decoded.GetPixels());
    }

    [AvaloniaFact]
    public void OpaquePixelsRenderIdenticallyWithAndWithoutPremultipliedAlpha()
    {
        var pixels = Enumerable.Range(0, 4).SelectMany(i => new byte[] { (byte)(i * 17), (byte)(i * 31), (byte)(i * 7), 255 }).ToArray();
        using var unpremultiplied = Picture.FromPixels(pixels, 4, 1);
        using var opaque = Picture.FromPixels(pixels, 4, 1, opaque: true);
        // Premultiplication is an identity for fully opaque pixels, so declaring screen frames opaque
        // must not change a single output byte.
        Assert.Equal(unpremultiplied.GetPixels(), opaque.GetPixels());
        Assert.Equal(new PixelSize(4, 1), opaque.Bitmap.PixelSize);
    }

    [AvaloniaFact]
    public void TranslucentPixelsKeepTheirUnpremultipliedValuesThroughTheDefaultPath()
    {
        var pixels = new byte[] { 22, 31, 48, 255, 60, 70, 90, 128 };
        using var picture = Picture.FromPixels(pixels, 2, 1);
        Assert.Equal(pixels, picture.GetPixels());
        Assert.Contains(picture.GetPixels().Where((_, index) => index % 4 == 3), alpha => alpha != 255);
    }

    [AvaloniaFact]
    public void EncodingLockedCapturePixelsMatchesSavedPixelsWithAndWithoutTransparency()
    {
        var pixels = new byte[127 * 53 * 4];
        new Random(25).NextBytes(pixels);
        using var raw = Picture.FromPixels(pixels, 127, 53);
        using var transparent = raw.Clone();
        for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        using var opaque = Picture.FromPixels(pixels, 127, 53, opaque: true);
        foreach (var picture in new[] { transparent, opaque })
        {
            using var expected = new MemoryStream();
            picture.Bitmap.Save(expected);
            using var baseline = new Picture(expected.ToArray());
            using var decoded = new Picture(picture.Png);
            Assert.Equal(baseline.GetPixels(), decoded.GetPixels());
            Assert.Same(picture.Png, picture.Png);
        }
    }

    [AvaloniaFact]
    public void EncodedSnapshotNeedsNoBitmapCopyAndSurvivesClosingThePin()
    {
        var source = Picture.FromPixels([10, 20, 30, 255], 1, 1);
        var png = source.Png;
        using var snapshot = new Picture.PngSnapshot(source);
        source.Dispose();
        Assert.Same(png, snapshot.Png);
    }

    [AvaloniaFact]
    public async Task UnencodedSnapshotCanEncodeOnAWorkerAfterClosingThePin()
    {
        var source = Picture.FromPixels([10, 20, 30, 255], 1, 1);
        using var snapshot = new Picture.PngSnapshot(source);
        Assert.False(source.HasEncodedPng);
        source.Dispose();
        using var restored = new Picture(await Task.Run(() => snapshot.Png));
        Assert.Equal(new byte[] { 10, 20, 30, 255 }, restored.GetPixels());
    }

    [AvaloniaFact]
    public void PixelCloneSurvivesSourceDisposalAndDoesNotEncodeEitherImage()
    {
        var source = Picture.FromPixels([10, 20, 30, 255], 1, 1);
        using var clone = source.Clone();
        Assert.False(source.HasEncodedPng);
        Assert.False(clone.HasEncodedPng);
        source.Dispose();
        Assert.Equal(new byte[] { 10, 20, 30, 255 }, clone.GetPixels());
    }

    [AvaloniaFact]
    public void CapturedPixelsSupportInteractiveUseAndLegacyPngConsumers()
    {
        var display = new Platform.CapturedDisplay(1, -100, 0, 1, 1, [])
        { BgraPixels = [10, 20, 30, 255], PixelWidth = 1, PixelHeight = 1 };
        using var picture = display.CreatePicture();
        Assert.False(picture.HasEncodedPng);
        Assert.Equal(new byte[] { 10, 20, 30, 255 }, picture.GetPixels());
        using var legacy = new Picture(display.Png);
        Assert.Equal(picture.GetPixels(), legacy.GetPixels());
        Assert.Same(display.Png, display.Png);
    }

    [AvaloniaFact]
    public void CroppingRejectsOutOfBoundsBeforeAccessingPixels()
    {
        using var picture = DesktopController.RenderText("测试");
        Assert.Throws<ArgumentOutOfRangeException>(() => picture.Crop(new PixelRegion(-1, 0, 1, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => picture.Crop(new PixelRegion(0, 0, int.MaxValue, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => picture.Crop(new PixelRegion(0, 0, 0, 1)));
    }
    [AvaloniaFact]
    public void CroppingKeepsExactPixelsWithoutScalingOrOverlayGraphics()
    {
        using var bitmap = new WriteableBitmap(new PixelSize(6, 4), new Vector(192, 192), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var pixels = bitmap.Lock())
        {
            for (var y = 0; y < 4; y++)
            for (var x = 0; x < 6; x++)
                Marshal.Copy(new byte[] { (byte)(x * 30), (byte)(y * 40), 50, 255 }, 0, pixels.Address + y * pixels.RowBytes + x * 4, 4);
        }
        using var output = new MemoryStream(); bitmap.Save(output);
        using var original = new Picture(output.ToArray());
        using var cropped = original.Crop(new PixelRegion(2, 1, 3, 2));
        Assert.Equal(new PixelSize(3, 2), cropped.Bitmap.PixelSize);
        using var result = new WriteableBitmap(new PixelSize(3, 2), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var frame = result.Lock(); cropped.Bitmap.CopyPixels(frame, AlphaFormat.Premul);
        var firstPixel = new byte[4]; Marshal.Copy(frame.Address, firstPixel, 0, 4);
        Assert.Equal(new byte[] { 60, 40, 50, 255 }, firstPixel);
        var lastPixel = new byte[4]; Marshal.Copy(frame.Address + frame.RowBytes + 8, lastPixel, 0, 4);
        Assert.Equal(new byte[] { 120, 80, 50, 255 }, lastPixel);
    }

    [AvaloniaFact]
    public void TextCardsPreserveNewlinesAndProduceHighResolutionPng()
    {
        using var oneLine = DesktopController.RenderText("一行文字");
        using var twoLines = DesktopController.RenderText("一行文字\n第二行文字");
        Assert.Equal(1280, twoLines.Bitmap.PixelSize.Width);
        Assert.True(twoLines.Bitmap.PixelSize.Height > oneLine.Bitmap.PixelSize.Height);
        Assert.Equal(new byte[] { 137, 80, 78, 71 }, twoLines.Png[..4]);
    }

    [AvaloniaFact]
    public void OpaqueFlagPersistsAcrossCropAndClone()
    {
        var pixels = Enumerable.Repeat((byte)255, 4 * 4 * 4).ToArray();
        using var opaque = Picture.FromPixels(pixels, 4, 4, opaque: true);
        using var nonOpaque = Picture.FromPixels(pixels, 4, 4, opaque: false);
        using var cropped = opaque.Crop(new PixelRegion(0, 0, 2, 2));
        using var cloned = opaque.Clone();
        Assert.True(opaque.IsKnownOpaque);
        Assert.True(cropped.IsKnownOpaque);
        Assert.True(cloned.IsKnownOpaque);
        Assert.False(nonOpaque.IsKnownOpaque);
    }

    [AvaloniaFact]
    public void ClonePreservesAlreadyEncodedPngWithoutReencoding()
    {
        using var source = Picture.FromPixels([10, 20, 30, 255], 1, 1, opaque: true);
        var png = source.Png;
        using var cloned = source.Clone();
        Assert.True(cloned.HasEncodedPng);
        Assert.Same(png, cloned.Png);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference<Picture> RenderMosaicAndDisposeOriginal(MosaicAnnotationCommand command)
    {
        var pixels = Enumerable.Repeat((byte)200, 16 * 16 * 4).ToArray();
        var original = Picture.FromPixels(pixels, 16, 16, opaque: true);
        var weak = new WeakReference<Picture>(original);
        using var rendered = AnnotationRenderer.Render(original, new PixelRegion(0, 0, 16, 16), [command]);
        original.Dispose();
        return weak;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static bool IsAlive(WeakReference<Picture> weak) => weak.TryGetTarget(out _);

    [AvaloniaFact]
    public void MosaicCacheDoesNotStronglyPinDisposedOriginalPicture()
    {
        var mosaic = new MosaicAnnotationCommand(
            [new AnnotationPoint(2, 2), new AnnotationPoint(6, 6)],
            new AnnotationStyle(0xFF000000, 6, 16),
            blockSizePixels: 4);

        var weakOriginal = RenderMosaicAndDisposeOriginal(mosaic);
        for (var i = 0; i < 4; i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            if (!IsAlive(weakOriginal)) break;
        }
        Assert.False(IsAlive(weakOriginal));
        GC.KeepAlive(mosaic);
    }

    [AvaloniaFact]
    public void ZoomAroundHandlesZeroSizeBoundsWithoutNaN()
    {
        var result = PinnedWindow.ZoomAround(new Platform.DesktopPlacement(10, 20, 0, 0), new Point(15, 25), 100, 80);
        Assert.True(double.IsFinite(result.Left));
        Assert.True(double.IsFinite(result.Top));
        Assert.Equal(100, result.Width);
        Assert.Equal(80, result.Height);
    }
}
