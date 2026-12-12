using System.Diagnostics;
using System.IO;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace EkranKalemi;

/// <summary>
/// Odağı almayan performans paneli. Gecikme özeti ve canlı kaynak değerleri
/// panel görünürken yenilenir. Gecikme ölçümü panelden bağımsız çalışır.
/// </summary>
public partial class PerformanceWindow : Window
{
    private const double Gap = 8;
    private const string Unavailable = "—";
    private const int ChartIntervals = 200;
    private static readonly TimeSpan ChartInterval = TimeSpan.FromMilliseconds(50);

    private readonly MainWindow _overlay;
    private readonly Window _anchor;
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _resourceTimer;
    private readonly Process _process = Process.GetCurrentProcess();
    private (long Timestamp, TimeSpan CpuTime)? _previousCpuSample;
    private string? _lastExport;

    public PerformanceWindow(MainWindow overlay, Window anchor)
    {
        InitializeComponent();
        _overlay = overlay;
        _anchor = anchor;
        Owner = overlay;
        ClockText.Text = PerformanceMetrics.ClockDescription
                         + $"; zaman damgası maliyeti ≈ {PerformanceMetrics.TimestampOverheadNs:0} ns";

        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _timer.Tick += (_, _) => Refresh();
        _resourceTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _resourceTimer.Tick += (_, _) => RefreshResources();
        ProcessIdText.Text = _process.Id.ToString();
        IsVisibleChanged += (_, e) =>
        {
            if ((bool)e.NewValue)
            {
                Refresh();
                RefreshResources();
                _timer.Start();
                _resourceTimer.Start();
            }
            else
            {
                _timer.Stop();
                _resourceTimer.Stop();
                _previousCpuSample = null;
            }
        };
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        _resourceTimer.Stop();
        _process.Dispose();
        base.OnClosed(e);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        OverlayStyles.SetNoActivate(new WindowInteropHelper(this).Handle);
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        PlaceNextToAnchor();
    }

    internal void PlaceNextToAnchor()
    {
        if (ActualWidth <= 0)
            return;

        Rect area = SystemParameters.WorkArea;
        bool anchorOnRight = _anchor.Left + _anchor.ActualWidth / 2 >= area.Left + area.Width / 2;
        double left = anchorOnRight
            ? _anchor.Left - ActualWidth - Gap
            : _anchor.Left + _anchor.ActualWidth + Gap;
        Left = Math.Clamp(left, area.Left, Math.Max(area.Left, area.Right - ActualWidth));
        Top = Math.Clamp(_anchor.Top, area.Top, Math.Max(area.Top, area.Bottom - ActualHeight));
    }

    private void Refresh()
    {
        ShowStats(PerformanceMetrics.Stats(MetricKind.Activation), ActivationGrid, ActivationEmpty,
            ALast, AMean, AMin, AMax, AP95, ACount);
        ShowStats(PerformanceMetrics.Stats(MetricKind.InputRender), InputGrid, null,
            ILast, IMean, IMin, IMax, IP95, ICount);
        RefreshLatencyChart();
    }

    private void RefreshLatencyChart()
    {
        Span<double> peaks = stackalloc double[ChartIntervals];
        double? peak = PerformanceMetrics.FillRecentInputPeaks(Stopwatch.GetTimestamp(), ChartInterval, peaks);
        bool hasSamples = peak.HasValue;
        InputChartEmpty.Visibility = hasSamples ? Visibility.Collapsed : Visibility.Visible;
        if (peak is not double maximum)
        {
            InputChartLine.Data = null;
            InputChartScale.Text = Unavailable;
            return;
        }

        double scale = Math.Max(10, Math.Ceiling(maximum / 10) * 10);
        InputChartScale.Text = $"{scale:0} ms";
        double spacing = InputChartPlot.Width / peaks.Length;
        double height = InputChartPlot.Height;
        var geometry = new StreamGeometry();
        using (StreamGeometryContext context = geometry.Open())
        {
            bool previousHasSample = false;
            for (int i = 0; i < peaks.Length; i++)
            {
                if (double.IsNaN(peaks[i]))
                {
                    previousHasSample = false;
                    continue;
                }

                var point = new Point((i + 0.5) * spacing, height - peaks[i] / scale * height);
                if (previousHasSample)
                {
                    context.LineTo(point, true, false);
                }
                else
                {
                    context.BeginFigure(point, false, false);
                    // Tek başına kalan ölçümler de kısa bir işaret olarak görünür.
                    if (i == peaks.Length - 1 || double.IsNaN(peaks[i + 1]))
                        context.LineTo(new Point(point.X + spacing / 2, point.Y), true, false);
                }

                previousHasSample = true;
            }
        }
        geometry.Freeze();
        InputChartLine.Data = geometry;
    }

    private void RefreshResources()
    {
        try
        {
            _process.Refresh();
            double? cpu = SampleCpu();
            CpuText.Text = cpu is double percent ? $"{percent:0.0#} %" : Unavailable;
            MemoryText.Text = $"{_process.WorkingSet64 / (1024.0 * 1024):0.0} MiB";
            ThreadCountText.Text = _process.Threads.Count.ToString();
            var handle = _process.SafeHandle;
            GdiCountText.Text = NativeMethods.ReadGuiResourceCount(handle, NativeMethods.GrGdiObjects)?.ToString() ?? Unavailable;
            UserCountText.Text = NativeMethods.ReadGuiResourceCount(handle, NativeMethods.GrUserObjects)?.ToString() ?? Unavailable;
        }
        catch (Win32Exception)
        {
            _previousCpuSample = null;
            CpuText.Text = MemoryText.Text = ThreadCountText.Text = GdiCountText.Text = UserCountText.Text = Unavailable;
        }

        IntPtr hwnd = new WindowInteropHelper(_overlay).Handle;
        ExStyleSnapshot? styles = hwnd == IntPtr.Zero ? null : OverlayStyles.Read(hwnd);
        LayeredText.Text = FormatFlag(styles?.Layered);
        TopmostText.Text = FormatFlag(styles?.Topmost);
        ClickThroughText.Text = FormatFlag(styles?.ClickThrough);
    }

    private double? SampleCpu()
    {
        TimeSpan cpuTime = _process.TotalProcessorTime;
        long timestamp = Stopwatch.GetTimestamp();
        var previous = _previousCpuSample;
        _previousCpuSample = (timestamp, cpuTime);
        if (previous is not { } sample || timestamp <= sample.Timestamp || cpuTime < sample.CpuTime)
            return null;

        double elapsedSeconds = Stopwatch.GetElapsedTime(sample.Timestamp, timestamp).TotalSeconds;
        return 100 * (cpuTime - sample.CpuTime).TotalSeconds / (elapsedSeconds * Environment.ProcessorCount);
    }

    private static string FormatFlag(bool? flag) => flag switch
    {
        true => "Açık",
        false => "Kapalı",
        null => Unavailable
    };

    private static void ShowStats(
        MetricStats? stats,
        Grid grid,
        TextBlock? empty,
        TextBlock last,
        TextBlock mean,
        TextBlock min,
        TextBlock max,
        TextBlock p95,
        TextBlock count)
    {
        grid.Visibility = stats.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (empty != null)
            empty.Visibility = stats.HasValue ? Visibility.Collapsed : Visibility.Visible;
        if (stats is not MetricStats s)
            return;

        last.Text = Ms(s.Last);
        mean.Text = Ms(s.Mean);
        min.Text = Ms(s.Min);
        max.Text = Ms(s.Max);
        p95.Text = Ms(s.P95);
        count.Text = s.Window < s.Count ? $"{s.Count} (P95: son {s.Window})" : s.Count.ToString();
    }

    private static string Ms(double value) => $"{value:0.000} ms";

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        try
        {
            DragMove();
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Hide();

    private void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "EkranKalemi");
        string path = Path.Combine(folder, $"olcumler_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
        try
        {
            int rows = PerformanceMetrics.ExportCsv(path);
            _lastExport = path;
            OpenFolderButton.IsEnabled = true;
            SetStatus(rows == 0 ? $"Ölçüm yok; yalnızca başlık yazıldı: {path}" : $"{rows} satır kaydedildi: {path}");
        }
        catch (Exception ex)
        {
            AppLog.Error("CSV dışa aktarılamadı", ex);
            SetStatus("CSV kaydedilemedi: " + ex.Message);
        }
    }

    private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (_lastExport == null || !File.Exists(_lastExport))
            return;

        // Gezgin çizim katmanının altında açılır; imleç modunda katman tıklamaları geçirir.
        _overlay.SelectTool(InkTool.Cursor);
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_lastExport}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Error("Gezgin açılamadı", ex);
        }
    }

    private void ResetButton_Click(object sender, RoutedEventArgs e)
    {
        PerformanceMetrics.Reset();
        SetStatus("Ölçümler sıfırlandı.");
        Refresh();
    }

    private void SetStatus(string text)
    {
        StatusText.Text = text;
        StatusText.Visibility = Visibility.Visible;
    }
}
