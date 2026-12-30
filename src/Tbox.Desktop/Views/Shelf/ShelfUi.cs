using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Tbox.Desktop.Models;

namespace Tbox.Desktop.Views;

internal static class ShelfUi
{
    internal static readonly IBrush Canvas = Brush.Parse(DesignTokens.Canvas), Panel = Brush.Parse(DesignTokens.Surface),
        Raised = Brush.Parse(DesignTokens.Raised), Stroke = Brush.Parse(DesignTokens.Border), Text = Brush.Parse(DesignTokens.Text),
        Muted = Brush.Parse(DesignTokens.Hint), Lime = Brush.Parse(DesignTokens.Accent), OnLime = Brush.Parse(DesignTokens.OnAccent);

    internal static TextBlock Label(string value, double size = 13, IBrush? color = null, bool bold = false) => new()
    {
        Text = value,
        Foreground = color ?? Text,
        FontSize = size,
        FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center
    };

    internal static LineIcon Glyph(IconKind icon, double size = 18, IBrush? color = null) =>
        new(icon, brush: color ?? Text) { Height = size, Width = size, VerticalAlignment = VerticalAlignment.Center };

    internal static StackPanel Row(params Control[] controls)
    {
        var result = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        result.Children.AddRange(controls);
        return result;
    }

    internal static Border KeyCap(string key) => new()
    {
        Background = Brush.Parse("#0AFFFFFF"),
        BorderBrush = Stroke,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(5),
        Child = Label(key, 11, Muted),
        Padding = new Thickness(5, 1),
        VerticalAlignment = VerticalAlignment.Center
    };

    internal static Border Separator() => new()
    {
        Width = 1,
        Height = 17,
        Background = Stroke,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(4, 0)
    };

    internal const double ToolbarSize = 36;
    internal static SurfaceButton ToolbarButton(string name, IconKind icon, Action click)
    {
        var button = Button(name, icon, click, false, iconSize: 20);
        button.Width = button.Height = ToolbarSize;
        return button;
    }

    internal static SurfaceButton Button(string name, IconKind icon, Action click, bool label = true,
        bool primary = false, bool raised = false, bool stacked = false, string? caption = null, double? iconSize = null)
    {
        var color = primary ? OnLime : label ? Text : Muted;
        var glyph = Glyph(icon, iconSize ?? (stacked ? 22 : 18), color);
        Control content = glyph;
        if (label)
        {
            var title = Label(caption ?? name, 13, color, primary);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            content = new StackPanel
            {
                Orientation = stacked ? Orientation.Vertical : Orientation.Horizontal,
                Spacing = stacked ? 5 : 7,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { glyph, title }
            };
        }
        var button = new SurfaceButton(name, click)
        {
            Content = content,
            MinWidth = 34,
            MinHeight = stacked ? 61 : 34,
            CornerRadius = new CornerRadius(stacked ? 12 : 9),
            Padding = new Thickness(label && !stacked ? 10 : 6, 4),
            Cursor = new Cursor(StandardCursorType.Hand),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = primary ? Lime : raised ? Panel : Brushes.Transparent,
            BorderBrush = raised ? Stroke : Brushes.Transparent,
            BorderThickness = raised ? new Thickness(1) : default
        };
        button.Resources["ButtonBackgroundPointerOver"] = primary ? Brush.Parse(DesignTokens.AccentHover) : Raised;
        button.Resources["ButtonBackgroundPressed"] = primary ? Brush.Parse(DesignTokens.AccentPressed) : Brush.Parse(DesignTokens.Hover);
        button.Resources["ButtonBackgroundDisabled"] = Panel;
        button.Resources["ButtonBorderBrushPointerOver"] = button.BorderBrush;
        button.Resources["ButtonBorderBrushPressed"] = button.BorderBrush;
        button.PropertyChanged += (_, args) =>
        {
            if (args.Property == InputElement.IsEnabledProperty) content.Opacity = button.IsEnabled ? 1 : .42;
        };
        return button;
    }

    internal static T At<T>(T control, int row = 0, int column = 0) where T : Control
    {
        Grid.SetRow(control, row); Grid.SetColumn(control, column);
        return control;
    }
}

// The header and the compact floating bar share icon size, hit area, state and spoken hints.
internal sealed class ShelfShortcut : Grid
{
    internal ShelfTool? Tool { get; }
    private readonly SurfaceButton _button;
    private readonly Border _activity = new()
    {
        Background = ShelfUi.Lime, Width = 6, Height = 6, CornerRadius = new CornerRadius(3),
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, 2, 1, 0), IsVisible = false, IsHitTestVisible = false
    };
    private readonly Border _underline = new()
    {
        Height = 2, Background = ShelfUi.Lime, CornerRadius = new CornerRadius(1),
        Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Bottom,
        IsVisible = false, IsHitTestVisible = false
    };

    internal ShelfShortcut(string name, IconKind icon, Action run, ShelfTool? tool = null)
    {
        Tool = tool;
        _button = ShelfUi.ToolbarButton(name, icon, run);
        _button.VerticalAlignment = VerticalAlignment.Center;
        Children.Add(_button);
        Children.Add(_underline);
        Children.Add(_activity);
    }

    internal void Select(bool selected)
    {
        _underline.IsVisible = selected;
        ((LineIcon)_button.Content!).Stroke = selected ? ShelfUi.Lime : ShelfUi.Muted;
    }

    internal void Update(bool captureEnabled, IReadOnlyDictionary<MainPage, string> activities)
    {
        if (Tool is null) return;
        var activity = Tool.Page is { } page ? activities.GetValueOrDefault(page) : null;
        var hint = Tool.Hint(captureEnabled, activity);
        _button.Opacity = Tool.RequiresCapture && !captureEnabled ? .55 : 1;
        _activity.IsVisible = activity is not null;
        ToolTip.SetTip(_button, hint);
        AutomationProperties.SetHelpText(_button, hint);
    }
}

internal sealed class ShelfBackdrop : Control
{
    private static readonly IBrush Glow = new RadialGradientBrush
    {
        Center = RelativePoint.Center,
        GradientOrigin = RelativePoint.Center,
        GradientStops = { new GradientStop(Color.Parse("#544A4790"), 0), new GradientStop(Color.Parse("#002A2653"), 1) }
    };
    private static readonly IBrush Dots = Brush.Parse("#14FFFFFF");

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var area = new Rect(Bounds.Size);
        context.FillRectangle(Glow, area);
        var center = area.Center;
        for (double y = center.Y % 16; y < area.Height; y += 16)
            for (double x = center.X % 16; x < area.Width; x += 16)
            {
                var radius = Math.Pow((x - center.X) / (center.X + 1), 2) + Math.Pow((y - center.Y) / (center.Y + 1), 2);
                if (radius < 1) context.DrawEllipse(Dots, null, new Point(x, y), 1 - radius * .7, 1 - radius * .7);
            }
    }
}
