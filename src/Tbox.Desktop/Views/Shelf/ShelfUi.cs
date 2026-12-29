using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Tbox.Desktop.Views;

internal static class ShelfUi
{
    internal static readonly IBrush Canvas = Brush.Parse("#16171E"), Panel = Brush.Parse("#23242D"),
        Raised = Brush.Parse("#30313B"), Stroke = Brush.Parse("#26FFFFFF"), Text = Brush.Parse("#F8F8FD"),
        Muted = Brush.Parse("#B8B9C7"), Lime = Brush.Parse("#CEF78C"), OnLime = Brush.Parse("#19240F");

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

    internal static SurfaceButton Button(string name, IconKind icon, Action click, bool label = true,
        bool primary = false, bool raised = false, bool stacked = false, string? caption = null)
    {
        var color = primary ? OnLime : label ? Text : Muted;
        var glyph = Glyph(icon, stacked ? 22 : 18, color);
        var content = new StackPanel
        {
            Orientation = stacked ? Orientation.Vertical : Orientation.Horizontal,
            Spacing = stacked ? 5 : 7,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { glyph }
        };
        if (label)
        {
            var title = Label(caption ?? name, 13, color, primary);
            title.HorizontalAlignment = HorizontalAlignment.Center;
            content.Children.Add(title);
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
        button.Resources["ButtonBackgroundPointerOver"] = primary ? Brush.Parse("#DEFFA7") : Raised;
        button.Resources["ButtonBackgroundPressed"] = primary ? Brush.Parse("#B0D973") : Brush.Parse("#42434D");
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

// Arrange only the current card and its two neighbours, regardless of collection size.
internal sealed class ShelfDeck : Panel
{
    public ShelfDeck()
    {
        Background = Brushes.Transparent;
        ClipToBounds = true;
    }

    internal void Place(Control child, int side)
    {
        child.Tag = side;
        child.ZIndex = side == 0 ? 3 : 1;
        if (side != 0) child.RenderTransform = new RotateTransform(side * 8);
        Children.Add(child);
    }

    private static Size Card(Size size, int side)
    {
        var width = Math.Min(770, Math.Min(size.Width * .49, size.Height * 1.46)) * (side == 0 ? 1 : .77);
        return new Size(width, width * 9 / 16);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : 800,
            double.IsFinite(availableSize.Height) ? availableSize.Height : 272);
        foreach (var child in Children) child.Measure(Card(size, (int)child.Tag!));
        return size;
    }

    protected override Size ArrangeOverride(Size size)
    {
        foreach (var child in Children)
        {
            var side = (int)child.Tag!;
            var card = Card(size, side);
            var shift = Math.Min(size.Width * .25, Card(size, 0).Width * .53);
            child.Arrange(new Rect((size.Width - card.Width) / 2 + side * shift,
                (size.Height - card.Height) / 2 + (side == 0 ? 0 : card.Height * .035), card.Width, card.Height));
        }
        return size;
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
