using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Tbox.Core;
using Tbox.Desktop.Models;

namespace Tbox.Desktop.Views;

internal sealed partial class ImageResizerView : UserControl
{
    private static readonly FilePickerFileType ImageFileType = new("图片文件")
    {
        Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp"]
    };

    private static readonly double[] PercentagePresets = [25, 50, 75, 100, 125, 150, 200];
    private static readonly int[] QualityValues = [75, 85, 90, 95, 100];

    private static readonly IBrush RowBackground = DesignTokens.Paint(DesignTokens.Raised);
    private static readonly IBrush RowBorder = DesignTokens.Paint(DesignTokens.Border);
    private static readonly IBrush HintBrush = DesignTokens.Paint(DesignTokens.Hint);
    private static readonly IBrush ReadyBrush = DesignTokens.Paint(DesignTokens.Ready);
    private static readonly IBrush ErrorBrush = DesignTokens.Paint(DesignTokens.Error);

    private readonly DesktopController _controller;
    private readonly AvaloniaList<ImageQueueItem> _items = [];
    private readonly Dictionary<string, ImageResizeItemResult> _results = new(StringComparer.OrdinalIgnoreCase);
    private sealed record QueueRow(ImageQueueItem Item, TextBlock Detail, Button Remove, Border Host, StackPanel Info);
    private readonly Dictionary<string, QueueRow> _rowDetails = new(StringComparer.OrdinalIgnoreCase);
    private bool _preparing;

    private readonly ContentControl _body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly MediaImportArea _drop;
    private readonly Control _empty, _workspace, _modes;
    private readonly StackPanel _emptyOptions = new(), _editorOptions = new(), _sizeOptions = new();
    private readonly TextBlock _emptyStatus = Ui.Description("");
    private readonly Border _divider = new() { Height = 1, Background = DesignTokens.Paint(DesignTokens.Hairline) };
    private readonly Grid _shrinkRow;
    private readonly Grid _queueDock;
    private readonly Border _previewCanvas;
    private readonly ScrollViewer _queueScroll;
    private readonly TextBlock _title = Ui.Text("图片缩放", DesignTokens.PageTitle);
    private readonly TextBlock _queueSummary = Ui.Description("");
    private readonly Button _headerAdd;
    private readonly Button _headerClear;

    private readonly Func<int> _modeIndex;
    private readonly Action<bool> _enableModes;
    private readonly Control _percentageSection;
    private readonly Grid _customPercentageRow;
    private readonly Control _dimensionsSection;

    private readonly ComboBox _percentageCombo;
    private readonly TextBox _percentageBox;
    private readonly TextBox _widthBox;
    private readonly TextBox _heightBox;
    private readonly CheckBox _keepAspectCheck;
    private readonly ToggleSwitch _onlyShrinkCheck;

    private readonly ComboBox _formatCombo;
    private readonly ComboBox _qualityCombo;
    private readonly Grid _qualityRow;
    private readonly ComboBox _destinationCombo;
    private readonly Grid _customFolderRow;
    private readonly TextBlock _customFolderLabel;

    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 100, Value = 0, Height = 6, CornerRadius = new CornerRadius(3), IsVisible = false };
    private readonly TextBlock _status = Ui.Description("等待导入图片");
    private readonly Button _openOutput;
    private readonly Button _actionButton;

    private string? _customOutputDirectory;
    private string? _lastOutputDirectory;
    private CancellationTokenSource? _batchCancellation;
    private bool _running;

    internal ImageResizerView(DesktopController controller)
    {
        _controller = controller;

        _title.FontWeight = FontWeight.SemiBold;
        _title.VerticalAlignment = VerticalAlignment.Center;
        _queueSummary.VerticalAlignment = VerticalAlignment.Center;
        _queueSummary.IsVisible = false;

        _headerAdd = Ui.Button("添加图片…", () => _controller.Run(PickFilesAsync));
        _headerClear = Ui.Button("清空", ClearQueue);
        _headerAdd.IsVisible = false;
        _headerClear.IsVisible = false;

        var headerActions = Ui.Row(_headerAdd, _headerClear);
        headerActions.VerticalAlignment = VerticalAlignment.Center;
        var header = new Grid
        {
            ColumnDefinitions = new("*,Auto"),
            MinHeight = 34,
            Margin = new Thickness(0, 0, 0, 12),
            Children = { Ui.WindowDragRegion(Ui.Row(_title, _queueSummary)), Ui.Column(headerActions, 1) }
        };

        var choose = Ui.Primary("添加图片", () => _controller.Run(PickFilesAsync), "选择图片…");
        _drop = new MediaImportArea(IconKind.ImageResize, "拖入图片或文件夹", "PNG、JPG、JPEG、WebP、BMP", choose);
        _emptyStatus.IsVisible = false;
        _emptyStatus.Margin = new Thickness(0, 8, 0, 0);
        _empty = _drop.WithOptions("缩放设置", new StackPanel
        {
            Children =
            {
                new Border { CornerRadius = new CornerRadius(13), Background = DesignTokens.Paint(DesignTokens.Surface),
                    Padding = new Thickness(16, 1), Margin = new Thickness(0, 7, 0, 0), Child = _emptyOptions },
                _emptyStatus
            }
        });

        // Loaded queue view (left card)
        var queueList = new ItemsControl
        {
            ItemsSource = _items,
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()),
            ItemTemplate = new FuncDataTemplate<ImageQueueItem?>((item, _) => item is null ? null : CreateRow(item))
        };
        _queueScroll = new ScrollViewer
        {
            Content = queueList,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        _previewCanvas = PreviewCanvas();
        _queueDock = new Grid
        {
            RowDefinitions = new("Auto,*,Auto"),
            Children = { _previewCanvas, ShelfUi.At(_queueScroll, 1), ShelfUi.At(_thumbnails, 2) }
        };
        _queueDock.AttachedToVisualTree += (_, _) => ResumePreviews();
        _queueDock.DetachedFromVisualTree += (_, _) => ReleasePreviews();

        var leftCard = new Border
        {
            Padding = new Thickness(10),
            Background = DesignTokens.Paint(DesignTokens.Surface),
            BorderBrush = DesignTokens.Paint(DesignTokens.Border),
            BorderThickness = new Thickness(1),
            CornerRadius = new(DesignTokens.CardRadius),
            Child = _queueDock
        };

        // Right settings panel
        var optionsTitle = Ui.Text("缩放设置", DesignTokens.SectionTitle);
        optionsTitle.FontWeight = FontWeight.SemiBold;

        _modes = Ui.Segmented(["按比例", "按尺寸"], 0, _ => OnOptionsChanged(), out _modeIndex, out _enableModes, equalWidth: true);

        _percentageCombo = StyledCombo(["25%", "50%", "75%", "100%", "125%", "150%", "200%", "自定义…"], 1, "缩放比例");
        _percentageCombo.SelectionChanged += (_, _) => OnOptionsChanged();

        _percentageBox = NumberBox("50", "1 - 1000", "自定义比例");
        _percentageBox.TextChanged += (_, _) => OnOptionsChanged();
        _customPercentageRow = Setting("自定义 (%)", _percentageBox);
        _customPercentageRow.IsVisible = false;

        _percentageSection = new StackPanel
        {
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { Setting("缩放比例", _percentageCombo), _customPercentageRow }
        };

        _widthBox = NumberBox("", "留空按比例", "目标宽度");
        _heightBox = NumberBox("", "留空按比例", "目标高度");
        _widthBox.TextChanged += (_, _) => OnOptionsChanged();
        _heightBox.TextChanged += (_, _) => OnOptionsChanged();
        _keepAspectCheck = new CheckBox { Content = "保持宽高比", IsChecked = true, FontSize = 12, MinHeight = 22 };
        _keepAspectCheck.IsCheckedChanged += (_, _) => OnOptionsChanged();
        _dimensionsSection = new StackPanel
        {
            Spacing = 7,
            IsVisible = false,
            Children = { Setting("宽度 (px)", _widthBox), Setting("高度 (px)", _heightBox), _keepAspectCheck }
        };

        _onlyShrinkCheck = new ToggleSwitch { OnContent = null, OffContent = null, MinWidth = 0, IsChecked = false };
        AutomationProperties.SetName(_onlyShrinkCheck, "仅缩小不放大");
        _onlyShrinkCheck.HorizontalAlignment = HorizontalAlignment.Right;
        _shrinkRow = Setting("仅缩小不放大", _onlyShrinkCheck);
        _shrinkRow.ColumnDefinitions = new("*,Auto");
        _sizeOptions.Children.AddRange([_modes, _percentageSection, _dimensionsSection, _divider, _shrinkRow]);
        _onlyShrinkCheck.IsCheckedChanged += (_, _) => OnOptionsChanged();

        var sectionDivider = new Border { Height = 1, Background = DesignTokens.Paint(DesignTokens.Hairline), Margin = new Thickness(0, 2) };

        _formatCombo = StyledCombo(["原格式", "PNG", "JPEG", "WebP"], 0, "输出格式");
        _formatCombo.SelectionChanged += (_, _) => OnOptionsChanged();

        _qualityCombo = StyledCombo(["75%", "85%", "90%", "95%", "100%"], 2, "画质");
        _qualityCombo.SelectionChanged += (_, _) => OnOptionsChanged();
        _qualityRow = Setting("画质", _qualityCombo);

        _destinationCombo = StyledCombo(["子文件夹", "指定目录…", "覆盖原图"], 0, "保存位置");
        _destinationCombo.SelectionChanged += (_, _) => OnDestinationChanged();

        _customFolderLabel = Ui.Description("未选择文件夹");
        _customFolderLabel.TextTrimming = TextTrimming.CharacterEllipsis;
        _customFolderLabel.VerticalAlignment = VerticalAlignment.Center;
        var browseFolder = Ui.Button("浏览…", () => _controller.Run(PickOutputFolderAsync));
        browseFolder.Padding = new Thickness(10, 4);
        browseFolder.MinHeight = 28;
        _customFolderRow = new Grid
        {
            ColumnDefinitions = new("*,Auto"),
            ColumnSpacing = 6,
            IsVisible = false,
            Children = { _customFolderLabel, Ui.Column(browseFolder, 1) }
        };

        _openOutput = Ui.Link("打开输出文件夹", OpenLastOutputFolder);
        _openOutput.IsVisible = false;
        _openOutput.HorizontalAlignment = HorizontalAlignment.Left;

        _actionButton = Ui.Primary("开始缩放", () => _controller.Run(ExecuteOrCancelAsync));
        _actionButton.IsEnabled = false;
        _actionButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        _actionButton.HorizontalContentAlignment = HorizontalAlignment.Center;
        _actionButton.Resources["ButtonBackgroundDisabled"] = DesignTokens.Paint(DesignTokens.Disabled);
        _actionButton.Resources["ButtonForegroundDisabled"] = DesignTokens.Paint(DesignTokens.DisabledText);
        _actionButton.Classes.Remove("accent");

        var bottomDock = new StackPanel
        {
            Spacing = 6,
            Margin = new Thickness(0, 8, 0, 0),
            Children = { _progress, _status, _openOutput, _actionButton }
        };

        var settingsBody = new StackPanel
        {
            Spacing = 7,
            Children =
            {
                optionsTitle,
                _editorOptions,
                sectionDivider,
                Setting("输出格式", _formatCombo),
                _qualityRow,
                Setting("保存位置", _destinationCombo),
                _customFolderRow
            }
        };

        var settingsDock = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(bottomDock, Dock.Bottom);
        settingsDock.Children.Add(bottomDock);
        settingsDock.Children.Add(new ScrollViewer
        {
            Content = settingsBody,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });

        var rightCard = new Border
        {
            Background = DesignTokens.Paint(DesignTokens.Surface),
            Padding = new Thickness(14),
            CornerRadius = new(DesignTokens.CardRadius),
            BorderBrush = DesignTokens.Paint(DesignTokens.Border),
            BorderThickness = new Thickness(1),
            Child = settingsDock
        };

        _workspace = VideoConverterView.Workspace(leftCard, rightCard);
        ShowWorkspace(false);
        Grid.SetRow(_body, 1);
        var layout = new Grid { RowDefinitions = new("Auto,*"), Children = { header, _body } };
        Content = layout;

        DragDrop.SetAllowDrop(layout, true);
        layout.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        layout.AddHandler(DragDrop.DragLeaveEvent, (_, _) => _drop.Highlight(false));
        layout.AddHandler(DragDrop.DropEvent, OnDrop);

        UpdateModeVisibility();
        UpdateQualityVisibility();
    }

    private static ComboBox StyledCombo(IReadOnlyList<string> items, int selectedIndex, string name)
    {
        var combo = new ComboBox
        {
            ItemsSource = items,
            SelectedIndex = selectedIndex,
            MinWidth = 0,
            MinHeight = 30,
            Height = 30,
            FontSize = 12.5,
            CornerRadius = new CornerRadius(DesignTokens.ControlRadius),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(combo, name);
        return combo;
    }

    private static TextBox NumberBox(string text, string watermark, string name)
    {
        var box = new TextBox
        {
            Text = text,
            Watermark = watermark,
            MinHeight = 30,
            Height = 30,
            FontSize = 12.5,
            CornerRadius = new CornerRadius(DesignTokens.ControlRadius),
            Padding = new Thickness(8, 4),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(box, name);
        return box;
    }

    private static Grid Setting(string name, Control control)
    {
        var label = Ui.Description(name);
        label.FontSize = 12.5;
        label.VerticalAlignment = VerticalAlignment.Center;
        return new Grid { ColumnDefinitions = new("*,1.65*"), ColumnSpacing = 6, Children = { label, Ui.Column(control, 1) } };
    }


#pragma warning disable CS0618
    private void OnDragOver(object? sender, DragEventArgs args)
    {
        var canDrop = !_running && args.Data.Contains(DataFormats.Files);
        args.DragEffects = canDrop ? DragDropEffects.Copy : DragDropEffects.None;
        _drop.Highlight(canDrop);
        args.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs args)
    {
        _drop.Highlight(false);
        args.Handled = true;
        if (_running) return;
        var paths = args.Data.GetFiles()?
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Cast<string>()
            .ToArray();
        if (paths is { Length: > 0 })
            _controller.Run(() => AddPathsAsync(paths));
    }
#pragma warning restore CS0618

    private async Task PickFilesAsync()
    {
        if (_running || TopLevel.GetTopLevel(this) is not { } owner) return;
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择要缩放的图片",
            AllowMultiple = true,
            FileTypeFilter = [ImageFileType]
        });
        var paths = files.Select(f => f.TryGetLocalPath()).Where(p => p is not null).Cast<string>().ToArray();
        if (paths.Length > 0) await AddPathsAsync(paths);
    }

    private async Task PickOutputFolderAsync()
    {
        if (_running || TopLevel.GetTopLevel(this) is not { } owner) return;
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择输出文件夹",
            AllowMultiple = false
        });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } folder)
        {
            _customOutputDirectory = folder;
            _customFolderLabel.Text = folder;
            ToolTip.SetTip(_customFolderLabel, folder);
            OnOptionsChanged();
        }
    }

    private bool _loading;

    internal async Task AddPathsAsync(IEnumerable<string> paths, bool fromShelf = false)
    {
        if (_running || _preparing || _loading)
        {
            if (fromShelf) _controller.Main.SetStatus("当前批次还在处理中，请稍后再试。");
            return;
        }
        _loading = true;
        UpdateActionState();
        try
        {
            var collected = await Task.Run(() => ImageResizer.CollectImageFiles(paths));
            if (_running || _preparing) return;
            if (collected.Count == 0)
            {
                if (_items.Count == 0) ShowImportError("未找到支持的图片（PNG/JPG/WebP/BMP）");
                return;
            }

            var existing = new HashSet<string>(_items.Select(i => i.SourcePath), StringComparer.OrdinalIgnoreCase);
            if (fromShelf && existing.SetEquals(collected)) return;
            var toRead = collected.Where(p => fromShelf || !existing.Contains(p)).ToArray();
            if (toRead.Length == 0) return;

            var loaded = await Task.Run(() =>
            {
                var buffer = new ImageQueueItem?[toRead.Length];
                Parallel.For(0, toRead.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 4) },
                    index => buffer[index] = ImageResizer.TryReadItem(toRead[index]));
                return buffer.Where(i => i is not null).Cast<ImageQueueItem>().ToList();
            });
            if (_running || _preparing) return;
            if (loaded.Count == 0)
            {
                ShowImportError("无法读取所选图片");
                return;
            }

            if (fromShelf && _items.Count > 0)
            {
                if (TopLevel.GetTopLevel(this) is not Window owner ||
                    !await new ConfirmWindow("替换当前缩放队列？", "替换队列",
                        $"用这次选择的 {loaded.Count} 张图片替换队列中的 {_items.Count} 张。原文件和已保存的结果都会保留。")
                        .ShowDialog<bool>(owner)) return;
                _items.Clear();
            }

            // Re-check against _items in case anything changed while reading.
            var current = new HashSet<string>(_items.Select(i => i.SourcePath), StringComparer.OrdinalIgnoreCase);
            var unique = loaded.Where(item => current.Add(item.SourcePath)).ToList();
            if (unique.Count == 0) return;

            _items.AddRange(unique);
            _previewPath = unique[0].SourcePath;
            if (HasStagedInput) _destinationCombo.SelectedIndex = 1;
            else if (fromShelf && _destinationCombo.SelectedIndex == 2) _destinationCombo.SelectedIndex = 0;
            _results.Clear();
            _progress.IsVisible = false;
            _openOutput.IsVisible = false;
            RefreshQueueView();
        }
        finally { _loading = false; UpdateActionState(); }
    }

    internal ImageResizeOptions BuildOptions()
    {
        var mode = _modeIndex() == 1 ? ImageResizeMode.Dimensions : ImageResizeMode.Percentage;

        double percentage;
        var presetIdx = _percentageCombo.SelectedIndex;
        if (presetIdx >= 0 && presetIdx < PercentagePresets.Length)
            percentage = PercentagePresets[presetIdx];
        else
            percentage = double.TryParse(_percentageBox.Text, out var pct) && pct > 0 ? pct : 50;

        int? width = int.TryParse(_widthBox.Text, out var w) && w > 0 ? w : null;
        int? height = int.TryParse(_heightBox.Text, out var h) && h > 0 ? h : null;

        var format = _formatCombo.SelectedIndex switch
        {
            1 => ImageOutputFormat.Png,
            2 => ImageOutputFormat.Jpeg,
            3 => ImageOutputFormat.Webp,
            _ => ImageOutputFormat.KeepOriginal
        };

        var qualityIdx = Math.Clamp(_qualityCombo.SelectedIndex, 0, QualityValues.Length - 1);
        var quality = QualityValues[qualityIdx];

        var dest = _destinationCombo.SelectedIndex switch
        {
            1 => ImageOutputDestination.CustomFolder,
            2 => ImageOutputDestination.OverwriteOriginal,
            _ => ImageOutputDestination.Subfolder
        };

        return new ImageResizeOptions(
            Mode: mode,
            Percentage: percentage,
            TargetWidth: width,
            TargetHeight: height,
            KeepAspectRatio: _keepAspectCheck.IsChecked ?? true,
            OnlyShrink: _onlyShrinkCheck.IsChecked ?? false,
            OutputFormat: format,
            Quality: quality,
            Destination: dest,
            CustomOutputDirectory: _customOutputDirectory);
    }

    private void OnOptionsChanged()
    {
        UpdateModeVisibility();
        UpdateQualityVisibility();
        if (!_running && _results.Count > 0)
        {
            _results.Clear();
            _progress.IsVisible = false;
            UpdatePreviewLayout();
        }
        ShowDestinationHint();
        RefreshQueueEstimates();
    }

    private void ShowDestinationHint()
    {
        if (_running || _items.Count == 0 || _results.Count != 0) return;
        _status.Text = _destinationCombo.SelectedIndex switch
        {
            1 => string.IsNullOrWhiteSpace(_customOutputDirectory) ? "请选择保存目录" : "将保存到指定目录",
            2 => "开始前会再次确认覆盖原图",
            _ => $"将保存到原图旁的 {ImageResizePolicy.DefaultSubfolderName} 文件夹"
        };
    }

    // Off-screen items pick up the current options and batch status when scrolled into view.
    private void RefreshQueueEstimates()
    {
        var options = BuildOptions();
        foreach (var row in _rowDetails.Values) UpdateRow(row, options);
    }

    private void UpdateRow(QueueRow row, ImageResizeOptions options)
    {
        var item = row.Item;
        var target = ImageResizePolicy.CalculateTargetSize(item.Width, item.Height, options, item.SourcePath);
        row.Remove.IsEnabled = !_running;
        ApplyRowResult(item.SourcePath, row.Detail, $"{item.Width} × {item.Height} → {target.Width} × {target.Height}");
    }

    private void UpdateModeVisibility()
    {
        var isDimensions = _modeIndex() == 1;
        _percentageSection.IsVisible = !isDimensions;
        _dimensionsSection.IsVisible = isDimensions;
        _customPercentageRow.IsVisible = !isDimensions && _percentageCombo.SelectedIndex >= PercentagePresets.Length;
    }

    private void UpdateQualityVisibility()
    {
        // PNG is lossless; quality applies to JPEG, WebP, or KeepOriginal.
        _qualityRow.IsVisible = _formatCombo.SelectedIndex != 1;
    }

    private void OnDestinationChanged()
    {
        _customFolderRow.IsVisible = _destinationCombo.SelectedIndex == 1;
        OnOptionsChanged();
        if (!_loading && _destinationCombo.SelectedIndex == 1 && string.IsNullOrWhiteSpace(_customOutputDirectory))
            _controller.Run(PickOutputFolderAsync);
    }

    private void ShowImportError(string message)
    {
        if (_items.Count > 0) _status.Text = message;
        else { _emptyStatus.Text = message; _emptyStatus.IsVisible = true; }
    }

    private void ShowWorkspace(bool loaded)
    {
        _emptyStatus.IsVisible = false;
        var host = loaded ? _editorOptions : _emptyOptions;
        if (_sizeOptions.Parent == host) return;
        // Move the controls themselves so custom values and the last size mode
        // survive a clear, a failed import, and subsequent batches.
        if (_sizeOptions.Parent is Panel previous) previous.Children.Remove(_sizeOptions);
        _modes.IsVisible = loaded || _modeIndex() == 1;
        _divider.IsVisible = !loaded;
        _sizeOptions.Spacing = loaded ? 7 : 0;
        _shrinkRow.MinHeight = loaded ? 0 : 49;
        _percentageSection.Margin = loaded ? default : new Thickness(0, 10);
        _percentageCombo.Width = _percentageBox.Width = loaded ? double.NaN : 104;
        _percentageCombo.HorizontalAlignment = _percentageBox.HorizontalAlignment =
            loaded ? HorizontalAlignment.Stretch : HorizontalAlignment.Right;
        host.Children.Add(_sizeOptions);
        _body.Content = loaded ? _workspace : _empty;
    }

    private void RefreshQueueView()
    {
        var hasItems = _items.Count > 0;
        _headerAdd.IsVisible = hasItems;
        _headerClear.IsVisible = hasItems;
        _title.Text = hasItems ? "待处理图片" : "图片缩放";
        _queueSummary.IsVisible = hasItems;
        UpdatePreviewLayout();
        ShowWorkspace(hasItems);

        if (!hasItems)
        {
            _status.Text = "等待导入图片";
            return;
        }

        _queueSummary.Text = $"{_items.Count} 张";
        RefreshQueueEstimates();
        ShowDestinationHint();
    }

    private Border CreateRow(ImageQueueItem item)
    {
        var name = Ui.Text(item.FileName, 13);
        name.FontWeight = FontWeight.Medium;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var detail = Ui.Caption("");
        var info = new StackPanel { Spacing = 2, Children = { name, detail } };
        var remove = Ui.IconButton(IconKind.Close, $"移除 {item.FileName}", () => RemoveItem(item.SourcePath));
        var border = new Border
        {
            CornerRadius = new CornerRadius(DesignTokens.ControlRadius),
            BorderThickness = new Thickness(1),
            Child = new Grid
            {
                ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8,
                Children = { info, Ui.Column(remove, 1) }
            }
        };
        var row = new QueueRow(item, detail, remove, border, info);
        border.AttachedToVisualTree += (_, _) =>
        {
            _rowDetails[item.SourcePath] = row;
            ArrangeRow(row);
            UpdateRow(row, BuildOptions());
        };
        border.DetachedFromVisualTree += (_, _) =>
        {
            if (_rowDetails.GetValueOrDefault(item.SourcePath) == row) _rowDetails.Remove(item.SourcePath);
        };
        return border;
    }

    private void ApplyRowResult(string sourcePath, TextBlock detailBlock, string sizeText)
    {
        if (_results.TryGetValue(sourcePath, out var res))
        {
            if (res.Succeeded)
            {
                detailBlock.Text = !_running && res.OutputPath == sourcePath
                    ? $"已覆盖 · 再次缩放 {sizeText}" : $"{sizeText} · 已完成";
                detailBlock.Foreground = ReadyBrush;
            }
            else
            {
                detailBlock.Text = $"{sizeText} · 失败：{res.ErrorMessage}";
                detailBlock.Foreground = ErrorBrush;
            }
        }
        else
        {
            detailBlock.Text = sizeText;
            detailBlock.Foreground = HintBrush;
        }
    }

    private void UpdateRowResult(string sourcePath)
    {
        if (_rowDetails.TryGetValue(sourcePath, out var row))
            UpdateRow(row, BuildOptions());
    }

    internal void CancelPendingWork()
    {
        _batchCancellation?.Cancel();
        ReleasePreviews();
    }

    private void RemoveItem(string sourcePath)
    {
        if (_running || _preparing || _loading) return;
        var item = _items.FirstOrDefault(i => string.Equals(i.SourcePath, sourcePath, StringComparison.OrdinalIgnoreCase));
        if (item is not null) _items.Remove(item);
        _results.Remove(sourcePath);
        RefreshQueueView();
        UpdateActionState();
    }

    private void ClearQueue()
    {
        if (_running || _preparing || _loading) return;
        _items.Clear();
        _results.Clear();
        _progress.IsVisible = false;
        _openOutput.IsVisible = false;
        RefreshQueueView();
        UpdateActionState();
    }

    private bool HasStagedInput => _items.Any(item => _controller.Main?.Shelf.IsStaged(item.SourcePath) == true);

    private void UpdateActionState()
    {
        var canRun = _running || !_loading && _items.Count > 0;
        _actionButton.IsEnabled = canRun;
        _actionButton.Classes.Set("accent", canRun);
        _actionButton.Content = _running ? "取消缩放" : "开始缩放";
        _headerAdd.IsEnabled = !_running && !_loading;
        _headerClear.IsEnabled = !_running && !_loading;
        _enableModes(!_running);
        _percentageCombo.IsEnabled = !_running;
        _percentageBox.IsEnabled = !_running;
        _widthBox.IsEnabled = !_running;
        _heightBox.IsEnabled = !_running;
        _keepAspectCheck.IsEnabled = !_running;
        _onlyShrinkCheck.IsEnabled = !_running;
        _formatCombo.IsEnabled = !_running;
        _qualityCombo.IsEnabled = !_running;
        var staged = HasStagedInput;
        _destinationCombo.IsEnabled = !_running && !staged;
        ToolTip.SetTip(_destinationCombo, staged ? "暂存素材必须保存到指定目录，退出后仍可使用。" : null);
    }

    private async Task ExecuteOrCancelAsync()
    {
        if (_running)
        {
            _batchCancellation?.Cancel();
            return;
        }

        if (_preparing || _loading || _items.Count == 0) return;

        _preparing = true;
        _actionButton.IsEnabled = false;
        ImageResizeOptions options;
        try
        {
            options = BuildOptions();
            if (options.Destination == ImageOutputDestination.CustomFolder && string.IsNullOrWhiteSpace(options.CustomOutputDirectory))
            {
                await PickOutputFolderAsync();
                options = BuildOptions();
                if (string.IsNullOrWhiteSpace(options.CustomOutputDirectory)) return;
            }

            if ((HasStagedInput && options.Destination != ImageOutputDestination.CustomFolder) ||
                (options.Destination == ImageOutputDestination.CustomFolder && options.CustomOutputDirectory is { } output &&
                    _controller.Main?.Shelf.IsStaged(output) == true))
            {
                _status.Text = "请指定暂存目录以外的保存位置。";
                return;
            }
            if (options.Destination == ImageOutputDestination.OverwriteOriginal)
            {
                if (TopLevel.GetTopLevel(this) is not Window owner) return;
                var confirmed = await new ConfirmWindow(
                    "覆盖原文件？",
                    "覆盖原文件",
                    $"将直接替换选中的 {_items.Count} 张原图，无法撤销。",
                    destructive: true).ShowDialog<bool>(owner);
                if (!confirmed) return;
            }
        }
        finally
        {
            _preparing = false;
            if (!_running) UpdateActionState();
        }

        _running = true;
        _controller.Main?.ReportProgress(MainPage.ImageResizer, 0);
        _results.Clear();
        _openOutput.IsVisible = false;
        _progress.Value = 0;
        _progress.IsVisible = true;
        _status.Text = $"正在缩放 0 / {_items.Count}…";
        UpdateActionState();
        RefreshQueueView();

        using var cts = _batchCancellation = new CancellationTokenSource();
        try
        {
            var progress = new Progress<ImageBatchProgress>(p =>
            {
                if (_batchCancellation != cts) return;
                _results[p.LastResult.SourcePath] = p.LastResult;
                _progress.Value = _results.Count * 100.0 / p.Total;
                _controller.Main?.ReportProgress(MainPage.ImageResizer, (int)_progress.Value);
                _status.Text = $"正在缩放 {_results.Count} / {p.Total}…";
                UpdateRowResult(p.LastResult.SourcePath);
            });

            var results = await ImageResizer.ResizeBatchAsync(_items.ToArray(), options, progress, cts.Token);
            foreach (var result in results) _results[result.SourcePath] = result;
            _progress.Value = 100;
            var succeeded = results.Count(r => r.Succeeded);
            var failed = results.Count - succeeded;
            var firstOut = results.FirstOrDefault(r => r.Succeeded && r.OutputPath is not null)?.OutputPath;
            _lastOutputDirectory = firstOut is not null ? System.IO.Path.GetDirectoryName(firstOut) : null;
            _openOutput.IsVisible = _lastOutputDirectory is not null;

            _status.Text = failed == 0
                ? $"已完成 {succeeded} 张图片缩放"
                : $"完成 {succeeded} 张，失败 {failed} 张";
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        finally
        {
            _batchCancellation = null;
            _running = false;
            _controller.Main?.ReportProgress(MainPage.ImageResizer, null);
            _controller.Main?.Shelf.AddResized(_results.Values.ToArray());
            // A later cancellation does not undo images that have already replaced their source.
            if (options.Destination == ImageOutputDestination.OverwriteOriginal)
            {
                for (var i = 0; i < _items.Count; i++)
                {
                    var item = _items[i];
                    if (_results.TryGetValue(item.SourcePath, out var result) && result.Succeeded &&
                        result.OutputPath == item.SourcePath && result.TargetSize is { } size)
                        _items[i] = item with { Width = size.Width, Height = size.Height, FileSizeBytes = result.OutputBytes, NeedsOrientation = false };
                }
            }
            UpdateActionState();
            RefreshQueueView();
            if (cts.IsCancellationRequested) _status.Text = "已取消缩放";
        }
    }

    private void OpenLastOutputFolder()
    {
        if (string.IsNullOrWhiteSpace(_lastOutputDirectory) || !Directory.Exists(_lastOutputDirectory)) return;
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(_lastOutputDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _status.Text = $"无法打开输出文件夹：{ex.Message}";
        }
    }
}
