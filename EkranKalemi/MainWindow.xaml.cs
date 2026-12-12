using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.IO;
using Microsoft.Win32;

namespace EkranKalemi;

public partial class MainWindow : Window
{
    private enum GestureSource
    {
        None,
        Mouse,
        Pointer
    }

    // Kalem/dokunma sonrası WPF'nin ürettiği "terfi" fare olaylarını ayıklamak için süre (ms).
    private const long PromotedMouseWindowMs = 400;

    // Basınç → kalınlık: lineer olmayan eğri ve yumuşatma.
    private const double PressureSmoothing = 0.35;

    private readonly InkDocument _document = new();
    private readonly InkRenderer _renderer;
    private readonly LaserTrails _laser;

    private IntPtr _hwnd;
    private HwndSource? _source;
    private GlobalHotkeys? _hotkeys;
    private ToolbarWindow? _toolbar;
    private SnipGuard? _snipGuard;
    private bool _snipActive;
    private bool _savingPng;

    private InkTool _tool = InkTool.Cursor;
    private PenStyle _penStyle = PenStyle.Normal;
    private InkTool _lastShape = InkTool.Rectangle;
    // ToolbarWindow.xaml paletindeki kırmızıyla aynı olmalı; yoksa seçili renk işaretlenmez.
    private Color _color = Color.FromRgb(0xE5, 0x39, 0x35);
    private double _thickness = 4;
    private double _eraserDiameter = 24;

    private GestureSource _gestureSource;
    private uint _pointerId;
    private Point _gestureStart;
    private Point _gestureLast;
    private List<Point>? _penPoints;
    private List<double>? _penWidths;
    private double _smoothedPressure;
    private long _lastPointerTick = long.MinValue / 2;
    private bool _pressureLogged;
    private bool _noPressureLogged;
    private readonly HashSet<uint> _consumedPointers = [];
    private DiagnosticsWindow? _diagnostics;
    private PerformanceWindow? _performance;
    private int _inputDuringSnip;

    public MainWindow()
    {
        InitializeComponent();
        _renderer = new InkRenderer(InkLayer);
        _laser = new LaserTrails();
        LaserLayer.Children.Add(_laser);
        _laser.PresenceChanged += () => PenStateChanged?.Invoke();
        _document.Changed += OnDocumentChanged;
    }

    /// <summary>Araç, renk, kalınlık veya geri alma durumu değişti.</summary>
    internal event Action? PenStateChanged;

    internal InkTool Tool => _tool;
    internal PenStyle SelectedPenStyle => _penStyle;
    internal InkTool LastShape => _lastShape;
    internal Color PenColor => _color;
    internal double PenThickness => _thickness;
    internal double EraserDiameter => _eraserDiameter;
    internal bool CanUndo => _document.CanUndo;
    internal bool CanRedo => _document.CanRedo;
    internal bool HasInk => !_document.IsEmpty || _laser.HasInk;
    internal bool CanExportPng => !_document.IsEmpty;

    private bool GestureActive => _gestureSource != GestureSource.None;

    private double EraserRadius => _eraserDiameter / 2;

    private Color FreehandColor => _tool == InkTool.Highlighter
        ? Color.FromArgb(0x59, _color.R, _color.G, _color.B)
        : _color;

    private PenStyle FreehandStyle => _tool == InkTool.Pen ? _penStyle : PenStyle.Normal;

    private double FreehandThickness => _tool == InkTool.Highlighter
        ? Math.Max(10, _thickness * 3)
        : PenStyles.Thickness(FreehandStyle, _thickness);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        CoverAllScreens();

        _hwnd = new WindowInteropHelper(this).Handle;
        if (_hwnd == IntPtr.Zero)
        {
            AppLog.Error("Pencere tutamacı alınamadı; uygulama kapanıyor.");
            MessageBox.Show(
                "Pencere tutamacı alınamadı. Uygulama kapanacak.",
                "Ekran Kalemi",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Close();
            return;
        }

        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);

        ExStyleSnapshot styles = OverlayStyles.EnsureTopmost(_hwnd, this);
        AppLog.Info($"Başlangıç: WS_EX_LAYERED={styles.Layered}, WS_EX_TOPMOST={styles.Topmost}");

        _hotkeys = new GlobalHotkeys(_hwnd);
        _hotkeys.RegisterAll();
        foreach (string error in _hotkeys.Errors)
            AppLog.Error("Kısayol: " + error);
        if (!_hotkeys.AllRegistered)
            Dispatcher.BeginInvoke(ShowHotkeyErrors);

        // Tanı için: EKRAN_KALEMI_SNIPGUARD=0 ortam değişkeni alıntı korumasını devre dışı bırakır.
        if (Environment.GetEnvironmentVariable("EKRAN_KALEMI_SNIPGUARD") == "0")
        {
            AppLog.Warn("SnipGuard devre dışı (EKRAN_KALEMI_SNIPGUARD=0): alıntı sırasında çizim penceresi geçirgen yapılmayacak.");
        }
        else
        {
            _snipGuard = new SnipGuard();
            _snipGuard.ActiveChanged += active => Dispatcher.BeginInvoke(() => OnSnipActiveChanged(active));
        }

        SelectTool(InkTool.Cursor);
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        CoverAllScreens();

        // Owner atanabilmesi için bu pencerenin gösterilmiş olması gerekir.
        if (_toolbar == null)
        {
            _toolbar = new ToolbarWindow(this);
            _toolbar.Show();
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _laser.Clear();
        _snipGuard?.Dispose();
        _snipGuard = null;
        _diagnostics?.Close();
        _diagnostics = null;
        _performance?.Close();
        _performance = null;
        _source?.RemoveHook(WndProc);
        _hotkeys?.Dispose();
        _hotkeys = null;
        AppLog.Info("Uygulama kapanıyor.");
        base.OnClosing(e);
    }

    internal void SelectTool(InkTool tool)
    {
        FinishGesture();

        _tool = tool;
        PointerDiagnostics.ToolIsCursor = tool == InkTool.Cursor;
        if (InkTools.IsShape(tool))
            _lastShape = tool;

        ApplyOverlayInput();
        Cursor = tool switch
        {
            InkTool.Cursor => Cursors.Arrow,
            InkTool.Pen => Cursors.Pen,
            InkTool.Eraser => Cursors.None,
            _ => Cursors.Cross
        };
        EraserCursor.Visibility = Visibility.Collapsed;

        LogStyles($"Araç: {InkTools.DisplayName(tool)}");
        PenStateChanged?.Invoke();
    }

    internal void SetPenColor(Color color)
    {
        if (_tool == InkTool.Highlighter && color != _color)
            FinishGesture();
        _color = color;
        if (_tool is InkTool.Cursor or InkTool.Eraser)
            SelectTool(InkTool.Pen);
        else
            PenStateChanged?.Invoke();
    }

    internal void SelectPenStyle(PenStyle style)
    {
        FinishGesture();
        _penStyle = style;
        SelectTool(InkTool.Pen);
    }

    internal void SetPenThickness(double thickness)
    {
        thickness = Math.Clamp(Math.Round(thickness), 1, 24);
        if (thickness == _thickness)
            return;

        if (_tool == InkTool.Highlighter)
            FinishGesture();
        _thickness = thickness;
        PenStateChanged?.Invoke();
    }

    internal void SetEraserDiameter(double diameter)
    {
        diameter = Math.Clamp(Math.Round(diameter), 16, 120);
        if (_eraserDiameter == diameter)
            return;

        _eraserDiameter = diameter;
        PenStateChanged?.Invoke();
    }

    internal void Undo()
    {
        FinishGesture();
        _document.Undo();
    }

    internal void Redo()
    {
        FinishGesture();
        _document.Redo();
    }

    internal void ClearInk()
    {
        FinishGesture();
        _laser.Clear();
        _document.Clear();
    }

    internal void ExportPng(Window owner)
    {
        if (!CanExportPng || _savingPng)
            return;

        FinishGesture();
        _savingPng = true;
        ApplyOverlayInput();
        try
        {
            var dialog = new SaveFileDialog
            {
                Title = "Çizimleri PNG olarak kaydet",
                Filter = "PNG görüntüsü (*.png)|*.png",
                DefaultExt = ".png",
                FileName = "EkranKalemi",
                OverwritePrompt = true
            };
            if (dialog.ShowDialog(owner) != true)
                return;

            if (!string.Equals(Path.GetExtension(dialog.FileName), ".png", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Dosya adının uzantısı .png olmalı.");

            InkPngExporter.Save(InkLayer, dialog.FileName);
        }
        catch (Exception ex)
        {
            AppLog.Error("Çizimler PNG olarak kaydedilemedi.", ex);
            MessageBox.Show(owner, $"Çizimler PNG olarak kaydedilemedi.\n{ex.Message}",
                "Ekran Kalemi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _savingPng = false;
            ApplyOverlayInput();
        }
    }

    internal void RequestExit()
    {
        FinishGesture();
        Dispatcher.BeginInvoke(Close);
    }

    private void OnDocumentChanged()
    {
        _renderer.Sync(_document.Strokes);
        PenStateChanged?.Invoke();
    }

    private void CoverAllScreens()
    {
        WindowState = WindowState.Normal;
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case NativeMethods.WmHotkey:
                HandleHotkey(wParam.ToInt32(), Stopwatch.GetTimestamp());
                handled = true;
                break;
            case NativeMethods.WmPointerDown:
            case NativeMethods.WmPointerUpdate:
            case NativeMethods.WmPointerUp:
            case NativeMethods.WmPointerCaptureChanged:
                handled = HandlePointer(msg, wParam, Stopwatch.GetTimestamp());
                break;
        }

        return IntPtr.Zero;
    }

    private void HandleHotkey(int id, long arrival)
    {
        if (_savingPng)
            return;

        switch (id)
        {
            case GlobalHotkeys.IdPen:
                if (_tool != InkTool.Pen)
                {
                    SelectTool(InkTool.Pen);
                    if (!_snipActive && !OverlayStyles.Read(_hwnd).ClickThrough)
                    {
                        Mouse.UpdateCursor();
                        PerformanceMetrics.RecordActivation(arrival, Stopwatch.GetTimestamp());
                    }
                }

                break;
            case GlobalHotkeys.IdClickThrough:
                SelectTool(InkTool.Cursor);
                break;
            case GlobalHotkeys.IdClear:
                ClearInk();
                break;
            case GlobalHotkeys.IdExit:
                RequestExit();
                break;
            case GlobalHotkeys.IdDiagnostics:
                ToggleDiagnostics();
                break;
        }
    }

    internal bool PerformancePanelVisible => _performance?.IsVisible == true;

    /// <summary>Araç çubuğundaki performans düğmesi: paneli aç/kapat.</summary>
    internal void TogglePerformancePanel(Window anchor)
    {
        if (_performance == null)
        {
            _performance = new PerformanceWindow(this, anchor);
            _performance.IsVisibleChanged += (_, e) =>
            {
                AppLog.Info((bool)e.NewValue ? "Performans paneli açıldı." : "Performans paneli kapatıldı.");
                PenStateChanged?.Invoke();
            };
            _performance.Show();
            return;
        }

        if (_performance.IsVisible)
        {
            _performance.Hide();
        }
        else
        {
            _performance.Show();
            _performance.PlaceNextToAnchor();
        }
    }

    /// <summary>Geçici kalem tanılama panelini aç/kapat (Ctrl+Alt+D).</summary>
    internal void ToggleDiagnostics()
    {
        if (_diagnostics == null)
        {
            _diagnostics = new DiagnosticsWindow { Owner = this };
            _diagnostics.Show();
            AppLog.Info("Kalem tanılama paneli açıldı.");
            return;
        }

        if (_diagnostics.IsVisible)
        {
            _diagnostics.Hide();
            AppLog.Info("Kalem tanılama paneli kapatıldı.");
        }
        else
        {
            _diagnostics.Show();
            AppLog.Info("Kalem tanılama paneli açıldı.");
        }
    }

    /// <summary>
    /// WM_POINTER yolu: kalem ve dokunma burada işlenir, fare WPF'nin kendi
    /// yolunda kalır. true dönerse mesaj tüketilmiştir (eski fare mesajına çevrilmez).
    /// </summary>
    private bool HandlePointer(int msg, IntPtr wParam, long arrival)
    {
        uint id = PointerInput.IdOf(wParam);
        PointerKind kind = PointerInput.KindOf(id);
        if (kind == PointerKind.Other)
            return false;

        _lastPointerTick = Environment.TickCount64;
        if (_snipActive)
            _inputDuringSnip++;

        bool inContact = PointerInput.IsInContact(wParam);
        PointerDiagnostics.RecordMessage(kind, MessageName(msg), inContact, 0);

        if (_tool == InkTool.Cursor || _snipActive)
            return false;

        switch (msg)
        {
            case NativeMethods.WmPointerDown:
                if (!GestureActive)
                {
                    List<PointerSample> down = PointerInput.Read(id, kind);
                    if (down.Count > 0)
                    {
                        _pointerId = id;
                        PointerDiagnostics.BeginStroke();
                        foreach (PointerSample s in down)
                            PointerDiagnostics.RecordSample(s, true);

                        AppLog.Info(down[^1].Pressure is double p
                            ? $"WM_POINTER {kind} vuruşu başladı; ilk basınç={p:0.00} (ham {down[^1].RawPressure}), penMask=0x{down[^1].PenMask:X}"
                            : $"WM_POINTER {kind} vuruşu başladı; geçerli basınç verisi yok (penMask=0x{down[^1].PenMask:X}, ham={down[^1].RawPressure})");
                        PerformanceMetrics.BeginStroke();
                        BeginGesture(ToDip(down[^1]), down[^1].Pressure, GestureSource.Pointer, kind);
                        _consumedPointers.Add(id);
                        PerformanceMetrics.MarkInputPending(arrival);
                        return true;
                    }
                }
                else
                {
                    // Başka bir vuruş sürerken gelen ikinci temas (avuç vb.): yok say ama tüket.
                    _consumedPointers.Add(id);
                    return true;
                }

                // Örnek okunamadıysa mesajı tüketme: sistem fare olayına çevirsin, çizim kaybolmasın.
                return false;

            case NativeMethods.WmPointerUpdate:
                if (GestureActive && _gestureSource == GestureSource.Pointer && id == _pointerId)
                {
                    List<PointerSample> batch = PointerInput.Read(id, kind);
                    PointerDiagnostics.RecordMessage(kind, MessageName(msg), inContact, batch.Count);
                    foreach (PointerSample sample in batch)
                    {
                        PointerDiagnostics.RecordSample(sample, true);
                        ContinueGesture(ToDip(sample), sample.Pressure);
                    }

                    PerformanceMetrics.MarkInputPending(arrival);
                    return true;
                }

                if (!inContact && (_tool == InkTool.Eraser || PointerDiagnostics.Enabled))
                {
                    List<PointerSample> hover = PointerInput.Read(id, kind);
                    if (hover.Count > 0)
                    {
                        PointerDiagnostics.RecordSample(hover[^1], false);
                        if (_tool == InkTool.Eraser)
                            MoveEraserCursor(ToDip(hover[^1]));
                    }
                }

                // Tüketilmiş bir temasın hareketi tüketilir; havada gezinme sisteme bırakılır.
                return inContact && _consumedPointers.Contains(id);

            case NativeMethods.WmPointerUp:
                if (GestureActive && _gestureSource == GestureSource.Pointer && id == _pointerId)
                {
                    foreach (PointerSample sample in PointerInput.Read(id, kind))
                    {
                        PointerDiagnostics.RecordSample(sample, true);
                        ContinueGesture(ToDip(sample), sample.Pressure);
                    }

                    PerformanceMetrics.MarkInputPending(arrival);
                    FinishGesture();
                }

                return _consumedPointers.Remove(id);

            case NativeMethods.WmPointerCaptureChanged:
                if (GestureActive && _gestureSource == GestureSource.Pointer && id == _pointerId)
                    FinishGesture();

                return false;
        }

        return false;
    }

    private static string MessageName(int msg) => msg switch
    {
        NativeMethods.WmPointerDown => "WM_POINTERDOWN",
        NativeMethods.WmPointerUpdate => "WM_POINTERUPDATE",
        NativeMethods.WmPointerUp => "WM_POINTERUP",
        NativeMethods.WmPointerCaptureChanged => "WM_POINTERCAPTURECHANGED",
        _ => $"0x{msg:X}"
    };

    private Point ToDip(PointerSample sample)
    {
        return DrawCanvas.PointFromScreen(new Point(sample.X, sample.Y));
    }

    /// <summary>Kalem/dokunmadan terfi eden fare olayı mı? Aynı girdi iki kez çizilmesin.</summary>
    private bool IsPromotedFromPointer(MouseEventArgs e)
    {
        return e.StylusDevice != null
               && Environment.TickCount64 - _lastPointerTick < PromotedMouseWindowMs;
    }

    private void ApplyOverlayInput()
    {
        if (_hwnd == IntPtr.Zero)
            return;

        // Ekran alıntısı ve kaydetme iletişim kutusu girdiyi alır.
        bool passThrough = _tool == InkTool.Cursor || _snipActive || _savingPng;
        if (!OverlayStyles.SetClickThrough(_hwnd, passThrough))
        {
            AppLog.Warn(passThrough
                ? "WS_EX_TRANSPARENT açılamadı."
                : "WS_EX_TRANSPARENT kapatılamadı.");
        }
    }

    private void OnSnipActiveChanged(bool active)
    {
        _snipActive = active;
        if (active)
        {
            _inputDuringSnip = 0;
            AppLog.Info("Ekran alıntısı katmanı açıldı: çizim penceresi geçici olarak geçirgen yapıldı (araç çubuğu yerinde kalır).");
        }
        else
        {
            AppLog.Info($"Ekran alıntısı katmanı kapandı: önceki durum geri yüklendi. Alıntı sırasında çizim penceresine ulaşan girdi sayısı={_inputDuringSnip} (0 beklenir).");
        }

        FinishGesture();
        EraserCursor.Visibility = Visibility.Collapsed;
        ApplyOverlayInput();
        LogStyles(active ? "Alıntı başladı" : "Alıntı bitti");
        if (active)
            LogSnipWindowOrder();
    }

    /// <summary>Alıntı katmanı ile çizim penceresinin z-sırasını ve ön plan penceresini günlüğe yazar.</summary>
    private void LogSnipWindowOrder()
    {
        IntPtr snip = _snipGuard?.OverlayHandle ?? IntPtr.Zero;
        bool snipAbove = false;
        if (snip != IntPtr.Zero)
        {
            for (IntPtr h = NativeMethods.GetWindow(_hwnd, NativeMethods.GwHwndPrev);
                 h != IntPtr.Zero;
                 h = NativeMethods.GetWindow(h, NativeMethods.GwHwndPrev))
            {
                if (h == snip)
                {
                    snipAbove = true;
                    break;
                }
            }
        }

        IntPtr fg = NativeMethods.GetForegroundWindow();
        AppLog.Info(
            $"Alıntı z-sırası: alıntı katmanı çizim penceremizin {(snipAbove ? "ÜSTÜNDE" : "ALTINDA/belirsiz")}; "
            + $"ön plan pencere sınıfı='{NativeMethods.GetWindowClass(fg)}'.");
    }

    private void DrawCanvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        PointerDiagnostics.CountMouse();
        if (_snipActive)
            _inputDuringSnip++;

        if (_tool == InkTool.Cursor || _snipActive)
            return;

        if (IsPromotedFromPointer(e))
        {
            e.Handled = true;
            return;
        }

        BeginGesture(e.GetPosition(DrawCanvas), null, GestureSource.Mouse, PointerKind.Other);
        e.Handled = true;
    }

    private void DrawCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (_snipActive)
            _inputDuringSnip++;

        if (IsPromotedFromPointer(e))
            return;

        Point point = e.GetPosition(DrawCanvas);
        if (_tool == InkTool.Eraser && !_snipActive)
            MoveEraserCursor(point);

        if (_gestureSource != GestureSource.Mouse || e.LeftButton != MouseButtonState.Pressed)
            return;

        ContinueGesture(point, null);
        e.Handled = true;
    }

    private void DrawCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_gestureSource != GestureSource.Mouse)
            return;

        _gestureLast = e.GetPosition(DrawCanvas);
        FinishGesture();
        e.Handled = true;
    }

    private void DrawCanvas_MouseLeave(object sender, MouseEventArgs e)
    {
        if (!GestureActive)
            EraserCursor.Visibility = Visibility.Collapsed;
    }

    private void DrawCanvas_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_gestureSource == GestureSource.Mouse)
            FinishGesture();
    }

    private void BeginGesture(Point point, double? pressure, GestureSource source, PointerKind kind)
    {
        _gestureSource = source;
        _gestureStart = point;
        _gestureLast = point;

        switch (_tool)
        {
            case InkTool.Pen or InkTool.Highlighter:
                _penPoints = [point];
                _penWidths = null;
                if (_tool == InkTool.Pen && pressure.HasValue)
                {
                    _smoothedPressure = pressure.Value;
                    _penWidths = [WidthFor(_smoothedPressure)];
                    if (!_pressureLogged)
                    {
                        _pressureLogged = true;
                        AppLog.Info("Kalem basıncı algılandı (WM_POINTER / GetPointerPenInfo); kalınlık basınca bağlı.");
                    }
                }
                else if (_tool == InkTool.Pen && kind == PointerKind.Pen && !_noPressureLogged)
                {
                    _noPressureLogged = true;
                    AppLog.Info("Kalem basınç bildirmiyor; sabit kalınlık kullanılıyor.");
                }

                UpdatePenPreview();
                break;
            case InkTool.Laser:
                _laser.Begin(point);
                Cursor = Cursors.None;
                break;
            case InkTool.Eraser:
                _document.BeginErase();
                _document.EraseAlong(point, point, EraserRadius);
                MoveEraserCursor(point);
                break;
            default:
                ShowLinePreview(ShapeBuilder.Build(_tool, point, point, _thickness), _color, _thickness);
                break;
        }

        if (source == GestureSource.Mouse)
            DrawCanvas.CaptureMouse();
    }

    private void ContinueGesture(Point point, double? pressure)
    {
        if (!GestureActive)
            return;

        switch (_tool)
        {
            case InkTool.Pen or InkTool.Highlighter:
                if ((point - _gestureLast).LengthSquared < 0.64)
                    return;

                _penPoints?.Add(point);
                if (_tool == InkTool.Pen && _penWidths == null && pressure.HasValue && _penPoints != null)
                {
                    // Vuruşun ilk örneklerinde basınç gelmemişti, şimdi gerçek veri var:
                    // önceki noktalar bu ilk gerçek değerle işaretlenir.
                    _smoothedPressure = pressure.Value;
                    _penWidths = Enumerable.Repeat(WidthFor(pressure.Value), _penPoints.Count - 1).ToList();
                    if (!_pressureLogged)
                    {
                        _pressureLogged = true;
                        AppLog.Info("Kalem basıncı algılandı (WM_POINTER / GetPointerPenInfo); kalınlık basınca bağlı.");
                    }
                }

                if (_penWidths != null)
                {
                    // Bu örnekte basınç gelmediyse bir öncekini koru; yoksa uydurma.
                    double sample = pressure ?? _smoothedPressure;
                    _smoothedPressure += (sample - _smoothedPressure) * PressureSmoothing;
                    _penWidths.Add(WidthFor(_smoothedPressure));
                }

                if (_penWidths != null || FreehandStyle == PenStyle.Fountain)
                    UpdatePenPreview();
                else
                    PreviewLine.Points.Add(point);

                break;
            case InkTool.Laser:
                if ((point - _gestureLast).LengthSquared < 0.64)
                    return;
                _laser.Extend(point);
                break;
            case InkTool.Eraser:
                _document.EraseAlong(_gestureLast, point, EraserRadius);
                MoveEraserCursor(point);
                break;
            default:
                ShowLinePreview(ShapeBuilder.Build(_tool, _gestureStart, point, _thickness), _color, _thickness);
                break;
        }

        _gestureLast = point;
    }

    /// <summary>Süren çizim veya silme hareketini tamamlar.</summary>
    private void FinishGesture()
    {
        if (!GestureActive)
            return;

        GestureSource finishedSource = _gestureSource;
        _gestureSource = GestureSource.None;
        switch (_tool)
        {
            case (InkTool.Pen or InkTool.Highlighter) when _penPoints != null:
                if (_penPoints.Count == 1)
                {
                    _penPoints.Add(_penPoints[0] + new Vector(0.01, 0));
                    if (_penWidths != null)
                        _penWidths.Add(_penWidths[0]);
                }

                double[]? widths = RenderedPenWidths(_penPoints)?.ToArray();
                if (finishedSource == GestureSource.Pointer && PointerDiagnostics.StrokeSamples > 0)
                {
                    PointerDiagnostics.EndStroke(
                        widths is { Length: > 0 } ? widths.Min() : FreehandThickness,
                        widths is { Length: > 0 } ? widths.Max() : FreehandThickness,
                        _penWidths != null);
                }
                else if (finishedSource == GestureSource.Mouse)
                {
                    AppLog.Info("Fare vuruşu bitti (WM_POINTER yolu kullanılmadı; basınç yok, sabit kalınlık).");
                }

                _document.Add(new InkStroke(_penPoints.ToArray(), FreehandColor, FreehandThickness, widths, FreehandStyle));
                break;
            case InkTool.Laser:
                _laser.Finish();
                Cursor = Cursors.Cross;
                break;
            case InkTool.Eraser:
                _document.EndErase();
                break;
            case var shape when InkTools.IsShape(shape):
                if ((_gestureLast - _gestureStart).Length >= 2)
                {
                    Point[] points = ShapeBuilder.Build(shape, _gestureStart, _gestureLast, _thickness);
                    _document.Add(new InkStroke(points, _color, _thickness));
                }

                break;
        }

        if (finishedSource == GestureSource.Pointer)
            PerformanceMetrics.EndStroke();

        _penPoints = null;
        _penWidths = null;
        PreviewLine.Points = [];
        PreviewPath.Data = null;
        if (DrawCanvas.IsMouseCaptured)
            DrawCanvas.ReleaseMouseCapture();
    }

    /// <summary>
    /// Gerçek basıncı seçili kalemin kalınlık eğrisine uygular.
    /// </summary>
    private double WidthFor(double pressure)
    {
        double width = Math.Max(0.8, FreehandThickness * PenStyles.PressureFactor(FreehandStyle, pressure));
        PointerDiagnostics.RecordWidth(width);
        return width;
    }

    private void UpdatePenPreview()
    {
        if (_penPoints == null)
            return;

        if (RenderedPenWidths(_penPoints) is { } widths)
        {
            PreviewLine.Points = [];
            PreviewPath.Fill = _renderer.BrushFor(FreehandColor, FreehandStyle);
            PreviewPath.Data = StrokeGeometry.Build(_penPoints, widths);
        }
        else
        {
            ShowLinePreview(_penPoints.ToArray(), FreehandColor, FreehandThickness, FreehandStyle);
        }
    }

    private IReadOnlyList<double>? RenderedPenWidths(IReadOnlyList<Point> points) =>
        FreehandStyle == PenStyle.Fountain ? PenStyles.FountainWidths(points, _penWidths, FreehandThickness) : _penWidths;

    private void ShowLinePreview(Point[] points, Color color, double thickness, PenStyle style = PenStyle.Normal)
    {
        PreviewPath.Data = null;
        InkRenderer.ApplyPenStyle(PreviewLine, _renderer.BrushFor(color, style), thickness);
        PreviewLine.Points = new PointCollection(points);
    }

    private void MoveEraserCursor(Point point)
    {
        double size = EraserRadius * 2;
        EraserCursor.Width = size;
        EraserCursor.Height = size;
        Canvas.SetLeft(EraserCursor, point.X - size / 2);
        Canvas.SetTop(EraserCursor, point.Y - size / 2);
        EraserCursor.Visibility = Visibility.Visible;
    }

    private void ShowHotkeyErrors()
    {
        if (_hotkeys == null || _hotkeys.AllRegistered)
            return;

        MessageBox.Show(
            this,
            string.Join(Environment.NewLine, _hotkeys.Errors)
            + Environment.NewLine
            + Environment.NewLine
            + "Araç çubuğundaki düğmeler kısayolsuz da çalışır.",
            "Kısayol kaydı başarısız",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }

    private void LogStyles(string reason)
    {
        if (_hwnd == IntPtr.Zero)
            return;

        ExStyleSnapshot style = OverlayStyles.Read(_hwnd);
        AppLog.Info(
            $"{reason} | WS_EX_LAYERED={style.Layered}, WS_EX_TOPMOST={style.Topmost}, "
            + $"WS_EX_TRANSPARENT={style.ClickThrough}");
    }
}
