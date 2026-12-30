using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using Tbox.Desktop.Models;
using Tbox.Desktop.Views;
using Xunit;
using Scope = Tbox.Desktop.Tests.MainWindowTests.Scope;

namespace Tbox.Desktop.Tests;

public sealed partial class ShelfViewTests
{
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
        var main = await ShowAsync(scope);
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
        var main = await ShowAsync(scope);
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
        var main = await ShowAsync(scope);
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
        var saved = new[] { "Topmost", "Record", "Folders", "Folders", "Unknown", "Video", "Capture", "Ssh", "Translate" };
        var portable = ShelfTools.ForPlatform(quickLook: false, topmost: false).ToDictionary(t => t.Action.ToString());
        var available = ShelfTools.FavoriteIds(saved).Where(portable.ContainsKey).Select(id => portable[id]);
        Assert.Equal([ShelfAction.Folders, ShelfAction.Video, ShelfAction.Ssh], ShelfTools.QuickAccess(available).Select(t => t.Action));
        Assert.Empty(ShelfTools.FavoriteIds([]));
        await using var scope = new Scope(new FakePlatform());
        var main = await ShowAsync(scope);
        main.CollapseToBar();
        var bar = Assert.Single(scope.Lifetime.Windows.OfType<ShelfBar>());
        Layout(bar);
        foreach (var name in new[] { "区域截图", "录屏", "添加素材" })
            Assert.True(Find(bar, name).IsEffectivelyEnabled);
        Assert.Null((await scope.ReadSettingsAsync()).FavoriteTools);
    }

    [AvaloniaFact]
    public async Task FavoritesUpdateImmediatelyAndDoNotDuplicateFixedCommandsOrActiveTasks()
    {
        await using var scope = new Scope(new FakePlatform());
        var main = await ShowAsync(scope);
        var header = Header(main);
        string[] Names() => Buttons(header).Select(b => AutomationProperties.GetName(b)!).ToArray();
        Assert.Equal(["暂存台", "图片缩放", "翻译", "保持唤醒", "区域截图", "区域录屏", "全部工具", "设置", "收起为浮动工具条"], Names());
        main.ReportProgress(MainPage.ImageResizer, 42); Layout(main);
        Assert.Equal("图片缩放 42%", ToolTip.GetTip(Find(header, "图片缩放")));
        Assert.DoesNotContain("图片缩放 42%", Names());
        main.OpenTools(); Layout(main);
        Click(main, "收藏长截图");
        await UntilAsync(() => Names().Contains("长截图"));
        Assert.True(main.ToolsOpen);
        Assert.Equal(["长截图", "图片缩放", "翻译"], Names()[1..4]);
        foreach (var action in new[] { ShelfAction.Settings, ShelfAction.Record, ShelfAction.Capture })
            await scope.Controller.ToggleFavoriteToolAsync(action);
        Assert.Equal(["长截图", "图片缩放", "翻译"], Names()[1..4]);
        Assert.Equal(9, Names().Length);
        main.CloseTools();
        foreach (var tool in main.Tools.Favorites().ToArray()) await scope.Controller.ToggleFavoriteToolAsync(tool.Action);
        Layout(main);
        Assert.Empty((await scope.ReadSettingsAsync()).FavoriteTools!);
        Assert.Equal(["暂存台", "图片缩放 42%", "区域截图", "区域录屏", "全部工具", "设置", "收起为浮动工具条"], Names());
        main.ReportProgress(MainPage.ImageResizer, null);
        main.CollapseToBar();
        var bar = Assert.Single(scope.Lifetime.Windows.OfType<ShelfBar>());
        Click(bar, "全部工具");
        Assert.True(main.ToolsOpen);
        Assert.False(bar.IsVisible);
        main.CloseTools();
        Assert.Equal(MainPage.Shelf, main.CurrentPage);
    }

    [AvaloniaFact]
    public async Task CompactHeaderKeepsToolNamesAndAvoidsClippingWithLongFavoritesAndActivities()
    {
        await using var scope = new Scope(new FakePlatform());
        var main = await ShowAsync(scope);
        var header = Header(main);
        void CheckBounds()
        {
            Layout(main);
            var right = 0d;
            foreach (var b in Buttons(header))
            {
                var x = b.TranslatePoint(default, main)!.Value.X;
                Assert.InRange(x, right, main.ClientSize.Width - b.Bounds.Width);
                Assert.True(b.Bounds.Width >= 32 && b.Bounds.Height >= 32, AutomationProperties.GetName(b));
                right = x + b.Bounds.Width;
            }
        }
        foreach (var width in new[] { 800, 680, 1180, 680 })
        {
            main.Width = width;
            CheckBounds();
            foreach (var name in new[] { "图片缩放", "翻译", "保持唤醒", "全部工具" })
                Assert.Contains(Find(header, name).GetVisualDescendants().OfType<TextBlock>(), t => t.Text == name && t.IsEffectivelyVisible);
        }
        await scope.Controller.SetModulesAsync(false, null);
        foreach (var action in new[] { ShelfAction.Paste, ShelfAction.CaptureSettings, ShelfAction.Folders })
            await scope.Controller.ToggleFavoriteToolAsync(action);
        main.ReportProgress(MainPage.ImageResizer, 65);
        main.ReportProgress(MainPage.VideoConverter, 20);
        await scope.Controller.SetKeepAwakeAsync(true);
        CheckBounds();
        Assert.True(Find(header, "截图已关，打开截图与贴图设置").IsEffectivelyEnabled);
        Assert.True(Find(header, "粘贴到暂存台").IsEffectivelyEnabled);
        Assert.Contains(Find(header, "全部工具").GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "全部工具" && t.IsEffectivelyVisible);
        TaskToolbarTests.Preview(main, "quick-compact-busy");
        ClickAt(main, Find(header, "视频导出 20%"));
        Assert.Equal(MainPage.VideoConverter, main.CurrentPage);
        ClickAt(main, Find(header, "图片缩放 65%"));
        Assert.Equal(MainPage.ImageResizer, main.CurrentPage);
    }
}
