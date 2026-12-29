using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Tbox.Core;
using Tbox.Desktop.Platform;
using Tbox.Desktop.Views;

namespace Tbox.Desktop;

// Installed-package verification: exercise real popup hosts without retaining the user's desktop pixels.
internal static class ToolbarSmokeTest
{
    public static async Task<object> RunAsync(DesktopController controller, IReadOnlyList<CapturedDisplay> displays, string directory)
    {
        var session = new CaptureSession(controller, displays, () => { });
        var placements = new List<object>();
        try
        {
            session.Show(); await Task.Delay(150);
            var window = session.Windows.FirstOrDefault(w => w.IsActive) ?? session.Windows.First();
            foreach (var above in new[] { false, true })
            {
                var bottom = above ? window.ClientSize.Height - 100 : Math.Min(300, window.ClientSize.Height - 180);
                session.Select(window.Display.Id, new CaptureSelectionBounds(30, 60, Math.Min(480, window.ClientSize.Width - 60), bottom - 60));
                window.UpdateLayout();
                window.Editor.Select(AnnotationTool.Text); await Task.Delay(100); window.UpdateLayout();
                var toolbar = window.GetVisualDescendants().OfType<AnnotationToolbar>().Single();
                var copy = toolbar.MainRow.GetVisualDescendants().OfType<Button>().Single(b =>
                    AutomationProperties.GetName(b)?.StartsWith("复制 · ", StringComparison.Ordinal) == true);
                var copyOrigin = copy.TranslatePoint(default, window);
                if (!copy.IsEffectivelyVisible || !copy.IsEffectivelyEnabled || copyOrigin is not { } start ||
                    copy.Bounds.Width < 30 || copy.Bounds.Height < 32 ||
                    !new Rect(window.ClientSize).Contains(new Rect(start, copy.Bounds.Size)))
                    throw new InvalidOperationException("截图复制按钮不可用或超出了屏幕。");
                if (!toolbar.PropertiesPopup.IsOpen) throw new InvalidOperationException("截图属性条未打开。");
                var row = toolbar.PropertiesSurface;
                var barPoint = toolbar.TranslatePoint(default, window)!.Value;
                var propertyPoint = row.TranslatePoint(default, window)!.Value;
                var gap = above ? barPoint.Y - propertyPoint.Y - row.Bounds.Height : propertyPoint.Y - barPoint.Y - toolbar.Bounds.Height;
                if (Math.Abs(gap - 6) > 1 || propertyPoint.X < 0 || propertyPoint.X + row.Bounds.Width > window.ClientSize.Width + 1 || row.Bounds.Height > 48)
                    throw new InvalidOperationException("截图单排属性未按下方优先/上方回退规则摆放。");
                var step = VerifySteps(row, "字号", () => window.Editor.FontSize);
                Render(toolbar, Path.Combine(directory, "toolbar-main.png"));
                Render(row, Path.Combine(directory, above ? "toolbar-properties-above.png" : "toolbar-properties-below.png"));
                placements.Add(new { above, gap, width = toolbar.Bounds.Width, height = toolbar.Bounds.Height,
                    copyWidth = copy.Bounds.Width, propertyWidth = row.Bounds.Width, propertyHeight = row.Bounds.Height });
                step.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                if (toolbar.PropertiesPopup.IsOpen || window.Editor.Tool != AnnotationTool.Text || !window.IsVisible)
                    throw new InvalidOperationException("Esc 未先关闭属性条并保留当前工具。");
                window.Editor.Select(null);
                toolbar.MainRow.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "更多操作")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(50);
                if (!toolbar.MorePopup.IsOpen || toolbar.MorePopup.Child!.GetVisualDescendants().OfType<Button>().Count() != 3)
                    throw new InvalidOperationException("截图更多菜单缺少长截图、录屏或重做。");
                toolbar.ClosePopovers();
            }
        }
        finally { session.Cancel(); }

        // At 105%, 132 pixels requires rounding 69.3 Retina desktop points directly.
        using var pinFixture = DesktopController.RenderText("Tbox toolbar verification\nPin zoom");
        var pin = new PinnedWindow(controller, pinFixture.Crop(new PixelRegion(0, 0, 400, 132)));
        object pinZoom;
        try
        {
            pin.Show(); pin.Activate(); await Task.Delay(100);
            pin.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Space });
            await Task.Delay(100);
            if (!pin.CanAnnotate) throw new InvalidOperationException("贴图空格编辑未打开主条。");
            pin.Editor.Select(AnnotationTool.Number); await Task.Delay(100);
            // Pin attributes use a native popup outside the small toolbar window, not an overlay clipped to it.
            var lifetime = (Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)Application.Current!.ApplicationLifetime!;
            var barWindow = lifetime.Windows.Single(w => w.Title == "Tbox 贴图工具条");
            var toolbar = (AnnotationToolbar)barWindow.Content!;
            if (!toolbar.PropertiesPopup.IsOpen || toolbar.PropertiesPopup.IsUsingOverlayLayer)
                throw new InvalidOperationException("贴图属性没有使用可伸出主条窗口的原生浮层。");
            var step = VerifySteps(toolbar.PropertiesSurface, "序号大小", () => pin.Editor.NumberSize);
            step.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            if (!pin.CanAnnotate || !toolbar.PropertiesPopup.IsOpen)
                throw new InvalidOperationException("属性按钮上的 Enter 不应结束贴图编辑。");
            Render(toolbar, Path.Combine(directory, "pin-toolbar-main.png"));
            Render(toolbar.PropertiesSurface, Path.Combine(directory, "pin-toolbar-properties.png"));
            toolbar.DismissPopover(); pin.FinishEditing();
            if (pin.CanAnnotate || toolbar.PropertiesPopup.IsOpen) throw new InvalidOperationException("贴图结束编辑后仍有工具条残留。");
            pinZoom = await VerifyPinZoomAsync(controller.Platform, pin, directory);
        }
        finally { pin.Close(); }
        return new { success = true, capturePlacements = placements, nativePinProperties = true, contextualSize = true, layeredEscape = true, moreMenu = true, pinZoom };
    }

    private static Button VerifySteps(Control surface, string label, Func<double> readSize)
    {
        var buttons = surface.GetVisualDescendants().OfType<Button>().ToArray();
        var increase = buttons.Single(button => AutomationProperties.GetName(button) == "增大" + label);
        var decrease = buttons.Single(button => AutomationProperties.GetName(button) == "减小" + label);
        var original = readSize();
        increase.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (readSize() != original + 2) throw new InvalidOperationException(label + "加号没有增大两个像素。");
        decrease.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (readSize() != original) throw new InvalidOperationException(label + "减号没有恢复原值。");
        return increase;
    }

    private static async Task<object> VerifyPinZoomAsync(IPlatformServices platform, PinnedWindow pin, string directory)
    {
        var handle = pin.TryGetPlatformHandle()!.Handle;
        var surface = pin.GetVisualDescendants().OfType<PinSurface>().Single();
        var pointer = new Pointer(1, PointerType.Mouse, true);
        var point = new Point(16, 12);
        surface.RaiseEvent(new PointerPressedEventArgs(surface, pointer, pin, point, 0,
            new PointerPointProperties(RawInputModifiers.MiddleMouseButton, PointerUpdateKind.MiddleButtonPressed), KeyModifiers.None, 1));
        await Task.Delay(50);
        var original = platform.GetWindowPlacement(handle);
        var pixelsPerUnit = pin.RenderScaling / platform.DesktopUnitsPerDip(handle);
        if (Math.Abs(original.Width * pixelsPerUnit - pin.Region.Width) > 1 ||
            Math.Abs(original.Height * pixelsPerUnit - pin.Region.Height) > 1)
        {
            var work = platform.GetWorkArea(handle);
            throw new InvalidOperationException(
                $"中键未以原始像素尺寸恢复贴图。预期 {pin.Region.Width}×{pin.Region.Height} 像素，" +
                $"实际 {original.Width * pixelsPerUnit:F1}×{original.Height * pixelsPerUnit:F1} 像素，" +
                $"工作区 {work.Width * pixelsPerUnit:F1}×{work.Height * pixelsPerUnit:F1} 像素。");
        }
        var badge = pin.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text == "100%");
        if (!badge.IsEffectivelyVisible) throw new InvalidOperationException("恢复尺寸后没有显示缩放比例。");
        Render(pin, Path.Combine(directory, "pin-zoom-badge.png"));

        var samples = new List<double>();
        var unitsPerDip = platform.DesktopUnitsPerDip(handle);
        var anchor = new Point(original.Left + point.X * unitsPerDip, original.Top + point.Y * unitsPerDip);
        const int wheelSamples = 20;
        var pinchSamples = OperatingSystem.IsMacOS() ? 4 : 0;
        for (var i = 0; i < wheelSamples + pinchSamples; i++)
        {
            var pinch = i >= wheelSamples;
            var bounds = platform.GetWindowPlacement(handle);
            var position = new Point((anchor.X - bounds.Left) / unitsPerDip, (anchor.Y - bounds.Top) / unitsPerDip);
            var watch = Stopwatch.StartNew();
            var resized = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnSizeChanged(object? sender, SizeChangedEventArgs args) => resized.TrySetResult(watch.Elapsed.TotalMilliseconds);
            pin.SizeChanged += OnSizeChanged;
            try
            {
                var delta = i % 4 is 0 or 3 ? -0.5 : 0.5;
                var properties = new PointerPointProperties();
                void SendHalfStep()
                {
                    if (pinch)
                        surface.RaiseEvent(new PointerDeltaEventArgs(Gestures.PointerTouchPadGestureMagnifyEvent, surface,
                            pointer, pin, position, 0, properties, KeyModifiers.None, new Vector(0, Math.Pow(1.05, delta) - 1)));
                    else
                        surface.RaiseEvent(new PointerWheelEventArgs(surface, pointer, pin, position, 0,
                            properties, KeyModifiers.None, new Vector(0, delta)));
                }
                SendHalfStep();
                if (i == 0 || i == wheelSamples)
                {
                    await Task.Delay(50);
                    if (resized.Task.IsCompleted || platform.GetWindowPlacement(handle) != bounds)
                        throw new InvalidOperationException("缩放增量未满一格时调整了贴图窗口。");
                    watch.Restart();
                }
                SendHalfStep();
                var elapsed = await resized.Task.WaitAsync(TimeSpan.FromSeconds(2));
                if (!pinch) samples.Add(elapsed);
                var expected = (i % 4) switch { 0 => 0.95, 2 => 1.05, _ => 1 };
                var stepBounds = platform.GetWindowPlacement(handle);
                if (Math.Abs(stepBounds.Width * pixelsPerUnit - pin.Region.Width * expected) > 1 ||
                    Math.Abs(stepBounds.Height * pixelsPerUnit - pin.Region.Height * expected) > 1)
                    throw new InvalidOperationException(
                        $"贴图缩放 {expected:P0} 尺寸偏差：预期 {pin.Region.Width * expected:F1}×{pin.Region.Height * expected:F1}，" +
                        $"实际 {stepBounds.Width * pixelsPerUnit:F1}×{stepBounds.Height * pixelsPerUnit:F1} 像素。");
            }
            finally { pin.SizeChanged -= OnSizeChanged; }
        }
        var final = platform.GetWindowPlacement(handle);
        if (Math.Abs(final.Width - original.Width) * pixelsPerUnit > 1 || Math.Abs(final.Left - original.Left) * pixelsPerUnit > 1 ||
            Math.Abs(final.Height - original.Height) * pixelsPerUnit > 1 || Math.Abs(final.Top - original.Top) * pixelsPerUnit > 1)
            throw new InvalidOperationException("贴图往返缩放后未回到原尺寸和位置。");
        await Task.Delay(1100);
        if (badge.IsEffectivelyVisible) throw new InvalidOperationException("缩放比例提示未自动隐藏。");
        samples.Sort();
        return new { samples = samples.Count, pinchSamples, stepVerified = true, partialInputIgnored = true,
            medianMs = (samples[9] + samples[10]) / 2, p95Ms = samples[18] };
    }

    private static void Render(Control control, string path)
    {
        control.UpdateLayout();
        using var bitmap = new RenderTargetBitmap(new PixelSize(Math.Max(1, (int)Math.Ceiling(control.Bounds.Width)), Math.Max(1, (int)Math.Ceiling(control.Bounds.Height))), new Vector(96, 96));
        bitmap.Render(control); bitmap.Save(path);
    }
}
