#if WINDOWS
using System.Runtime.InteropServices;
using Avalonia.Threading;

namespace Tbox.Desktop.Platform;

internal sealed class WindowsWindowTopmost : IWindowTopmost
{
    // Windows needs to adjust the entire owner group when moving it between z-order bands.
    private const uint PreservePlacement = 0x0001 | 0x0002 | 0x0010;
    private const int ManagedWindow = 1;
    private const int OriginallyTopmostOwnedWindow = 2;
    // A fixed name lets the next run find pins left behind by a process that did not exit cleanly.
    internal const string PropertyName = "Tbox.WindowTopmost";
    private const uint EventSystemForeground = 0x0003;
    private const uint EventSystemMoveSizeEnd = 0x000B;
    private const uint EventSystemMinimizeStart = 0x0016;
    private const uint EventSystemMinimizeEnd = 0x0017;
    private const uint EventObjectDestroy = 0x8001;
    private const uint EventObjectShow = 0x8002;
    private const uint EventObjectHide = 0x8003;
    private const uint EventObjectReorder = 0x8004;
    private const uint EventObjectLocationChange = 0x800B;
    private readonly string _property = PropertyName;
    private readonly Dictionary<nint, Entry> _windows = [];
    // Coalesce WinEvent bursts at ~30 Hz and run a low-frequency 2 s reconciliation pass to catch
    // external z-order demotions without hammering DWM at 30 Hz while windows are stationary.
    private readonly DispatcherTimer _burstTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly DispatcherTimer _reconcileTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    private readonly NativeMethods.WinEventDelegate _eventCallback;
    private readonly List<nint> _hooks = [];
    private WindowTopmostBorder? _border;
    private bool _showBorder = true;
    private int _refreshQueued;
    private bool _disposed;

    private sealed class Entry(string title, IReadOnlyList<nint> originallyTopmostOwned)
    {
        public string Title { get; } = title;
        public IReadOnlyList<nint> OriginallyTopmostOwned { get; } = originallyTopmostOwned;
        public nint Border { get; set; }
        public (int Left, int Top, int Width, int Height, int Thickness) Geometry { get; set; }
        public bool BorderVisible { get; set; }
    }

    public WindowsWindowTopmost()
    {
        _eventCallback = OnWinEvent;
        _burstTimer.Tick += (_, _) => { _burstTimer.Stop(); Refresh(); };
        _reconcileTimer.Tick += (_, _) => Refresh();
        ReleaseLeftoverWindows();
    }
    public IReadOnlyList<TopmostWindow> Windows => _windows.Select(pair => new TopmostWindow(pair.Key, pair.Value.Title)).ToArray();
    public event Action<string?>? Changed;

    public void ToggleForeground()
    {
        var window = NativeMethods.GetAncestor(NativeMethods.GetForegroundWindow(), NativeMethods.GaRoot);
        NativeMethods.GetWindowThreadProcessId(window, out var process);
        if (process == Environment.ProcessId) { Changed?.Invoke("请先选中要置顶的应用主窗口。"); return; }
        ToggleWindow(window);
    }

    internal void ToggleWindow(nint window)
    {
        if (_windows.ContainsKey(window) && IsOwned(window) && IsTopmost(window)) { Remove(window); return; }
        if (window == 0 || window == GetShellWindow() ||
            !NativeMethods.IsWindowVisible(window) || NativeMethods.IsWindowCloaked(window) || GetWindow(window, 4) != 0)
        {
            Changed?.Invoke("请先选中要置顶的应用主窗口。");
            return;
        }
        // Only Tbox's own pins can be undone; an app that keeps its window topmost outlives SetWindowPos.
        if (IsTopmost(window)) { Changed?.Invoke("该窗口已被其他程序置顶，请先解除后再试。"); return; }
        Drop(window);
        // The property is deleted by Windows when the HWND dies, even if the same process reuses its handle.
        if (!SetProp(window, _property, ManagedWindow)) { Changed?.Invoke("系统拒绝置顶当前窗口。"); return; }
        var originallyTopmostOwned = new List<nint>();
        if (!RememberTopmostOwnedWindows(window, originallyTopmostOwned))
        {
            RemoveProp(window, _property);
            ForgetTopmostOwnedWindows(originallyTopmostOwned);
            Changed?.Invoke("无法保留该应用已有的浮窗置顶状态。");
            return;
        }
        if (!SetWindowPos(window, -1, 0, 0, 0, 0, PreservePlacement) || !IsTopmost(window))
        {
            RemoveProp(window, _property);
            ForgetTopmostOwnedWindows(originallyTopmostOwned);
            Changed?.Invoke("系统拒绝置顶当前窗口。");
            return;
        }
        var text = new char[1024];
        var count = NativeMethods.GetWindowText(window, text, text.Length);
        _windows.Add(window, new Entry(count > 0 ? new string(text, 0, count) : "未命名窗口", originallyTopmostOwned));
        EnsureHooksStarted();
        _reconcileTimer.Start();
        Refresh();
        Changed?.Invoke(null);
    }

    public void SetBorderVisible(bool visible)
    {
        _showBorder = visible;
        Refresh();
    }

    public void Remove(long id)
    {
        var window = (nint)id;
        if (!_windows.ContainsKey(window)) return;
        Changed?.Invoke(TryRemove(window) ? null : "系统未能恢复该窗口的原始置顶状态。");
    }

    public void Clear()
    {
        if (_windows.Count == 0) return;
        var failed = false;
        foreach (var window in _windows.Keys.ToArray()) failed |= !TryRemove(window);
        Changed?.Invoke(failed ? "部分窗口的原始置顶状态未能恢复。" : null);
    }

    // A pin lives in the target window, so a killed instance would leave it topmost forever.
    // Every start undoes those leftovers; the in-memory list always starts empty.
    private void ReleaseLeftoverWindows()
    {
        NativeMethods.EnumWindows((window, _) =>
        {
            var property = GetProp(window, _property);
            if (property == 0) return true;
            // Keep the property when Windows refuses, so the next start can try again.
            if (property == ManagedWindow && IsTopmost(window) && !SetWindowPos(window, -2, 0, 0, 0, 0, PreservePlacement)) return true;
            RemoveProp(window, _property);
            return true;
        }, 0);
    }

    private bool TryRemove(nint window)
    {
        var restored = true;
        if (IsOwned(window))
        {
            if (IsTopmost(window))
            {
                if (!SetWindowPos(window, -2, 0, 0, 0, 0, PreservePlacement) || IsTopmost(window)) return false;
                // Windows also demotes owned windows. Restore the ones that were already topmost before pinning.
                foreach (var child in _windows[window].OriginallyTopmostOwned)
                {
                    if (GetProp(child, _property) == OriginallyTopmostOwnedWindow && NativeMethods.GetAncestor(child, 3) == window && !IsTopmost(child))
                        restored &= SetWindowPos(child, -1, 0, 0, 0, 0, PreservePlacement) && IsTopmost(child);
                }
            }
            RemoveProp(window, _property);
        }
        Drop(window);
        return restored;
    }

    private void Drop(nint window)
    {
        if (_windows.Remove(window, out var entry))
        {
            ForgetTopmostOwnedWindows(entry.OriginallyTopmostOwned);
            if (entry.Border != 0) DestroyWindow(entry.Border);
        }
        if (_windows.Count == 0)
        {
            _burstTimer.Stop();
            _reconcileTimer.Stop();
            StopHooks();
        }
    }

    private void EnsureHooksStarted()
    {
        if (_disposed || _hooks.Count > 0) return;
        InstallHook(EventSystemForeground, EventSystemForeground);
        InstallHook(EventSystemMoveSizeEnd, EventSystemMoveSizeEnd);
        InstallHook(EventSystemMinimizeStart, EventSystemMinimizeEnd);
        InstallHook(EventObjectDestroy, EventObjectReorder);
        InstallHook(EventObjectLocationChange, EventObjectLocationChange);
    }

    private void InstallHook(uint minEvent, uint maxEvent)
    {
        var hook = NativeMethods.SetWinEventHook(minEvent, maxEvent, 0, _eventCallback, 0, 0, NativeMethods.WineventOutofcontext);
        if (hook != 0) _hooks.Add(hook);
    }

    private void StopHooks()
    {
        foreach (var hook in _hooks) NativeMethods.UnhookWinEvent(hook);
        _hooks.Clear();
    }

    private void OnWinEvent(nint hook, uint eventType, nint window, int objectId, int childId, uint threadId, uint time)
    {
        if (_disposed || objectId != 0 || childId != 0 || _windows.Count == 0) return;
        if (eventType != EventSystemForeground && eventType != EventObjectReorder && !_windows.ContainsKey(window)) return;
        if (Interlocked.Exchange(ref _refreshQueued, 1) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                if (!_disposed && _windows.Count > 0 && !_burstTimer.IsEnabled) _burstTimer.Start();
            }
            finally { Volatile.Write(ref _refreshQueued, 0); }
        }, DispatcherPriority.Background);
    }

    private bool IsOwned(nint window) => GetProp(window, _property) == ManagedWindow;
    private static bool IsTopmost(nint window) => (GetWindowLongPtr(window, -20) & 8) != 0;

    private bool RememberTopmostOwnedWindows(nint window, List<nint> originallyTopmostOwned)
    {
        return NativeMethods.EnumWindows((candidate, _) =>
        {
            if (candidate == window || !IsTopmost(candidate) || NativeMethods.GetAncestor(candidate, 3) != window) return true;
            if (!SetProp(candidate, _property, OriginallyTopmostOwnedWindow)) return false;
            originallyTopmostOwned.Add(candidate);
            return true;
        }, 0);
    }

    private void ForgetTopmostOwnedWindows(IEnumerable<nint> windows)
    {
        foreach (var window in windows)
            if (GetProp(window, _property) == OriginallyTopmostOwnedWindow) RemoveProp(window, _property);
    }

    private void Refresh()
    {
        var removed = false;
        foreach (var (window, entry) in _windows)
        {
            if (!IsOwned(window) || !IsTopmost(window))
            {
                if (IsOwned(window)) RemoveProp(window, _property);
                Drop(window);
                removed = true;
                continue;
            }
            RefreshBorder(window, entry);
        }
        if (removed) Changed?.Invoke(null);
    }

    private void RefreshBorder(nint window, Entry entry)
    {
        if (!_showBorder || NativeMethods.IsIconic(window) || !NativeMethods.IsWindowVisible(window) || NativeMethods.IsWindowCloaked(window) ||
            !(NativeMethods.TryGetExtendedFrameBounds(window, out var bounds) || NativeMethods.GetWindowRect(window, out bounds)) ||
            bounds.right <= bounds.left || bounds.bottom <= bounds.top)
        {
            if (entry.BorderVisible) ShowWindow(entry.Border, 0);
            entry.BorderVisible = false;
            return;
        }
        var thickness = Math.Max(2, (int)Math.Round(3 * NativeMethods.GetDpiForWindow(window) / 96.0));
        var width = bounds.right - bounds.left + 2 * thickness;
        var height = bounds.bottom - bounds.top + 2 * thickness;
        var geometry = (Left: bounds.left - thickness, Top: bounds.top - thickness, width, height, thickness);
        _border ??= new WindowTopmostBorder();
        if (entry.Border == 0) entry.Border = _border.Create();
        if (entry.Border == 0) return;
        if (entry.Geometry != geometry)
        {
            if (!WindowTopmostBorder.SetOutline(entry.Border, width, height, thickness)) return;
            entry.Geometry = geometry;
        }
        // Stay directly behind the source in the same band, so another topmost window can cover both.
        if (!entry.BorderVisible || GetWindow(window, 2) != entry.Border ||
            !NativeMethods.GetWindowRect(entry.Border, out var shown) || shown.left != geometry.Left || shown.top != geometry.Top ||
            shown.right - shown.left != width || shown.bottom - shown.top != height)
            entry.BorderVisible = SetWindowPos(entry.Border, window, geometry.Left, geometry.Top, width, height, 0x0010 | 0x0040 | 0x0200);
    }

    public void Dispose()
    {
        _disposed = true;
        _burstTimer.Stop();
        _reconcileTimer.Stop();
        StopHooks();
        // TryRemove keeps the property when Windows refuses the demotion, so a later start finishes the cleanup.
        foreach (var window in _windows.Keys.ToArray())
            if (!TryRemove(window)) Drop(window);
        _border?.Dispose();
    }

    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetPropW", CharSet = CharSet.Unicode)] private static extern bool SetProp(nint window, string name, nint value);
    [DllImport("user32.dll", EntryPoint = "GetPropW", CharSet = CharSet.Unicode)] private static extern nint GetProp(nint window, string name);
    [DllImport("user32.dll", EntryPoint = "RemovePropW", CharSet = CharSet.Unicode)] private static extern nint RemoveProp(nint window, string name);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
}

internal sealed class WindowTopmostBorder : IDisposable
{
    private readonly string _name = $"Tbox.WindowTopmostBorder.{Guid.NewGuid():N}";
    private readonly nint _instance = GetModuleHandle(null);
    private readonly nint _brush = CreateSolidBrush(0xE84A6D); // COLORREF for #6D4AE8.
    private readonly BorderProc _procedure = Dispatch;
    private readonly bool _registered;

    public WindowTopmostBorder()
    {
        var definition = new WindowClass { Size = (uint)Marshal.SizeOf<WindowClass>(), Instance = _instance,
            ClassName = _name, WindowProc = Marshal.GetFunctionPointerForDelegate(_procedure), Background = _brush };
        _registered = _brush != 0 && RegisterClassEx(ref definition) != 0;
    }

    public nint Create()
    {
        if (!_registered) return 0;
        const uint topmostClickThrough = 0x00000008 | 0x00000020 | 0x00000080 | 0x00080000 | 0x08000000;
        var border = CreateWindowEx(topmostClickThrough, _name, "", 0x80000000, 0, 0, 1, 1, 0, 0, _instance, 0);
        if (border == 0) return 0;
        SetLayeredWindowAttributes(border, 0, 255, 2);
        NativeMethods.ExcludeWindowFromCapture(border);
        return border;
    }

    public static bool SetOutline(nint border, int width, int height, int thickness)
    {
        var outside = CreateRectRgn(0, 0, width, height);
        var inside = CreateRectRgn(thickness, thickness, width - thickness, height - thickness);
        var transferred = outside != 0 && inside != 0 && CombineRgn(outside, outside, inside, 4) != 0 && SetWindowRgn(border, outside, true) != 0;
        if (inside != 0) DeleteObject(inside);
        if (outside != 0 && !transferred) DeleteObject(outside);
        return transferred;
    }

    private static nint Dispatch(nint window, uint message, nint wParam, nint lParam) => message switch
    {
        0x0084 => -1, // HTTRANSPARENT
        0x0021 => 3,  // MA_NOACTIVATE
        _ => DefWindowProc(window, message, wParam, lParam)
    };

    public void Dispose()
    {
        if (_registered) UnregisterClass(_name, _instance); // UnregisterClass owns the registered background brush.
        else if (_brush != 0) DeleteObject(_brush);
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate nint BorderProc(nint window, uint message, nint wParam, nint lParam);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct WindowClass
    {
        public uint Size, Style;
        public nint WindowProc;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        public string? MenuName;
        public string ClassName;
        public nint SmallIcon;
    }
    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
    [DllImport("user32.dll", EntryPoint = "RegisterClassExW", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassEx(ref WindowClass definition);
    [DllImport("user32.dll", EntryPoint = "UnregisterClassW", CharSet = CharSet.Unicode)] private static extern bool UnregisterClass(string name, nint instance);
    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)] private static extern nint CreateWindowEx(uint exStyle, string name, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")] private static extern nint DefWindowProc(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(nint window, uint colorKey, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(nint window, nint region, bool redraw);
    [DllImport("gdi32.dll")] private static extern nint CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern int CombineRgn(nint result, nint first, nint second, int mode);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
}
#endif
