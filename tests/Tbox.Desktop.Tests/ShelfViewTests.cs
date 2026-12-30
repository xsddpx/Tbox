using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;
using Tbox.Core;
using Tbox.Desktop.Models;
using Tbox.Desktop.Platform;
using Tbox.Desktop.Views;
using Xunit;
using Scope = Tbox.Desktop.Tests.MainWindowTests.Scope;

namespace Tbox.Desktop.Tests;

public sealed partial class ShelfViewTests
{
    private static KeyModifiers Command => OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
    private static void Layout(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static async Task<MainWindow> ShowAsync(Scope scope)
    {
        if (!Application.Current!.Styles.OfType<FluentTheme>().Any()) Application.Current.Styles.Add(DesignTokens.CreateTheme());
        scope.Controller.ShowMain();
        var window = scope.Controller.Main;
        await window.Shelf.InitialCaptures;
        Layout(window);
        return window;
    }

    private static void KeyDown(Control control, Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        control.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = modifiers });

    private static IEnumerable<Button> Buttons(Visual control) =>
        control.GetVisualDescendants().OfType<Button>().Where(button => button.IsEffectivelyVisible);

    private static Button Find(Visual parent, string label) =>
        Assert.Single(Buttons(parent), button => AutomationProperties.GetName(button) == label);

    private static ShelfHeader Header(MainWindow main) => Assert.Single(main.GetVisualDescendants().OfType<ShelfHeader>());

    private static void ClickAt(MainWindow main, Button button)
    {
        var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), main)!.Value;
        main.MouseDown(center, MouseButton.Left, RawInputModifiers.None);
        main.MouseUp(center, MouseButton.Left, RawInputModifiers.None);
        Layout(main);
    }

    private static void Click(Window window, string label)
    {
        Layout(window);
        var button = Find(window, label);
        Assert.True(button.IsEffectivelyEnabled, label);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Layout(window);
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    // Local vector fixtures keep screenshots independent of clipboard and user history.
    private static string Poster(Scope scope, int index)
    {
        var path = Path.Combine(scope.Controller.CacheDirectory, $"旅行手记 {index:00}.png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var surface = new SKBitmap(960, 540);
        using var canvas = new SKCanvas(surface);
        var colors = new[]
        {
            ("#253777", "#F3B9B2", "#FEF7C1", "#865AA6", "#422979", "#181842"),
            ("#EE5136", "#FFB364", "#FFEBA0", "#DE5637", "#AC2738", "#521E3F"),
            ("#197294", "#B7EAD0", "#FFFDDC", "#309BA3", "#21607A", "#102E46")
        }[index % 3];
        using var sky = SKShader.CreateLinearGradient(new(0, 0), new(0, 380),
            [SKColor.Parse(colors.Item1), SKColor.Parse(colors.Item2)], null, SKShaderTileMode.Clamp);
        using var paint = new SKPaint { IsAntialias = true, Shader = sky };
        canvas.DrawPaint(paint);
        paint.Shader = null;
        paint.Color = SKColor.Parse(colors.Item3);
        canvas.DrawCircle(610 - index % 3 * 110, 229, 103, paint);
        var random = new Random(index + 1);
        foreach (var (layer, color) in new[] { (0, colors.Item4), (1, colors.Item5), (2, colors.Item6) })
        {
            using var pathShape = new SKPath();
            pathShape.MoveTo(0, 540);
            for (var x = 0; x <= 970; x += 10)
                pathShape.LineTo(x, 250 + layer * 87 + (float)(60 * Math.Sin(.011 * x + index + layer * 4) + 23 * Math.Cos(.027 * x)) + random.Next(-8, 9));
            pathShape.LineTo(960, 540);
            pathShape.Close();
            paint.Color = SKColor.Parse(color);
            canvas.DrawPath(pathShape, paint);
        }
        canvas.Flush();
        using var data = surface.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    [Fact]
    public void PlatformCatalogCoversEverySupportedPageWithoutOfferingUnavailableTools()
    {
        var all = ShelfTools.ForPlatform(true, true);
        Assert.Equal(Enum.GetValues<ShelfAction>().Order(), all.Select(item => item.Action).Order());
        Assert.Equal(12, all.Count(tool => tool.InDirectory));
        Assert.Equal(all.Length, all.Select(tool => tool.Icon).Distinct().Count());
        Assert.Equal(Enum.GetValues<MainPage>().Except([MainPage.Shelf]).Order(),
            all.Select(tool => tool.Page).OfType<MainPage>().Distinct().Order());
        var minimal = ShelfTools.ForPlatform(false, false);
        Assert.DoesNotContain(minimal, tool => tool.Action is ShelfAction.QuickLook or ShelfAction.Topmost);
        Assert.Contains(ShelfTools.ForPlatform(false, true), tool => tool.Action == ShelfAction.Topmost);
        Assert.Contains(minimal, tool => tool.Matches("Jt 截图"));
        Assert.Contains(minimal, tool => tool.Matches("ssh 设备"));
        Assert.Contains(minimal, tool => tool.Matches("ocr"));
        Assert.Contains(minimal, tool => tool.Matches("保存位置"));
    }

    private static bool Scroll(Control target, double x, double y = 0, KeyModifiers keys = KeyModifiers.None)
    {
        var wheel = new PointerWheelEventArgs(target, new Pointer(1, PointerType.Mouse, true), TopLevel.GetTopLevel(target)!,
            default, 0, new PointerPointProperties(), keys, new Vector(x, y));
        target.RaiseEvent(wheel);
        return wheel.Handled;
    }

    [AvaloniaFact]
    public async Task DisabledCaptureExplainsHowToRecoverFromTheHeaderToolsAndFloatingBarWithoutEnablingIt()
    {
        var platform = new FakePlatform { HasScreenPermission = true };
        await using var scope = new Scope(platform);
        var main = await ShowAsync(scope);
        await scope.Controller.SetModulesAsync(false, null);
        await scope.Controller.ToggleFavoriteToolAsync(ShelfAction.Capture);
        main.Width = 680;
        Layout(main);
        TaskToolbarTests.Preview(main, "shelf-disabled");
        Assert.Contains(ShelfTool.EnableHint, Assert.IsType<string>(ToolTip.GetTip(Find(Header(main), "区域截图"))));
        Click(main, "区域截图");
        Assert.Equal(MainPage.Capture, main.CurrentPage);
        Assert.False(scope.Controller.Settings.ScreenPasteEnabled);
        main.OpenTools();
        Layout(main);
        Find(main.Tools, "区域截图").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Layout(main);
        Assert.Equal(MainPage.Capture, main.CurrentPage);
        main.CollapseToBar();
        var bar = Assert.Single(scope.Lifetime.Windows.OfType<ShelfBar>());
        Click(bar, "区域截图");
        Assert.True(main.IsVisible);
        Assert.False(bar.IsVisible);
        Assert.Equal(MainPage.Capture, main.CurrentPage);
        Assert.Equal(0, platform.CaptureRequests);
        Assert.False(scope.Controller.Settings.ScreenPasteEnabled);
        await scope.Controller.SetModulesAsync(true, null);
        main.ShowShelf();
        Layout(main);
        Assert.True(Find(main, "区域截图").IsEnabled);
        Assert.False(scope.Controller.Settings.TakeOverSystemScreenshotShortcut);
    }

    [AvaloniaFact]
    public async Task TrackpadFollowsSmallMovementsAndReversesWithoutRebuildingPreviewsOrChangingSelection()
    {
        var platform = new FakePlatform { CurrentScrollPhase = ScrollPhase.Began, PrefersReducedMotion = true };
        await using var scope = new Scope(platform);
        var main = await ShowAsync(scope);
        var view = main.Shelf;
        var files = Enumerable.Range(0, 4).Select(i => Poster(scope, i)).ToArray();
        await view.ImportAsync(files);
        await view.PreviewReady;
        Layout(main);
        var deck = Assert.Single(view.GetVisualDescendants().OfType<ShelfDeck>());
        var images = deck.GetVisualDescendants().OfType<Image>().Select(i => i.Source).ToArray();
        var front = deck.Children.Single(c => (int)c.Tag! == 0);
        var next = deck.Children.Single(c => (int)c.Tag! == 1);
        var matrix = () => Assert.IsType<Avalonia.Media.MatrixTransform>(front.RenderTransform).Matrix;
        var x = () => matrix().M31;
        Assert.False(Scroll(deck, -.09, -.2));
        Assert.False(Scroll(deck, 1, keys: KeyModifiers.Control));
        Assert.Null(platform.ScrollEnded);
        Assert.True(Scroll(deck, -.04));
        Assert.InRange(x(), -2.1, -1.9);
        platform.CurrentScrollPhase = ScrollPhase.Changed;
        var prior = x();
        for (var i = 0; i < 11; i++)
        {
            Assert.True(Scroll(deck, -.06));
            Assert.True(x() < prior);
            prior = x();
        }
        Assert.True(Assert.IsType<Avalonia.Media.MatrixTransform>(next.RenderTransform).Matrix.M31 < 0);
        await Task.Delay(130);
        Assert.Equal(prior, x());
        Assert.True(Scroll(deck, .52));
        Assert.InRange(x(), -10, -8);
        platform.ScrollEnded!(false);
        Assert.Equal(0, x(), 6);
        Assert.Null(platform.ScrollEnded);
        Assert.Equal(files[0], view.Session.Current!.FilePath);
        Assert.Equal(images, deck.GetVisualDescendants().OfType<Image>().Select(i => i.Source));

        Assert.True(Scroll(deck, -1.45));
        TaskToolbarTests.Preview(main, "shelf-gesture");
        Assert.Equal(files[0], view.Session.Current!.FilePath);
        platform.ScrollEnded!(true);
        Assert.Equal(0, x(), 6);
        Assert.All(deck.Children, card => Assert.Null(card.Clip));
        Assert.True(Scroll(deck, -.55));
        platform.ScrollEnded!(false);
        Assert.Equal(files[1], view.Session.Current!.FilePath);
        platform.CurrentScrollPhase = ScrollPhase.Momentum;
        Layout(main);
        var fresh = Assert.Single(view.GetVisualDescendants().OfType<ShelfDeck>());
        for (var i = 0; i < 42; i++) Assert.True(Scroll(fresh, -1));
        Assert.Equal(files[1], view.Session.Current.FilePath);
        Assert.Null(platform.ScrollEnded);
        await view.PreviewReady;
    }

    [AvaloniaFact]
    public async Task TrackpadMovesTheCardCentresByTheInputDistanceThroughTheEntireCrossover()
    {
        var platform = new FakePlatform { CurrentScrollPhase = ScrollPhase.Changed, PrefersReducedMotion = true };
        await using var scope = new Scope(platform);
        var main = await ShowAsync(scope);
        var view = main.Shelf;
        await view.ImportAsync(Enumerable.Range(0, 3).Select(i => Poster(scope, i)).ToArray());
        await view.PreviewReady;
        foreach (var width in new[] { 680, 800, 1180 })
        {
            main.Width = width;
            Layout(main);
            var deck = Assert.Single(view.GetVisualDescendants().OfType<ShelfDeck>());
            var centres = deck.Children.Select(c => c.Bounds.Center.X).ToArray();
            // Measured centres are pixel rounded. Stay just inside the end stop.
            var increment = ((centres.Max() - centres.Min()) / 2 - 1) / 20;
            var steps = 0;
            foreach (var direction in new[] { 1, -1, -1, 1 })
            {
                for (var sample = 0; sample < 20; sample++)
                {
                    steps += direction;
                    Assert.True(Scroll(deck, direction * increment / 50));
                    foreach (var card in deck.Children)
                    {
                        var transform = Assert.IsType<Avalonia.Media.MatrixTransform>(card.RenderTransform);
                        Assert.Equal(steps * increment, transform.Matrix.M31, 5);
                    }
                    if (width == 800 && direction == -1 && steps == -10) TaskToolbarTests.Preview(main, "shelf-gesture-half");
                }
            }
            platform.ScrollEnded!(false);
            Assert.All(deck.Children, card => Assert.Null(card.Clip));
            Assert.Equal(0, view.Session.Index);
        }
    }

    [AvaloniaTheory]
    [InlineData(680)]
    [InlineData(800)]
    [InlineData(1180)]
    public async Task TwoCardsTrackTheInputOnBothSidesAndStayOnTheLandingSideAfterWrapping(int width)
    {
        var platform = new FakePlatform { CurrentScrollPhase = ScrollPhase.Changed, PrefersReducedMotion = true };
        await using var scope = new Scope(platform);
        var main = await ShowAsync(scope);
        main.Width = width;
        main.Height = 600;
        var view = main.Shelf;
        await view.ImportAsync([Poster(scope, 0), Poster(scope, 1)]);
        await view.PreviewReady;
        static double Centre(Control c) =>
            c.Bounds.Center.X + Assert.IsType<Avalonia.Media.MatrixTransform>(c.RenderTransform).Matrix.M31;

        ShelfDeck Deck()
        {
            Layout(main);
            return Assert.Single(view.GetVisualDescendants().OfType<ShelfDeck>());
        }

        foreach (var sign in new[] { 1, 1, -1, -1 })
        {
            var deck = Deck();
            var previous = view.Session.Current!;
            var images = deck.GetVisualDescendants().OfType<Image>().Select(i => i.Source).ToArray();
            Assert.Equal(2, images.Length);
            var front = deck.Children.Single(c => (int)c.Tag! == 0);
            var side = deck.Children.Single(c => (int)c.Tag! != 0);
            var target = Assert.Single(front.GetVisualDescendants().OfType<Image>());
            var spacing = Math.Abs(side.Bounds.Center.X - front.Bounds.Center.X);
            Assert.True(Scroll(target, Math.Sign(side.Bounds.Center.X - front.Bounds.Center.X) * spacing / 8 / 50));
            Assert.InRange(side.Opacity, 0, .02);
            platform.ScrollEnded!(true);
            Assert.Equal(side.Bounds.Center.X, Centre(side), 5);
            Assert.True(side.Opacity > .8 && side.IsHitTestVisible);
            var distance = 0;
            foreach (var increment in new[] { 10, 30, 55, -60, -55, 20, 50, 50, 70 })
            {
                distance += increment * sign;
                Assert.True(Scroll(target, increment * sign / 50d));
                Assert.Equal(2, deck.Children.Count);
                Assert.Equal(front.Bounds.Center.X + distance, Centre(front), 5);
                // The neighbour must stay one slot away, on either side of the moving centre.
                Assert.InRange(Math.Abs(Centre(side) - Centre(front)), spacing - 1, spacing + 1);
                if (distance == sign * 10) Assert.Equal(side.Bounds.Center.X + distance, Centre(side), 5);
                Assert.Equal(previous, view.Session.Current);
                Assert.Equal(images, deck.GetVisualDescendants().OfType<Image>().Select(i => i.Source));
                if (width == 800 && distance == 100 && view.Session.Index == 0)
                    TaskToolbarTests.Preview(main, "shelf-two-cards");
            }
            platform.ScrollEnded!(false);
            await view.PreviewReady;
            Assert.NotEqual(previous, view.Session.Current);
            var next = Deck();
            var neighbour = Find(next, "选中" + previous.Name);
            Assert.Equal(sign, Math.Sign(neighbour.Bounds.Center.X - next.Bounds.Center.X));
            Assert.Equal(2, next.Children.Count(child => child.Opacity > 0));
            Assert.Equal(2, Buttons(next).Count());
        }
    }

    [AvaloniaFact]
    public async Task WheelSettlesOnceInEitherDirectionAndSwitchingPagesOrUsingKeysCancelsPendingGesture()
    {
        var platform = new FakePlatform();
        await using var scope = new Scope(platform);
        var main = await ShowAsync(scope);
        var view = main.Shelf;
        view.AddText("one");
        ShelfDeck Deck()
        {
            Layout(main);
            return Assert.Single(view.GetVisualDescendants().OfType<ShelfDeck>());
        }
        Assert.False(Scroll(Deck(), -1));
        view.AddText("two");
        var deck = Deck();
        for (var i = 0; i < 14; i++) Assert.True(Scroll(deck, -.1));
        await UntilAsync(() => view.Session.Index == 1);
        Assert.Equal("one", view.Session.Current!.Text);
        Assert.True(Scroll(Deck(), 1));
        await UntilAsync(() => view.Session.Index == 0);
        Assert.Equal("two", view.Session.Current!.Text);
        KeyDown(main, Key.Right);
        platform.CurrentScrollPhase = ScrollPhase.Changed;
        Assert.True(Scroll(Deck(), -.9));
        var late = platform.ScrollEnded!;
        main.OpenTools();
        Assert.Null(platform.ScrollEnded);
        late(false);
        Assert.Equal(1, view.Session.Index);
        main.ShowShelf();
        Assert.True(Scroll(Deck(), 2));
        platform.ScrollEnded!(false);
        KeyDown(main, Key.Left);
        await Task.Delay(220);
        Assert.Equal(0, view.Session.Index);
        Assert.True(Scroll(Deck(), 2));
        platform.ScrollEnded!(false);
        await UntilAsync(() => view.Session.Index == 1);
    }

    [AvaloniaFact]
    public async Task GridAndCardsUseOnlyVisibleLocalPreviewsAndRestoreSelectionWithoutWritingToSettings()
    {
        await using var scope = new Scope(new FakePlatform());
        var main = await ShowAsync(scope);
        foreach (var action in new[] { ShelfAction.Resize, ShelfAction.Animation, ShelfAction.Long })
            await scope.Controller.ToggleFavoriteToolAsync(action);
        var paths = Enumerable.Range(0, 15).Select(i => Poster(scope, i)).ToArray();
        var view = main.Shelf;
        await view.ImportAsync([.. paths, paths[0]]);
        await view.PreviewReady;
        Assert.Equal(15, view.Session.Items.Count);
        Assert.Equal(paths[0], view.Session.Current!.FilePath);
        int Loaded() => view.GetVisualDescendants().OfType<Image>().Count(image => image.Source is not null);
        foreach (var (width, height) in new[] { (680, 520), (800, 600), (1180, 760) })
        {
            main.Width = width; main.Height = height; Layout(main);
            Assert.Equal(3, Loaded());
            TaskToolbarTests.Preview(main, $"shelf-cards-{width}");
            foreach (var button in Buttons(main))
            {
                var origin = button.TranslatePoint(default, main)!.Value;
                Assert.InRange(origin.Y, 0, height);
                Assert.InRange(origin.X + button.Bounds.Width, 0, width);
            }
        }
        KeyDown(main, Key.Left);
        Assert.Equal(paths[^1], view.Session.Current!.FilePath);
        KeyDown(main, Key.Right);
        Assert.Equal(paths[0], view.Session.Current!.FilePath);
        main.Width = 800; main.Height = 600; Layout(main);
        Assert.Contains(Find(main, "查看暂存台全部素材").GetVisualDescendants().OfType<TextBlock>(),
            t => t.Text == "全部素材   15  ›");
        Click(main, "查看暂存台全部素材");
        await view.PreviewReady; Layout(main);
        Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "全部素材  /  15");
        Assert.Equal(12, Loaded());
        Click(main, "选择 旅行手记 00.png");
        Click(main, "选择 旅行手记 03.png");
        Assert.True(Find(main, "缩放 2 张").IsEnabled);
        TaskToolbarTests.Preview(main, "shelf-grid");
        KeyDown(main, Key.K, Command); Layout(main);
        TaskToolbarTests.Preview(main, "shelf-tools");
        KeyDown(main, Key.Escape); Layout(main);
        Assert.True(Find(main, "缩放 2 张").IsEnabled);
        ClickAt(main, Find(Header(main), "图片缩放"));
        ClickAt(main, Find(Header(main), "暂存台"));
        await view.PreviewReady; Layout(main);
        Assert.True(Find(main, "缩放 2 张").IsEnabled);
        Click(main, "下一页");
        await view.PreviewReady; Layout(main);
        Assert.Equal(3, Loaded());
        Click(main, "选择 旅行手记 14.png");
        Click(main, "移除所选");
        Assert.Equal(12, view.Session.Items.Count);
        Assert.All(paths, path => Assert.True(File.Exists(path)));
        KeyDown(main, Key.Z, Command); Layout(main);
        Assert.Equal(15, view.Session.Items.Count);
        Click(main, "回到卡片");
        await view.PreviewReady; Layout(main);
        Assert.Equal(960, view.GetVisualDescendants().OfType<Image>().Max(image => ((Bitmap)image.Source!).PixelSize.Width));
        await scope.Controller.SetShelfPrivacyAsync(true);
        Layout(main);
        Assert.Equal(0, Loaded());
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<TextBlock>(), label => label.Text?.Contains("旅行手记") == true);
        TaskToolbarTests.Preview(main, "shelf-hidden");
        var saved = await scope.ReadSettingsAsync();
        Assert.True(saved.ShelfPrivate);
        Assert.DoesNotContain("旅行手记", System.Text.Json.JsonSerializer.Serialize(saved));
        main.Hide(); scope.Controller.ShowMain();
        Layout(main); Assert.Equal(0, Loaded());
        Assert.Equal(15, view.Session.Items.Count);
        await scope.Controller.SetShelfPrivacyAsync(false);
        await view.PreviewReady; Layout(main);
        Assert.Equal(3, Loaded());
    }

    [AvaloniaFact]
    public async Task ToolSearchReturnsToTheWorkspaceAndFavoritesSurviveSettingsChangesAndCollapse()
    {
        await using var scope = new Scope(new FakePlatform());
        var main = await ShowAsync(scope);
        foreach (var action in new[] { ShelfAction.Awake, ShelfAction.Translate, ShelfAction.Resize })
            await scope.Controller.ToggleFavoriteToolAsync(action);
        main.Navigate(MainPage.ImageResizer);
        KeyDown(main, Key.K, Command); Layout(main);
        Assert.True(main.ToolsOpen);
        Assert.Equal(MainPage.ImageResizer, main.CurrentPage);
        var search = Assert.Single(main.Tools.GetVisualDescendants().OfType<TextBox>());
        search.Text = "resize"; Layout(main);
        Assert.True(Find(main.Tools, "图片缩放").IsEnabled);
        KeyDown(search, Key.Escape); Layout(main);
        Assert.False(main.ToolsOpen);
        Assert.Equal(MainPage.ImageResizer, main.CurrentPage);
        main.OpenTools(); Layout(main);
        Click(main, "取消收藏图片缩放");
        await UntilAsync(() => !main.Tools.Favorites().Any(t => t.Action == ShelfAction.Resize));
        Click(main, "收藏图片缩放");
        await UntilAsync(() => main.Tools.Favorites().First().Action == ShelfAction.Resize);
        await scope.Controller.SetShelfBarAutoHideAsync(true);
        await scope.Controller.SetShelfAutoPlayAsync(false);
        await scope.Controller.SetShelfCollapseAfterPinAsync(false);
        var settings = await scope.ReadSettingsAsync();
        Assert.Equal(["Resize", "Translate", "Awake"], settings.FavoriteTools!);
        Assert.True(settings.ShelfBarAutoHide);
        Assert.False(settings.ShelfAutoPlay);
        Assert.False(settings.ShelfCollapseAfterPin);
        search.Text = "文件夹跳转"; Layout(main);
        search.Focus();
        KeyDown(search, Key.Enter); Layout(main);
        Assert.Equal(MainPage.Folders, main.CurrentPage);
        Click(main, "收起为浮动工具条");
        var bar = Assert.Single(scope.Lifetime.Windows.OfType<ShelfBar>());
        Layout(bar);
        Assert.False(main.IsVisible);
        Assert.True(bar.Topmost);
        TaskToolbarTests.Preview(bar, "shelf-bar");
        Click(bar, "图片缩放");
        Assert.False(bar.IsVisible);
        Assert.Equal(MainPage.ImageResizer, main.CurrentPage);
        Assert.True(main.IsVisible);
    }

    [AvaloniaFact]
    public async Task CaptureFromTheBarKeepsItOutOfTheSnapshotAndRestoresItOnEscape()
    {
        using var frame = DesktopController.RenderText("Tbox");
        var size = frame.Bitmap.PixelSize;
        var platform = new FakePlatform { HasScreenPermission = true, Displays = [new(1, 0, 0, size.Width, size.Height, frame.Png)] };
        await using var scope = new Scope(platform);
        var main = await ShowAsync(scope);
        main.CollapseToBar();
        Assert.True(main.BarVisible);
        var visibleDuringCapture = true;
        platform.CaptureStarting = () => visibleDuringCapture = main.BarVisible || main.IsVisible;
        await scope.Controller.CaptureAsync();
        Assert.False(visibleDuringCapture);
        KeyDown(Assert.Single(scope.Lifetime.Windows.OfType<CaptureWindow>()), Key.Escape);
        Layout(main);
        Assert.True(main.BarVisible);
        Assert.False(main.IsVisible);
        scope.Controller.ShowMain();
        Assert.True(main.IsVisible);
        Assert.False(main.BarVisible);
    }

    [AvaloniaFact]
    public async Task PinningCollapsesTheShelfWhileAnnotationReturnsANewImageAndKeepsTheOtherPin()
    {
        await using var scope = new Scope(new FakePlatform { HasScreenPermission = true });
        var main = await ShowAsync(scope);
        var path = Poster(scope, 1);
        var original = await File.ReadAllBytesAsync(path);
        var view = main.Shelf;
        await view.ImportAsync([path]);
        var source = view.Session.Current!;
        await view.RunToolAsync(ShelfAction.Pin);
        Assert.True(main.BarVisible);
        Assert.False(main.IsVisible);
        var existing = Assert.Single(scope.Lifetime.Windows.OfType<PinnedWindow>());
        scope.Controller.ShowMain();
        await view.RunToolAsync(ShelfAction.Annotate);
        var pin = Assert.Single(scope.Lifetime.Windows.OfType<PinnedWindow>(), p => p != existing);
        Layout(pin);
        Assert.True(pin.CanAnnotate);
        pin.Editor.Select(AnnotationTool.Number);
        pin.Editor.Begin(new AnnotationPoint(50, 50), false, false);
        KeyDown(pin, Key.Enter);
        await UntilAsync(() => view.Session.Items.Count == 2 && scope.Controller.PinCount == 1);
        var result = view.Session.Current!;
        Assert.Equal(source.Id, result.Parent);
        Assert.True(result.Temporary);
        Assert.True(existing.IsVisible);
        Assert.True(File.Exists(result.FilePath));
        Assert.Equal(original, await File.ReadAllBytesAsync(path));
        await view.RunToolAsync(ShelfAction.Annotate);
        KeyDown(Assert.Single(scope.Lifetime.Windows.OfType<PinnedWindow>(), p => p != existing), Key.Escape);
        Assert.Equal(2, view.Session.Items.Count);
        Assert.True(existing.IsVisible);
    }

    [AvaloniaFact]
    public async Task OcrReturnsEditedTextAndPreparesTranslationWithoutSendingOrWritingItsContents()
    {
        await using var scope = new Scope(new FakePlatform { HasScreenPermission = true, OcrResult = new RecognitionResult("识别文字", []) });
        var main = await ShowAsync(scope);
        var view = main.Shelf;
        await view.ImportAsync([Poster(scope, 0)]);
        var source = view.Session.Current!;
        await view.RunToolAsync(ShelfAction.Recognize);
        var ocr = Assert.Single(scope.Lifetime.Windows.OfType<OcrWindow>());
        ocr.Width = ocr.MinWidth; ocr.Height = ocr.MinHeight;
        Layout(ocr);
        var editor = Assert.Single(ocr.GetVisualDescendants().OfType<TextBox>());
        Assert.Equal("识别文字", editor.Text);
        editor.Text = "本机修改后的片段";
        await UntilAsync(() => Find(ocr, "加入暂存台").IsEnabled);
        TaskToolbarTests.Preview(ocr, "shelf-ocr-minimum");
        Click(ocr, "加入暂存台");
        var recognized = view.Session.Current!;
        Assert.Equal("本机修改后的片段", recognized.Text);
        Assert.Equal(source.Id, recognized.Parent);
        Assert.Equal(ShelfKind.Text, recognized.Kind);
        ocr.Close();
        await view.RunToolAsync(ShelfAction.Translate);
        Layout(main);
        Assert.Equal(MainPage.Translation, main.CurrentPage);
        var translation = Assert.Single(main.GetVisualDescendants().OfType<TranslationPage>());
        Assert.Equal(recognized.Text, translation.Source.Text);
        Assert.False(translation.Session.IsRunning);
        Assert.True(string.IsNullOrEmpty(translation.Result.Text));
        Assert.DoesNotContain(recognized.Text!, System.Text.Json.JsonSerializer.Serialize(await scope.ReadSettingsAsync()));
        main.ShowShelf();
        await view.PreviewReady;
        Layout(main);
        TaskToolbarTests.Preview(main, "shelf-text");
    }

    [AvaloniaFact]
    public async Task ReturnToEditingKeepsDraftAndAnExportCannotTakeOverTheActivePageOrUnhideTheWindow()
    {
        await using var scope = new Scope(new FakePlatform());
        var main = await ShowAsync(scope);
        var view = main.Shelf;
        await view.RunToolAsync(ShelfAction.Text);
        Layout(main);
        var draft = Assert.Single(view.GetVisualDescendants().OfType<TextBox>());
        draft.Text = "输入中，尚未加入卡片";
        KeyDown(draft, Key.Escape);
        var quitting = scope.Controller.QuitAsync();
        Click(Assert.Single(scope.Lifetime.Windows.OfType<ConfirmWindow>()), "返回");
        await quitting;
        Layout(main);
        Assert.Equal(draft.Text, Assert.Single(view.GetVisualDescendants().OfType<TextBox>()).Text);
        Assert.Empty(view.Session.Items);
        main.OpenTools();
        var path = Poster(scope, 0);
        await view.AddExportAsync(path, "result.png", null, temporary: true);
        Assert.True(main.ToolsOpen);
        Assert.Equal(MainPage.Shelf, main.CurrentPage);
        main.CloseTools();
        Layout(main);
        Assert.Equal(draft.Text, Assert.Single(view.GetVisualDescendants().OfType<TextBox>()).Text);
        Click(main, "加入暂存台");
        var selected = view.Session.Current;
        Assert.Equal(draft.Text, selected?.Text);
        main.CollapseToBar();
        await view.AddExportAsync(path, "second.png", null, temporary: true);
        Assert.True(main.BarVisible);
        Assert.False(main.IsVisible);
        Assert.Same(selected, view.Session.Current);
        Assert.Equal(3, view.Session.Items.Count);
        Assert.DoesNotContain(draft.Text!, System.Text.Json.JsonSerializer.Serialize(await scope.ReadSettingsAsync()));
    }

    [AvaloniaFact]
    public async Task ResizingASelectionKeepsAnExistingQueueUntilConfirmedAndReturnsSavedResultsNextToOriginals()
    {
        await using var scope = new Scope(new FakePlatform());
        var main = await ShowAsync(scope);
        var view = main.Shelf;
        var unrelated = Poster(scope, 3);
        var items = new[] { Poster(scope, 0), Poster(scope, 1) };
        await main.ImageResizer.AddPathsAsync([unrelated]);
        await view.ImportAsync(items);
        Click(main, "查看暂存台全部素材");
        Click(main, "选择图片");
        ImageQueueItem[] Queue() => main.ImageResizer.GetVisualDescendants().OfType<ItemsControl>()
            .Single(control => control.ItemsSource is IEnumerable<ImageQueueItem>).Items.OfType<ImageQueueItem>().ToArray();
        Click(main, "缩放 2 张");
        await UntilAsync(() => main.OwnedWindows.OfType<ConfirmWindow>().Any());
        Assert.Equal(unrelated, Assert.Single(Queue()).SourcePath);
        Click(Assert.Single(main.OwnedWindows.OfType<ConfirmWindow>()), "替换队列");
        await UntilAsync(() => Queue().Length == 2);
        Layout(main);
        Assert.Equal(items, Queue().Select(item => item.SourcePath));
        var start = Assert.Single(Buttons(main), button => Equals(button.Content, "开始缩放"));
        start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await UntilAsync(() => view.Session.Items.Count == 4 && !main.Activities().Any());
        Assert.Equal(MainPage.ImageResizer, main.CurrentPage);
        foreach (var path in items)
        {
            var source = view.Session.Find(path)!;
            var child = Assert.Single(view.Session.Items, item => item.Parent == source.Id);
            Assert.False(child.Temporary);
            Assert.Equal(480, ImageResizer.TryReadItem(child.FilePath!)!.Width);
            Assert.Equal(960, ImageResizer.TryReadItem(path)!.Width);
        }
        main.ShowShelf();
        await view.PreviewReady;
        Layout(main);
        Click(main, "更多操作");
        Click(main, "查看原素材");
        Assert.Contains(view.Session.Current!.FilePath, items);
        await view.PreviewReady;
        foreach (var card in view.Session.Items)
        {
            using var reopened = File.Open(card.FilePath!, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.True(reopened.Length > 0);
        }
    }

    [AvaloniaFact]
    public async Task DiscardingTemporaryOutputRequiresConsentAndLeavesOriginalFilesAlone()
    {
        var scope = new Scope(new FakePlatform());
        var main = await ShowAsync(scope);
        var view = main.Shelf;
        using var picture = DesktopController.RenderText("unsaved");
        await view.AddPictureAsync(picture, "clipboard.png", null);
        var path = view.Session.Current!.FilePath!;
        try
        {
            Assert.True(view.IsStaged(path));
            Assert.True(File.Exists(path));
            var quit = scope.Controller.QuitAsync();
            Click(Assert.Single(scope.Lifetime.Windows.OfType<ConfirmWindow>()), "返回");
            await quit;
            Assert.False(scope.Controller.IsQuitting);
            var launched = false;
            var install = scope.Controller.InstallUpdateAsync(() => launched = true);
            Click(Assert.Single(scope.Lifetime.Windows.OfType<ConfirmWindow>()), "返回");
            await install;
            Assert.False(launched);
            Assert.True(File.Exists(path));
            await view.RunToolAsync(ShelfAction.Resize);
            Layout(main);
            Assert.Equal(MainPage.ImageResizer, main.CurrentPage);
            Assert.Equal(ImageOutputDestination.CustomFolder, main.ImageResizer.BuildOptions().Destination);
            var destination = Assert.Single(main.GetVisualDescendants().OfType<ComboBox>(), c => AutomationProperties.GetName(c) == "保存位置");
            Assert.False(destination.IsEnabled);
        }
        finally { await scope.DisposeAsync(); }
        Assert.False(File.Exists(path));
    }

    [AvaloniaFact]
    public async Task RecentCapturesAreValidatedAndDisablingCaptureDropsOnlyAutomaticItems()
    {
        await using var scope = new Scope(new FakePlatform());
        using var picture = DesktopController.RenderText("recent");
        var cache = scope.Controller.Cache;
        var recent = await cache.SaveAsync(picture.Png);
        var main = await ShowAsync(scope);
        var view = main.Shelf;
        Assert.Equal(recent, Assert.Single(view.Session.Items).FilePath);
        await view.PreviewReady;
        var manual = Poster(scope, 3);
        await view.ImportAsync([manual]);
        await view.PreviewReady;
        File.WriteAllText(recent, "replacement");
        view.Session.Select(view.Session.Find(recent)!.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => view.RunToolAsync(ShelfAction.Pin));
        Assert.Equal(0, scope.Controller.PinCount);
        await scope.Controller.SetModulesAsync(false, null);
        Assert.Equal(manual, Assert.Single(view.Session.Items).FilePath);
        // Disabling capture rebuilds the remaining manual card. Let its own reader finish
        // before disposing the fixture, and verify that the preview released the source.
        await view.PreviewReady;
        using var reopened = File.Open(manual, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.True(reopened.Length > 0);
    }

    [AvaloniaFact]
    public async Task RapidlySwitchingViewsReleasesEveryReaderIncludingCancelledPreviews()
    {
        await using var scope = new Scope(new FakePlatform());
        var main = await ShowAsync(scope);
        var files = Enumerable.Range(0, 12).Select(i => Poster(scope, i)).ToArray();
        await main.Shelf.ImportAsync(files);
        for (var i = 0; i < 8; i++)
        {
            Click(main, "查看暂存台全部素材");
            main.Shelf.Home();
            KeyDown(main, Key.Right);
        }
        main.OpenTools();
        await main.Shelf.PreviewReady;
        foreach (var path in files)
        {
            using var exclusive = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.True(exclusive.Length > 0);
        }

        // A live preview can finish reading its snapshot even after a rename.
        using var opened = ShelfMedia.OpenSource(files[0]);
        var renamed = Path.ChangeExtension(files[0], ".moved");
        File.Move(files[0], renamed);
        Assert.Equal(0x89, opened.ReadByte());
        Assert.True(File.Exists(renamed));
    }

    [AvaloniaFact]
    public async Task CanSwitchCardsDuringDecodeAndRecoverFromMissingOrCorruptFiles()
    {
        await using var scope = new Scope(new FakePlatform());
        var main = await ShowAsync(scope);
        var view = main.Shelf;
        var valid = Poster(scope, 1);
        var corrupt = Poster(scope, 2);
        File.WriteAllBytes(corrupt, [1, 2, 3]);
        await view.ImportAsync([valid, corrupt, "ignored.unknown"]);
        for (var i = 0; i < 17; i++) KeyDown(main, Key.Right);
        await view.PreviewReady; Layout(main);
        Assert.Equal(corrupt, view.Session.Current!.FilePath);
        Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("预览不可用") == true);
        KeyDown(main, Key.Left);
        await view.PreviewReady; Layout(main);
        Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("960 × 540") == true);
        var content = view.Content;
        main.OpenTools();
        Assert.Same(content, view.Content);
        main.Navigate(MainPage.ImageResizer);
        Assert.False(main.ToolsOpen);
        Assert.Null(view.Content);
    }

    [AvaloniaFact]
    public async Task MoviePlaybackStopsAndExportsSingleFrameSheetAndAnimatedWebPBesideTheSource()
    {
        // On macOS CI the bundled runtime is prepared after per-control tests.
        if (!File.Exists(RecordingExporter.FfmpegPath)) { Assert.False(OperatingSystem.IsWindows()); return; }
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "assets", "media-test", "fixture.mp4"))) repository = repository.Parent;
        var fixture = Path.Combine(repository!.FullName, "assets", "media-test", "fixture.mp4");
        await using var scope = new Scope(new FakePlatform());
        var main = await ShowAsync(scope);
        var view = main.Shelf;
        var platform = (FakePlatform)scope.Controller.Platform;
        platform.PrefersReducedMotion = true;
        await view.ImportAsync([fixture]);
        var movie = view.Session.Current!;
        try
        {
            await view.PreviewReady;
            main.Activate();
            Layout(main);
            Assert.False(view.IsPlaying);
            KeyDown(main, Key.Space);
            platform.PrefersReducedMotion = false;
            await UntilAsync(() => view.IsPlaying && view.PlaybackPosition > TimeSpan.Zero);
            Assert.IsType<WriteableBitmap>(Assert.Single(view.GetVisualDescendants().OfType<Image>()).Source);
            TaskToolbarTests.Preview(main, "shelf-movie");
            KeyDown(main, Key.Space);
            await view.PlaybackFinished.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(view.IsPlaying);
            await view.RunToolAsync(ShelfAction.Frame);
            var editor = main.Converter.Editor!;
            await editor.PlaybackInitialization;
            Assert.Equal(movie.Id, editor.ShelfParent);
            Assert.Equal(RecordingExportFormat.ContactSheet, editor.Format);
            Layout(main);
            TaskToolbarTests.Preview(main, "shelf-converter");
            await editor.ExtractFrameAsync();
            var frame = view.Session.Current!;
            Assert.Equal(movie.Id, frame.Parent);
            Assert.Equal(ShelfKind.Image, frame.Kind);
            using (var picture = new Picture(await File.ReadAllBytesAsync(frame.FilePath!)))
                Assert.Equal(new PixelSize(320, 240), picture.Bitmap.PixelSize);
            view.Session.Select(movie.Id);
            await view.RunToolAsync(ShelfAction.Grid);
            Assert.Same(editor, main.Converter.Editor);
            await editor.ExportToShelfAsync();
            Assert.True(File.Exists(view.Session.Current!.FilePath));
            Assert.Equal(".jpg", Path.GetExtension(view.Session.Current.FilePath));
            Assert.Equal(movie.Id, view.Session.Current.Parent);
            view.Session.Select(movie.Id);
            await view.RunToolAsync(ShelfAction.Animation);
            editor = main.Converter.Editor!;
            Assert.Equal(RecordingExportFormat.WebP, editor.Format);
            await editor.ExportToShelfAsync();
            var webp = view.Session.Current!;
            Assert.Equal(movie.Id, webp.Parent);
            Assert.Equal(ShelfKind.Animation, webp.Kind);
            Assert.True(ShelfMedia.IsAnimatedWebP(webp.FilePath!));
            Assert.Equal(4, view.Session.Items.Count);
            await view.PreviewReady;
            main.Activate();
            Layout(main);
            await UntilAsync(() => view.IsPlaying && view.PlaybackPosition > TimeSpan.Zero);
            await scope.Controller.SetShelfPrivacyAsync(true);
            await view.PlaybackFinished.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(view.IsPlaying);
            Assert.Empty(main.Activities());
        }
        finally { await main.Converter.RequestCloseAsync(main, true, () => { }); }
    }
}
