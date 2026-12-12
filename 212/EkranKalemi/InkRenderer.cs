using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace EkranKalemi;

/// <summary>
/// InkDocument içeriğini bir Canvas'taki öğelere eşler: sabit kalınlıklı çizgiler
/// Polyline, basınçlı çizgiler dolu Path olur. Değişmeyen çizgilerin öğeleri
/// yeniden oluşturulmaz.
/// </summary>
internal sealed class InkRenderer
{
    private readonly Panel _layer;
    private readonly Dictionary<InkStroke, Shape> _elements = [];
    private readonly Dictionary<Color, SolidColorBrush> _brushes = [];
    private readonly Dictionary<Color, DrawingBrush> _pencilBrushes = [];

    public InkRenderer(Panel layer)
    {
        _layer = layer;
    }

    public Brush BrushFor(Color color, PenStyle style = PenStyle.Normal)
    {
        if (style == PenStyle.Pencil)
        {
            if (!_pencilBrushes.TryGetValue(color, out DrawingBrush? grain))
            {
                grain = CreatePencilBrush(color);
                _pencilBrushes[color] = grain;
            }
            return grain;
        }

        if (!_brushes.TryGetValue(color, out SolidColorBrush? brush))
        {
            brush = new SolidColorBrush(color);
            brush.Freeze();
            _brushes[color] = brush;
        }

        return brush;
    }

    private static DrawingBrush CreatePencilBrush(Color color)
    {
        const int tileSize = 13;
        var tile = new Rect(0, 0, tileSize, tileSize);
        byte grey = (byte)((color.R * 3 + color.G * 6 + color.B) / 10);
        Color graphite = Color.FromArgb(172, (byte)((color.R + grey * 2) / 3),
            (byte)((color.G + grey * 2) / 3), (byte)((color.B + grey * 2) / 3));
        var texture = new DrawingGroup();
        using (DrawingContext context = texture.Open())
        {
            var baseColor = new SolidColorBrush(graphite);
            baseColor.Opacity = 0.55;
            context.DrawRectangle(baseColor, null, tile);

            var grains = new SolidColorBrush(graphite);
            var random = new Random(183);
            for (int i = 0; i < 57; i++)
            {
                double centerX = 0.5 + random.NextDouble() * (tileSize - 1);
                double centerY = 0.5 + random.NextDouble() * (tileSize - 1);
                double radius = 0.25 + random.NextDouble() * 0.25;
                context.DrawEllipse(grains, null, new Point(centerX, centerY), radius, radius);
            }
        }

        var brush = new DrawingBrush(texture)
        {
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = tile,
            TileMode = TileMode.Tile
        };
        brush.Freeze();
        return brush;
    }

    public void Sync(IReadOnlyList<InkStroke> strokes)
    {
        int index = 0;
        foreach (InkStroke stroke in strokes)
        {
            if (!_elements.TryGetValue(stroke, out Shape? element))
            {
                element = Create(stroke);
                _elements[stroke] = element;
            }

            if (index < _layer.Children.Count && ReferenceEquals(_layer.Children[index], element))
            {
                index++;
                continue;
            }

            if (element.Parent == _layer)
                _layer.Children.Remove(element);

            _layer.Children.Insert(index, element);
            index++;
        }

        if (_layer.Children.Count > index)
            _layer.Children.RemoveRange(index, _layer.Children.Count - index);

        if (_elements.Count > strokes.Count)
        {
            var alive = new HashSet<InkStroke>(strokes);
            foreach (InkStroke dead in _elements.Keys.Where(k => !alive.Contains(k)).ToList())
                _elements.Remove(dead);
        }
    }

    public static void ApplyPenStyle(Polyline line, Brush brush, double thickness)
    {
        line.Stroke = brush;
        line.StrokeThickness = thickness;
        line.StrokeLineJoin = PenLineJoin.Round;
        line.StrokeStartLineCap = PenLineCap.Round;
        line.StrokeEndLineCap = PenLineCap.Round;
    }

    private Shape Create(InkStroke stroke)
    {
        if (stroke.Widths != null)
        {
            return new Path
            {
                Data = StrokeGeometry.Build(stroke.Points, stroke.Widths),
                Fill = BrushFor(stroke.Color, stroke.Style)
            };
        }

        var points = new PointCollection(stroke.Points);
        points.Freeze();

        var line = new Polyline { Points = points };
        ApplyPenStyle(line, BrushFor(stroke.Color, stroke.Style), stroke.Thickness);
        return line;
    }
}
