using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Tbox.Desktop.Platform;

namespace Tbox.Desktop.Views;

// Arrange only the current card and its two neighbours, regardless of collection size.
internal sealed class ShelfDeck : Panel
{
    public ShelfDeck(IPlatformServices platform, Action<int> turn)
    {
        _platform = platform;
        _turn = turn;
        _idle.Tick += (_, _) => Release(false);
        DetachedFromVisualTree += (_, _) => ResetGesture();
        Background = Brushes.Transparent;
        ClipToBounds = true;
    }

    internal void Place(Control child, int side)
    {
        child.Tag = side;
        child.ZIndex = side == 0 ? 3 : 1;
        child.RenderTransform = new MatrixTransform(Matrix.CreateRotation(side * Angle));
        if (side != 0)
        {
            child.Opacity = .82;
            child.PointerEntered += (_, _) => { if (_offset == 0) child.Opacity = 1; };
            child.PointerExited += (_, _) => { if (_offset == 0) child.Opacity = .82; };
        }
        Children.Add(child);
    }

    private static Size Card(Size size, int side)
    {
        var width = Math.Min(770, Math.Min(size.Width * .49, size.Height * 1.46)) * (side == 0 ? 1 : .77);
        return new Size(width, width * 9 / 16);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : 800,
            double.IsFinite(availableSize.Height) ? availableSize.Height : 272);
        foreach (var child in Children) child.Measure(Card(size, (int)child.Tag!));
        return size;
    }

    protected override Size ArrangeOverride(Size size)
    {
        foreach (var child in Children)
        {
            var side = (int)child.Tag!;
            var card = Card(size, side);
            var shift = Spacing(size);
            child.Arrange(new Rect((size.Width - card.Width) / 2 + side * shift,
                (size.Height - card.Height) / 2 + (side == 0 ? 0 : card.Height * .035), card.Width, card.Height));
        }
        return size;
    }

    // Precise wheel units in Avalonia.Native 11 correspond to 50 macOS points.
    private const double PointsPerUnit = 50;
    private const double Angle = 8 * Math.PI / 180;
    private readonly IPlatformServices _platform;
    private readonly Action<int> _turn;
    private readonly DispatcherTimer _idle = new() { Interval = TimeSpan.FromMilliseconds(85) };
    private IDisposable? _observation;
    private bool _tracking;
    private long _lastSample;
    private double _velocity;
    private double _offset;
    private int _animation;

    private static double Spacing(Size size) => Math.Min(size.Width * .25, Card(size, 0).Width * .53);

    internal void Scroll(PointerWheelEventArgs e)
    {
        if (Children.Count < 2 || e.KeyModifiers != KeyModifiers.None || Spacing(Bounds.Size) <= 0) return;
        var phase = _platform.CurrentScrollPhase;
        if (phase is ScrollPhase.Ended or ScrollPhase.Cancelled or ScrollPhase.Momentum)
        {
            if (_tracking) Release(phase == ScrollPhase.Cancelled);
            e.Handled = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y);
            return;
        }
        if (e.Delta.X == 0 || (!_tracking && Math.Abs(e.Delta.X) <= Math.Abs(e.Delta.Y))) return;
        e.Handled = true;
        var now = Environment.TickCount64;
        var delta = e.Delta.X * PointsPerUnit;
        if (!_tracking)
        {
            _animation++;
            RenderTransform = null;
            _tracking = true;
            _lastSample = now - 16;
            _velocity = 0;
        }
        if (_observation is null && phase is (ScrollPhase.Began or ScrollPhase.Changed) && TopLevel.GetTopLevel(this) is Window window)
            _observation = _platform.ObserveScrollEnd(window, Release);
        var elapsed = now - _lastSample;
        var instant = delta / Math.Clamp(elapsed, 8, 80);
        _velocity = elapsed > 80 || Math.Sign(_velocity) != Math.Sign(delta) ? instant : _velocity * .48 + instant * .52;
        _lastSample = now;
        var limit = Spacing(Bounds.Size);
        MoveCards(Math.Clamp(_offset + delta, -limit, limit));
        // Wheel devices without contact phases finish after a short gap. A trackpad with
        // explicit phases remains exactly where the fingers stopped, even during a pause.
        _idle.Stop();
        if (_observation is null) _idle.Start();
    }

    private void Release(bool cancelled)
    {
        if (!_tracking) return;
        _tracking = false;
        _idle.Stop();
        _observation?.Dispose();
        _observation = null;
        var spacing = Spacing(Bounds.Size);
        var fast = Math.Abs(_offset) >= 22 && Environment.TickCount64 - _lastSample < 120 &&
            Math.Abs(_velocity) >= .6 && Math.Sign(_velocity) == Math.Sign(_offset);
        var advance = !cancelled && spacing > 0 && (Math.Abs(_offset) >= Math.Min(50, spacing * .25) || fast);
        var direction = advance ? -Math.Sign(_offset) : 0;
        var target = -direction * spacing;
        var start = _offset;
        var generation = ++_animation;
        void Finish()
        {
            MoveCards(target);
            if (direction != 0) _turn(direction);
        }
        if (Math.Abs(target - start) < 1 || _platform.PrefersReducedMotion || TopLevel.GetTopLevel(this) is not { } top)
        {
            Finish();
            return;
        }
        var started = Environment.TickCount64;
        var duration = 85 + 65 * Math.Abs(target - start) / Math.Max(1, spacing);
        void Frame(TimeSpan _)
        {
            if (generation != _animation) return;
            var t = (Environment.TickCount64 - started) / duration;
            if (t >= 1) { Finish(); return; }
            MoveCards(target + (start - target) * Math.Pow(1 - t, 3));
            top.RequestAnimationFrame(Frame);
        }
        top.RequestAnimationFrame(Frame);
    }

    internal void ResetGesture()
    {
        _animation++;
        _tracking = false;
        _idle.Stop();
        _observation?.Dispose();
        _observation = null;
        if (_offset != 0) MoveCards(0);
    }

    // Keep the same controls, previews and playing frame throughout the gesture.
    private void MoveCards(double offset)
    {
        _offset = offset;
        var size = Bounds.Size;
        var spacing = Spacing(size);
        var progress = spacing > 0 ? Math.Clamp(offset / spacing, -1, 1) : 0;
        var width = Card(size, 0).Width;
        foreach (var child in Children)
        {
            var side = (int)child.Tag!;
            // A pair has one neighbour. When swiping towards the empty side, fade it
            // out, switch slots at zero opacity and reveal it before the crossover.
            // Never drag it backwards through the centre or show the same item twice.
            var wrap = Children.Count == 2 ? Math.Clamp(side * progress * 4, 0, 1) : 0;
            var slot = wrap < .5 ? side : -side;
            var position = slot + progress;
            var distance = Math.Abs(position);
            var depth = Math.Min(1, distance);
            var scale = (1 - .23 * depth) / (side == 0 ? 1 : .77);
            // Mirror the arranged centre. The layout engine already rounded its bounds to pixels.
            var x = slot == side ? offset : offset + size.Width - 2 * child.Bounds.Center.X;
            var y = (depth - Math.Abs(side)) * width * .77 * 9 / 16 * .035;
            // Reveal the approaching card at the shared edge instead of adding
            // horizontal travel. Both centres track the fingers through the swap.
            var crossing = Math.Max(0, 1 - 4 * Math.Abs(depth - .5));
            if (crossing > 0 && distance <= .5)
            {
                var clip = child.Clip as RectangleGeometry ?? new RectangleGeometry { RadiusX = 14, RadiusY = 14 };
                var crop = Math.Max(0, child.Bounds.Width - spacing / scale) * crossing / 2;
                clip.Rect = new Rect(position > 0 ? crop : 0, 0, child.Bounds.Width - crop, child.Bounds.Height);
                child.Clip = clip;
            }
            else child.Clip = null;
            child.ZIndex = distance < .5 ? 3 : distance <= 1 ? 2 : 1;
            child.Opacity = (1 - .18 * depth) * Math.Clamp(2 - distance, 0, 1) * Math.Abs(1 - 2 * wrap);
            if (side != 0) child.IsHitTestVisible = child.Opacity > 0;
            ((MatrixTransform)child.RenderTransform!).Matrix = Matrix.CreateScale(scale, scale)
                * Matrix.CreateRotation(Math.Clamp(position, -1, 1) * Angle * (1 - crossing))
                * Matrix.CreateTranslation(x, y);
        }
    }
}
