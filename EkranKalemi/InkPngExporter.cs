using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace EkranKalemi;

internal static class InkPngExporter
{
    public static void Save(Canvas inkLayer, string path)
    {
        inkLayer.UpdateLayout();
        Rect bounds = VisualTreeHelper.GetDescendantBounds(inkLayer);
        if (bounds.IsEmpty)
            throw new InvalidOperationException("Kaydedilecek çizim bulunamadı.");

        const int margin = 2;
        bounds.Inflate(margin, margin);
        double left = Math.Floor(bounds.Left);
        double top = Math.Floor(bounds.Top);
        int width = (int)(Math.Ceiling(bounds.Right) - left);
        int height = (int)(Math.Ceiling(bounds.Bottom) - top);

        // Yalnızca çizim katmanını, kırpılmış sınırlarıyla saydam bir bitmap'e aktar.
        var target = new Rect(0, 0, width, height);
        var brush = new VisualBrush(inkLayer)
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(left, top, width, height),
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = target
        };
        var visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
            context.DrawRectangle(brush, null, target);

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        // Kodlama tamamlanana kadar hedef dosyaya dokunma.
        string tempPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write))
                encoder.Save(stream);

            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }
}
