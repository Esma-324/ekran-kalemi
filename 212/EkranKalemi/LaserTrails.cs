using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace EkranKalemi;

internal sealed class LaserTrails : FrameworkElement
{
    private const double TailSeconds = 0.55;
    private const double ReleaseSeconds = 2.5;

    private static readonly Pen OuterGlow = CreatePen(Color.FromArgb(0x28, 0xFF, 0x19, 0x31), 13);
    private static readonly Pen InnerGlow = CreatePen(Color.FromArgb(0xA0, 0xFF, 0x28, 0x40), 6);
    private static readonly Pen Beam = CreatePen(Color.FromRgb(0xFF, 0xAA, 0xB5), 2);
    private static readonly Brush Halo = CreateHalo();
    private static readonly Brush HeadRim = CreateBrush(Color.FromRgb(0xFF, 0x32, 0x47));
    private static readonly Brush HeadCore = CreateBrush(Color.FromRgb(0xFF, 0xF4, 0xF5));

    private readonly DrawingVisual _visual = new();
    private readonly Queue<(Point From, Point To, long Time)> _tail = new();
    private readonly Queue<(DrawingGroup Drawing, long Time)> _released = new();
    private Point? _head;
    private bool _rendering;

    public LaserTrails()
    {
        AddVisualChild(_visual);
    }

    public event Action? PresenceChanged;

    public bool HasInk => _head.HasValue || _released.Count > 0;

    protected override int VisualChildrenCount => 1;

    protected override Visual GetVisualChild(int index) =>
        index == 0 ? _visual : throw new ArgumentOutOfRangeException(nameof(index));

    public void Begin(Point point)
    {
        bool wasEmpty = !HasInk;
        _head = point;
        WatchFrames();
        if (wasEmpty)
            PresenceChanged?.Invoke();
    }

    public void Extend(Point point)
    {
        if (_head is not Point previous)
            return;

        _tail.Enqueue((previous, point, Stopwatch.GetTimestamp()));
        _head = point;
        WatchFrames();
    }

    public void Finish()
    {
        if (!_head.HasValue)
            return;

        long now = Stopwatch.GetTimestamp();
        TrimTail(now);
        var drawing = new DrawingGroup();
        using (DrawingContext context = drawing.Open())
            DrawActive(context, now);
        drawing.Freeze();
        _released.Enqueue((drawing, now));
        _head = null;
        _tail.Clear();
        WatchFrames();
    }

    public void Clear()
    {
        bool hadInk = HasInk;
        StopWatchingFrames();
        _head = null;
        _tail.Clear();
        _released.Clear();
        _visual.RenderOpen().Close();
        if (hadInk)
            PresenceChanged?.Invoke();
    }

    private void WatchFrames()
    {
        if (_rendering)
            return;

        CompositionTarget.Rendering += RenderFrame;
        _rendering = true;
    }

    private void StopWatchingFrames()
    {
        if (!_rendering)
            return;

        CompositionTarget.Rendering -= RenderFrame;
        _rendering = false;
    }

    private void RenderFrame(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        TrimTail(now);
        while (_released.TryPeek(out var oldest) && Age(oldest.Time, now) >= ReleaseSeconds)
            _released.Dequeue();

        using (DrawingContext context = _visual.RenderOpen())
        {
            foreach (var trail in _released)
            {
                double remaining = 1 - Age(trail.Time, now) / ReleaseSeconds;
                context.PushOpacity(remaining * remaining * remaining);
                context.DrawDrawing(trail.Drawing);
                context.Pop();
            }

            DrawActive(context, now);
        }

        if (_tail.Count == 0 && _released.Count == 0)
            StopWatchingFrames();
        if (!HasInk)
            PresenceChanged?.Invoke();
    }

    private void DrawActive(DrawingContext context, long now)
    {
        foreach (var segment in _tail)
        {
            double remaining = 1 - Age(segment.Time, now) / TailSeconds;
            context.PushOpacity(remaining * remaining);
            context.DrawLine(OuterGlow, segment.From, segment.To);
            context.DrawLine(InnerGlow, segment.From, segment.To);
            context.DrawLine(Beam, segment.From, segment.To);
            context.Pop();
        }

        if (_head is Point head)
        {
            context.DrawEllipse(Halo, null, head, 18, 18);
            context.DrawEllipse(HeadRim, null, head, 5, 5);
            context.DrawEllipse(HeadCore, null, head, 2.7, 2.7);
        }
    }

    private void TrimTail(long now)
    {
        while (_tail.TryPeek(out var oldest) && Age(oldest.Time, now) >= TailSeconds)
            _tail.Dequeue();
    }

    private static double Age(long time, long now) => Stopwatch.GetElapsedTime(time, now).TotalSeconds;

    private static Pen CreatePen(Color color, double thickness)
    {
        var pen = new Pen(CreateBrush(color), thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        pen.Freeze();
        return pen;
    }

    private static Brush CreateBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Brush CreateHalo()
    {
        var brush = new RadialGradientBrush
        {
            GradientStops =
            [
                new GradientStop(Color.FromArgb(0xDD, 0xFF, 0x3D, 0x48), 0),
                new GradientStop(Color.FromArgb(0x85, 0xFF, 0x16, 0x2B), 0.35),
                new GradientStop(Color.FromArgb(0x22, 0xFF, 0x16, 0x2B), 0.72),
                new GradientStop(Color.FromArgb(0, 0xFF, 0x16, 0x2B), 1)
            ]
        };
        brush.Freeze();
        return brush;
    }
}
