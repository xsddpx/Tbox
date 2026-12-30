using Avalonia.Controls;
using Tbox.Core;
using Tbox.Desktop.Models;

namespace Tbox.Desktop.Views;

internal sealed partial class ShelfView
{
    private const string Full = "暂存台已满（200 项）。请先移除部分素材，原文件会保留。";

    private static bool Supports(ShelfItem item, ShelfAction action) => action switch
    {
        ShelfAction.Pin => item.CanPin,
        ShelfAction.Translate => item.Kind == ShelfKind.Text,
        ShelfAction.Annotate or ShelfAction.Recognize => item.Kind == ShelfKind.Image,
        ShelfAction.Resize => item.CanResize,
        ShelfAction.Video or ShelfAction.Animation or ShelfAction.Grid or ShelfAction.Trim or ShelfAction.Frame => item.CanConvert,
        _ => true
    };

    internal async Task RunToolAsync(ShelfAction action, bool fromTools = false)
    {
        if (_disposed) return;
        var tool = ShelfTools.Get(action);
        if (tool.RequiresCapture && !_controller.Settings.ScreenPasteEnabled)
        {
            _controller.ShowMain(MainPage.Capture);
            return;
        }
        var item = _private ? null : Session.Current;
        switch (action)
        {
            case ShelfAction.Capture: await _controller.CaptureAsync(); return;
            case ShelfAction.Long: await _controller.LongCaptureAsync(); return;
            case ShelfAction.Record: await _controller.RecordRegionAsync(); return;
            case ShelfAction.PastePin: await _controller.PinClipboardAsync(); return;
            case ShelfAction.Models: _owner.OpenModelSettings(); return;
            case ShelfAction.Library: _owner.ShowShelf(); Show(Display.Grid); return;
            case ShelfAction.Shortcuts: _owner.ShowShelf(); Show(Display.Shortcuts); return;
            case ShelfAction.Paste: _owner.ShowShelf(); await PasteAsync(); return;
            case ShelfAction.Import: _owner.ShowShelf(); Show(Display.Add); return;
            case ShelfAction.Text: _owner.ShowShelf(); Edit(null); return;
            case ShelfAction.Translate:
                if (!fromTools && item?.Text is { } value) await _owner.PrepareTranslationAsync(value, item.Id);
                else _owner.Navigate(MainPage.Translation);
                return;
            case ShelfAction.Resize when fromTools:
            case ShelfAction.Video when fromTools:
                _owner.Navigate(tool.Page!.Value);
                return;
        }
        if (tool.Page is { } page && action is not (ShelfAction.Resize or ShelfAction.Video))
        {
            _owner.Navigate(page);
            return;
        }
        if (item is null || !Supports(item, action))
        {
            if (action == ShelfAction.Recognize && (_private || !Session.Items.Any(i => Supports(i, action))))
            {
                _owner.ShowShelf();
                Show(Display.Ocr);
                return;
            }
            _owner.ShowShelf();
            _choosing = action;
            Show(Display.Grid);
            return;
        }
        switch (action)
        {
            case ShelfAction.Video or ShelfAction.Grid or ShelfAction.Animation or ShelfAction.Trim or ShelfAction.Frame:
                await VideoAsync(item, action);
                break;
            case ShelfAction.Resize:
                await ResizeAsync([item]);
                break;
            case ShelfAction.Pin or ShelfAction.Annotate or ShelfAction.Recognize:
                using (var picture = await PictureAsync(item))
                {
                    if (_disposed || _private || !_enabled) return;
                    if (action == ShelfAction.Pin)
                    {
                        await _controller.PinPictureAsync(picture);
                        if (!_disposed && _enabled && _controller.Settings.ShelfCollapseAfterPin && _owner.IsVisible)
                        {
                            _owner.ShowShelf();
                            _owner.CollapseToBar();
                        }
                    }
                    else if (action == ShelfAction.Annotate) _controller.AnnotateFromShelf(picture, item.Id);
                    else _controller.ShowOcr(picture, false, takeOwnership: false, parent: item.Id);
                }
                break;
        }
    }

    private async Task ResizeAsync(IReadOnlyList<ShelfItem> items)
    {
        if (items.Count == 0 || items.Any(item => !item.CanResize)) return;
        var paths = new List<string>();
        foreach (var item in items) paths.Add(await PathForTransferAsync(item));
        if (_disposed || _private || !_owner.IsVisible || _owner.ToolsOpen || _owner.CurrentPage != MainPage.Shelf) return;
        _owner.Navigate(MainPage.ImageResizer);
        await _owner.ImageResizer.AddPathsAsync(paths, fromShelf: true);
    }

    private async Task VideoAsync(ShelfItem item, ShelfAction action, bool play = false)
    {
        if (item.FilePath is not { } path) return;
        _owner.Navigate(MainPage.VideoConverter);
        var format = action switch
        {
            ShelfAction.Animation => RecordingExportFormat.WebP,
            ShelfAction.Trim => RecordingExportFormat.Mp4,
            _ => RecordingExportFormat.ContactSheet
        };
        var converter = _owner.Converter;
        if (converter.Editor is not { } previous || previous.ShelfParent != item.Id || (!play && previous.Format != format))
            await converter.ImportAsync(path, format, item.Id);
        if (converter.Editor is not { } editor || editor.ShelfParent != item.Id || _owner.CurrentPage != MainPage.VideoConverter || !_owner.IsVisible) return;
        if (action == ShelfAction.Frame) _owner.SetStatus("拖动播放头定位画面，再点「提取单帧」加入暂存台。");
        if (!play) return;
        await editor.PlaybackInitialization;
        if (converter.Editor == editor && _owner.CurrentPage == MainPage.VideoConverter && _owner.IsVisible)
            await editor.TogglePlaybackAsync();
    }

    internal void AddCapture(string path)
    {
        if (_disposed || !_enabled) return;
        if (Session.AddFile(path, capture: true) is null) throw new InvalidOperationException(Full);
        ShowResult();
    }

    internal void CaptureSaved(string path)
    {
        if (_disposed || !_enabled) return;
        if (Session.AddFile(path, capture: true) is null)
        {
            _owner.SetStatus("截图已保存。暂存台已满，可在「截图与贴图」中查看。");
            return;
        }
        if (Active && _display is Display.Cards or Display.Grid) Draw();
        _owner.RefreshBar();
    }

    internal bool AddText(string value, string name = "文字片段", Guid? parent = null)
    {
        if (_disposed || string.IsNullOrWhiteSpace(value)) return false;
        if (Session.AddText(value, name, parent) is null) { _owner.SetStatus(Full); return false; }
        var pending = _choosing;
        ShowResult();
        if (pending is { } action && Session.Current is { } selected && Supports(selected, action))
            _controller.Run(() => RunToolAsync(action));
        return true;
    }

    private void ShowResult()
    {
        if (_disposed || _controller.IsQuitting) return;
        _display = Display.Cards; _choosing = null; _selected.Clear();
        if (Active) Draw(); else _controller.ShowMain(MainPage.Shelf);
    }

    internal async Task AddPictureAsync(Picture picture, string name, Guid? parent, bool fromConverter = false)
    {
        if (Session.Available == 0) throw new InvalidOperationException(Full);
        var token = _lifetime.Token;
        var path = TemporaryPath(name);
        await Task.Run(async () =>
        {
            var png = picture.Png;
            await File.WriteAllBytesAsync(path, png, token);
        }, token);
        token.ThrowIfCancellationRequested();
        var reveal = !fromConverter || ConverterInFront;
        if (Session.AddFile(path, parent: parent, temporary: true, name: name, select: reveal) is null)
            throw new InvalidOperationException(Full);
        PresentResult(reveal);
    }

    private bool ConverterInFront => _owner.IsVisible && !_owner.ToolsOpen && _owner.CurrentPage == MainPage.VideoConverter &&
        _owner.WindowState != WindowState.Minimized;

    // A background export must not interrupt a different tool, an edit or a collapsed window.
    private void PresentResult(bool reveal)
    {
        if (reveal) ShowResult();
        else
        {
            if (Active && _display is Display.Cards or Display.Grid) Draw();
            if (_owner.IsVisible) _owner.SetStatus("已加入暂存台。");
            _owner.RefreshBar();
        }
    }

    internal async Task AddExportAsync(string file, string name, Guid? parent, bool temporary, CancellationToken cancellationToken = default,
        bool fromRecording = false)
    {
        if (Session.Available == 0)
        {
            if (temporary) throw new InvalidOperationException(Full);
            _owner.SetStatus("已保存，暂存台已满，未添加卡片。");
            return;
        }
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        var token = cancel.Token;
        var path = temporary ? TemporaryPath(name) : file;
        if (temporary) await RecordingExporter.SaveAtomicallyAsync(file, path, token);
        var animated = await Task.Run(() => ShelfMedia.IsAnimatedWebP(path), token);
        token.ThrowIfCancellationRequested();
        var reveal = temporary && (fromRecording || ConverterInFront);
        if (Session.AddFile(path, parent: parent, temporary: temporary, name: name, animated: animated,
                select: reveal || ConverterInFront || fromRecording) is null)
            throw new InvalidOperationException(Full);
        PresentResult(reveal);
    }

    internal bool IsStaged(string path)
    {
        if (_workspace is null) return false;
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return string.Equals(full, _workspace.SessionDirectory, StringComparison.OrdinalIgnoreCase) ||
            full.StartsWith(_workspace.SessionDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    internal void AddResized(IReadOnlyList<ImageResizeItemResult> results)
    {
        if (_disposed) return;
        var missing = 0;
        foreach (var result in results)
        {
            if (!result.Succeeded || result.OutputPath is not { } path) continue;
            var source = _staged.TryGetValue(result.SourcePath, out var staged) ? Session.Get(staged) : Session.Find(result.SourcePath);
            if (source is null) continue;
            if (Session.AddFile(path, parent: source.Id, animated: source.Kind == ShelfKind.Animation && path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase)) is null)
                missing++;
        }
        if (missing > 0) _owner.SetStatus($"暂存台已满，另有 {missing} 个结果已保存在所选目录。");
        if (Active && _display is Display.Cards or Display.Grid) { Suspend(); Open(); }
        _owner.RefreshBar();
    }

    internal async Task<bool> ConfirmExitAsync()
    {
        if (_disposed || (!Session.HasUnsavedItems && !HasDraft)) return true;
        _controller.ShowMain(MainPage.Shelf);
        if (HasDraft && _display != Display.Editor) Show(Display.Editor);
        return await new ConfirmWindow("暂存台里有未另存的素材，仍要退出？", "放弃并退出",
            "退出会清除暂存的图片、视频和文字。返回后可在「更多操作」中另存为，已有文件不会被删除。", destructive: true)
            .ShowDialog<bool>(_owner);
    }
}
