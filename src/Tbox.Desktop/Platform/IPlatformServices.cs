using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Tbox.Desktop.Platform;

public sealed record CapturedPixels(byte[] Pixels, int Width, int Height);

public sealed record CapturedDisplay(uint Id, double Left, double Top, double Width, double Height, byte[] Png)
{
    private byte[] _png = Png;
    private byte[]? _bgraPixels;
    internal byte[]? BgraPixels
    {
        get => Volatile.Read(ref _bgraPixels);
        set => Volatile.Write(ref _bgraPixels, value);
    }
    internal int PixelWidth { get; init; }
    internal int PixelHeight { get; init; }
    // Compatibility for diagnostics/export. The interactive capture path never needs PNG encoding.
    public byte[] Png
    {
        get
        {
            var cached = Volatile.Read(ref _png);
            if (cached.Length != 0 || BgraPixels is null) return cached;
            using var picture = CreatePicture();
            var encoded = picture.Png;
            Volatile.Write(ref _png, encoded);
            return encoded;
        }
        init => Volatile.Write(ref _png, value);
    }
    internal long HistoryBytes => BgraPixels?.LongLength ?? Volatile.Read(ref _png).LongLength;
    // Legacy PNG captures do not set PixelWidth/Height; read their IHDR without decoding.
    internal (int Width, int Height) HistoryPixelSize
    {
        get
        {
            if (PixelWidth > 0 && PixelHeight > 0) return (PixelWidth, PixelHeight);
            var png = Volatile.Read(ref _png);
            ReadOnlySpan<byte> signature = [137, 80, 78, 71, 13, 10, 26, 10];
            if (png.Length < 24 || !png.AsSpan(0, 8).SequenceEqual(signature)) return (0, 0);
            return (System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)),
                System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)));
        }
    }
    internal Models.Picture CreatePicture() => BgraPixels is { } pixels
        ? Models.Picture.FromPixels(pixels, PixelWidth, PixelHeight, opaque: true) : new Models.Picture(Png);
    internal void CacheEncodedPng(byte[] png)
    {
        if (Volatile.Read(ref _png).Length == 0 && png.Length > 0) Volatile.Write(ref _png, png);
    }
    // History keeps the encoded frame once it is on disk; the raw BGRA buffer is what makes a
    // Retina capture cost ~24 MB per display, so it is dropped after the encode succeeds.
    internal void ReleasePixels()
    {
        if (BgraPixels is null) return;
        _ = Png;
        BgraPixels = null;
    }
}
public sealed record DesktopPlacement(double Left, double Top, double Width, double Height);
public sealed record DesktopPoint(double X, double Y);
public sealed record RecognizedLine(string Text, double Left, double Top, double Width, double Height);
public sealed record RecognitionResult(string Text, IReadOnlyList<RecognizedLine> Lines);
public enum ScrollPhase { Unspecified, Began, Changed, Momentum, Ended, Cancelled }

// Top-left desktop units: macOS points, Windows physical pixels. Image pixels remain separate.
// Platform code owns permission prompts and all interaction with the operating system.
public interface IPlatformServices : IDisposable
{
    // Metadata change time is distinct from last write time, which a replacement can preserve.
    DateTime? FileChangeTimeUtc(Microsoft.Win32.SafeHandles.SafeFileHandle handle) => null;
    bool PrefersReducedMotion => false;
    ScrollPhase CurrentScrollPhase => ScrollPhase.Unspecified;
    IDisposable? ObserveScrollEnd(Window window, Action<bool> ended) => null;
    bool HasScreenPermission { get; }
    bool RequestScreenPermission();
    void OpenScreenPermissionSettings();
    Task<IReadOnlyList<CapturedDisplay>> CaptureAsync(CancellationToken cancellationToken);
    // The returned action may restore the original foreground app after the screenshot overlay releases focus.
    Action? SnapshotCaptureForeground(bool dashboardHidden = false) => null;
    Task<CapturedPixels> CaptureRegionAsync(DesktopPlacement region, CancellationToken cancellationToken);
    Task<RecognitionResult> RecognizeAsync(byte[] png, CancellationToken cancellationToken);
    // Take a snapshot of the input before yielding; the OCR window can close or replace its bitmap.
    Task<RecognitionResult> RecognizeAsync(Models.Picture picture, CancellationToken cancellationToken) =>
        RecognizeAsync(picture.Png, cancellationToken);
    // Global hotkeys, one per action. Registering an action replaces its previous shortcut;
    // false means the system or another application already holds the combination.
    bool RegisterHotkey(Tbox.Core.HotkeyBinding binding, Action<Tbox.Core.HotkeyAction> onPressed);
    void UnregisterHotkey(Tbox.Core.HotkeyAction action);
    bool SupportsSystemScreenshotShortcutTakeover => false;
    bool IsSystemScreenshotShortcutTakeoverActive => false;
    bool TryStartSystemScreenshotShortcutTakeover(Action onPressed, bool requestPermission) => false;
    void StopSystemScreenshotShortcutTakeover() { }
    void PrepareCaptureSelectionWindow(Window window) { }
    void PrepareFloatingWindow(Window window) { }
    void PlaceWindow(nint handle, DesktopPlacement placement, bool overlay);
    void MoveWindow(nint handle, DesktopPlacement placement) => PlaceWindow(handle, placement, overlay: false);
    void ResizeWindow(nint handle, DesktopPlacement placement) => PlaceWindow(handle, placement, overlay: false);
    void MoveToPointer(nint handle);
    DesktopPlacement GetWindowPlacement(nint handle);
    DesktopPlacement GetWorkArea(nint handle);
    // Work area of the display holding most of a desktop rectangle, independent of where any window currently is.
    DesktopPlacement GetWorkAreaFor(DesktopPlacement region);
    double DesktopUnitsPerDip(nint handle);
    double GetDisplayTopSafeInset(uint displayId) => 0;
    DesktopPoint GetPointerPosition();
    ICaptureTargetSource CreateCaptureTargets();
    void PrepareCaptureOverlay(nint handle, bool clickThrough);
    IRegionRecorder CreateRecorder(RecordingArea area, bool systemAudio, bool cursor, int framesPerSecond);
    IFolderNavigation CreateFolderNavigation();
    bool SupportsNewFolderWithSelection => false;
    IStartupRegistration CreateStartupRegistration();
    // 速览 is Windows only; other platforms keep their own file previews.
    IQuickLookSource? CreateQuickLook() => null;
    IWindowTopmost? CreateWindowTopmost() => null;
    // stateDirectory holds the lid-setting backup that undoes a change left by an abnormal exit.
    IKeepAwake CreateKeepAwake(string stateDirectory);

    async Task<string?> PickFolderAsync(Window owner, string title)
    {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    // Publishes clipboard image formats that the platform's own applications read. Returning false keeps the
    // shared Avalonia clipboard path. bgra holds top-down, non-premultiplied pixels matching png.
    bool TryWriteClipboardImage(byte[] png, byte[] bgra, int width, int height) => false;
}

public interface ICaptureTargetSource
{
    bool EnableElementDetection();
    Tbox.Core.CaptureTargetBounds? FindTarget(Tbox.Core.CaptureDetectionMode mode, DesktopPoint point);
}
