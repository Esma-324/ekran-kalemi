namespace OlcumAraci;

/// <summary>
/// C12 Ekran Kalemi işletim sistemi analizi için ölçüm/çözümleme aracı. NuGet kullanmaz.
///   cpu   : GetProcessTimes + QueryProcessCycleTime + NtQuerySystemInformation (yönetici gerekmez)
///   etl   : WPR ile alınmış çekirdek ETL dosyasını çözümler (system call, context switch, yığın)
///   stubs : ntdll.dll / win32u.dll içindeki syscall saplamalarını ve bunları içe aktaran DLL'leri bulur
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.WriteLine("Kullanım:");
            Console.WriteLine("  OlcumAraci cpu   --pid N --sure SANIYE --senaryo AD --cikti dosya.csv [--etiket METIN]");
            Console.WriteLine("  OlcumAraci etl   --dosya iz.etl --pid N --senaryo AD --cikti klasor --semboller klasor [--ilk 10]");
            Console.WriteLine("  OlcumAraci stubs --adlar NtA,NtUserB --pid N --cikti dosya.csv");
            Console.WriteLine("  OlcumAraci importlar --dosya modul.sys [--filtre METIN]");
            return 1;
        }

        Dictionary<string, string> options = ParseOptions(args.Skip(1));
        try
        {
            return args[0] switch
            {
                "cpu" => CpuCommand.Run(options),
                "etl" => EtlCommand.Run(options),
                "stubs" => StubCommand.Run(options),
                "importlar" => ListImports(options),
                _ => throw new ArgumentException("Bilinmeyen komut: " + args[0])
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("HATA: " + ex);
            return 2;
        }
    }

    private static int ListImports(Dictionary<string, string> options)
    {
        string filter = options.GetValueOrDefault("filtre") ?? "";
        var pe = new PeFile(options.Require("dosya"));
        var allExports = pe.Exports();
        var exports = allExports.Keys.Where(k => k.Contains(filter, StringComparison.OrdinalIgnoreCase)).OrderBy(k => k).ToList();
        Console.WriteLine($"export: filtreye uyan {exports.Count}");
        foreach (string name in exports.Take(8))
            Console.WriteLine("    " + name + (pe.Forwarder(allExports[name]) is string target
                ? "  -> yönlendirme: " + target
                : "  ilk baytlar: " + Convert.ToHexString(pe.Bytes(allExports[name], 16))));

        var imports = pe.Imports();
        foreach (var group in imports.GroupBy(i => i.Dll).OrderBy(g => g.Key))
        {
            var matches = group.Where(i => i.Function.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
            Console.WriteLine($"{group.Key}: {group.Count()} içe aktarma, filtreye uyan {matches.Count}");
            foreach (var (_, function) in matches.OrderBy(i => i.Function).Take(8))
                Console.WriteLine("    " + function);
        }

        return 0;
    }

    private static Dictionary<string, string> ParseOptions(IEnumerable<string> args)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? key = null;
        foreach (string arg in args)
        {
            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                key = arg[2..];
                result[key] = "";
            }
            else if (key != null)
            {
                result[key] = arg;
                key = null;
            }
        }

        return result;
    }

    internal static string Require(this Dictionary<string, string> options, string name) =>
        options.TryGetValue(name, out string? value) && value.Length > 0
            ? value
            : throw new ArgumentException($"--{name} gerekli");
}
