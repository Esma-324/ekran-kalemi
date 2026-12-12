using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace OlcumAraci;

/// <summary>
/// Statik kanıt: verilen Nt*/NtUser*/NtGdi* adlarının kullanıcı modundaki syscall saplamalarını
/// (ntdll.dll / win32u.dll) bulur, saplamadaki syscall numarasını ve "syscall" komutunu doğrular,
/// hedef süreçte yüklü DLL'lerden hangilerinin bu saplamayı içe aktardığını listeler.
/// </summary>
internal static class StubCommand
{
    public static int Run(Dictionary<string, string> options)
    {
        string[] names = options.Require("adlar").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        int pid = int.Parse(options.Require("pid"), CultureInfo.InvariantCulture);
        string csvPath = options.Require("cikti");

        string system = Environment.SystemDirectory;
        var stubModules = new[] { Path.Combine(system, "ntdll.dll"), Path.Combine(system, "win32u.dll") }
            .Select(p => (Path: p, Pe: new PeFile(p), Exports: new PeFile(p).Exports()))
            .ToList();

        var loaded = new List<(string Name, HashSet<(string Dll, string Function)> Imports)>();
        foreach (ProcessModule module in Process.GetProcessById(pid).Modules)
        {
            try
            {
                loaded.Add((module.ModuleName, new PeFile(module.FileName).Imports()));
            }
            catch
            {
                // Yönetilen veya PE32+ olmayan modüller atlanır.
            }
        }

        // Çekirdek tarafı statik kanıt: win32k.sys "__win32kstub_<ad>" giriş saplamasını dışa aktarır; servisi
        // uygulayan modül (win32kfull.sys / win32kbase.sys / dxgkrnl.sys / ntoskrnl.exe) aynı adı dışa aktarır.
        string drivers = Path.Combine(system, "drivers");
        var win32kExports = new PeFile(Path.Combine(system, "win32k.sys")).Exports();
        var kernelModules = new[]
            {
                Path.Combine(system, "win32kfull.sys"), Path.Combine(system, "win32kbase.sys"),
                Path.Combine(drivers, "dxgkrnl.sys"), Path.Combine(system, "ntoskrnl.exe")
            }
            .Select(p => (Name: Path.GetFileName(p), Exports: new PeFile(p).Exports()))
            .ToList();

        var csv = new StringBuilder("ad;saplama_modulu;syscall_numarasi;syscall_komutu;ice_aktaran_yuklu_moduller;win32k_sys_saplamasi;ayni_adi_disa_aktaran_cekirdek_modulu\n");
        foreach (string name in names)
        {
            string lookup = name.Contains('!') ? name[(name.IndexOf('!') + 1)..] : name;
            lookup = lookup.Split(' ')[0];
            if (lookup.StartsWith("Zw", StringComparison.Ordinal))
                lookup = "Nt" + lookup[2..];

            var stub = stubModules.FirstOrDefault(m => m.Exports.ContainsKey(lookup));
            if (stub.Pe == null)
            {
                csv.AppendLine($"{name};(kullanıcı modu saplaması bulunamadı);;;");
                Console.WriteLine($"{name,-40} saplama yok");
                continue;
            }

            (int? number, bool hasSyscall) = stub.Pe.SyscallStub(stub.Exports[lookup]);
            string dll = Path.GetFileName(stub.Path).ToLowerInvariant();
            string importers = string.Join(", ", loaded
                .Where(m => m.Imports.Contains((dll, lookup)))
                .Select(m => m.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase));

            string numberText = number is int n ? $"0x{n:X4} ({n})" : "(kalıp eşleşmedi)";
            string win32kStub = win32kExports.ContainsKey("__win32kstub_" + lookup) ? "win32k.sys!__win32kstub_" + lookup : "";
            string kernelTarget = string.Join(", ", kernelModules.Where(m => m.Exports.ContainsKey(lookup)).Select(m => m.Name + "!" + lookup));
            csv.AppendLine($"{name};{dll}!{lookup};{numberText};{(hasSyscall ? "var" : "yok")};{importers};{win32kStub};{kernelTarget}");
            Console.WriteLine($"{name,-40} {dll}  {numberText}  0F05={(hasSyscall ? "var" : "yok")}  win32k-saplama={(win32kStub.Length > 0 ? "var" : "yok")}  uygulayan: {(kernelTarget.Length > 0 ? kernelTarget : "(dışa aktarılmıyor)")}");
        }

        File.WriteAllText(csvPath, csv.ToString(), new UTF8Encoding(true));
        return 0;
    }
}
