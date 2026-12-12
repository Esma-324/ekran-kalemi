namespace EkranKalemi;

/// <summary>
/// Windows'un ekran alıntısı katmanını (Win+Shift+S) algılar. Katman açıkken
/// çizim penceresi geçirgen yapılıp araç çubuğu gizlenir; böylece fare/kalem
/// girdisi alıntı aracına gider ve araç çubuğu görüntüye girmez.
/// Olay tabanlıdır, yoklama (polling) yapmaz.
/// </summary>
internal sealed class SnipGuard : IDisposable
{
    private const string OverlayClass = "SnipOverlayRootWindow";

    private readonly NativeMethods.WinEventProc _callback;
    private IntPtr _hook;
    private IntPtr _overlay;

    public SnipGuard()
    {
        // Yönetilen temsilci, kanca yaşadıkça bellekte tutulmalı.
        _callback = OnWinEvent;
        _hook = NativeMethods.SetWinEventHook(
            NativeMethods.EventObjectDestroy,
            NativeMethods.EventObjectHide,
            IntPtr.Zero,
            _callback,
            0,
            0,
            NativeMethods.WinEventOutOfContext | NativeMethods.WinEventSkipOwnProcess);

        if (_hook == IntPtr.Zero)
            AppLog.Warn("Ekran alıntısı algılama kancası kurulamadı; Win+Shift+S için özel önlem devre dışı.");
    }

    public bool IsActive => _overlay != IntPtr.Zero;

    /// <summary>Etkin alıntı katmanının pencere tutamacı (yoksa sıfır).</summary>
    public IntPtr OverlayHandle => _overlay;

    public event Action<bool>? ActiveChanged;

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_hook);
            _hook = IntPtr.Zero;
        }
    }

    private void OnWinEvent(
        IntPtr hook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint threadId,
        uint timeMs)
    {
        if (idObject != NativeMethods.ObjidWindow || idChild != 0 || hwnd == IntPtr.Zero)
            return;

        if (eventType == NativeMethods.EventObjectShow)
        {
            if (_overlay == IntPtr.Zero && NativeMethods.GetWindowClass(hwnd) == OverlayClass)
            {
                _overlay = hwnd;
                ActiveChanged?.Invoke(true);
            }

            return;
        }

        if (hwnd == _overlay)
        {
            _overlay = IntPtr.Zero;
            ActiveChanged?.Invoke(false);
        }
    }
}
