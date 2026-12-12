using System.Runtime.InteropServices;

namespace OlcumAraci;

internal static class Native
{
    public const uint ProcessQueryLimitedInformation = 0x1000;
    public const int SystemPerformanceInformation = 2;
    public const int SystemProcessInformation = 5;
    public const uint StatusInfoLengthMismatch = 0xC0000004;

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr OpenProcess(uint access, bool inherit, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool QueryProcessCycleTime(IntPtr process, out ulong cycles);

    [DllImport("ntdll.dll")]
    public static extern uint NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returnLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern uint QueryDosDeviceW(string deviceName, char[] targetPath, int max);

    // ---------------- ETW tüketici API'si (advapi32) ----------------
    public const uint ProcessTraceModeEventRecord = 0x10000000;
    public const uint ProcessTraceModeRawTimestamp = 0x00001000;
    public const ulong InvalidTraceHandle = ulong.MaxValue;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern unsafe ulong OpenTraceW(EventTraceLogfile* logfile);

    [DllImport("advapi32.dll")]
    public static extern unsafe uint ProcessTrace(ulong* handles, uint count, IntPtr start, IntPtr end);

    [DllImport("advapi32.dll")]
    public static extern uint CloseTrace(ulong handle);

    // ---------------- dbghelp (Windows ile gelir) ----------------
    public const uint SymoptUndname = 0x00000002;
    public const uint SymoptDeferredLoads = 0x00000004;
    public const uint SymoptFailCriticalErrors = 0x00000200;
    public const uint SymoptNoPrompts = 0x00080000;
    public const uint SymflagExport = 0x00000200;

    [DllImport("dbghelp.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SymInitializeW(IntPtr process, string? searchPath, bool invade);

    [DllImport("dbghelp.dll")]
    public static extern uint SymSetOptions(uint options);

    [DllImport("dbghelp.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern ulong SymLoadModuleExW(IntPtr process, IntPtr file, string imageName, string? moduleName,
        ulong baseOfDll, uint dllSize, IntPtr data, uint flags);

    [DllImport("dbghelp.dll", SetLastError = true)]
    public static extern bool SymFromAddrW(IntPtr process, ulong address, out ulong displacement, IntPtr symbol);

    [DllImport("dbghelp.dll")]
    public static extern bool SymCleanup(IntPtr process);
}

/// <summary>EVENT_HEADER (80 bayt).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct EventHeader
{
    public ushort Size;
    public ushort HeaderType;
    public ushort Flags;
    public ushort EventProperty;
    public uint ThreadId;
    public uint ProcessId;
    public long TimeStamp;
    public Guid ProviderId;
    public ushort Id;
    public byte Version;
    public byte Channel;
    public byte Level;
    public byte Opcode;
    public ushort Task;
    public ulong Keyword;
    public ulong ProcessorTime;
    public Guid ActivityId;
}

/// <summary>EVENT_RECORD (112 bayt, x64).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct EventRecord
{
    public EventHeader Header;
    public byte ProcessorNumber;
    public byte Alignment;
    public ushort LoggerId;
    public ushort ExtendedDataCount;
    public ushort UserDataLength;
    public IntPtr ExtendedData;
    public IntPtr UserData;
    public IntPtr UserContext;
}

/// <summary>EVENT_TRACE_LOGFILEW (x64'te 448 bayt). Yalnızca kullanılan alanlar tanımlı.</summary>
[StructLayout(LayoutKind.Explicit, Size = 448)]
internal struct EventTraceLogfile
{
    [FieldOffset(0)] public IntPtr LogFileName;
    [FieldOffset(8)] public IntPtr LoggerName;
    [FieldOffset(28)] public uint ProcessTraceMode;
    // TRACE_LOGFILE_HEADER 120. bayttan başlar.
    [FieldOffset(120 + 12)] public uint NumberOfProcessors;
    [FieldOffset(120 + 16)] public long EndTime;
    [FieldOffset(120 + 44)] public uint PointerSize;
    [FieldOffset(120 + 48)] public uint HeaderEventsLost;
    [FieldOffset(120 + 256)] public long PerfFreq;
    [FieldOffset(120 + 264)] public long StartTime;
    [FieldOffset(120 + 272)] public uint ReservedFlags;
    [FieldOffset(120 + 276)] public uint BuffersLost;
    [FieldOffset(416)] public uint EventsLost;
    [FieldOffset(424)] public IntPtr EventRecordCallback;
    [FieldOffset(440)] public IntPtr Context;
}
