namespace EkranKalemi;

/// <summary>
/// Kalem girdisinin gerçekte ne getirdiğini ölçer (yalnızca UI iş parçacığından kullanılır).
/// Canlı panel (Ctrl+Alt+D) bu değerleri gösterir; vuruş bitince özet günlüğe yazılır.
/// Hiçbir değer üretilmez: yalnızca WM_POINTER'dan okunanlar sayılır.
/// </summary>
internal static class PointerDiagnostics
{
    /// <summary>Panel açıkken true: havada gezinen kalemin değerleri de okunur.</summary>
    public static bool Enabled { get; set; }

    /// <summary>Araç "İmleç" ise çizim penceresi geçirgendir ve kalem mesajı almaz.</summary>
    public static bool ToolIsCursor { get; set; } = true;

    public static long PenMessages { get; private set; }
    public static long TouchMessages { get; private set; }
    public static long MouseEvents { get; private set; }

    public static PointerKind LastKind { get; private set; }
    public static string LastMessage { get; private set; } = "-";
    public static bool LastInContact { get; private set; }
    public static uint LastRawPressure { get; private set; }
    public static uint LastPenMask { get; private set; }
    public static bool LastMaskHasPressure { get; private set; }
    public static bool LastPressureUsable { get; private set; }
    public static bool ContactSeen { get; private set; }
    public static bool ContactPressureUsable { get; private set; }
    public static bool ContactMaskHasPressure { get; private set; }
    public static int LastHistoryBatch { get; private set; }
    public static double LastWidth { get; private set; }

    public static uint SessionMinRaw { get; private set; } = uint.MaxValue;
    public static uint SessionMaxRaw { get; private set; }

    public static int StrokeSamples { get; private set; }
    public static int StrokeUsable { get; private set; }
    public static uint StrokeMinRaw { get; private set; } = uint.MaxValue;
    public static uint StrokeMaxRaw { get; private set; }
    public static string LastStrokeSummary { get; private set; } = "-";

    public static void CountMouse() => MouseEvents++;

    public static void RecordMessage(PointerKind kind, string message, bool inContact, int batch)
    {
        if (kind == PointerKind.Pen)
            PenMessages++;
        else if (kind == PointerKind.Touch)
            TouchMessages++;

        LastKind = kind;
        LastMessage = message;
        LastInContact = inContact;
        LastHistoryBatch = batch;
    }

    public static void RecordSample(PointerSample sample, bool inContact)
    {
        if (!sample.IsPen)
            return;

        LastRawPressure = sample.RawPressure;
        LastPenMask = sample.PenMask;
        LastMaskHasPressure = sample.MaskHasPressure;
        LastPressureUsable = sample.Pressure.HasValue;

        if (!inContact)
            return;

        // Karar yalnızca temas hâlindeki örneklerden verilir (havada gezinirken basınç anlamsızdır).
        ContactSeen = true;
        ContactPressureUsable = sample.Pressure.HasValue;
        ContactMaskHasPressure = sample.MaskHasPressure;

        StrokeSamples++;
        if (sample.Pressure.HasValue)
        {
            StrokeUsable++;
            StrokeMinRaw = Math.Min(StrokeMinRaw, sample.RawPressure);
            StrokeMaxRaw = Math.Max(StrokeMaxRaw, sample.RawPressure);
            SessionMinRaw = Math.Min(SessionMinRaw, sample.RawPressure);
            SessionMaxRaw = Math.Max(SessionMaxRaw, sample.RawPressure);
        }
    }

    public static void RecordWidth(double width) => LastWidth = width;

    public static void BeginStroke()
    {
        StrokeSamples = 0;
        StrokeUsable = 0;
        StrokeMinRaw = uint.MaxValue;
        StrokeMaxRaw = 0;
    }

    /// <summary>Kalem vuruşu bitti: özet günlüğe yazılır.</summary>
    public static void EndStroke(double widthMin, double widthMax, bool variableWidth)
    {
        string pressure = StrokeUsable == 0
            ? "geçerli basınç örneği yok (sabit kalınlık)"
            : $"ham basınç {StrokeMinRaw}..{StrokeMaxRaw} / 1024";

        LastStrokeSummary =
            $"{StrokeSamples} örnek, {StrokeUsable} geçerli basınç; {pressure}; "
            + $"son maske=0x{LastPenMask:X}; kalınlık {widthMin:0.0}..{widthMax:0.0} px ({(variableWidth ? "değişken" : "sabit")})";
        AppLog.Info("Kalem vuruşu bitti: " + LastStrokeSummary);
    }
}
