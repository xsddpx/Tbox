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
            if (controller.Main.CurrentPage != MainPage.Capture)
                throw new InvalidOperationException("主窗口没有打开截图面板。");
            await controller.Main.RecentRefresh;
            controller.Main.UpdateLayout();
            Render(controller.Main, Path.Combine(directory, "main-window.png"));
            controller.Main.ShowShelf();
            await controller.Main.Shelf.InitialCaptures;
            await controller.Main.Shelf.ImportAsync([Path.Combine(directory, "ocr-fixture.png")]);
            await controller.Main.Shelf.PreviewReady;
            if (controller.Main.Shelf.Session.Items.Count != 1 || controller.Main.Shelf.Session.Current?.Kind != ShelfKind.Image)
                throw new InvalidOperationException("暂存台未能载入测试图片。");
            controller.Main.UpdateLayout();
            Render(controller.Main, Path.Combine(directory, "shelf.png"));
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
                panels = Views.PanelSidebar.Panels(controller.SupportsQuickLook, controller.WindowTopmost is not null).Select(p => p.Title),
                screenPermission = controller.Platform.HasScreenPermission, captureVerified, displayCount, recognizedText = ocr.Text,
                recording, toolbar, modelServices, translation
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception error)
        {
            await WriteResultAsync(directory, JsonSerializer.Serialize(new { success = false, error = error.ToString() }));
            Environment.ExitCode = 1;
        }
    }

    internal static async Task VerifyQuickAccessAsync(Views.MainWindow main, string directory)
    {
        var actions = main.Sidebar.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToArray();
        var expected = new List<string> { "暂存台", "截图", "视频转换", "图片缩放", "文件夹跳转" };
        if (main.SupportsPanel(MainPage.QuickLook)) expected.Add("速览");
        if (main.SupportsPanel(MainPage.WindowTopmost)) expected.Add("窗口置顶");
        expected.AddRange(["翻译", "保持唤醒", "SSH 互连", "设置"]);
        var names = actions.Select(AutomationProperties.GetName).ToArray();
        if (!names.SequenceEqual(expected) || actions.Any(b => b.Bounds.Height <= 0 || ToolTip.GetTip(b) is null))
            throw new InvalidOperationException("主窗口面板不完整或顺序错误：" + string.Join("、", names));
        void Open(string name)
        {
            var button = actions.Single(b => AutomationProperties.GetName(b) == name);
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            main.UpdateLayout();
        }
        foreach (var panel in Views.PanelSidebar.Panels(main.SupportsPanel(MainPage.QuickLook), main.SupportsPanel(MainPage.WindowTopmost)))
        {
            Open(panel.Title);
            if (main.CurrentPage != panel.Page || !main.CurrentPageView.IsEffectivelyVisible ||
                main.CurrentPageView.Bounds.Width <= 0 || main.CurrentPageView.Bounds.Height <= 0)
                throw new InvalidOperationException($"无法通过侧栏打开{panel.Title}。");
        }
        Open("图片缩放");
        if (main.CurrentPage != MainPage.ImageResizer)
            throw new InvalidOperationException("从侧栏打开图片缩放失败。");
        await main.ImageResizer.AddPathsAsync([Path.Combine(directory, "ocr-fixture.png")]);
        main.UpdateLayout();
        await main.ImageResizer.PreviewReady;
        main.UpdateLayout();
        if (!main.ImageResizer.GetVisualDescendants().OfType<Avalonia.Controls.Image>()
            .Any(image => image.IsEffectivelyVisible && image.Source is not null))
            throw new InvalidOperationException("图片缩放未显示导入的测试图片。");
        Open("设置");
        if (!main.SettingsOpen) throw new InvalidOperationException("无法打开设置。");
        main.CloseSettings();
        main.UpdateLayout();
        if (main.SettingsOpen || main.CurrentPage != MainPage.ImageResizer)
            throw new InvalidOperationException("关闭设置后丢失了原工作区。");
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
