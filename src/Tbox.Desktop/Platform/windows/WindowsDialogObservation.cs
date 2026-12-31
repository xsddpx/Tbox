#if WINDOWS
using Avalonia.Threading;

namespace Tbox.Desktop.Platform;

// Follow only the top-level rectangle on our own dispatcher. In particular, do
// not subscribe to a browser's file picker thread or its child window events.
internal sealed class WindowsDialogObservation : IDisposable
{
    private static readonly TimeSpan Idle = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan Moving = TimeSpan.FromMilliseconds(16);
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = Idle };
    private readonly nint _window;
    private readonly uint _process;
    private readonly uint _thread;
    private readonly Action<FolderDialogChange> _changed;
    private NativeMethods.Rect _bounds;

    private WindowsDialogObservation(nint window, uint process, uint thread, NativeMethods.Rect bounds,
        Action<FolderDialogChange> changed)
    {
        _window = window;
        _process = process;
        _thread = thread;
        _bounds = bounds;
        _changed = changed;
        _timer.Tick += OnTick;
        _timer.Start();
    }

    public static WindowsDialogObservation? TryStart(nint window, Action<FolderDialogChange> changed)
    {
        var thread = NativeMethods.GetWindowThreadProcessId(window, out var process);
        return thread != 0 && NativeMethods.GetWindowRect(window, out var bounds)
            ? new(window, process, thread, bounds, changed) : null;
    }

    private void OnTick(object? sender, EventArgs args)
    {
        if (NativeMethods.GetWindowThreadProcessId(_window, out var process) != _thread || process != _process ||
            !NativeMethods.IsWindowVisible(_window) || !NativeMethods.GetWindowRect(_window, out var bounds))
        {
            Dispose();
            _changed(FolderDialogChange.Closed);
            return;
        }
        if (_bounds.left == bounds.left && _bounds.top == bounds.top &&
            _bounds.right == bounds.right && _bounds.bottom == bounds.bottom)
        {
            if (_timer.Interval != Idle) _timer.Interval = Idle;
            return;
        }
        _bounds = bounds;
        if (_timer.Interval != Moving) _timer.Interval = Moving;
        _changed(FolderDialogChange.Position);
    }

    public void Dispose()
    {
        _timer.Stop();
        _timer.Tick -= OnTick;
    }
}
#endif
