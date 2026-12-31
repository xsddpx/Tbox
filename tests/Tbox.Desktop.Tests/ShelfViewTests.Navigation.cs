using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using Tbox.Core;
using Tbox.Desktop.Models;
using Tbox.Desktop.Views;
using Xunit;
using Scope = Tbox.Desktop.Tests.MainWindowTests.Scope;

namespace Tbox.Desktop.Tests;

public sealed partial class ShelfViewTests
{
    [AvaloniaFact]
    public async Task ShelfShortcutLinksFocusTheMatchingKeyCapsWithoutStartingRecording()
    {
        await using var scope = new Scope(new FakePlatform());
        await scope.InitializeAsync();
        var main = await ShowAsync(scope);
        main.Width = 680;
        main.Height = 520;
        Layout(main);
        ClickAt(main, Find(main.Shelf, "快捷键"));
        foreach (var (label, action) in new[]
        {
            ("贴出剪贴板", HotkeyAction.Pin), ("显隐贴图", HotkeyAction.Toggle),
            ("打开主界面", HotkeyAction.OpenMain), ("截图", HotkeyAction.Capture)
        })
        {
            var link = Find(main.Shelf, "设置" + label);
            link.BringIntoView();
            Layout(main);
            ClickAt(main, link);
            var target = Assert.IsType<ShortcutRecorder>(Find(main, $"修改{ShortcutPolicy.Name(action)}快捷键"));
            Assert.True(target.IsFocused);
            Assert.False(target.IsRecording);
            Assert.InRange(target.TranslatePoint(default, main)!.Value.Y, 0, main.Bounds.Height - target.Bounds.Height);
            Assert.Equal(action == HotkeyAction.OpenMain ? MainPage.Settings : MainPage.Capture, main.CurrentPage);
            ClickAt(main, Find(main.Sidebar, "暂存台"));
        }
    }

    [AvaloniaFact]
    public async Task CaptureAdaptsToOneThroughFourFilesAndPrivacyHidesTheHomepageImmediately()
    {
        var root = Directory.CreateTempSubdirectory("tbox-panels-");
        try
        {
            await using var scope = new Scope(new FakePlatform { HasScreenPermission = true }, Path.Combine(root.FullName, "Tbox"));
            var main = await ShowAsync(scope);
            ClickAt(main, Find(main.Sidebar, "截图"));
            var cache = scope.Controller.Cache;
            var paths = new List<string>();
            Button[] Thumbnails() => Buttons(main.CurrentPageView)
                .Where(button => AutomationProperties.GetName(button)?.StartsWith("打开截图 · ") == true).ToArray();
            for (int count = 1; count <= 4; ++count)
            {
                var path = await cache.SaveAsync(await File.ReadAllBytesAsync(Poster(scope, 4 - count)));
                paths.Insert(0, path);
                main.Refresh();
                await main.RecentRefresh;
                Layout(main);
                Assert.Equal(paths, main.RecentPaths);
                var tiles = Thumbnails();
                Assert.Equal(count, tiles.Length);
                Assert.Equal(Math.Max(1, count - 1), Grid.GetRowSpan(tiles[0]));
                Assert.All(tiles.Skip(1), tile => Assert.Equal(1, Grid.GetColumn(tile)));
            }
            foreach (var (width, height) in new[] { (800, 600), (680, 520), (1024, 700) })
            {
                main.Width = width; main.Height = height; Layout(main);
                var tiles = Thumbnails();
                Assert.True(tiles[0].Bounds.Width > 3 * tiles[1].Bounds.Width);
                Assert.True(tiles[0].Bounds.Height > 3 * tiles[1].Bounds.Height);
                Assert.Equal(tiles[0].Bounds.Bottom, tiles[3].Bounds.Bottom, 1);
                var lastKey = Find(main.CurrentPageView, "修改显隐贴图快捷键");
                Assert.InRange(lastKey.TranslatePoint(default, main)!.Value.Y, 0, height - lastKey.Bounds.Height);
                TaskToolbarTests.Preview(main, $"nine-capture-{width}");
                var change = Find(main.CurrentPageView, "更改保存位置");
                change.BringIntoView(); Layout(main);
                Assert.InRange(change.TranslatePoint(default, main)!.Value.Y, 0, height - change.Bounds.Height);
                main.CurrentPageView.Offset = default;
            }
            ClickAt(main, Find(main.Sidebar, "设置"));
            await scope.Controller.SetShelfPrivacyAsync(true);
            Assert.Empty(main.RecentPaths);
            ClickAt(main, Find(main.Sidebar, "截图"));
            Assert.Empty(Thumbnails());
            main.Hide();
            scope.Controller.ShowMain();
            await main.RecentRefresh;
            Layout(main);
            Assert.Empty(main.RecentPaths);
            Assert.Empty(Thumbnails());
            await scope.Controller.SetShelfPrivacyAsync(false);
            await main.RecentRefresh;
            Layout(main);
            Assert.Equal(4, Thumbnails().Length);
            Assert.Equal(paths, main.RecentPaths);
        }
        finally { root.Delete(true); }
    }

    [AvaloniaFact]
    public async Task ResizeOptionsBeforeImportSurviveInvalidFilesAndClearingTheQueue()
    {
        await using var scope = new Scope(new FakePlatform());
        var main = await ShowAsync(scope);
        ClickAt(main, Find(main.Sidebar, "图片缩放"));
        var view = main.ImageResizer;
        var ratio = Assert.Single(view.GetVisualDescendants().OfType<ComboBox>());
        var shrink = Assert.Single(view.GetVisualDescendants().OfType<ToggleSwitch>());
        Assert.Equal("50%", ratio.SelectedItem);
        Assert.False(shrink.IsChecked);
        ratio.SelectedItem = "100%";
        shrink.IsChecked = true;
        await view.AddPathsAsync(["not-an-image.xyz"]);
        Layout(main);
        Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), text =>
            text.IsEffectivelyVisible && text.Text?.Contains("未找到支持的图片") == true);
        var path = Poster(scope, 2);
        await view.AddPathsAsync([path]);
        await view.PreviewReady; Layout(main);
        Assert.Equal(100, view.BuildOptions().Percentage);
        Assert.True(view.BuildOptions().OnlyShrink);
        ratio.SelectedItem = "75%";
        ClickAt(main, Find(view, "清空"));
        Assert.Same(ratio, Assert.Single(view.GetVisualDescendants().OfType<ComboBox>()));
        Assert.Equal("75%", ratio.SelectedItem);
        Assert.True(shrink.IsChecked);
        await view.AddPathsAsync([path]);
        await view.PreviewReady; Layout(main);
        Assert.Equal(75, view.BuildOptions().Percentage);
        Assert.True(view.BuildOptions().OnlyShrink);
    }

    [AvaloniaFact]
    public async Task InstalledNavigationCheckUsesOnlyItsOwnFixture()
    {
        await using var scope = new Scope(new FakePlatform());
        var main = await ShowAsync(scope);
        var folder = scope.Controller.CacheDirectory;
        var other = Poster(scope, 0);
        File.Copy(Poster(scope, 1), Path.Combine(folder, "ocr-fixture.png"));
        await main.Shelf.ImportAsync([other]);
        await main.Shelf.PreviewReady;
        Layout(main);
        await SmokeTest.VerifyQuickAccessAsync(main, folder);
        foreach (var preview in new[] { "quick-resize.png", "settings-light.png", "settings-dark.png" })
            Assert.True(File.Exists(Path.Combine(folder, preview)));
        Assert.Equal("dark", (await scope.ReadSettingsAsync()).AppTheme);
        Assert.Equal(MainPage.ImageResizer, main.CurrentPage);
        Assert.Equal(other, main.Shelf.Session.Current!.FilePath);
        Assert.True(Find(main.ImageResizer, "移除 ocr-fixture.png").IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public async Task QuickAccessKeepsTheBatchTranslationAndSelectedShelfCardSeparate()
    {
        await using var scope = new Scope(new FakePlatform());
        var main = await ShowAsync(scope);
        var header = main.Sidebar;
        Assert.Single(header.GetVisualDescendants().OfType<Image>());
        var origin = Find(header, "设置").Bounds;
        Assert.Single(Buttons(main), b => AutomationProperties.GetName(b) == "设置");
        var batch = Poster(scope, 1);
        var other = Poster(scope, 2);
        await main.Shelf.ImportAsync([other]);
        await main.Shelf.PreviewReady;
        Layout(main);
        Assert.True(Find(main.Shelf, "缩放此图").IsEffectivelyEnabled);
        ClickAt(main, Find(header, "图片缩放"));
        Assert.Equal(MainPage.ImageResizer, main.CurrentPage);
        Assert.True(Find(main.ImageResizer, "选择图片…").IsEffectivelyVisible);
        await main.ImageResizer.AddPathsAsync([batch]);
        Layout(main);
        var ratio = Assert.Single(main.ImageResizer.GetVisualDescendants().OfType<ComboBox>(),
            c => AutomationProperties.GetName(c) == "缩放比例");
        ratio.SelectedIndex = 2;
        ClickAt(main, Find(header, "翻译"));
        Assert.Equal(MainPage.Translation, main.CurrentPage);
        var translation = Assert.Single(main.GetVisualDescendants().OfType<TranslationPage>());
        translation.Source.Text = "未发送的原文";
        ClickAt(main, Find(header, "暂存台"));
        Assert.Equal(other, main.Shelf.Session.Current!.FilePath);
        ClickAt(main, Find(header, "图片缩放"));
        Assert.Equal(75, main.ImageResizer.BuildOptions().Percentage);
        Assert.True(Find(main.ImageResizer, "移除 " + Path.GetFileName(batch)).IsEffectivelyEnabled);
        Assert.DoesNotContain(Buttons(main.ImageResizer), b => AutomationProperties.GetName(b) == "移除 " + Path.GetFileName(other));
        Assert.Empty(scope.Lifetime.Windows.OfType<ConfirmWindow>());
        await main.ImageResizer.PreviewReady; Layout(main);
        TaskToolbarTests.Preview(main, "quick-resize-single");
        ClickAt(main, Find(header, "翻译"));
        Assert.Equal("未发送的原文", translation.Source.Text);
        Assert.False(translation.Session.IsRunning);
        Assert.Equal(origin, Find(header, "设置").Bounds);
        ClickAt(main, Find(header, "设置"));
        Assert.Equal(MainPage.Settings, main.CurrentPage);
        Assert.Equal(origin, Find(header, "设置").Bounds);
    }

    [AvaloniaFact]
    public async Task SmallResizeBatchesKeepTheSelectedImageButReleasePixelsOnNavigationAndLargeImports()
    {
        await using var scope = new Scope(new FakePlatform());
        var main = await ShowAsync(scope);
        var files = Enumerable.Range(0, 4).Select(i => Poster(scope, i)).ToArray();
        var view = main.ImageResizer;
        ClickAt(main, Find(main.Sidebar, "图片缩放"));
        await view.AddPathsAsync(files[..3]);
        await view.PreviewReady; Layout(main);
        var preview = Assert.Single(view.GetVisualDescendants().OfType<Image>(), i => i.Stretch == Avalonia.Media.Stretch.Uniform);
        void CheckImage(int index)
        {
            var thumbnail = Find(view, "预览 " + Path.GetFileName(files[index]));
            Assert.NotNull(preview.Source);
            Assert.Same(Assert.Single(thumbnail.GetVisualDescendants().OfType<Image>()).Source, preview.Source);
            Assert.True(Find(view, "移除 " + Path.GetFileName(files[index])).IsEffectivelyEnabled);
            Assert.Single(Buttons(view), b => AutomationProperties.GetName(b)?.StartsWith("移除 ") == true);
        }
        CheckImage(0);
        TaskToolbarTests.Preview(main, "quick-resize");
        ClickAt(main, Find(view, "预览 旅行手记 02.png"));
        CheckImage(2);
        ClickAt(main, Find(main.Sidebar, "翻译"));
        Assert.Null(preview.Source);
        foreach (var file in files) using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None)) { }
        ClickAt(main, Find(main.Sidebar, "图片缩放"));
        await view.PreviewReady; Layout(main);
        CheckImage(2);
        main.Width = 680; main.Height = 520; Layout(main);
        TaskToolbarTests.Preview(main, "quick-resize-compact");
        await view.AddPathsAsync([files[3]]);
        Layout(main);
        Assert.Null(preview.Source);
        Assert.Equal(4, Buttons(view).Count(b => AutomationProperties.GetName(b)?.StartsWith("移除 ") == true));
        ClickAt(main, Find(view, "移除 旅行手记 03.png"));
        await view.PreviewReady; Layout(main);
        CheckImage(0);
        ClickAt(main, Find(view, "移除 旅行手记 00.png"));
        await view.PreviewReady; Layout(main);
        CheckImage(1);
        main.Hide();
        Assert.Null(preview.Source);
        scope.Controller.ShowMain(MainPage.ImageResizer);
        Layout(main); await view.PreviewReady; Layout(main);
        CheckImage(1);
        ClickAt(main, Assert.Single(Buttons(view), b => Equals(b.Content, "清空")));
        await view.PreviewReady;
        Assert.Null(preview.Source);
        Assert.True(Find(view, "选择图片…").IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public async Task SmallResizeFailuresExposeTheFailedFilenameAndKeepTheOtherOutput()
    {
        await using var scope = new Scope(new FakePlatform());
        var main = await ShowAsync(scope);
        var current = Poster(scope, 1);
        var missing = Poster(scope, 2);
        var view = main.ImageResizer;
        ClickAt(main, Find(main.Sidebar, "图片缩放"));
        await view.AddPathsAsync([current, missing]);
        await view.PreviewReady; Layout(main);
        File.Delete(missing);
        ClickAt(main, Assert.Single(Buttons(view), b => Equals(b.Content, "开始缩放")));
        await UntilAsync(() => !main.Activities().Any());
        Layout(main);
        var error = Assert.Single(view.GetVisualDescendants().OfType<TextBlock>(),
            t => t.IsEffectivelyVisible && t.Text?.Contains("· 失败") == true);
        Assert.Contains("960 × 540", error.Text);
        Assert.True(Find(view, "移除 " + Path.GetFileName(missing)).IsEffectivelyEnabled);
        Assert.True(Find(view, "移除 " + Path.GetFileName(current)).IsEffectivelyEnabled);
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(current)!, "resized", Path.GetFileName(current))));
        var ratio = Assert.Single(view.GetVisualDescendants().OfType<ComboBox>(), c => AutomationProperties.GetName(c) == "缩放比例");
        ratio.SelectedIndex = 2;
        await view.PreviewReady; Layout(main);
        ClickAt(main, Find(view, "预览 " + Path.GetFileName(missing)));
        Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "预览不可用");
    }

    [AvaloniaFact]
    public async Task InlineSettingsPreserveEditorSelectionAndKeepTheWholeSidebarInteractive()
    {
        await using var scope = new Scope(new FakePlatform());
        var main = await ShowAsync(scope);
        await main.Shelf.RunToolAsync(ShelfAction.Text);
        Layout(main);
        var editor = Assert.Single(main.Shelf.GetVisualDescendants().OfType<TextBox>());
        editor.Text = "正在编辑一段文字";
        editor.Focus(); editor.SelectionStart = 1; editor.SelectionEnd = 4;
        Assert.Equal("在编辑", editor.SelectedText);
        KeyDown(editor, Key.K, Command); Layout(main);
        Assert.True(editor.IsFocused);
        Assert.False(main.SettingsOpen);
        ClickAt(main, Find(main.Sidebar, "设置"));
        Assert.True(main.SettingsOpen);
        Assert.Equal(MainPage.Settings, main.CurrentPage);
        Assert.Same(editor, Assert.Single(main.Shelf.GetVisualDescendants().OfType<TextBox>()));
        KeyDown(Find(main, "深色"), Key.Escape); Layout(main);
        Assert.False(main.SettingsOpen);
        Assert.True(editor.IsFocused);
        Assert.Equal("正在编辑一段文字", editor.Text);
        Assert.Equal("在编辑", editor.SelectedText);
        ClickAt(main, Find(main.Sidebar, "设置"));
        Assert.True(main.SettingsOpen);
        Assert.True(main.Sidebar.IsEffectivelyEnabled);
        Assert.DoesNotContain(main.GetVisualDescendants(), control => control == editor);
        ClickAt(main, Find(main.Sidebar, "翻译"));
        Assert.False(main.SettingsOpen);
        Assert.Equal(MainPage.Translation, main.CurrentPage);
        ClickAt(main, Find(main.Sidebar, "暂存台"));
        Assert.Equal("正在编辑一段文字", Assert.Single(main.Shelf.GetVisualDescendants().OfType<TextBox>()).Text);
        main.Navigate(MainPage.Settings); Layout(main);
        main.Hide();
        scope.Controller.ShowMain(); Layout(main);
        Assert.False(main.SettingsOpen);
        Assert.Equal(MainPage.Capture, main.CurrentPage);
        ClickAt(main, Find(main.Sidebar, "暂存台"));
        Assert.Equal("正在编辑一段文字", Assert.Single(main.Shelf.GetVisualDescendants().OfType<TextBox>()).Text);
    }

    [AvaloniaFact]
    public async Task EveryPanelIsOneClickAwayAndArrowsFollowTheVisibleOrder()
    {
        await using var scope = new Scope(new FakePlatform());
        await scope.InitializeAsync(favoriteTools: ["Long", "Animation", "Resize", "unknown", "Capture"]);
        var main = await ShowAsync(scope);
        var nav = main.Sidebar;
        var panels = PanelSidebar.Panels(true, true).ToArray();
        var names = panels.Select(i => i.Title).Prepend("暂存台").Append("设置").ToArray();
        Assert.Equal(names, Buttons(nav).Select(AutomationProperties.GetName));
        Assert.Empty(nav.GetVisualDescendants().OfType<TextBox>());
        foreach (var (width, height) in new[] { (680, 520), (800, 600), (1180, 760) })
        {
            main.Width = width; main.Height = height; Layout(main);
            Assert.Equal(width == 680 ? 154 : 172, nav.Bounds.Width);
            var previous = 0d;
            foreach (var button in Buttons(nav))
            {
                var pos = button.TranslatePoint(default, main)!.Value;
                Assert.InRange(pos.X, 0, nav.Width - button.Bounds.Width);
                Assert.InRange(pos.Y, previous, height - button.Bounds.Height);
                previous = pos.Y + button.Bounds.Height;
            }
            foreach (var panel in panels)
            {
                var target = Find(nav, panel.Title);
                ClickAt(main, target);
                Assert.Equal(panel.Page, main.CurrentPage);
                Assert.Equal("当前面板", AutomationProperties.GetItemStatus(target));
                Assert.Single(Buttons(nav), b => AutomationProperties.GetItemStatus(b) == "当前面板");
                Assert.Equal(names, Buttons(nav).Select(AutomationProperties.GetName));
                var content = main.CurrentPageView.Content;
                ClickAt(main, target);
                Assert.Same(content, main.CurrentPageView.Content);
            }
        }
        foreach (var (key, to) in new[] { (Key.Down, 0), (Key.Up, 8), (Key.Home, 0), (Key.Down, 1), (Key.End, 8) })
        {
            var current = Assert.Single(Buttons(nav), b => AutomationProperties.GetItemStatus(b) == "当前面板");
            KeyDown(current, key); Layout(main);
            Assert.Equal(panels[to].Page, main.CurrentPage);
            Assert.True(Find(nav, panels[to].Title).IsFocused);
        }
    }

    [AvaloniaFact]
    public async Task ExportWakeAndSshUpdateOnlyTheirExistingPanelIndicators()
    {
        var ssh = new ShortcutSsh();
        await using var scope = new Scope(new FakePlatform(), ssh: ssh);
        await scope.InitializeAsync(favoriteTools: ["Long", "Animation", "Resize"]);
        var main = await ShowAsync(scope);
        var nav = main.Sidebar;
        var original = Buttons(nav).ToArray();
        await scope.Controller.SetKeepAwakeAsync(true);
        ssh.SetReceiving(true);
        main.ReportProgress(MainPage.ImageResizer, 42);
        main.ReportProgress(MainPage.VideoConverter, 19);
        Layout(main);
        Assert.Equal(original, Buttons(nav));
        void Status(string name, string hint, bool visible)
        {
            var button = Find(nav, name);
            Assert.Equal(hint, ToolTip.GetTip(button));
            Assert.Equal(hint, AutomationProperties.GetHelpText(button));
            Assert.Equal(visible, Assert.Single(button.GetVisualDescendants().OfType<Border>(), b => b.Width == 6).IsVisible);
        }
        Status("保持唤醒", "保持唤醒已开启", true);
        Status("图片缩放", "图片缩放 42%", true);
        Status("视频转换", "视频导出 19%", true);
        Status("SSH 互连", "SSH 接收已开启", true);
        ClickAt(main, Find(nav, "设置"));
        main.ReportProgress(MainPage.ImageResizer, null);
        main.ReportProgress(MainPage.VideoConverter, 72);
        ssh.SetReceiving(false); Layout(main);
        Assert.True(main.SettingsOpen);
        ClickAt(main, Find(main.Sidebar, "暂存台"));
        Assert.Equal(MainPage.Shelf, main.CurrentPage);
        Status("图片缩放", "图片缩放", false);
        Status("视频转换", "视频导出 72%", true);
        Status("SSH 互连", "SSH 互连", false);
        await scope.Controller.SetKeepAwakeAsync(false);
        main.ReportProgress(MainPage.VideoConverter, null);
        Layout(main);
        Status("保持唤醒", "保持唤醒", false);
        Status("视频转换", "视频转换", false);
        Assert.Equal(original, Buttons(nav));
    }

    private sealed class ShortcutSsh : ISshPageService
    {
        public SshPageState State { get; private set; } = new() { Configured = true, Online = true, SignedIn = true };
        public event Action? Changed;
        public Task<string?> ExecuteAsync(SshPageRequest request) => throw new InvalidOperationException();
        public void SetReceiving(bool enabled)
        {
            State = State with { Local = new SshLocalSettings(Receive: enabled) };
            Changed?.Invoke();
        }
    }
}
