namespace Tbox.Core;

public enum ScrollCaptureFrameDecision
{
    Started,
    Duplicate,
    Appended,
    Moved,
    NoMatch,
    LimitReached
}

public enum ScrollCaptureDirection
{
    None,
    Up,
    Down
}

public readonly record struct ScrollCaptureFrameResult(
    ScrollCaptureFrameDecision Decision,
    int AddedRows,
    int TotalHeight,
    double MatchError,
    ScrollCaptureDirection Direction,
    int ViewportTop);

public sealed class ScrollCaptureStitcher
{
    public const int DefaultMaximumPixels = 25_000_000;
    public const int DefaultMaximumHeight = 50_000;

    private const double ExactDuplicateErrorThreshold = 0.18;
    private const double SimilarFrameErrorThreshold = 2.5;
    private const double MatchErrorThreshold = 13;
    private const int DifferenceVerticalBandCount = 16;
    private const int MaximumLocalizedChangeBands = 6;
    private readonly int _width;
    private readonly int _frameHeight;
    private readonly int _maximumHeight;
    private readonly List<byte[]> _segments = [];
    private byte[]? _lastFrame;
    private byte[]? _lastFrameLuma;
    private ScrollCaptureDirection _lastDirection;

    public ScrollCaptureStitcher(
        int width,
        int frameHeight,
        int maximumPixels = DefaultMaximumPixels,
        int maximumHeight = DefaultMaximumHeight)
    {
        if (width < 1) throw new ArgumentOutOfRangeException(nameof(width));
        if (frameHeight < 2) throw new ArgumentOutOfRangeException(nameof(frameHeight));
        if (maximumPixels < width * 2L) throw new ArgumentOutOfRangeException(nameof(maximumPixels));
        if (maximumHeight < 2) throw new ArgumentOutOfRangeException(nameof(maximumHeight));

        _width = width;
        _frameHeight = frameHeight;
        _maximumHeight = Math.Min(maximumHeight, maximumPixels / width);
    }

    public int Width => _width;
    public int Height { get; private set; }
    public int ViewportTop { get; private set; }
    public bool HasFrame => _lastFrame is not null;

    public ScrollCaptureFrameResult AddFrame(ReadOnlySpan<byte> bgraPixels)
    {
        var expectedLength = checked(_width * _frameHeight * 4);
        if (bgraPixels.Length != expectedLength)
        {
            throw new ArgumentException("滚动截图帧尺寸不匹配。", nameof(bgraPixels));
        }

        if (_lastFrame is null)
        {
            var firstRows = Math.Min(_frameHeight, _maximumHeight);
            var first = bgraPixels[..checked(firstRows * _width * 4)].ToArray();
            _segments.Add(first);
            _lastFrame = bgraPixels.ToArray();
            _lastFrameLuma = null;
            Height = firstRows;
            var firstDecision = firstRows < _frameHeight
                ? ScrollCaptureFrameDecision.LimitReached
                : ScrollCaptureFrameDecision.Started;
            ViewportTop = 0;
            return new ScrollCaptureFrameResult(
                firstDecision,
                firstRows,
                Height,
                0,
                ScrollCaptureDirection.None,
                ViewportTop);
        }

        var difference = CalculateFrameDifference(_lastFrame, bgraPixels);
        if (difference.MeanError <= ExactDuplicateErrorThreshold || difference.ChangedRatio <= 0.0015)
        {
            return new ScrollCaptureFrameResult(
                ScrollCaptureFrameDecision.Duplicate,
                0,
                Height,
                difference.MeanError,
                ScrollCaptureDirection.None,
                ViewportTop);
        }

        if (difference.ChangedVerticalBandCount <= MaximumLocalizedChangeBands)
        {
            return new ScrollCaptureFrameResult(
                ScrollCaptureFrameDecision.Duplicate,
                0,
                Height,
                difference.MeanError,
                ScrollCaptureDirection.None,
                ViewportTop);
        }

        var match = FindMatch(_lastFrame, bgraPixels);
        if (difference.MeanError <= SimilarFrameErrorThreshold &&
            difference.ChangedRatio <= 0.02 &&
            match.Error >= difference.MeanError * 0.6)
        {
            return new ScrollCaptureFrameResult(
                ScrollCaptureFrameDecision.Duplicate,
                0,
                Height,
                difference.MeanError,
                ScrollCaptureDirection.None,
                ViewportTop);
        }
        if (match.Shift <= 0 || match.Error > MatchErrorThreshold)
        {
            return new ScrollCaptureFrameResult(
                ScrollCaptureFrameDecision.NoMatch,
                0,
                Height,
                match.Error,
                ScrollCaptureDirection.None,
                ViewportTop);
        }

        return match.Direction == ScrollCaptureDirection.Up
            ? ApplyUpwardFrame(bgraPixels, match)
            : ApplyDownwardFrame(bgraPixels, match);
    }

    public byte[] Complete()
    {
        if (_segments.Count == 0) throw new InvalidOperationException("还没有可完成的滚动截图。");

        var output = new byte[checked(_width * Height * 4)];
        var offset = 0;
        foreach (var segment in _segments)
        {
            Buffer.BlockCopy(segment, 0, output, offset, segment.Length);
            offset += segment.Length;
        }
        return output;
    }

    internal (byte[] Pixels, int Width, int Height) CreatePreview(int maximumWidth, int maximumHeight)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumHeight);
        if (!HasFrame) throw new InvalidOperationException("还没有可预览的滚动截图。");
        var scale = Math.Min(1, Math.Min(maximumWidth / (double)_width, maximumHeight / (double)Height));
        var width = Math.Max(1, (int)Math.Floor(_width * scale));
        var height = Math.Max(1, (int)Math.Floor(Height * scale));
        if (width == _width && height == Height) return (Complete(), width, height);

        var preview = new byte[checked(width * height * 4)];
        var columns = new int[width];
        for (var x = 0; x < width; x++)
            columns[x] = SampleCoordinate(x, _width, width);
        var sourceStride = _width * 4;
        var previewPixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(preview.AsSpan());
        var firstRow = 0;
        var targetRow = 0;
        foreach (var segment in _segments)
        {
            var end = firstRow + segment.Length / sourceStride;
            var segmentPixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(segment.AsSpan());
            while (targetRow < height)
            {
                var row = SampleCoordinate(targetRow, Height, height);
                if (row >= end) break;
                var source = segmentPixels.Slice((row - firstRow) * _width, _width);
                var target = previewPixels.Slice(targetRow * width, width);
                for (var x = 0; x < width; x++)
                    target[x] = source[columns[x]];
                targetRow++;
            }
            firstRow = end;
        }
        return (preview, width, height);
    }

    private static int SampleCoordinate(int coordinate, int sourceSize, int targetSize) =>
        (int)((2L * coordinate + 1) * sourceSize / (2L * targetSize));

    public static double CalculateFrameError(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
        => CalculateFrameDifference(first, second).MeanError;

    public static bool AreFramesVisuallyStable(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second)
    {
        var difference = CalculateFrameDifference(first, second);
        return difference.MeanError <= 1.5 && difference.ChangedRatio <= 0.05;
    }

    private static FrameDifference CalculateFrameDifference(
        ReadOnlySpan<byte> first,
        ReadOnlySpan<byte> second)
    {
        if (first.Length != second.Length || first.Length % 4 != 0)
        {
            throw new ArgumentException("画面像素数据尺寸不一致。", nameof(second));
        }

        if (first.IsEmpty) return new FrameDifference(0, 0, 0);
        long difference = 0;
        var pixelCount = first.Length / 4;
        var sampleCount = Math.Min(pixelCount, 20_000);
        var changedSamples = 0;
        Span<bool> changedVerticalBands = stackalloc bool[DifferenceVerticalBandCount];
        for (var sample = 0; sample < sampleCount; sample++)
        {
            var cellStart = (int)((long)sample * pixelCount / sampleCount);
            var cellEnd = (int)((long)(sample + 1) * pixelCount / sampleCount);
            var cellWidth = Math.Max(1, cellEnd - cellStart);
            var jitter = (int)((uint)(sample * 1_103_515_245 + 12_345) % (uint)cellWidth);
            var pixel = Math.Min(pixelCount - 1, cellStart + jitter);
            var index = pixel * 4;
            var sampleDifference = Math.Abs(Luma(first, index) - Luma(second, index));
            difference += sampleDifference;
            if (sampleDifference >= 8)
            {
                changedSamples++;
                var band = Math.Min(
                    DifferenceVerticalBandCount - 1,
                    (int)((long)pixel * DifferenceVerticalBandCount / pixelCount));
                changedVerticalBands[band] = true;
            }
        }
        var changedVerticalBandCount = 0;
        foreach (var changed in changedVerticalBands)
        {
            if (changed) changedVerticalBandCount++;
        }
        return new FrameDifference(
            difference / (double)sampleCount,
            changedSamples / (double)sampleCount,
            changedVerticalBandCount);
    }

    private (int StartX, int EndX, int XStep, int ColCount) LumaColumns()
    {
        var startX = _width / 12;
        var endX = _width - startX;
        var xStep = Math.Max(1, (endX - startX) / 160);
        var colCount = endX > startX ? (endX - startX + xStep - 1) / xStep : 0;
        return (startX, endX, xStep, colCount);
    }

    private byte[] ExtractLumaStrip(ReadOnlySpan<byte> bgra)
    {
        var (startX, endX, xStep, colCount) = LumaColumns();
        var strip = GC.AllocateUninitializedArray<byte>(checked(_frameHeight * colCount));
        if (colCount == 0) return strip;
        for (var y = 0; y < _frameHeight; y++)
        {
            var rowOffset = y * _width;
            var dstOffset = y * colCount;
            var col = 0;
            for (var x = startX; x < endX; x += xStep)
            {
                strip[dstOffset + col++] = (byte)Luma(bgra, (rowOffset + x) * 4);
            }
        }
        return strip;
    }

    private ScrollMatch FindBestShift(
        ReadOnlySpan<byte> previousLuma,
        ReadOnlySpan<byte> currentLuma,
        int colCount,
        ScrollCaptureDirection direction)
    {
        var minimumOverlap = Math.Max(24, _frameHeight / 5);
        var maximumShift = _frameHeight - minimumOverlap;
        if (maximumShift < 1 || colCount == 0) return new ScrollMatch(direction, 0, double.MaxValue);

        var coarseStep = Math.Max(1, _frameHeight / 160);
        var bestShift = 0;
        var bestError = double.MaxValue;
        for (var shift = 1; shift <= maximumShift; shift += coarseStep)
        {
            var error = CalculateOverlapError(previousLuma, currentLuma, colCount, shift, direction, bestError);
            if (error < bestError)
            {
                bestShift = shift;
                bestError = error;
            }
        }

        var refineStart = Math.Max(1, bestShift - coarseStep);
        var refineEnd = Math.Min(maximumShift, bestShift + coarseStep);
        for (var shift = refineStart; shift <= refineEnd; shift++)
        {
            var error = CalculateOverlapError(previousLuma, currentLuma, colCount, shift, direction, bestError);
            if (error < bestError)
            {
                bestShift = shift;
                bestError = error;
            }
        }
        return new ScrollMatch(direction, bestShift, bestError);
    }

    private double CalculateOverlapError(
        ReadOnlySpan<byte> previousLuma,
        ReadOnlySpan<byte> currentLuma,
        int colCount,
        int shift,
        ScrollCaptureDirection direction,
        double bestError)
    {
        var overlap = _frameHeight - shift;
        var verticalMargin = Math.Min(
            Math.Max(2, _frameHeight / 12),
            Math.Max(0, (overlap - 24) / 3));
        var sampleStartY = verticalMargin;
        var sampleEndY = overlap - verticalMargin;
        var sampleHeight = sampleEndY - sampleStartY;
        var rowSamples = Math.Min(64, sampleHeight);
        if (rowSamples <= 0 || colCount <= 0) return double.MaxValue;
        var totalSamples = rowSamples * colCount;
        var cutoff = bestError < double.MaxValue ? (long)Math.Ceiling(bestError * totalSamples) + 1 : long.MaxValue;
        long difference = 0;

        for (var rowSample = 0; rowSample < rowSamples; rowSample++)
        {
            var currentY = rowSamples == 1
                ? sampleStartY
                : sampleStartY + rowSample * (sampleHeight - 1) / (rowSamples - 1);
            var previousY = direction == ScrollCaptureDirection.Down
                ? currentY + shift
                : currentY;
            var matchedCurrentY = direction == ScrollCaptureDirection.Down
                ? currentY
                : currentY + shift;
            var prevRow = previousLuma.Slice(previousY * colCount, colCount);
            var currRow = currentLuma.Slice(matchedCurrentY * colCount, colCount);
            for (var col = 0; col < colCount; col++)
            {
                difference += Math.Abs(prevRow[col] - currRow[col]);
            }
            if (difference >= cutoff) return double.MaxValue;
        }

        return difference / (double)totalSamples;
    }

    private static int Luma(ReadOnlySpan<byte> pixels, int index) =>
        (pixels[index] * 29 + pixels[index + 1] * 150 + pixels[index + 2] * 77) >> 8;

    private byte[]? _pendingFrameLuma;

    private ScrollMatch FindMatch(ReadOnlySpan<byte> previous, ReadOnlySpan<byte> current)
    {
        const double fastPathErrorThreshold = 2.0;
        var colCount = LumaColumns().ColCount;
        var previousLuma = _lastFrameLuma ??= ExtractLumaStrip(previous);
        var currentLuma = ExtractLumaStrip(current);
        _pendingFrameLuma = currentLuma;

        if (_lastDirection != ScrollCaptureDirection.None)
        {
            var primary = FindBestShift(previousLuma, currentLuma, colCount, _lastDirection);
            if (primary.Shift > 0 && primary.Error <= fastPathErrorThreshold) return primary;
            var secondaryDirection = _lastDirection == ScrollCaptureDirection.Down
                ? ScrollCaptureDirection.Up
                : ScrollCaptureDirection.Down;
            var secondary = FindBestShift(previousLuma, currentLuma, colCount, secondaryDirection);
            return _lastDirection == ScrollCaptureDirection.Down
                ? ChooseMatch(primary, secondary)
                : ChooseMatch(secondary, primary);
        }
        return ChooseMatch(
            FindBestShift(previousLuma, currentLuma, colCount, ScrollCaptureDirection.Down),
            FindBestShift(previousLuma, currentLuma, colCount, ScrollCaptureDirection.Up));
    }

    private ScrollMatch ChooseMatch(ScrollMatch downward, ScrollMatch upward)
    {
        const double equivalentErrorTolerance = 0.05;
        if (_lastDirection == ScrollCaptureDirection.Down &&
            downward.Error <= upward.Error + equivalentErrorTolerance)
        {
            return downward;
        }
        if (_lastDirection == ScrollCaptureDirection.Up &&
            upward.Error <= downward.Error + equivalentErrorTolerance)
        {
            return upward;
        }
        return downward.Error <= upward.Error ? downward : upward;
    }

    private ScrollCaptureFrameResult ApplyDownwardFrame(
        ReadOnlySpan<byte> bgraPixels,
        ScrollMatch match)
    {
        var nextViewportTop = ViewportTop + match.Shift;
        var requiredBottom = nextViewportTop + _frameHeight;
        var requestedRows = Math.Max(0, requiredBottom - Height);
        if (requestedRows == 0)
        {
            bgraPixels.CopyTo(_lastFrame!);
            _lastFrameLuma = _pendingFrameLuma;
            _lastDirection = ScrollCaptureDirection.Down;
            ViewportTop = nextViewportTop;
            return new ScrollCaptureFrameResult(
                ScrollCaptureFrameDecision.Moved,
                0,
                Height,
                match.Error,
                match.Direction,
                ViewportTop);
        }

        var allowedRows = Math.Min(requestedRows, _maximumHeight - Height);
        if (allowedRows <= 0)
        {
            return new ScrollCaptureFrameResult(
                ScrollCaptureFrameDecision.LimitReached,
                0,
                Height,
                match.Error,
                match.Direction,
                ViewportTop);
        }

        var sourceRow = _frameHeight - requestedRows;
        var sourceOffset = checked(sourceRow * _width * 4);
        var segmentLength = checked(allowedRows * _width * 4);
        _segments.Add(bgraPixels.Slice(sourceOffset, segmentLength).ToArray());
        bgraPixels.CopyTo(_lastFrame!);
        _lastFrameLuma = _pendingFrameLuma;
        _lastDirection = ScrollCaptureDirection.Down;
        Height += allowedRows;
        ViewportTop = Math.Clamp(nextViewportTop, 0, Math.Max(0, Height - _frameHeight));

        var decision = allowedRows < requestedRows || Height >= _maximumHeight
            ? ScrollCaptureFrameDecision.LimitReached
            : ScrollCaptureFrameDecision.Appended;
        return new ScrollCaptureFrameResult(
            decision,
            allowedRows,
            Height,
            match.Error,
            match.Direction,
            ViewportTop);
    }

    private ScrollCaptureFrameResult ApplyUpwardFrame(
        ReadOnlySpan<byte> bgraPixels,
        ScrollMatch match)
    {
        var nextViewportTop = ViewportTop - match.Shift;
        var requestedRows = Math.Max(0, -nextViewportTop);
        if (requestedRows == 0)
        {
            bgraPixels.CopyTo(_lastFrame!);
            _lastFrameLuma = _pendingFrameLuma;
            _lastDirection = ScrollCaptureDirection.Up;
            ViewportTop = nextViewportTop;
            return new ScrollCaptureFrameResult(
                ScrollCaptureFrameDecision.Moved,
                0,
                Height,
                match.Error,
                match.Direction,
                ViewportTop);
        }

        var allowedRows = Math.Min(requestedRows, _maximumHeight - Height);
        if (allowedRows <= 0)
        {
            return new ScrollCaptureFrameResult(
                ScrollCaptureFrameDecision.LimitReached,
                0,
                Height,
                match.Error,
                match.Direction,
                ViewportTop);
        }

        var sourceRow = requestedRows - allowedRows;
        var sourceOffset = checked(sourceRow * _width * 4);
        var segmentLength = checked(allowedRows * _width * 4);
        _segments.Insert(0, bgraPixels.Slice(sourceOffset, segmentLength).ToArray());
        bgraPixels.CopyTo(_lastFrame!);
        _lastFrameLuma = _pendingFrameLuma;
        _lastDirection = ScrollCaptureDirection.Up;
        Height += allowedRows;
        ViewportTop = Math.Max(0, nextViewportTop + allowedRows);

        var decision = allowedRows < requestedRows || Height >= _maximumHeight
            ? ScrollCaptureFrameDecision.LimitReached
            : ScrollCaptureFrameDecision.Appended;
        return new ScrollCaptureFrameResult(
            decision,
            allowedRows,
            Height,
            match.Error,
            match.Direction,
            ViewportTop);
    }

    private readonly record struct FrameDifference(
        double MeanError,
        double ChangedRatio,
        int ChangedVerticalBandCount);
    private readonly record struct ScrollMatch(
        ScrollCaptureDirection Direction,
        int Shift,
        double Error);
}
