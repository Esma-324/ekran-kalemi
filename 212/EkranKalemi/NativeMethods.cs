using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace EkranKalemi;

internal static class NativeMethods
{
    private const int GwlHwndParent = -8;
    public const int GwlExStyle = -20;

    public const long WsExLayered = 0x00080000;
    public const long WsExTransparent = 0x00000020;
    public const long WsExTopmost = 0x00000008;
    public const long WsExNoActivate = 0x08000000;

    public const uint GrGdiObjects = 0;
    public const uint GrUserObjects = 1;

    public const uint SwpNoSize = 0x0001;
    public const uint SwpNoMove = 0x0002;
    public const uint SwpNoZOrder = 0x0004;
    public const uint SwpNoActivate = 0x0010;
    public const uint SwpFrameChanged = 0x0020;

    public const int WmHotkey = 0x0312;

    // WM_POINTER ailesi (Windows 8+)
    public const int WmPointerUpdate = 0x0245;
    public const int WmPointerDown = 0x0246;
    public const int WmPointerUp = 0x0247;
    public const int WmPointerCaptureChanged = 0x024C;

    public const uint PtTouch = 2;
    public const uint PtPen = 3;
    public const uint PointerFlagInContact = 0x0004;
    public const uint PenMaskPressure = 0x00000001;

    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModNoRepeat = 0x4000;

    // SetWinEventHook
    public const uint EventObjectDestroy = 0x8001;
    public const uint EventObjectShow = 0x8002;
    public const uint EventObjectHide = 0x8003;
    public const uint WinEventOutOfContext = 0x0000;
    public const uint WinEventSkipOwnProcess = 0x0002;
    public const int ObjidWindow = 0;

    public static readonly IntPtr HwndTopmost = new(-1);

    public delegate void WinEventProc(
        IntPtr hook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint threadId,
        uint timeMs);

    [StructLayout(LayoutKind.Sequential)]
    public struct Point32
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PointerInfo
    {
        public uint PointerType;
        public uint PointerId;
        public uint FrameId;
        public uint PointerFlags;
        public IntPtr SourceDevice;
        public IntPtr HwndTarget;
        public Point32 PixelLocation;
        public Point32 HimetricLocation;
        public Point32 PixelLocationRaw;
        public Point32 HimetricLocationRaw;
        public uint Time;
        public uint HistoryCount;
        public int InputData;
        public uint KeyStates;
        public ulong PerformanceCount;
        public int ButtonChangeType;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PointerPenInfo
    {
        public PointerInfo Pointer;
        public uint PenFlags;
        public uint PenMask;
        public uint Pressure;
        public uint Rotation;
        public int TiltX;
        public int TiltY;
    }

    public static long GetWindowExStyle(IntPtr hwnd)
    {
        return GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
    }

    public static void SetWindowExStyle(IntPtr hwnd, long style)
    {
        SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(style));
    }

    public static void SetWindowOwner(IntPtr hwnd, IntPtr owner)
    {
        SetWindowLongPtr(hwnd, GwlHwndParent, owner);
    }

    public static void RefreshFrame(IntPtr hwnd)
    {
        SetWindowPos(
            hwnd,
            IntPtr.Zero,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
    }

    public static string GetWindowClass(IntPtr hwnd)
    {
        var text = new StringBuilder(128);
        return GetClassName(hwnd, text, text.Capacity) > 0 ? text.ToString() : string.Empty;
    }

    public static uint? ReadGuiResourceCount(SafeProcessHandle process, uint kind)
    {
        uint count = GetGuiResources(process, kind);
        return count == 0 && Marshal.GetLastPInvokeError() != 0 ? null : count;
    }

    private static IntPtr GetWindowLongPtr(IntPtr hwnd, int index)
    {
        return IntPtr.Size == 8
            ? GetWindowLongPtr64(hwnd, index)
            : new IntPtr(GetWindowLong32(hwnd, index));
    }

    private static IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value)
    {
        return IntPtr.Size == 8
            ? SetWindowLongPtr64(hwnd, index, value)
            : new IntPtr(SetWindowLong32(hwnd, index, value.ToInt32()));
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLong", SetLastError = true)]
    private static extern int GetWindowLong32(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong", SetLastError = true)]
    private static extern int SetWindowLong32(IntPtr hwnd, int index, int newValue);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hwnd, int index, IntPtr newValue);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(
        IntPtr hwnd,
        IntPtr hwndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetGuiResources(SafeProcessHandle process, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    public static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr module,
        WinEventProc callback,
        uint processId,
        uint threadId,
        uint flags);

    [DllImport("user32.dll")]
    public static extern bool UnhookWinEvent(IntPtr hook);

    public const uint GwHwndPrev = 3;

    [DllImport("user32.dll")]
    public static extern IntPtr GetWindow(IntPtr hwnd, uint command);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool GetPointerType(uint pointerId, out uint pointerType);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool GetPointerInfo(uint pointerId, out PointerInfo info);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool GetPointerPenInfo(uint pointerId, out PointerPenInfo info);

    [DllImport("user32.dll", EntryPoint = "GetPointerPenInfoHistory", SetLastError = true)]
    public static extern bool GetPointerPenInfoHistoryCount(uint pointerId, ref uint entries, IntPtr info);

    [DllImport("user32.dll", EntryPoint = "GetPointerPenInfoHistory", SetLastError = true)]
    public static extern bool GetPointerPenInfoHistory(
        uint pointerId,
        ref uint entries,
        [In, Out] PointerPenInfo[] info);
}
