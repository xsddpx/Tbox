using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Tbox.Core;
using Tbox.Desktop.Models;
using Tbox.Desktop.Platform;


namespace Tbox.Desktop.Views;

internal sealed class VideoConverterView : UserControl
{
    private readonly DesktopController _controller;
    private readonly Func<Task> _savedRecording;
    private readonly ContentControl _body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly TextBlock _status = Ui.Description("");
    private readonly Button? _restart;
    private readonly Button _choose;
    private readonly Control _empty;
    private readonly MediaImportArea _drop;
    private readonly Action<bool> _enableFormats;
    private RecordingExportFormat? _preferredFormat;
    private CancellationTokenSource? _importCancellation;
    private Task _importTask = Task.CompletedTask;
    private bool _busy, _closing;
    private bool _reading;
    internal VideoConversionEditor? Editor { get; private set; }

    internal VideoConverterView(DesktopController controller, Func<Task>? savedRecording = null, Func<Task>? restartRecording = null)
    {
        _controller = controller;
        _savedRecording = savedRecording ?? (() => Task.CompletedTask);
        _choose = Ui.Primary("选择文件", () => controller.Run(PickAsync), "选择文件…");
        _choose.HorizontalAlignment = HorizontalAlignment.Center;
        var title = Ui.Text("视频转换", DesignTokens.PageTitle); title.FontWeight = FontWeight.SemiBold; title.VerticalAlignment = VerticalAlignment.Center;
        var header = new Grid { ColumnDefinitions = new("*,Auto"), MinHeight = 34,
            Margin = new Thickness(0, 0, 0, 13), Children = { Ui.WindowDragRegion(title) } };
        if (restartRecording is not null)
        {
            _restart = Ui.Button("重新录屏", () => controller.Run(restartRecording));
            _restart.Content = Ui.Row(new LineIcon(IconKind.Record) { Width = 16, Height = 16 }, new TextBlock { Text = "重新录屏" });
            header.Children.Add(Ui.Column(_restart, 1));
        }
        var standalone = restartRecording is null;
        var names = standalone ? VideoConversionEditor.ConverterFormatNames : VideoConversionEditor.RecordingFormatNames;
        var choices = standalone ? VideoConversionEditor.ConverterFormats : VideoConversionEditor.RecordingFormats;
        _drop = new MediaImportArea(IconKind.Film, "拖入视频或动图", "MP4、MOV、WebM、GIF、WebP 等", _choose);
        var formats = Ui.Segmented(names, 0, i => _preferredFormat = choices[i], out _, out _enableFormats, equalWidth: true);
        formats.Padding = new Thickness(4, 6);
        formats.Margin = new Thickness(0, 7, 0, 0);
        _empty = _drop.WithOptions("导出格式", formats);
        _body.Content = _empty;
        _status.IsVisible = false;
        Grid.SetRow(_body, 1); Grid.SetRow(_status, 2);
        var layout = new Grid { RowDefinitions = new("Auto,*,Auto"), Children = { header, _body, _status } };
        Content = layout;
        Loaded += (_, _) => Editor?.Start();
        DragDrop.SetAllowDrop(layout, true);
        layout.AddHandler(DragDrop.DragOverEvent, OnDragOver);
        layout.AddHandler(DragDrop.DragLeaveEvent, (_, _) => _drop.Highlight(false));
        layout.AddHandler(DragDrop.DropEvent, OnDrop);
    }

#pragma warning disable CS0618 // Avalonia 11's routed drag event still exposes IDataObject.
    private void OnDragOver(object? sender, DragEventArgs args)
    {
        var canDrop = !_busy && !_closing && args.Data.Contains(DataFormats.Files);
        args.DragEffects = canDrop ? DragDropEffects.Copy : DragDropEffects.None;
        _drop.Highlight(canDrop);
        args.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs args)
    {
        _drop.Highlight(false);
        args.Handled = true;
        if (!_busy && !_closing && args.Data.GetFiles()?.FirstOrDefault()?.TryGetLocalPath() is { } path)
            _controller.Run(() => ImportAsync(path));
    }
#pragma warning restore CS0618

    internal static Grid Workspace(Control media, Control export) => new()
    {
        ColumnDefinitions =
        [
            new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
            new ColumnDefinition { Width = new GridLength(.61, GridUnitType.Star), MinWidth = 206, MaxWidth = 320 }
        ],
        ColumnSpacing = 12,
        Children = { media, Ui.Column(export, 1) }
    };

    internal static Grid ResizableWorkspace(Control media, Control export)
    {
        var splitter = new GridSplitter { Width = 12, HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch, Background = Brushes.Transparent,
            ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
        AutomationProperties.SetName(splitter, "调整视频与导出设置宽度");
        ToolTip.SetTip(splitter, "拖动调整面板宽度");
        var grip = new Border { Width = 3, Height = 40, CornerRadius = new CornerRadius(2),
            Background = DesignTokens.Paint(DesignTokens.DropStroke), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        return new Grid
        {
            ColumnDefinitions = [new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 250 },
                new ColumnDefinition { Width = new GridLength(12) },
                new ColumnDefinition { Width = new GridLength(.25, GridUnitType.Star), MinWidth = 206, MaxWidth = 760 }],
            Children = { media, Ui.Column(splitter, 1), Ui.Column(grip, 1), Ui.Column(export, 2) }
        };
    }

    private async Task PickAsync()
    {
        if (_busy || _closing || TopLevel.GetTopLevel(this) is not { } owner) return;
        SetBusy(true);
        IReadOnlyList<IStorageFile> files;
        try
        {
            files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "导入视频或动图", AllowMultiple = false, FileTypeFilter = [VideoConversionSource.FileType]
            });
        }
        finally { SetBusy(false); }
        if (files.FirstOrDefault() is not { } file) return;
        if (file.TryGetLocalPath() is { } path) await ImportAsync(path);
        else SetStatus("请选择本地文件。");
    }

    internal Task ImportAsync(string path, RecordingExportFormat? format = null, Guid? parent = null)
    {
        if (_busy || _closing)
        {
            if (parent.HasValue) SetStatus("请等待当前任务完成，再切换素材。");
            return Task.CompletedTask;
        }
        _importTask = ImportCoreAsync(path, format, parent);
        return _importTask;
    }

    private async Task ImportCoreAsync(string path, RecordingExportFormat? format, Guid? parent)
    {
        SetBusy(true);
        _reading = true;
        if (Editor is { } current) current.IsEnabled = false;
        SetStatus("正在读取素材…");
        using var cancellation = _importCancellation = new CancellationTokenSource();
        RecordingWorkspace? workspace = null;
        try
        {
            workspace = new RecordingWorkspace();
            var source = await VideoConversionSource.OpenAsync(path, workspace, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (!await RemoveAsync()) { SetStatus(""); return; }
            if (_closing) return;
            SetSource(workspace, source, format, parent);
            workspace = null;
            SetStatus("");
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            AppLog.Write("视频转换导入：" + error.Message);
            SetStatus(error is InvalidDataException ? error.Message : "无法读取该素材。请检查文件格式或尝试其他文件。");
        }
        finally
        {
            workspace?.Dispose();
            _importCancellation = null;
            _reading = false;
            if (Editor is { } active) active.IsEnabled = true;
            SetBusy(false);
        }
    }

    internal void SetSource(RecordingWorkspace workspace, VideoConversionSource source,
        RecordingExportFormat? format = null, Guid? parent = null)
    {
        Editor = new VideoConversionEditor(_controller, workspace, source, () => _controller.Run(async () =>
        {
            if (!_busy) await RemoveByUserAsync();
        }), _savedRecording, format ?? _preferredFormat, parent);
        Editor.BusyChanged += SetBusy;
        _body.Content = Editor;
        if (this.IsLoaded) Editor.Start();
    }

    internal void Start() => Editor?.Start();
    internal void Pause() => Editor?.Pause();

    private async Task RemoveByUserAsync()
    {
        SetBusy(true);
        try { if (await RemoveAsync()) SetStatus(""); }
        finally { SetBusy(false); }
    }

    private async Task<bool> RemoveAsync()
    {
        if (Editor is not { } editor) return true;
        if (TopLevel.GetTopLevel(this) is Window owner && !await editor.ConfirmDiscardAsync(owner, false)) return false;
        await editor.ReleaseAsync(() => { _body.Content = _empty; Editor = null; });
        return true;
    }

    internal async Task<bool> RequestCloseAsync(Window owner, bool discard, Action detach)
    {
        if (Editor is { } existing && !await existing.ConfirmDiscardAsync(owner, discard)) return false;
        _closing = true;
        _importCancellation?.Cancel();
        await _importTask;
        if (Editor is { } editor) await editor.ReleaseAsync(() => { detach(); Editor = null; });
        else detach();
        return true;
    }

    private void SetStatus(string status) { _status.Text = status; _status.IsVisible = status.Length > 0; }
    private void SetBusy(bool busy)
    {
        _busy = busy || _reading;
        _choose.IsEnabled = !_busy && !_closing;
        _enableFormats(_choose.IsEnabled);
        if (_restart is not null) _restart.IsEnabled = _choose.IsEnabled;
    }
}
