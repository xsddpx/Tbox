using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace Tbox.Desktop.Views;

internal sealed class MediaImportArea : Grid
{
    private readonly Rectangle _surface = new()
    {
        Fill = DesignTokens.Paint(DesignTokens.DropArea),
        Stroke = DesignTokens.Paint(DesignTokens.DropStroke),
        StrokeThickness = 1,
        StrokeDashArray = [5, 4],
        RadiusX = 14,
        RadiusY = 14,
        IsHitTestVisible = false
    };

    public MediaImportArea(IconKind icon, string title, string supported, Button choose)
    {
        MinHeight = 174;
        MaxHeight = 246;
        var heading = Ui.Text(title, DesignTokens.SectionTitle);
        heading.FontWeight = FontWeight.SemiBold;
        var hint = Ui.Description(supported);
        hint.TextAlignment = TextAlignment.Center;
        choose.Margin = new Thickness(0, 6, 0, 0);
        var body = new StackPanel
        {
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10),
            Children = { ShelfUi.Glyph(icon, 38, ShelfUi.Muted), heading, hint, choose }
        };
        foreach (var child in body.Children) child.HorizontalAlignment = HorizontalAlignment.Center;
        Children.Add(_surface);
        Children.Add(body);
    }

    public void Highlight(bool on) => _surface.Stroke = DesignTokens.Paint(on ? DesignTokens.Accent : DesignTokens.DropStroke);

    public ScrollViewer WithOptions(string heading, Control options)
    {
        Height = 246;
        return new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel { Children = { this, Ui.GroupHeader(heading), options } }
        };
    }
}
