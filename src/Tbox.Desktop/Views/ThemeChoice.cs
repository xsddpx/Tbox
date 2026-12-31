using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Tbox.Desktop.Views;

// Both samples always show their own colours, even while the rest of the window changes.
internal sealed class ThemeChoice : Grid, IDisposable
{
    private readonly Bitmap _logo = Ui.Brand();
    private readonly Option _dark, _light;
    private sealed record Option(SurfaceButton Button, Border Mark);

    public ThemeChoice(Action<bool> change)
    {
        ColumnDefinitions = new("*,*");
        ColumnSpacing = 14;
        Margin = new Thickness(0, 7, 0, 0);
        _dark = Create("深色", false, change);
        _light = Create("浅色", true, change);
        Children.Add(_dark.Button);
        Children.Add(Ui.Column(_light.Button, 1));
        Fit(MainWindow.DefaultHeight);
    }

    internal void Fit(double height) => Height = Math.Clamp(height - 435, 85, 136);

    private Option Create(string title, bool light, Action<bool> change)
    {
        var mark = new Border
        {
            Width = 17,
            Height = 17,
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = ShelfUi.Glyph(IconKind.Check, 13, ShelfUi.Canvas)
        };
        var caption = new Grid
        {
            ColumnDefinitions = new("*,Auto"),
            Height = 36,
            Margin = new Thickness(12, 0),
            Children = { ShelfUi.Label(title, 14), Ui.Column(mark, 1) }
        };
        var button = new SurfaceButton(title, () => change(light))
        {
            CornerRadius = new CornerRadius(12),
            Background = ShelfUi.Panel,
            BorderThickness = new Thickness(2),
            ClipToBounds = true,
            VerticalAlignment = VerticalAlignment.Stretch,
            Content = new Grid { RowDefinitions = new("*,Auto"), Children = { new Sample(_logo, light), ShelfUi.At(caption, 1) } }
        };
        button.Resources["ButtonBorderBrushPointerOver"] = ShelfUi.Lime;
        button.Resources["ButtonBorderBrushPressed"] = ShelfUi.Lime;
        return new(button, mark);
    }

    internal void Select(bool light)
    {
        Update(_dark, !light);
        Update(_light, light);
        static void Update(Option option, bool selected)
        {
            option.Button.BorderBrush = selected ? ShelfUi.Lime : DesignTokens.Paint(DesignTokens.Hairline);
            option.Mark.Background = selected ? ShelfUi.Lime : Brushes.Transparent;
            option.Mark.BorderBrush = selected ? ShelfUi.Lime : ShelfUi.Muted;
            option.Mark.Child!.IsVisible = selected;
            AutomationProperties.SetItemStatus(option.Button, selected ? "当前外观" : "");
        }
    }

    public void Dispose() => _logo.Dispose();

    private sealed class Sample(Bitmap logo, bool light) : Control
    {
        private static readonly Geometry Mountains = Geometry.Parse("M0 29 L20 19 34 26 57 12 80 28 103 16 123 25 V46 H0Z");
        private static readonly Geometry Hills = Geometry.Parse("M0 31 L26 38 51 23 81 36 105 26 123 33 V46 H0Z");
        private static readonly Geometry Ridge = Geometry.Parse("M0 42 L31 31 66 44 98 34 123 41 V46 H0Z");

        private static LinearGradientBrush Gradient(string a, string b) => new()
        {
            StartPoint = RelativePoint.TopLeft,
            EndPoint = RelativePoint.BottomRight,
            GradientStops = { new GradientStop(Color.Parse(a), 0), new GradientStop(Color.Parse(b), 1) }
        };

        public override void Render(DrawingContext context)
        {
            var sample = light ? DesignTokens.LightPalette : DesignTokens.Palette;
            var area = new Rect(Bounds.Size);
            if (area.Width < 1 || area.Height < 1) return;
            using var clip = context.PushClip(new RoundedRect(area, 9, 9, 0, 0));
            context.FillRectangle(light ? Gradient("#D1D5E3", "#E4EEDB") : Gradient("#30313D", "#515A4D"), area);
            var scale = Math.Min(1, Math.Min(area.Height / 94, area.Width / 225));
            using var transform = context.PushTransform(Matrix.CreateScale(scale, scale) *
                Matrix.CreateTranslation((area.Width - 195 * scale) / 2, area.Height - 83 * scale));
            void Box(string color, double x, double y, double width, double height, double radius = 2) =>
                context.DrawRectangle(Brush.Parse(color), null, new Rect(x, y, width, height), radius, radius);
            Box(sample.Background, 0, 0, 195, 100, 7);
            Box(light ? "#EEF0F4" : "#24252E", 0, 0, 50, 100, 7);
            context.DrawImage(logo, new Rect(8, 9, 12, 12));
            Box(sample.AccentSurface, 6, 26, 38, 10, 4);
            Box(sample.Accent, 9, 29, 32, 4);
            for (var i = 0; i < 3; i++)
                Box(light ? "#BFC2CD" : "#656778", 9, 42 + i * 13, i == 1 ? 22 : 32, 4);
            Box(sample.SecondaryText, 61, 13, 32, 4);
            Box(light ? "#B7ED74" : DesignTokens.Accent, 148, 12, 36, 7);
            using var landscape = context.PushTransform(Matrix.CreateTranslation(61, 28));
            using var imageClip = context.PushClip(new RoundedRect(new Rect(0, 0, 123, 46), 4));
            context.FillRectangle(Gradient("#466598", "#F6B49C"), new Rect(0, 0, 123, 46));
            context.DrawEllipse(Brush.Parse("#FFF1B1"), null, new Point(88, 20), 11, 11);
            context.DrawGeometry(Brush.Parse("#956C98"), null, Mountains);
            context.DrawGeometry(Brush.Parse("#50366B"), null, Hills);
            context.DrawGeometry(Brush.Parse("#181633"), null, Ridge);
        }
    }
}
