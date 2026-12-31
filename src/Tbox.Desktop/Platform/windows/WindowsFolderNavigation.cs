#if WINDOWS
using Tbox.Core;

namespace Tbox.Desktop.Platform;

internal sealed class WindowsFolderNavigation(WindowsFolderPicker picker, WindowsPlatformServices platform,
    Func<nint>? observedForeground = null) : IFolderNavigation
{
    // Only affects passive observation. Navigation always rechecks the real foreground.
    private readonly Func<nint> _observedForeground = observedForeground ?? NativeMethods.GetForegroundWindow;
    private readonly ExplorerFolderTracker _tracker = new();
    private readonly SemaphoreSlim _navigation = new(1);
    public string CurrentDirectory => _tracker.CurrentFolder;
    public bool HasPermission => true;
    public bool RequestPermission() => true;
    public void Start() => _tracker.Start();
    public void Stop() => _tracker.Stop();
    public async Task<FolderDialogTarget?> FindDialogAsync(long? retainedTarget, nint activeBar, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var foreground = _observedForeground();
        if (retainedTarget is { } current && (foreground == current || activeBar != 0 && foreground == activeBar))
            return ReadTrackedDialog(current, activeBar);
        if (!FileDialogNavigator.IsDialogWindow(foreground)) return null;
        var thread = NativeMethods.GetWindowThreadProcessId(foreground, out var process);
        if (!FileDialogNavigator.HasDialogFocus(foreground, thread)) return null;

        // Opening an out-of-process picker and assigning its initial focus
        // are separate steps. Leave it alone until both have settled.
        await Task.Delay(180, cancellationToken);
        if (_observedForeground() != foreground ||
            NativeMethods.GetWindowThreadProcessId(foreground, out var owner) != thread || owner != process ||
            !FileDialogNavigator.HasDialogFocus(foreground, thread) || !IsDialog(foreground)) return null;
        var placement = ReadPlacement(foreground);
        if (placement is not null)
            AppLog.Write($"File-dialog observation started. PID={process}, TID={thread}.");
        return placement;
    }

    public IDisposable? WatchDialog(long target, Action<FolderDialogChange> changed) =>
        WindowsDialogObservation.TryStart((nint)target, changed);

    public FolderDialogTarget? ReadTrackedDialog(long target, nint activeBar)
    {
        var window = (nint)target;
        var foreground = _observedForeground();
        return (foreground == window || activeBar != 0 && foreground == activeBar) &&
            FileDialogNavigator.IsDialogWindow(window) && NativeMethods.IsWindowVisible(window) &&
            NativeMethods.IsWindowEnabled(window) ? ReadPlacement(window) : null;
    }

    private FolderDialogTarget? ReadPlacement(nint target)
    {
        try
        {
            return new(target, platform.GetWindowPlacement(target), platform.GetWorkArea(target),
                platform.DesktopUnitsPerDip(target));
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    public Task<IReadOnlyList<string>> GetOpenFoldersAsync(CancellationToken cancellationToken) =>
        Task.FromResult(_tracker.ReadOpenFolders(cancellationToken));

    public Task<IReadOnlyList<string>> SearchFoldersAsync(string query, CancellationToken cancellationToken) =>
        Task.Run(() => WindowsFolderIndex.Search(query, cancellationToken), cancellationToken);

    public async Task<bool> RestoreDialogAsync(long target, nint activeBar, CancellationToken cancellationToken)
    {
        var window = (nint)target;
        if (!IsDialog(window)) return false;
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground == window) return true;
        if (activeBar == 0 || foreground != activeBar) return false;
        if (!await Task.Run(() => FileDialogNavigator.IsResponsive(window), cancellationToken))
        {
            AppLog.Write("File-dialog restore skipped because the target did not respond.");
            return false;
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (NativeMethods.GetForegroundWindow() != activeBar || !IsDialog(window) ||
            !NativeMethods.SetForegroundWindow(window)) return false;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            if (NativeMethods.GetForegroundWindow() == window &&
                FileDialogNavigator.HasDialogFocus(window, NativeMethods.GetWindowThreadProcessId(window, out _)))
                return IsDialog(window);
            await Task.Delay(15, cancellationToken);
        }
        return false;
    }

    public Task<FolderNavigationResult> JumpAsync(Shortcut shortcut, CancellationToken cancellationToken) =>
        NavigateAsync(NativeMethods.GetForegroundWindow(), 0, null, shortcut, cancellationToken);

    public Task<FolderNavigationResult> JumpToAsync(long target, nint activeBar, string path, Shortcut? shortcut,
        CancellationToken cancellationToken) => NavigateAsync((nint)target, activeBar, path, shortcut, cancellationToken);

    private bool IsDialog(nint window) => window != 0 && (picker.Owns(window) || FileDialogNavigator.IsStandardDialog(window));

    private async Task<FolderNavigationResult> NavigateAsync(nint window, nint activeBar, string? destination,
        Shortcut? shortcut, CancellationToken request)
    {
        if (!await _navigation.WaitAsync(0, request)) return new(false, "文件夹跳转正在进行。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(request);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var cancellationToken = timeout.Token;
        try
        {
            if (!IsDialog(window)) return new(false, "当前窗口不是受支持的标准文件对话框。");
            var thread = NativeMethods.GetWindowThreadProcessId(window, out var process);
            AppLog.Write($"File-dialog jump requested. PID={process}, TID={thread}, source={(shortcut is null ? "bar" : "shortcut")}.");
            // Let the dialog see neither the global shortcut nor the Enter used to select a result.
            int[] held = [0x11, 0x12, 0x10, 0x5B, 0x5C, shortcut is { } key ? ShortcutPolicy.WindowsKeyCode(key.Key) ?? 0x47 : 0x0D];
            var released = await Task.Run(() =>
            {
                var deadline = Environment.TickCount64 + 300;
                while (held.Any(key => (NativeMethods.GetAsyncKeyState(key) & 0x8000) != 0))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (Environment.TickCount64 >= deadline) return false;
                    Thread.Sleep(5);
                }
                cancellationToken.ThrowIfCancellationRequested();
                return true;
            }, cancellationToken);
            if (!released) return new(false, "请松开快捷键后重试文件夹跳转。");
            var path = destination ?? await _tracker.RefreshCurrentFolderAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (thread == 0 || NativeMethods.GetWindowThreadProcessId(window, out var owner) != thread || owner != process)
                return new(false, "原文件对话框已关闭。");
            if (destination is not null && !await RestoreDialogAsync(window, activeBar, cancellationToken))
                return new(false, "原文件对话框未就绪、已关闭或不在前台。");
            if (picker.Owns(window))
            {
                if (!await Task.Run(() => Directory.Exists(path), cancellationToken).WaitAsync(cancellationToken))
                    return new(false, "目标文件夹不可用。");
                return await picker.NavigateAsync(window, path, cancellationToken);
            }
            var result = await Task.Run(() => FileDialogNavigator.Navigate(window, path, cancellationToken), cancellationToken)
                .WaitAsync(cancellationToken);
            return result switch
            {
                NavigationResult.Success => new FolderNavigationResult(true),
                NavigationResult.Busy => new(false, "文件对话框尚未就绪，请稍后重试。"),
                NavigationResult.UnsupportedWindow => new(false, "当前窗口不是受支持的标准文件对话框。"),
                NavigationResult.InvalidPath => new(false, "目标文件夹不可用。"),
                _ => new(false, "无法控制当前文件对话框。")
            };
        }
        catch (OperationCanceledException) when (!request.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            AppLog.Write("Folder jump timed out.");
            return new(false, "文件夹跳转超时，请检查目标目录或文件对话框。");
        }
        finally { _navigation.Release(); }
    }
    public void Dispose() => _tracker.Dispose();
}
#endif
