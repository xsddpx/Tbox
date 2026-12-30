using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Tbox.Core;
using Tbox.Desktop.Models;

namespace Tbox.Desktop;

internal static class SmokeTest
{
    public static async Task RunAsync(DesktopController controller, string[] args)
    {
        var index = Array.IndexOf(args, "--smoke-test");
        var directory = index + 1 < args.Length ? Path.GetFullPath(args[index + 1]) : Path.Combine(Path.GetTempPath(), "tbox-smoke");
        Directory.CreateDirectory(directory);
        try
        {
            await Task.Delay(300);
            using var picture = DesktopController.RenderText("TBOX 12345\n跨平台截图与文字识别");
            await File.WriteAllBytesAsync(Path.Combine(directory, "ocr-fixture.png"), picture.Png);
            var ocr = await controller.Platform.RecognizeAsync(picture.Png, CancellationToken.None);
            if (!ocr.Text.Contains("12345")) throw new InvalidOperationException("OCR 没有识别出测试数字。");
            using var cropped = picture.Crop(new PixelRegion(10, 10, 200, 50));
            if (cropped.Bitmap.PixelSize != new PixelSize(200, 50)) throw new InvalidOperationException("裁剪像素尺寸错误。");
            var captureVerified = false;
            var displayCount = 0;
            object? toolbar = null;
            if (args.Contains("--verify-capture") && controller.Platform.HasScreenPermission)
            {
                var displays = await controller.Platform.CaptureAsync(CancellationToken.None);
                displayCount = displays.Count;
                foreach (var display in displays)
                {
                    using var frame = display.CreatePicture();
                    if (display.Width <= 0 || display.Height <= 0 || frame.Bitmap.PixelSize.Width < display.Width)
                        throw new InvalidOperationException("截图未保留屏幕原始像素。");
                }
                captureVerified = displayCount > 0;
                if (captureVerified) toolbar = await ToolbarSmokeTest.RunAsync(controller, displays, directory);
            }
            // The installed app starts in the tray, so verification opens the main window explicitly.
            controller.ShowMain();
            await controller.Main.Shelf.InitialCaptures;
            await controller.Main.Shelf.ImportAsync([Path.Combine(directory, "ocr-fixture.png")]);
            await controller.Main.Shelf.PreviewReady;
            if (controller.Main.Shelf.Session.Items.Count != 1 || controller.Main.Shelf.Session.Current?.Kind != ShelfKind.Image)
                throw new InvalidOperationException("暂存台未能载入测试图片。");
            await Task.Delay(300);
            Render(controller.Main, Path.Combine(directory, "main-window.png"));
            controller.Main.OpenTools();
            await Task.Delay(100);
            Render(controller.Main, Path.Combine(directory, "all-tools.png"));
            await VerifyQuickAccessAsync(controller.Main, directory);
            controller.Main.ShowShelf();
            var recording = args.Contains("--verify-recording")
                ? await RecordingSmokeTest.RunAsync(controller.Platform, controller.Main, directory) : null;
            var modelServices = args.Contains("--verify-model-services")
                ? await ModelServices.ModelServicesSmokeTest.RunAsync(directory) : null;
            var translation = args.Contains("--verify-translation")
                ? await Translation.TranslationSmokeTest.RunAsync(directory) : null;
            controller.Main.Hide();
            await WriteResultAsync(directory, JsonSerializer.Serialize(new
            {
                success = true, nativeOcr = true, pixelCrop = true, uiRendered = true, shelf = true, quickAccess = true,
                screenPermission = controller.Platform.HasScreenPermission, captureVerified, displayCount, recognizedText = ocr.Text,
                recording, toolbar, modelServices, translation
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception error)
        {
            await WriteResultAsync(directory, JsonSerializer.Serialize(new { success = false, error = error.ToString() }));
            Environment.ExitCode = 1;
        }
        finally { controller.Quit(); }
    }

    internal static async Task VerifyQuickAccessAsync(Views.MainWindow main, string directory)
    {
        if (!main.ToolsOpen || main.CurrentPage != MainPage.Shelf)
            throw new InvalidOperationException("工具搜索未保留暂存台。");
        var header = main.GetVisualDescendants().OfType<Views.ShelfHeader>().Single();
        var buttons = header.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToArray();
        var favorites = main.Tools.Favorites().Select(t => t.Title).ToArray();
        var expected = favorites.Take(buttons.Length - 4).Prepend("暂存台").Concat(["全部工具", "设置", "收起为浮动工具条"]);
        if (!buttons.Select(AutomationProperties.GetName).SequenceEqual(expected) ||
            (favorites.Length > 0 && buttons.Length == 4) ||
            buttons.Any(b => b.Content is not Views.LineIcon || ToolTip.GetTip(b) is null))
            throw new InvalidOperationException("顶部图标和已选快捷方式不一致。");
        main.RunTool(ShelfAction.Resize);
        main.UpdateLayout();
        if (main.ToolsOpen || main.CurrentPage != MainPage.ImageResizer)
            throw new InvalidOperationException("从搜索打开图片缩放失败。");
        await main.ImageResizer.AddPathsAsync([Path.Combine(directory, "ocr-fixture.png")]);
        main.UpdateLayout();
        await main.ImageResizer.PreviewReady;
        main.UpdateLayout();
        if (!main.ImageResizer.GetVisualDescendants().OfType<Avalonia.Controls.Image>()
            .Any(image => image.IsEffectivelyVisible && image.Source is not null))
            throw new InvalidOperationException("图片缩放未显示导入的测试图片。");
        main.OpenTools();
        main.CloseTools();
        if (main.ToolsOpen || main.CurrentPage != MainPage.ImageResizer)
            throw new InvalidOperationException("关闭搜索后丢失了原工作区。");
        Render(main, Path.Combine(directory, "quick-resize.png"));
    }

    private static void Render(Avalonia.Controls.Window window, string path)
    {
        var client = window.ClientSize;
        if (client.Width < 1 || client.Height < 1) throw new InvalidOperationException($"{window.Title} 没有可见内容。");
        using var preview = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(client.Width), (int)Math.Ceiling(client.Height)), new Vector(96, 96));
        preview.Render(window);
        preview.Save(path);
    }

    private static async Task WriteResultAsync(string directory, string json)
    {
        var path = Path.Combine(directory, "result.json");
        var temporary = path + ".tmp";
        await File.WriteAllTextAsync(temporary, json);
        File.Move(temporary, path, overwrite: true);
    }
}
