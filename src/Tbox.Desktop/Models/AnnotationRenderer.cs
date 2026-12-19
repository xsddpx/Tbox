using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;
using Avalonia.Platform;
using Tbox.Core;

namespace Tbox.Desktop.Models;

public static class AnnotationRenderer
{
    public static Picture Render(Picture original, PixelRegion region, IReadOnlyList<AnnotationCommand> commands)
    {
        if (commands.Count == 0) return original.Crop(region);
        using var target = new RenderTargetBitmap(new PixelSize(region.Width, region.Height), new Vector(96, 96));
        using (var context = target.CreateDrawingContext())
        {
            context.DrawImage(original.Bitmap, new Rect(region.Left, region.Top, region.Width, region.Height),
                new Rect(0, 0, region.Width, region.Height));
            using (context.PushTransform(Matrix.CreateTranslation(-region.Left, -region.Top)))
                Draw(context, original, commands);
        }
        return Picture.FromBitmap(target);
    }

    private static readonly ConditionalWeakTable<PathAnnotationCommand, StreamGeometry> PathGeometryCache = new();

    public static void Draw(DrawingContext context, Picture original, IEnumerable<AnnotationCommand> commands)
    {
        Dictionary<uint, ImmutableSolidColorBrush>? brushes = null;
        Dictionary<(uint ColorArgb, double Width), Pen>? pens = null;
        ImmutableSolidColorBrush GetBrush(uint argb)
        {
            brushes ??= [];
            if (!brushes.TryGetValue(argb, out var cached))
                brushes[argb] = cached = new ImmutableSolidColorBrush(Color.FromUInt32(argb));
            return cached;
        }
        Pen GetPen(uint argb, double width)
        {
            pens ??= [];
            var key = (argb, width);
            if (!pens.TryGetValue(key, out var cached))
                pens[key] = cached = new Pen(GetBrush(argb), width) { LineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            return cached;
        }

        foreach (var command in commands)
        {
            var b = command.Bounds;
            var rect = new Rect(b.Left, b.Top, b.Width, b.Height);
            switch (command)
            {
                case RectangleAnnotationCommand:
                    context.DrawRectangle(null, GetPen(command.Style.ColorArgb, command.Style.StrokeWidthPixels), rect); break;
                case EllipseAnnotationCommand:
                    context.DrawEllipse(null, GetPen(command.Style.ColorArgb, command.Style.StrokeWidthPixels), rect); break;
                case LineAnnotationCommand line:
                    context.DrawLine(GetPen(command.Style.ColorArgb, command.Style.StrokeWidthPixels), P(line.Start), P(line.End)); break;
                case ArrowAnnotationCommand arrow:
                    var arrowPen = GetPen(command.Style.ColorArgb, command.Style.StrokeWidthPixels);
                    context.DrawLine(arrowPen, P(arrow.Start), P(arrow.End));
                    context.DrawLine(arrowPen, P(arrow.End), P(arrow.HeadPoint1));
                    context.DrawLine(arrowPen, P(arrow.End), P(arrow.HeadPoint2)); break;
                case NumberAnnotationCommand number:
                    var numberBrush = GetBrush(command.Style.ColorArgb);
                    context.DrawEllipse(numberBrush, null, P(number.Center), number.DiameterPixels / 2, number.DiameterPixels / 2);
                    var color = numberBrush.Color;
                    var ink = (color.R * 299 + color.G * 587 + color.B * 114) / 1000 > 160 ? Brushes.Black : Brushes.White;
                    var label = Text(number.Number.ToString(CultureInfo.InvariantCulture), number.DiameterPixels * 0.65, ink);
                    if (label.Width > number.DiameterPixels * 0.8)
                        label = Text(number.Number.ToString(CultureInfo.InvariantCulture), number.DiameterPixels * 0.65 * number.DiameterPixels * 0.8 / label.Width, ink);
                    context.DrawText(label, new Point(number.Center.X - label.Width / 2, number.Center.Y - label.Height / 2));
                    break;
                case MosaicAnnotationCommand mosaic:
                    DrawMosaic(context, original, mosaic); break;
                case PathAnnotationCommand path:
                    if (path.Points.Count == 1)
                        context.DrawEllipse(GetBrush(command.Style.ColorArgb), null, P(path.Points[0]), command.Style.StrokeWidthPixels / 2, command.Style.StrokeWidthPixels / 2);
                    else
                        context.DrawGeometry(null, GetPen(command.Style.ColorArgb, command.Style.StrokeWidthPixels), GetPathGeometry(path));
                    break;
                case TextAnnotationCommand text:
                    if (rect.Width <= 0 || rect.Height <= 0) break;
                    using (context.PushClip(rect))
                    using (var layout = LayoutText(text.Text, text.Style.FontSizePixels, rect.Width, GetBrush(command.Style.ColorArgb)))
                        layout.Draw(context, rect.TopLeft);
                    break;
            }
        }
    }

    private static StreamGeometry GetPathGeometry(PathAnnotationCommand path)
    {
        if (PathGeometryCache.TryGetValue(path, out var cached)) return cached;
        var geometry = new StreamGeometry();
        using (var builder = geometry.Open())
        {
            builder.BeginFigure(P(path.Points[0]), false);
            for (var i = 1; i < path.Points.Count; i++) builder.LineTo(P(path.Points[i]));
            builder.EndFigure(false);
        }
        PathGeometryCache.AddOrUpdate(path, geometry);
        return geometry;
    }

    internal sealed record MosaicTile(Rect Bounds, ImmutableSolidColorBrush Brush);
    private sealed record CachedMosaic(WeakReference<Picture> Original, MosaicTile[] Tiles);
    private static readonly ConditionalWeakTable<MosaicAnnotationCommand, CachedMosaic> MosaicCache = new();

    internal static void SeedMosaicCache(MosaicAnnotationCommand mosaic, Picture original, MosaicTile[] tiles) =>
        MosaicCache.AddOrUpdate(mosaic, new CachedMosaic(new WeakReference<Picture>(original), tiles));

    private static void DrawMosaic(DrawingContext context, Picture original, MosaicAnnotationCommand mosaic)
    {
        if (mosaic.Points.Count == 0) return;
        var tiles = GetOrBuildMosaicTiles(original, mosaic);
        foreach (var tile in tiles)
            context.FillRectangle(tile.Brush, tile.Bounds);
    }

    private static MosaicTile[] GetOrBuildMosaicTiles(Picture original, MosaicAnnotationCommand mosaic)
    {
        if (MosaicCache.TryGetValue(mosaic, out var cached) &&
            cached.Original.TryGetTarget(out var target) &&
            ReferenceEquals(target, original))
            return cached.Tiles;

        var bytes = original.GetPixels();
        var width = original.Bitmap.PixelSize.Width;
        var height = original.Bitmap.PixelSize.Height;
        var step = Math.Max(1, (int)Math.Round(mosaic.BlockSizePixels));
        var radius = mosaic.Style.StrokeWidthPixels / 2;
        var margin = radius + step;
        var tolerance = radius + step / 2d;
        var visited = new HashSet<(int Y, int X)>();
        var brushes = new Dictionary<uint, ImmutableSolidColorBrush>();

        for (var i = 0; i < mosaic.Points.Count; i++)
        {
            var from = mosaic.Points[Math.Max(0, i - 1)];
            var to = mosaic.Points[i];
            var startX = (int)Math.Clamp(Math.Min(from.X, to.X) - margin, 0, width) / step * step;
            var startY = (int)Math.Clamp(Math.Min(from.Y, to.Y) - margin, 0, height) / step * step;
            var endX = Math.Min(width, Math.Max(from.X, to.X) + margin);
            var endY = Math.Min(height, Math.Max(from.Y, to.Y) + margin);
            for (var y = startY; y < endY; y += step)
            for (var x = startX; x < endX; x += step)
            {
                if (visited.Contains((y, x))) continue;
                var center = new AnnotationPoint(x + step / 2d, y + step / 2d);
                if (AnnotationGeometry.DistanceToSegment(center, from, to) > tolerance) continue;
                visited.Add((y, x));
            }
        }

        if (visited.Count == 0)
        {
            MosaicCache.AddOrUpdate(mosaic, new CachedMosaic(new WeakReference<Picture>(original), []));
            return [];
        }
        // Match MosaicStrokePreview's top-to-bottom, left-to-right order, including antialiased edges at fractional zoom.
        var cells = visited.ToArray();
        Array.Sort(cells);
        var tiles = new MosaicTile[cells.Length];
        for (var i = 0; i < cells.Length; i++)
        {
            var (y, x) = cells[i];
            var color = SampleMosaicColor(bytes, width, height, x, y, step);
            var key = color.ToUInt32();
            if (!brushes.TryGetValue(key, out var brush))
                brushes[key] = brush = new ImmutableSolidColorBrush(color);
            tiles[i] = new MosaicTile(new Rect(x, y, Math.Min(step, width - x), Math.Min(step, height - y)), brush);
        }
        MosaicCache.AddOrUpdate(mosaic, new CachedMosaic(new WeakReference<Picture>(original), tiles));
        return tiles;
    }

    internal static Color SampleMosaicColor(byte[] bytes, int width, int height, int x, int y, int step)
    {
        var right = Math.Min(x + step, width);
        var bottom = Math.Min(y + step, height);
        long blue = 0, green = 0, red = 0, alpha = 0;
        for (var yy = y; yy < bottom; yy++)
        for (var xx = x; xx < right; xx++)
        {
            var i = (yy * width + xx) * 4;
            blue += bytes[i]; green += bytes[i + 1]; red += bytes[i + 2]; alpha += bytes[i + 3];
        }
        var count = (long)(right - x) * (bottom - y);
        return Color.FromArgb((byte)(alpha / count), (byte)(red / count), (byte)(green / count), (byte)(blue / count));
    }

    private static Point P(AnnotationPoint p) => new(p.X, p.Y);
    internal static TextLayout LayoutText(string text, double fontSize, double width, IBrush brush) =>
        new(text, Typeface.Default, fontSize, brush, textWrapping: TextWrapping.Wrap, maxWidth: width);

    private static FormattedText Text(string text, double size, IBrush brush) => new(text, CultureInfo.CurrentUICulture,
        FlowDirection.LeftToRight, Typeface.Default, size, brush);
}
