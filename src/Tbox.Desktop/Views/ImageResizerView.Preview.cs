using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Tbox.Core;
using Tbox.Desktop.Models;

namespace Tbox.Desktop.Views;

internal sealed partial class ImageResizerView
{
    private sealed record Thumbnail(ImageQueueItem Item, Border Frame, Image Image)
    {
        internal ShelfPreview? Pixels { get; set; }
        internal bool Failed { get; set; }
    }

    private readonly Image _preview = new() { Stretch = Stretch.Uniform, Margin = new Thickness(12) };
    private readonly TextBlock _previewMessage = ShelfUi.Label("", color: ShelfUi.Muted);
    private readonly StackPanel _thumbnails = new()
    {
        Orientation = Orientation.Horizontal,
        HorizontalAlignment = HorizontalAlignment.Center,
        Spacing = 8
    };
    private readonly List<Thumbnail> _frames = [];
    private string? _previewPath;
    private CancellationTokenSource? _decoding;
    internal Task PreviewReady { get; private set; } = Task.CompletedTask;

    private Border PreviewCanvas()
    {
        _previewMessage.HorizontalAlignment = HorizontalAlignment.Center;
        return new Border
        {
            Background = ShelfUi.Canvas,
            CornerRadius = new CornerRadius(9),
            ClipToBounds = true,
            Child = new Grid { Children = { new ShelfBackdrop(), _preview, _previewMessage } }
        };
    }

    // Keep the virtualized list for long queues and expose every failure with its filename.
    private void UpdatePreviewLayout()
    {
        var compact = _items.Count is > 0 and <= 3 && !_results.Values.Any(r => !r.Succeeded);
        if (!compact) _previewPath = null;
        else if (!_items.Any(i => i.SourcePath == _previewPath)) _previewPath = _items[0].SourcePath;
        _previewCanvas.IsVisible = compact;
        _queueDock.RowDefinitions[0].Height = compact ? GridLength.Star : GridLength.Auto;
        _queueDock.RowDefinitions[1].Height = compact ? GridLength.Auto : GridLength.Star;
        _queueScroll.VerticalScrollBarVisibility = compact ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        _thumbnails.IsVisible = compact && _items.Count > 1;
        foreach (var row in _rowDetails.Values) ArrangeRow(row);
        if (compact) ResumePreviews();
        else ReleasePreviews();
    }

    private void ArrangeRow(QueueRow row)
    {
        var compact = _previewPath is not null;
        row.Host.IsVisible = !compact || row.Item.SourcePath == _previewPath;
        row.Host.Margin = compact ? default : new Thickness(0, 0, 0, 6);
        row.Host.Padding = compact ? new Thickness(0, 8) : new Thickness(10, 8);
        row.Host.Background = compact ? Brushes.Transparent : RowBackground;
        row.Host.BorderBrush = compact ? Brushes.Transparent : RowBorder;
        row.Info.Margin = compact ? new Thickness(38, 0, 0, 0) : default;
        foreach (TextBlock text in row.Info.Children)
            text.TextAlignment = compact ? TextAlignment.Center : TextAlignment.Left;
    }

    internal void ResumePreviews()
    {
        if (_previewPath is null || !_queueDock.IsAttachedToVisualTree() || !IsEffectivelyVisible) return;
        // Successful overwrites replace the queue item, even if the name and size are unchanged.
        if (_frames.Count == _items.Count && _frames.All(frame => _items.Any(item => ReferenceEquals(item, frame.Item)))) return;
        var previous = PreviewReady;
        ReleasePreviews();
        foreach (var item in _items)
        {
            var image = new Image { Stretch = Stretch.UniformToFill };
            var frame = new Border
            {
                Width = 80,
                Height = 50,
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(7),
                Background = ShelfUi.Canvas,
                Padding = new Thickness(2),
                Child = new Border { Child = image, ClipToBounds = true, CornerRadius = new CornerRadius(4) }
            };
            _frames.Add(new Thumbnail(item, frame, image));
            _thumbnails.Children.Add(new SurfaceButton($"预览 {item.FileName}", () => SelectImage(item.SourcePath))
            {
                Content = frame,
                CornerRadius = frame.CornerRadius
            });
        }
        SelectImage(_previewPath);
        var cancellation = _decoding = new CancellationTokenSource();
        PreviewReady = DecodePreviewsAsync(previous, _frames.OrderByDescending(t => t.Item.SourcePath == _previewPath).ToArray(), cancellation);
    }

    private void SelectImage(string path)
    {
        _previewPath = path;
        foreach (var row in _rowDetails.Values) row.Host.IsVisible = row.Item.SourcePath == path;
        foreach (var frame in _frames)
        {
            var selected = frame.Item.SourcePath == path;
            frame.Frame.BorderBrush = selected ? ShelfUi.Lime : RowBorder;
            if (!selected) continue;
            _preview.Source = frame.Image.Source;
            _previewMessage.Text = frame.Failed ? "预览不可用" : frame.Pixels is null ? "正在载入…" : "";
        }
    }

    // A single bounded decode serves both the selected image and its thumbnail. Don't overlap
    // full-size PNG decodes when a user switches tabs or replaces a queue in quick succession.
    private async Task DecodePreviewsAsync(Task previous, Thumbnail[] frames, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            await previous;
            foreach (var frame in frames)
            {
                if (token.IsCancellationRequested) return;
                var source = new ShelfItem(Guid.Empty, ShelfKind.Image, frame.Item.FileName, frame.Item.SourcePath);
                try
                {
                    var preview = await Task.Run(() => ShelfMedia.PreviewAsync(source, _controller.Cache, 960, token), token);
                    if (token.IsCancellationRequested) { preview.Dispose(); return; }
                    frame.Pixels = preview;
                    frame.Image.Source = preview.Picture.Bitmap;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                    or ArgumentException or InvalidOperationException or NotSupportedException)
                {
                    if (token.IsCancellationRequested) return;
                    frame.Failed = true;
                    frame.Frame.Child = ShelfUi.Glyph(IconKind.ImageResize, color: ShelfUi.Muted);
                }
                if (_previewPath == frame.Item.SourcePath) SelectImage(_previewPath);
            }
        }
        finally
        {
            if (_decoding == cancellation) _decoding = null;
            cancellation.Dispose();
        }
    }

    internal void ReleasePreviews()
    {
        _decoding?.Cancel();
        _preview.Source = null;
        _thumbnails.Children.Clear();
        foreach (var frame in _frames)
        {
            frame.Image.Source = null;
            frame.Pixels?.Dispose();
        }
        _frames.Clear();
    }
}
