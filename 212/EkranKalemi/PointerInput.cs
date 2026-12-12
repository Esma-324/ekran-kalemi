namespace EkranKalemi;

internal enum PointerKind
{
    /// <summary>Fare veya tanınmayan aygıt: WPF'nin normal fare yolu kullanılır.</summary>
    Other,
    Pen,
    Touch
}

/// <summary>
/// Ekran pikseli cinsinden konum. Pressure yalnızca aygıt basıncı gerçekten
/// bildiriyorsa doludur (0..1); aksi hâlde null kalır, uydurulmaz.
/// </summary>
internal readonly record struct PointerSample(
    double X,
    double Y,
    double? Pressure,
    uint RawPressure = 0,
    uint PenMask = 0,
    bool IsPen = false)
{
    /// <summary>Aygıt PEN_MASK_PRESSURE bildirdi mi? (Değer 0 olsa bile.)</summary>
    public bool MaskHasPressure => (PenMask & NativeMethods.PenMaskPressure) != 0;
}

/// <summary>WM_POINTER mesajlarından kalem/dokunma verisini okur.</summary>
internal static class PointerInput
{
    private const int MaxHistory = 64;

    public static uint IdOf(IntPtr wParam) => (uint)(wParam.ToInt64() & 0xFFFF);

    public static bool IsInContact(IntPtr wParam) =>
        (((ulong)wParam.ToInt64() >> 16) & NativeMethods.PointerFlagInContact) != 0;

    public static PointerKind KindOf(uint pointerId)
    {
        if (!NativeMethods.GetPointerType(pointerId, out uint type))
            return PointerKind.Other;

        return type switch
        {
            NativeMethods.PtPen => PointerKind.Pen,
            NativeMethods.PtTouch => PointerKind.Touch,
            _ => PointerKind.Other
        };
    }

    /// <summary>
    /// Son mesajdaki noktaları eskiden yeniye sıralı döndürür. Kalemde, mesajlar
    /// arasında biriken ara noktalar da (GetPointerPenInfoHistory) dahil edilir.
    /// </summary>
    public static List<PointerSample> Read(uint pointerId, PointerKind kind)
    {
        var samples = new List<PointerSample>();

        if (kind == PointerKind.Pen)
        {
            if (TryReadPenHistory(pointerId, samples))
                return samples;

            if (NativeMethods.GetPointerPenInfo(pointerId, out NativeMethods.PointerPenInfo pen))
                samples.Add(FromPen(pen));

            return samples;
        }

        if (NativeMethods.GetPointerInfo(pointerId, out NativeMethods.PointerInfo info))
            samples.Add(new PointerSample(info.PixelLocation.X, info.PixelLocation.Y, null));

        return samples;
    }

    private static bool TryReadPenHistory(uint pointerId, List<PointerSample> samples)
    {
        uint count = 0;
        if (!NativeMethods.GetPointerPenInfoHistoryCount(pointerId, ref count, IntPtr.Zero) || count == 0)
            return false;

        count = Math.Min(count, MaxHistory);
        var entries = new NativeMethods.PointerPenInfo[count];
        if (!NativeMethods.GetPointerPenInfoHistory(pointerId, ref count, entries) || count == 0)
            return false;

        // Windows en yeni kaydı başa koyar.
        for (int i = (int)count - 1; i >= 0; i--)
            samples.Add(FromPen(entries[i]));

        return true;
    }

    private static PointerSample FromPen(NativeMethods.PointerPenInfo pen)
    {
        // Basınç yalnızca aygıt bildiriyorsa VE değer > 0 ise kullanılır. Temas hâlindeki
        // bir kalemde 0 basınç anlamlı bir ölçüm değildir (basınçsız aygıtlar ya da
        // sürücüler bu değeri sabit 0 gönderebilir); bu durumda kalınlık uydurulmaz.
        double? pressure = (pen.PenMask & NativeMethods.PenMaskPressure) != 0 && pen.Pressure > 0
            ? Math.Clamp(pen.Pressure / 1024.0, 0, 1)
            : null;

        return new PointerSample(
            pen.Pointer.PixelLocation.X,
            pen.Pointer.PixelLocation.Y,
            pressure,
            pen.Pressure,
            pen.PenMask,
            IsPen: true);
    }
}
