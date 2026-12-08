#if WINDOWS
namespace Tbox.Desktop.Platform;

internal sealed class WindowsDialogObservation : IDisposable
{
    private const uint MoveSizeStart = 0x000A;
    private const uint MoveSizeEnd = 0x000B;
    private const uint ObjectDestroy = 0x8001;
    private const uint ObjectLocationChange = 0x800B;
    private readonly nint _window;
    private readonly uint _process;
    private readonly uint _thread;
    private readonly Action<FolderDialogChange> _changed;
    private readonly NativeMethods.WinEventDelegate _callback;
    private readonly List<nint> _hooks = [];
    private nint _locationHook;
    private bool _disposed;

    private WindowsDialogObservation(nint window, uint process, uint thread, Action<FolderDialogChange> changed)
    {
        _window = window;
        _process = process;
        _thread = thread;
        _changed = changed;
        _callback = OnEvent;
    }

    public static WindowsDialogObservation? TryStart(nint window, Action<FolderDialogChange> changed)
    {
        var thread = NativeMethods.GetWindowThreadProcessId(window, out var process);
        if (thread == 0) return null;
        var observation = new WindowsDialogObservation(window, process, thread, changed);
        // Only hook move/size boundaries and destruction by default; hooking ObjectLocationChange
        // continuously on a browser/dialog thread floods the message queue with child/caret events.
        if (observation.Hook(MoveSizeStart, process, thread) is not 0 &&
            observation.Hook(MoveSizeEnd, process, thread) is not 0 &&
            observation.Hook(ObjectDestroy, process, thread) is not 0) return observation;
        observation.Dispose();
        return null;
    }

    private nint Hook(uint type, uint process, uint thread)
    {
        // Own file pickers run on the UI STA and must produce events too.
        var hook = NativeMethods.SetWinEventHook(type, type, 0, _callback, process, thread, NativeMethods.WineventOutofcontext);
        if (hook != 0) _hooks.Add(hook);
        return hook;
    }

    private void StartLocationHook()
    {
        if (_disposed || _locationHook != 0) return;
        _locationHook = NativeMethods.SetWinEventHook(
            ObjectLocationChange, ObjectLocationChange, 0, _callback, _process, _thread, NativeMethods.WineventOutofcontext);
    }

    private void StopLocationHook()
    {
        var hook = _locationHook;
        if (hook == 0) return;
        _locationHook = 0;
        NativeMethods.UnhookWinEvent(hook);
    }

    private void OnEvent(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint time)
    {
        if (_disposed || objectId != 0 || childId != 0) return;
        if (window == _window)
        {
            if (type == MoveSizeStart)
            {
                StartLocationHook();
                return;
            }
            if (type is MoveSizeEnd or ObjectDestroy)
            {
                StopLocationHook();
            }
            _changed(type switch
            {
                ObjectLocationChange => FolderDialogChange.Position,
                MoveSizeEnd => FolderDialogChange.Settled,
                _ => FolderDialogChange.Closed
            });
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopLocationHook();
        foreach (var hook in _hooks) NativeMethods.UnhookWinEvent(hook);
        _hooks.Clear();
    }
}
#endif
