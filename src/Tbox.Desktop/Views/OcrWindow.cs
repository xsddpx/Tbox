using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tbox.Core;
using Tbox.Core.ModelServices;
using Tbox.Desktop.ModelServices;
using Tbox.Desktop.Models;

namespace Tbox.Desktop.Views;

public sealed class OcrWindow : Window
{
    private readonly DesktopController _controller;
    private readonly ModelService _models;
    private readonly TextBox _editor = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 14,
        Padding = new Thickness(8), BorderThickness = new Thickness(0), Watermark = "识别结果将在这里显示"
    };
    private readonly TextBlock _status = Ui.Description("");
    private readonly Border _statusDot = new() { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
    private readonly Image _original = new() { Stretch = Stretch.Uniform };
    private readonly Grid _workspace = new()
    {
        ColumnDefinitions = new ColumnDefinitions("*,0"),
        RowDefinitions = new RowDefinitions("*,0")
    };
    private readonly Border _sourceCard;
    private readonly Border _editorCard;
    private readonly Border _sourceDivider = new() { Background = Brush.Parse(DesignTokens.Hairline) };
    private readonly TextBlock _sourceLabel = new() { FontSize = DesignTokens.Caption, Foreground = Brush.Parse(DesignTokens.Hint) };
    private readonly Control _empty;
    private readonly Button _sourceToggle;
    private readonly Button _copy, _translate, _shelf;
    internal Guid? ShelfParent { get; set; }
    private readonly Button _recognizeAgain;
    private readonly Button _ai;
    private readonly LatestOperation _requests = new();
    private bool? _showOriginal;
    private Picture? _picture;
    private enum Mode { Idle, Offline, ChoosingModel, Ai }
    private Mode _mode;

    public OcrWindow(DesktopController controller) : this(controller, controller.Models) { }

    internal OcrWindow(DesktopController controller, ModelService models)
    {
        _controller = controller;
        _models = models;
        // The editor sits inside the sheet, so it draws no border or fill of its own.
        foreach (var state in new[] { "", "PointerOver", "Focused" }) _editor.Resources["TextControlBackground" + state] = Brushes.Transparent;
        _editor.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        _editor.Resources["TextControlSelectionHighlightColor"] = new SolidColorBrush(Color.Parse(DesignTokens.Accent), .2);
        _editor.LineHeight = 24;
        Ui.Configure(this, "文字识别 · Tbox", 820, 560);
        MinWidth = 460; MinHeight = 360;
        Ui.ExtendIntoTitleBar(this);
        var brand = Ui.Brand();

        // Source: a dark canvas so any screenshot reads clearly against the white sheet.
        var canvas = new Border { CornerRadius = new CornerRadius(10), Background = Brush.Parse("#2A2B33"), Padding = new Thickness(12), ClipToBounds = true, Child = _original };
        var source = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 10, Children = { _sourceLabel, canvas } };
        Grid.SetRow(canvas, 1);
        _sourceCard = new Border { Padding = new Thickness(16), Child = source, IsVisible = false };
        AutomationProperties.SetName(_original, "识别原图");
        _sourceToggle = Ui.Button("显示原图", () =>
        {
            _showOriginal = !_sourceCard.IsVisible;
            ApplyWorkspaceLayout(ClientSize.Width);
        });
        _sourceToggle.IsEnabled = false;
        var topmost = new CheckBox { Content = "置顶", FontSize = 13, MinHeight = 0 };
        topmost.IsCheckedChanged += (_, _) => Topmost = topmost.IsChecked == true;
        Activated += (_, _) => topmost.IsChecked = Topmost;
        var header = Ui.ResultHeader(IconKind.Ocr, ToolTone.Green, "文字识别", Ui.Description("识别结果可直接编辑"), Ui.Row(topmost, _sourceToggle));

        var editorLayout = new Grid { ColumnDefinitions = new ColumnDefinitions("36,*"), Margin = new Thickness(8, 8, 12, 8) };
        editorLayout.Children.Add(new LogicalLineGutter(_editor));
        Grid.SetColumn(_editor, 1);
        editorLayout.Children.Add(_editor);
        _editorCard = new Border { Child = editorLayout };
        _empty = EmptyState();
        _workspace.Children.Add(_sourceCard);
        _workspace.Children.Add(_sourceDivider);
        _workspace.Children.Add(_editorCard);
        _workspace.Children.Add(_empty);

        _copy = Ui.Primary("复制全部", () => controller.Run(async () =>
        {
            await (Clipboard ?? throw new InvalidOperationException("系统剪贴板不可用。")).SetTextAsync(_editor.Text ?? "");
            SetStatus($"{LineCount(_editor.Text)} 行 · 已复制当前全文", DesignTokens.Ready);
        }));
        _recognizeAgain = Ui.Button("离线识别", () => { if (_picture is { } picture) Recognize(picture); });
        _recognizeAgain.IsEnabled = false;
        _ai = Ui.Button("AI 识别", () => _ = RecognizeWithAiAsync());
        _ai.IsEnabled = false;
        _status.FontSize = DesignTokens.Caption;
        var status = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _statusDot, _status } };
        _translate = Ui.IconButton(IconKind.Translate, "翻译识别文字", () =>
            controller.Run(() => controller.Main.PrepareTranslationAsync(_editor.Text ?? "", ShelfParent)));
        _shelf = Ui.IconButton(IconKind.Stack, "加入暂存台", () =>
        {
            if (controller.Main.Shelf.AddText(_editor.Text ?? "", "识别文字", ShelfParent))
                SetStatus("已加入暂存台", DesignTokens.Ready);
        });
        var bar = Ui.ResultBar(status, _recognizeAgain, _ai, _translate, _shelf, _copy);
        bar.RowDefinitions = new RowDefinitions("Auto,Auto");
        bar.SizeChanged += (_, e) =>
        {
            var compact = e.NewSize.Width < 630;
            Grid.SetColumnSpan(status, compact ? 2 : 1);
            Grid.SetRow(bar.Children[1], compact ? 1 : 0);
            bar.RowSpacing = compact ? 8 : 0;
        };
        bar.Margin = new Thickness(20, 12, 20, 14);

        var strip = Ui.TitleStrip("文字识别 · Tbox", brand);
        var sheet = Ui.Sheet(_workspace);
        DockPanel.SetDock(strip, Dock.Top); DockPanel.SetDock(header, Dock.Top); DockPanel.SetDock(bar, Dock.Bottom);
        Content = new DockPanel { Children = { strip, header, bar, sheet } };
        SizeChanged += (_, e) => ApplyWorkspaceLayout(e.NewSize.Width);
        Closed += (_, _) => { _requests.Dispose(); _original.Source = null; _picture?.Dispose(); brand.Dispose(); };
        _editor.TextChanged += (_, _) => RefreshEmpty();
        RefreshEmpty();
    }

    // Empty result: grey icon, one sentence of cause and the next step. Copying is disabled.
    private static Control EmptyState() => new StackPanel
    {
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 4, IsVisible = false, Children =
        {
            new Border { Child = Ui.IconChip(IconKind.Ocr, ToolTone.Grey, 40, 20), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) },
            new TextBlock { Text = "未识别到文字", FontSize = DesignTokens.SectionTitle, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center },
            new TextBlock { Text = "可显示原图检查清晰度，或重新截取更大的区域。", FontSize = 13, Foreground = Brush.Parse("#5F6270"), HorizontalAlignment = HorizontalAlignment.Center }
        }
    };

    private void RefreshEmpty()
    {
        var empty = _picture is not null && _mode == Mode.Idle && string.IsNullOrEmpty(_editor.Text) && !_sourceCard.IsVisible;
        _empty.IsVisible = empty; _editorCard.IsVisible = !empty;
        _copy.IsEnabled = !string.IsNullOrEmpty(_editor.Text);
        _translate.IsEnabled = _shelf.IsEnabled = _mode == Mode.Idle && !string.IsNullOrWhiteSpace(_editor.Text);
    }

    private void SetMode(Mode mode)
    {
        _mode = mode;
        _recognizeAgain.IsEnabled = mode == Mode.Idle && _picture is not null;
        _ai.IsEnabled = mode == Mode.Ai || _recognizeAgain.IsEnabled;
        _ai.Content = mode == Mode.Ai ? "停止 AI" : "AI 识别";
        AutomationProperties.SetName(_ai, (string)_ai.Content);
        _editor.IsReadOnly = mode == Mode.Ai;
        RefreshEmpty();
    }

    private void SetStatus(string text, string? dot)
    {
        _status.Text = text;
        _statusDot.IsVisible = dot is not null;
        if (dot is not null) _statusDot.Background = Brush.Parse(dot);
    }

    private static int LineCount(string? text) => string.IsNullOrEmpty(text) ? 0 : OcrLineNumberPolicy.GetLogicalLineStarts(text).Count;

    private void ApplyWorkspaceLayout(double width)
    {
        var wide = width >= 720;
        var expanded = _picture is not null && (_showOriginal ?? wide);
        var sideBySide = expanded && wide;
        var stacked = expanded && !wide;
        _sourceCard.IsVisible = expanded;
        _sourceDivider.IsVisible = expanded;
        _sourceToggle.IsEnabled = _picture is not null;
        var toggleLabel = expanded ? "收起原图" : "显示原图";
        _sourceToggle.Content = toggleLabel;
        AutomationProperties.SetName(_sourceToggle, toggleLabel);
        _workspace.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
        _workspace.ColumnDefinitions[1].Width = sideBySide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        _workspace.RowDefinitions[0].Height = new GridLength(stacked ? 35 : 1, GridUnitType.Star);
        _workspace.RowDefinitions[1].Height = stacked ? new GridLength(65, GridUnitType.Star) : new GridLength(0);
        // The hairline between source and editor runs along the source's right or bottom edge.
        _sourceDivider.Width = sideBySide ? 1 : double.NaN; _sourceDivider.Height = stacked ? 1 : double.NaN;
        _sourceDivider.HorizontalAlignment = sideBySide ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        _sourceDivider.VerticalAlignment = stacked ? VerticalAlignment.Bottom : VerticalAlignment.Stretch;
        Grid.SetColumn(_editorCard, sideBySide ? 1 : 0); Grid.SetRow(_editorCard, stacked ? 1 : 0);
        Grid.SetColumn(_empty, sideBySide ? 1 : 0); Grid.SetRow(_empty, stacked ? 1 : 0);
        RefreshEmpty();
    }

    public async void Recognize(Picture picture)
    {
        CancellationTokenSource? operation = null;
        try
        {
            operation = _requests.Begin();
            if (!ReferenceEquals(_picture, picture))
            {
                _original.Source = null;
                _picture?.Dispose();
                _picture = picture;
                _original.Source = picture.Bitmap;
            }
            _sourceLabel.Text = $"原图 · {picture.Bitmap.PixelSize.Width} × {picture.Bitmap.PixelSize.Height}";
            SetMode(Mode.Offline);
            ApplyWorkspaceLayout(ClientSize.Width);
            _editor.Text = ""; SetStatus("识别中…", null);
            var result = await _controller.Platform.RecognizeAsync(picture, operation.Token);
            if (!_requests.IsCurrent(operation)) return;
            await ShowResultAsync(result.Text, "本机离线识别", operation);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (operation is null || _requests.IsCurrent(operation)) SetStatus(error.Message, DesignTokens.Error);
        }
        finally
        {
            if (operation is not null)
            {
                if (_requests.IsCurrent(operation)) SetMode(Mode.Idle);
                _requests.Complete(operation);
            }
        }
    }

    internal async Task RecognizeWithAiAsync()
    {
        if (_mode == Mode.Ai)
        {
            _requests.CancelCurrent();
            SetMode(Mode.Idle);
            SetStatus("已停止 AI 识别。", DesignTokens.AttentionDot);
            return;
        }
        if (_mode != Mode.Idle || _picture is not { } picture) return;
        var operation = _requests.Begin();
        SetMode(Mode.ChoosingModel);
        try
        {
            await _models.InitializeAsync(operation.Token);
            if (!_requests.IsCurrent(operation)) return;
            var configuration = _models.Configuration;
            if (!configuration.Connections.Any(c => c.Models.Length > 0))
            {
                SetStatus("请先在「设置 → 模型服务」添加支持图片输入的模型。", DesignTokens.AttentionDot);
                return;
            }
            var dialog = new OcrModelWindow(configuration) { Topmost = Topmost };
            OcrModelWindow.Destination? destination;
            using (operation.Token.Register(() => Dispatcher.UIThread.Post(() => { if (dialog.IsVisible) dialog.Close(); })))
                destination = await dialog.ShowDialog<OcrModelWindow.Destination?>(this);
            if (destination is null || !_requests.IsCurrent(operation)) return;

            SetMode(Mode.Ai);
            SetStatus("AI 识别中…", null);
            operation.Token.ThrowIfCancellationRequested();
            // Clone on the UI thread so closing the window or starting a new recognition cannot
            // dispose the Bitmap concurrently with background PNG encoding.
            var snapshot = picture.Clone();
            var png = await Task.Run(() =>
            {
                using (snapshot)
                {
                    operation.Token.ThrowIfCancellationRequested();
                    return EncodePng(snapshot);
                }
            }).WaitAsync(operation.Token);
            var result = await _models.RecognizeImageAsync(destination.Model, destination.Endpoint, png, operation.Token);
            if (!_requests.IsCurrent(operation)) return;
            if (string.IsNullOrWhiteSpace(result)) SetStatus("AI 未识别到文字，已保留当前结果。", DesignTokens.AttentionDot);
            else
            {
                _editor.IsReadOnly = false;
                await ShowResultAsync(result, "AI 识别", operation);
            }
        }
        catch (OperationCanceledException) { }
        catch (ModelServiceException error) { if (_requests.IsCurrent(operation)) SetStatus(error.Message, DesignTokens.Error); }
        catch (Exception error)
        {
            Platform.AppLog.Write("AI OCR failed: " + error);
            if (_requests.IsCurrent(operation)) SetStatus("AI 识别未完成，已保留当前结果。", DesignTokens.Error);
        }
        finally
        {
            if (_requests.IsCurrent(operation)) SetMode(Mode.Idle);
            _requests.Complete(operation);
        }
    }

    private static byte[] EncodePng(Picture picture)
    {
        // Encode the decoded pixels so imported file formats and metadata stay out of the request.
        using var buffer = new MemoryStream();
        picture.Bitmap.Save(buffer);
        return buffer.ToArray();
    }

    private async Task ShowResultAsync(string text, string engine, CancellationTokenSource operation)
    {
        _editor.Text = text;
        if (string.IsNullOrWhiteSpace(text)) SetStatus("0 行", DesignTokens.AttentionDot);
        else SetStatus($"{LineCount(text)} 行 · {engine}", DesignTokens.Ready);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_requests.IsCurrent(operation)) { _editor.Focus(); _editor.SelectAll(); }
        }, DispatcherPriority.Loaded);
    }
}

internal sealed class LogicalLineGutter : Control
{
    private static readonly IBrush LightSecondary = Brush.Parse(DesignTokens.Colors(false).SecondaryText);
    private static readonly IBrush DarkSecondary = Brush.Parse(DesignTokens.Colors(true).SecondaryText);
    private readonly TextBox _editor;
    private TextPresenter? _presenter;
    private IReadOnlyList<int> _lineStarts = [0];
    private string? _cachedText;
    public LogicalLineGutter(TextBox editor)
    {
        _editor = editor; ClipToBounds = true;
        editor.LayoutUpdated += (_, _) => InvalidateVisual();
        editor.TextChanged += (_, _) => { _cachedText = null; InvalidateVisual(); };
    }
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_presenter is null || !_presenter.IsAttachedToVisualTree())
            _presenter = _editor.GetVisualDescendants().OfType<TextPresenter>().FirstOrDefault();
        var presenter = _presenter;
        if (presenter is null || presenter.TranslatePoint(default, this) is not { } offset) return;
        var currentText = _editor.Text ?? "";
        if (!ReferenceEquals(_cachedText, currentText))
        {
            _cachedText = currentText;
            _lineStarts = OcrLineNumberPolicy.GetLogicalLineStarts(currentText);
        }
        var typeface = new Typeface(_editor.FontFamily);
        var brush = ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark ? DarkSecondary : LightSecondary;
        for (var i = 0; i < _lineStarts.Count; i++)
        {
            var rect = presenter.TextLayout.HitTestTextPosition(_lineStarts[i]);
            var y = rect.Top + offset.Y;
            if (y < -24 || y > Bounds.Height) continue;
            var text = new FormattedText((i + 1).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, typeface, 13, brush);
            context.DrawText(text, new Point(Math.Max(0, Bounds.Width - text.Width - 8), y));
        }
    }
}
