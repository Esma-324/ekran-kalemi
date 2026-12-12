using System.Windows;
using System.Windows.Media;

namespace EkranKalemi;

/// <summary>
/// Nokta başına kalınlığı olan bir çizgiyi, yuvarlak uçlu dolu bir kontura çevirir.
/// Polyline değişken kalınlığı desteklemediği için basınçlı çizgiler bununla çizilir.
/// </summary>
internal static class StrokeGeometry
{
    private const double MinSegmentSquared = 0.25;
    private const double MinWidth = 0.8;

    public static Geometry Build(IReadOnlyList<Point> points, IReadOnlyList<double> widths)
    {
        var p = new List<Point>(points.Count);
        var w = new List<double>(points.Count);
        for (int i = 0; i < points.Count; i++)
        {
            double width = Math.Max(MinWidth, widths[i]);
            if (p.Count > 0 && (points[i] - p[^1]).LengthSquared < MinSegmentSquared)
            {
                w[^1] = width;
                continue;
            }

            p.Add(points[i]);
            w.Add(width);
        }

        if (p.Count == 0)
            return Geometry.Empty;

        if (p.Count == 1)
        {
            var dot = new EllipseGeometry(p[0], w[0] / 2, w[0] / 2);
            dot.Freeze();
            return dot;
        }

        int n = p.Count;
        var left = new Point[n];
        var right = new Point[n];
        for (int i = 0; i < n; i++)
        {
            Vector tangent = p[Math.Min(i + 1, n - 1)] - p[Math.Max(i - 1, 0)];
            if (tangent.LengthSquared < 1e-9)
                tangent = new Vector(1, 0);

            tangent.Normalize();
            var normal = new Vector(-tangent.Y, tangent.X);
            double half = w[i] / 2;
            left[i] = p[i] + normal * half;
            right[i] = p[i] - normal * half;
        }

        var geometry = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (StreamGeometryContext ctx = geometry.Open())
        {
            ctx.BeginFigure(left[0], isFilled: true, isClosed: true);
            ctx.PolyLineTo(left.Skip(1).ToList(), isStroked: false, isSmoothJoin: true);

            // Bitiş ucu: sol kenardan sağ kenara, çizginin önünden dönerek.
            double endHalf = w[n - 1] / 2;
            ctx.ArcTo(right[n - 1], new Size(endHalf, endHalf), 0, false, SweepDirection.Counterclockwise, false, true);

            for (int i = n - 2; i >= 0; i--)
                ctx.LineTo(right[i], isStroked: false, isSmoothJoin: true);

            // Başlangıç ucu: sağ kenardan sol kenara, çizginin arkasından dönerek.
            double startHalf = w[0] / 2;
            ctx.ArcTo(left[0], new Size(startHalf, startHalf), 0, false, SweepDirection.Counterclockwise, false, true);
        }

        geometry.Freeze();
        return geometry;
    }
}
