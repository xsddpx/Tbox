using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using LibVLCSharp.Shared;
using Tbox.Core;
using Tbox.Desktop.Models;

if (args.Length < 3) throw new ArgumentException("参数：测试 MP4、输出目录、FFmpeg 路径、可选 VLC 目录。");
var source = Path.GetFullPath(args[0]); var output = Path.GetFullPath(args[1]);
Directory.CreateDirectory(output);
Environment.SetEnvironmentVariable("TBOX_FFMPEG", Path.GetFullPath(args[2]));
if (args.Length > 3) Environment.SetEnvironmentVariable("TBOX_VLC_DIRECTORY", Path.GetFullPath(args[3]));
using var engine = MediaRuntime.Create();
using var media = new Media(engine, source, FromType.FromPath);
using var player = new MediaPlayer(engine);
var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
player.EndReached += (_, _) => ended.TrySetResult();
player.EncounteredError += (_, _) => ended.TrySetException(new InvalidOperationException("LibVLC 解码失败。"));
var frames = 0; var buffer = Marshal.AllocHGlobal(320 * 240 * 4);
try
{
    player.SetVideoFormat("RV32", 320, 240, 320 * 4);
    player.SetVideoCallbacks((_, planes) => { Marshal.WriteIntPtr(planes, buffer); return IntPtr.Zero; }, null,
        (_, _) => Interlocked.Increment(ref frames));
    if (!player.Play(media)) throw new InvalidOperationException("无法开始播放。");
    await ended.Task.WaitAsync(TimeSpan.FromSeconds(30));
    await Task.Run(player.Stop);
    if (frames < 2) throw new InvalidOperationException("没有解码出连续的视频帧。");
}
finally { await Task.Run(player.Stop); player.Media = null; Marshal.FreeHGlobal(buffer); }
var gif = Path.Combine(output, "export.gif"); var webp = Path.Combine(output, "export.webp");
var fixtureSize = new VideoSize(320, 240); var fixtureLength = TimeSpan.FromSeconds(2);
var whole = new RecordingTimeRange(TimeSpan.Zero, fixtureLength);
await RecordingExporter.ExportAsync(source, gif, new(RecordingExportFormat.Gif, 12, fixtureSize, whole), fixtureSize, fixtureLength, null, CancellationToken.None);
await RecordingExporter.ExportAsync(source, webp, new(RecordingExportFormat.WebP, 24, fixtureSize, whole), fixtureSize, fixtureLength, null, CancellationToken.None);
var gifBytes = await File.ReadAllBytesAsync(gif);
if (!gifBytes.AsSpan(0, 6).SequenceEqual("GIF89a"u8) || BitConverter.ToUInt16(gifBytes, 6) != 320 || BitConverter.ToUInt16(gifBytes, 8) != 240)
    throw new InvalidOperationException("GIF 格式或不放大尺寸检查失败。");
var webpBytes = await File.ReadAllBytesAsync(webp);
var animatedFrames = 0;
var webpDuration = 0; var webpLoop = -1; var webpWidth = 0; var webpHeight = 0;
for (var cursor = 12; cursor + 8 <= webpBytes.Length;)
{
    if (webpBytes.AsSpan(cursor, 4).SequenceEqual("ANMF"u8)) { animatedFrames++; webpDuration += UInt24(webpBytes, cursor + 20); }
    if (webpBytes.AsSpan(cursor, 4).SequenceEqual("ANIM"u8)) webpLoop = BitConverter.ToUInt16(webpBytes, cursor + 12);
    if (webpBytes.AsSpan(cursor, 4).SequenceEqual("VP8X"u8)) { webpWidth = UInt24(webpBytes, cursor + 12) + 1; webpHeight = UInt24(webpBytes, cursor + 15) + 1; }
    var size = checked((int)BitConverter.ToUInt32(webpBytes, cursor + 4)); cursor = checked(cursor + 8 + size + size % 2);
}
if (!webpBytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !webpBytes.AsSpan(8, 4).SequenceEqual("WEBP"u8) || animatedFrames < 2 ||
    webpLoop != 0 || webpWidth != 320 || webpHeight != 240 || Math.Abs(webpDuration - 2000) > 150)
    throw new InvalidOperationException("WebP 不是有效的循环动画。");
var (gifFrames, gifDuration) = GifFrames(gifBytes);
if (gifFrames != 24 || Math.Abs(gifDuration - 2000) > 100) throw new InvalidOperationException("GIF 帧率或时长错误。");
// Exercise the foreground preview with the packaged decoders, including cancellation mid-loop.
foreach (var path in new[] { source, gif, webp })
{
    var item = new ShelfSession().AddFile(path, animated: ShelfMedia.IsAnimatedWebP(path))!;
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    byte[]? first = null;
    var changed = false;
    try
    {
        await ShelfPlayback.PlayAsync(item, new VideoSize(160, 120), TimeSpan.Zero, (pixels, position) =>
        {
            if (pixels.Length != 160 * 120 * 4) throw new InvalidDataException("暂存台预览尺寸错误。");
            first ??= pixels.ToArray();
            if (position > TimeSpan.Zero && !pixels.AsSpan().SequenceEqual(first))
            {
                changed = true;
                timeout.Cancel();
            }
            return Task.CompletedTask;
        }, timeout.Token);
    }
    catch (OperationCanceledException) when (timeout.IsCancellationRequested) { }
    if (!changed) throw new InvalidOperationException($"暂存台未能连续播放 {Path.GetFileName(path)}。");
}
var copy = Path.Combine(output, "copy.mp4");
await RecordingExporter.SaveAtomicallyAsync(source, copy, CancellationToken.None);
var sourceHash = SHA256.HashData(await File.ReadAllBytesAsync(source));
var copyHash = SHA256.HashData(await File.ReadAllBytesAsync(copy));
if (!sourceHash.SequenceEqual(copyHash))
    throw new InvalidOperationException("MP4 直接复制改变了母版内容。");
// An unchanged MP4 is the master itself; trimming, rate or size changes re-encode with the platform's hardware encoder.
var masterOptions = new RecordingExportOptions(RecordingExportFormat.Mp4, 30, fixtureSize, whole);
if (await RecordingExporter.ExportAsync(source, Path.Combine(output, "unused.mp4"), masterOptions, fixtureSize, fixtureLength, null, CancellationToken.None) != source)
    throw new InvalidOperationException("未修改的 MP4 没有直接使用母版。");
var trimmed = Path.Combine(output, "trimmed.mp4");
var trim = new RecordingTimeRange(TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1.5));
await RecordingExporter.ExportAsync(source, trimmed, new(RecordingExportFormat.Mp4, 10, new(160, 120), trim), fixtureSize, fixtureLength, null, CancellationToken.None);
var mp4 = await Probe(trimmed);
if (mp4.Width != 160 || mp4.Height != 120 || mp4.Frames != 10) throw new InvalidOperationException($"重编码 MP4 尺寸、帧数或截取错误：{mp4}。");
var trimmedGif = Path.Combine(output, "trimmed.gif");
await RecordingExporter.ExportAsync(source, trimmedGif, new(RecordingExportFormat.Gif, 5, new(160, 120), trim), fixtureSize, fixtureLength, null, CancellationToken.None);
var trimmedGifBytes = await File.ReadAllBytesAsync(trimmedGif);
if (BitConverter.ToUInt16(trimmedGifBytes, 6) != 160 || BitConverter.ToUInt16(trimmedGifBytes, 8) != 120 || GifFrames(trimmedGifBytes) != (5, 1000))
    throw new InvalidOperationException("截取 GIF 的尺寸或帧数错误。");
var sheet = Path.Combine(output, "sheet.jpg");
var cell = RecordingSizePolicy.FitLongEdge(fixtureSize, 200, false);
await RecordingExporter.ExportAsync(source, sheet, new(RecordingExportFormat.ContactSheet, 0, cell, whole), fixtureSize, fixtureLength, null, CancellationToken.None);
using (var image = SkiaSharp.SKBitmap.Decode(sheet) ?? throw new InvalidOperationException("六宫格不是可解码的 JPG。"))
{
    var expected = ContactSheetPolicy.SheetSize(cell);
    if (image.Width != expected.Width || image.Height != expected.Height || expected != new VideoSize(648, 2 * (150 + 28) + 36))
        throw new InvalidOperationException($"六宫格尺寸错误：{image.Width} × {image.Height}。");
    // Margins stay black (within JPEG noise); each frame cell carries the fixture's picture.
    static int Sum(SkiaSharp.SKColor c) => c.Red + c.Green + c.Blue;
    var label = Enumerable.Range(0, ContactSheetPolicy.LabelStrip).Any(dy => Enumerable.Range(0, 30).Any(dx => Sum(image.GetPixel(12 + dx, 12 + cell.Height + dy)) > 600));
    if (Sum(image.GetPixel(4, 4)) > 40 || Sum(image.GetPixel(12 + cell.Width / 2, 12 + cell.Height / 2)) < 120 || !label)
        throw new InvalidOperationException("六宫格版式或画面错误。");
}
// A high-frame-rate source must keep its duration when sampled down to a 10 FPS GIF.
foreach (var delay in new[] { 10, 40 })
{
    using var workspace = new RecordingWorkspace(output);
    var input = Path.Combine(output, $"short-delay-{delay}.webp");
    using var pixels = new SkiaSharp.SKBitmap(32, 16);
    using (var stream = File.Create(input))
        new WebpAnimation(new byte[6], Enumerable.Repeat(delay, 100).ToArray()).Write(stream, new(32, 16), 100, i =>
        {
            pixels.Erase(new SkiaSharp.SKColor((byte)(i * 17 % 255), (byte)(i * 93 % 255), (byte)(i * 73 % 255)));
            return pixels;
        });
    var animation = await VideoConversionSource.OpenAsync(input, workspace, CancellationToken.None);
    var expectedMs = delay * 100;
    if (animation.Duration.TotalMilliseconds != expectedMs)
        throw new InvalidOperationException($"WebP 导入时长错误，预期 {expectedMs} 毫秒。");
    var result = Path.Combine(output, $"short-delay-{delay}.gif");
    await RecordingExporter.ExportAsync(animation.Path, result,
        new(RecordingExportFormat.Gif, 10, animation.Size, new(TimeSpan.Zero, animation.Duration)),
        animation.Size, animation.Duration, null, CancellationToken.None, animation);
    if (GifFrames(await File.ReadAllBytesAsync(result)) != (expectedMs / 100, expectedMs))
        throw new InvalidOperationException($"短帧动图转 GIF 后时长错误，预期 {expectedMs} 毫秒。");
}
// A palette based only on frame differences can omit colors introduced by the last sampled frame.
foreach (var (delays, colors) in new[]
{
    (new[] { 100, 100 }, new[] { SkiaSharp.SKColors.Blue, SkiaSharp.SKColors.Yellow }),
    (new[] { 10, 90, 5, 95 }, new[] { SkiaSharp.SKColors.Red, SkiaSharp.SKColors.Blue, SkiaSharp.SKColors.Lime, SkiaSharp.SKColors.Yellow })
})
{
    using var workspace = new RecordingWorkspace(output);
    var input = Path.Combine(output, $"last-color-{delays.Length}.webp");
    var expected = new[] { SkiaSharp.SKColors.Blue, SkiaSharp.SKColors.Yellow };
    using var pixels = new SkiaSharp.SKBitmap(48, 24);
    using (var stream = File.Create(input))
        new WebpAnimation(new byte[6], delays).Write(stream, new(48, 24), 100, i =>
        {
            pixels.Erase(colors[i]);
            return pixels;
        });
    var animation = await VideoConversionSource.OpenAsync(input, workspace, CancellationToken.None);
    if (delays.Length == 2)
    {
        var slow = Path.Combine(output, "short-1fps.gif");
        await RecordingExporter.ExportAsync(animation.Path, slow, new(RecordingExportFormat.Gif, 1, animation.Size,
            new(TimeSpan.Zero, animation.Duration)), animation.Size, animation.Duration, null, default, animation);
        if (GifFrames(await File.ReadAllBytesAsync(slow)).Frames != 1)
            throw new InvalidOperationException("低帧率导出超短动画时缺少有效画面。");
    }
    var result = Path.ChangeExtension(input, ".gif");
    await RecordingExporter.ExportAsync(animation.Path, result,
        new(RecordingExportFormat.Gif, 10, animation.Size, new(TimeSpan.Zero, animation.Duration)),
        animation.Size, animation.Duration, null, CancellationToken.None, animation);
    using var gifCodec = SkiaSharp.SKCodec.Create(result);
    if (gifCodec.FrameCount != 2 || gifCodec.FrameInfo.Any(frame => frame.Duration != 100))
        throw new InvalidOperationException("两帧 GIF 的取样或时长错误。");
    for (var i = 0; i < expected.Length; i++)
    {
        if (gifCodec.GetPixels(pixels.Info, pixels.GetPixels(), new SkiaSharp.SKCodecOptions(i, -1)) != SkiaSharp.SKCodecResult.Success ||
            pixels.GetPixel(24, 12) != expected[i])
            throw new InvalidOperationException($"{delays.Length} 帧动图导出的 GIF 第 {i + 1} 帧颜色错误。");
    }
}
// A cut can start inside a long frame. Retain the part before the next timestamp and ignore later colors.
using (var workspace = new RecordingWorkspace(output))
{
    var input = Path.Combine(output, "long-frames.webp");
    using var pixels = new SkiaSharp.SKBitmap(48, 24);
    var colors = new[] { SkiaSharp.SKColors.Red, SkiaSharp.SKColors.Blue, SkiaSharp.SKColors.Yellow };
    using (var stream = File.Create(input))
        new WebpAnimation(new byte[6], [400, 400, 400]).Write(stream, new(48, 24), 100, i =>
        {
            pixels.Erase(colors[i]);
            return pixels;
        });
    var animation = await VideoConversionSource.OpenAsync(input, workspace, CancellationToken.None);
    var result = Path.ChangeExtension(input, ".gif");
    var options = new RecordingExportOptions(RecordingExportFormat.Gif, 10, animation.Size,
        new(TimeSpan.FromMilliseconds(120), TimeSpan.FromMilliseconds(730)));
    await RecordingExporter.ExportAsync(animation.Path, result, options, animation.Size, animation.Duration, null, default, animation);
    using var codec = SkiaSharp.SKCodec.Create(result);
    if (codec.FrameCount != 6) throw new InvalidOperationException("裁剪跨帧时 GIF 帧数错误。");
    for (var i = 0; i < 6; i++)
        if (codec.GetPixels(pixels.Info, pixels.GetPixels(), new SkiaSharp.SKCodecOptions(i, -1)) != SkiaSharp.SKCodecResult.Success ||
            pixels.GetPixel(24, 12) != colors[i / 3])
            throw new InvalidOperationException($"裁剪跨帧时 GIF 第 {i + 1} 帧颜色错误。");

    using var cancel = new CancellationTokenSource();
    var cancelled = Path.Combine(workspace.SessionDirectory, "cancelled.gif");
    try
    {
        await RecordingExporter.ExportAsync(animation.Path, cancelled, options, animation.Size, animation.Duration,
            new CancelAtFirstProgress(cancel), cancel.Token, animation);
        throw new InvalidOperationException("取消导出 GIF 后仍然成功。");
    }
    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    if (File.Exists(cancelled) || Directory.EnumerateFiles(workspace.SessionDirectory, ".tbox-palette-*").Any() || !File.Exists(animation.Path))
        throw new InvalidOperationException("取消导出 GIF 后未清理临时文件或丢失原始素材。");
}
if (Directory.EnumerateFiles(output, ".tbox-palette-*").Any())
    throw new InvalidOperationException("成功导出 GIF 后遗留临时调色板。");

var importedChecks = new List<object>();
foreach (var input in new[] { source, gif, webp })
{
    using var workspace = new RecordingWorkspace(output);
    var imported = await VideoConversionSource.OpenAsync(input, workspace, CancellationToken.None);
    if (imported.Size != fixtureSize || Math.Abs(imported.Duration.TotalMilliseconds - 2000) > 150)
        throw new InvalidOperationException("导入尺寸或时长错误：" + input);
    var selected = new RecordingTimeRange(TimeSpan.FromMilliseconds(500), TimeSpan.FromMilliseconds(1500));
    var sampleTimes = imported.SampleTimes(selected, 8);
    if (sampleTimes.Count != 8 || sampleTimes.First() < selected.Start || sampleTimes.Last() >= selected.End)
        throw new InvalidOperationException("宫格取帧超出截取范围：" + input);
    if (input != source)
    {
        var first = await RecordingExporter.ReadFrameAsync(imported.Path, sampleTimes.First(), cell, CancellationToken.None);
        var last = await RecordingExporter.ReadFrameAsync(imported.Path, sampleTimes.Last(), cell, CancellationToken.None);
        if (first.SequenceEqual(last)) throw new InvalidOperationException("导入动图后没有保留连续画面：" + input);
    }
    var importedSheet = Path.Combine(output, Path.GetExtension(input).TrimStart('.') + "-grid-8.jpg");
    await RecordingExporter.ExportAsync(imported.Path, importedSheet, new(RecordingExportFormat.ContactSheet, 0, cell, selected, 8),
        fixtureSize, imported.Duration, null, CancellationToken.None, imported);
    using var image = SkiaSharp.SKBitmap.Decode(importedSheet);
    var dimensions = ContactSheetPolicy.SheetSize(cell, 8);
    if (image is null || image.Width != dimensions.Width || image.Height != dimensions.Height)
        throw new InvalidOperationException("8 帧宫格 JPG 尺寸错误：" + input);
    var converted = Path.Combine(output, Path.GetExtension(input).TrimStart('.') + "-to-mp4.mp4");
    await RecordingExporter.ExportAsync(imported.Path, converted, new(RecordingExportFormat.Mp4, 10, new(160, 120), selected),
        fixtureSize, imported.Duration, null, CancellationToken.None, imported);
    if (await Probe(converted) != (160, 120, 10)) throw new InvalidOperationException("导入素材转 MP4 失败：" + input);
    importedChecks.Add(new { file = Path.GetExtension(input), grid = dimensions, count = 8 });
}
var json = JsonSerializer.Serialize(new { success = true, player = engine.Version, decodedFrames = frames,
    gifBytes = gifBytes.Length, gifFrames, gifDurationMs = gifDuration, webpBytes = webpBytes.Length,
    webpFrames = animatedFrames, webpDurationMs = webpDuration, mp4CopyIdentical = true, trimmedMp4 = new { mp4.Width, mp4.Height, mp4.Frames },
    sheetBytes = new FileInfo(sheet).Length, importedChecks });
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), json);
Console.WriteLine(json);

static (int Frames, int DurationMs) GifFrames(byte[] gif)
{
    var frames = 0; var duration = 0;
    var cursor = 13 + ((gif[10] & 128) != 0 ? 3 * (1 << ((gif[10] & 7) + 1)) : 0);
    while (cursor < gif.Length)
    {
        var marker = gif[cursor++];
        if (marker == 0x3b) break;
        if (marker == 0x21)
        {
            var label = gif[cursor++];
            if (label == 0xf9) duration += BitConverter.ToUInt16(gif, cursor + 2) * 10;
        }
        else if (marker == 0x2c)
        {
            frames++; var flags = gif[cursor + 8]; cursor += 9;
            if ((flags & 128) != 0) cursor += 3 * (1 << ((flags & 7) + 1));
            cursor++; // LZW code size.
        }
        else throw new InvalidOperationException("GIF 数据块损坏。");
        int size; while ((size = gif[cursor++]) != 0) cursor += size;
    }
    return (frames, duration);
}

static int UInt24(byte[] bytes, int offset) => bytes[offset] | bytes[offset + 1] << 8 | bytes[offset + 2] << 16;

// Decodes a file with the bundled exporter itself (it has no null muxer, so frames go to a raw pipe) and counts its video frames.
static async Task<(int Width, int Height, int Frames)> Probe(string path)
{
    var info = new System.Diagnostics.ProcessStartInfo(RecordingExporter.FfmpegPath) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
    foreach (var arg in new[] { "-hide_banner", "-nostdin", "-i", path, "-map", "0:v:0", "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1" }) info.ArgumentList.Add(arg);
    using var process = System.Diagnostics.Process.Start(info)!;
    var log = process.StandardError.ReadToEndAsync();
    var bytes = 0L; var chunk = new byte[1 << 16]; int read;
    while ((read = await process.StandardOutput.BaseStream.ReadAsync(chunk)) > 0) bytes += read;
    await process.WaitForExitAsync();
    var size = System.Text.RegularExpressions.Regex.Match(await log, @"Video: .*?, (\d+)x(\d+)");
    if (process.ExitCode != 0 || !size.Success) throw new InvalidOperationException("无法解码导出结果：" + await log);
    int width = int.Parse(size.Groups[1].Value), height = int.Parse(size.Groups[2].Value);
    return (width, height, (int)(bytes / (width * height * 4L)));
}

sealed class CancelAtFirstProgress(CancellationTokenSource cancellation) : IProgress<double>
{
    public void Report(double value) => cancellation.Cancel();
}
