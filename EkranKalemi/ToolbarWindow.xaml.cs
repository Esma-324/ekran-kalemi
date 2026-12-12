using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace EkranKalemi;

/// <summary>
/// Çizim katmanından ayrı, kendi penceresi olan araç çubuğu. Çizim katmanı
/// WS_EX_TRANSPARENT olduğunda da bu pencere tıklanabilir kalır. Küçültülünce
/// pencere de küçülür (yalnızca kalem simgesi), böylece alttaki uygulamayı örtmez.
/// </summary>
public partial class ToolbarWindow : Window
{
    private enum OptionsPanel { None, Pen, Eraser, Marks, Actions }

    private const double EdgeGap = 12;
    private const double SnapDistance = 60;
    private const double ClickSlop = 3;
    private const double ToolFlyoutGap = 6;

    private static readonly Brush DrawingBrush = new SolidColorBrush(Color.FromRgb(0x2F, 0x6F, 0xD6));

    private readonly MainWindow _overlay;
    private bool _refreshing;
    private bool _placed;
    private bool _collapsed;
    private OptionsPanel _panel;
    private OptionsPanel _flyoutPanel;
    private Color _paletteHue;

    public ToolbarWindow(MainWindow overlay)
    {
        InitializeComponent();
        _overlay = overlay;
        ToolFlyout.CustomPopupPlacementCallback = PositionToolFlyout;

        // Sahip pencerenin üstünde kalır; çizim katmanı etkinleşse de araç çubuğunu örtmez.
        Owner = overlay;
        _overlay.PenStateChanged += Refresh;
        Refresh();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        OverlayStyles.SetNoActivate(new WindowInteropHelper(this).Handle);
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        if (_placed)
            return;

        Rect area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - EdgeGap;
        Top = area.Top + (area.Height - ActualHeight) / 2;
        _placed = true;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (!_placed)
            return;

        // Seçenekler açıldığında veya araç çubuğu küçüldüğünde sağ kenarı koru.
        if (sizeInfo.WidthChanged && sizeInfo.PreviousSize.Width > 0)
        {
            Rect area = SystemParameters.WorkArea;
            if (Left + sizeInfo.PreviousSize.Width / 2 >= area.Left + area.Width / 2)
                Left += sizeInfo.PreviousSize.Width - sizeInfo.NewSize.Width;
        }

        KeepOnScreen(snap: false);
    }

    protected override void OnClosed(EventArgs e)
    {
        ToolFlyout.IsOpen = false;
        _overlay.PenStateChanged -= Refresh;
        base.OnClosed(e);
    }

    private void ToolFlyout_Opened(object sender, EventArgs e)
    {
        if (PresentationSource.FromVisual(ToolFlyout.Child) is HwndSource popup)
        {
            // Sahiplik, çizim penceresi etkinleştiğinde de menüyü onun üstünde tutar.
            NativeMethods.SetWindowOwner(popup.Handle, new WindowInteropHelper(this).Handle);
        }
    }

    private CustomPopupPlacement[] PositionToolFlyout(Size popupSize, Size targetSize, Point offset)
    {
        ToggleButton anchor = _flyoutPanel switch
        {
            OptionsPanel.Eraser => EraserButton,
            OptionsPanel.Marks => ShapesButton,
            _ => PenButton
        };
        double top = anchor.TranslatePoint(new Point(), FullPanel).Y - ToolFlyoutGap;
        var left = new CustomPopupPlacement(new Point(-popupSize.Width - ToolFlyoutGap, top), PopupPrimaryAxis.Vertical);
        var right = new CustomPopupPlacement(new Point(targetSize.Width + ToolFlyoutGap, top), PopupPrimaryAxis.Vertical);
        Rect area = SystemParameters.WorkArea;
        return Left + ActualWidth / 2 >= area.Left + area.Width / 2 ? [left, right] : [right, left];
    }

    private void Grip_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        DragWindow();
    }

    private void MiniPanel_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        double left = Left;
        double top = Top;
        if (!DragWindow())
            return;

        // Sürüklenmediyse tıklamadır: genişlet.
        if (Math.Abs(Left - left) < ClickSlop && Math.Abs(Top - top) < ClickSlop)
            SetCollapsed(false);
    }

    private bool DragWindow()
    {
        if (ToolFlyout.IsOpen)
        {
            _panel = OptionsPanel.None;
            Refresh();
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        KeepOnScreen(snap: true);
        return true;
    }

    private void SetCollapsed(bool collapsed)
    {
        if (_collapsed == collapsed)
            return;

        _collapsed = collapsed;
        if (collapsed)
            _panel = OptionsPanel.None;

        FullPanel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        MiniPanel.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        AppLog.Info(collapsed ? "Araç çubuğu küçültüldü." : "Araç çubuğu genişletildi.");
        Refresh();
    }

    private void KeepOnScreen(bool snap)
    {
        double left = Math.Clamp(
            Left,
            SystemParameters.VirtualScreenLeft,
            Math.Max(
                SystemParameters.VirtualScreenLeft,
                SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - ActualWidth));
        double top = Math.Clamp(
            Top,
            SystemParameters.VirtualScreenTop,
            Math.Max(
                SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - ActualHeight));

        if (snap)
        {
            Rect area = SystemParameters.WorkArea;
            if (left - area.Left < SnapDistance)
                left = area.Left + EdgeGap;
            else if (area.Right - (left + ActualWidth) < SnapDistance)
                left = area.Right - ActualWidth - EdgeGap;
        }

        Left = left;
        Top = top;
    }

    private void Refresh()
    {
        _refreshing = true;

        InkTool tool = _overlay.Tool;
        bool marks = InkTools.IsShape(tool);
        bool pen = IsPenTool(tool);
        if ((_panel == OptionsPanel.Pen && !pen) ||
            (_panel == OptionsPanel.Eraser && tool != InkTool.Eraser) ||
            (_panel == OptionsPanel.Marks && !marks))
            _panel = OptionsPanel.None;

        CursorButton.IsChecked = tool == InkTool.Cursor;
        PenButton.IsChecked = pen;
        bool showPen = _panel == OptionsPanel.Pen;
        bool showEraser = _panel == OptionsPanel.Eraser;
        bool showMarks = _panel == OptionsPanel.Marks;
        OptionsPanel flyoutPanel = showPen || showEraser || showMarks ? _panel : OptionsPanel.None;
        if (_flyoutPanel != flyoutPanel)
        {
            ToolFlyout.IsOpen = false;
            MoreColorsButton.IsChecked = false;
        }
        _flyoutPanel = flyoutPanel;
        PenStylesPanel.Visibility = showPen ? Visibility.Visible : Visibility.Collapsed;
        EraserOptionsPanel.Visibility = showEraser ? Visibility.Visible : Visibility.Collapsed;
        ActionsPanel.Visibility = _panel == OptionsPanel.Actions ? Visibility.Visible : Visibility.Collapsed;
        ActionsButton.IsChecked = _panel == OptionsPanel.Actions;
        string penName = tool is InkTool.Highlighter or InkTool.Laser
            ? InkTools.DisplayName(tool)
            : PenStyles.Name(_overlay.SelectedPenStyle);
        PenButton.ToolTip = $"Kalem türleri · {penName} (Ctrl+Alt+P)";
        foreach (ToggleButton option in PenStylesPanel.Children.OfType<ToggleButton>())
        {
            if (option.Tag is string tag)
                option.IsChecked = tool == InkTool.Pen && tag == _overlay.SelectedPenStyle.ToString();
        }
        HighlighterButton.IsChecked = tool == InkTool.Highlighter;
        bool laser = tool == InkTool.Laser;
        LaserButton.IsChecked = laser;
        EraserButton.IsChecked = tool == InkTool.Eraser;
        ShapesButton.IsChecked = marks;
        ShapePanel.Visibility = showMarks ? Visibility.Visible : Visibility.Collapsed;

        RectangleButton.IsChecked = tool == InkTool.Rectangle;
        EllipseButton.IsChecked = tool == InkTool.Ellipse;
        LineButton.IsChecked = tool == InkTool.Line;
        ArrowButton.IsChecked = tool == InkTool.Arrow;
        TriangleButton.IsChecked = tool == InkTool.Triangle;
        DoubleArrowButton.IsChecked = tool == InkTool.DoubleArrow;
        ShapesIcon.Data = (Geometry)FindResource(_overlay.LastShape + "Icon");
        ShapesButton.ToolTip = "İşaret araçları · Şekiller";
        bool showDrawingOptions = (showPen || showMarks) && !laser;
        DrawingOptionsPanel.Visibility = showDrawingOptions ? Visibility.Visible : Visibility.Collapsed;
        if (!showDrawingOptions)
            MoreColorsButton.IsChecked = false;

        Color color = _overlay.PenColor;
        foreach (ToggleButton button in ColorPanel.Children.OfType<ToggleButton>())
            button.IsChecked = button.Background is SolidColorBrush brush && brush.Color == color;
        bool showColorPicker = MoreColorsButton.IsChecked == true;
        ColorPickerPanel.Visibility = showColorPicker ? Visibility.Visible : Visibility.Collapsed;
        if (showColorPicker)
        {
            SelectedColorPreview.Background = new SolidColorBrush(color);
            SelectedColorText.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        }

        double thickness = _overlay.PenThickness;
        ThicknessSlider.Value = thickness;
        ThicknessText.Text = $"{thickness:0} px";
        EraserSizeSlider.Value = _overlay.EraserDiameter;
        EraserSizeText.Text = $"{_overlay.EraserDiameter:0} px";

        PerfButton.IsChecked = _overlay.PerformancePanelVisible;
        SavePngButton.IsEnabled = _overlay.CanExportPng;
        UndoButton.IsEnabled = _overlay.CanUndo;
        RedoButton.IsEnabled = _overlay.CanRedo;
        ClearButton.IsEnabled = _overlay.HasInk;

        // Küçültülmüşken de durum anlaşılsın: çizim açıkken mavi dolgu.
        bool drawing = tool != InkTool.Cursor;
        MiniPanel.Background = drawing ? DrawingBrush : (Brush)FindResource("PanelBrush");
        MiniPanel.ToolTip = drawing
            ? $"Araç çubuğunu aç · şu an: {InkTools.DisplayName(tool)}"
            : "Araç çubuğunu aç · şu an: imleç";

        _refreshing = false;
        ToolFlyout.IsOpen = _flyoutPanel != OptionsPanel.None;
    }

    private void CollapseButton_Click(object sender, RoutedEventArgs e) => SetCollapsed(true);

    private void SavePngButton_Click(object sender, RoutedEventArgs e) => _overlay.ExportPng(this);

    private void PerfButton_Click(object sender, RoutedEventArgs e)
    {
        _overlay.TogglePerformancePanel(this);
        Refresh();
    }

    private static bool IsPenTool(InkTool tool) => tool is InkTool.Pen or InkTool.Highlighter or InkTool.Laser;

    private void ToggleOptions(OptionsPanel panel, InkTool? tool = null)
    {
        _panel = _panel == panel ? OptionsPanel.None : panel;
        if (tool is InkTool selected && _overlay.Tool != selected)
            _overlay.SelectTool(selected);
        else
            Refresh();
    }

    private void CursorButton_Click(object sender, RoutedEventArgs e)
    {
        _panel = OptionsPanel.None;
        _overlay.SelectTool(InkTool.Cursor);
    }

    private void ActionsButton_Click(object sender, RoutedEventArgs e) => ToggleOptions(OptionsPanel.Actions);

    private void PenButton_Click(object sender, RoutedEventArgs e) =>
        ToggleOptions(OptionsPanel.Pen, IsPenTool(_overlay.Tool) ? null : InkTool.Pen);

    private void PenStyleButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { Tag: string tag } || !Enum.TryParse(tag, out PenStyle style))
            return;

        _overlay.SelectPenStyle(style);
    }

    private void HighlighterButton_Click(object sender, RoutedEventArgs e) => _overlay.SelectTool(InkTool.Highlighter);

    private void LaserButton_Click(object sender, RoutedEventArgs e) => _overlay.SelectTool(InkTool.Laser);

    private void EraserButton_Click(object sender, RoutedEventArgs e) => ToggleOptions(OptionsPanel.Eraser, InkTool.Eraser);

    private void ShapesButton_Click(object sender, RoutedEventArgs e) =>
        ToggleOptions(OptionsPanel.Marks, InkTools.IsShape(_overlay.Tool) ? null : _overlay.LastShape);

    private void RectangleButton_Click(object sender, RoutedEventArgs e) => _overlay.SelectTool(InkTool.Rectangle);

    private void EllipseButton_Click(object sender, RoutedEventArgs e) => _overlay.SelectTool(InkTool.Ellipse);

    private void LineButton_Click(object sender, RoutedEventArgs e) => _overlay.SelectTool(InkTool.Line);

    private void ArrowButton_Click(object sender, RoutedEventArgs e) => _overlay.SelectTool(InkTool.Arrow);

    private void TriangleButton_Click(object sender, RoutedEventArgs e) => _overlay.SelectTool(InkTool.Triangle);

    private void DoubleArrowButton_Click(object sender, RoutedEventArgs e) => _overlay.SelectTool(InkTool.DoubleArrow);

    private void ColorButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Control { Background: SolidColorBrush brush })
        {
            if (MoreColorsButton.IsChecked == true)
                SetPaletteFromColor(brush.Color);
            _overlay.SetPenColor(brush.Color);
        }
        Refresh();
    }

    private void MoreColorsButton_Click(object sender, RoutedEventArgs e)
    {
        if (MoreColorsButton.IsChecked == true)
            SetPaletteFromColor(_overlay.PenColor);
        Refresh();
    }

    private void SetPaletteFromColor(Color color)
    {
        double hue = System.Drawing.Color.FromArgb(color.R, color.G, color.B).GetHue() / 360.0;
        SetPaletteHue(hue);
    }

    private void HuePalette_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        SetPaletteHue(e.GetPosition(HuePalette).X / HuePalette.ActualWidth);
        _overlay.SetPenColor(_paletteHue);
        e.Handled = true;
    }

    private void SetPaletteHue(double hue)
    {
        var stops = ((LinearGradientBrush)HuePalette.Background).GradientStops;
        double position = Math.Clamp(hue, 0, 1) * (stops.Count - 1);
        int segment = Math.Min((int)position, stops.Count - 2);
        double fraction = position - segment;
        Color start = stops[segment].Color;
        Color end = stops[segment + 1].Color;
        byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * fraction);
        _paletteHue = Color.FromRgb(Mix(start.R, end.R), Mix(start.G, end.G), Mix(start.B, end.B));
        HueBackground.Background = new SolidColorBrush(_paletteHue);
    }

    private void ShadePalette_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Point point = e.GetPosition(ShadePalette);
        double saturation = Math.Clamp(point.X / ShadePalette.ActualWidth, 0, 1);
        double brightness = 1 - Math.Clamp(point.Y / ShadePalette.ActualHeight, 0, 1);
        byte Shade(byte channel) => (byte)Math.Round((255 + (channel - 255) * saturation) * brightness);
        _overlay.SetPenColor(Color.FromRgb(Shade(_paletteHue.R), Shade(_paletteHue.G), Shade(_paletteHue.B)));
        e.Handled = true;
    }

    private void ThicknessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_refreshing && IsInitialized)
            _overlay.SetPenThickness(e.NewValue);
    }

    private void EraserSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_refreshing && IsInitialized)
            _overlay.SetEraserDiameter(e.NewValue);
    }

    private void UndoButton_Click(object sender, RoutedEventArgs e) => _overlay.Undo();

    private void RedoButton_Click(object sender, RoutedEventArgs e) => _overlay.Redo();

    private void ClearButton_Click(object sender, RoutedEventArgs e) => _overlay.ClearInk();

    private void CloseButton_Click(object sender, RoutedEventArgs e) => _overlay.RequestExit();
}
