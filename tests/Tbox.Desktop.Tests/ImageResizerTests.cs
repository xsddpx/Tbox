using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using Tbox.Core;
using Tbox.Desktop.Models;
using Tbox.Desktop.Views;
using Xunit;

namespace Tbox.Desktop.Tests;

public sealed class ImageResizerTests
{
    [Theory]
    [InlineData(1920, 1080, 50, false, 1)]
    [InlineData(3840, 2160, 50, false, 1)]
    [InlineData(6000, 4000, 50, false, 2)]
    [InlineData(6000, 4000, 50, true, 4)]
    [InlineData(4096, 4096, 100, false, 1)]
    [InlineData(4096, 4096, 200, false, 4)]
    [InlineData(16384, 16384, 10, false, 4)]
    public void ResizeConcurrencyAccountsForSourceOrientationAndTarget(int width, int height, int percentage,
        bool oriented, int expected)
    {
        var item = new ImageQueueItem("image.png", "image.png", width, height, 1024, oriented);
        Assert.Equal(expected, ImageResizer.RequiredSlots(item, new(Percentage: percentage)));
    }

    [Fact]
    public async Task MixedSizeQueueCompletesInInputOrderAndCanCancelWhileWaitingForMemory()
    {
        var folder = Directory.CreateTempSubdirectory("tbox-resize-budget-");
        try
        {
            var items = Enumerable.Range(0, 12).Select(index =>
            {
                var path = Path.Combine(folder.FullName, $"{index}.png");
                CreateTestPng(path, 64, 48);
                // Simulate a large source replaced by a smaller one after adding it to the queue.
                var item = ImageResizer.TryReadItem(path)!;
                return index % 2 == 0 ? item with { Width = 12000, Height = 8000 } : item;
            }).ToArray();
            using var stop = new CancellationTokenSource();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ImageResizer.ResizeBatchAsync(items, new(),
                new CancelBatch(stop), stop.Token).WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Empty(Directory.EnumerateFiles(folder.FullName, "*.tmp", SearchOption.AllDirectories));
            var results = await ImageResizer.ResizeBatchAsync(items, new()).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(items.Select(item => item.SourcePath), results.Select(result => result.SourcePath));
            Assert.All(results, result =>
            {
                Assert.True(result.Succeeded, result.ErrorMessage);
                Assert.Equal(new ImagePixelSize(32, 24), result.TargetSize);
            });
        }
        finally { folder.Delete(true); }
    }

    private sealed class CancelBatch(CancellationTokenSource stop) : IProgress<ImageBatchProgress>
    {
        public void Report(ImageBatchProgress value) => stop.Cancel();
    }

    [Fact]
    public void FolderCollectionDoesNotRevisitAParentThroughALink()
    {
        if (OperatingSystem.IsWindows()) return; // A symlink requires developer mode or an elevated test process.
        var folder = Directory.CreateTempSubdirectory("tbox-resize-link-");
        try
        {
            var nested = folder.CreateSubdirectory("nested");
            var image = Path.Combine(nested.FullName, "sample.png");
            CreateTestPng(image, 2, 2);
            Directory.CreateSymbolicLink(Path.Combine(nested.FullName, "parent"), folder.FullName);
            Assert.Equal(image, Assert.Single(ImageResizer.CollectImageFiles([folder.FullName])));
        }
        finally { folder.Delete(true); }
    }

    // Two synthetic 8x6 frames (half-transparent red, then opaque blue), 200 ms each.
    private static byte[] AnimatedWebp() => Convert.FromBase64String(
        "UklGRo4AAABXRUJQVlA4WAoAAAASAAAABwAABQAAQU5JTQYAAAD/////AABBTk1GLAAAAAAAAAAAAAcAAAUAAMgAAAJWUDhM" +
        "FAAAAC8HQAEQBxD9jwIGAILwv20iov8hQU5NRi4AAAAAAAAAAAAHAAAFAADIAAAAVlA4TBUAAAAvB0ABAAdQwOh//wMAQfjfNhHR/xAA");

    [Theory]
    [InlineData(1, "RGBW")]
    [InlineData(2, "GRWB")]
    [InlineData(3, "WBGR")]
    [InlineData(4, "BWRG")]
    [InlineData(5, "RBGW")]
    [InlineData(6, "BRWG")]
    [InlineData(7, "WGBR")]
    [InlineData(8, "GWRB")]
    public async Task EveryExifOrientationPlacesAllFourCornersInsideTheOutput(int orientation, string expected)
    {
        var folder = Directory.CreateTempSubdirectory("tbox-exif-");
        try
        {
            using var pic = new SKBitmap(128, 64);
            using var canvas = new SKCanvas(pic);
            using var paint = new SKPaint();
            SKColor[] colors = [SKColors.Red, SKColors.Lime, SKColors.Blue, SKColors.White];
            for (var i = 0; i < 4; i++)
            {
                paint.Color = colors[i];
                canvas.DrawRect(i % 2 * 64, i / 2 * 32, 64, 32, paint);
            }
            canvas.Flush();
            using var jpeg = pic.Encode(SKEncodedImageFormat.Jpeg, 100);
            var raw = jpeg.ToArray();
            var exif = Convert.FromHexString($"FFE1002245786966000049492A000800000001001201030001000000{orientation:X2}00000000000000");
            var source = Path.Combine(folder.FullName, "image.jpg");
            File.WriteAllBytes(source, [.. raw[..2], .. exif, .. raw[2..]]);
            foreach (var options in new[] { new ImageResizeOptions(OutputFormat: ImageOutputFormat.Png),
                         new ImageResizeOptions(Destination: ImageOutputDestination.OverwriteOriginal, Quality: 100) })
            {
                var result = Assert.Single(await ImageResizer.ResizeBatchAsync([ImageResizer.TryReadItem(source)!], options));
                Assert.True(result.Succeeded, result.ErrorMessage);
                using var output = SKBitmap.Decode(result.OutputPath);
                Assert.Equal(orientation >= 5 ? (32, 64) : (64, 32), (output.Width, output.Height));
                for (var i = 0; i < 4; i++)
                {
                    var color = output.GetPixel((2 * (i % 2) + 1) * output.Width / 4, (2 * (i / 2) + 1) * output.Height / 4);
                    var wanted = colors["RGBW".IndexOf(expected[i])];
                    Assert.Equal(255, color.Alpha);
                    Assert.InRange(Math.Abs(color.Red - wanted.Red), 0, 10);
                    Assert.InRange(Math.Abs(color.Green - wanted.Green), 0, 10);
                    Assert.InRange(Math.Abs(color.Blue - wanted.Blue), 0, 10);
                }
            }
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData(16383, 2)]
    [InlineData(16384, 2)]
    [InlineData(2, 16384)]
    public async Task WebpDimensionsMatchPreviewAtTheEncoderLimit(int width, int height)
    {
        var folder = Directory.CreateTempSubdirectory("tbox-webp-limit-");
        try
        {
            var source = Path.Combine(folder.FullName, "test.png");
            CreateTestPng(source, 8, 4);
            var options = new ImageResizeOptions(ImageResizeMode.Dimensions, TargetWidth: width, TargetHeight: height,
                KeepAspectRatio: false, OutputFormat: ImageOutputFormat.Webp);
            var preview = ImageResizePolicy.CalculateTargetSize(8, 4, options, source);
            Assert.Equal(Math.Min(width, 16383), preview.Width);
            Assert.Equal(Math.Min(height, 16383), preview.Height);
            var result = Assert.Single(await ImageResizer.ResizeBatchAsync([ImageResizer.TryReadItem(source)!], options));
            Assert.True(result.Succeeded, result.ErrorMessage);
            using var output = SKBitmap.Decode(result.OutputPath);
            Assert.Equal((preview.Width, preview.Height), (output.Width, output.Height));
            var original = options with { OutputFormat = ImageOutputFormat.KeepOriginal };
            var fromWebp = ImageResizer.TryReadItem(result.OutputPath!)!;
            Assert.Equal(preview, ImageResizePolicy.CalculateTargetSize(fromWebp.Width, fromWebp.Height, original, fromWebp.SourcePath));
            var again = Assert.Single(await ImageResizer.ResizeBatchAsync([fromWebp], original));
            Assert.True(again.Succeeded, again.ErrorMessage);
            Assert.Equal(preview, again.TargetSize);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task OriginalFormatBatchSkipsApngAndStillResizesStaticPngAndAnimatedWebp()
    {
        var folder = Directory.CreateTempSubdirectory("tbox-apng-");
        try
        {
            // Two synthetic 8x4 frames, red then blue, 100 ms each.
            var animation = Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAECAYAAACzzX7wAAAACGFjVEwAAAACAAAAAPONk3AAAAAaZmNUTAAAAAAAAAA" +
                "IAAAABAAAAAAAAAAAAAEACgAAt7sThgAAABJJREFUeJxj+M/A8B8fZqC9AgBw9D/BfgAoPgAAABpmY1RMAAAAAQAAAA" +
                "gAAAAEAAAAAAAAAAAAAQAKAAAsyPlSAAAAFWZkQVQAAAACeJxjYGD4/x8/prkCADE0P8HmhyUYAAAAAElFTkSuQmCC");
            var path = Path.Combine(folder.FullName, "motion.png");
            var still = Path.Combine(folder.FullName, "still.png");
            var webp = Path.Combine(folder.FullName, "animated.webp");
            File.WriteAllBytes(path, animation);
            File.WriteAllBytes(webp, AnimatedWebp());
            CreateTestPng(still, 8, 4);
            var items = new[] { path, still, webp }.Select(file => ImageResizer.TryReadItem(file)!).ToArray();
            var results = await ImageResizer.ResizeBatchAsync(items, new(Destination: ImageOutputDestination.OverwriteOriginal));
            Assert.False(results[0].Succeeded);
            Assert.Contains("动画 PNG", results[0].ErrorMessage);
            Assert.Equal(animation, File.ReadAllBytes(path));
            Assert.All(results.Skip(1), result => Assert.True(result.Succeeded, result.ErrorMessage));
            using var png = SKBitmap.Decode(still);
            Assert.Equal((4, 2), (png.Width, png.Height));
            using var codec = SKCodec.Create(webp);
            Assert.Equal(new[] { 200, 200 }, codec.FrameInfo.Select(frame => frame.Duration));
            Assert.Empty(folder.GetFiles("*.tmp"));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task MixedBatchNeverFlattensAnimatedWebpAndWritesABitmapToBmp()
    {
        var folder = Directory.CreateTempSubdirectory("tbox-resize-original-");
        try
        {
            var webp = Path.Combine(folder.FullName, "motion.webp");
            var bmp = Path.Combine(folder.FullName, "still.bmp");
            File.WriteAllBytes(webp, AnimatedWebp());
            var pixels = new byte[4 * 4 * 4];
            for (var i = 0; i < 16; i++) pixels[i * 4 + (i < 8 ? 2 : 0)] = 255;
            var dib = ClipboardImageDib.Build(pixels, 4, 4);
            using (var writer = new BinaryWriter(File.Create(bmp)))
            {
                writer.Write("BM"u8);
                writer.Write(14 + dib.Length);
                writer.Write(0);
                writer.Write(14 + ClipboardImageDib.HeaderSize);
                writer.Write(dib);
            }
            var results = await ImageResizer.ResizeBatchAsync([ImageResizer.TryReadItem(webp)!, ImageResizer.TryReadItem(bmp)!],
                new ImageResizeOptions(Destination: ImageOutputDestination.OverwriteOriginal));
            Assert.True(results[0].Succeeded, results[0].ErrorMessage);
            using var animation = SKCodec.Create(webp);
            Assert.Equal(2, animation.FrameCount);
            Assert.Equal((4, 3), (animation.Info.Width, animation.Info.Height));
            Assert.True(results[1].Succeeded, results[1].ErrorMessage);
            Assert.Equal(bmp, results[1].OutputPath);
            using var codec = SKCodec.Create(bmp);
            Assert.Equal(SKEncodedImageFormat.Bmp, codec.EncodedFormat);
            using var image = SKBitmap.Decode(bmp);
            Assert.Equal((2, 2), (image.Width, image.Height));
            Assert.True(image.GetPixel(0, 0).Red > 200);
            Assert.True(image.GetPixel(0, 1).Blue > 200);
            Assert.Empty(folder.GetFiles("*.tmp"));
        }
        finally { folder.Delete(true); }
    }

    [Theory]
    [InlineData(90)]
    [InlineData(100)]
    public async Task WebpResizingPreservesVariableDelaysLoopCountAndAlpha(int quality)
    {
        var folder = Directory.CreateTempSubdirectory("tbox-animated-resize-");
        try
        {
            var source = Path.Combine(folder.FullName, "animation.webp");
            var bytes = AnimatedWebp();
            bytes[42] = 3; // Loop count.
            bytes[64] = 40;
            bytes[116] = 170;
            File.WriteAllBytes(source, bytes);
            var result = Assert.Single(await ImageResizer.ResizeBatchAsync([ImageResizer.TryReadItem(source)!],
                new ImageResizeOptions(OutputFormat: ImageOutputFormat.Webp, Quality: quality)));
            Assert.True(result.Succeeded, result.ErrorMessage);
            Assert.Equal(bytes, File.ReadAllBytes(source));
            Assert.Equal(3, File.ReadAllBytes(result.OutputPath!)[42]);
            using var codec = SKCodec.Create(result.OutputPath);
            Assert.Equal(2, codec.FrameCount);
            Assert.Equal(new[] { 40, 170 }, codec.FrameInfo.Select(frame => frame.Duration));
            using var pixels = new SKBitmap(4, 3, SKColorType.Bgra8888, SKAlphaType.Premul);
            Assert.Equal(SKCodecResult.Success, codec.GetPixels(pixels.Info, pixels.GetPixels(), new SKCodecOptions(0)));
            Assert.InRange((int)pixels.GetPixel(1, 1).Alpha, 127, 129);
            Assert.True(pixels.GetPixel(1, 1).Red > 240);
            Assert.Equal(SKCodecResult.Success, codec.GetPixels(pixels.Info, pixels.GetPixels(), new SKCodecOptions(1)));
            Assert.Equal(255, pixels.GetPixel(1, 1).Alpha);
            Assert.True(pixels.GetPixel(1, 1).Blue > 240);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task WebpPartialFramesKeepEarlierPixelsAndRepeatedFrames()
    {
        var folder = Directory.CreateTempSubdirectory("tbox-webp-partial-");
        try
        {
            // Place the second patch to the right of the first, then repeat it twice.
            var original = AnimatedWebp();
            original[24] = 15; // 16 x 6 canvas.
            original[104] = 4; // Start the second 8 x 6 patch at x = 8.
            byte[] bytes = [.. original, .. original[96..], .. original[96..]];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - 8);
            var path = Path.Combine(folder.FullName, "patch.webp");
            File.WriteAllBytes(path, bytes);
            var result = Assert.Single(await ImageResizer.ResizeBatchAsync([ImageResizer.TryReadItem(path)!],
                new ImageResizeOptions(Quality: 100, Destination: ImageOutputDestination.OverwriteOriginal)));
            Assert.True(result.Succeeded, result.ErrorMessage);
            using var output = SKCodec.Create(path);
            Assert.Equal((8, 3, 4), (output.Info.Width, output.Info.Height, output.FrameCount));
            using var pixels = new SKBitmap(8, 3, SKColorType.Bgra8888, SKAlphaType.Premul);
            for (var i = 0; i < 4; i++)
            {
                Assert.Equal(SKCodecResult.Success, output.GetPixels(pixels.Info, pixels.GetPixels(), new SKCodecOptions(i)));
                Assert.InRange((int)pixels.GetPixel(1, 1).Alpha, 127, 129);
                Assert.True(pixels.GetPixel(1, 1).Red > 240);
                if (i == 0) Assert.Equal(0, pixels.GetPixel(6, 1).Alpha);
                else Assert.True(pixels.GetPixel(6, 1).Blue > 240);
            }
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task AnimatedInputCannotBeFlattenedOrPartiallyOverwritten()
    {
        var folder = Directory.CreateTempSubdirectory("tbox-keep-animation-");
        try
        {
            var path = Path.Combine(folder.FullName, "motion.webp");
            var bytes = AnimatedWebp();
            File.WriteAllBytes(path, bytes);
            var item = ImageResizer.TryReadItem(path)!;
            var options = new ImageResizeOptions(Destination: ImageOutputDestination.OverwriteOriginal);
            var rejected = Assert.Single(await ImageResizer.ResizeBatchAsync([item], options with { OutputFormat = ImageOutputFormat.Png }));
            Assert.False(rejected.Succeeded);
            Assert.Contains("动图", rejected.ErrorMessage);
            Assert.Equal(bytes, File.ReadAllBytes(path));
            File.WriteAllBytes(path, bytes[..^8]);
            var damaged = Assert.Single(await ImageResizer.ResizeBatchAsync([item], options));
            Assert.False(damaged.Succeeded);
            Assert.Equal(bytes[..^8], File.ReadAllBytes(path));
            Assert.Single(folder.GetFiles());
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void MultipleExplorerPinsAreOffsetWithinTheWorkArea()
    {
        var bounds = new Tbox.Desktop.Platform.DesktopPlacement(100, 100, 400, 300);
        var area = new Tbox.Desktop.Platform.DesktopPlacement(0, 0, 500, 400);
        var moved = DesktopController.OffsetExplorerPin(bounds, area, 1);
        Assert.Equal(68, moved.Left);
        Assert.Equal(68, moved.Top);
        var withRoom = DesktopController.OffsetExplorerPin(bounds, area with { Width = 800, Height = 700 }, 1);
        Assert.Equal(132, withRoom.Left);
        Assert.Equal(132, withRoom.Top);
    }

    [AvaloniaFact]
    public async Task ExplorerCommandsPinEachImageAndQueueImagesForResize()
    {
        if (!Avalonia.Application.Current!.Styles.OfType<FluentTheme>().Any())
            Avalonia.Application.Current.Styles.Add(DesignTokens.CreateTheme());
        var tempDir = Path.Combine(Path.GetTempPath(), $"tbox-img-context-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var first = Path.Combine(tempDir, "one.png");
        var second = Path.Combine(tempDir, "two.png");
        CreateTestPng(first, 40, 20);
        CreateTestPng(second, 20, 10);
        var original = await File.ReadAllBytesAsync(first);
        var settingsPath = Path.Combine(tempDir, "settings.json");
        await new JsonSettingsStore(settingsPath).SaveAsync(new AppSettings { ScreenCaptureCacheDirectory = Path.Combine(tempDir, "cache"), FolderJumpEnabled = false });
        using var controller = new DesktopController(new FakePlatform { HasScreenPermission = true }, new Avalonia.Controls.ApplicationLifetimes.ClassicDesktopStyleApplicationLifetime(), settingsPath);
        var main = controller.Main = new MainWindow(controller);
        try
        {
            await controller.InitializeAsync([]);
            await controller.HandleExplorerImagesAsync(["--explorer-pin", first, second]);
            Assert.Equal(2, controller.PinCount);
            Assert.Equal(original, await File.ReadAllBytesAsync(first));
            await controller.HandleExplorerImagesAsync(["--explorer-resize", first, second]);
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var texts = main.CurrentPageView.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
            Assert.Contains("待处理图片", texts);
            Assert.Contains("2 张", texts);
            Assert.Equal(original, await File.ReadAllBytesAsync(first));
        }
        finally
        {
            controller.Dispose();
            main.Close();
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void CreateTestPng(string path, int width, int height)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.CornflowerBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var fs = File.Create(path);
        data.SaveTo(fs);
    }

    [Fact]
    public async Task batchResizerUpscalesAndDownscalesImagesIntoSubfolder()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"tbox-img-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var img1 = Path.Combine(tempDir, "small.png");
            var img2 = Path.Combine(tempDir, "nested", "large.png");
            CreateTestPng(img1, 100, 50);
            CreateTestPng(img2, 400, 200);
            var ignored = Path.Combine(tempDir, "readme.txt");
            await File.WriteAllTextAsync(ignored, "ignore");

            var collected = ImageResizer.CollectImageFiles([tempDir, img1]);
            Assert.Equal(2, collected.Count);

            var items = collected.Select(ImageResizer.TryReadItem).Where(i => i is not null).Cast<ImageQueueItem>().ToArray();
            Assert.Equal(2, items.Length);

            // Upscale 200%
            var upscaleResults = await ImageResizer.ResizeBatchAsync(
                items,
                new ImageResizeOptions(ImageResizeMode.Percentage, Percentage: 200, OutputFormat: ImageOutputFormat.Png));
            Assert.All(upscaleResults, r => Assert.True(r.Succeeded));

            var outSmall = ImageResizer.TryReadItem(upscaleResults[0].OutputPath!);
            var outLarge = ImageResizer.TryReadItem(upscaleResults[1].OutputPath!);
            Assert.Equal((200, 100), (outSmall!.Width, outSmall.Height));
            Assert.Equal((800, 400), (outLarge!.Width, outLarge.Height));

            // Downscale to 100x50 by dimensions
            var downscaleResults = await ImageResizer.ResizeBatchAsync(
                items,
                new ImageResizeOptions(ImageResizeMode.Dimensions, TargetWidth: 100, OutputFormat: ImageOutputFormat.Jpeg, Quality: 85));
            Assert.All(downscaleResults, r => Assert.True(r.Succeeded));

            var downSmall = ImageResizer.TryReadItem(downscaleResults[0].OutputPath!);
            var downLarge = ImageResizer.TryReadItem(downscaleResults[1].OutputPath!);
            Assert.Equal((100, 50), (downSmall!.Width, downSmall.Height));
            Assert.Equal((100, 50), (downLarge!.Width, downLarge.Height));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task OverwritingAnImageUpdatesTheSourceForTheNextResizePreview()
    {
        if (!Avalonia.Application.Current!.Styles.OfType<FluentTheme>().Any())
            Avalonia.Application.Current.Styles.Add(DesignTokens.CreateTheme());
        var folder = Directory.CreateTempSubdirectory("tbox-resize-again-");
        using var controller = new DesktopController(new FakePlatform { HasScreenPermission = true },
            new Avalonia.Controls.ApplicationLifetimes.ClassicDesktopStyleApplicationLifetime());
        var main = controller.Main = new MainWindow(controller);
        try
        {
            main.Show();
            main.Navigate(MainPage.ImageResizer);
            var view = main.ImageResizer;
            var path = Path.Combine(folder.FullName, "original.png");
            CreateTestPng(path, 320, 160);
            await view.AddPathsAsync([path]);
            main.UpdateLayout();
            ComboBox Combo(string name) => view.GetVisualDescendants().OfType<ComboBox>()
                .Single(box => AutomationProperties.GetName(box) == name);
            Combo("保存位置").SelectedIndex = 2;
            var start = view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "开始缩放"));
            start.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            var confirm = Assert.IsType<ConfirmWindow>(Assert.Single(main.OwnedWindows));
            Assert.Equal(320, ImageResizer.TryReadItem(path)!.Width);
            confirm.Close(true);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!start.IsEnabled || !Equals(start.Content, "开始缩放")) await Task.Delay(10, timeout.Token);
            main.UpdateLayout();
            var queue = view.GetVisualDescendants().OfType<ItemsControl>().Single(c => c.ItemsSource is IEnumerable<ImageQueueItem>);
            var current = Assert.Single(queue.Items.OfType<ImageQueueItem>());
            Assert.Equal(160, current.Width);
            Assert.Equal(ImageResizer.TryReadItem(path), current);
            Assert.Contains(queue.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "已覆盖 · 再次缩放 160 × 80 → 80 × 40");
            Combo("缩放比例").SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            main.UpdateLayout();
            Assert.Contains(queue.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "160 × 80 → 40 × 20");
        }
        finally { main.Close(); folder.Delete(true); }
    }

    [AvaloniaFact]
    public async Task LargeQueueOnlyBuildsVisibleRowsAndAppliesCurrentOptionsWhenScrolling()
    {
        if (!Avalonia.Application.Current!.Styles.OfType<FluentTheme>().Any())
            Avalonia.Application.Current.Styles.Add(DesignTokens.CreateTheme());
        var folder = Directory.CreateTempSubdirectory("tbox-resize-scroll-");
        using var controller = new DesktopController(new FakePlatform { HasScreenPermission = true },
            new Avalonia.Controls.ApplicationLifetimes.ClassicDesktopStyleApplicationLifetime());
        var main = controller.Main = new MainWindow(controller);
        try
        {
            main.Show();
            main.Navigate(MainPage.ImageResizer);
            var paths = Enumerable.Range(0, 250).Select(i => Path.Combine(folder.FullName, $"{i:000}.png")).ToArray();
            CreateTestPng(paths[0], 80, 40);
            foreach (var path in paths.Skip(1)) File.Copy(paths[0], path);
            await main.ImageResizer.AddPathsAsync(paths);
            void Layout() { main.UpdateLayout(); Dispatcher.UIThread.RunJobs(); main.UpdateLayout(); }
            Layout();
            var queue = main.ImageResizer.GetVisualDescendants().OfType<ItemsControl>().Single(c => c.ItemCount == paths.Length);
            Assert.InRange(queue.GetRealizedContainers().Count(), 1, 40);
            var combo = main.ImageResizer.GetVisualDescendants().OfType<ComboBox>()
                .Single(c => AutomationProperties.GetName(c) == "缩放比例");
            combo.SelectedItem = "200%";
            queue.ScrollIntoView(paths.Length - 1);
            Layout();
            Assert.Contains(queue.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "249.png");
            Assert.Contains(queue.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "80 × 40 → 160 × 80");
            var remove = queue.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "移除 249.png");
            remove.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Layout();
            Assert.Equal(249, queue.ItemCount);
            Assert.DoesNotContain(queue.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "249.png");
            Assert.InRange(queue.GetRealizedContainers().Count(), 1, 40);
            TaskToolbarTests.Preview(main, "resize-queue");
        }
        finally { main.Close(); folder.Delete(true); }
    }

    [AvaloniaFact]
    public async Task imageResizerViewLoadsQueueAndUpdatesTargetPreview()
    {
        if (!Avalonia.Application.Current!.Styles.OfType<FluentTheme>().Any())
            Avalonia.Application.Current.Styles.Add(DesignTokens.CreateTheme());

        var tempDir = Path.Combine(Path.GetTempPath(), $"tbox-img-ui-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var imgPath = Path.Combine(tempDir, "sample.png");
        CreateTestPng(imgPath, 300, 150);

        using var controller = new DesktopController(new FakePlatform { HasScreenPermission = true }, new Avalonia.Controls.ApplicationLifetimes.ClassicDesktopStyleApplicationLifetime());
        var main = controller.Main = new MainWindow(controller);
        main.Show();
        try
        {
            main.Navigate(MainPage.ImageResizer);
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            await main.ImageResizer.AddPathsAsync([imgPath]);
            Dispatcher.UIThread.RunJobs();
            main.UpdateLayout();

            Assert.Equal(ThemeVariant.Dark, main.CurrentPageView.ActualThemeVariant);
            var texts = main.CurrentPageView.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
            Assert.Contains("待处理图片", texts);
            Assert.Contains("1 张", texts);
            Assert.Contains("将保存到原图旁的 resized 文件夹", texts);
            Assert.Contains(texts, t => t is not null && t.Contains("300 × 150 → 150 × 75"));

            var pctCombo = main.CurrentPageView.GetVisualDescendants().OfType<ComboBox>()
                .Single(c => AutomationProperties.GetName(c) == "缩放比例");
            pctCombo.SelectedIndex = pctCombo.ItemCount - 1; // 自定义…
            Dispatcher.UIThread.RunJobs();
            main.UpdateLayout();

            var pctBox = main.CurrentPageView.GetVisualDescendants().OfType<TextBox>()
                .Single(t => AutomationProperties.GetName(t) == "自定义比例");
            pctBox.Text = "200";
            Dispatcher.UIThread.RunJobs();
            main.UpdateLayout();

            texts = main.CurrentPageView.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
            Assert.Contains(texts, t => t is not null && t.Contains("300 × 150 → 600 × 300"));

            var banner = Path.Combine(tempDir, "banner.png");
            CreateTestPng(banner, 8192, 512);
            await main.ImageResizer.AddPathsAsync([banner]);
            var format = main.CurrentPageView.GetVisualDescendants().OfType<ComboBox>()
                .Single(c => AutomationProperties.GetName(c) == "输出格式");
            format.SelectedIndex = 3;
            main.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            main.UpdateLayout();
            texts = main.CurrentPageView.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToArray();
            Assert.Contains(texts, t => t is not null && t.Contains("8192 × 512 → 16383 × 1024"));
            await main.ImageResizer.PreviewReady;
            main.UpdateLayout();
            TaskToolbarTests.Preview(main, "webp-size-limit");
        }
        finally
        {
            controller.Dispose();
            main.Close();
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }
}
