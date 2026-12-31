using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tbox.Core;
using Tbox.Desktop.Models;
using Tbox.Desktop.Platform;
using Tbox.Desktop.Views;
using Xunit;

namespace Tbox.Desktop.Tests;

public sealed class QuickLookWindowTests
{
    [AvaloniaFact]
    public async Task PreviewFiltersPersistAndDisabledTypesOnlyShowFileInformation()
    {
        await using var scope = new MainWindowTests.Scope(new FakePlatform());
        await scope.InitializeAsync();
        var controller = scope.Controller;
        controller.ShowMain(MainPage.QuickLook);
        var main = controller.Main;
        main.UpdateLayout();
        foreach (var title in new[] { "图片", "文本", "音频" })
        {
            var toggle = Assert.Single(main.CurrentPageView.GetVisualDescendants().OfType<ToggleSwitch>(),
                item => Avalonia.Automation.AutomationProperties.GetName(item) == title);
            Assert.True(toggle.IsChecked);
            toggle.IsChecked = false;
        }
        // Issue the three changes without waiting between clicks. Later writes
        // must apply to the most recently saved options, even on a slow disk.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (controller.Settings.QuickLook is not { PreviewImages: false, PreviewText: false, PreviewAudio: false })
            await Task.Delay(10, timeout.Token);
        var settings = (await scope.ReadSettingsAsync()).QuickLook;
        Assert.False(settings.PreviewImages || settings.PreviewText || settings.PreviewAudio);
        var context = new QuickLookContext(new FakeQuickLook(), 1, 1920, 1080, () => throw new InvalidOperationException(), settings);
        foreach (var path in new[] { "test.png", "test.svg", "test.txt", "test.md", "test.MP3" })
        {
            using var info = QuickLookPreview.Create(path, context);
            Assert.IsType<QuickLookInfo>(info);
        }
        using var audio = QuickLookPreview.Create("test.flac", context with { Settings = new() });
        Assert.IsType<QuickLookVideo>(audio);
        using var pdf = QuickLookPreview.Create("test.pdf", context);
        Assert.IsType<QuickLookPdf>(pdf);
    }

    [AvaloniaFact]
    public async Task BuiltInAudioWaitsForPlayAndReleasesTheLocalFile()
    {
        if (!OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory("tbox-quick-audio-");
        var path = Path.Combine(directory.FullName, "silence.wav");
        try
        {
            using (var wav = new BinaryWriter(File.Create(path)))
            {
                wav.Write("RIFF"u8); wav.Write(32036); wav.Write("WAVEfmt "u8); wav.Write(16);
                wav.Write((short)1); wav.Write((short)1); wav.Write(8000); wav.Write(16000);
                wav.Write((short)2); wav.Write((short)16); wav.Write("data"u8); wav.Write(32000); wav.Write(new byte[32000]);
            }
            LibVLCSharp.Shared.Core.Initialize();
            using var engine = new LibVLCSharp.Shared.LibVLC("--aout=dummy", "--no-metadata-network-access");
            var context = new QuickLookContext(new FakeQuickLook(), 1, 1920, 1080, () => Task.FromResult(engine), new());
            var preview = Assert.IsType<QuickLookVideo>(QuickLookPreview.Create(path, context));
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                await preview.MeasureAsync(timeout.Token);
                await preview.LoadAsync(timeout.Token);
                Assert.False(preview.IsPlaying);
                preview.TogglePlayback();
                while (!preview.IsPlaying) await Task.Delay(10, timeout.Token);
                preview.TogglePlayback();
                while (preview.IsPlaying) await Task.Delay(10, timeout.Token);
            }
            finally { preview.Dispose(); await preview.DisposalTask; }
            using var exclusive = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.Equal(32044, exclusive.Length);
        }
        finally { directory.Delete(true); }
    }

    [AvaloniaFact]
    public async Task ActivationOpensTheSelectionWalksTheFolderAndClosesOnTheSecondPress()
    {
        using var scope = await Scope.CreateAsync();
        // .bin with binary content shows the information page, which carries the type line checked below.
        var (a, b, c) = (scope.Bytes("a.bin", [0, 1]), scope.Bytes("b.bin", [0, 1]), scope.Bytes("c.bin", [0, 1]));
        scope.Source.Selection = new QuickLookSelection([b], false);
        scope.Source.Folder = [a, b, c];
        Assert.True(scope.Source.SpaceToActivate);

        await scope.ActivateAsync();
        var window = Assert.IsType<QuickLookWindow>(scope.Controller.QuickLookWindow);
        Assert.True(window.IsVisible);
        Assert.Equal((b, 3), (window.CurrentPath, window.ItemCount));
        Assert.Equal("b.bin - 速览", window.Title);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "(2/3)");
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "用 记事本 打开");
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "文件类型: 文本文档");

        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        await scope.SettleAsync();
        Assert.Equal(c, window.CurrentPath);
        await WaitForNavigationAsync();
        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        await scope.SettleAsync();
        Assert.Equal(a, window.CurrentPath); // Wraps around like Peek.

        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        await scope.SettleAsync();
        Assert.Equal([a], scope.Source.Opened);

        // Pressing the key again with the same file selected closes the window.
        scope.Source.Selection = new QuickLookSelection([a], false);
        await scope.ActivateAsync();
        Assert.False(window.IsVisible);
        Assert.Null(window.CurrentPath);
        Assert.Equal(0, window.ItemCount);
    }

    [AvaloniaFact]
    public async Task DismissDropsLargeFolderAndIgnoresLateSelection()
    {
        using var scope = await Scope.CreateAsync();
        var path = scope.File("selection.txt");
        scope.Source.Selection = new QuickLookSelection([path], false);
        scope.Source.Folder = [path, .. Enumerable.Range(0, 10000).Select(i => $"file-{i}.txt")];
        await scope.ActivateAsync();
        var window = scope.Controller.QuickLookWindow!;
        Assert.Equal(10001, window.ItemCount);

        var selection = new TaskCompletionSource<QuickLookSelection?>(TaskCreationOptions.RunContinuationsAsynchronously);
        scope.Source.PendingSelection = selection.Task;
        var pending = window.ToggleAsync(window.Handle + 1);
        Assert.False(pending.IsCompleted);
        window.Dismiss();
        selection.SetResult(new QuickLookSelection([scope.File("late.txt")], false));
        await pending;
        Assert.False(window.IsVisible);
        Assert.Null(window.CurrentPath);
        Assert.Equal(0, window.ItemCount);
    }

    [AvaloniaFact]
    public async Task MultipleSelectionWalksOnlyTheSelectedItemsAndEscCloses()
    {
        using var scope = await Scope.CreateAsync();
        var (a, c) = (scope.File("a.txt"), scope.File("c.txt"));
        scope.Source.Selection = new QuickLookSelection([a, c], true);
        scope.Source.Folder = [a, scope.File("b.txt"), c];
        await scope.ActivateAsync();
        var window = scope.Controller.QuickLookWindow!;
        Assert.Equal(2, window.ItemCount);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        await scope.SettleAsync();
        Assert.False(window.IsVisible);
    }

    [AvaloniaFact]
    public async Task AMinimizedPreviewOpensAgainRestored()
    {
        using var scope = await Scope.CreateAsync();
        var a = scope.File("a.txt");
        scope.Source.Selection = new QuickLookSelection([a], false);
        await scope.ActivateAsync();
        var window = scope.Controller.QuickLookWindow!;
        // Minimized from the taskbar or by Win+D: the next press must open it, not close it.
        window.WindowState = WindowState.Minimized;
        await scope.ActivateAsync();
        Assert.True(window.IsVisible);
        Assert.Equal(WindowState.Normal, window.WindowState);
        // Closed while minimized, it still opens restored.
        window.WindowState = WindowState.Minimized;
        window.Dismiss();
        await scope.ActivateAsync();
        Assert.True(window.IsVisible);
        Assert.Equal(WindowState.Normal, window.WindowState);
    }

    [AvaloniaFact]
    public async Task ArrowsNeverMoveFocusToAButtonAndSpaceReleaseClicksNothing()
    {
        using var scope = await Scope.CreateAsync();
        var (a, b) = (scope.File("a.txt"), scope.File("b.txt"));
        scope.Source.Selection = new QuickLookSelection([a, b], true);
        await scope.ActivateAsync();
        var window = scope.Controller.QuickLookWindow!;
        foreach (var key in new[] { Key.Right, Key.Down, Key.Left, Key.Up, Key.Tab })
        {
            await WaitForNavigationAsync();
            window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
            await scope.SettleAsync();
            Assert.IsNotType<Button>(window.FocusManager?.GetFocusedElement());
        }
        // Even with a title-bar button focused, the Space released after opening must not click it.
        var pin = window.GetVisualDescendants().OfType<Button>().First(button => ToolTip.GetTip(button) as string == "将窗口固定为当前大小");
        pin.Focusable = true; pin.Focus();
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        await scope.SettleAsync();
        Assert.False(window.Pinned);
        Assert.True(window.IsVisible);
    }

    [AvaloniaFact]
    public async Task TextMarkdownAndSvgOpenInTheirOwnPreviews()
    {
        using var scope = await Scope.CreateAsync();
        const string Code = "class A\n{\n    int x;\n}\n";
        var code = scope.File("Program.cs", Code);
        var markdown = scope.File("README.md", "# 标题\n\n正文 **加粗** 和 `code`\n\n- [x] 完成\n- 第二项\n\n| 列 | 值 |\n| --- | --- |\n| a | 1 |\n");
        var svg = scope.File("logo.svg", "<svg xmlns='http://www.w3.org/2000/svg' width='120' height='60'><rect width='120' height='60' fill='red'/></svg>");
        var unknown = scope.File("notes", "plain words without an extension");
        var binary = scope.Bytes("blob", [0x4D, 0x5A, 0x90, 0x00, 0x03]);
        scope.Source.Selection = new QuickLookSelection([code, markdown, svg, unknown, binary], true);
        await scope.ActivateAsync();
        var window = scope.Controller.QuickLookWindow!;
        IEnumerable<string?> Texts() => window.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text);

        var editor = Assert.Single(window.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>());
        Assert.Equal(Code, editor.Text);
        Assert.True(editor.IsReadOnly);
        Assert.Contains("UTF-8", Texts());
        Assert.Contains("5 行", Texts());

        await Next(markdown);
        Assert.Contains(window.GetVisualDescendants().OfType<SelectableTextBlock>(), text => text.Inlines?.Text == "标题");
        Assert.Contains(window.GetVisualDescendants().OfType<CheckBox>(), box => box.IsChecked == true);
        Assert.Contains(window.GetVisualDescendants().OfType<SelectableTextBlock>(), text => text.Inlines?.Text == "值");

        await Next(svg);
        var image = Assert.Single(window.GetVisualDescendants().OfType<Image>(),
            preview => preview.Source is Avalonia.Media.Imaging.WriteableBitmap);
        Assert.Equal(new PixelSize(120, 60), ((Avalonia.Media.Imaging.Bitmap)image.Source!).PixelSize);

        // A file without an extension is sniffed: text opens in the editor, binary shows the information page.
        await Next(unknown);
        Assert.Equal("plain words without an extension", Assert.Single(window.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>()).Text);
        await Next(binary);
        Assert.Empty(window.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>());
        Assert.Contains("文件类型: 文本文档", Texts());

        async Task Next(string expected)
        {
            await WaitForNavigationAsync();
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            await scope.SettleAsync();
            Assert.Equal(expected, window.CurrentPath);
        }
    }

    [AvaloniaFact]
    public async Task CodePreviewUpdatesThePaletteWithoutReloadingTheFileOrLosingSelection()
    {
        using var scope = await Scope.CreateAsync();
        const string code = "class Preview { int count = 1; }";
        var path = scope.File("Preview.cs", code);
        scope.Source.Selection = new QuickLookSelection([path], true);
        await scope.ActivateAsync();
        var window = scope.Controller.QuickLookWindow!;
        var editor = Assert.Single(window.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>());
        editor.Select(6, 7);
        async Task VerifyHighlightingAsync(bool light)
        {
            // TextMate assigns colours asynchronously. Check the rendered keyword, not just the editor background.
            for (var i = 0; i < 100; i++)
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var view = editor.TextArea.TextView;
                if (view.VisualLinesValid && view.VisualLines.FirstOrDefault()?.Elements.FirstOrDefault()?
                    .TextRunProperties.ForegroundBrush is Avalonia.Media.ISolidColorBrush brush &&
                    brush.Color.B > brush.Color.R + 40 && (light ? brush.Color.G < 110 : brush.Color.G > 110)) return;
                await Task.Delay(10);
            }
            Assert.Fail("Syntax highlighting did not follow the selected appearance.");
        }
        try
        {
            await scope.Controller.SetAppearanceAsync(true);
            window.UpdateLayout();
            Assert.Equal(Avalonia.Styling.ThemeVariant.Light, editor.ActualThemeVariant);
            Assert.Equal(Avalonia.Media.Color.Parse(DesignTokens.LightPalette.Background),
                Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(editor.Background).Color);
            Assert.Equal("Preview", editor.SelectedText);
            Assert.Equal(code, editor.Text);
            await VerifyHighlightingAsync(true);
            TaskToolbarTests.Preview(window, "preferences-light-code");
            Assert.Contains(editor.TextArea.TextView, window.GetVisualDescendants());
            Assert.Contains(editor.TextArea.TextView.VisualLines, line => line.VisualLength > 0);
            await scope.Controller.SetAppearanceAsync(false);
            window.UpdateLayout();
            await VerifyHighlightingAsync(false);
            TaskToolbarTests.Preview(window, "preferences-dark-code");
            Assert.Same(editor, Assert.Single(window.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>()));
            Assert.Equal("Preview", editor.SelectedText);
        }
        finally { DesignTokens.Apply(false); }
    }

    [AvaloniaFact]
    public async Task TextFollowsTheSizeLimitAndWrapSetting()
    {
        using var scope = await Scope.CreateAsync();
        await scope.Controller.SetQuickLookAsync(current => current with { MaxTextFileSizeKb = 1, WrapText = true, TextFontSize = 20 });
        var big = scope.File("big.log", new string('x', 3000));
        scope.Source.Selection = new QuickLookSelection([big], false);
        await scope.ActivateAsync();
        var window = scope.Controller.QuickLookWindow!;
        var editor = Assert.Single(window.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>());
        Assert.Equal(1024, editor.Text.Length);
        Assert.True(editor.WordWrap);
        Assert.Equal(20, editor.FontSize);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "文件超过 1 KB，只显示开头部分");
        var saved = (await scope.ReadSettingsAsync()).QuickLook;
        Assert.Equal((1, true, 20), (saved.MaxTextFileSizeKb, saved.WrapText, saved.TextFontSize));
    }

    [AvaloniaFact]
    public async Task SystemPreviewHandlersShowAndOfficeFallsBackWhenTheyFail()
    {
        using var scope = await Scope.CreateAsync();
        var rtf = scope.File("letter.rtf", @"{\rtf1 hi}");
        var docx = scope.Docx("report.docx", "第一段", "第二段");
        scope.Source.Handlers.Add(".rtf");
        scope.Source.Selection = new QuickLookSelection([rtf, docx], true);
        await scope.ActivateAsync();
        var window = scope.Controller.QuickLookWindow!;
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "handler:letter.rtf");
        Assert.Equal(rtf, window.CurrentPath);
        var first = Assert.IsType<FakeHostedPreview>(scope.Source.Hosted);

        // No handler for .docx on this PC: Tbox reads the text out of the package.
        await WaitForNavigationAsync();
        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        await scope.SettleAsync();
        Assert.Equal(docx, window.CurrentPath);
        Assert.True(first.Disposed);
        Assert.Contains(window.GetVisualDescendants().OfType<SelectableTextBlock>(), text => text.Text == "第二段");
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text?.StartsWith("未安装 Office 预览") == true);

        // A handler that fails once shown is replaced by the same reader.
        scope.Source.Handlers.Add(".docx"); scope.Source.FailHandler = true;
        await WaitForNavigationAsync();
        window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
        await scope.SettleAsync();
        Assert.Equal(rtf, window.CurrentPath);
        var failedRtf = Assert.IsType<FakeHostedPreview>(scope.Source.Hosted);
        Assert.NotSame(first, failedRtf);
        Assert.True(failedRtf.Disposed);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "文件类型: 文本文档");

        await WaitForNavigationAsync();
        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        await scope.SettleAsync();
        Assert.Equal(docx, window.CurrentPath);
        var failedWord = Assert.IsType<FakeHostedPreview>(scope.Source.Hosted);
        Assert.NotSame(failedRtf, failedWord);
        Assert.True(failedWord.Disposed);
        Assert.Equal(["第一段", "第二段"], window.GetVisualDescendants().OfType<SelectableTextBlock>().Select(text => text.Text));
    }

    [AvaloniaFact]
    public async Task NothingSelectedShowsNoWindow()
    {
        using var scope = await Scope.CreateAsync();
        scope.Source.Selection = null;
        await scope.ActivateAsync();
        Assert.False(scope.Controller.QuickLookWindow?.IsVisible ?? false);
    }

    [AvaloniaFact]
    public async Task DeleteWithoutConfirmationMovesToTheNextItem()
    {
        using var scope = await Scope.CreateAsync();
        await scope.Controller.SetQuickLookAsync(current => current with { ConfirmFileDelete = false });
        var (a, b) = (scope.File("a.txt"), scope.File("b.txt"));
        scope.Source.Selection = new QuickLookSelection([a, b], true);
        await scope.ActivateAsync();
        var window = scope.Controller.QuickLookWindow!;
        window.KeyReleaseQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        await scope.SettleAsync();
        Assert.Equal([a], scope.Source.Deleted);
        Assert.Equal((b, 1), (window.CurrentPath, window.ItemCount));
        window.KeyReleaseQwerty(PhysicalKey.Delete, RawInputModifiers.None);
        await scope.SettleAsync();
        Assert.Null(window.CurrentPath);
        Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == "没有其他要预览的文件。");
    }

    [AvaloniaFact]
    public async Task SettingsSwitchTheActivationAndTurnTheHookOff()
    {
        using var scope = await Scope.CreateAsync();
        await scope.Controller.SetQuickLookAsync(current => current with { SpaceToActivate = false });
        Assert.False(scope.Source.SpaceToActivate);
        Assert.Equal("Ctrl+Space", scope.Source.Shortcut!.Display(false));
        await scope.Controller.SetQuickLookAsync(current => current with { Enabled = false });
        Assert.Null(scope.Source.Activated);
        Assert.False((await scope.ReadSettingsAsync()).QuickLook.Enabled);
    }

    // Match the navigation clock. A single 100 ms delay can expire after only 93 ms
    // on the Windows tick counter, so the preview would correctly ignore that key.
    private static async Task WaitForNavigationAsync()
    {
        var deadline = Environment.TickCount64 + (long)QuickLookPolicy.NavigationThrottle.TotalMilliseconds;
        long remaining;
        while ((remaining = deadline - Environment.TickCount64) > 0)
            await Task.Delay((int)remaining);
    }

    private sealed class Scope : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "tbox-quicklook-" + Guid.NewGuid().ToString("N"));
        private readonly FakePlatform _platform = new();
        public ClassicDesktopStyleApplicationLifetime Lifetime { get; } = new() { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        public DesktopController Controller { get; }
        public FakeQuickLook Source => _platform.QuickLook;

        private Scope()
        {
            typeof(ClassicDesktopStyleApplicationLifetime).GetInterfaces().Single(i => i.Name == "ISetupApplicationLifetime")
                .GetMethod("BeforeAppInit")!.Invoke(Lifetime, null);
            Directory.CreateDirectory(_directory);
            Controller = new DesktopController(_platform, Lifetime, Path.Combine(_directory, "settings.json"));
            Controller.UseCacheDirectoryForTests(Path.Combine(_directory, "cache"));
            Controller.Main = new MainWindow(Controller);
        }

        public static async Task<Scope> CreateAsync()
        {
            var scope = new Scope();
            await scope.Controller.InitializeAsync([]);
            return scope;
        }

        public string File(string name, string? text = null)
        {
            var path = Path.Combine(_directory, name);
            System.IO.File.WriteAllText(path, text ?? name);
            return path;
        }

        public string Docx(string name, params string[] paragraphs)
        {
            var path = Path.Combine(_directory, name);
            using var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create);
            using var writer = new StreamWriter(zip.CreateEntry("word/document.xml").Open());
            writer.Write("<w:document xmlns:w='http://schemas.openxmlformats.org/wordprocessingml/2006/main'><w:body>" +
                string.Concat(paragraphs.Select(p => $"<w:p><w:r><w:t>{p}</w:t></w:r></w:p>")) + "</w:body></w:document>");
            return path;
        }

        public string Bytes(string name, byte[] bytes)
        {
            var path = Path.Combine(_directory, name);
            System.IO.File.WriteAllBytes(path, bytes);
            return path;
        }

        public async Task ActivateAsync()
        {
            Source.Activated!(1);
            await SettleAsync();
        }

        public async Task SettleAsync()
        {
            // Setting CurrentPath starts the preview. Markdown parsing, SVG measurement
            // and a failing shell handler can all complete after the first UI turn.
            var deadline = Environment.TickCount64 + 5000;
            while (true)
            {
                Dispatcher.UIThread.RunJobs();
                if (Controller.QuickLookWindow is not { } window) return;
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                if (window.CurrentPath is null ||
                    window.IsVisible && !window.GetVisualDescendants().OfType<QuickLookSpinner>().Any()) return;
                if (Environment.TickCount64 >= deadline)
                    throw new TimeoutException($"Preview did not finish loading {Path.GetFileName(window.CurrentPath)}.");
                await Task.Delay(10);
            }
        }

        public Task<AppSettings> ReadSettingsAsync() => new JsonSettingsStore(Path.Combine(_directory, "settings.json")).LoadAsync();

        public void Dispose()
        {
            Controller.Dispose();
            foreach (var window in Lifetime.Windows.ToArray()) window.Close();
            Controller.Main.Close();
            Lifetime.Dispose();
            try { Directory.Delete(_directory, true); } catch (IOException) { }
        }
    }
}
