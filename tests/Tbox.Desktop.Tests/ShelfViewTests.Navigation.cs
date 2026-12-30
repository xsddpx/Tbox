using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using Tbox.Desktop.Models;
using Tbox.Desktop.Views;
using Xunit;
using Scope = Tbox.Desktop.Tests.MainWindowTests.Scope;

namespace Tbox.Desktop.Tests;

public sealed partial class ShelfViewTests
{
    private static async Task<MainWindow> WithEditingShortcutsAsync(Scope scope)
    {
        var main = await ShowAsync(scope);
        await scope.Controller.ToggleFavoriteToolAsync(ShelfAction.Translate);
        await scope.Controller.ToggleFavoriteToolAsync(ShelfAction.Resize);
        Layout(main);
        return main;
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
        main.OpenTools(); Layout(main);
        await SmokeTest.VerifyQuickAccessAsync(main, folder);
        Assert.True(File.Exists(Path.Combine(folder, "quick-resize.png")));
        Assert.Equal(MainPage.ImageResizer, main.CurrentPage);
        Assert.Equal(other, main.Shelf.Session.Current!.FilePath);
        Assert.True(Find(main.ImageResizer, "移除 ocr-fixture.png").IsEffectivelyEnabled);
    }

    [AvaloniaFact]
    public async Task QuickAccessKeepsTheBatchTranslationAndSelectedShelfCardSeparate()
    {
        await using var scope = new Scope(new FakePlatform());
        var main = await WithEditingShortcutsAsync(scope);
        var header = Header(main);
        Assert.Empty(header.GetVisualDescendants().OfType<Image>());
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
        var main = await WithEditingShortcutsAsync(scope);
        var files = Enumerable.Range(0, 4).Select(i => Poster(scope, i)).ToArray();
        var view = main.ImageResizer;
        ClickAt(main, Find(Header(main), "图片缩放"));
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
        ClickAt(main, Find(Header(main), "翻译"));
        Assert.Null(preview.Source);
        foreach (var file in files) using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None)) { }
        ClickAt(main, Find(Header(main), "图片缩放"));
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
        var main = await WithEditingShortcutsAsync(scope);
        var current = Poster(scope, 1);
        var missing = Poster(scope, 2);
        var view = main.ImageResizer;
        ClickAt(main, Find(Header(main), "图片缩放"));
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
    public async Task ToolOverlayKeepsEditorSelectionAndBlocksTheClickBehindIt()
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
        var search = Assert.Single(main.Tools.GetVisualDescendants().OfType<TextBox>());
        Assert.True(search.IsFocused);
        Assert.True(main.ToolsOpen);
        Assert.Equal(MainPage.Shelf, main.CurrentPage);
        Assert.Same(editor, Assert.Single(main.Shelf.GetVisualDescendants().OfType<TextBox>()));
        search.Text = "fanyi"; Layout(main);
        KeyDown(search, Key.Escape); Layout(main);
        Assert.False(main.ToolsOpen);
        Assert.True(editor.IsFocused);
        Assert.Equal("正在编辑一段文字", editor.Text);
        Assert.Equal("在编辑", editor.SelectedText);
        KeyDown(editor, Key.K, Command); Layout(main);
        Assert.Equal("", search.Text);
        KeyDown(search, Key.K, Command); Layout(main);
        Assert.False(main.ToolsOpen);
        ClickAt(main, Find(Header(main), "全部工具"));
        Assert.True(main.ToolsOpen);
        ClickAt(main, Find(Header(main), "设置"));
        Assert.False(main.ToolsOpen);
        Assert.Equal(MainPage.Shelf, main.CurrentPage);
        Assert.Same(editor, Assert.Single(main.Shelf.GetVisualDescendants().OfType<TextBox>()));
        Assert.True(editor.IsFocused);
        Assert.Equal("在编辑", editor.SelectedText);
        main.OpenTools(); Layout(main);
        main.Hide();
        scope.Controller.ShowMain(); Layout(main);
        Assert.False(main.ToolsOpen);
        Assert.Equal("正在编辑一段文字", Assert.Single(main.Shelf.GetVisualDescendants().OfType<TextBox>()).Text);
    }

    [AvaloniaFact]
    public async Task ExistingFavoritesKeepTheirOrderAndOnlyAvailableEntriesTakeUpHeaderSpace()
    {
        var saved = new[] { "Long", "Animation", "Resize", "Topmost", "Record", "Folders", "Folders", "Unknown", "Settings", "Capture" };
        await using var scope = new Scope(new FakePlatform());
        await scope.InitializeAsync(favoriteTools: saved);
        var main = await ShowAsync(scope);
        Assert.Equal(["长截图", "转动图", "图片缩放", "窗口置顶", "录屏", "文件夹跳转", "区域截图"], main.Tools.Favorites().Select(t => t.Title));
        Assert.Equal(["暂存台", "长截图", "转动图", "图片缩放", "窗口置顶", "录屏", "文件夹跳转", "区域截图", "全部工具", "设置", "收起为浮动工具条"],
            Buttons(Header(main)).Select(AutomationProperties.GetName));
        main.CollapseToBar();
        var bar = Assert.Single(scope.Lifetime.Windows.OfType<ShelfBar>());
        Layout(bar);
        Assert.Equal(["展开暂存台", "长截图", "转动图", "图片缩放", "全部工具", "隐藏浮动工具条"], Buttons(bar).Select(AutomationProperties.GetName));
        Assert.Equal(saved, (await scope.ReadSettingsAsync()).FavoriteTools);
    }

    [AvaloniaFact]
    public async Task OnlyExplicitStarsCreateShortcutsEvenWhenTasksAreRunningOrFavoritesAreCleared()
    {
        await using var scope = new Scope(new FakePlatform());
        var main = await ShowAsync(scope);
        var header = Header(main);
        string[] Names() => Buttons(header).Select(b => AutomationProperties.GetName(b)!).ToArray();
        string[] empty = ["暂存台", "全部工具", "设置", "收起为浮动工具条"];
        Assert.Null((await scope.ReadSettingsAsync()).FavoriteTools);
        Assert.Equal(empty, Names());
        main.ReportProgress(MainPage.ImageResizer, 42);
        await scope.Controller.SetKeepAwakeAsync(true);
        Layout(main);
        Assert.Equal(empty, Names());
        Assert.Contains("保持唤醒已开启", Assert.IsType<string>(ToolTip.GetTip(Find(header, "全部工具"))));
        main.OpenTools(); Layout(main);
        Assert.Equal("图片缩放 42%", ToolTip.GetTip(Find(main.Tools, "图片缩放")));
        foreach (var name in new[] { "图片缩放", "录屏", "区域截图", "保持唤醒" })
        {
            Click(main, "收藏" + name);
            await UntilAsync(() => Names().Contains(name));
        }
        Layout(main);
        Assert.True(main.ToolsOpen);
        Assert.Equal(["暂存台", "保持唤醒", "区域截图", "录屏", "图片缩放", "全部工具", "设置", "收起为浮动工具条"], Names());
        Assert.Equal("图片缩放 42%", ToolTip.GetTip(Find(header, "图片缩放")));
        Assert.Equal("保持唤醒已开启", ToolTip.GetTip(Find(header, "保持唤醒")));
        var entry = Find(main.Tools, "图片缩放");
        main.ReportProgress(MainPage.ImageResizer, 43); Layout(main);
        Assert.Same(entry, Find(main.Tools, "图片缩放"));
        Assert.Equal("图片缩放 43%", ToolTip.GetTip(entry));
        Assert.Equal("图片缩放 43%", AutomationProperties.GetHelpText(Find(header, "图片缩放")));
        main.CloseTools();
        main.CollapseToBar();
        var bar = Assert.Single(scope.Lifetime.Windows.OfType<ShelfBar>());
        Layout(bar);
        Assert.Equal(["展开暂存台", "保持唤醒", "区域截图", "录屏", "全部工具", "隐藏浮动工具条"], Buttons(bar).Select(AutomationProperties.GetName));
        foreach (var tool in main.Tools.Favorites().ToArray()) await scope.Controller.ToggleFavoriteToolAsync(tool.Action);
        Layout(bar);
        Assert.Empty((await scope.ReadSettingsAsync()).FavoriteTools!);
        Assert.Equal(["展开暂存台", "全部工具", "隐藏浮动工具条"], Buttons(bar).Select(AutomationProperties.GetName));
        Click(bar, "全部工具");
        Assert.True(main.ToolsOpen);
        Assert.False(bar.IsVisible);
        main.CloseTools(); Layout(main);
        Assert.Equal(empty, Names());
        Assert.Equal(MainPage.Shelf, main.CurrentPage);
    }

    [AvaloniaFact]
    public async Task WakeAndSshNeverAddUnrequestedButtonsToAnExistingShortcutRow()
    {
        var ssh = new ShortcutSsh();
        await using var scope = new Scope(new FakePlatform(), ssh: ssh);
        await scope.InitializeAsync(favoriteTools: ["Long", "Animation", "Resize"]);
        var main = await ShowAsync(scope);
        var header = Header(main);
        var original = Buttons(header).ToArray();
        await scope.Controller.SetKeepAwakeAsync(true);
        ssh.SetReceiving(true); Layout(main);
        Assert.Equal(original, Buttons(header));
        Assert.Equal(["暂存台", "长截图", "转动图", "图片缩放", "全部工具", "设置", "收起为浮动工具条"],
            Buttons(header).Select(AutomationProperties.GetName));
        var tools = Find(header, "全部工具");
        var hint = Assert.IsType<string>(ToolTip.GetTip(tools));
        Assert.Contains("保持唤醒已开启", hint);
        Assert.Contains("SSH 接收已开启", hint);
        await scope.Controller.ToggleFavoriteToolAsync(ShelfAction.Ssh);
        Layout(main);
        var button = Find(header, "SSH 互连");
        Assert.Equal("SSH 接收已开启", ToolTip.GetTip(button));
        ssh.SetReceiving(false); Layout(main);
        Assert.Same(button, Find(header, "SSH 互连"));
        Assert.Equal("SSH 互连", ToolTip.GetTip(button));
        Assert.DoesNotContain("SSH", Assert.IsType<string>(ToolTip.GetTip(tools)));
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

    [AvaloniaFact]
    public async Task DraggingShortcutsReordersWithoutOpeningToolsAndCanBeCancelled()
    {
        await using var scope = new Scope(new FakePlatform());
        await scope.InitializeAsync(favoriteTools: ["Capture", "Translate", "Video", "Resize"]);
        var main = await ShowAsync(scope);
        var header = Header(main);
        Point Center(string name) => Find(header, name).TranslatePoint(new Point(18, 18), main)!.Value;
        void Drag(string name, Point to, bool cancel = false)
        {
            main.MouseDown(Center(name), MouseButton.Left, RawInputModifiers.None);
            main.MouseMove(to, RawInputModifiers.LeftMouseButton);
            Layout(main);
            if (cancel) KeyDown(main, Key.Escape);
            main.MouseUp(to, MouseButton.Left, RawInputModifiers.None);
            Layout(main);
            Assert.Equal(MainPage.Shelf, main.CurrentPage);
            Assert.True(main.IsVisible);
            Assert.False(main.ToolsOpen);
            Assert.All(header.GetVisualDescendants().OfType<ShelfShortcut>(), s => Assert.Null(s.RenderTransform));
        }
        Drag("区域截图", Center("视频转换"));
        await UntilAsync(() => main.Tools.Favorites().First().Action == ShelfAction.Translate);
        Layout(main);
        Assert.Equal(["Translate", "Video", "Capture", "Resize"], (await scope.ReadSettingsAsync()).FavoriteTools!);
        Drag("图片缩放", Center("翻译"));
        await UntilAsync(() => main.Tools.Favorites().First().Action == ShelfAction.Resize);
        Layout(main);
        Drag("图片缩放", Center("区域截图"), cancel: true);
        Drag("图片缩放", Center("设置"));
        Drag("图片缩放", Center("图片缩放") + new Vector(8, 0));
        Assert.Equal(["Resize", "Translate", "Video", "Capture"], (await scope.ReadSettingsAsync()).FavoriteTools!);
        Assert.Equal(0, ((FakePlatform)scope.Controller.Platform).CaptureRequests);
        ClickAt(main, Find(header, "图片缩放"));
        Assert.Equal(MainPage.ImageResizer, main.CurrentPage);
        main.CollapseToBar();
        var bar = Assert.Single(scope.Lifetime.Windows.OfType<ShelfBar>());
        Layout(bar);
        Assert.Equal(["展开暂存台", "图片缩放", "翻译", "视频转换", "全部工具", "隐藏浮动工具条"], Buttons(bar).Select(AutomationProperties.GetName));
    }

    [AvaloniaFact]
    public async Task DirectoryKeepsSubcommandsSearchableAndPinnableWithoutShowingEveryActionAtOnce()
    {
        await using var scope = new Scope(new FakePlatform());
        var main = await ShowAsync(scope);
        main.OpenTools(); Layout(main);
        var search = Assert.Single(main.Tools.GetVisualDescendants().OfType<TextBox>());
        string[] Names() => Buttons(main.Tools).Select(b => AutomationProperties.GetName(b)!).ToArray();
        Assert.Contains("视频转换", Names());
        Assert.Contains("区域截图", Names());
        Assert.Contains("录屏", Names());
        Assert.Contains("截图与贴图", Names());
        Assert.DoesNotContain("收藏设置", Names());
        foreach (var name in new[] { "转动图", "宫格图", "提取单帧", "裁剪片段", "标注", "添加文字", "全部素材", "模型服务" })
            Assert.DoesNotContain(name, Names());
        ClickAt(main, Find(main.Tools, "更多操作"));
        Assert.Contains("返回工具", Names());
        Assert.Contains("转动图", Names());
        Assert.Contains("模型服务", Names());
        Assert.Contains("全部素材", Names());
        Assert.DoesNotContain("收藏设置", Names());
        TaskToolbarTests.Preview(main, "shelf-actions");
        ClickAt(main, Find(main.Tools, "返回工具"));
        Assert.DoesNotContain("转动图", Names());
        search.Text = "视频"; Layout(main);
        Assert.Contains("视频转换", Names());
        Assert.Contains("提取单帧", Names());
        Assert.DoesNotContain("翻译", Names());
        Assert.DoesNotContain("图片缩放", Names());
        search.Text = "WebP"; Layout(main);
        Assert.Contains("转动图", Names());
        ClickAt(main, Find(main.Tools, "收藏转动图"));
        await UntilAsync(() => main.Tools.Favorites().Any(t => t.Action == ShelfAction.Animation));
        main.CloseTools(); Layout(main);
        Assert.True(Find(Header(main), "转动图").IsEffectivelyEnabled);
        main.OpenTools(); Layout(main);
        Assert.Single(Names(), name => name == "转动图");
        Click(main, "取消收藏转动图");
        await UntilAsync(() => !main.Tools.Favorites().Any());
        Layout(main);
        Assert.DoesNotContain("转动图", Names());
        foreach (var alias in new[] { "素材网格", "网络素材", "全部素材" })
        {
            search.Text = alias; Layout(main);
            Assert.Contains("全部素材", Names());
        }
        search.Focus();
        KeyDown(search, Key.Enter); Layout(main);
        Assert.False(main.ToolsOpen);
        Assert.True(Find(main.Shelf, "回到卡片").IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public async Task IconsKeepUniformHitTargetsAndOverflowStaysAccessibleAfterResizing()
    {
        await using var scope = new Scope(new FakePlatform());
        var main = await ShowAsync(scope);
        var header = Header(main);
        foreach (var action in Enum.GetValues<ShelfAction>().Where(a => ShelfTools.Get(a).CanFavorite))
            await scope.Controller.ToggleFavoriteToolAsync(action);
        var configured = main.Tools.Favorites().Select(t => t.Title).ToArray();
        var counts = new List<int>();
        foreach (var width in new[] { 800, 680, 1180, 680 })
        {
            main.Width = width; main.Height = 520; Layout(main);
            var right = 0d;
            foreach (var button in Buttons(header))
            {
                var x = button.TranslatePoint(default, main)!.Value.X;
                Assert.InRange(x, right, main.ClientSize.Width - button.Bounds.Width);
                Assert.Equal(new Size(36, 36), button.Bounds.Size);
                var icon = Assert.Single(button.GetVisualDescendants().OfType<LineIcon>());
                Assert.Equal(new Size(20, 20), icon.Bounds.Size);
                Assert.Empty(button.GetVisualDescendants().OfType<TextBlock>());
                Assert.False(string.IsNullOrEmpty(AutomationProperties.GetName(button)));
                Assert.NotNull(ToolTip.GetTip(button));
                right = x + button.Bounds.Width;
            }
            var visible = Buttons(header).Skip(1).SkipLast(3).Select(AutomationProperties.GetName).ToArray();
            Assert.Equal(configured.Take(visible.Length), visible);
            counts.Add(visible.Length);
        }
        Assert.True(counts[0] > counts[1] && counts[2] > counts[0]);
        Assert.Equal(counts[1], counts[3]);
        Assert.InRange(counts[1], 4, configured.Length - 1);
        main.OpenTools(); Layout(main);
        Assert.True(Find(main.Tools, configured[^1]).IsEffectivelyEnabled);
        main.CloseTools();
        foreach (var tool in main.Tools.Favorites().ToArray()) await scope.Controller.ToggleFavoriteToolAsync(tool.Action);
        foreach (var action in new[] { ShelfAction.Capture, ShelfAction.Resize, ShelfAction.Record, ShelfAction.Video })
            await scope.Controller.ToggleFavoriteToolAsync(action);
        await scope.Controller.SetModulesAsync(false, null);
        main.ReportProgress(MainPage.ImageResizer, 65);
        main.ReportProgress(MainPage.VideoConverter, 20);
        await scope.Controller.SetKeepAwakeAsync(true);
        Layout(main);
        Assert.Contains(ShelfTool.EnableHint, Assert.IsType<string>(ToolTip.GetTip(Find(header, "录屏"))));
        Assert.Equal("视频导出 20%", ToolTip.GetTip(Find(header, "视频转换")));
        TaskToolbarTests.Preview(main, "quick-compact-busy");
        ClickAt(main, Find(header, "视频转换"));
        Assert.Equal(MainPage.VideoConverter, main.CurrentPage);
        ClickAt(main, Find(header, "图片缩放"));
        Assert.Equal(MainPage.ImageResizer, main.CurrentPage);
    }
}
