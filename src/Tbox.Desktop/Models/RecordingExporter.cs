using System.Diagnostics;
using System.Globalization;
using SkiaSharp;
using Tbox.Core;

namespace Tbox.Desktop.Models;

public static class RecordingExporter
{
    public static string FfmpegPath => Environment.GetEnvironmentVariable("TBOX_FFMPEG") ?? Path.Combine(
        AppContext.BaseDirectory, "ThirdParty", "FFmpeg", "bin", OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg");

    private static string Seconds(TimeSpan value) => value.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);

    public static IReadOnlyList<string> Arguments(string source, string destination, RecordingExportOptions options, bool recording = true)
    {
        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-protocol_whitelist", "file,pipe" };
        // Input seeking keeps long recordings fast; -t then bounds the decoded length.
        if (options.Range.Start > TimeSpan.Zero) args.AddRange(["-ss", Seconds(options.Range.Start)]);
        args.AddRange(["-i", source, "-t", Seconds(options.Range.Length)]);
        var scale = $"scale={options.Size.Width}:{options.Size.Height}:flags=lanczos";
        var fps = "fps=" + options.FramesPerSecond.ToString(CultureInfo.InvariantCulture);
        switch (options.Format)
        {
            case RecordingExportFormat.Gif:
                args.AddRange(["-an", "-filter_complex", $"[0:V:0]{fps},{scale},split[base][palette_source];[palette_source]palettegen=stats_mode=diff[palette];" +
                    "[base][palette]paletteuse=dither=sierra2_4a[out]", "-loop", "0"]);
                args.AddRange(["-map", "[out]"]);
                break;
            case RecordingExportFormat.WebP:
                args.AddRange(["-map", "0:V:0", "-an", "-vf", $"{fps},{scale}", "-c:v", "libwebp_anim", "-quality", "80", "-loop", "0"]);
                break;
            case RecordingExportFormat.Mp4:
                var bitrate = RecordingRegionPolicy.CalculateVideoBitrate(options.Size.Width, options.Size.Height, options.FramesPerSecond);
                args.AddRange(["-map", "0:V:0", "-vf", $"{fps},{scale},format=nv12", "-c:v", OperatingSystem.IsMacOS() ? "h264_videotoolbox" : "h264_mf"]);
                // camera_record keeps Media Foundation at constant frame rate instead of dropping frames; VideoToolbox may fall back to software.
                args.AddRange(OperatingSystem.IsMacOS() ? ["-allow_sw", "1"] : ["-scenario", "camera_record", "-rate_control", "cbr"]);
                args.AddRange(["-b:v", bitrate.ToString(CultureInfo.InvariantCulture), "-g", (options.FramesPerSecond * 2).ToString(CultureInfo.InvariantCulture),
                    "-map", "0:a:0?", "-c:a", recording ? "copy" : "aac", "-movflags", "+faststart"]);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(options), "宫格图通过逐帧截取生成。");
        }
        args.AddRange(["-progress", "pipe:1", "-nostats", destination]); return args;
    }

    public static IReadOnlyList<string> FrameArguments(string source, TimeSpan time, VideoSize size) =>
    [
        "-hide_banner", "-loglevel", "error", "-nostdin", "-protocol_whitelist", "file,pipe",
        // Several single-frame requests can run together. Avoid a full CPU-sized pool for each decoder.
        "-threads", "2", "-filter_threads", "2", "-ss", Seconds(time), "-i", source, "-map", "0:V:0", "-frames:v", "1", "-an",
        "-vf", $"scale={size.Width}:{size.Height}:flags=lanczos,format=bgra", "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1"
    ];

    public static Task<string> ExportAsync(string source, string destination, RecordingExportOptions options, VideoSize size,
        TimeSpan duration, IProgress<double>? progress, CancellationToken token) =>
        ExportAsync(source, destination, options, size, duration, progress, token, null);

    internal static async Task<string> ProbeAsync(string path, string demuxer, CancellationToken token)
    {
        using var process = Start(["-hide_banner", "-nostdin", "-protocol_whitelist", "file,pipe", "-f", demuxer, "-i", path,
            "-map", "0:V:0", "-frames:v", "1", "-an", "-c:v", "rawvideo", "-f", "null", "pipe:1"]);
        var output = process.StandardError.ReadToEndAsync(token);
        await RunProcessAsync(process, () => Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, token), output), output, token);
        return await output;
    }

    internal static async Task AssembleAnimationAsync(string manifest, string destination, CancellationToken token)
    {
        using var process = Start(["-hide_banner", "-nostdin", "-loglevel", "error", "-y", "-protocol_whitelist", "file,pipe",
            "-f", "concat", "-safe", "0", "-i", manifest, "-c:v", "qtrle", "-pix_fmt", "argb", "-fps_mode", "passthrough", "-enc_time_base", "demux", "-video_track_timescale", "1000", destination]);
        await RunAsync(process, () => process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, token), token);
    }

    // destination belongs to the session workspace, never directly to the user's selected file.
    internal static async Task<string> ExportAsync(string source, string destination, RecordingExportOptions options, VideoSize sourceSize,
        TimeSpan duration, IProgress<double>? progress, CancellationToken cancellationToken, VideoConversionSource? media)
    {
        if ((media is null || media.IsRecording) && options.CopiesMaster(sourceSize, duration)) return source;
        if (!File.Exists(FfmpegPath)) throw new FileNotFoundException("导出组件缺失，仍可保存未修改的 MP4。", FfmpegPath);
        var success = false;
        try
        {
            if (options.Format == RecordingExportFormat.ContactSheet) await ExportSheetAsync(source, destination, options, progress, cancellationToken, media);
            else await TranscodeAsync(source, destination, options, progress, cancellationToken, media is null || media.IsRecording);
            if (!File.Exists(destination) || new FileInfo(destination).Length == 0) throw new InvalidOperationException("导出失败，源素材仍保留。");
            success = true; progress?.Report(1); return destination;
        }
        finally { if (!success) try { File.Delete(destination); } catch (IOException) { } }
    }

    private static async Task TranscodeAsync(string source, string destination, RecordingExportOptions options, IProgress<double>? progress,
        CancellationToken cancellationToken, bool recording)
    {
        var length = options.Range.Length;
        using var process = Start(Arguments(source, destination, options, recording));
        await RunAsync(process, async () =>
        {
            while (await process.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal) && length > TimeSpan.Zero &&
                    long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out var micros))
                    progress?.Report(Math.Clamp(micros / (length.TotalMilliseconds * 1000), 0, .99));
        }, cancellationToken);
    }

    private static Task ExportSheetAsync(string source, string destination, RecordingExportOptions options, IProgress<double>? progress,
        CancellationToken cancellationToken, VideoConversionSource? media)
    {
        var cell = options.Size;
        var count = ContactSheetPolicy.ValidateCount(options.FrameCount);
        var times = media?.SampleTimes(options.Range, count) ?? ContactSheetPolicy.SampleTimes(options.Range, RecordingFrameRatePolicy.RecordingFrameRate, count);
        return WriteSheetAsync(destination, cell, times,
            (time, buffer, token) => ReadFrameIntoAsync(source, time, cell, buffer, token), progress, cancellationToken);
    }

    // Keep allocation, drawing and JPEG compression off the UI thread, even for a synchronous frame reader.
    internal static Task WriteSheetAsync(string destination, VideoSize cell, IReadOnlyList<TimeSpan> times,
        Func<TimeSpan, byte[], CancellationToken, Task> readFrame, IProgress<double>? progress, CancellationToken cancellationToken)
        => Task.Run(async () =>
    {
        var sheet = ContactSheetPolicy.SheetSize(cell, times.Count);
        var layout = ContactSheetPolicy.Layout(cell, times.Count);
        var info = new SKImageInfo(cell.Width, cell.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var surface = SKSurface.Create(new SKImageInfo(sheet.Width, sheet.Height, SKColorType.Bgra8888, SKAlphaType.Opaque))
            ?? throw new InvalidOperationException("无法创建宫格画布。");
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Black);
        using var customTypeface = SKTypeface.FromFamilyName("Arial", SKFontStyle.Bold);
        var typeface = customTypeface ?? SKTypeface.Default;
        using var paint = new SKPaint { Color = SKColors.White, IsAntialias = true, Typeface = typeface, TextSize = ContactSheetPolicy.LabelSize };
        var workers = Math.Min(times.Count, Math.Clamp(Environment.ProcessorCount, 1, 3));
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = cancellationToken };
        var next = -1;
        var completed = 0;
        var drawLock = new object();
        await Parallel.ForEachAsync(Enumerable.Range(0, workers), parallel, async (_, token) =>
        {
            // A worker reuses one raw frame. Only the drawing step needs exclusive access to Skia.
            var buffer = new byte[checked(info.RowBytes * info.Height)];
            while (true)
            {
                var i = Interlocked.Increment(ref next);
                if (i >= times.Count) break;
                token.ThrowIfCancellationRequested();
                await readFrame(times[i], buffer, token);
                lock (drawLock)
                {
                    token.ThrowIfCancellationRequested();
                    DrawCell(canvas, paint, layout[i], info, buffer);
                    progress?.Report(++completed / (times.Count + 1.0));
                }
            }
        });
        cancellationToken.ThrowIfCancellationRequested();
        using var snapshot = surface.Snapshot();
        using var encoded = snapshot.Encode(SKEncodedImageFormat.Jpeg, RecordingExportProfiles.Get(RecordingExportFormat.ContactSheet).Quality!.Value)
            ?? throw new InvalidOperationException("无法编码宫格图。");
        cancellationToken.ThrowIfCancellationRequested();
        using var file = File.Create(destination);
        encoded.SaveTo(file);
        cancellationToken.ThrowIfCancellationRequested();
    }, cancellationToken);

    private static unsafe void DrawCell(SKCanvas canvas, SKPaint paint, SheetCell cell, SKImageInfo info, byte[] buffer)
    {
        fixed (byte* ptr = buffer)
        {
            using var pixmap = new SKPixmap(info, (nint)ptr, info.RowBytes);
            using var image = SKImage.FromPixels(pixmap) ?? throw new InvalidOperationException("帧数据无效。");
            canvas.DrawImage(image, cell.X, cell.Y);
        }
        var bounds = new SKRect(); paint.MeasureText(cell.Label, ref bounds);
        canvas.DrawText(cell.Label, cell.LabelX - bounds.Left, cell.LabelY - bounds.Top, paint);
    }

    internal static async Task<byte[]> ReadFrameAsync(string source, TimeSpan time, VideoSize size, CancellationToken cancellationToken)
    {
        var buffer = new byte[checked(size.Width * size.Height * 4)];
        await ReadFrameIntoAsync(source, time, size, buffer, cancellationToken);
        return buffer;
    }

    private static async Task ReadFrameIntoAsync(string source, TimeSpan time, VideoSize size, byte[] buffer, CancellationToken cancellationToken)
    {
        // The writer's final timestamp can land a frame short of the measured duration; step back to the last decodable frame.
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var at = time - TimeSpan.FromSeconds(attempt / (double)RecordingFrameRatePolicy.RecordingFrameRate);
            cancellationToken.ThrowIfCancellationRequested();
            if (await TryReadFrameAsync(source, at < TimeSpan.Zero ? TimeSpan.Zero : at, size, buffer, cancellationToken)) return;
        }
        throw new InvalidOperationException("截取宫格图画面失败，源素材仍保留。");
    }

    private static async Task<bool> TryReadFrameAsync(string source, TimeSpan time, VideoSize size, byte[] buffer, CancellationToken cancellationToken)
    {
        var read = 0;
        using var process = Start(FrameArguments(source, time, size));
        await RunAsync(process, async () =>
        {
            var stream = process.StandardOutput.BaseStream;
            while (read < buffer.Length && await stream.ReadAsync(buffer.AsMemory(read), cancellationToken) is var count and > 0) read += count;
            await stream.CopyToAsync(Stream.Null, cancellationToken);
        }, cancellationToken);
        return read == buffer.Length;
    }

    private static Process Start(IReadOnlyList<string> arguments)
    {
        var info = new ProcessStartInfo(FfmpegPath) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in arguments) info.ArgumentList.Add(arg);
        var process = new Process { StartInfo = info };
        if (!process.Start()) { process.Dispose(); throw new InvalidOperationException("无法启动导出组件。"); }
        return process;
    }

    private static Task RunAsync(Process process, Func<Task> readOutput, CancellationToken cancellationToken) =>
        RunProcessAsync(process, readOutput, process.StandardError.ReadToEndAsync(), cancellationToken);

    private static async Task RunProcessAsync(Process process, Func<Task> readOutput, Task<string> errors, CancellationToken cancellationToken)
    {
        var success = false;
        try
        {
            using var registration = cancellationToken.Register(() => Kill(process));
            await readOutput();
            await process.WaitForExitAsync(cancellationToken);
            var error = await errors;
            cancellationToken.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? "导出失败，源素材仍保留。" : error.Trim());
            success = true;
        }
        finally
        {
            if (!success)
            {
                Kill(process);
                try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (Exception error) when (error is InvalidOperationException or TimeoutException) { }
                try { await errors.WaitAsync(TimeSpan.FromSeconds(2)); }
                catch (Exception) { }
            }
        }
    }

    public static async Task SaveAtomicallyAsync(string source, string destination, CancellationToken cancellationToken)
    {
        if (Path.GetFullPath(source) == Path.GetFullPath(destination)) return;
        var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!, ".tbox-save-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using (var input = File.OpenRead(source))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                await input.CopyToAsync(output, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, true);
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void Kill(Process process)
    { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } }
}
