using System.Windows;

namespace EkranKalemi;

internal enum PenStyle
{
    Normal,
    Fountain,
    Pencil
}

internal static class PenStyles
{
    private static readonly Vector NibAxis = new(0.8, -0.6);

    public static string Name(PenStyle style) => style switch
    {
        PenStyle.Fountain => "Mürekkepli kalem",
        PenStyle.Pencil => "Kurşun kalem",
        _ => "Normal kalem"
    };

    public static double Thickness(PenStyle style, double thickness) => style switch
    {
        PenStyle.Fountain => thickness * 1.6,
        PenStyle.Pencil => Math.Max(0.8, thickness * 0.85),
        _ => thickness
    };

    public static double PressureFactor(PenStyle style, double pressure)
    {
        pressure = Math.Clamp(pressure, 0, 1);
        return style switch
        {
            PenStyle.Fountain => 0.6 + pressure,
            PenStyle.Pencil => 0.5 + 0.9 * pressure,
            _ => 0.25 + 1.5 * Math.Pow(pressure, 0.9)
        };
    }

    public static double[] FountainWidths(IReadOnlyList<Point> points, IReadOnlyList<double>? pressureWidths,
        double thickness)
    {
        var widths = new double[points.Count];
        for (int i = 0; i < widths.Length; i++)
        {
            Vector tangent = points[Math.Min(i + 1, points.Count - 1)] - points[Math.Max(0, i - 1)];
            double nibFactor = 1;
            if (tangent.LengthSquared > 0.25)
            {
                tangent.Normalize();
                var normal = new Vector(-tangent.Y, tangent.X);
                nibFactor = 0.38 + 0.62 * Math.Abs(Vector.Multiply(normal, NibAxis));
            }

            widths[i] = Math.Max(0.8, (pressureWidths?[i] ?? thickness) * nibFactor);
        }

        return widths;
    }
}
