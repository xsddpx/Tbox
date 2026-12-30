using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tbox.Core;
using Tbox.Desktop.Models;
using Tbox.Desktop.Views;
using Xunit;

namespace Tbox.Desktop.Tests;

// Result windows follow the main window's structure (spec ④); task toolbars share one dark surface (spec ⑤).
public sealed class UnifiedDesignTests
{
    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2)]
    public void CompactWorkAreaKeepsResultActionsAndTheWholePictureOnScreen(double scale)
    {
        if (!Application.Current!.Styles.OfType<FluentTheme>().Any()) Application.Current.Styles.Add(DesignTokens.CreateTheme());
        using var controller = new DesktopController(new FakePlatform(), new ClassicDesktopStyleApplicationLifetime());
        controller.Main = new MainWindow(controller);
        using var target = new RenderTargetBitmap(new PixelSize(840, 1344));
        using (var context = target.CreateDrawingContext())
        {
            context.FillRectangle(Brushes.White, new Rect(0, 0, 840, 1344));
            context.FillRectangle(Ui.Blue, new Rect(30, 30, 780, 96));
            context.FillRectangle(Ui.RecordRed, new Rect(30, 1218, 780, 96));
        }
        using var png = new MemoryStream();
        target.Save(png);
        var preview = new ImageResultWindow(controller, new Picture(png.ToArray()), false);
        var ocr = new OcrWindow(controller);
        var work = new PixelRect(-1800, 68, (int)(800 * scale), (int)(552 * scale));
        try
        {
            foreach (var window in new Window[] { preview, ocr })
            {
                window.Show();
                Ui.FitResultWindow(window, work, scale);
                window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                Assert.Equal(new PixelPoint(work.X + (int)(16 * scale), work.Y + (int)(16 * scale)), window.Position);
                Assert.Equal(new Size(768, 520), window.ClientSize);
                var actions = window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToArray();
                Assert.Contains(actions, b => AutomationProperties.GetName(b) == (window == preview ? "复制" : "复制全部"));
                foreach (var action in actions)
                    Assert.True(new Rect(window.ClientSize).Contains(new Rect(action.TranslatePoint(default, window)!.Value, action.Bounds.Size)),
                        AutomationProperties.GetName(action));
            }
            var image = Assert.Single(preview.GetVisualDescendants().OfType<Image>(), i => i.Source == preview.Current.Bitmap);
            Assert.InRange(image.Bounds.Height, 200, 400);
            Assert.InRange(Math.Abs(image.Bounds.Width / image.Bounds.Height - 840d / 1344), 0, .01);
            if (scale == 1) Preview(preview, "compact-preview");
        }
        finally { preview.Close(); ocr.Close(); controller.Main.Close(); }
    }

    [AvaloniaFact]
    public void FittingADisplayDoesNotMoveFittingWindowsOrResizeFullscreenPreviews()
    {
        var window = new Window { Width = 900, Height = 680, Position = new PixelPoint(42, 100) };
        try
        {
            Ui.FitResultWindow(window, new PixelRect(0, 0, 2560, 1600), 2);
            Assert.Equal(new PixelPoint(42, 100), window.Position);
            window.WindowState = WindowState.FullScreen;
            Ui.FitResultWindow(window, new PixelRect(0, 0, 800, 552), 1);
            Assert.Equal(900, window.Width);
            Assert.Equal(680, window.Height);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void ResultWindowsShareTheShelfFrameAndPutThePrimaryActionLast()
    {
        if (!Application.Current!.Styles.OfType<FluentTheme>().Any()) Application.Current.Styles.Add(DesignTokens.CreateTheme());
        using var controller = new DesktopController(new FakePlatform(), new ClassicDesktopStyleApplicationLifetime());
        controller.Main = new MainWindow(controller);
        using var picture = DesktopController.RenderText("Tbox");
        var windows = new (string Name, Window Window, string? Primary)[]
        {
            ("ocr", new OcrWindow(controller), "复制全部"),
            ("preview", new ImageResultWindow(controller, new Picture(picture.Png), false), "复制")
        };
        try
        {
            foreach (var (name, window, primary) in windows)
            {
                window.Show(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                Assert.Equal(ThemeVariant.Dark, window.ActualThemeVariant);
                Assert.Equal(Color.Parse(DesignTokens.Canvas), ((ISolidColorBrush)window.Background!).Color);
                // 16 px app mark in the title strip, 40 px tool icon in the header.
                Assert.Contains(window.GetVisualDescendants().OfType<Image>(), i => i.Width == 16);
                Assert.Contains(window.GetVisualDescendants().OfType<Border>(), b => b.Width == 40 && b.Child is LineIcon);
                var buttons = window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.GetType() == typeof(Button)).ToArray();
                Assert.All(buttons, b => Assert.Equal(DesignTokens.ControlRadius, b.CornerRadius.TopLeft));
                var accent = Assert.Single(buttons, b => b.Classes.Contains("accent"));
                Assert.Equal(primary, AutomationProperties.GetName(accent));
                // The primary button is the rightmost one in the bottom bar.
                var right = accent.TranslatePoint(new Point(accent.Bounds.Width, 0), window)!.Value.X;
                Assert.All(buttons.Where(b => b != accent && b.TranslatePoint(default, window)!.Value.Y >= accent.TranslatePoint(default, window)!.Value.Y - 1),
                    b => Assert.True(b.TranslatePoint(default, window)!.Value.X < right, AutomationProperties.GetName(b)));
                Assert.All(window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)),
                    t => Assert.DoesNotMatch(@"^[□○╱⌁↗①✎▰▦◇●−+↶↷↕⌖↓⧉×✓⛶▶Ⅱ■]$", t.Text!));
                Preview(window, name);
            }
        }
        finally { foreach (var (_, window, _) in windows) window.Close(); controller.Main.Close(); }
    }

    [AvaloniaFact]
    public void ConfirmDialogAsksAQuestionAndPaintsDestructiveActionsRed()
    {
        if (!Application.Current!.Styles.OfType<FluentTheme>().Any()) Application.Current.Styles.Add(DesignTokens.CreateTheme());
        var dialog = new ConfirmWindow("录屏尚未保存，是否放弃？", "放弃录屏", "放弃后本次录制的内容会被删除，无法恢复。", destructive: true);
        dialog.Show(); dialog.UpdateLayout();
        try
        {
            var buttons = dialog.GetVisualDescendants().OfType<Button>().ToArray();
            Assert.Equal(["返回", "放弃录屏"], buttons.Select(b => AutomationProperties.GetName(b)));
            Assert.DoesNotContain(buttons, b => b.Classes.Contains("accent"));
            Assert.Equal(Color.Parse(DesignTokens.Danger), ((ISolidColorBrush)buttons[1].Resources["ButtonBackground"]!).Color);
            Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "放弃后本次录制的内容会被删除，无法恢复。");
            Preview(dialog, "confirm");
        }
        finally { dialog.Close(); }
        var safe = new ConfirmWindow("现在打开安装程序？", "打开安装程序");
        safe.Show();
        try { Assert.Single(safe.GetVisualDescendants().OfType<Button>(), b => b.Classes.Contains("accent")); }
        finally { safe.Close(); }
    }

    [AvaloniaFact]
    public void OnlyAFailureNoticeOffersToOpenTbox()
    {
        var lifetime = new ClassicDesktopStyleApplicationLifetime { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        typeof(ClassicDesktopStyleApplicationLifetime).GetInterfaces().Single(i => i.Name == "ISetupApplicationLifetime")
            .GetMethod("BeforeAppInit")!.Invoke(lifetime, null);
        using var controller = new DesktopController(new FakePlatform(), lifetime);
        controller.Main = new MainWindow(controller);
        bool OffersOpen() => lifetime.Windows.OfType<FailureNotificationWindow>().Single().GetVisualDescendants().OfType<Button>()
            .Any(b => AutomationProperties.GetName(b) == "打开 Tbox");
        try
        {
            FailureNotificationWindow.ShowFailure(controller, "F6 被其他应用占用，请在主窗口查看原因。");
            Assert.True(FailureNotificationWindow.IsShowing); Assert.True(OffersOpen());
            Preview(lifetime.Windows.OfType<FailureNotificationWindow>().Single(), "notice-failure");
            FailureNotificationWindow.ShowInfo(controller, "已复制截图。");
            Assert.True(FailureNotificationWindow.IsShowing); Assert.False(OffersOpen());
        }
        finally { FailureNotificationWindow.Dismiss(); controller.Main.Close(); lifetime.Dispose(); }
    }

    [AvaloniaFact]
    public void MainWindowAndToolsShareTheShelfAppearanceWithOnePrimaryAction()
    {
        if (!Application.Current!.Styles.OfType<FluentTheme>().Any()) Application.Current.Styles.Add(DesignTokens.CreateTheme());
        using var controller = new DesktopController(new FakePlatform { HasScreenPermission = true }, new ClassicDesktopStyleApplicationLifetime());
        var main = controller.Main = new MainWindow(controller);
        controller.UseCacheDirectoryForTests(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        main.Show();
        try
        {
            Assert.Equal(ThemeVariant.Dark, main.ActualThemeVariant);
            foreach (var page in Enum.GetValues<MainPage>())
            {
                main.Navigate(page); main.UpdateLayout(); Dispatcher.UIThread.RunJobs(); main.UpdateLayout();
                var buttons = main.CurrentPageView.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToArray();
                Assert.True(buttons.Count(b => b.Classes.Contains("accent")) <= 1, page.ToString());
                var isShelf = page == MainPage.Shelf;
                Assert.Equal(ThemeVariant.Dark, main.CurrentPageView.ActualThemeVariant);
                if (!isShelf)
                    Assert.Contains(main.CurrentPageView.GetVisualDescendants().OfType<TextBlock>(), t => t.FontSize == DesignTokens.PageTitle);
                Assert.All(buttons.Where(b => b.GetType() == typeof(Button)), b => Assert.True(b.MinHeight <= 36, AutomationProperties.GetName(b)));
                Preview(main, $"main-{page}");
            }
            main.OpenTools(); main.UpdateLayout(); Dispatcher.UIThread.RunJobs(); main.UpdateLayout();
            Assert.Equal(ThemeVariant.Dark, main.Tools.ActualThemeVariant);
            Assert.DoesNotContain(main.Tools.GetVisualDescendants().OfType<Button>(), button => button.Classes.Contains("accent"));
            Preview(main, "main-Tools");
        }
        finally { controller.Dispose(); main.Close(); }
    }

    [AvaloniaFact]
    public void TaskToolbarsUseLineIconsOnTheSharedDarkSurface()
    {
        var editor = new AnnotationEditor();
        var toolbar = new AnnotationToolbar(editor, () => true);
        var window = new Window { Content = toolbar, SizeToContent = SizeToContent.WidthAndHeight, RequestedThemeVariant = ThemeVariant.Dark };
        window.Show(); window.UpdateLayout();
        try
        {
            Assert.Equal(Color.Parse(DesignTokens.TaskBackground), ((ISolidColorBrush)toolbar.Background!).Color);
            var buttons = toolbar.GetVisualDescendants().OfType<Button>().ToArray();
            Assert.All(buttons, b => Assert.IsNotType<string>(b.Content));
            Assert.All(buttons, b => Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(b))));
            var rectangle = Assert.Single(buttons, b => AutomationProperties.GetName(b) == "矩形");
            editor.Select(AnnotationTool.Rectangle);
            Assert.Equal(Color.Parse(DesignTokens.TaskSelected), ((ISolidColorBrush)rectangle.Background!).Color);
            Assert.Equal(Color.Parse(DesignTokens.SelectedHover), ((ISolidColorBrush)rectangle.Resources["ButtonBackgroundPointerOver"]!).Color);
            Assert.Equal(Color.Parse(DesignTokens.SelectedPressed), ((ISolidColorBrush)rectangle.Resources["ButtonBackgroundPressed"]!).Color);
            var hover = rectangle.Resources["ButtonBackgroundPointerOver"];
            editor.ChangeSize(1);
            Assert.Same(hover, rectangle.Resources["ButtonBackgroundPointerOver"]);
            editor.Select(null);
            Assert.Equal(Color.Parse(DesignTokens.TaskHover), ((ISolidColorBrush)rectangle.Resources["ButtonBackgroundPointerOver"]!).Color);
            Assert.Equal(Colors.Transparent, ((ISolidColorBrush)rectangle.Background!).Color);
            Preview(window, "annotation-toolbar");
        }
        finally { window.Close(); }
    }

    [Fact]
    public void FilledAccentKeepsIconsAndTextReadable()
    {
        static double Luminance(Color color)
        {
            static double Channel(byte value) { var n = value / 255.0; return n <= .04045 ? n / 12.92 : Math.Pow((n + .055) / 1.055, 2.4); }
            return .2126 * Channel(color.R) + .7152 * Channel(color.G) + .0722 * Channel(color.B);
        }
        foreach (var fill in new[] { DesignTokens.Accent, DesignTokens.AccentHover, DesignTokens.AccentPressed })
            Assert.True((Luminance(Color.Parse(fill)) + .05) / (Luminance(Color.Parse(DesignTokens.OnAccent)) + .05) >= 4.5);
        foreach (var fill in new[] { DesignTokens.TaskSelected, DesignTokens.SelectedHover, DesignTokens.SelectedPressed })
            Assert.True((Luminance(Color.Parse(DesignTokens.Accent)) + .05) / (Luminance(Color.Parse(fill)) + .05) >= 4.5);
        Assert.True((Luminance(Color.Parse(DesignTokens.TaskText)) + .05) / (Luminance(Color.Parse(DesignTokens.TaskBackground)) + .05) >= 7);
    }

    private static void Preview(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("TBOX_UI_PREVIEWS") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        var size = window.Bounds.Size;
        using var preview = new RenderTargetBitmap(new PixelSize(Math.Max(1, (int)size.Width), Math.Max(1, (int)size.Height)), new Vector(96, 96));
        preview.Render(window); preview.Save(Path.Combine(directory, name + ".png"));
    }
}
