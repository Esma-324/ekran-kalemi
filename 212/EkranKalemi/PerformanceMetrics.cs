using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace EkranKalemi;

internal enum MetricKind
{
    Activation,
    InputRender
}

/// <summary>P95 yalnızca bellekte tutulan son örneklerden hesaplanır (Window).</summary>
internal readonly record struct MetricStats(long Count, double Last, double Mean, double Min, double Max, double P95, int Window);

/// <summary>
/// Uygulama içi gecikme ölçümleri. Tüm zamanlar Stopwatch (QueryPerformanceCounter) ile alınır ve
/// Windows mesajının uygulamaya ulaştığı andan başlar; fiziksel tuş/kalem temasından ekrandaki
/// piksele kadar geçen uçtan uca süre DEĞİLDİR. Yalnızca arayüz iş parçacığından çağrılır.
/// </summary>
internal static class PerformanceMetrics
{
    public const string ActivationMethod =
        "Stopwatch/QPC: WM_HOTKEY (Ctrl+Alt+P) WndProc'a ulaştı -> Kalem seçildi, geçirgenlik kapandı ve Mouse.UpdateCursor tamamlandı; ekrana yansıma dahil değil";

    public const string InputRenderMethod =
        "Stopwatch/QPC: WM_POINTER WndProc'a ulaştı -> çizim verisi işlendi -> sonraki CompositionTarget.Rendering (uygulama içi girdi-render; ekrana çıkış dahil değil)";

    private const int MaxRetained = 20000;
    private const int LoggedStrokes = 5;

    private static readonly long BaseTimestamp = Stopwatch.GetTimestamp();
    private static readonly DateTime BaseTime = DateTime.Now;

    private static readonly Series ActivationSeries = new();
    private static readonly Series InputSeries = new();
    private static readonly List<long> PendingInput = new(64);
    private static bool _renderHooked;

    private static int _strokeNumber;
    private static int _strokeSamples;
    private static double _strokeSum;
    private static double _strokeMax;
    private static bool _strokeEndPending;

    /// <summary>EKRAN_KALEMI_OLCUM_ETIKETI ortam değişkeni; sentetik testleri CSV'de ayırt etmek için.</summary>
    public static string SessionLabel { get; } =
        Environment.GetEnvironmentVariable("EKRAN_KALEMI_OLCUM_ETIKETI") is { Length: > 0 } label
            ? label
            : "etiketsiz";

    public static double TimestampOverheadNs { get; private set; }

    public static string ClockDescription =>
        $"Stopwatch.IsHighResolution={Stopwatch.IsHighResolution}, Frequency={Stopwatch.Frequency:N0} Hz "
        + $"(1 tik = {1e9 / Stopwatch.Frequency:0.###} ns)";

    public static void Initialize()
    {
        const int calls = 2000;
        long sink = 0;
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < calls; i++)
            sink ^= Stopwatch.GetTimestamp();
        long end = Stopwatch.GetTimestamp();
        GC.KeepAlive(sink);
        TimestampOverheadNs = (end - start) * 1e9 / Stopwatch.Frequency / calls;

        AppLog.Info($"Performans ölçümü: {ClockDescription}; GetTimestamp çağrı maliyeti ≈ {TimestampOverheadNs:0.0} ns; oturum etiketi='{SessionLabel.ReplaceLineEndings(" ")}'.");
    }

    public static double ToMs(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    public static void RecordActivation(long start, long end)
    {
        double ms = ToMs(end - start);
        ActivationSeries.Add(end, ms);
        long n = ActivationSeries.Count;
        LogLater(
            $"Kalem aktivasyon gecikmesi #{n}: {ms:0.000} ms (WM_HOTKEY alındı -> Mouse.UpdateCursor tamamlandı)"
            + (n == 1 ? " [ilk ölçüm: JIT/soğuk başlangıç etkisi içerebilir]" : ""));
    }

    /// <summary>İşlenmiş bir WM_POINTER mesajının varış zamanı; sonraki karede ölçülür.</summary>
    public static void MarkInputPending(long arrival)
    {
        PendingInput.Add(arrival);
        if (_renderHooked)
            return;

        CompositionTarget.Rendering += OnRendering;
        _renderHooked = true;
    }

    public static void BeginStroke()
    {
        if (_strokeEndPending)
            CompleteStroke();

        _strokeNumber++;
        _strokeSamples = 0;
        _strokeSum = 0;
        _strokeMax = 0;
    }

    public static void EndStroke()
    {
        _strokeEndPending = true;
        if (PendingInput.Count == 0)
            CompleteStroke();
    }

    public static MetricStats? Stats(MetricKind kind) => SeriesFor(kind).Stats();

    /// <summary>Her zaman aralığındaki en yüksek girdi–render gecikmesini doldurur.</summary>
    public static double? FillRecentInputPeaks(long endTimestamp, TimeSpan interval, Span<double> peaks)
    {
        peaks.Fill(double.NaN);
        long intervalTicks = (long)(interval.TotalSeconds * Stopwatch.Frequency);
        long startTimestamp = endTimestamp - intervalTicks * peaks.Length;
        double? maximum = null;
        List<Sample> samples = InputSeries.Samples;
        for (int i = samples.Count - 1; i >= 0; i--)
        {
            Sample sample = samples[i];
            if (sample.Ticks < startTimestamp)
                break;

            int index = (int)((sample.Ticks - startTimestamp) / intervalTicks);
            index = Math.Min(index, peaks.Length - 1);
            if (double.IsNaN(peaks[index]) || sample.Ms > peaks[index])
                peaks[index] = sample.Ms;
            maximum = Math.Max(maximum ?? 0, sample.Ms);
        }

        return maximum;
    }

    public static void Reset()
    {
        PendingInput.Clear();
        ActivationSeries.Clear();
        InputSeries.Clear();
        AppLog.Info("Performans ölçümleri sıfırlandı.");
    }

    /// <summary>Bellekteki örnekleri zaman sırasıyla yazar; yazılan satır sayısını döndürür.</summary>
    public static int ExportCsv(string path)
    {
        var rows = new List<(long Ticks, string Kind, double Ms, string Method)>(
            ActivationSeries.Samples.Count + InputSeries.Samples.Count);
        foreach (Sample s in ActivationSeries.Samples)
            rows.Add((s.Ticks, "kalem_aktivasyon_gecikmesi", s.Ms, ActivationMethod));
        foreach (Sample s in InputSeries.Samples)
            rows.Add((s.Ticks, "uygulama_ici_girdi_render_gecikmesi", s.Ms, InputRenderMethod));
        rows.Sort((a, b) => a.Ticks.CompareTo(b.Ticks));

        CultureInfo culture = CultureInfo.CurrentCulture;
        var text = new StringBuilder(rows.Count * 220);
        text.AppendLine("olcum_turu;zaman_damgasi;sure_ms;olcum_yontemi;oturum_etiketi");
        foreach (var row in rows)
        {
            DateTime time = BaseTime.AddTicks((long)((row.Ticks - BaseTimestamp) * (double)TimeSpan.TicksPerSecond / Stopwatch.Frequency));
            text.Append(row.Kind).Append(';')
                .Append(time.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)).Append(';')
                .Append(row.Ms.ToString("0.0000", culture)).Append(';');
            AppendCsvField(text, row.Method).Append(';');
            AppendCsvField(text, SessionLabel).AppendLine();
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        AppLog.Info($"Performans ölçümleri CSV'ye aktarıldı: {rows.Count} satır -> {path}");
        return rows.Count;
    }

    private static StringBuilder AppendCsvField(StringBuilder row, string value) =>
        row.Append('"').Append(value.Replace("\"", "\"\"")).Append('"');

    private static void OnRendering(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering -= OnRendering;
        _renderHooked = false;

        foreach (long arrival in PendingInput)
        {
            double ms = ToMs(now - arrival);
            InputSeries.Add(now, ms);
            _strokeSamples++;
            _strokeSum += ms;
            _strokeMax = Math.Max(_strokeMax, ms);
        }

        PendingInput.Clear();
        if (_strokeEndPending)
            CompleteStroke();
    }

    private static void CompleteStroke()
    {
        _strokeEndPending = false;
        if (_strokeNumber > LoggedStrokes || _strokeSamples == 0)
            return;

        LogLater(
            $"Uygulama içi girdi-render gecikmesi, vuruş #{_strokeNumber}: {_strokeSamples} WM_POINTER örneği, "
            + $"ortalama {_strokeSum / _strokeSamples:0.000} ms, en yüksek {_strokeMax:0.000} ms"
            + (_strokeNumber == LoggedStrokes ? " (bundan sonraki vuruşlar günlüğe yazılmaz, panelde/CSV'de görülür)" : ""));
    }

    /// <summary>Günlük dosyaya yazma ölçülen aralığın dışında, boşta kalınca yapılır.</summary>
    private static void LogLater(string message)
    {
        Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Background, () => AppLog.Info(message));
    }

    private static Series SeriesFor(MetricKind kind) =>
        kind == MetricKind.Activation ? ActivationSeries : InputSeries;

    private readonly record struct Sample(long Ticks, double Ms);

    private sealed class Series
    {
        private double _sum;
        private double _min;
        private double _max;
        private double _last;

        public List<Sample> Samples { get; } = new(256);
        public long Count { get; private set; }

        public void Add(long ticks, double ms)
        {
            if (Samples.Count >= MaxRetained)
                Samples.RemoveRange(0, MaxRetained / 10);
            Samples.Add(new Sample(ticks, ms));

            _min = Count == 0 ? ms : Math.Min(_min, ms);
            _max = Count == 0 ? ms : Math.Max(_max, ms);
            _sum += ms;
            _last = ms;
            Count++;
        }

        public void Clear()
        {
            Samples.Clear();
            Count = 0;
            _sum = _min = _max = _last = 0;
        }

        public MetricStats? Stats()
        {
            if (Count == 0)
                return null;

            double[] sorted = new double[Samples.Count];
            for (int i = 0; i < sorted.Length; i++)
                sorted[i] = Samples[i].Ms;
            Array.Sort(sorted);
            int rank = (int)Math.Ceiling(0.95 * sorted.Length) - 1;
            double p95 = sorted[Math.Clamp(rank, 0, sorted.Length - 1)];

            return new MetricStats(Count, _last, _sum / Count, _min, _max, p95, sorted.Length);
        }
    }
}
