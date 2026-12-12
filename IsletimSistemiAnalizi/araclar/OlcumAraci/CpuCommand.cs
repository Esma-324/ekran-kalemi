using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace OlcumAraci;

/// <summary>
/// Bir süreç için belirli bir zaman aralığında biriken CPU süresini (user/kernel) ve context switch
/// sayısını ölçer. Yalnızca başlangıç ve bitişte birer örnek alır; arada uyur (ek yük yok denecek kadar az).
/// Kaynaklar:
///  - GetProcessTimes: süreç başına biriken user-mode ve kernel-mode CPU süresi (100 ns birim)
///  - QueryProcessCycleTime: süreç başına biriken CPU döngüsü (user+kernel ayrımı yok, daha ince taneli)
///  - NtQuerySystemInformation(SystemProcessInformation): iş parçacığı başına ContextSwitches sayacı
///  - NtQuerySystemInformation(SystemPerformanceInformation): sistem geneli ContextSwitches ve SystemCalls
/// </summary>
internal static class CpuCommand
{
    private const string Header =
        "senaryo;baslangic;bitis;sure_ms;user_ms;kernel_ms;toplam_cpu_ms;user_yuzde;kernel_yuzde;"
        + "cpu_kullanim_tek_cekirdek_yuzde;cpu_kullanim_tum_cekirdekler_yuzde;cpu_dongu;"
        + "islem_context_switch;islem_context_switch_saniye;is_parcacigi_bas;is_parcacigi_son;biten_is_parcacigi;"
        + "sistem_syscall;sistem_syscall_saniye;sistem_context_switch;sistem_context_switch_saniye;"
        + "sistem_cs_is_parcacigi_toplami;etiket";

    public static int Run(Dictionary<string, string> options)
    {
        int pid = int.Parse(options.Require("pid"), CultureInfo.InvariantCulture);
        double seconds = double.Parse(options.Require("sure"), CultureInfo.InvariantCulture);
        string scenario = options.Require("senaryo");
        string csvPath = options.Require("cikti");
        string label = options.TryGetValue("etiket", out string? l) && l.Length > 0 ? l : "etiketsiz";

        IntPtr handle = Native.OpenProcess(Native.ProcessQueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero)
            throw new InvalidOperationException($"OpenProcess başarısız (PID {pid}), Win32 hata {Marshal.GetLastWin32Error()}");

        try
        {
            Snapshot start = Snapshot.Take(handle, pid);
            Thread.Sleep(TimeSpan.FromSeconds(seconds));
            Snapshot end = Snapshot.Take(handle, pid);
            WriteResult(scenario, label, start, end, csvPath);
        }
        finally
        {
            Native.CloseHandle(handle);
        }

        return 0;
    }

    private static void WriteResult(string scenario, string label, Snapshot a, Snapshot b, string csvPath)
    {
        CultureInfo tr = CultureInfo.GetCultureInfo("tr-TR");
        double wallMs = (b.Stopwatch - a.Stopwatch) * 1000.0 / Stopwatch.Frequency;
        double userMs = (b.User - a.User) / 10_000.0;
        double kernelMs = (b.Kernel - a.Kernel) / 10_000.0;
        double totalMs = userMs + kernelMs;
        double userPct = totalMs > 0 ? userMs / totalMs * 100 : double.NaN;
        double kernelPct = totalMs > 0 ? kernelMs / totalMs * 100 : double.NaN;
        double oneCorePct = totalMs / wallMs * 100;
        double allCorePct = oneCorePct / Environment.ProcessorCount;
        ulong cycles = b.Cycles - a.Cycles;

        long processSwitches = 0;
        int ended = 0;
        foreach ((uint tid, uint count) in b.ThreadSwitches)
            processSwitches += a.ThreadSwitches.TryGetValue(tid, out uint before) ? unchecked(count - before) : count;
        foreach (uint tid in a.ThreadSwitches.Keys)
        {
            if (!b.ThreadSwitches.ContainsKey(tid))
                ended++;
        }

        double perSecond = wallMs / 1000.0;
        uint sysCalls = unchecked(b.SystemCalls - a.SystemCalls);
        uint sysSwitches = unchecked(b.SystemContextSwitches - a.SystemContextSwitches);
        long sysThreadSum = b.AllThreadSwitches - a.AllThreadSwitches;

        string F(double v, string fmt = "0.000") => double.IsNaN(v) ? "" : v.ToString(fmt, tr);
        string row = string.Join(';',
            scenario,
            a.Wall.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
            b.Wall.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
            F(wallMs, "0.0"), F(userMs, "0.0"), F(kernelMs, "0.0"), F(totalMs, "0.0"),
            F(userPct, "0.0"), F(kernelPct, "0.0"), F(oneCorePct), F(allCorePct), cycles.ToString(CultureInfo.InvariantCulture),
            processSwitches.ToString(CultureInfo.InvariantCulture), F(processSwitches / perSecond, "0.0"),
            a.ThreadSwitches.Count.ToString(CultureInfo.InvariantCulture), b.ThreadSwitches.Count.ToString(CultureInfo.InvariantCulture),
            ended.ToString(CultureInfo.InvariantCulture),
            sysCalls.ToString(CultureInfo.InvariantCulture), F(sysCalls / perSecond, "0"),
            sysSwitches.ToString(CultureInfo.InvariantCulture), F(sysSwitches / perSecond, "0"),
            sysThreadSum.ToString(CultureInfo.InvariantCulture), label);

        bool newFile = !File.Exists(csvPath);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(csvPath))!);
        using (var writer = new StreamWriter(csvPath, append: true, new UTF8Encoding(newFile)))
        {
            if (newFile)
                writer.WriteLine(Header);
            writer.WriteLine(row);
        }

        Console.WriteLine(
            $"{scenario}: süre {wallMs:0} ms | user {userMs:0.0} ms ({F(userPct, "0.0")}%) | kernel {kernelMs:0.0} ms ({F(kernelPct, "0.0")}%) "
            + $"| toplam {totalMs:0.0} ms | CPU tek çekirdek %{oneCorePct:0.00} | döngü {cycles:N0} "
            + $"| CS {processSwitches} ({processSwitches / perSecond:0.0}/s) | sistem syscall {sysCalls / perSecond:0}/s, CS {sysSwitches / perSecond:0}/s");
    }

    private sealed class Snapshot
    {
        public DateTime Wall;
        public long Stopwatch;
        public long User;
        public long Kernel;
        public ulong Cycles;
        public uint SystemCalls;
        public uint SystemContextSwitches;
        public long AllThreadSwitches;
        public Dictionary<uint, uint> ThreadSwitches = [];

        public static Snapshot Take(IntPtr handle, int pid)
        {
            var s = new Snapshot();
            SystemInfo.ReadPerformance(out s.SystemCalls, out s.SystemContextSwitches);
            s.AllThreadSwitches = SystemInfo.ReadThreadSwitches(pid, s.ThreadSwitches);
            if (!Native.GetProcessTimes(handle, out _, out _, out s.Kernel, out s.User))
                throw new InvalidOperationException("GetProcessTimes başarısız: " + Marshal.GetLastWin32Error());
            Native.QueryProcessCycleTime(handle, out s.Cycles);
            s.Stopwatch = System.Diagnostics.Stopwatch.GetTimestamp();
            s.Wall = DateTime.Now;
            return s;
        }
    }
}

internal static class SystemInfo
{
    // SYSTEM_PERFORMANCE_INFORMATION (x64) alan konumları
    private const int OffsetContextSwitches = 0x128;
    private const int OffsetSystemCalls = 0x134;

    public static void ReadPerformance(out uint systemCalls, out uint contextSwitches)
    {
        IntPtr buffer = Marshal.AllocHGlobal(0x1000);
        try
        {
            uint status = Native.NtQuerySystemInformation(Native.SystemPerformanceInformation, buffer, 0x1000, out _);
            if (status != 0)
                throw new InvalidOperationException($"NtQuerySystemInformation(2) durum 0x{status:X8}");
            contextSwitches = (uint)Marshal.ReadInt32(buffer, OffsetContextSwitches);
            systemCalls = (uint)Marshal.ReadInt32(buffer, OffsetSystemCalls);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Hedef sürecin iş parçacığı CS sayaçlarını doldurur; tüm sistemdeki iş parçacıklarının toplamını döndürür.</summary>
    public static long ReadThreadSwitches(int pid, Dictionary<uint, uint> target)
    {
        int size = 1 << 20;
        while (true)
        {
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                uint status = Native.NtQuerySystemInformation(Native.SystemProcessInformation, buffer, size, out int needed);
                if (status == Native.StatusInfoLengthMismatch)
                {
                    size = Math.Max(size * 2, needed + 65536);
                    continue;
                }

                if (status != 0)
                    throw new InvalidOperationException($"NtQuerySystemInformation(5) durum 0x{status:X8}");

                long all = 0;
                int offset = 0;
                while (true)
                {
                    IntPtr entry = buffer + offset;
                    int next = Marshal.ReadInt32(entry, 0);
                    int threads = Marshal.ReadInt32(entry, 4);
                    long processId = Marshal.ReadIntPtr(entry, 0x50).ToInt64();
                    for (int i = 0; i < threads; i++)
                    {
                        IntPtr thread = entry + 0x100 + i * 0x50;
                        uint switches = (uint)Marshal.ReadInt32(thread, 0x40);
                        all += switches;
                        if (processId == pid)
                            target[(uint)Marshal.ReadIntPtr(thread, 0x30).ToInt64()] = switches;
                    }

                    if (next == 0)
                        break;
                    offset += next;
                }

                return all;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }
}
