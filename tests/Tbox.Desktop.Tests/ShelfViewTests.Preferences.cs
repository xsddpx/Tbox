using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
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
    public async Task ReturningFromGeneralPreferencesReflectsTheNewShortcutOnTheShelf()
    {
        await using var scope = new Scope(new FakePlatform());
        await scope.InitializeAsync();
        var main = await ShowAsync(scope);
        ClickAt(main, Find(main.Shelf, "快捷键"));
        var link = Find(main.Shelf, "设置打开主界面");
        link.BringIntoView(); Layout(main);
        ClickAt(main, link);
        Assert.True(main.SettingsOpen);
        Assert.Null(await scope.Controller.SetShortcutAsync(HotkeyAction.OpenMain, new Shortcut(true, true, false, false, "F7")));
        ClickAt(main, Find(main.Sidebar, "暂存台"));
        Assert.Same(link, Find(main.Shelf, "设置打开主界面"));
        Assert.Contains(link.GetVisualDescendants().OfType<TextBlock>(),
            text => text.Text == ShortcutLabels.Label(HotkeyAction.OpenMain) && text.Text.Contains("F7"));
    }

    [AvaloniaFact]
    public async Task SavingAppearanceDoesNotOverrideUnreadablePreferencesOrSwitchThePreview()
    {
        await using var scope = new Scope(new FakePlatform());
        Directory.CreateDirectory(Path.GetDirectoryName(scope.SettingsFile)!);
        await File.WriteAllTextAsync(scope.SettingsFile, "{");
        await scope.Controller.InitializeAsync([]);
        var main = await ShowAsync(scope);
        ClickAt(main, Find(main.Sidebar, "设置"));
        await Assert.ThrowsAsync<IOException>(() => scope.Controller.SetAppearanceAsync(true));
        Assert.Equal(ThemeVariant.Dark, main.ActualThemeVariant);
        Assert.Equal("当前外观", AutomationProperties.GetItemStatus(Find(main, "深色")));
        Assert.Equal("{", await File.ReadAllTextAsync(scope.SettingsFile));
    }

    [AvaloniaFact]
    public async Task QuickLookDisclosureLabelsStayReadableAcrossAppearanceChanges()
    {
        await using var scope = new Scope(new FakePlatform());
        await scope.InitializeAsync();
        var main = await ShowAsync(scope);
        main.Navigate(MainPage.QuickLook);
        try
        {
            foreach (var light in new[] { false, true, false })
            {
                await scope.Controller.SetAppearanceAsync(light);
                Layout(main);
                var groups = main.CurrentPageView.GetVisualDescendants().OfType<Expander>().ToArray();
                Assert.Equal(2, groups.Length);
                var expected = Color.Parse(light ? DesignTokens.LightPalette.Text : DesignTokens.Text);
                foreach (var group in groups)
                {
                    var header = Assert.Single(group.GetVisualDescendants().OfType<TextBlock>(), b => b.Text == group.Header as string);
                    Assert.Equal(expected, Assert.IsAssignableFrom<ISolidColorBrush>(header.Foreground).Color);
                }
            }
        }
        finally { DesignTokens.Apply(false); }
    }

    [AvaloniaTheory]
    [InlineData("light", true)]
    [InlineData("dark", false)]
    [InlineData("system", false)]
    [InlineData("unknown", false)]
    public async Task AppearanceLoadsWithoutRewritingLegacyPreferences(string stored, bool light)
    {
        await using var scope = new Scope(new FakePlatform());
        try
        {
            await scope.InitializeAsync(appTheme: stored);
            var main = await ShowAsync(scope);
            ClickAt(main, Find(main.Sidebar, "设置"));
            Assert.Equal(light ? ThemeVariant.Light : ThemeVariant.Dark, main.ActualThemeVariant);
            Assert.Equal("当前外观", AutomationProperties.GetItemStatus(Find(main, light ? "浅色" : "深色")));
            Assert.Equal(stored, (await scope.ReadSettingsAsync()).AppTheme);
        }
        finally { DesignTokens.Apply(false); }
    }

    [AvaloniaFact]
    public async Task InlineThemeChangesRefreshExistingWindowsAndLeaveTheActiveDraftAndHotkeysIntact()
    {
        var platform = new FakePlatform { HasScreenPermission = true };
        await using var scope = new Scope(platform);
        var saved = new HotkeyBindings(Pin: new(true, true, false, false, "F7"));
        await scope.InitializeAsync(saved);
        var main = await ShowAsync(scope);
        await main.Shelf.RunToolAsync(ShelfAction.Text);
        Layout(main);
        var editor = Assert.Single(main.Shelf.GetVisualDescendants().OfType<TextBox>());
        editor.Text = "未提交的文字";
        editor.Focus(); editor.SelectionStart = 1; editor.SelectionEnd = 3;
        var other = new OcrWindow(scope.Controller);
        try
        {
            other.Show(); main.Activate(); Layout(main);
            editor.Focus(); editor.SelectionStart = 1; editor.SelectionEnd = 3;
            var registered = platform.Hotkeys.ToArray();
            var windows = scope.Lifetime.Windows.ToArray();
            ClickAt(main, Find(main.Sidebar, "设置"));
            Assert.Contains(main.CurrentPageView, main.GetVisualDescendants());
            Assert.True(main.Sidebar.IsEffectivelyEnabled);
            Assert.DoesNotContain(main.GetVisualDescendants(), control => control is ModelServicesPage || control == editor);
            Assert.Equal(["开机时启动", "失败时提示"], main.CurrentPageView.GetVisualDescendants().OfType<ToggleSwitch>()
                .Select(AutomationProperties.GetName));
            var card = Find(main, "浅色");
            Assert.InRange(card.Bounds.Height, 115, 150);
            TaskToolbarTests.Preview(main, "preferences-dark");
            ClickAt(main, card);
            await UntilAsync(() => scope.Controller.Settings.AppTheme == "light");
            Layout(main); Layout(other);
            var persisted = await scope.ReadSettingsAsync();
            Assert.Equal("light", persisted.AppTheme);
            Assert.Equal(saved, persisted.Hotkeys);
            Assert.Equal(registered, platform.Hotkeys.ToArray());
            Assert.Equal(windows, scope.Lifetime.Windows.ToArray());
            Assert.Equal(ThemeVariant.Light, other.ActualThemeVariant);
            Assert.Equal(Color.Parse(DesignTokens.LightPalette.Background), Assert.IsAssignableFrom<ISolidColorBrush>(other.Background).Color);
            Assert.Equal(ThemeVariant.Light, main.Sidebar.ActualThemeVariant);
            Assert.Equal(ThemeVariant.Light, main.CurrentPageView.ActualThemeVariant);
            Assert.Equal("当前外观", AutomationProperties.GetItemStatus(card));
            Assert.Equal(Color.Parse(DesignTokens.LightPalette.Accent), Assert.IsAssignableFrom<ISolidColorBrush>(ShelfUi.Lime).Color);
            TaskToolbarTests.Preview(main, "preferences-light");
            TaskToolbarTests.Preview(other, "preferences-light-ocr");

            ClickAt(main, Find(main.Sidebar, "设置"));
            KeyDown(card, Key.Escape); Layout(main);
            Assert.Same(editor, Assert.Single(main.Shelf.GetVisualDescendants().OfType<TextBox>()));
            Assert.True(editor.IsFocused);
            Assert.Equal("提交", editor.SelectedText);
            Assert.Equal("未提交的文字", editor.Text);
            ClickAt(main, Find(main.Sidebar, "设置"));
            ClickAt(main, Find(main, "深色"));
            await UntilAsync(() => scope.Controller.Settings.AppTheme == "dark");
            Layout(other);
            Assert.Equal(ThemeVariant.Dark, other.ActualThemeVariant);
            Assert.Equal(Color.Parse(DesignTokens.Canvas), Assert.IsAssignableFrom<ISolidColorBrush>(other.Background).Color);
            Assert.Equal("dark", (await scope.ReadSettingsAsync()).AppTheme);
        }
        finally { other.Close(); DesignTokens.Apply(false); }
    }

    [AvaloniaFact]
    public async Task InlineToolPreferencesUseTheSamePrivacyAndModelStateWithoutAddingNavigationEntries()
    {
        await using var scope = new Scope(new FakePlatform { HasScreenPermission = true });
        await scope.InitializeAsync();
        var main = await ShowAsync(scope);
        var navigation = Buttons(main.Sidebar).ToArray();
        var windows = scope.Lifetime.Windows.ToArray();
        var page = main.CurrentPageView;
        ClickAt(main, Find(main, "暂存台设置"));
        Assert.True(main.HasPanelDetail);
        Assert.Equal(MainPage.Shelf, main.CurrentPage);
        Assert.Equal(["隐藏素材预览", "自动播放素材预览", "贴图后收起暂存台", "浮动条自动收起"],
            main.CurrentPageView.GetVisualDescendants().OfType<ToggleSwitch>().Select(AutomationProperties.GetName));
        TaskToolbarTests.Preview(main, "preferences-shelf");
        ToggleSwitch Privacy() => Assert.Single(main.CurrentPageView.GetVisualDescendants().OfType<ToggleSwitch>(),
            toggle => AutomationProperties.GetName(toggle) == "隐藏素材预览");
        Privacy().IsChecked = true;
        await UntilAsync(() => scope.Controller.Settings.ShelfPrivate);
        ClickAt(main, Find(main, "返回暂存台"));
        Assert.Same(page, main.CurrentPageView);
        ClickAt(main, Find(main.Sidebar, "截图"));
        Assert.True(Privacy().IsChecked);
        Privacy().IsChecked = false;
        await UntilAsync(() => !scope.Controller.Settings.ShelfPrivate);
        Assert.Equal(["修改截图快捷键", "修改贴出剪贴板快捷键", "修改显隐贴图快捷键"],
            main.CurrentPageView.GetVisualDescendants().OfType<ShortcutRecorder>().Select(AutomationProperties.GetName));
        var model = Find(main.CurrentPageView, "模型服务");
        model.BringIntoView(); Layout(main);
        ClickAt(main, model);
        Assert.True(main.HasPanelDetail);
        Assert.Equal(MainPage.Capture, main.CurrentPage);
        ModelServicesPage ModelPage() => Assert.Single(main.CurrentPageView.GetVisualDescendants().OfType<ModelServicesPage>());
        var shared = ModelPage();
        TaskToolbarTests.Preview(main, "preferences-model");
        ClickAt(main, Find(main, "返回上一页"));
        Assert.False(main.HasPanelDetail);
        ClickAt(main, Find(main.Sidebar, "翻译"));
        var translation = Assert.Single(main.GetVisualDescendants().OfType<TranslationPage>());
        translation.Source.Text = "保留原文";
        ClickAt(main, Find(main.CurrentPageView, "模型服务"));
        Assert.Same(shared, ModelPage());
        KeyDown(Find(main, "返回上一页"), Key.Escape); Layout(main);
        Assert.Equal(MainPage.Translation, main.CurrentPage);
        Assert.Equal("保留原文", translation.Source.Text);
        Assert.Equal(windows, scope.Lifetime.Windows.ToArray());
        Assert.Equal(navigation, Buttons(main.Sidebar).ToArray());
        ClickAt(main, Find(main.Sidebar, "暂存台"));
        ClickAt(main, Find(main, "暂存台设置"));
        Assert.False(Privacy().IsChecked);
    }

    [AvaloniaFact]
    public async Task LightPanelsPreserveCapturePixelsAndFitTheNarrowAndDefaultSizes()
    {
        await using var scope = new Scope(new FakePlatform { HasScreenPermission = true });
        await scope.InitializeAsync();
        var main = await ShowAsync(scope);
        try
        {
            for (var i = 3; i >= 0; i--)
                await scope.Controller.Cache.SaveAsync(await File.ReadAllBytesAsync(Poster(scope, i)));
            main.Navigate(MainPage.Capture);
            await main.RecentRefresh; Layout(main);
            var paths = main.RecentPaths.ToArray();
            Assert.Equal(4, paths.Length);
            var source = await File.ReadAllBytesAsync(paths[0]);
            await scope.Controller.SetAppearanceAsync(true);
            await main.RecentRefresh; Layout(main);
            Assert.Equal(paths, main.RecentPaths);
            Assert.Equal(source, await File.ReadAllBytesAsync(paths[0]));
            foreach (var (width, height) in new[] { (800, 600), (680, 520) })
            {
                main.Width = width; main.Height = height;
                foreach (var page in Enum.GetValues<MainPage>().Where(main.SupportsPanel))
                {
                    main.Navigate(page);
                    if (page == MainPage.Capture) await main.RecentRefresh;
                    Layout(main);
                    Assert.Equal(ThemeVariant.Light, main.CurrentPageView.ActualThemeVariant);
                    Assert.True(main.Sidebar.IsEffectivelyEnabled);
                    if (page == MainPage.Settings)
                    {
                        var selected = Find(main, "浅色");
                        Assert.True(selected.Bounds.Height >= 80);
                        Assert.InRange(Find(main, "检查更新").TranslatePoint(default, main)!.Value.Y, 0, height - 32);
                        Assert.True(main.CurrentPageView.Extent.Height <= main.CurrentPageView.Viewport.Height + 1);
                    }
                    if (page == MainPage.Capture)
                    {
                        var lastKey = Find(main, "修改显隐贴图快捷键");
                        Assert.InRange(lastKey.TranslatePoint(default, main)!.Value.Y, 0, height - lastKey.Bounds.Height);
                    }
                    TaskToolbarTests.Preview(main, $"light-{page}-{width}");
                }
            }
        }
        finally { DesignTokens.Apply(false); }
    }
}
