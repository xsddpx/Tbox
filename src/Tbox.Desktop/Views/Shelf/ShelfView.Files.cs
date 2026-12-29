using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Tbox.Core;
using Tbox.Desktop.Models;

namespace Tbox.Desktop.Views;

internal sealed partial class ShelfView
{
    private RecordingWorkspace? _workspace;
    private bool _dragging;
    private readonly Dictionary<string, Guid> _staged = new(StringComparer.Ordinal);
    private string TemporaryPath(string name)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _workspace ??= new RecordingWorkspace();
        var directory = Path.Combine(_workspace.SessionDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, Path.GetFileName(name));
    }

    private void WireDrop(Control control)
    {
        DragDrop.SetAllowDrop(control, true);
        control.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            if (_editor is not null) return;
            var supported = !_dragging && (e.DataTransfer.Formats.Contains(DataFormat.File) ||
                e.DataTransfer.Formats.Contains(DataFormat.Text));
            e.DragEffects = supported ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        });
        control.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (_dragging || _editor is not null) return;
            e.Handled = true;
            var paths = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray();
            if (paths is { Length: > 0 }) _controller.Run(() => ImportAsync(paths));
            else if (e.DataTransfer.TryGetText() is { } value) AddText(value);
        });
    }

    private void WireDrag(Control control, ShelfItem item)
    {
        Point? start = null;
        control.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(control).Properties.IsLeftButtonPressed) start = e.GetPosition(control);
        }, RoutingStrategies.Tunnel);
        control.PointerCaptureLost += (_, _) => start = null;
        control.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (_dragging || start is not { } origin || !e.GetCurrentPoint(control).Properties.IsLeftButtonPressed ||
                ((Vector)(e.GetPosition(control) - origin)).Length < 7) return;
            start = null;
            _dragging = true;
            _controller.Run(async () =>
            {
                try
                {
                    var data = new DataTransfer();
                    if (item.Text is { } text) data.Add(DataTransferItem.CreateText(text));
                    else
                    {
                        var path = await PathForTransferAsync(item);
                        var file = await _owner.StorageProvider.TryGetFileFromPathAsync(new Uri(path));
                        if (file is null) throw new IOException("文件已移动或不可读取。");
                        data.Add(DataTransferItem.CreateFile(file));
                    }
                    if (Active && !_private) await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Copy);
                }
                finally { Dispatcher.UIThread.Post(() => _dragging = false); }
            });
        }, RoutingStrategies.Tunnel);
    }

    private async Task PickAsync()
    {
        var selection = await _owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "添加到暂存台",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("图片、视频与动图")
            {
                Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp", "*.gif", "*.mp4", "*.mov", "*.m4v", "*.webm", "*.mkv", "*.avi"],
                AppleUniformTypeIdentifiers = ["public.image", "public.movie", "public.video", "org.webmproject.webp", "org.matroska.mkv"]
            }, FilePickerFileTypes.All]
        });
        if (selection.Count > 0) await ImportAsync(selection.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray());
    }

    private async Task PickDirectoryAsync()
    {
        var folders = await _owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "选择图片文件夹", AllowMultiple = true });
        if (folders.Count > 0) await ImportAsync(folders.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray());
    }

    internal async Task ImportAsync(IReadOnlyList<string> paths)
    {
        var token = _lifetime.Token;
        var (files, folders) = await Task.Run(() =>
        {
            List<(string Path, bool Animated)> list = [];
            List<string> dirs = [];
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (Directory.Exists(path)) { dirs.Add(path); continue; }
                    if (list.Count < ShelfSession.Capacity && ShelfItem.Classify(path) is not null && File.Exists(path))
                        list.Add((path, ShelfMedia.IsAnimatedWebP(path)));
                }
                catch (Exception error) when (error is UnauthorizedAccessException or IOException or ArgumentException) { }
            }
            return (list, dirs);
        }, token);
        token.ThrowIfCancellationRequested();
        ShelfItem? first = null;
        var accepted = 0;
        foreach (var (path, animated) in files)
        {
            var added = Session.AddFile(path, animated: animated, select: false);
            if (added is null) continue;
            accepted++; first ??= added;
        }
        if (first is not null) Session.Select(first.Id);
        if (folders.Count > 0)
        {
            _owner.Navigate(MainPage.ImageResizer);
            await _owner.ImageResizer.AddPathsAsync([.. folders, .. files.Select(f => f.Path)], fromShelf: true);
            return;
        }
        if (first is null)
        {
            _owner.SetStatus(Session.Available == 0 ? Full : "请选择本地图片、视频、动图或图片文件夹。");
            return;
        }
        var pending = _choosing;
        Home();
        if (accepted < paths.Count) _owner.SetStatus($"已接收 {accepted} 项，其余文件不可读取、不支持或已超出容量。");
        if (Active && pending is { } action) await RunToolAsync(action);
    }

    internal async Task PasteAsync()
    {
        var clipboard = _owner.Clipboard ?? throw new InvalidOperationException("系统剪贴板不可用。");
        var result = await ClipboardReader.ReadAsync<object>([
            async () =>
            {
                var files = await clipboard.TryGetFilesAsync();
                var paths = files?.Select(f => f.TryGetLocalPath()).OfType<string>().ToArray();
                return paths is { Length: > 0 } ? paths : null;
            },
            async () =>
            {
                using var image = await clipboard.TryGetBitmapAsync();
                return image is null ? null : Picture.FromBitmap(image);
            },
            async () => await clipboard.TryGetTextAsync()
        ], _lifetime.Token);
        switch (result)
        {
            case string[] paths: await ImportAsync(paths); break;
            case Picture image:
                var pending = _choosing;
                using (image) await AddPictureAsync(image, "剪贴板图片.png", null);
                if (Active && pending is { } action) await RunToolAsync(action);
                break;
            case string text when !string.IsNullOrWhiteSpace(text): AddText(text); break;
            default: _owner.SetStatus("剪贴板中没有可以添加的图片、文件或文字。"); break;
        }
    }

    // Materialise a checked snapshot for external drag or the resize queue. The cache
    // cannot be modified by an output destination or changed after the receipt check.
    private async Task<string> PathForTransferAsync(ShelfItem item)
    {
        if (item.FilePath is not { } path) throw new InvalidOperationException("此素材没有对应文件。");
        if (!item.Capture)
        {
            if (!File.Exists(path)) throw new IOException("文件已移动或不可读取。");
            return path;
        }
        var token = _lifetime.Token;
        var cache = _controller.Cache;
        var previous = _staged.FirstOrDefault(pair => pair.Value == item.Id).Key;
        var (snapshot, reuse) = await Task.Run(() =>
        {
            var bytes = cache.ReadCapture(path);
            if (previous is not null)
            {
                try
                {
                    if (new FileInfo(previous).Length == bytes.Length && File.ReadAllBytes(previous).AsSpan().SequenceEqual(bytes))
                        return (bytes, true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            return (bytes, false);
        }, token);
        token.ThrowIfCancellationRequested();
        if (!ReferenceEquals(cache, _controller.Cache)) throw new InvalidOperationException("截图保存位置已变更。");
        if (reuse) return previous!;
        if (previous is not null) _staged.Remove(previous);
        var target = TemporaryPath(item.Name);
        await File.WriteAllBytesAsync(target, snapshot, token);
        _staged[target] = item.Id;
        return target;
    }

    private async Task<Picture> PictureAsync(ShelfItem item)
    {
        if (item.Text is { } text) return DesktopController.RenderText(text);
        if (item.Capture) return await _controller.LoadCachedPictureAsync(item.FilePath!);
        var token = _lifetime.Token;
        var image = await Task.Run(() => ShelfMedia.PreviewAsync(item, _controller.Cache, int.MaxValue, token), token);
        return image.Picture;
    }

    private async Task PreviewAsync(ShelfItem item)
    {
        if (item.CanConvert) { await VideoAsync(item, ShelfAction.Video, play: true); return; }
        if (item.Capture) { await _controller.OpenCachedAsync(item.FilePath!); return; }
        if (item.Text is not null) { Edit(item); return; }
        var image = await PictureAsync(item);
        if (!Active || _private) { image.Dispose(); return; }
        _controller.ShowShelfImage(image, item.Id);
    }

    private async Task CopyAsync(ShelfItem item)
    {
        var clipboard = _owner.Clipboard ?? throw new InvalidOperationException("系统剪贴板不可用。");
        if (item.Text is { } value) await clipboard.SetTextAsync(value);
        else if (item.CanConvert)
        {
            var file = await _owner.StorageProvider.TryGetFileFromPathAsync(new Uri(await PathForTransferAsync(item)));
            if (file is null) throw new IOException("文件已移动或不可读取。");
            var data = new DataTransfer();
            data.Add(DataTransferItem.CreateFile(file));
            await clipboard.SetDataAsync(data);
        }
        else
        {
            using var image = await PictureAsync(item);
            await _controller.CopyAsync(image);
            return;
        }
        if (OperatingSystem.IsWindows()) await clipboard.FlushAsync();
        _owner.SetStatus(item.Text is null ? "已复制文件。" : "已复制文字。");
    }

    private async Task SaveAsync(ShelfItem item)
    {
        var extension = item.Kind == ShelfKind.Text ? ".txt" : Path.GetExtension(item.Name);
        var target = await _owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "保存素材",
            SuggestedFileName = item.Kind == ShelfKind.Text && item.FilePath is null ? item.Name + extension : item.Name,
            DefaultExtension = extension.TrimStart('.'),
            ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType(extension.ToUpperInvariant()) { Patterns = ["*" + extension] }]
        });
        if (target?.TryGetLocalPath() is not { } path) return;
        if (Session.Find(path) is not null || IsStaged(path))
            throw new InvalidOperationException("请选择其他名称，暂存台中的素材将保留。");
        var token = _lifetime.Token;
        if (item.Text is { } value)
            await AtomicFile.WriteAsync(path, (output, cancel) => output.WriteAsync(System.Text.Encoding.UTF8.GetBytes(value), cancel).AsTask(), token);
        else await RecordingExporter.SaveAtomicallyAsync(await PathForTransferAsync(item), path, token);
        Session.MarkSaved(item.Id, path);
        Home();
        _owner.SetStatus("已保存到 " + path);
    }
}
