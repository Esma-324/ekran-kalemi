using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace OlcumAraci;

/// <summary>
/// WPR (NT Kernel Logger) ETL dosyasını Windows'un ETW tüketici API'siyle (OpenTrace/ProcessTrace) okur.
/// Kullanılan çekirdek olayları (klasik MOF olayları):
///  - PerfInfo SysClEnter (opcode 51): her system call girişinde; yük = çekirdek servis rutininin adresi
///  - Thread Start/DCStart (1/3): iş parçacığı → süreç eşlemesi
///  - Thread CSwitch (36): her context switch; yeni/eski iş parçacığı, eski iş parçacığının durum ve bekleme nedeni
///  - Image Load/DCStart (10/3): modül taban adresi ve dosya adı (adres → modül eşlemesi)
///  - StackWalk Stack (32): olay anındaki çağrı yığını (yalnızca yığın profiliyle)
/// </summary>
internal static unsafe class EtlCommand
{
    private static readonly Guid PerfInfoGuid = new("ce1dbfb4-137e-4da6-87b0-3f59aa102cbc");
    private static readonly Guid ThreadGuid = new("3d6fa8d1-fe05-11d0-9dda-00c04fd7ba7c");
    private static readonly Guid ImageGuid = new("2cb15d1d-5fc1-11d2-abe1-00a0c911f518");
    private static readonly Guid StackWalkGuid = new("def2fe46-7bd6-4b80-bd94-f57fe20d0ce3");

    private static readonly string[] WaitReasons =
    [
        "Executive", "FreePage", "PageIn", "PoolAllocation", "DelayExecution", "Suspended", "UserRequest",
        "WrExecutive", "WrFreePage", "WrPageIn", "WrPoolAllocation", "WrDelayExecution", "WrSuspended",
        "WrUserRequest", "WrEventPair", "WrQueue", "WrLpcReceive", "WrLpcReply", "WrVirtualMemory", "WrPageOut",
        "WrRendezvous", "WrKeyedEvent", "WrTerminated", "WrProcessInSwap", "WrCpuRateControl", "WrCalloutStack",
        "WrKernel", "WrResource", "WrPushLock", "WrMutex", "WrQuantumEnd", "WrDispatchInt", "WrPreempted",
        "WrYieldExecution", "WrFastMutex", "WrGuardedMutex", "WrRundown", "WrAlertByThreadId", "WrDeferredPreempt",
        "WrPhysicalFault", "WrIoRing", "WrMdlCache", "WrRcu"
    ];

    private static readonly string[] ThreadStates =
        ["Initialized", "Ready", "Running", "Standby", "Terminated", "Waiting", "Transition", "DeferredReady"];

    private static State _s = null!;

    public static int Run(Dictionary<string, string> options)
    {
        string etl = Path.GetFullPath(options.Require("dosya"));
        uint pid = uint.Parse(options.Require("pid"), CultureInfo.InvariantCulture);
        string scenario = options.Require("senaryo");
        string outDir = Path.GetFullPath(options.Require("cikti"));
        string symDir = options.Require("semboller");
        int top = options.TryGetValue("ilk", out string? t) && t.Length > 0 ? int.Parse(t, CultureInfo.InvariantCulture) : 10;
        Directory.CreateDirectory(outDir);

        _s = new State(pid);
        var logfile = new EventTraceLogfile
        {
            LogFileName = Marshal.StringToHGlobalUni(etl),
            ProcessTraceMode = Native.ProcessTraceModeEventRecord | Native.ProcessTraceModeRawTimestamp,
            EventRecordCallback = (IntPtr)(delegate* unmanaged<EventRecord*, void>)&OnEvent
        };

        ulong handle = Native.OpenTraceW(&logfile);
        if (handle == Native.InvalidTraceHandle)
            throw new InvalidOperationException("OpenTrace başarısız: " + Marshal.GetLastWin32Error());

        uint status = Native.ProcessTrace(&handle, 1, IntPtr.Zero, IntPtr.Zero);
        Native.CloseTrace(handle);
        Marshal.FreeHGlobal(logfile.LogFileName);
        if (status != 0)
            Console.Error.WriteLine($"ProcessTrace durum kodu {status}");

        double clockFrequency = logfile.ReservedFlags == 1 && logfile.PerfFreq > 0 ? logfile.PerfFreq : 10_000_000.0;
        double seconds = (_s.LastTimestamp - _s.FirstTimestamp) / clockFrequency;

        Func<string, string?> map = Symbols.PathMapper();
        List<ModuleImage> modules = _s.Images
            .Select(i => new ModuleImage(i.Base, i.Size, i.TimeDateStamp, i.File, map(i.File)))
            .ToList();

        // --pdb: PDB'si indirilecek modüller (virgüllü ad listesi); verilmezse hepsi. Listede olmayanlar
        // önbellekte PDB yoksa yalnızca export adlarıyla çözülür.
        HashSet<string>? pdbModules = options.TryGetValue("pdb", out string? p) && p.Length > 0
            ? new HashSet<string>(p.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase)
            : null;
        using var symbols = new Symbols(symDir, pdbModules == null ? null : name => pdbModules.Contains(name));
        Report(etl, scenario, outDir, top, seconds, logfile, modules, symbols);
        return 0;
    }

    [UnmanagedCallersOnly]
    private static void OnEvent(EventRecord* record)
    {
        try
        {
            _s.Handle(record);
        }
        catch
        {
            _s.ParseErrors++;
        }
    }

    private static void Report(string etl, string scenario, string outDir, int top, double seconds,
        EventTraceLogfile logfile, List<ModuleImage> modules, Symbols symbols)
    {
        CultureInfo tr = CultureInfo.GetCultureInfo("tr-TR");
        State s = _s;
        var text = new StringBuilder();
        text.AppendLine($"Senaryo                : {scenario}");
        text.AppendLine($"ETL dosyası            : {Path.GetFileName(etl)} ({new FileInfo(etl).Length / 1024 / 1024} MB)");
        text.AppendLine($"Hedef süreç (PID)      : {s.TargetPid}  (iş parçacığı sayısı izde: {s.TargetThreads.Count})");
        text.AppendLine($"İz süresi              : {seconds:0.000} s (ilk ve son olay zaman damgası arası)");
        text.AppendLine($"Saat türü              : {(logfile.ReservedFlags == 1 ? "QPC" : "ClockType=" + logfile.ReservedFlags)}, frekans {logfile.PerfFreq} Hz, işlemci {logfile.NumberOfProcessors}");
        text.AppendLine($"Kayıp olay / tampon    : olay {logfile.HeaderEventsLost}, tampon {logfile.BuffersLost}  (tüketici sayacı: {logfile.EventsLost})");
        text.AppendLine($"Toplam olay            : {s.TotalEvents:N0}  (ayrıştırma hatası: {s.ParseErrors})");
        text.AppendLine($"Modül eşlemesi         : {modules.Count} imaj; çekirdek aralığında {modules.Count(m => m.Base >= 0xFFFF800000000000UL)} (olay PID'leri: {string.Join(", ", s.KernelImagePids.Select(kv => $"{kv.Key}×{kv.Value}"))}); dosyası bulunamayan {modules.Count(m => m.FilePath == null || !File.Exists(m.FilePath))}");
        foreach (var m in modules.Where(m => m.Base >= 0xFFFF800000000000UL && (m.Name.StartsWith("win32k", StringComparison.OrdinalIgnoreCase) || m.Name.StartsWith("ntoskrnl", StringComparison.OrdinalIgnoreCase) || m.Name.StartsWith("dxgkrnl", StringComparison.OrdinalIgnoreCase))))
            text.AppendLine($"  0x{m.Base:X} +0x{m.Size:X}  {m.DevicePath}  ->  {m.FilePath ?? "(eşlenemedi)"}");
        text.AppendLine();
        text.AppendLine("SYSTEM CALL (PerfInfo SysClEnter olayları)");
        text.AppendLine($"  Sistem geneli        : {s.SystemSyscalls:N0}  ({s.SystemSyscalls / seconds:N0}/s)");
        text.AppendLine($"  İş parçacığı ataması : başlıkta TID olmayan {s.SyscallTidFromCpu:N0}; CSwitch ile atanan {s.SyscallTidFromCpu - s.SyscallUnattributed:N0}; CSwitch ile atanamayan {s.SyscallUnattributed:N0}");
        bool byStack = s.CSwitchEvents == 0 && s.StackSyscallByAddress.Count > 0;
        Dictionary<ulong, long> source = byStack ? s.StackSyscallByAddress : s.SyscallByAddress;
        long targetTotal = source.Values.Sum();
        text.AppendLine(byStack
            ? "  Hedef sürece atama   : StackWalk olayının PID/TID alanı (tanınan CSwitch olayı yok)"
            : "  Hedef sürece atama   : işlemcideki son CSwitch'in yeni iş parçacığı → Thread olaylarından PID");
        text.AppendLine($"  Hedef süreç          : {targetTotal:N0}  ({targetTotal / seconds:N1}/s)  oran %{Pct(targetTotal, s.SystemSyscalls):0.000}");
        text.AppendLine($"  Farklı çekirdek rutini (hedef): {source.Count}");
        text.AppendLine();

        var rows = source
            .Select(kv => (Name: symbols.Resolve(kv.Key, modules), Count: kv.Value, Address: kv.Key))
            .GroupBy(r => r.Name)
            .Select(g => (Name: g.Key, Count: g.Sum(x => x.Count)))
            .OrderByDescending(r => r.Count)
            .ToList();

        var csv = new StringBuilder("sira;cekirdek_rutini;sayi;yuzde;saniyede;senaryo\n");
        text.AppendLine($"  En sık {top} (hedef süreç, çekirdek servis rutini adına göre):");
        for (int i = 0; i < rows.Count; i++)
        {
            (string name, long count) = rows[i];
            double pct = Pct(count, targetTotal);
            csv.AppendLine(string.Join(';', i + 1, name, count, pct.ToString("0.00", tr), (count / seconds).ToString("0.0", tr), scenario));
            if (i < top)
                text.AppendLine($"  {i + 1,2}. {name,-55} {count,8:N0}  %{pct,6:0.00}  {count / seconds,8:N1}/s");
        }

        File.WriteAllText(Path.Combine(outDir, $"{scenario}_syscall_tum.csv"), csv.ToString(), new UTF8Encoding(true));

        text.AppendLine();
        text.AppendLine("  Hedef sürecin iş parçacıklarına göre system call:");
        foreach (var kv in s.SyscallByThread.OrderByDescending(kv => kv.Value).Take(8))
        {
            text.AppendLine($"    TID {kv.Key,6}: {kv.Value,8:N0}  (CS içeri: {s.SwitchInByThread.GetValueOrDefault(kv.Key):N0})");
            var perThread = s.SyscallByThreadAddress
                .Where(x => x.Key.Tid == kv.Key)
                .GroupBy(x => symbols.Resolve(x.Key.Address, modules))
                .Select(g => (Name: g.Key, Count: g.Sum(x => x.Value)))
                .OrderByDescending(x => x.Count)
                .Take(6);
            text.AppendLine("        en sık: " + string.Join(", ", perThread.Select(x => $"{x.Name} {x.Count:N0}")));
        }

        if (s.CSwitchEvents > 0)
        {
            text.AppendLine();
            text.AppendLine("CONTEXT SWITCH (Thread CSwitch olayları)");
            text.AppendLine($"  Sistem geneli        : {s.CSwitchEvents:N0}  ({s.CSwitchEvents / seconds:N0}/s)");
            text.AppendLine($"  Hedefe geçiş (içeri) : {s.TargetSwitchIn:N0}  ({s.TargetSwitchIn / seconds:N1}/s)");
            text.AppendLine($"  Hedeften çıkış       : {s.TargetSwitchOut:N0}  ({s.TargetSwitchOut / seconds:N1}/s)");
            text.AppendLine($"    gönüllü (Waiting)  : {s.OutVoluntary:N0}   istemsiz (Ready, kesildi/süresi doldu): {s.OutPreempted:N0}   diğer: {s.OutOther:N0}");
            text.AppendLine("  Çıkışta bekleme nedeni (OldThreadWaitReason):");
            foreach (var kv in s.WaitReasonOut.OrderByDescending(kv => kv.Value).Take(8))
                text.AppendLine($"    {Name(WaitReasons, kv.Key),-20} {kv.Value,8:N0}");
            text.AppendLine("  İş parçacığı başına (içeri geçiş; gönüllü çıkışta bekleme nedenleri; istemsiz çıkış):");
            foreach (var kv in s.SwitchInByThread.OrderByDescending(kv => kv.Value).Take(5))
            {
                string reasons = string.Join(", ", s.WaitReasonByThread.Where(w => w.Key.Tid == kv.Key)
                    .OrderByDescending(w => w.Value).Take(5).Select(w => $"{Name(WaitReasons, w.Key.Reason)} {w.Value:N0}"));
                text.AppendLine($"    TID {kv.Key,6}: içeri {kv.Value:N0}; bekleme: {reasons}; istemsiz (Ready): {s.PreemptedByThread.GetValueOrDefault(kv.Key):N0}");
            }
            text.AppendLine("  Çıkıştaki iş parçacığı durumu (OldThreadState):");
            foreach (var kv in s.StateOut.OrderByDescending(kv => kv.Value))
                text.AppendLine($"    {Name(ThreadStates, kv.Key),-20} {kv.Value,8:N0}");
        }

        if (s.StackEvents > 0)
            ReportStacks(text, scenario, outDir, modules, symbols, tr);

        text.AppendLine();
        text.AppendLine("Olay sayıları (sağlayıcı/opcode):");
        foreach (var kv in s.OpcodeCounts.OrderByDescending(kv => kv.Value).Take(15))
            text.AppendLine($"  {kv.Key,-24} {kv.Value,10:N0}");
        text.AppendLine();
        text.AppendLine("Sembol günlüğü:");
        foreach (string line in symbols.Log)
            text.AppendLine("  " + line);

        File.WriteAllText(Path.Combine(outDir, $"{scenario}_ozet.txt"), text.ToString(), new UTF8Encoding(true));
        Console.WriteLine(text.ToString());
    }

    private static void ReportStacks(StringBuilder text, string scenario, string outDir, List<ModuleImage> modules,
        Symbols symbols, CultureInfo tr)
    {
        State s = _s;
        text.AppendLine();
        text.AppendLine("YIĞIN (StackWalk) — system call girişindeki kullanıcı modu çağrı zinciri");
        text.AppendLine($"  Yığın olayı (tümü): {s.StackEvents:N0}; hedef süreç: {s.TargetStacks:N0}; system call ile eşleşen: {s.MatchedStacks:N0}"
                        + (s.CSwitchEvents > 0 ? $"; CSwitch atamasıyla aynı TID: {s.StackAgreesWithCSwitch:N0}" : ""));

        ModuleImage? kernelImage = modules.FirstOrDefault(m => m.Name.Equals("ntoskrnl.exe", StringComparison.OrdinalIgnoreCase));
        ulong? linkageAddress = null;
        if (kernelImage is { FilePath: string kernelPath })
        {
            try
            {
                var pe = new PeFile(kernelPath);
                if (kernelImage.TimeDateStamp != 0 && pe.TimeDateStamp == kernelImage.TimeDateStamp &&
                    pe.ImageSize == kernelImage.Size && pe.ZwLinkageRva() is uint linkageRva && linkageRva < kernelImage.Size)
                    linkageAddress = kernelImage.Base + linkageRva;
                else if (pe.TimeDateStamp != kernelImage.TimeDateStamp || pe.ImageSize != kernelImage.Size)
                    text.AppendLine("  Yerel ntoskrnl ETL imajıyla eşleşmedi; Zw* adres geri dönüşü kullanılmadı.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                text.AppendLine($"  Zw* saplama adresi okunamadı: {ex.Message}");
            }
        }
        if (linkageAddress.HasValue)
            text.AppendLine($"  KiServiceLinkage adresi (yerel ntoskrnl, üç Zw* saplaması): 0x{linkageAddress.Value:X}");

        // Çekirdek içi Zw* saplamaları KiServiceLinkage dönüş adresini yığına ekler.
        var paths = s.StackPaths
            .Select(kv =>
            {
                string[] user = kv.Key.Frames.Take(State.UserFrames).Select(f => f == 0 ? "" : symbols.Resolve(f, modules)).ToArray();
                ulong[] kernelFrames = kv.Key.Frames.Skip(State.UserFrames).Where(f => f != 0).ToArray();
                string[] kernel = kernelFrames.Select(f => symbols.Resolve(f, modules)).ToArray();
                int zw = Array.FindIndex(kernelFrames, f => f == linkageAddress);
                if (zw < 0)
                    zw = Array.FindIndex(kernel, f => f.StartsWith("ntoskrnl!Zw", StringComparison.Ordinal) || f == "ntoskrnl!KiServiceLinkage");
                bool knownKernelFrames = linkageAddress.HasValue || kernel.Any(f =>
                    f.StartsWith("ntoskrnl!", StringComparison.Ordinal) && !f.EndsWith("[export]", StringComparison.Ordinal));
                string origin = zw >= 0 ? "cekirdek_modu_Zw"
                    : kernelFrames.Length > 0 && knownKernelFrames ? "kullanici_modu" : "belirsiz";
                string caller = zw < 0 ? "" : string.Join(" <= ", kernel.Skip(zw + 1).Take(3));
                return (Syscall: symbols.Resolve(kv.Key.Syscall, modules), User: user, Origin: origin, Caller: caller, kv.Value);
            })
            .GroupBy(p => string.Join("|", p.Syscall, p.Origin, p.Caller, string.Join("|", p.User)))
            .Select(g => (g.First().Syscall, g.First().User, g.First().Origin, g.First().Caller, Count: g.Sum(x => x.Value)))
            .OrderByDescending(p => p.Count)
            .ToList();

        var csv = new StringBuilder("cekirdek_rutini;cagiran_mod;cekirdek_ici_cagiran;kullanici_cerceve_1;kullanici_cerceve_2;kullanici_cerceve_3;kullanici_cerceve_4;sayi;senaryo\n");
        foreach (var p in paths)
            csv.AppendLine(string.Join(';', p.Syscall, p.Origin, p.Caller, p.User[0], p.User[1], p.User[2], p.User[3], p.Count, scenario));
        File.WriteAllText(Path.Combine(outDir, $"{scenario}_yigin_yollari.csv"), csv.ToString(), new UTF8Encoding(true));

        long fromKernel = paths.Where(p => p.Origin == "cekirdek_modu_Zw").Sum(p => p.Count);
        long fromUser = paths.Where(p => p.Origin == "kullanici_modu").Sum(p => p.Count);
        text.AppendLine($"  Çağıran mod: kullanıcı modundan {fromUser:N0}, çekirdek modundan (Zw*) {fromKernel:N0}, belirsiz {paths.Sum(p => p.Count) - fromKernel - fromUser:N0}");
        text.AppendLine("  Çekirdek modundan gelenler (rutin <= çekirdek içi çağıran):");
        foreach (var g in paths.Where(p => p.Origin == "cekirdek_modu_Zw").GroupBy(p => p.Syscall + "  <=  " + p.Caller)
                     .Select(g => (g.Key, Count: g.Sum(x => x.Count))).OrderByDescending(g => g.Count).Take(10))
            text.AppendLine($"  {g.Count,6:N0}  {g.Key}");

        text.AppendLine("  En sık yollar (çekirdek rutini  <=  kullanıcı modu çerçeveleri, en içteki önce):");
        foreach (var p in paths.Take(25))
        {
            string originText = p.Origin switch
            {
                "kullanici_modu" => "kullanıcı modundan",
                "cekirdek_modu_Zw" => "çekirdekten Zw*: " + p.Caller,
                _ => "belirsiz"
            };
            text.AppendLine($"  {p.Count,6:N0}  {p.Syscall}   [{originText}]");
            foreach (string frame in p.User.Where(f => f.Length > 0))
                text.AppendLine($"            <= {frame}");
        }

        if (s.StackPaths.Count > 0 && Environment.GetEnvironmentVariable("OLCUM_HAM_CEKIRDEK") == "1")
        {
            text.AppendLine("  Ham çekirdek çerçeveleri (en sık 3 yol):");
            foreach (var kv in s.StackPaths.OrderByDescending(kv => kv.Value).Take(3))
                text.AppendLine("    " + symbols.Resolve(kv.Key.Syscall, modules) + ": " +
                                string.Join(" <= ", kv.Key.Frames.Skip(State.UserFrames).Where(f => f != 0).Select(f => symbols.Resolve(f, modules))));
        }
    }

    private static string Name(string[] names, int value) =>
        value >= 0 && value < names.Length ? names[value] : value.ToString(CultureInfo.InvariantCulture);

    private static double Pct(long part, long whole) => whole == 0 ? 0 : part * 100.0 / whole;

    private sealed class State(uint targetPid)
    {
        private const ulong KernelBase = 0xFFFF800000000000UL;
        public const int UserFrames = 4;
        public const int KernelFrames = 16;

        private readonly Dictionary<uint, uint> _threadOwner = [];
        private readonly Dictionary<(uint Tid, long Ts), ulong> _pendingSyscall = [];
        private readonly uint[] _cpuThread = Enumerable.Repeat(uint.MaxValue, 256).ToArray();
        private readonly (long Ts, ulong Address)[] _lastSyscall = new (long, ulong)[256];
        public long SyscallTidFromCpu;
        public long SyscallUnattributed;
        public Dictionary<ulong, long> StackSyscallByAddress { get; } = [];
        public Dictionary<uint, long> KernelImagePids { get; } = [];
        public Dictionary<(uint Tid, ulong Address), long> SyscallByThreadAddress { get; } = [];
        public Dictionary<(uint Tid, int Reason), long> WaitReasonByThread { get; } = [];
        public Dictionary<uint, long> PreemptedByThread { get; } = [];
        public long StackAgreesWithCSwitch;

        public uint TargetPid { get; } = targetPid;
        public HashSet<uint> TargetThreads { get; } = [];
        public long TotalEvents;
        public long ParseErrors;
        public long FirstTimestamp = long.MaxValue;
        public long LastTimestamp;

        public long SystemSyscalls;
        public long TargetSyscalls;
        public Dictionary<ulong, long> SyscallByAddress { get; } = [];
        public Dictionary<uint, long> SyscallByThread { get; } = [];

        public long CSwitchEvents;
        public long TargetSwitchIn;
        public long TargetSwitchOut;
        public long OutVoluntary;
        public long OutPreempted;
        public long OutOther;
        public Dictionary<int, long> WaitReasonOut { get; } = [];
        public Dictionary<int, long> StateOut { get; } = [];
        public Dictionary<uint, long> SwitchInByThread { get; } = [];

        public long StackEvents;
        public long TargetStacks;
        public long MatchedStacks;
        public Dictionary<StackKey, long> StackPaths { get; } = [];

        public List<(ulong Base, ulong Size, uint TimeDateStamp, string File)> Images { get; } = [];
        public Dictionary<string, long> OpcodeCounts { get; } = [];

        public void Handle(EventRecord* r)
        {
            TotalEvents++;
            long ts = r->Header.TimeStamp;
            if (ts < FirstTimestamp)
                FirstTimestamp = ts;
            if (ts > LastTimestamp)
                LastTimestamp = ts;

            byte* data = (byte*)r->UserData;
            int length = r->UserDataLength;
            Guid provider = r->Header.ProviderId;
            byte opcode = r->Header.Opcode;

            if (provider == PerfInfoGuid)
            {
                Count("PerfInfo", opcode);
                if (opcode == 51 && length >= 8)
                {
                    // SysClEnter başlığında iş parçacığı kimliği yoktur (0xFFFFFFFF); olay, aynı işlemcide
                    // son CSwitch ile çalışmaya başlayan iş parçacığına aittir.
                    uint tid = r->Header.ThreadId;
                    SystemSyscalls++;
                    _lastSyscall[r->ProcessorNumber] = (ts, *(ulong*)data);
                    if (tid == uint.MaxValue)
                    {
                        SyscallTidFromCpu++;
                        tid = _cpuThread[r->ProcessorNumber];
                    }

                    if (tid == uint.MaxValue)
                        SyscallUnattributed++;
                    else
                        OnSyscall(tid, r->Header.ProcessId, ts, *(ulong*)data);
                }
            }
            else if (provider == ThreadGuid)
            {
                Count("Thread", opcode);
                if (opcode is 1 or 3 && length >= 8)
                {
                    uint pid = *(uint*)data;
                    uint tid = *(uint*)(data + 4);
                    _threadOwner[tid] = pid;
                    if (pid == TargetPid)
                        TargetThreads.Add(tid);
                }
                else if (opcode == 36 && length >= 15)
                {
                    _cpuThread[r->ProcessorNumber] = *(uint*)data;
                    OnCSwitch(*(uint*)data, *(uint*)(data + 4), (sbyte)data[12], (sbyte)data[14]);
                }
            }
            else if (provider == ImageGuid)
            {
                Count("Image", opcode);
                if (opcode is 10 or 3 && length > 58)
                {
                    ulong imageBase = *(ulong*)data;
                    ulong size = *(ulong*)(data + 8);
                    uint pid = *(uint*)(data + 16);
                    uint timeDateStamp = *(uint*)(data + 24);
                    if (pid == 0 || pid == TargetPid || imageBase >= KernelBase)
                    {
                        if (imageBase >= KernelBase)
                            KernelImagePids[pid] = KernelImagePids.GetValueOrDefault(pid) + 1;
                        string file = new((char*)(data + 56), 0, (length - 56) / 2);
                        int nul = file.IndexOf('\0');
                        Images.Add((imageBase, size, timeDateStamp, nul >= 0 ? file[..nul] : file));
                    }
                }
            }
            else if (provider == StackWalkGuid)
            {
                Count("StackWalk", opcode);
                if (opcode == 32 && length >= 24)
                    OnStack(r->ProcessorNumber, *(long*)data, *(uint*)(data + 8), *(uint*)(data + 12), (ulong*)(data + 16), (length - 16) / 8);
            }
            else
            {
                Count(provider.ToString(), opcode);
            }
        }

        private void Count(string provider, byte opcode)
        {
            string key = provider + "/" + opcode;
            OpcodeCounts[key] = OpcodeCounts.GetValueOrDefault(key) + 1;
        }

        private uint Owner(uint tid, uint headerPid) =>
            _threadOwner.TryGetValue(tid, out uint pid) ? pid : headerPid;

        private void OnSyscall(uint tid, uint headerPid, long ts, ulong address)
        {
            if (Owner(tid, headerPid) != TargetPid)
                return;

            TargetSyscalls++;
            TargetThreads.Add(tid);
            SyscallByAddress[address] = SyscallByAddress.GetValueOrDefault(address) + 1;
            SyscallByThread[tid] = SyscallByThread.GetValueOrDefault(tid) + 1;
            SyscallByThreadAddress[(tid, address)] = SyscallByThreadAddress.GetValueOrDefault((tid, address)) + 1;
            if (_pendingSyscall.Count < 2_000_000)
                _pendingSyscall[(tid, ts)] = address;
        }

        private void OnCSwitch(uint newTid, uint oldTid, sbyte waitReason, sbyte oldState)
        {
            CSwitchEvents++;
            if (_threadOwner.GetValueOrDefault(newTid, uint.MaxValue) == TargetPid)
            {
                TargetSwitchIn++;
                SwitchInByThread[newTid] = SwitchInByThread.GetValueOrDefault(newTid) + 1;
            }

            if (_threadOwner.GetValueOrDefault(oldTid, uint.MaxValue) == TargetPid)
            {
                TargetSwitchOut++;
                StateOut[oldState] = StateOut.GetValueOrDefault(oldState) + 1;
                if (oldState == 5)
                {
                    OutVoluntary++;
                    WaitReasonOut[waitReason] = WaitReasonOut.GetValueOrDefault(waitReason) + 1;
                    WaitReasonByThread[(oldTid, waitReason)] = WaitReasonByThread.GetValueOrDefault((oldTid, waitReason)) + 1;
                }
                else if (oldState == 1)
                {
                    OutPreempted++;
                    PreemptedByThread[oldTid] = PreemptedByThread.GetValueOrDefault(oldTid) + 1;
                }
                else
                {
                    OutOther++;
                }
            }
        }

        private void OnStack(byte cpu, long eventTs, uint pid, uint tid, ulong* frames, int count)
        {
            StackEvents++;
            if (pid != TargetPid)
                return;

            TargetStacks++;
            ulong syscall;
            if (_lastSyscall[cpu].Ts == eventTs)
            {
                syscall = _lastSyscall[cpu].Address;
                StackSyscallByAddress[syscall] = StackSyscallByAddress.GetValueOrDefault(syscall) + 1;
                if (_pendingSyscall.ContainsKey((tid, eventTs)))
                    StackAgreesWithCSwitch++;
            }
            else if (!_pendingSyscall.TryGetValue((tid, eventTs), out syscall))
            {
                return;
            }

            _pendingSyscall.Remove((tid, eventTs));
            MatchedStacks++;
            // [0, UserFrames): en içteki kullanıcı modu çerçeveleri; [UserFrames, ...): en içteki çekirdek çerçeveleri
            var path = new ulong[UserFrames + KernelFrames];
            int n = 0, k = 0;
            for (int i = 0; i < count; i++)
            {
                if (frames[i] == 0)
                    continue;
                if (frames[i] < KernelBase)
                {
                    if (n < UserFrames)
                        path[n++] = frames[i];
                }
                else if (k < KernelFrames)
                {
                    path[UserFrames + k++] = frames[i];
                }
            }

            var key = new StackKey(syscall, path);
            StackPaths[key] = StackPaths.GetValueOrDefault(key) + 1;
        }
    }

    internal readonly struct StackKey(ulong syscall, ulong[] frames) : IEquatable<StackKey>
    {
        public ulong Syscall { get; } = syscall;
        public ulong[] Frames { get; } = frames;

        public bool Equals(StackKey other) => Syscall == other.Syscall && Frames.AsSpan().SequenceEqual(other.Frames);
        public override bool Equals(object? obj) => obj is StackKey k && Equals(k);

        public override int GetHashCode()
        {
            var h = new HashCode();
            h.Add(Syscall);
            foreach (ulong f in Frames)
                h.Add(f);
            return h.ToHashCode();
        }
    }
}
