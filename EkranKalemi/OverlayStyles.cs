using System.Windows;

namespace EkranKalemi;

internal readonly record struct ExStyleSnapshot(long Raw)
{
    public bool Layered => (Raw & NativeMethods.WsExLayered) != 0;
    public bool Topmost => (Raw & NativeMethods.WsExTopmost) != 0;
    public bool ClickThrough => (Raw & NativeMethods.WsExTransparent) != 0;
}

internal static class OverlayStyles
{
    public static ExStyleSnapshot Read(IntPtr hwnd)
    {
        return new ExStyleSnapshot(NativeMethods.GetWindowExStyle(hwnd));
    }

    public static ExStyleSnapshot EnsureTopmost(IntPtr hwnd, Window window)
    {
        ExStyleSnapshot before = Read(hwnd);
        if (before.Topmost)
            return before;

        window.Topmost = true;
        NativeMethods.SetWindowPos(
            hwnd,
            NativeMethods.HwndTopmost,
            0,
            0,
            0,
            0,
            NativeMethods.SwpNoMove | NativeMethods.SwpNoSize | NativeMethods.SwpNoActivate);

        return Read(hwnd);
    }

    /// <summary>
    /// Araç çubuğuna tıklamak, o an kullanılan uygulamanın klavye odağını almasın.
    /// </summary>
    public static void SetNoActivate(IntPtr hwnd)
    {
        long style = NativeMethods.GetWindowExStyle(hwnd);
        NativeMethods.SetWindowExStyle(hwnd, style | NativeMethods.WsExNoActivate);
    }

    public static bool SetClickThrough(IntPtr hwnd, bool enabled)
    {
        long style = NativeMethods.GetWindowExStyle(hwnd);
        long updated = enabled
            ? style | NativeMethods.WsExTransparent
            : style & ~NativeMethods.WsExTransparent;

        if (updated != style)
        {
            NativeMethods.SetWindowExStyle(hwnd, updated);
            NativeMethods.RefreshFrame(hwnd);
        }

        return Read(hwnd).ClickThrough == enabled;
    }
}
