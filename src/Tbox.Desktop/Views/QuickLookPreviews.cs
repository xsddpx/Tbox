using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using LibVLCSharp.Avalonia;
using LibVLCSharp.Shared;
using SkiaSharp;
using Tbox.Core;
using Tbox.Desktop.Models;
using Tbox.Desktop.Platform;

namespace Tbox.Desktop.Views;

// What a preview needs from its window: system services, the display it opens on and the shared video engine.
internal sealed record QuickLookContext(IQuickLookSource Source, double Scale, int MonitorWidth, int MonitorHeight,
    Func<Task<LibVLC>> Engine, QuickLookSettings Settings)
{
    public bool Tooltips => Settings.ShowFileInfoTooltip;
}

// One previewer, as in Peek's FilePreviewer: it reports the size it wants, then loads. Measure must be quick.
internal abstract class QuickLookPreview(string path, QuickLookContext context) : IDisposable
{
    public string Path { get; } = path;
    protected QuickLookContext Context { get; } = context;
    public Control View { get; protected set; } = new Panel();
    // Content size the window should fit; null takes 80% of the monitor. Physical pixels unless EffectivePixels.
    public virtual Task<(double Width, double Height)?> MeasureAsync(CancellationToken cancellationToken) =>
        Task.FromResult<(double, double)?>(null);
    public virtual bool EffectivePixels => true;
    public abstract Task LoadAsync(CancellationToken cancellationToken);
    // Image, video and audio previews carry Peek's file-information tooltip.
    public virtual bool HasTooltip => false;
    public virtual void TogglePlayback() { }
    // Raised when a preview fails after it is shown (a system preview handler that cannot draw the file).
    public event Action<QuickLookPreview>? Failed;
    protected void Fail() => Failed?.Invoke(this);
    public virtual void Dispose() { }

    public static QuickLookPreview Create(string path, QuickLookContext context)
    {
        var directory = Directory.Exists(path);
        var settings = context.Settings;
        if (!directory && !settings.PreviewAudio && QuickLookPolicy.IsAudio(path)) return new QuickLookInfo(path, context, thumbnailAllowed: false);
        var kind = QuickLookPolicy.Classify(path, directory, context.Source.ImageExtensions, context.Source.HasPreviewHandler);
        return kind switch
        {
            QuickLookKind.PreviewHandler => new QuickLookShellHandler(path, context),
            QuickLookKind.Office => new QuickLookOfficeView(path, context),
            QuickLookKind.Image or QuickLookKind.Svg when !settings.PreviewImages => new QuickLookInfo(path, context, thumbnailAllowed: false),
            QuickLookKind.Text or QuickLookKind.Markdown when !settings.PreviewText => new QuickLookInfo(path, context, thumbnailAllowed: false),
            QuickLookKind.Audio => new QuickLookVideo(path, context, audioOnly: true),
            QuickLookKind.Image => new QuickLookImage(path, context),
            QuickLookKind.Video => new QuickLookVideo(path, context),
            QuickLookKind.Pdf => new QuickLookPdf(path, context),
            QuickLookKind.Archive => new QuickLookArchiveView(path, context),
            QuickLookKind.Text => new QuickLookText(path, context),
            QuickLookKind.Markdown => new QuickLookMarkdown(path, context),
            QuickLookKind.Svg => new QuickLookSvg(path, context),
            _ when !directory && settings.PreviewText && SniffText(path) => new QuickLookText(path, context),
            _ => new QuickLookInfo(path, context)
        };
    }

    // An unknown file reads as text when its first 4 KB look like text and it is within the text size limit.
    private static bool SniffText(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length == 0 || stream.Length > 102400L * 1024) return false;
            Span<byte> head = stackalloc byte[(int)Math.Min(4096, stream.Length)];
            stream.ReadExactly(head);
            return QuickLookPolicy.LooksLikeText(head);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static string Date(DateTime time) => time.ToString("yyyy/M/d H:mm", CultureInfo.InvariantCulture);
    internal static TextBlock Label(string text, double size = 14, IBrush? brush = null) => new()
    {
        Text = text, FontSize = size, Foreground = brush ?? DesignTokens.Paint(DesignTokens.Text), TextWrapping = TextWrapping.Wrap
    };
}

internal sealed class QuickLookImage(string path, QuickLookContext context) : QuickLookPreview(path, context)
{
    private readonly Image _image = new() { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private Bitmap? _still;
    private CancellationTokenSource? _playbackStop;
    private TaskCompletionSource? _resume;
    internal Task Playback { get; private set; } = Task.CompletedTask;
    private (int Width, int Height) _pixels;
    private bool _systemCodec;

    public override bool EffectivePixels => false;
    public override bool HasTooltip => true;

    public override async Task<(double Width, double Height)?> MeasureAsync(CancellationToken cancellationToken)
    {
        if (await Context.Source.ReadImageSizeAsync(Path, cancellationToken) is { } size) { _pixels = size; _systemCodec = true; }
        else
        {
            _pixels = await Task.Run(() =>
            {
                using var codec = SKCodec.Create(Path) ?? throw new InvalidDataException("无法读取图片。");
                return (codec.Info.Width, codec.Info.Height);
            }, cancellationToken);
        }
        cancellationToken.ThrowIfCancellationRequested();
        // Peek shows images at most at 100%: their pixels divided by the display scale.
        _image.MaxWidth = _pixels.Width / Context.Scale; _image.MaxHeight = _pixels.Height / Context.Scale;
        View = new Panel { Children = { _image } };
        return (_pixels.Width, _pixels.Height);
    }

    public override async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (QuickLookPolicy.IsAnimatable(Path) &&
            await Task.Run(() => QuickLookAnimation.Open(Path, Context.MonitorWidth, Context.MonitorHeight, Context.Scale,
                cancellationToken), cancellationToken) is { } animation)
        {
            if (_disposed || cancellationToken.IsCancellationRequested)
            {
                animation.Dispose();
                return;
            }
            _playbackStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Playback = PlayAsync(animation, _playbackStop);
            return;
        }
        // The window is at most 80% of the monitor, so decoding beyond the monitor's pixels adds nothing.
        if (_pixels.Width <= 0 || _pixels.Height <= 0) throw new InvalidDataException("图片尺寸无效。");
        var width = Math.Max(1, Math.Min(_pixels.Width, Context.MonitorWidth));
        var height = Math.Max(1, Math.Min(_pixels.Height, Context.MonitorHeight));
        Bitmap? bitmap;
        try
        {
            var decodeWidth = Math.Max(1, (int)Math.Min(width, height * (double)_pixels.Width / _pixels.Height));
            bitmap = _systemCodec ? await Context.Source.DecodeImageAsync(Path, width, height, cancellationToken)
                : await Task.Run(() => { using var stream = File.OpenRead(Path); return Bitmap.DecodeToWidth(stream, decodeWidth); }, cancellationToken);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // Peek falls back to the shell thumbnail when the full image cannot be decoded.
            bitmap = await Context.Source.ThumbnailAsync(Path, Math.Max(width, height), thumbnailOnly: true, cancellationToken);
            if (bitmap is null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
        }
        if (_disposed || cancellationToken.IsCancellationRequested)
        {
            bitmap.Dispose();
            return;
        }
        _still = bitmap;
        _image.Source = bitmap;
    }

    internal void SetMinimized(bool minimized)
    {
        if (minimized) _resume ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        else
        {
            _resume?.TrySetResult();
            _resume = null;
        }
    }

    private async Task PlayAsync(QuickLookAnimation animation, CancellationTokenSource stop)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var due = TimeSpan.Zero;
        var token = stop.Token;
        try
        {
            var frame = animation.First;
            while (!token.IsCancellationRequested)
            {
                while (_resume is { } resume)
                {
                    await resume.Task.WaitAsync(token);
                    token.ThrowIfCancellationRequested();
                    due = clock.Elapsed;
                }
                _image.Source = frame.Bitmap;
                due += frame.Duration;
                frame = await animation.NextAsync(token);
                var remaining = due - clock.Elapsed;
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining, token);
                else
                {
                    // Carry small delays into the next deadline rather than slowing every loop.
                    // After a long stall, resume from now instead of racing through skipped time.
                    if (-remaining > frame.Duration) due = clock.Elapsed;
                    await Task.Yield();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            AppLog.Write("QuickLook animation: " + error.Message);
            if (!_disposed && !token.IsCancellationRequested) Fail();
        }
        finally
        {
            _image.Source = null;
            _playbackStop = null;
            animation.Dispose();
            stop.Dispose();
        }
    }

    private bool _disposed;

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _playbackStop?.Cancel();
        _image.Source = null;
        _still?.Dispose();
    }
}

internal sealed class QuickLookVideo(string path, QuickLookContext context, bool audioOnly = false) : QuickLookPreview(path, context)
{
    private const double ControlsHeight = 48;
    private readonly VideoView? _video = audioOnly ? null : new();
    private readonly Slider _position = new() { Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _time = new() { FontSize = 12, Foreground = DesignTokens.Paint(DesignTokens.Hint), VerticalAlignment = VerticalAlignment.Center, Text = "00:00 / 00:00" };
    private readonly TextBlock _error = new() { FontSize = 14, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, IsVisible = false,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24) };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private static readonly IBrush IconBrush = DesignTokens.Paint(DesignTokens.Text);
    private readonly LineIcon _playIcon = new(IconKind.Play, brush: IconBrush) { Width = 16, Height = 16 };
    private readonly LineIcon _pauseIcon = new(IconKind.Pause, brush: IconBrush) { Width = 16, Height = 16 };
    private readonly object _mediaLock = new();
    private Button? _play;
    private LibVLCSharp.Shared.Media? _media;
    private MediaPlayer? _player;
    private bool _updating, _disposed, _replaying;
    private bool? _lastPlaying;
    private readonly TextBlock _audioHint = Ui.Description("点击播放或按空格键试听");
    internal bool IsPlaying => _player?.IsPlaying == true;
    private string? _lastTimeText;
    internal Task DisposalTask { get; private set; } = Task.CompletedTask;

    public override bool EffectivePixels => false;
    public override bool HasTooltip => true;

    public override async Task<(double Width, double Height)?> MeasureAsync(CancellationToken cancellationToken)
    {
        var engine = await Context.Engine();
        if (_disposed || cancellationToken.IsCancellationRequested) return null;
        var media = new LibVLCSharp.Shared.Media(engine, Path, FromType.FromPath);
        if (audioOnly) media.AddOption(":no-video");
        try
        {
            await media.Parse(MediaParseOptions.ParseLocal, 3000, cancellationToken);
        }
        catch
        {
            media.Dispose();
            throw;
        }
        lock (_mediaLock)
        {
            if (_disposed || cancellationToken.IsCancellationRequested)
            {
                media.Dispose();
                return null;
            }
            _media = media;
        }
        BuildView();
        if (audioOnly) return (QuickLookPolicy.InfoWidth * Context.Scale, QuickLookPolicy.InfoHeight * Context.Scale);
        foreach (var track in media.Tracks)
        {
            if (track.TrackType != TrackType.Video || track.Data.Video.Width == 0 || track.Data.Video.Height == 0) continue;
            double width = track.Data.Video.Width, height = track.Data.Video.Height;
            if (track.Data.Video.SarNum > 0 && track.Data.Video.SarDen > 0) width = width * track.Data.Video.SarNum / track.Data.Video.SarDen;
            if (track.Data.Video.Orientation is VideoOrientation.LeftBottom or VideoOrientation.RightTop or VideoOrientation.LeftTop or VideoOrientation.RightBottom)
                (width, height) = (height, width);
            return (width, height + ControlsHeight * Context.Scale);
        }
        return null;
    }

    private void BuildView()
    {
        _play = Ui.IconButton(audioOnly ? IconKind.Play : IconKind.Pause, "播放 / 暂停", TogglePlayback);
        var controls = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12, Height = ControlsHeight, MaxWidth = 800,
            Margin = new Thickness(16, 0), Children = { _play, Ui.Column(_position, 1), Ui.Column(_time, 2) }
        };
        DockPanel.SetDock(controls, Dock.Bottom);
        var canvas = new Grid { Background = audioOnly ? ShelfUi.Panel : Brush.Parse(DesignTokens.MediaCanvas) };
        if (audioOnly) _error.Foreground = ShelfUi.Text;
        if (_video is not null) canvas.Children.Add(_video);
        else canvas.Children.Add(new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 14,
            Children = { ShelfUi.Glyph(IconKind.Speaker, 48, IconBrush), _audioHint }
        });
        canvas.Children.Add(_error);
        View = new DockPanel { Children = { controls, canvas } };
        _position.ValueChanged += (_, _) => { if (!_updating && _player is { IsSeekable: true } player) player.Time = (long)_position.Value; };
        _timer.Tick += (_, _) => Update();
    }

    public override async Task LoadAsync(CancellationToken cancellationToken)
    {
        if (_media is null || _disposed) return;
        var engine = await Context.Engine();
        if (_disposed || cancellationToken.IsCancellationRequested) return;
        var player = new MediaPlayer(engine);
        lock (_mediaLock)
        {
            if (_disposed) { player.Dispose(); return; }
            _player = player;
        }
        player.EncounteredError += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;
            _error.Text = $"你的设备不支持 {System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant()} 格式。";
            _error.IsVisible = true;
        });
        if (_video is null)
        {
            // Opening an audio file should not make sound until the user presses Play.
            player.Media = _media;
            Update();
            return;
        }
        _video.MediaPlayer = player;
        // Peek plays videos automatically and does not loop them.
        player.Play(_media);
        _timer.Start();
    }

    public override void TogglePlayback()
    {
        if (_player is not { } player || _disposed || _replaying) return;
        if (player.IsPlaying)
        {
            player.Pause();
            _timer.Stop();
        }
        else if (player.State == VLCState.Ended)
        {
            var media = _media;
            _replaying = true;
            _timer.Stop();
            _ = Task.Run(() =>
            {
                lock (_mediaLock)
                {
                    if (_disposed || media is null) return;
                    try { player.Stop(); player.Play(media); }
                    catch (Exception error) { AppLog.Write("QuickLook video replay: " + error.GetType().Name); }
                }
            }).ContinueWith(_ => Dispatcher.UIThread.Post(() =>
            {
                _replaying = false;
                if (_disposed) return;
                _timer.Start();
                Update();
            }), TaskScheduler.Default);
            return;
        }
        else
        {
            player.Play();
            _timer.Start();
        }
        Update();
    }

    private void Update()
    {
        if (_player is not { } player || _disposed || _replaying) return;
        var length = Math.Max(0, player.Length > 0 ? player.Length : _media?.Duration ?? 0);
        var time = Math.Max(0, player.Time);
        _updating = true;
        _position.Maximum = Math.Max(1, length); _position.Value = time;
        _updating = false;
        var text = $"{RecordingReviewWindow.FormatTime(TimeSpan.FromMilliseconds(time))} / {RecordingReviewWindow.FormatTime(TimeSpan.FromMilliseconds(length))}";
        if (_lastTimeText != text) { _lastTimeText = text; _time.Text = text; }
        var state = player.State;
        var playing = player.IsPlaying;
        if (_play is not null && _lastPlaying != playing)
        {
            _lastPlaying = playing;
            _play.Content = playing ? _pauseIcon : _playIcon;
            if (audioOnly) _audioHint.Text = playing ? "正在播放" : "点击播放或按空格键试听";
        }
        if (state is VLCState.Paused or VLCState.Ended or VLCState.Stopped or VLCState.Error)
            _timer.Stop();
    }

    public override void Dispose()
    {
        MediaPlayer? player;
        LibVLCSharp.Shared.Media? media;
        lock (_mediaLock)
        {
            if (_disposed) return;
            _disposed = true;
            player = _player; _player = null;
            media = _media; _media = null;
        }
        _timer.Stop();
        if (_video is not null) _video.MediaPlayer = null;
        // Stopping LibVLC can block for a moment; the file handle is released when it returns.
        DisposalTask = Task.Run(() =>
        {
            lock (_mediaLock)
            {
                try { player?.Stop(); player?.Dispose(); media?.Dispose(); }
                catch (Exception error) { AppLog.Write("QuickLook video release: " + error.GetType().Name); }
            }
        });
    }
}

internal sealed class QuickLookPdf(string path, QuickLookContext context) : QuickLookPreview(path, context)
{
    private const double Gap = 16;
    private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = true };
    private readonly StackPanel _pages = new() { Spacing = Gap, Margin = new Thickness(Gap) };
    private readonly List<Page> _items = [];
    private readonly DispatcherTimer _render = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private readonly CancellationTokenSource _stop = new();
    private IQuickLookPdf? _document;
    private bool _rendering, _renderPending, _disposed;

    private sealed class Page(Border frame, Image image, double ratio)
    {
        public Border Frame { get; } = frame;
        public Image Image { get; } = image;
        public double Ratio { get; } = ratio;
        public int RenderedWidth { get; set; }
        public Bitmap? Bitmap { get; set; }
    }

    public override async Task LoadAsync(CancellationToken cancellationToken)
    {
        var document = await Context.Source.OpenPdfAsync(Path, cancellationToken);
        if (_disposed || cancellationToken.IsCancellationRequested)
        {
            document.Dispose();
            return;
        }
        _document = document;
        for (var index = 0; index < _document.PageCount; index++)
        {
            var (width, height) = _document.PageSize(index);
            var image = new Image { Stretch = Stretch.Fill };
            var frame = new Border { Background = Brushes.White, Child = image, HorizontalAlignment = HorizontalAlignment.Center,
                BoxShadow = BoxShadows.Parse("0 1 4 0 #24101220") };
            _items.Add(new Page(frame, image, height / Math.Max(1, width)));
            _pages.Children.Add(frame);
        }
        _scroll.Content = _pages;
        _scroll.SizeChanged += (_, _) => { Layout(); Schedule(); };
        _scroll.ScrollChanged += (_, _) => Schedule();
        _render.Tick += (_, _) => { _render.Stop(); _ = RenderVisibleAsync(); };
        // Up and down scroll the document; left and right still move between files.
        _scroll.KeyDown += (_, e) =>
        {
            var line = 48; var page = Math.Max(line, _scroll.Viewport.Height - line);
            var offset = e.Key switch
            {
                Key.Up => -line, Key.Down => line, Key.PageUp => -page, Key.PageDown or Key.Space => page,
                Key.Home => double.NegativeInfinity, Key.End => double.PositiveInfinity, _ => double.NaN
            };
            if (double.IsNaN(offset) || e.KeyModifiers != KeyModifiers.None) return;
            var y = double.IsNegativeInfinity(offset) ? 0 : double.IsPositiveInfinity(offset) ? _scroll.Extent.Height : _scroll.Offset.Y + offset;
            _scroll.Offset = new Vector(0, Math.Clamp(y, 0, Math.Max(0, _scroll.Extent.Height - _scroll.Viewport.Height)));
            e.Handled = true;
        };
        View = _scroll;
        Dispatcher.UIThread.Post(() => _scroll.Focus(), DispatcherPriority.Background);
    }

    private double PageWidth => Math.Max(80, _scroll.Viewport.Width - Gap * 2);

    private void Layout()
    {
        var width = PageWidth;
        foreach (var page in _items) { page.Frame.Width = width; page.Frame.Height = width * page.Ratio; }
    }

    private void Schedule() { _render.Stop(); _render.Start(); }

    private async Task RenderVisibleAsync()
    {
        if (_document is null || _disposed || _stop.IsCancellationRequested) return;
        if (_rendering) { _renderPending = true; return; }
        _rendering = true;
        try
        {
            var token = _stop.Token;
            if (_scroll.Viewport.Width <= 0) return;
            var top = _scroll.Offset.Y; var height = Math.Max(1, _scroll.Viewport.Height);
            var pixels = (int)Math.Round(PageWidth * Context.Scale);
            for (var index = 0; index < _items.Count; index++)
            {
                if (_renderPending || _disposed || token.IsCancellationRequested) break;
                var page = _items[index];
                var bounds = page.Frame.Bounds;
                var near = bounds.Bottom >= top - height && bounds.Top <= top + height * 2;
                if (!near)
                {
                    // Pages far from the viewport give their memory back.
                    if (page.Bitmap is not null && (bounds.Bottom < top - height * 4 || bounds.Top > top + height * 5))
                    { page.Image.Source = null; page.Bitmap.Dispose(); page.Bitmap = null; page.RenderedWidth = 0; }
                    continue;
                }
                if (page.RenderedWidth == pixels) continue;
                var bitmap = await _document.RenderAsync(index, pixels, token);
                if (_disposed || token.IsCancellationRequested) { bitmap.Dispose(); return; }
                var previous = page.Bitmap;
                page.Bitmap = bitmap; page.RenderedWidth = pixels; page.Image.Source = bitmap;
                previous?.Dispose();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { AppLog.Write("QuickLook PDF render: " + error.GetType().Name); }
        finally
        {
            _rendering = false;
            if (_renderPending && !_disposed && !_stop.IsCancellationRequested)
            {
                _renderPending = false;
                _ = RenderVisibleAsync();
            }
        }
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel(); _render.Stop();
        foreach (var page in _items) { page.Image.Source = null; page.Bitmap?.Dispose(); page.Bitmap = null; }
        _document?.Dispose(); _document = null;
        _stop.Dispose();
    }
}

internal sealed class QuickLookArchiveView(string path, QuickLookContext context) : QuickLookPreview(path, context)
{
    private const int MaximumChildren = 2000;
    private static readonly IBrush Secondary = DesignTokens.Paint(DesignTokens.Hint);

    public override async Task LoadAsync(CancellationToken cancellationToken)
    {
        var sharp = System.IO.Path.GetExtension(Path).ToLowerInvariant() is ".7z" or ".rar";
        var archive = await Task.Run(() => sharp ? QuickLookSharpArchive.Read(Path, cancellationToken) : QuickLookArchive.Read(Path, cancellationToken), cancellationToken);
        var tree = new TreeView { Margin = new Thickness(8, 8, 8, 0) };
        // Peek expands only the root level.
        foreach (var entry in archive.Root) tree.Items.Add(Item(entry, expand: true));
        Grid Totals()
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*,Auto,*") };
            void Cell(string text, int column) => grid.Children.Add(Ui.Column(new TextBlock
            {
                Text = text, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Foreground = DesignTokens.Paint(DesignTokens.Text), TextTrimming = TextTrimming.CharacterEllipsis
            }, column));
            void Divider(int column) => grid.Children.Add(Ui.Column(new Border { Width = 1, Height = 20, Background = DesignTokens.Paint(DesignTokens.Hairline) }, column));
            Cell($"{archive.Directories:N0} 目录", 0); Divider(1); Cell($"{archive.Files:N0} 个文件", 2); Divider(3);
            Cell($"{QuickLookPolicy.ReadableSize(archive.ArchiveSize, false)} (已提取 {QuickLookPolicy.ReadableSize(archive.ExtractedSize, false)})", 4);
            return grid;
        }
        var totals = new Border { Background = DesignTokens.Paint(DesignTokens.Surface), CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(12),
            BorderBrush = DesignTokens.Paint(DesignTokens.Hairline), BorderThickness = new Thickness(1), Child = Totals() };
        DockPanel.SetDock(totals, Dock.Bottom);
        View = new DockPanel { Children = { totals, tree } };
    }

    private TreeViewItem Item(QuickLookArchiveEntry entry, bool expand)
    {
        var icon = Context.Source.SmallIcon(entry.Name, entry.IsDirectory);
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children =
        {
            icon is null ? new LineIcon(entry.IsDirectory ? IconKind.Folder : IconKind.File) { Width = 16, Height = 16 } : new Image { Source = icon, Width = 16, Height = 16 },
            new TextBlock { Text = entry.Name, VerticalAlignment = VerticalAlignment.Center }
        } };
        if (!entry.IsDirectory) header.Children.Add(new TextBlock { Text = QuickLookPolicy.ReadableSize(entry.Size, false), Foreground = Secondary, VerticalAlignment = VerticalAlignment.Center });
        var item = new TreeViewItem { Header = header };
        if (!entry.IsDirectory || entry.Children.Count == 0) return item;
        var filled = false;
        void Fill()
        {
            if (filled) return;
            filled = true; item.Items.Clear();
            foreach (var child in entry.Children.Take(MaximumChildren)) item.Items.Add(Item(child, expand: false));
            if (entry.Children.Count > MaximumChildren)
                item.Items.Add(new TreeViewItem { Header = new TextBlock { Text = $"还有 {entry.Children.Count - MaximumChildren:N0} 项", Foreground = Secondary } });
        }
        item.Items.Add(new TreeViewItem());
        item.PropertyChanged += (_, e) => { if (e.Property == TreeViewItem.IsExpandedProperty && item.IsExpanded) Fill(); };
        if (expand) { Fill(); item.IsExpanded = true; }
        return item;
    }
}

// Peek's UnsupportedFilePreview, also used for folders: icon on the left, name and details on the right.
internal sealed class QuickLookInfo(string path, QuickLookContext context, bool thumbnailAllowed = true) : QuickLookPreview(path, context)
{
    private readonly CancellationTokenSource _stop = new();
    private Bitmap? _icon;
    private bool _disposed;

    public override Task<(double Width, double Height)?> MeasureAsync(CancellationToken cancellationToken) =>
        Task.FromResult<(double, double)?>((QuickLookPolicy.InfoWidth, QuickLookPolicy.InfoHeight));

    public override async Task LoadAsync(CancellationToken cancellationToken)
    {
        var directory = Directory.Exists(Path);
        var info = directory ? (FileSystemInfo)new DirectoryInfo(Path) : new FileInfo(Path);
        if (!info.Exists) throw new FileNotFoundException("文件不存在。", Path);
        var type = Context.Source.TypeName(Path, directory);
        var thumbnail = thumbnailAllowed
            ? await Context.Source.ThumbnailAsync(Path, (int)Math.Round(180 * Context.Scale), thumbnailOnly: false, cancellationToken)
            : null;
        if (_disposed || cancellationToken.IsCancellationRequested)
        {
            thumbnail?.Dispose();
            return;
        }
        _icon = thumbnail;
        Control icon = _icon is null ? new LineIcon(directory ? IconKind.Folder : IconKind.File) { Width = 120, Height = 120 }
            : new Image { Source = _icon, Stretch = Stretch.Uniform };
        var details = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children =
        {
            new TextBlock { Text = info.Name.Length > 0 ? info.Name : Path, FontSize = 28, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
                MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = DesignTokens.Paint(DesignTokens.Text), Margin = new Thickness(0, 0, 0, 6) },
            Label($"文件类型: {type}")
        } };
        var size = Label("大小: ");
        details.Children.Add(size);
        var dates = Label($"修改日期: {Date(info.LastWriteTime)}");
        if (directory)
        {
            var contains = Label("包含: ");
            var scanning = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new QuickLookSpinner { Width = 14, Height = 14 }, Label("正在扫描…") } };
            var warning = new LineIcon(IconKind.Warn, brush: DesignTokens.Paint(DesignTokens.Attention)) { Width = 14, Height = 14, IsVisible = false, VerticalAlignment = VerticalAlignment.Center };
            var containsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { contains, warning } };
            details.Children.Add(containsRow); details.Children.Add(scanning);
            void Show(QuickLookFolderTotals totals)
            {
                var pending = !totals.Done && totals.Files == 0 && totals.Folders == 0;
                scanning.IsVisible = pending; containsRow.IsVisible = !pending; size.IsVisible = !pending;
                var suffix = totals.Done && totals.Incomplete ? " (未完成)" : "";
                size.Text = $"大小: {QuickLookPolicy.ReadableSize(totals.Bytes)}{suffix}";
                contains.Text = $"包含: {QuickLookPolicy.FolderContents(totals.Files, totals.Folders)}{suffix}";
                warning.IsVisible = totals.Done && totals.Incomplete;
            }
            Show(default);
            var token = _stop.Token;
            // Recursive totals grow live, refreshed at most 15 times a second.
            _ = Task.Run(() => QuickLookFolderScan.Run(Path, totals => Dispatcher.UIThread.Post(() => { if (!token.IsCancellationRequested) Show(totals); }),
                TimeSpan.FromMilliseconds(1000 / 15.0), token), token);
        }
        else size.Text = $"大小: {QuickLookPolicy.ReadableSize(((FileInfo)info).Length)}";
        details.Children.Add(dates);
        var frame = new Border { Width = 180, Height = 180, VerticalAlignment = VerticalAlignment.Center, Child = icon };
        View = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 24, Margin = new Thickness(24), Children = { frame, Ui.Column(details, 1) } };
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stop.Cancel();
        _icon?.Dispose(); _icon = null;
        _stop.Dispose();
    }
}

// Peek's ProgressRing: an arc turning once a second.
internal sealed class QuickLookSpinner : Control
{
    private static readonly IBrush AccentBrush = DesignTokens.Paint(DesignTokens.Accent);
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private double _angle;
    public QuickLookSpinner()
    {
        Width = Height = 32;
        _timer.Tick += (_, _) => { _angle = (_angle + 6) % 360; InvalidateVisual(); };
        AttachedToVisualTree += (_, _) => _timer.Start();
        DetachedFromVisualTree += (_, _) => _timer.Stop();
    }
    public override void Render(DrawingContext context)
    {
        var size = Math.Min(Bounds.Width, Bounds.Height);
        var thickness = Math.Max(2, size / 10);
        var radius = (size - thickness) / 2;
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var start = _angle * Math.PI / 180; var end = start + Math.PI * 1.4;
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(center.X + radius * Math.Cos(start), center.Y + radius * Math.Sin(start)), false);
            g.ArcTo(new Point(center.X + radius * Math.Cos(end), center.Y + radius * Math.Sin(end)), new Size(radius, radius), 0, true, SweepDirection.Clockwise);
        }
        context.DrawGeometry(null, new Pen(AccentBrush, thickness, lineCap: PenLineCap.Round), geometry);
    }
}
