using Avalonia.LogicalTree;
using Tbox.Core;
using Tbox.Desktop.Models;
using Tbox.Desktop.Platform;
using Xunit;

namespace Tbox.Desktop.Tests;

public sealed class RecordingTests
{
#if WINDOWS
    // The Windows test payload carries LibVLC. Decode into a private buffer and never open a native video window.
    [Avalonia.Headless.XUnit.AvaloniaFact]
    public async Task PlaybackStopsOnImmediatePageSwitchAndWhenAClipEndsBeforeTheFirstTick()
    {
        var repository = new DirectoryInfo(AppContext.BaseDirectory);
        while (repository is not null && !File.Exists(Path.Combine(repository.FullName, "assets", "media-test", "fixture.mp4")))
            repository = repository.Parent;
        var path = Path.Combine(Assert.IsType<DirectoryInfo>(repository).FullName, "assets", "media-test", "fixture.mp4");
        using var temp = new TemporaryDirectory();
        using var controller = new DesktopController(new FakePlatform(), () => { }, Path.Combine(temp.Path, "settings.json"));
        var duration = TimeSpan.FromSeconds(2);
        var source = new VideoConversionSource(path, "fixture.mp4", new(320, 240), duration, 10, false, false);
        var editor = new Views.VideoConversionEditor(controller, new RecordingWorkspace(temp.Path), source, () => { }, () => Task.CompletedTask);
        var buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(320 * 240 * 4);
        using var ended = new ManualResetEventSlim();
        try
        {
            editor.Start();
            await editor.PlaybackInitialization;
            var player = Assert.Single(editor.GetLogicalDescendants().OfType<LibVLCSharp.Avalonia.VideoView>()).MediaPlayer;
            Assert.NotNull(player);
            player.SetVideoFormat("RV32", 320, 240, 320 * 4);
            player.SetVideoCallbacks((_, planes) =>
            {
                System.Runtime.InteropServices.Marshal.WriteIntPtr(planes, buffer);
                return IntPtr.Zero;
            }, null, (_, _) => { });
            player.EndReached += (_, _) => ended.Set();
            await editor.TogglePlaybackAsync();
            Assert.True(editor.PlaybackTimerRunning);
            editor.Pause();
            Assert.False(editor.PlaybackTimerRunning);
            for (var i = 0; i < 100 && player.State != LibVLCSharp.Shared.VLCState.Paused; i++) await Task.Delay(20);
            Assert.Equal(LibVLCSharp.Shared.VLCState.Paused, player.State);

            await editor.TogglePlaybackAsync();
            // Deliberately hold this UI turn until the decoder reaches the end.
            Assert.True(ended.Wait(TimeSpan.FromSeconds(10)));
            for (var i = 0; i < 100 && editor.PlaybackTimerRunning; i++) await Task.Delay(20);
            Assert.False(editor.PlaybackTimerRunning);
            Assert.Equal(duration, editor.Track.Position);
        }
        finally
        {
            await editor.ReleaseAsync(() => { });
            System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer);
        }
    }
#endif

    [Theory]
    [InlineData(0, 200, 1, 1)]
    [InlineData(120, 730, 10, 6)]
    [InlineData(500, 1500, 15, 15)]
    [InlineData(0, 650, 10, 7)]
    public void GifUsesIndependentPassesWithIdenticalBoundedSampling(int start, int end, int fps, int frames)
    {
        var options = new RecordingExportOptions(RecordingExportFormat.Gif, fps, new(960, 540),
            new(TimeSpan.FromMilliseconds(start), TimeSpan.FromMilliseconds(end)));
        var (analyze, encode) = RecordingExporter.GifArguments("clip.mp4", "result.gif", "palette.mov", options);
        var filter = Assert.Single(analyze, arg => arg.Contains("palettegen=", StringComparison.Ordinal));
        var sampling = filter.Split(",palettegen=")[0];
        Assert.Contains($"trim=end_frame={frames},", sampling);
        Assert.Contains("palettegen=stats_mode=full", filter);
        Assert.Contains(encode, arg => arg.Contains(sampling, StringComparison.Ordinal) && arg.Contains("paletteuse=", StringComparison.Ordinal));
        Assert.DoesNotContain(analyze.Concat(encode), arg => arg.Contains("split[", StringComparison.Ordinal));
        Assert.Equal("palette.mov", analyze[^1]);
        Assert.Contains("palette.mov", encode);
        Assert.Equal("result.gif", encode[^1]);
    }

    [Fact]
    public void ImportPreservesShortAndMixedWebpFrameDelays()
    {
        using var temp = new TemporaryDirectory();
        var source = Path.Combine(temp.Path, "variable.webp");
        using var pixels = new SkiaSharp.SKBitmap(12, 8);
        using (var stream = File.Create(source))
            new WebpAnimation(new byte[6], [10, 5, 40, 1]).Write(stream, new(12, 8), 100, index =>
            {
                pixels.Erase(new SkiaSharp.SKColor((byte)(40 * index), 10, 90));
                return pixels;
            });
        var (_, duration, starts) = VideoConversionSource.DecodeAnimation(source, temp.Path, default);
        Assert.Equal(56, duration.TotalMilliseconds);
        Assert.Equal(new double[] { 0, 10, 15, 55 }, starts.Select(time => time.TotalMilliseconds));
        Assert.DoesNotContain("duration 0.000", File.ReadAllText(Path.Combine(temp.Path, "frames.txt")));
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public async Task SheetExportReusesWorkerBuffersAndKeepsSampleOrderOffTheUiThread()
    {
        using var temporary = new TemporaryDirectory();
        var output = Path.Combine(temporary.Path, "grid.jpg");
        var times = Enumerable.Range(0, 10).Select(i => TimeSpan.FromSeconds(i)).ToArray();
        var cell = new VideoSize(64, 48);
        var buffers = new System.Collections.Concurrent.ConcurrentDictionary<byte[], byte>();
        await RecordingExporter.WriteSheetAsync(output, cell, times, async (time, buffer, token) =>
        {
            Assert.False(Avalonia.Threading.Dispatcher.UIThread.CheckAccess());
            buffers.TryAdd(buffer, 0);
            if (time == TimeSpan.Zero) await Task.Delay(10, token);
            Array.Fill(buffer, (byte)(time.Seconds * 25));
            for (var i = 3; i < buffer.Length; i += 4) buffer[i] = 255;
        }, null, CancellationToken.None);

        Assert.InRange(buffers.Count, 1, 3);
        using var jpg = SkiaSharp.SKBitmap.Decode(output);
        Assert.Equal(ContactSheetPolicy.SheetSize(cell, 10), new VideoSize(jpg.Width, jpg.Height));
        var layout = ContactSheetPolicy.Layout(cell, 10);
        for (var i = 0; i < layout.Count; i++)
            Assert.InRange((int)jpg.GetPixel(layout[i].X + 32, layout[i].Y + 24).Red, i * 25 - 3, i * 25 + 3);
    }

    [Fact]
    public async Task CancelledSheetStopsReadingAndNeverWritesPartialJpeg()
    {
        using var temporary = new TemporaryDirectory();
        using var cts = new CancellationTokenSource();
        var output = Path.Combine(temporary.Path, "cancelled.jpg");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RecordingExporter.WriteSheetAsync(output,
            new VideoSize(16, 16), [TimeSpan.Zero, TimeSpan.Zero], (_, _, _) =>
            {
                cts.Cancel();
                return Task.CompletedTask;
            }, null, cts.Token));
        Assert.False(File.Exists(output));
    }

    [Fact]
    public void PauseDoesNotAccumulateOutputTimeAndStopFreezesClock()
    {
        var now = TimeSpan.Zero; var timeline = new RecordingTimeline(() => now);
        timeline.Start(); now += TimeSpan.FromSeconds(2); timeline.Pause();
        now += TimeSpan.FromSeconds(100); Assert.Equal(TimeSpan.FromSeconds(2), timeline.Elapsed);
        timeline.Resume(); now += TimeSpan.FromSeconds(3); timeline.Stop(); now += TimeSpan.FromSeconds(50);
        Assert.Equal(TimeSpan.FromSeconds(5), timeline.Elapsed);
        Assert.Equal(RecordingSessionState.Reviewing, timeline.State);
        Assert.Throws<InvalidOperationException>(timeline.Resume);
    }

    [Fact]
    public async Task AudioFailureReleasesWriterBeforeRetryingSilently()
    {
        using var temporary = new TemporaryDirectory();
        var audio = new FakeRecorder { FailStart = true }; var silent = new FakeRecorder();
        var cursors = new List<bool>();
        await using var operation = new RecordingOperation((enabled, cursor, fps) =>
        {
            Assert.Equal(30, fps);
            if (!enabled) Assert.True(audio.Disposed);
            cursors.Add(cursor);
            return enabled ? audio : silent;
        }, new RecordingWorkspace(temporary.Path));
        await operation.StartAsync(true, false, 30);
        // The silent retry keeps the user's "录制鼠标" choice.
        Assert.Equal([false, false], cursors);
        Assert.NotNull(operation.Notice); Assert.True(silent.Started);
        var output = await operation.StopAsync(); Assert.False(output.HasSystemAudio);
        Assert.True(silent.Disposed);
        using var transferred = operation.TransferWorkspace();
        await operation.DisposeAsync(); Assert.True(File.Exists(output.FilePath));
        Assert.Throws<InvalidOperationException>(() => operation.TransferWorkspace());
    }

    [Fact]
    public async Task CancellingPendingStartWaitsForWriterReleaseBeforeDeletingWorkspace()
    {
        using var temporary = new TemporaryDirectory();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recorder = new FakeRecorder { StartSignal = start.Task };
        var operation = new RecordingOperation((_, _, _) => recorder, new RecordingWorkspace(temporary.Path));
        var pending = operation.StartAsync(false, true, 30);
        var cancelled = operation.DisposeAsync().AsTask();
        Assert.False(cancelled.IsCompleted); Assert.True(Directory.Exists(operation.Workspace.SessionDirectory));
        start.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await cancelled;
        Assert.True(recorder.Disposed); Assert.False(Directory.Exists(operation.Workspace.SessionDirectory));
    }

    [Fact]
    public async Task FailedStopCannotTransferAnUnfinishedMaster()
    {
        using var temporary = new TemporaryDirectory();
        var recorder = new FakeRecorder { FailStop = true };
        await using var operation = new RecordingOperation((_, _, _) => recorder, new RecordingWorkspace(temporary.Path));
        await operation.StartAsync(false, true, 30);
        await Assert.ThrowsAsync<IOException>(() => operation.StopAsync());
        Assert.True(recorder.Disposed);
        Assert.Throws<InvalidOperationException>(() => operation.TransferWorkspace());
    }

    [Fact]
    public async Task CancellingPendingStopWaitsForCompletionAndDoesNotTransferFiles()
    {
        using var temporary = new TemporaryDirectory();
        var stop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recorder = new FakeRecorder { StopSignal = stop.Task };
        var operation = new RecordingOperation((_, _, _) => recorder, new RecordingWorkspace(temporary.Path));
        await operation.StartAsync(false, true, 30);
        var pending = operation.StopAsync(); var cancelled = operation.DisposeAsync().AsTask();
        Assert.False(cancelled.IsCompleted); stop.SetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending); await cancelled;
        Assert.False(Directory.Exists(operation.Workspace.SessionDirectory));
    }

    [Fact]
    public async Task CancelledOverwritePreservesDestinationAndDeletesStage()
    {
        using var temporary = new TemporaryDirectory();
        var source = System.IO.Path.Combine(temporary.Path, "master.mp4"); var target = System.IO.Path.Combine(temporary.Path, "saved.mp4");
        await File.WriteAllTextAsync(source, "new recording"); await File.WriteAllTextAsync(target, "existing recording");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RecordingExporter.SaveAtomicallyAsync(source, target, new CancellationToken(true)));
        Assert.Equal("existing recording", await File.ReadAllTextAsync(target));
        Assert.Empty(Directory.GetFiles(temporary.Path, ".tbox-save-*"));
        await RecordingExporter.SaveAtomicallyAsync(source, target, CancellationToken.None);
        Assert.Equal("new recording", await File.ReadAllTextAsync(target));
    }

    [Fact]
    public void StartupCleanupDeletesOnlyExpiredOwnedSessions()
    {
        using var temporary = new TemporaryDirectory();
        using var old = new RecordingWorkspace(temporary.Path); using var recent = new RecordingWorkspace(temporary.Path);
        var unrelated = System.IO.Path.Combine(temporary.Path, "user-folder"); Directory.CreateDirectory(unrelated);
        var now = DateTime.UtcNow;
        Directory.SetLastWriteTimeUtc(old.SessionDirectory, now.AddHours(-25)); Directory.SetLastWriteTimeUtc(unrelated, now.AddDays(-3));
        RecordingWorkspace.CleanupExpired(temporary.Path, now);
        Assert.False(Directory.Exists(old.SessionDirectory)); Assert.True(Directory.Exists(recent.SessionDirectory)); Assert.True(Directory.Exists(unrelated));
    }

    private sealed class FakeRecorder : IRegionRecorder
    {
        public Task StartSignal = Task.CompletedTask, StopSignal = Task.CompletedTask;
        public bool FailStart, FailStop, Started, Disposed;
        private string _path = "";
        public async Task StartAsync(string path, CancellationToken cancellationToken)
        {
            _path = path; await File.WriteAllTextAsync(path, "master"); await StartSignal;
            cancellationToken.ThrowIfCancellationRequested();
            if (FailStart) throw new IOException("audio unavailable"); Started = true;
        }
        public void Pause() { }
        public void Resume() { }
        public async Task<RecordingOutput> StopAsync(CancellationToken cancellationToken)
        { await StopSignal; if (FailStop) throw new IOException("write failed"); return new(_path, false, 1); }
        public void Dispose() { Assert.True(File.Exists(_path)); Disposed = true; }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tbox-recording-tests-" + Guid.NewGuid().ToString("N"));
        public TemporaryDirectory() => Directory.CreateDirectory(Path);
        public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, true); }
    }
}
