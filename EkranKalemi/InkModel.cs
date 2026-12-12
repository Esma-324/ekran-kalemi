using System.Windows;
using System.Windows.Media;

namespace EkranKalemi;

internal enum InkTool
{
    Cursor,
    Pen,
    Eraser,
    Rectangle,
    Ellipse,
    Line,
    Arrow,
    Highlighter,
    Laser,
    Triangle,
    DoubleArrow
}

internal static class InkTools
{
    public static bool IsShape(InkTool tool) =>
        tool is InkTool.Rectangle or InkTool.Ellipse or InkTool.Line or InkTool.Arrow
            or InkTool.Triangle or InkTool.DoubleArrow;

    public static string DisplayName(InkTool tool) => tool switch
    {
        InkTool.Cursor => "İmleç",
        InkTool.Pen => "Kalem",
        InkTool.Highlighter => "Fosforlu kalem",
        InkTool.Laser => "Lazer kalem",
        InkTool.Eraser => "Silgi",
        InkTool.Rectangle => "Dikdörtgen",
        InkTool.Ellipse => "Daire",
        InkTool.Line => "Düz çizgi",
        InkTool.Arrow => "Ok",
        InkTool.Triangle => "Üçgen",
        InkTool.DoubleArrow => "Çift yönlü ok",
        _ => tool.ToString()
    };
}

/// <summary>
/// Değişmez bir çizgi parçası. Kalem izleri ve şekiller aynı biçimde,
/// nokta dizisi olarak saklanır; böylece silgi hepsini aynı yolla böler.
/// Widths basınca veya mürekkep ucunun yönüne göre değişen kalınlıkları tutar.
/// Null ise çizgi Thickness ile sabit kalınlıktadır.
/// </summary>
internal sealed class InkStroke
{
    public InkStroke(Point[] points, Color color, double thickness, double[]? widths = null,
        PenStyle style = PenStyle.Normal)
    {
        Points = points;
        Color = color;
        Thickness = thickness;
        Style = style;
        Widths = widths is { Length: > 0 } && widths.Length == points.Length ? widths : null;
        Bounds = ComputeBounds(points);
    }

    public Point[] Points { get; }
    public Color Color { get; }

    /// <summary>Sabit kalınlık; basınçlı çizgide kullanıcının seçtiği taban kalınlık.</summary>
    public double Thickness { get; }

    /// <summary>Nokta başına çizim kalınlığı. Sabit kalınlıkta null.</summary>
    public double[]? Widths { get; }
    public PenStyle Style { get; }

    public Rect Bounds { get; }

    /// <summary>Çizginin en kalın yeri; silginin ilk eleme testinde kullanılır.</summary>
    public double MaxWidth => Widths == null ? Thickness : Widths.Max();

    private static Rect ComputeBounds(Point[] points)
    {
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        foreach (Point p in points)
        {
            minX = Math.Min(minX, p.X);
            minY = Math.Min(minY, p.Y);
            maxX = Math.Max(maxX, p.X);
            maxY = Math.Max(maxY, p.Y);
        }

        return points.Length == 0 ? Rect.Empty : new Rect(minX, minY, maxX - minX, maxY - minY);
    }
}

/// <summary>
/// Çizim listesi ve geri/ileri alma geçmişi. Anlık görüntüler çizgilerin
/// kendisini kopyalamadan yalnızca çizgi başvurularını saklar.
/// </summary>
internal sealed class InkDocument
{
    private const int MaxHistory = 100;

    private readonly List<InkStroke> _strokes = [];
    private readonly List<InkStroke[]> _undo = [];
    private readonly List<InkStroke[]> _redo = [];
    private InkStroke[]? _eraseSnapshot;

    public event Action? Changed;

    public IReadOnlyList<InkStroke> Strokes => _strokes;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public bool IsEmpty => _strokes.Count == 0;

    public void Add(InkStroke stroke)
    {
        RecordEdit(_strokes.ToArray());
        _strokes.Add(stroke);
        Changed?.Invoke();
    }

    public void Clear()
    {
        if (_strokes.Count == 0)
            return;

        RecordEdit(_strokes.ToArray());
        _strokes.Clear();
        Changed?.Invoke();
    }

    public bool Undo() => Restore(_undo, _redo);

    public bool Redo() => Restore(_redo, _undo);

    private bool Restore(List<InkStroke[]> source, List<InkStroke[]> destination)
    {
        if (source.Count == 0)
            return false;

        InkStroke[] snapshot = source[^1];
        destination.Add(_strokes.ToArray());
        source.RemoveAt(source.Count - 1);
        _strokes.Clear();
        _strokes.AddRange(snapshot);
        Changed?.Invoke();
        return true;
    }

    public void BeginErase()
    {
        _eraseSnapshot = _strokes.ToArray();
    }

    public void EraseAlong(Point from, Point to, double radius)
    {
        double distance = (to - from).Length;
        int steps = Math.Max(1, (int)Math.Ceiling(distance / Math.Max(1, radius / 2)));
        bool changed = false;

        for (int i = 0; i <= steps; i++)
        {
            Point center = from + (to - from) * (i / (double)steps);
            changed |= EraseAt(center, radius);
        }

        if (!changed)
            return;

        // Bir sürükleme tek geri alma adımıdır; görüntü yalnızca ilk gerçek silmede kaydedilir.
        if (_eraseSnapshot != null)
        {
            RecordEdit(_eraseSnapshot);
            _eraseSnapshot = null;
        }

        Changed?.Invoke();
    }

    public void EndErase()
    {
        _eraseSnapshot = null;
    }

    private bool EraseAt(Point center, double radius)
    {
        bool changed = false;
        for (int i = _strokes.Count - 1; i >= 0; i--)
        {
            List<InkStroke>? pieces = StrokeEraser.Erase(_strokes[i], center, radius);
            if (pieces == null)
                continue;

            _strokes.RemoveAt(i);
            _strokes.InsertRange(i, pieces);
            changed = true;
        }

        return changed;
    }

    private void RecordEdit(InkStroke[] snapshot)
    {
        _redo.Clear();
        _undo.Add(snapshot);
        if (_undo.Count > MaxHistory)
            _undo.RemoveAt(0);
    }
}

internal static class StrokeEraser
{
    /// <summary>
    /// Silgi dairesi çizgiye değmiyorsa null döner. Değiyorsa çizginin
    /// silgi dışında kalan parçalarını döner (boş liste: tamamen silindi).
    /// </summary>
    public static List<InkStroke>? Erase(InkStroke stroke, Point center, double radius)
    {
        double reach = radius + stroke.MaxWidth / 2;
        Rect area = stroke.Bounds;
        area.Inflate(reach, reach);
        if (!area.Contains(center) || !Touches(stroke.Points, center, reach))
            return null;

        (List<Point> dense, List<double>? denseWidths) =
            Densify(stroke.Points, stroke.Widths, Math.Clamp(radius / 3, 1, 3));

        var pieces = new List<InkStroke>();
        var run = new List<Point>();
        List<double>? runWidths = denseWidths == null ? null : [];
        bool removedAny = false;

        for (int i = 0; i < dense.Count; i++)
        {
            double local = denseWidths?[i] ?? stroke.Thickness;
            if ((dense[i] - center).Length <= radius + local / 2)
            {
                removedAny = true;
                Flush(run, runWidths, pieces, stroke);
            }
            else
            {
                run.Add(dense[i]);
                runWidths?.Add(local);
            }
        }

        if (!removedAny)
            return null;

        Flush(run, runWidths, pieces, stroke);
        return pieces;
    }

    private static bool Touches(Point[] points, Point center, double reach)
    {
        if (points.Length == 1)
            return (points[0] - center).Length <= reach;

        for (int i = 1; i < points.Length; i++)
        {
            if (DistanceToSegment(center, points[i - 1], points[i]) <= reach)
                return true;
        }

        return false;
    }

    private static void Flush(
        List<Point> run,
        List<double>? runWidths,
        List<InkStroke> pieces,
        InkStroke source)
    {
        if (run.Count >= 2)
        {
            pieces.Add(new InkStroke(
                run.ToArray(),
                source.Color,
                source.Thickness,
                runWidths?.ToArray(),
                source.Style));
        }

        run.Clear();
        runWidths?.Clear();
    }

    private static (List<Point> Points, List<double>? Widths) Densify(
        Point[] points,
        double[]? widths,
        double step)
    {
        var result = new List<Point>(points.Length * 2) { points[0] };
        List<double>? resultWidths = widths == null ? null : new List<double>(points.Length * 2) { widths[0] };

        for (int i = 1; i < points.Length; i++)
        {
            Vector segment = points[i] - points[i - 1];
            int count = Math.Max(1, (int)Math.Ceiling(segment.Length / step));
            for (int k = 1; k <= count; k++)
            {
                double t = k / (double)count;
                result.Add(points[i - 1] + segment * t);
                if (resultWidths != null && widths != null)
                    resultWidths.Add(widths[i - 1] + (widths[i] - widths[i - 1]) * t);
            }
        }

        return (result, resultWidths);
    }

    private static double DistanceToSegment(Point p, Point a, Point b)
    {
        Vector ab = b - a;
        double lengthSquared = ab.LengthSquared;
        if (lengthSquared < 1e-9)
            return (p - a).Length;

        double t = Math.Clamp(Vector.Multiply(p - a, ab) / lengthSquared, 0, 1);
        return (p - (a + ab * t)).Length;
    }
}

internal static class ShapeBuilder
{
    public static Point[] Build(InkTool tool, Point start, Point end, double thickness) => tool switch
    {
        InkTool.Rectangle =>
        [
            start,
            new Point(end.X, start.Y),
            end,
            new Point(start.X, end.Y),
            start
        ],
        InkTool.Ellipse => Ellipse(start, end),
        InkTool.Triangle => Triangle(start, end),
        InkTool.Arrow => Arrow(start, end, thickness),
        InkTool.DoubleArrow => Arrow(start, end, thickness, bothEnds: true),
        _ => [start, end]
    };

    private static Point[] Ellipse(Point start, Point end)
    {
        Point center = new((start.X + end.X) / 2, (start.Y + end.Y) / 2);
        double rx = Math.Abs(end.X - start.X) / 2;
        double ry = Math.Abs(end.Y - start.Y) / 2;
        int segments = Math.Clamp((int)(Math.PI * (rx + ry) / 4), 24, 180);

        var points = new Point[segments + 1];
        for (int i = 0; i <= segments; i++)
        {
            double angle = 2 * Math.PI * i / segments;
            points[i] = new Point(center.X + rx * Math.Cos(angle), center.Y + ry * Math.Sin(angle));
        }

        return points;
    }

    private static Point[] Triangle(Point start, Point end)
    {
        var bounds = new Rect(start, end);
        var tip = new Point(bounds.Left + bounds.Width / 2, bounds.Top);
        return [tip, bounds.BottomRight, bounds.BottomLeft, tip];
    }

    private static Point[] Arrow(Point start, Point end, double thickness, bool bothEnds = false)
    {
        Vector shaft = end - start;
        double length = shaft.Length;
        if (length < 1)
            return [start, end];

        Vector unit = shaft / length;
        double head = Math.Min(Math.Max(12, thickness * 3.5), length * (bothEnds ? 0.45 : 0.6));
        Vector left = Rotate(unit, 0.45) * head;
        Vector right = Rotate(unit, -0.45) * head;
        return bothEnds
            ? [start + left, start, start + right, start, end, end - left, end, end - right]
            : [start, end, end - left, end, end - right];
    }

    private static Vector Rotate(Vector v, double radians)
    {
        double cos = Math.Cos(radians);
        double sin = Math.Sin(radians);
        return new Vector(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos);
    }
}
