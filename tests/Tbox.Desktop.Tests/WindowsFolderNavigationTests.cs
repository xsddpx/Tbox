#if WINDOWS
using System.Runtime.InteropServices;
using Avalonia.Headless.XUnit;
using Tbox.Desktop.Platform;
using Xunit;

namespace Tbox.Desktop.Tests;

public sealed class WindowsFolderNavigationTests
{
    [Fact]
    public async Task ReadingRecommendationsDoesNotQueueBehindBlockedExplorerOrRunACancelledRefresh()
    {
        using var tracker = new ExplorerFolderTracker();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var blocked = tracker.RunOnStaAsync(() =>
        {
            started.SetResult();
            resume.Wait(TimeSpan.FromSeconds(10));
        }, CancellationToken.None);
        var staleRefreshes = 0;
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            using var cancel = new CancellationTokenSource();
            var refresh = tracker.RunOnStaAsync(() => staleRefreshes++, cancel.Token);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refresh.WaitAsync(TimeSpan.FromSeconds(2)));
            var read = Task.Run(() => tracker.ReadOpenFolders(CancellationToken.None));
            Assert.Empty(await read.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.False(blocked.IsCompleted);
        }
        finally
        {
            resume.Set();
            await blocked.WaitAsync(TimeSpan.FromSeconds(5));
        }
        await tracker.RunOnStaAsync(() => { }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(0, staleRefreshes);
    }

    [Fact]
    public async Task ExplicitJumpProbeRejectsAWindowThatIsNotPumpingMessages()
    {
        // A real window with its own input queue, without touching the user's desktop.
        using var release = new ManualResetEventSlim();
        var ready = new TaskCompletionSource<nint>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var handle = CreateWindowEx(0, "Static", "", 0, 0, 0, 0, 0, -3 /* HWND_MESSAGE */, 0, 0, 0);
            ready.SetResult(handle);
            release.Wait(TimeSpan.FromSeconds(10));
            DestroyWindow(handle);
        }) { IsBackground = true };
        thread.Start();
        try
        {
            var handle = await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotEqual(0, handle);
            var probe = Task.Run(() => FileDialogNavigator.IsResponsive(handle));
            Assert.False(await probe.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.True(thread.IsAlive);
            Assert.False(FileDialogNavigator.IsResponsive(0));
        }
        finally
        {
            release.Set();
            Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
        }
    }

    [AvaloniaFact]
    public async Task FollowsOnlyTheTargetRectangleAndStopsWhenItCloses()
    {
        // Offscreen and non-activating. Child changes must not drive the bar.
        var window = CreateWindowEx(0x08000080, "Static", "", 0x90000000, -30000, -30000, 180, 90, 0, 0, 0, 0);
        Assert.NotEqual(0, window);
        try
        {
            var moved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var changes = new List<FolderDialogChange>();
            using var observation = WindowsDialogObservation.TryStart(window, change =>
            {
                changes.Add(change);
                if (change == FolderDialogChange.Position) moved.TrySetResult();
                if (change == FolderDialogChange.Closed) closed.TrySetResult();
            });
            Assert.NotNull(observation);
            for (var i = 0; i < 20; i++)
            {
                var child = CreateWindowEx(0, "Static", "", 0x50000000, i, 0, 30, 20, window, 0, 0, 0);
                Assert.True(DestroyWindow(child));
            }
            await Task.Delay(200);
            Assert.Empty(changes);
            Assert.True(SetWindowPos(window, 0, -29900, -30000, 0, 0, 0x15));
            await moved.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(DestroyWindow(window));
            window = 0;
            await closed.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal([FolderDialogChange.Position, FolderDialogChange.Closed], changes);
        }
        finally { if (window != 0) DestroyWindow(window); }
    }

    [Fact]
    public async Task OrdinaryWindowsAreNeverAdoptedAsFileDialogs()
    {
        using var platform = new WindowsPlatformServices();
        var ordinary = CreateWindowEx(0, "Static", "", 0, 0, 0, 0, 0, -3, 0, 0, 0);
        Assert.NotEqual(0, ordinary);
        try
        {
            using var navigation = new WindowsFolderNavigation(platform.FolderPicker, platform, () => ordinary);
            Assert.Null(await navigation.FindDialogAsync(null, 0, CancellationToken.None));
            Assert.Null(await navigation.FindDialogAsync(ordinary, 0, CancellationToken.None));
            Assert.Null(navigation.ReadTrackedDialog(ordinary, 0));
            Assert.False((await navigation.JumpToAsync(ordinary, 0, AppContext.BaseDirectory, null, CancellationToken.None)).Success);
        }
        finally { DestroyWindow(ordinary); }
    }

    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)]
    private static extern nint CreateWindowEx(uint extended, string name, string title, uint style, int x, int y,
        int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
#endif
