using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Automation;
using Tbox.Desktop.Platform;
using Forms = System.Windows.Forms;

namespace Tbox.FolderSmoke;

// Integration fixture for disposable Windows runners. It calls the same public
// platform factory as the shared application, without old WinUI test hooks.
internal static class Program
{
    private static int _exitCode = 1;

    [STAThread]
    private static int Main(string[] args)
    {
        if (!OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted")
            throw new InvalidOperationException("Run this interactive fixture only on a disposable GitHub Windows runner.");
        if (args.Length != 1) throw new ArgumentException("Pass a new result directory.");
        var directory = Path.GetFullPath(args[0]);
        if (Directory.Exists(directory)) throw new IOException("Use a new output directory.");
        Directory.CreateDirectory(directory);
        Forms.Application.EnableVisualStyles();
        using var host = new Forms.Form { Text = "Tbox shared folder verification", Width = 560, Height = 240 };
        var protectedText = new Forms.TextBox { Text = "UNCHANGED", Dock = Forms.DockStyle.Top };
        host.Controls.Add(protectedText);
        host.Shown += async (_, _) =>
        {
            var outcomes = new List<object>();
            dynamic? explorer = null;
            var fixtures = Path.Combine(directory, "fixtures");
            Directory.CreateDirectory(fixtures);
            try
            {
                using var platform = new WindowsPlatformServices();
                using var navigation = platform.CreateFolderNavigation();
                navigation.Start();
                var initial = Path.Combine(fixtures, "initial");
                Directory.CreateDirectory(initial);
                var targets = new[] { Path.Combine(fixtures, "目标 A", "同名目录"), Path.Combine(fixtures, "目标 B", "同名目录") };
                for (var i = 0; i < targets.Length; i++) Directory.CreateDirectory(Path.Combine(targets[i], $"TBOX_MARKER_{i}"));
                Process.Start(new ProcessStartInfo("explorer.exe", $"/n,/e,\"{targets[0]}\"") { UseShellExecute = true });
                await UntilAsync(() => (explorer = FindExplorer(targets[0])) is not null, "Explorer window did not appear.");
                var handle = new IntPtr(Convert.ToInt64(explorer!.HWND));
                for (var i = 0; i < targets.Length; i++)
                {
                    if (i > 0) explorer.Navigate(targets[i]);
                    await UntilAsync(() => SamePath(ReadPath(explorer), targets[i]), "Explorer did not reach the fixture directory.");
                    // A newly launched Explorer may take foreground before its
                    // shell view is ready. Exercise an actual focus transition
                    // once the directory exists, as when returning to a window.
                    Focus(host.Handle);
                    await Task.Delay(100);
                    Focus(handle);
                    await UntilAsync(() => SamePath(navigation.CurrentDirectory, targets[i]),
                        $"Foreground folder tracking failed: {navigation.CurrentDirectory}");
                    var opened = await navigation.GetOpenFoldersAsync(CancellationToken.None);
                    if (opened.Count == 0 || !SamePath(opened[0], targets[i]))
                        throw new InvalidOperationException("The most recently used open directory was not recommended first.");
                    // Repeat the open/save transition: the file-name Edit can
                    // retain focus briefly while Ctrl+L is still in the queue.
                    foreach (var kind in new[] { "open", "save", "folder", "tbox-folder", "open", "save", "folder", "tbox-folder" })
                    {
                        host.Activate();
                        Focus(host.Handle);
                        await Task.Delay(100);
                        var title = "Tbox Folder " + Guid.NewGuid().ToString("N");
                        var marker = $"TBOX_MARKER_{i}";
                        var target = targets[i];
                        if (kind == "tbox-folder")
                        {
                            var pickerWorker = Task.Run(() => ExerciseDialogAsync(navigation, title, target, marker, directory,
                                hasFileName: false, owner: host));
                            var selected = platform.FolderPicker.Show(host.Handle, title);
                            var outcome = await pickerWorker;
                            if (selected is not null) throw new InvalidOperationException("Jumping or closing selected a folder without confirmation.");
                            outcomes.Add(new { kind, target, outcome.elapsedMs, markerVerified = true });
                            continue;
                        }
                        using Forms.CommonDialog dialog = kind == "folder"
                            ? new Forms.FolderBrowserDialog { Description = title, UseDescriptionForTitle = true, InitialDirectory = initial }
                            : kind == "save" ? new Forms.SaveFileDialog() : new Forms.OpenFileDialog();
                        if (dialog is Forms.FileDialog fileDialog)
                        {
                            fileDialog.Title = title; fileDialog.InitialDirectory = initial;
                            fileDialog.FileName = "TBOX_FILENAME_UNCHANGED";
                        }
                        var useBar = kind == "save" && i == 1;
                        var worker = Task.Run(() => ExerciseDialogAsync(navigation, title, target, marker, directory, kind != "folder",
                            barOwner: useBar ? host : null));
                        dialog.ShowDialog(host);
                        var result = await worker;
                        outcomes.Add(new { kind, target, result.elapsedMs, markerVerified = true, usedBar = useBar });
                    }
                }
                host.Activate();
                Focus(host.Handle);
                var unsupported = await navigation.JumpAsync(Tbox.Core.ShortcutPolicy.Default(Tbox.Core.HotkeyAction.Folder, false), CancellationToken.None);
                if (unsupported.Success || protectedText.Text != "UNCHANGED")
                    throw new InvalidOperationException("An unsupported window was changed or accepted.");
                navigation.Stop();
                explorer.Navigate(targets[0]);
                await UntilAsync(() => SamePath(ReadPath(explorer), targets[0]), "Explorer navigation after stop failed.");
                Focus(handle);
                await Task.Delay(500);
                if (!SamePath(navigation.CurrentDirectory, targets[1])) throw new InvalidOperationException("Stopped tracker still changed directory.");
                navigation.Start();
                await UntilAsync(() => SamePath(navigation.CurrentDirectory, targets[0]), "Tracker did not resume after restart.");
                await WriteAsync(directory, new { success = true, trackedDirectories = targets.Length,
                    dialogs = outcomes, unsupportedWindowUnchanged = true, stopAndRestartVerified = true });
                _exitCode = 0;
            }
            catch (Exception error)
            {
                await WriteAsync(directory, new { success = false, dialogs = outcomes, error = error.ToString() });
                var log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tbox", "tbox.log");
                if (File.Exists(log)) File.Copy(log, Path.Combine(directory, "tbox.log"));
            }
            finally
            {
                try { explorer?.Quit(); } catch (Exception) { }
                host.Close();
            }
        };
        Forms.Application.Run(host);
        return _exitCode;
    }

    private static async Task<(long elapsedMs, string marker)> ExerciseDialogAsync(
        IFolderNavigation navigation, string title, string target, string marker, string directory, bool hasFileName,
        Forms.Form? owner = null, Forms.Form? barOwner = null)
    {
        nint dialog = 0;
        try
        {
            await UntilAsync(() => (dialog = FindWindow(null, title)) != 0, "Standard dialog did not appear.");
            // FindWindow can see the HWND before ShowDialog has made it visible
            // or activated it. Wait for the native modal transition to finish.
            await UntilAsync(() => IsWindowVisible(dialog) && GetForegroundWindow() == dialog,
                "The standard dialog did not become visible and foreground.");
            if (hasFileName) await UntilAsync(() => HasFileName(dialog), "The dialog file-name editor was not ready.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var clock = Stopwatch.StartNew();
            var shortcut = Tbox.Core.ShortcutPolicy.Default(Tbox.Core.HotkeyAction.Folder, false);
            // Model a just-opened browser picker before the user clicks. Passive
            // discovery and recommendations must leave both focus and text alone.
            FolderDialogTarget? candidate = null;
            if (hasFileName)
            {
                var before = FocusedControl(dialog);
                using (var interrupted = new CancellationTokenSource())
                {
                    var pending = navigation.FindDialogAsync(null, 0, interrupted.Token);
                    interrupted.Cancel();
                    try
                    {
                        if (await pending is not null) throw new InvalidOperationException("A cancelled picker observation produced a target.");
                    }
                    catch (OperationCanceledException) when (interrupted.IsCancellationRequested) { }
                }
                candidate = await navigation.FindDialogAsync(null, 0, timeout.Token);
                if (candidate?.Id != dialog.ToInt64()) throw new InvalidOperationException("The native file dialog was not recognized.");
                var opened = await navigation.GetOpenFoldersAsync(timeout.Token);
                if (opened.Count == 0 || !SamePath(opened[0], target))
                    throw new InvalidOperationException("The picker did not retain the last open Explorer folder.");
                if (GetForegroundWindow() != dialog || before == 0 || FocusedControl(dialog) != before || !HasFileName(dialog))
                    throw new InvalidOperationException("Passive observation changed the picker focus or file name.");
            }
            FolderNavigationResult result;
            if (barOwner is not null && candidate is not null)
            {
                result = await JumpOnOwnerAsync(barOwner, async () =>
                {
                    using var bar = new Forms.Form { Text = "Folder bar focus fixture", ShowInTaskbar = false };
                    bar.Show();
                    Focus(bar.Handle);
                    var retained = await navigation.FindDialogAsync(candidate.Id, bar.Handle, timeout.Token);
                    if (retained?.Id != candidate.Id) throw new InvalidOperationException("The original dialog was lost while the bar had focus.");
                    var rejected = await navigation.JumpToAsync(candidate.Id, 0, target, null, timeout.Token);
                    if (rejected.Success || GetForegroundWindow() != bar.Handle)
                        throw new InvalidOperationException("An unrelated foreground window was accepted.");
                    return await navigation.JumpToAsync(candidate.Id, bar.Handle, target, null, timeout.Token);
                }, timeout.Token);
            }
            else result = owner is null ? await navigation.JumpAsync(shortcut, timeout.Token)
                : await JumpOnOwnerAsync(owner, () => navigation.JumpAsync(shortcut, timeout.Token), timeout.Token);
            if (!result.Success) throw new InvalidOperationException(result.Message);
            if (!SamePath(navigation.CurrentDirectory, target)) throw new InvalidOperationException("Tracker returned a different parent directory.");
            // Same basename in two different parents makes a loose address-bar
            // match insufficient. Require the unique directory marker in the UI.
            await UntilAsync(() => HasMarker(dialog, marker), "The dialog did not display the target's unique marker.");
            if (hasFileName && !HasFileName(dialog)) throw new InvalidOperationException("Folder navigation changed the file name.");
            return (clock.ElapsedMilliseconds, marker);
        }
        catch
        {
            var windows = new List<object>();
            EnumWindows((window, _) =>
            {
                GetWindowThreadProcessId(window, out var process);
                if (process == Environment.ProcessId) windows.Add(WindowInfo(window));
                return true;
            }, 0);
            var controls = new List<object>();
            if (dialog != 0) EnumChildWindows(dialog, (window, _) => { controls.Add(WindowInfo(window)); return true; }, 0);
            await File.WriteAllTextAsync(Path.Combine(directory, "windows.json"),
                JsonSerializer.Serialize(new { target = WindowInfo(dialog), foreground = WindowInfo(GetForegroundWindow()), windows, controls },
                    new JsonSerializerOptions { WriteIndented = true }));
            throw;
        }
        finally { if (dialog != 0) PostMessage(dialog, 0x0010, 0, 0); }
    }

    private static Task<FolderNavigationResult> JumpOnOwnerAsync(Forms.Form owner, Func<Task<FolderNavigationResult>> jump, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<FolderNavigationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        owner.BeginInvoke(async () =>
        {
            try { completion.TrySetResult(await jump()); }
            catch (Exception error) { completion.TrySetException(error); }
        });
        return completion.Task.WaitAsync(cancellationToken);
    }

    private static object WindowInfo(nint window)
    {
        var title = new System.Text.StringBuilder(256); GetWindowText(window, title, title.Capacity);
        var type = new System.Text.StringBuilder(64); GetClassName(window, type, type.Capacity);
        GetWindowThreadProcessId(window, out var process);
        return new { handle = window.ToInt64(), parent = GetParent(window).ToInt64(), id = GetDlgCtrlID(window), process,
            title = title.ToString(), type = type.ToString(), visible = IsWindowVisible(window) };
    }

    private static bool HasFileName(nint dialog)
    {
        try
        {
            return AutomationElement.FromHandle(dialog).FindFirst(TreeScope.Descendants,
                new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                    new PropertyCondition(ValuePattern.ValueProperty, "TBOX_FILENAME_UNCHANGED"))) is not null;
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException) { return false; }
    }

    private static nint FocusedControl(nint dialog)
    {
        var info = new NativeMethods.GuiThreadInfo { size = Marshal.SizeOf<NativeMethods.GuiThreadInfo>() };
        return NativeMethods.GetGUIThreadInfo(GetWindowThreadProcessId(dialog, out _), ref info) ? info.focusWindow : 0;
    }

    private static bool HasMarker(nint dialog, string marker)
    {
        try
        {
            return AutomationElement.FromHandle(dialog).FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.NameProperty, marker)) is not null;
        }
        catch (Exception error) when (error is ElementNotAvailableException or InvalidOperationException or COMException) { return false; }
    }

    private static dynamic? FindExplorer(string path)
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
        foreach (dynamic window in shell.Windows())
            try { if (SamePath(ReadPath(window), path)) return window; }
            catch (COMException) { }
        return null;
    }
    private static string? ReadPath(dynamic window)
    { try { return window.Document.Folder.Self.Path; } catch (Exception) { return null; } }
    private static bool SamePath(string? actual, string expected) => actual is not null &&
        string.Equals(Path.TrimEndingDirectorySeparator(actual), Path.TrimEndingDirectorySeparator(expected), StringComparison.OrdinalIgnoreCase);
    private static async Task UntilAsync(Func<bool> predicate, string message)
    {
        var clock = Stopwatch.StartNew();
        while (!predicate())
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(12)) throw new TimeoutException(message);
            await Task.Delay(50);
        }
    }
    private static Task WriteAsync(string directory, object result) => File.WriteAllTextAsync(Path.Combine(directory, "result.json"),
        JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
    private static void Focus(nint window)
    {
        var current = GetCurrentThreadId();
        var target = GetWindowThreadProcessId(window, out _);
        var foreground = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        if (foreground != current) AttachThreadInput(current, foreground, true);
        if (target != current && target != foreground) AttachThreadInput(current, target, true);
        try { BringWindowToTop(window); SetForegroundWindow(window); }
        finally
        {
            if (target != current && target != foreground) AttachThreadInput(current, target, false);
            if (foreground != current) AttachThreadInput(current, foreground, false);
        }
        if (GetForegroundWindow() != window) throw new InvalidOperationException("Could not focus the disposable test window.");
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindWindowW")] private static extern nint FindWindow(string? className, string title);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    private delegate bool EnumWindowCallback(nint window, nint parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowCallback callback, nint parameter);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, EnumWindowCallback callback, nint parameter);
    [DllImport("user32.dll")] private static extern nint GetParent(nint window);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, System.Text.StringBuilder text, int maximum);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, System.Text.StringBuilder text, int maximum);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(nint window);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint from, uint to, bool attach);
}
