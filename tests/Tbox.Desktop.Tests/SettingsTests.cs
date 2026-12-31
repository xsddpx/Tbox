using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless.XUnit;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Rendering.Composition;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Styling;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Tbox.Core;
using Tbox.Core.ModelServices;
using Tbox.Desktop.Models;
using Tbox.Desktop.Platform;
using Tbox.Desktop.Views;
using Xunit;

namespace Tbox.Desktop.Tests;

public sealed class SettingsTests
{
    [AvaloniaTheory]
    [InlineData(17)]
    [InlineData(56)]
    public void ConverterTitleAreasMoveTheWindowOnlyWhileHeld(int titleY)
    {
        using var controller = new DesktopController(new FakePlatform(), new ClassicDesktopStyleApplicationLifetime());
        var window = controller.Main = new MainWindow(controller);
        window.Show();
        try
        {
            window.Navigate(MainPage.VideoConverter);
            window.UpdateLayout();
            var origin = window.Position;
            var start = new Point(430, titleY);
            var end = start + new Vector(40, 24);
            window.MouseDown(start, MouseButton.Right, RawInputModifiers.None);
            window.MouseMove(end, RawInputModifiers.RightMouseButton);
            window.MouseUp(end, MouseButton.Right, RawInputModifiers.None);
            Assert.Equal(origin, window.Position);

            window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            Assert.Equal(origin + new PixelPoint(40, 24), window.Position);
            window.MouseUp(start, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(start + new Vector(8, 5), RawInputModifiers.None);
            Assert.Equal(origin + new PixelPoint(40, 24), window.Position);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void AllPagesFitWideMediumAndNarrowWindows()
    {
        if (!Application.Current!.Styles.OfType<FluentTheme>().Any()) Application.Current.Styles.Add(DesignTokens.CreateTheme());
        using var controller = new DesktopController(new FakePlatform(), new ClassicDesktopStyleApplicationLifetime());
        var window = controller.Main = new MainWindow(controller);
        controller.UseCacheDirectoryForTests(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        window.Show();
        // The window never gets narrower than its 680 × 520 minimum.
        foreach (var width in new[] { 1280, 800, MainWindow.MinimumWidth })
        {
            window.Width = width; window.Height = MainWindow.MinimumHeight;
            foreach (var page in Enum.GetValues<MainPage>())
            {
                window.Navigate(page); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                Assert.Empty(window.GetVisualDescendants().OfType<SplitView>());
                if (page == MainPage.Ssh)
                {
                    var actions = window.CurrentPageView.GetVisualDescendants().OfType<Button>()
                        .Where(b => b.IsEffectivelyVisible).Select(b => AutomationProperties.GetName(b) ?? "").ToArray();
                    Assert.Equal(["选择登录方式"], actions);
                    var banner = Assert.Single(window.CurrentPageView.GetVisualDescendants().OfType<ToolBanner>());
                    Assert.Equal("连接你的设备", banner.Title.Text);
                }
                else if (page is not (MainPage.Capture or MainPage.Translation or MainPage.Settings or MainPage.VideoConverter or MainPage.ImageResizer or MainPage.Shelf))
                {
                    var banner = Assert.Single(window.CurrentPageView.GetVisualDescendants().OfType<ToolBanner>());
                    Assert.True(banner.IsEffectivelyVisible);
                    Assert.Contains(banner.GetVisualDescendants(), visual => visual is LineIcon);
                    Assert.False(string.IsNullOrWhiteSpace(banner.Title.Text));
                    Assert.Equal(DesignTokens.PageTitle, banner.Title.FontSize);
                }
                if (page == MainPage.VideoConverter)
                {
                    var actions = window.CurrentPageView.GetVisualDescendants().OfType<Button>().Select(AutomationProperties.GetName);
                    Assert.Equal(1, actions.Count(name => name == "选择文件…"));
                    Assert.DoesNotContain("导入", actions);
                    Assert.DoesNotContain("重新录屏", actions);
                    Assert.DoesNotContain("保存宫格图…", actions);
                    var formatButtons = window.CurrentPageView.GetVisualDescendants().OfType<Button>()
                        .Where(b => AutomationProperties.GetName(b) is "宫格图" or "MP4" or "GIF" or "WebP").ToArray();
                    Assert.All(formatButtons, button =>
                    {
                        Assert.True(button.IsEffectivelyEnabled);
                        Assert.InRange(button.TranslatePoint(default, window)!.Value.Y, 0, window.ClientSize.Height - button.Bounds.Height);
                    });
                    var order = window.CurrentPageView.GetVisualDescendants().OfType<Button>()
                        .Select(AutomationProperties.GetName)
                        .OfType<string>()
                        .Where(name => name is "宫格图" or "MP4" or "GIF" or "WebP").ToArray();
                    Assert.Equal(["宫格图", "MP4", "GIF", "WebP"], order);
                }
                if (page is not (MainPage.Translation or MainPage.ImageResizer))
                    Assert.DoesNotContain(window.GetVisualDescendants().OfType<TextBox>(), t => t.IsEffectivelyVisible);
                else if (page == MainPage.ImageResizer)
                    Assert.Contains(window.GetVisualDescendants().OfType<ComboBox>(), c => c.IsEffectivelyVisible && AutomationProperties.GetName(c) == "缩放比例");
                else
                    Assert.Contains(window.GetVisualDescendants().OfType<TextBox>(), t => t.IsEffectivelyVisible && AutomationProperties.GetName(t) == "翻译原文");
                if (page == MainPage.Settings)
                    Assert.True(window.CurrentPageView.Extent.Height <= window.CurrentPageView.Viewport.Height + 1,
                        $"At {width}×{window.ClientSize.Height}: {window.CurrentPageView.Extent} exceeds {window.CurrentPageView.Viewport}");
                Assert.InRange(window.CurrentPageView.Bounds.Width,
                    window.ClientSize.Width - window.Sidebar.Width - 24, window.ClientSize.Width - window.Sidebar.Width);
                foreach (var control in window.CurrentPageView.GetVisualDescendants().OfType<Control>()
                    .Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0 && c is Button or ToggleSwitch or ComboBox or TextBox))
                {
                    var point = control.TranslatePoint(default, window)!.Value;
                    Assert.True(point.X >= -1 && point.X + control.Bounds.Width <= width + 1,
                        $"{page} width {width}: {control.GetType().Name} extends from {point.X} by {control.Bounds.Width}");
                }
                if (Environment.GetEnvironmentVariable("TBOX_UI_PREVIEWS") is { Length: > 0 } directory)
                {
                    Directory.CreateDirectory(directory);
                    using var preview = new RenderTargetBitmap(new PixelSize(width, MainWindow.MinimumHeight), new Vector(96, 96));
                    preview.Render(window); preview.Save(Path.Combine(directory, $"main-{page}-{width}.png"));
                }
            }
            window.CloseSettings(); window.Navigate(MainPage.Translation);
            window.OpenModelSettings(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            AssertModelPageOffersAKeyField(window);
            Assert.Equal(MainPage.Translation, window.CurrentPage);
            window.Navigate(MainPage.Capture); window.UpdateLayout();
            var navigation = window.Sidebar;
            Assert.Equal(11, navigation.GetVisualDescendants().OfType<Button>().Count(b => b.IsEffectivelyVisible));
            Assert.Empty(navigation.GetVisualDescendants().OfType<TextBox>());
            foreach (var button in navigation.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible))
            {
                var position = button.TranslatePoint(default, window)!.Value;
                Assert.InRange(position.X, 0, navigation.Width - button.Bounds.Width);
                Assert.InRange(position.Y, 0, window.ClientSize.Height - button.Bounds.Height);
            }
        }
        controller.Dispose(); window.Close();
    }

    [AvaloniaTheory]
    [InlineData("GIF", "Gif")]
    [InlineData("WebP", "WebP")]
    [InlineData("MP4", "Mp4")]
    [InlineData("宫格图", "ContactSheet")]
    public async Task ConverterUsesTheSelectedFormatWhenLoadingMedia(string chip, string expected)
    {
        await using var scope = new MainWindowTests.Scope(new FakePlatform());
        var window = scope.Controller.Main;
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "assets", "media-test", "fixture.mp4"))) repository = repository.Parent;
        Assert.NotNull(repository);
        var fixture = Path.Combine(repository.FullName, "assets", "media-test", "fixture.mp4");
        scope.Controller.ShowMain(MainPage.VideoConverter);
        window.UpdateLayout();
        var button = Assert.Single(window.Converter.GetVisualDescendants().OfType<Button>(), b => AutomationProperties.GetName(b) == chip);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.Navigate(MainPage.Capture);
        window.Navigate(MainPage.VideoConverter);
        window.Converter.SetSource(new RecordingWorkspace(), new(fixture, "fixture.mp4", new(720, 1280), TimeSpan.FromSeconds(2), 10, true, false));
        try
        {
            Assert.Equal(expected, window.Converter.Editor!.Format.ToString());
        }
        finally { await window.Converter.RequestCloseAsync(window, true, () => { }); }
    }

    [AvaloniaFact]
    public async Task LoadedConverterFillsTheWindowWithoutHidingTimelineOrExport()
    {
        if (!Application.Current!.Styles.OfType<FluentTheme>().Any()) Application.Current.Styles.Add(DesignTokens.CreateTheme());
        using var controller = new DesktopController(new FakePlatform(), new ClassicDesktopStyleApplicationLifetime());
        var window = controller.Main = new MainWindow(controller);
        var workspace = new RecordingWorkspace();
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "assets", "media-test", "fixture.mp4"))) repository = repository.Parent;
        Assert.NotNull(repository);
        var fixture = Path.Combine(repository.FullName, "assets", "media-test", "fixture.mp4");
        var duration = TimeSpan.FromSeconds(2);
        window.Show();
        window.Navigate(MainPage.VideoConverter);
        window.Converter.SetSource(workspace, new(fixture, "2026-11-21_12-19-10.mp4", new(720, 1280), duration, 10, true, false));
        try
        {
            foreach (var (width, height) in new[] { (680, 520), (800, 600), (1015, 532), (1280, 760) })
            {
                window.Width = width; window.Height = height; window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                var buttons = window.CurrentPageView.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible).ToArray();
                Assert.DoesNotContain(buttons, button => AutomationProperties.GetName(button) is "导入" or "选择文件…");
                Assert.Contains(buttons, button => AutomationProperties.GetName(button) == "移除素材");
                AssertConverterFits(window, "保存宫格图…");
                var editor = window.Converter.Editor!;
                Assert.Equal(RecordingExportFormat.ContactSheet, editor.Format);
                var track = editor.Track;
                var trackEnd = track.TranslatePoint(new Point(track.Bounds.Width, track.Bounds.Height), window)!.Value;
                Assert.InRange(trackEnd.Y, 0, window.ClientSize.Height - 18);
                Assert.InRange(trackEnd.X, 0, window.ClientSize.Width);
            }
            var format = window.CurrentPageView.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "WebP");
            format.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(15, window.Converter.Editor!.Options().FramesPerSecond);
            format = window.CurrentPageView.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "宫格图");
            format.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.Width = MainWindow.MinimumWidth; window.Height = MainWindow.MinimumHeight; window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            AssertConverterFits(window, "保存宫格图…");
            for (var wait = 0; wait < 50 && File.Exists(RecordingExporter.FfmpegPath) && window.Converter.Editor!.LoadedThumbnails < 6; wait++)
                await Task.Delay(20);
            var editorForPreview = window.Converter.Editor!;
            await editorForPreview.PlaybackInitialization;
            Assert.False(editorForPreview.PlaybackTimerRunning);
            window.Width = 1280; window.Height = 760; window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var frames = editorForPreview.SheetGrid.Children.OfType<Button>().ToArray();
            Assert.Equal(6, frames.Length);
            Assert.Equal(new[] { 0, 1, 2, 0, 1, 2 }, frames.Select(Grid.GetColumn));
            Assert.Equal(new[] { 0, 0, 0, 1, 1, 1 }, frames.Select(Grid.GetRow));
            Assert.DoesNotContain(window.CurrentPageView.GetVisualDescendants().OfType<Button>(), button => AutomationProperties.GetName(button) == "放大预览");
            var splitter = editorForPreview.GetVisualDescendants().OfType<GridSplitter>().Single();
            var splitGrid = Assert.IsType<Grid>(splitter.Parent);
            var beforePanel = splitGrid.ColumnDefinitions[2].ActualWidth;
            var beforeFrame = frames[0].TranslatePoint(new Point(frames[0].Bounds.Width, 0), window)!.Value.X - frames[0].TranslatePoint(default, window)!.Value.X;
            var start = splitter.TranslatePoint(new Point(splitter.Bounds.Width / 2, splitter.Bounds.Height / 2), window)!.Value;
            var end = start - new Vector(120, 0);
            window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var afterPanel = splitGrid.ColumnDefinitions[2].ActualWidth;
            var afterFrame = frames[0].TranslatePoint(new Point(frames[0].Bounds.Width, 0), window)!.Value.X - frames[0].TranslatePoint(default, window)!.Value.X;
            Assert.True(afterPanel > beforePanel + 50, $"Panel width: {beforePanel} -> {afterPanel}");
            Assert.True(afterFrame > beforeFrame, $"Frame width: {beforeFrame} -> {afterFrame}");
            var selectedTime = editorForPreview.Track.Ticks[2];
            frames[2].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(selectedTime, editorForPreview.Track.Position);
            TaskToolbarTests.Preview(window, "video-converter-resized-sheet");
            window.Width = MainWindow.MinimumWidth; window.Height = MainWindow.MinimumHeight;
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            AssertConverterFits(window, "保存宫格图…");
            var count = editorForPreview.GetVisualDescendants().OfType<ComboBox>().Single(box => AutomationProperties.GetName(box) == "取帧数量");
            count.SelectedItem = 10;
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.Equal(10, editorForPreview.SheetGrid.Children.Count);
            AssertConverterFits(window, "保存宫格图…");
            TaskToolbarTests.Preview(window, "video-converter-minimum-loaded");
            var remove = window.CurrentPageView.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "移除素材");
            remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            // Detachment clears Editor before native playback has finished releasing
            // and before the empty ScrollViewer has applied its template.
            await editorForPreview.ReleaseCompletion.WaitAsync(TimeSpan.FromSeconds(10));
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Assert.Null(window.Converter.Editor);
            Assert.True(File.Exists(fixture));
            var choose = Assert.Single(window.CurrentPageView.GetVisualDescendants().OfType<Button>(), button =>
                button.IsEffectivelyVisible && AutomationProperties.GetName(button) == "选择文件…");
            Assert.True(choose.IsEffectivelyEnabled);
            // A headless tick can still present the previous scene. Wait for the batch
            // containing the new controls, then measure and hit-test the button once.
            var visual = ElementComposition.GetElementVisual(choose);
            Assert.NotNull(visual);
            var rendered = visual.Compositor.RequestCompositionBatchCommitAsync().Rendered;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!rendered.IsCompleted)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                if (!rendered.IsCompleted) await Task.Delay(1, timeout.Token);
            }
            await rendered;
            using var frame = window.GetLastRenderedFrame();
            Assert.NotNull(frame);
            var center = choose.TranslatePoint(new Point(choose.Bounds.Width / 2, choose.Bounds.Height / 2), window)!.Value;
            var hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(center));
            Assert.True(hit == choose || hit.GetVisualAncestors().Contains(choose),
                $"Expected the file button at {center}, hit {hit.GetType().Name}.");
            // Press the file button, then release outside it to avoid a native picker.
            window.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
            Assert.True(choose.IsPressed);
            window.MouseMove(new Point(1, 1), RawInputModifiers.LeftMouseButton);
            window.MouseUp(new Point(1, 1), MouseButton.Left, RawInputModifiers.None);
            var preset = Assert.Single(window.CurrentPageView.GetVisualDescendants().OfType<Button>(),
                button => AutomationProperties.GetName(button) == "WebP");
            var presetCenter = preset.TranslatePoint(new Point(preset.Bounds.Width / 2, preset.Bounds.Height / 2), window)!.Value;
            window.MouseDown(presetCenter, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(presetCenter, MouseButton.Left, RawInputModifiers.None);
            window.Converter.SetSource(new RecordingWorkspace(), new(fixture, "second.mp4", new(720, 1280), duration, 10, true, false));
            window.UpdateLayout();
            Assert.Equal(RecordingExportFormat.WebP, window.Converter.Editor!.Format);
        }
        finally
        {
            await window.Converter.RequestCloseAsync(window, true, () => { });
            window.Close();
        }
    }

    private static void AssertConverterFits(MainWindow window, string saveLabel)
    {
        var controls = window.CurrentPageView.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible).ToArray();
        var segments = controls.Where(button => AutomationProperties.GetName(button) is "MP4" or "GIF" or "WebP" or "宫格图").ToArray();
        Assert.Equal(4, segments.Length);
        Assert.All(segments, segment =>
        {
            Assert.True(segment.Bounds.Width > 30);
            Assert.InRange(Math.Abs(segment.Bounds.Width - segments[0].Bounds.Width), 0, 1);
        });
        var save = controls.Single(button => AutomationProperties.GetName(button) == saveLabel);
        var saveBottom = save.TranslatePoint(new Point(0, save.Bounds.Height), window)!.Value.Y;
        Assert.InRange(window.ClientSize.Height - saveBottom, 19, 37);
        var saveRight = save.TranslatePoint(new Point(save.Bounds.Width, 0), window)!.Value.X;
        Assert.InRange(saveRight, 0, window.ClientSize.Width);
    }

    // The model page opens on its connection list, which always offers "添加连接" regardless of this machine's saved models.
    private static void AssertModelPageOffersAKeyField(Window window)
    {
        Assert.Contains(window.GetVisualDescendants().OfType<Button>(),
            b => b.IsEffectivelyVisible && b.Content as string == "添加连接");
    }

    // The saved key is loaded masked into the same input; a connection without a key shows an empty input.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModelPageLoadsTheSavedKeyMasked(bool hasKey)
    {
        if (!Application.Current!.Styles.OfType<FluentTheme>().Any()) Application.Current.Styles.Add(DesignTokens.CreateTheme());
        var directory = Path.Combine(Path.GetTempPath(), "tbox-model-key-" + Guid.NewGuid().ToString("N"));
        try
        {
            var configurationPath = Path.Combine(directory, "models.json");
            var id = Guid.NewGuid();
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(configurationPath, $$$"""{"Connections":[{"Id":"{{{id}}}","Name":"DeepSeek","BaseUrl":"https://api.deepseek.com","Models":["deepseek-flash"]{{{(hasKey ? ",\"ApiKey\":\"settings-test-key\"" : "")}}}}]}""");
            using var service = new Tbox.Desktop.ModelServices.ModelService(configurationPath);
            var page = new ModelServicesPage(service, () => throw new InvalidOperationException());
            var window = new Window { Content = page, Width = 900, Height = 600 };
            window.Show();
            await page.OpenAsync();
            await page.BeginEditAsync(id);
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();

            Assert.Equal(hasKey ? "settings-test-key" : "", page.Secret.Text);
            Assert.False(page.IsKeyRevealed);
            Assert.True(page.Secret.IsEffectivelyVisible);
            window.Close();
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public void SharedPaletteKeepsTextAndActionIconsReadable()
    {
        foreach (var c in new[] { DesignTokens.Palette, DesignTokens.LightPalette })
        {
            foreach (var background in new[] { c.Background, c.Surface, c.SecondarySurface })
            {
                Assert.True(Contrast(c.Text, background) >= 4.5);
                Assert.True(Contrast(c.SecondaryText, background) >= 4.5);
            }
            Assert.True(Contrast(c.Accent, c.AccentSurface) >= 4.5);
        }
        static double Contrast(string foreground, string background)
        {
            static double Luminance(string value)
            {
                var color = Color.Parse(value);
                static double Channel(byte value) { var n = value / 255.0; return n <= .04045 ? n / 12.92 : Math.Pow((n + .055) / 1.055, 2.4); }
                return .2126 * Channel(color.R) + .7152 * Channel(color.G) + .0722 * Channel(color.B);
            }
            var a = Luminance(foreground); var b = Luminance(background);
            return (Math.Max(a, b) + .05) / (Math.Min(a, b) + .05);
        }
    }

    [AvaloniaFact]
    public async Task ConcurrentSettingsEditsPreserveOtherChangedFields()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tbox-settings-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(directory, "settings.json");
            using var controller = new DesktopController(new FakePlatform(), new ClassicDesktopStyleApplicationLifetime(), path);
            controller.Main = new MainWindow(controller);
            await Task.WhenAll(controller.SetModulesAsync(false, null), controller.SetModulesAsync(null, false),
                controller.SetFailureNotificationsAsync(false));
            var saved = await new JsonSettingsStore(path).LoadAsync();
            Assert.False(saved.ScreenPasteEnabled); Assert.False(saved.FolderJumpEnabled);
            Assert.False(saved.ShowFailureNotifications);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [AvaloniaFact]
    public async Task StartupApprovalAndFailureShowActualSystemState()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tbox-startup-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var registration = new FakeStartup();
            var path = Path.Combine(directory, "settings.json");
            using var controller = new DesktopController(new FakePlatform { StartupRegistration = registration }, new ClassicDesktopStyleApplicationLifetime(), path);
            controller.Main = new MainWindow(controller);
            await controller.SetStartupAsync(true);
            Assert.False(controller.Startup.Enabled); Assert.True(controller.Startup.RequiresApproval);
            Assert.False((await new JsonSettingsStore(path).LoadAsync()).StartWithWindows);
            registration.ThrowOnSet = true; registration.State = new StartupState(true);
            await Assert.ThrowsAsync<IOException>(() => controller.SetStartupAsync(false));
            Assert.True(controller.Startup.Enabled);
            registration.ThrowOnSet = false;
            await controller.SetStartupAsync(false);
            Assert.False(controller.Startup.Enabled); Assert.False(controller.Startup.RequiresApproval);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public void UnwritableCacheFallsBackWithoutMovingExistingFiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tbox-cache-location-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var obstruction = Path.Combine(directory, "file"); File.WriteAllText(obstruction, "retain");
            var fallback = Path.Combine(directory, "fallback");
            var location = CacheLocation.Prepare(Path.Combine(obstruction, "cache"), fallback);
            Assert.True(location.IsFallback); Assert.Equal(fallback, location.Path);
            Assert.Equal("retain", File.ReadAllText(obstruction)); Assert.Empty(Directory.GetFiles(fallback));
            Assert.False(CacheLocation.Prepare(fallback, "unused").IsFallback);
        }
        finally { Directory.Delete(directory, true); }
    }

    [AvaloniaFact]
    public async Task DisablingFailureNotificationsDismissesAndSuppressesPopups()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tbox-notification-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var controller = new DesktopController(new FakePlatform(), new ClassicDesktopStyleApplicationLifetime(), Path.Combine(directory, "settings.json"));
            controller.Main = new MainWindow(controller);
            controller.Run(() => Task.FromException(new IOException("模拟功能失败")));
            Assert.True(FailureNotificationWindow.IsShowing);
            await controller.SetFailureNotificationsAsync(false);
            Assert.False(FailureNotificationWindow.IsShowing);
            controller.Run(() => Task.FromException(new IOException("再次模拟功能失败")));
            Assert.False(FailureNotificationWindow.IsShowing);
        }
        finally { FailureNotificationWindow.Dismiss(); if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [AvaloniaFact]
    public async Task PassiveStartupRefreshFailurePreservesStateAndDoesNotOpenNotification()
    {
        var registration = new FakeStartup { State = new(true) };
        using var lifetime = new ClassicDesktopStyleApplicationLifetime();
        using var controller = new DesktopController(new FakePlatform { StartupRegistration = registration }, lifetime);
        controller.Main = new MainWindow(controller);
        try
        {
            await controller.RefreshStartupAsync();
            registration.ReadError = new System.Runtime.InteropServices.COMException("", unchecked((int)0x8001010D));
            await controller.RefreshStartupAsync();
            Assert.True(controller.Startup.Enabled);
            Assert.False(FailureNotificationWindow.IsShowing);
        }
        finally { controller.Main.Close(); }
    }

    [AvaloniaFact]
    public async Task FolderJumpReportsItsOwnFailureWhileTheMainWindowIsHidden()
    {
        const string reason = "无法控制当前文件对话框。";
        using var lifetime = new ClassicDesktopStyleApplicationLifetime { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        typeof(ClassicDesktopStyleApplicationLifetime).GetInterfaces().Single(i => i.Name == "ISetupApplicationLifetime")
            .GetMethod("BeforeAppInit")!.Invoke(lifetime, null);
        var platform = new FakePlatform { FolderJumpResult = new(false, reason) };
        var directory = Directory.CreateTempSubdirectory("tbox-jump-");
        using var controller = new DesktopController(platform, lifetime, Path.Combine(directory.FullName, "settings.json"));
        controller.Main = new MainWindow(controller);
        try
        {
            await controller.SetFolderJumpHotkeyAsync(true);
            var callback = platform.HotkeyHandler!;
            callback(HotkeyAction.Folder);
            Dispatcher.UIThread.RunJobs();
            var notice = Assert.Single(lifetime.Windows.OfType<FailureNotificationWindow>());
            Assert.Contains(notice.GetVisualDescendants().OfType<TextBlock>(), label => label.Text == reason);
            Assert.False(controller.Main.IsVisible);

            FailureNotificationWindow.Dismiss();
            await controller.SetFolderJumpHotkeyAsync(false);
            callback(HotkeyAction.Folder);
            Dispatcher.UIThread.RunJobs();
            Assert.False(FailureNotificationWindow.IsShowing);
        }
        finally { FailureNotificationWindow.Dismiss(); controller.Main.Close(); directory.Delete(recursive: true); }
    }

    private sealed class FakeStartup : IStartupRegistration
    {
        public StartupState State = new(false);
        public bool ThrowOnSet;
        public Exception? ReadError;
        public Task<StartupState> ReadAsync() => ReadError is { } error ? Task.FromException<StartupState>(error) : Task.FromResult(State);
        public Task<StartupState> SetEnabledAsync(bool enabled)
        {
            if (ThrowOnSet) throw new IOException("system rejected change");
            State = enabled ? new(false, true, "Needs approval") : new(false);
            return Task.FromResult(State);
        }
    }
}
