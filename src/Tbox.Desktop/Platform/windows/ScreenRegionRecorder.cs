#if WINDOWS
using ScreenRecorderLib;
using Tbox.Core;
using Windows.Graphics;

namespace Tbox.Desktop.Platform;

internal sealed class ScreenRegionRecorder : IDisposable
{
    private readonly DisplayRecordingSource _source;
    private readonly Recorder _recorder;
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<string> _completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? _failure;
    private bool _disposed;

    internal ScreenRegionRecorder(RectInt32 region, bool includeSystemAudio, bool includeCursor, int framesPerSecond)
    {
        framesPerSecond = RecordingFrameRatePolicy.Validate(framesPerSecond);
        var display = ScreenCaptureService.GetDisplayInfo(region);
        var relativeX = region.X - display.Bounds.X;
        var relativeY = region.Y - display.Bounds.Y;
        // Keep ScreenRecorderLib's capture loop draining WGC frames while paused (without encoding them)
        // so a stale paused frame cannot remain wedged in the capture pipeline and leak out on Resume().
        var drainPreview = RecordingRegionPolicy.CalculateCaptureDrainPreviewSize(region.Width, region.Height);
        _source = new DisplayRecordingSource(display.DeviceName)
        {
            RecorderApi = RecorderApi.WindowsGraphicsCapture,
            IsBorderRequired = false,
            IsCursorCaptureEnabled = true,
            SourceRect = new ScreenRect(relativeX, relativeY, region.Width, region.Height),
            OutputSize = new ScreenSize(region.Width, region.Height),
            Stretch = StretchMode.Fill,
            IsVideoFramePreviewEnabled = true,
            VideoFramePreviewSize = new ScreenSize(drainPreview.Width, drainPreview.Height)
        };
        _source.OnFrameRecorded += static (_, _) => { };
        var options = new RecorderOptions
        {
            SourceOptions = new SourceOptions
            {
                RecordingSources = [_source]
            },
            OutputOptions = new OutputOptions
            {
                RecorderMode = RecorderMode.Video,
                OutputFrameSize = new ScreenSize(region.Width, region.Height),
                Stretch = StretchMode.Fill
            },
            VideoEncoderOptions = new VideoEncoderOptions
            {
                Encoder = new H264VideoEncoder
                {
                    BitrateMode = H264BitrateControlMode.CBR,
                    EncoderProfile = H264Profile.Main
                },
                Bitrate = RecordingRegionPolicy.CalculateVideoBitrate(
                    region.Width,
                    region.Height,
                    framesPerSecond),
                Framerate = framesPerSecond,
                IsFixedFramerate = true,
                IsHardwareEncodingEnabled = true,
                IsLowLatencyEnabled = false,
                IsThrottlingDisabled = false,
                IsFragmentedMp4Enabled = false,
                IsMp4FastStartEnabled = true
            },
            AudioOptions = new AudioOptions
            {
                IsAudioEnabled = includeSystemAudio,
                IsOutputDeviceEnabled = includeSystemAudio,
                IsInputDeviceEnabled = false,
                Bitrate = AudioBitrate.bitrate_128kbps,
                Channels = AudioChannels.Stereo
            },
            MouseOptions = new MouseOptions
            {
                IsMousePointerEnabled = includeCursor,
                IsMouseClicksDetected = false
            },
            LogOptions = new LogOptions { IsLogEnabled = false }
        };

        _recorder = Recorder.CreateRecorder(options);
        _recorder.OnStatusChanged += OnStatusChanged;
        _recorder.OnRecordingComplete += OnRecordingComplete;
        _recorder.OnRecordingFailed += OnRecordingFailed;
    }

    internal RecorderStatus Status => _recorder.Status;
    internal string? Failure => Volatile.Read(ref _failure);

    internal async Task StartAsync(string outputPath, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _recorder.Record(outputPath);
        await _started.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
    }

    internal void Pause()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _recorder.Pause();
    }

    internal void Resume()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _recorder.Resume();
    }

    internal async Task<string> StopAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_recorder.Status is not RecorderStatus.Idle and not RecorderStatus.Finishing)
        {
            _recorder.Stop();
        }
        return await _completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private void OnStatusChanged(object? sender, RecordingStatusEventArgs e)
    {
        if (e.Status == RecorderStatus.Recording) _started.TrySetResult();
    }

    private void OnRecordingComplete(object? sender, RecordingCompleteEventArgs e)
    {
        _started.TrySetResult();
        _completed.TrySetResult(e.FilePath);
    }

    private void OnRecordingFailed(object? sender, RecordingFailedEventArgs e)
    {
        var message = string.IsNullOrWhiteSpace(e.Error) ? "录屏中断。" : e.Error;
        Volatile.Write(ref _failure, message);
        var exception = new InvalidOperationException(message);
        _started.TrySetException(exception);
        _completed.TrySetException(exception);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_recorder.Status is RecorderStatus.Recording or RecorderStatus.Paused or RecorderStatus.Finishing)
            {
                if (_recorder.Status is RecorderStatus.Recording or RecorderStatus.Paused)
                    _recorder.Stop();
                // Wait briefly so the writer closes its file handle before workspace cleanup deletes it.
                _completed.Task.Wait(TimeSpan.FromSeconds(3));
            }
        }
        catch
        {
            // Best-effort stop during window teardown; also observes any faulted _completed task.
        }
        if (_completed.Task.IsFaulted) _ = _completed.Task.Exception;
        if (_started.Task.IsFaulted) _ = _started.Task.Exception;
        _recorder.OnStatusChanged -= OnStatusChanged;
        _recorder.OnRecordingComplete -= OnRecordingComplete;
        _recorder.OnRecordingFailed -= OnRecordingFailed;
        try { _recorder.Dispose(); }
        finally { _source.Dispose(); }
    }
}
#endif
