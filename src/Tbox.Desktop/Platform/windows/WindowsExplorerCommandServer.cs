#if WINDOWS
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Tbox.Core;

namespace Tbox.Desktop.Platform;

internal static class WindowsExplorerCommandServer
{
    internal static readonly Guid CommandClsid = new("d4b7e8a2-6f31-4c9a-8e5d-1a2b3c4d5e6f");
    internal static readonly Guid PinImageClsid = new("b83a2268-8611-4ad7-b8f2-ae3291874846");
    internal static readonly Guid ResizeImageClsid = new("3093cc95-4fd7-44c3-bf1b-cb210ddc59b8");
    private const uint CoInitApartmentThreaded = 0x2;
    private const uint ClsCtxLocalServer = 0x4;
    private const uint RegClsMultipleUse = 0x1;
    private const uint WmQuit = 0x0012;
    private const uint WmTimer = 0x0113;
    private const nuint IdleTimerId = 1;
    private const uint IdleTimeoutMs = 15_000;

    private static int _activeCommands;
    private static int _serverLocks;
    private static long _lastActivityTick = Environment.TickCount64;

    internal static int Run()
    {
        var hr = CoInitializeEx(0, CoInitApartmentThreaded);
        if (hr < 0) return hr;

        var cookies = new List<uint>();
        nuint timer = 0;
        try
        {
            foreach (var (classId, kind) in new[] { (CommandClsid, 0), (PinImageClsid, 1), (ResizeImageClsid, 2) })
            {
                var clsid = classId;
                hr = CoRegisterClassObject(ref clsid, new ExplorerCommandClassFactory(kind), ClsCtxLocalServer, RegClsMultipleUse, out var cookie);
                if (hr < 0) return hr;
                cookies.Add(cookie);
            }

            TouchActivity();
            timer = SetTimer(0, IdleTimerId, 2000, 0);

            while (GetMessage(out var msg, 0, 0, 0) > 0)
            {
                if (msg.Message == WmTimer &&
                    msg.Hwnd == 0 &&
                    msg.WParam == timer &&
                    Volatile.Read(ref _serverLocks) <= 0 &&
                    Environment.TickCount64 - Interlocked.Read(ref _lastActivityTick) >= IdleTimeoutMs)
                {
                    if (Volatile.Read(ref _activeCommands) > 0)
                    {
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                    }
                    if (Volatile.Read(ref _activeCommands) <= 0 &&
                        Volatile.Read(ref _serverLocks) <= 0 &&
                        Environment.TickCount64 - Interlocked.Read(ref _lastActivityTick) >= IdleTimeoutMs)
                    {
                        PostQuitMessage(0);
                        continue;
                    }
                }

                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }

            return 0;
        }
        finally
        {
            if (timer != 0) KillTimer(0, timer);
            foreach (var cookie in cookies) CoRevokeClassObject(cookie);
            CoUninitialize();
        }
    }

    internal static void TouchActivity() =>
        Interlocked.Exchange(ref _lastActivityTick, Environment.TickCount64);

    internal static void IncrementCommandCount()
    {
        Interlocked.Increment(ref _activeCommands);
        TouchActivity();
    }

    internal static void DecrementCommandCount()
    {
        // Do not call TouchActivity() here: finalizers triggered by the idle timer's GC.Collect()
        // would otherwise reset _lastActivityTick and delay idle exit by another full interval.
        Interlocked.Decrement(ref _activeCommands);
    }

    internal static void AdjustServerLock(bool lockServer)
    {
        if (lockServer) Interlocked.Increment(ref _serverLocks);
        else Interlocked.Decrement(ref _serverLocks);
        TouchActivity();
    }

    [ComVisible(true)]
    private sealed class ExplorerCommandClassFactory(int kind) : IClassFactory
    {
        private const int ENoInterface = unchecked((int)0x80004002);
        private const int ClassENoAggregation = unchecked((int)0x80040110);

        public int CreateInstance(nint pUnkOuter, ref Guid riid, out nint ppvObject)
        {
            ppvObject = 0;
            if (pUnkOuter != 0) return ClassENoAggregation;

            TouchActivity();
            object command = kind switch
            {
                1 => new ImageExplorerCommand(pin: true),
                2 => new ImageExplorerCommand(pin: false),
                _ => new NewFolderWithSelectionCommand()
            };
            var unk = Marshal.GetIUnknownForObject(command);
            try
            {
                var hr = Marshal.QueryInterface(unk, in riid, out ppvObject);
                return hr == 0 ? 0 : ENoInterface;
            }
            finally
            {
                Marshal.Release(unk);
            }
        }

        public int LockServer(bool fLock)
        {
            AdjustServerLock(fLock);
            return 0;
        }
    }

    [ComVisible(true)]
    private sealed class NewFolderWithSelectionCommand : IExplorerCommand
    {
        private const int SOk = 0;
        private const int ENotImpl = unchecked((int)0x80004001);
        private const int EFail = unchecked((int)0x80004005);
        private const uint EcsEnabled = 0;
        private const uint EcsHidden = 2;
        private const uint SigdnFileSysPath = 0x80058000;
        private const uint ShcneMkdir = 0x00000008;
        private const uint ShcneUpdateDir = 0x00001000;
        private const uint ShcnfPathW = 0x0005;
        private const uint ShcnfFlush = 0x1000;
        private const uint SvsiSelect = 0x00000001;
        private const uint SvsiEdit = 0x00000003;
        private const uint SvsiDeselectOthers = 0x00000004;
        private const uint SvsiEnsureVisible = 0x00000008;
        private const uint SvsiFocused = 0x00000010;

        public NewFolderWithSelectionCommand() => IncrementCommandCount();

        ~NewFolderWithSelectionCommand() => DecrementCommandCount();

        public int GetTitle(IShellItemArray? psiItemArray, out nint ppszName)
        {
            TouchActivity();
            var count = GetItemCount(psiItemArray);
            var title = NewFolderWithSelectionPolicy.FormatMenuTitle(count);
            ppszName = Marshal.StringToCoTaskMemUni(title);
            return SOk;
        }

        public int GetIcon(IShellItemArray? psiItemArray, out nint ppszIcon)
        {
            TouchActivity();
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exePath))
            {
                ppszIcon = 0;
                return ENotImpl;
            }

            ppszIcon = Marshal.StringToCoTaskMemUni($"{exePath},0");
            return SOk;
        }

        public int GetToolTip(IShellItemArray? psiItemArray, out nint ppszInfotip)
        {
            ppszInfotip = 0;
            return ENotImpl;
        }

        public int GetCanonicalName(out Guid pguidCommandName)
        {
            pguidCommandName = CommandClsid;
            return SOk;
        }

        private const int EPending = unchecked((int)0x8000000A);
        private static readonly object SettingsCacheLock = new();
        private static DateTime _cachedSettingsWriteUtc;
        private static bool _cachedFeatureEnabled = true;

        public int GetState(IShellItemArray? psiItemArray, bool fOkToBeSlow, out uint pCmdState)
        {
            TouchActivity();
            if (!IsFeatureEnabled())
            {
                pCmdState = EcsHidden;
                return SOk;
            }

            if (!fOkToBeSlow && GetItemCount(psiItemArray) > 16)
            {
                pCmdState = EcsHidden;
                return EPending;
            }

            var paths = ReadSelectedFileSystemPaths(psiItemArray);
            var plan = NewFolderWithSelectionPolicy.Plan(paths, Directory.Exists, File.Exists);
            pCmdState = plan is not null ? EcsEnabled : EcsHidden;
            return SOk;
        }

        public int Invoke(IShellItemArray? psiItemArray, IBindCtx? pbc)
        {
            TouchActivity();
            if (!IsFeatureEnabled()) return SOk;

            var paths = ReadSelectedFileSystemPaths(psiItemArray);
            var plan = NewFolderWithSelectionPolicy.Plan(paths, Directory.Exists, File.Exists);
            if (plan is null) return EFail;

            var result = NewFolderWithSelectionPolicy.Execute(plan);
            if (result.MovedCount > 0)
            {
                SHChangeNotify(ShcneMkdir, ShcnfPathW | ShcnfFlush, result.TargetFolderPath, 0);
                SHChangeNotify(ShcneUpdateDir, ShcnfPathW | ShcnfFlush, plan.ParentDirectory, 0);
            }
            if (!result.Succeeded)
            {
                AppLog.Write($"NewFolderWithSelection: {result.MovedCount} moved, {result.FailedPaths.Count} failed.");
                MessageBoxW(0, result.FailureMessage(), "Tbox · 用所选项目新建文件夹", 0x30 /* MB_ICONWARNING */);
                return EFail;
            }
            TrySelectAndRenameInExplorer(plan.ParentDirectory, result.TargetFolderPath);
            return SOk;
        }

        public int GetFlags(out uint pFlags)
        {
            pFlags = 0;
            return SOk;
        }

        public int EnumSubCommands(out nint ppEnum)
        {
            ppEnum = 0;
            return ENotImpl;
        }

        private static bool IsFeatureEnabled()
        {
            try
            {
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                var settingsPath = Path.Combine(local, "Tbox", "desktop-settings.json");
                if (!File.Exists(settingsPath)) return true;
                var writeUtc = File.GetLastWriteTimeUtc(settingsPath);
                lock (SettingsCacheLock)
                {
                    if (writeUtc == _cachedSettingsWriteUtc) return _cachedFeatureEnabled;
                }
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(settingsPath));
                var enabled = !doc.RootElement.TryGetProperty(nameof(AppSettings.NewFolderWithSelectionEnabled), out var prop) ||
                    prop.ValueKind != System.Text.Json.JsonValueKind.False;
                lock (SettingsCacheLock)
                {
                    _cachedSettingsWriteUtc = writeUtc;
                    _cachedFeatureEnabled = enabled;
                }
                return enabled;
            }
            catch
            {
                return true;
            }
        }

        internal static int GetItemCount(IShellItemArray? items)
        {
            if (items is null) return 0;
            return items.GetCount(out var count) >= 0 ? (int)count : 0;
        }

        internal static List<string> ReadSelectedFileSystemPaths(IShellItemArray? items)
        {
            var result = new List<string>();
            if (items is null || items.GetCount(out var count) < 0 || count == 0) return result;

            for (uint i = 0; i < count; i++)
            {
                IShellItem? item = null;
                try
                {
                    if (items.GetItemAt(i, out item) < 0 || item is null) continue;
                    if (item.GetDisplayName(SigdnFileSysPath, out var ptr) < 0 || ptr == 0) continue;
                    try
                    {
                        var path = Marshal.PtrToStringUni(ptr);
                        if (!string.IsNullOrWhiteSpace(path)) result.Add(path);
                    }
                    finally
                    {
                        Marshal.FreeCoTaskMem(ptr);
                    }
                }
                finally
                {
                    if (item is not null && Marshal.IsComObject(item)) Marshal.ReleaseComObject(item);
                }
            }

            return result;
        }

        private static void TrySelectAndRenameInExplorer(string parentDirectory, string targetFolderPath)
        {
            if (SHParseDisplayName(targetFolderPath, 0, out var fullPidl, 0, out _) < 0 || fullPidl == 0)
                return;

            try
            {
                var childPidl = ILFindLastID(fullPidl);
                if (childPidl == 0) return;

                var shellView = FindActiveShellViewForDirectory(parentDirectory);
                if (shellView is null) return;

                try
                {
                    const uint flags = SvsiSelect | SvsiEdit | SvsiDeselectOthers | SvsiEnsureVisible | SvsiFocused;
                    if (shellView.SelectItem(childPidl, flags) < 0)
                    {
                        Thread.Sleep(80);
                        shellView.SelectItem(childPidl, flags);
                    }
                }
                finally
                {
                    if (Marshal.IsComObject(shellView)) Marshal.ReleaseComObject(shellView);
                }
            }
            catch
            {
                // Best-effort selection/rename; files are already moved into the new folder.
            }
            finally
            {
                Marshal.FreeCoTaskMem(fullPidl);
            }
        }

        private static IShellViewSelectNative? FindActiveShellViewForDirectory(string parentDirectory)
        {
            var shellWindowsType = Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"));
            if (shellWindowsType is null) return null;

            object? shellWindowsObj = null;
            try
            {
                shellWindowsObj = Activator.CreateInstance(shellWindowsType);
                if (shellWindowsObj is not IShellWindowsNative windows) return null;

                var foreground = NativeMethods.GetForegroundWindow();
                var count = windows.Count;
                IShellViewSelectNative? fallback = null;
                try
                {
                    for (var i = 0; i < count; i++)
                    {
                        object? item = null;
                        try
                        {
                            item = windows.Item(i);
                            if (item is not IWebBrowser2Native browser) continue;
                            var locationUrl = browser.LocationURL;
                            if (string.IsNullOrWhiteSpace(locationUrl) || !Uri.TryCreate(locationUrl, UriKind.Absolute, out var uri) || !uri.IsFile)
                                continue;

                            var localPath = uri.LocalPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                            var targetParent = parentDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                            if (!string.Equals(localPath, targetParent, StringComparison.OrdinalIgnoreCase)) continue;

                            var view = QueryActiveShellView(item);
                            if (view is null) continue;

                            if (browser.HWND == foreground)
                            {
                                if (fallback is not null && Marshal.IsComObject(fallback)) Marshal.ReleaseComObject(fallback);
                                fallback = null;
                                return view;
                            }

                            fallback ??= view;
                            if (fallback != view && Marshal.IsComObject(view)) Marshal.ReleaseComObject(view);
                        }
                        catch (COMException)
                        {
                            // A shell window can close mid-enumeration.
                        }
                        finally
                        {
                            if (item is not null && Marshal.IsComObject(item)) Marshal.ReleaseComObject(item);
                        }
                    }

                    var result = fallback;
                    fallback = null;
                    return result;
                }
                finally
                {
                    if (fallback is not null && Marshal.IsComObject(fallback)) Marshal.ReleaseComObject(fallback);
                }
            }
            finally
            {
                if (shellWindowsObj is not null && Marshal.IsComObject(shellWindowsObj)) Marshal.ReleaseComObject(shellWindowsObj);
            }
        }

        private static IShellViewSelectNative? QueryActiveShellView(object shellWindow)
        {
            var service = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
            var browserInterface = new Guid("000214E2-0000-0000-C000-000000000046");
            nint browserPointer = 0;
            object? browserObj = null;

            try
            {
                var provider = (IServiceProviderNative)shellWindow;
                if (provider.QueryService(ref service, ref browserInterface, out browserPointer) < 0 || browserPointer == 0)
                    return null;

                browserObj = Marshal.GetObjectForIUnknown(browserPointer);
                var browser = (IShellBrowserNative)browserObj;
                if (browser.QueryActiveShellView(out var shellView) < 0) return null;
                return shellView;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (browserObj is not null && Marshal.IsComObject(browserObj)) Marshal.ReleaseComObject(browserObj);
                if (browserPointer != 0) Marshal.Release(browserPointer);
            }
        }
    }

    [ComVisible(true)]
    private sealed class ImageExplorerCommand(bool pin) : IExplorerCommand
    {
        private const int ENotImpl = unchecked((int)0x80004001);
        private const int EFail = unchecked((int)0x80004005);

        public ImageExplorerCommand() : this(false) { }
        ~ImageExplorerCommand() => DecrementCommandCount();

        private readonly bool _pin = CountCommand(pin);
        private static bool CountCommand(bool value) { IncrementCommandCount(); return value; }

        public int GetTitle(IShellItemArray? items, out nint title)
        {
            TouchActivity();
            title = Marshal.StringToCoTaskMemUni(_pin ? "使用 Tbox 贴图" : "使用 Tbox 调整图片大小");
            return 0;
        }

        public int GetIcon(IShellItemArray? items, out nint icon)
        {
            var path = Environment.ProcessPath;
            icon = string.IsNullOrEmpty(path) ? 0 : Marshal.StringToCoTaskMemUni($"{path},0");
            return icon == 0 ? ENotImpl : 0;
        }

        public int GetToolTip(IShellItemArray? items, out nint tip) { tip = 0; return ENotImpl; }
        public int GetCanonicalName(out Guid name) { name = _pin ? PinImageClsid : ResizeImageClsid; return 0; }

        private const int EPending = unchecked((int)0x8000000A);

        public int GetState(IShellItemArray? items, bool canBeSlow, out uint state)
        {
            TouchActivity();
            if (!canBeSlow && NewFolderWithSelectionCommand.GetItemCount(items) > 16)
            {
                state = 2u;
                return EPending;
            }
            var paths = NewFolderWithSelectionCommand.ReadSelectedFileSystemPaths(items);
            state = ExplorerImageRequest.MatchesSelection(paths, NewFolderWithSelectionCommand.GetItemCount(items)) ? 0u : 2u;
            return 0;
        }

        public int Invoke(IShellItemArray? items, IBindCtx? context)
        {
            TouchActivity();
            var paths = NewFolderWithSelectionCommand.ReadSelectedFileSystemPaths(items);
            if (!ExplorerImageRequest.MatchesSelection(paths, NewFolderWithSelectionCommand.GetItemCount(items)) || string.IsNullOrEmpty(Environment.ProcessPath)) return EFail;
            try
            {
                var start = new ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = false };
                start.ArgumentList.Add(_pin ? "--explorer-pin" : "--explorer-resize");
                foreach (var path in paths) start.ArgumentList.Add(path);
                using var process = Process.Start(start);
                return process is null ? EFail : 0;
            }
            catch (Exception exception)
            {
                AppLog.Write($"Explorer image command failed: {exception}");
                return EFail;
            }
        }

        public int GetFlags(out uint flags) { flags = 0; return 0; }
        public int EnumSubCommands(out nint enumerator) { enumerator = 0; return ENotImpl; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public nint Hwnd;
        public uint Message;
        public nuint WParam;
        public nint LParam;
        public uint Time;
        public int PtX;
        public int PtY;
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(nint pvReserved, uint dwCoInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll")]
    private static extern int CoRegisterClassObject(
        ref Guid rclsid,
        [MarshalAs(UnmanagedType.IUnknown)] object pUnk,
        uint dwClsContext,
        uint flags,
        out uint lpdwRegister);

    [DllImport("ole32.dll")]
    private static extern int CoRevokeClassObject(uint dwRegister);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(nint owner, string text, string caption, uint type);

    [DllImport("user32.dll")]
    private static extern int GetMessage(out Msg lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern nint DispatchMessage(ref Msg lpMsg);

    [DllImport("user32.dll")]
    private static extern nuint SetTimer(nint hWnd, nuint nIDEvent, uint uElapse, nint lpTimerFunc);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool KillTimer(nint hWnd, nuint uIDEvent);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int nExitCode);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern void SHChangeNotify(uint wEventId, uint uFlags, string dwItem1, nint dwItem2);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string pszName, nint pbc, out nint ppidl, uint sfgaoIn, out uint psfgaoOut);

    [DllImport("shell32.dll")]
    private static extern nint ILFindLastID(nint pidl);

    [ComImport, Guid("00000001-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IClassFactory
    {
        [PreserveSig] int CreateInstance(nint pUnkOuter, ref Guid riid, out nint ppvObject);
        [PreserveSig] int LockServer([MarshalAs(UnmanagedType.Bool)] bool fLock);
    }

    [ComImport, Guid("a08ce4d0-fa25-44ab-b57c-c7b1c323e0b9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IExplorerCommand
    {
        [PreserveSig] int GetTitle([MarshalAs(UnmanagedType.Interface)] IShellItemArray? psiItemArray, out nint ppszName);
        [PreserveSig] int GetIcon([MarshalAs(UnmanagedType.Interface)] IShellItemArray? psiItemArray, out nint ppszIcon);
        [PreserveSig] int GetToolTip([MarshalAs(UnmanagedType.Interface)] IShellItemArray? psiItemArray, out nint ppszInfotip);
        [PreserveSig] int GetCanonicalName(out Guid pguidCommandName);
        [PreserveSig] int GetState([MarshalAs(UnmanagedType.Interface)] IShellItemArray? psiItemArray, [MarshalAs(UnmanagedType.Bool)] bool fOkToBeSlow, out uint pCmdState);
        [PreserveSig] int Invoke([MarshalAs(UnmanagedType.Interface)] IShellItemArray? psiItemArray, [MarshalAs(UnmanagedType.Interface)] IBindCtx? pbc);
        [PreserveSig] int GetFlags(out uint pFlags);
        [PreserveSig] int EnumSubCommands(out nint ppEnum);
    }

    [ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        [PreserveSig] int BindToHandler(nint pbc, ref Guid bhid, ref Guid riid, out nint ppvOut);
        [PreserveSig] int GetPropertyStore(int flags, ref Guid riid, out nint ppv);
        [PreserveSig] int GetPropertyDescriptionList(nint keyType, ref Guid riid, out nint ppv);
        [PreserveSig] int GetAttributes(int attribFlags, uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int GetCount(out uint pdwNumItems);
        [PreserveSig] int GetItemAt(uint dwIndex, [MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);
        [PreserveSig] int EnumItems(out nint ppenumShellItems);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(nint pbc, ref Guid bhid, ref Guid riid, out nint ppv);
        [PreserveSig] int GetParent([MarshalAs(UnmanagedType.Interface)] out IShellItem ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, out nint ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int Compare([MarshalAs(UnmanagedType.Interface)] IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IShellWindowsNative
    {
        int Count { get; }
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object Item(object index);
    }

    [ComImport, Guid("D30C1661-CDAF-11D0-8A3E-00C04FC9E26E"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IWebBrowser2Native
    {
        void GoBack();
        void GoForward();
        void GoHome();
        void GoSearch();
        void Navigate([MarshalAs(UnmanagedType.BStr)] string url, ref object flags, ref object targetFrameName, ref object postData, ref object headers);
        void Refresh();
        void Refresh2(ref object level);
        void Stop();
        object Application { [return: MarshalAs(UnmanagedType.IDispatch)] get; }
        object Parent { [return: MarshalAs(UnmanagedType.IDispatch)] get; }
        object Container { [return: MarshalAs(UnmanagedType.IDispatch)] get; }
        object Document { [return: MarshalAs(UnmanagedType.IDispatch)] get; }
        bool TopLevelContainer { get; }
        string Type { [return: MarshalAs(UnmanagedType.BStr)] get; }
        int Left { get; set; }
        int Top { get; set; }
        int Width { get; set; }
        int Height { get; set; }
        string LocationName { [return: MarshalAs(UnmanagedType.BStr)] get; }
        string LocationURL { [return: MarshalAs(UnmanagedType.BStr)] get; }
        bool Busy { get; }
        void Quit();
        void ClientToWindow(ref int pcx, ref int pcy);
        void PutProperty([MarshalAs(UnmanagedType.BStr)] string property, object vtValue);
        object GetProperty([MarshalAs(UnmanagedType.BStr)] string property);
        string Name { [return: MarshalAs(UnmanagedType.BStr)] get; }
        nint HWND { get; }
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProviderNative
    {
        [PreserveSig]
        int QueryService(ref Guid service, ref Guid interfaceId, out nint result);
    }

    [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowserNative
    {
        [PreserveSig] int GetWindow(out nint window);
        [PreserveSig] int ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool enterMode);
        [PreserveSig] int InsertMenusSB(nint sharedMenu, nint menuWidths);
        [PreserveSig] int SetMenuSB(nint sharedMenu, nint holeMenu, nint activeObject);
        [PreserveSig] int RemoveMenusSB(nint sharedMenu);
        [PreserveSig] int SetStatusTextSB([MarshalAs(UnmanagedType.LPWStr)] string statusText);
        [PreserveSig] int EnableModelessSB([MarshalAs(UnmanagedType.Bool)] bool enable);
        [PreserveSig] int TranslateAcceleratorSB(nint message, ushort commandId);
        [PreserveSig] int BrowseObject(nint itemIdList, uint flags);
        [PreserveSig] int GetViewStateStream(uint mode, out nint stream);
        [PreserveSig] int GetControlWindow(uint controlId, out nint window);
        [PreserveSig] int SendControlMsg(uint controlId, uint message, nint wParam, nint lParam, out nint result);
        [PreserveSig] int QueryActiveShellView([MarshalAs(UnmanagedType.Interface)] out IShellViewSelectNative? shellView);
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellViewSelectNative
    {
        [PreserveSig] int GetWindow(out nint window);
        [PreserveSig] int ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool enterMode);
        [PreserveSig] int TranslateAccelerator(nint pmsg);
        [PreserveSig] int EnableModeless([MarshalAs(UnmanagedType.Bool)] bool fEnable);
        [PreserveSig] int UIActivate(uint uState);
        [PreserveSig] int Refresh();
        [PreserveSig] int CreateViewWindow(nint psvPrevious, nint pfs, nint psb, nint prcView, out nint phWnd);
        [PreserveSig] int DestroyViewWindow();
        [PreserveSig] int GetCurrentInfo(nint pfs);
        [PreserveSig] int AddPropertySheetPages(uint dwReserved, nint pfn, nint lparam);
        [PreserveSig] int SaveViewState();
        [PreserveSig] int SelectItem(nint pidlItem, uint uFlags);
        [PreserveSig] int GetItemObject(uint uItem, ref Guid riid, out nint ppv);
    }
}
#endif
