using System.Runtime.InteropServices;

namespace OlcumAraci;

internal sealed record ModuleImage(ulong Base, ulong Size, uint TimeDateStamp, string DevicePath, string? FilePath)
{
    public string Name => System.IO.Path.GetFileName(FilePath ?? DevicePath);
    public bool Contains(ulong address) => address >= Base && address < Base + Size;
}

/// <summary>
/// Adresleri "modül!fonksiyon" adlarına çevirir. Windows ile gelen dbghelp.dll kullanılır; PDB dosyaları
/// Microsoft genel sembol sunucusundan (msdl.microsoft.com) PE dosyasındaki CodeView kimliğiyle indirilir.
/// PDB bulunamazsa dbghelp yalnızca dışa aktarılan adları kullanır; bu durumda ada "[export]" eklenir.
/// </summary>
internal sealed class Symbols : IDisposable
{
    private const int SymbolInfoSize = 88;
    private const int MaxName = 1024;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(15) };

    private readonly IntPtr _session = new(0x5C12);
    private readonly string _cacheDir;
    private readonly HashSet<ulong> _loaded = [];
    private readonly IntPtr _buffer = Marshal.AllocHGlobal(SymbolInfoSize + MaxName * 2);
    private readonly Dictionary<ulong, string> _cache = [];

    private readonly Func<string, bool> _downloadPdb;

    public Symbols(string cacheDir, Func<string, bool>? downloadPdb = null)
    {
        _downloadPdb = downloadPdb ?? (_ => true);
        _cacheDir = Path.GetFullPath(cacheDir);
        Directory.CreateDirectory(_cacheDir);
        Native.SymSetOptions(Native.SymoptUndname | Native.SymoptFailCriticalErrors | Native.SymoptNoPrompts);
        if (!Native.SymInitializeW(_session, _cacheDir, false))
            throw new InvalidOperationException("SymInitialize başarısız: " + Marshal.GetLastWin32Error());
    }

    public List<string> Log { get; } = [];

    public string Resolve(ulong address, IReadOnlyList<ModuleImage> modules)
    {
        if (_cache.TryGetValue(address, out string? cached))
            return cached;

        ModuleImage? module = modules.FirstOrDefault(m => m.Contains(address));
        string result;
        if (module == null)
        {
            result = address >= 0xFFFF800000000000UL ? $"[çekirdek 0x{address:X}]" : "[yönetilen/JIT kod veya bilinmeyen]";
        }
        else
        {
            Load(module);
            Marshal.WriteInt32(_buffer, 0, SymbolInfoSize);
            Marshal.WriteInt32(_buffer, 80, MaxName);
            if (Native.SymFromAddrW(_session, address, out ulong displacement, _buffer))
            {
                uint flags = (uint)Marshal.ReadInt32(_buffer, 40);
                int length = Marshal.ReadInt32(_buffer, 76);
                string name = Marshal.PtrToStringUni(_buffer + 84, length);
                string moduleName = System.IO.Path.GetFileNameWithoutExtension(module.Name);
                // Yalnızca export tablosu varken uzak bir export adı yanıltıcıdır; o durumda modül+ofset yazılır.
                result = (flags & Native.SymflagExport) == 0
                    ? $"{moduleName}!{name}" + (displacement > 0x4000 ? $"+0x{displacement:X}" : "")
                    : displacement <= 0x400
                        ? $"{moduleName}!{name}+0x{displacement:X} [export]"
                        : $"{module.Name}+0x{address - module.Base:X} [sembolsüz]";
            }
            else
            {
                result = $"{module.Name}+0x{address - module.Base:X}";
            }
        }

        _cache[address] = result;
        return result;
    }

    public void Dispose()
    {
        Native.SymCleanup(_session);
        Marshal.FreeHGlobal(_buffer);
    }

    private void Load(ModuleImage module)
    {
        if (!_loaded.Add(module.Base) || module.FilePath == null || !File.Exists(module.FilePath))
            return;

        if (_downloadPdb(module.Name))
            EnsurePdb(module.FilePath);
        ulong loaded = Native.SymLoadModuleExW(_session, IntPtr.Zero, module.FilePath, null, module.Base, (uint)module.Size, IntPtr.Zero, 0);
        if (loaded == 0 && Marshal.GetLastWin32Error() != 0)
            Log.Add($"SymLoadModuleEx başarısız: {module.FilePath} (hata {Marshal.GetLastWin32Error()})");
    }

    private void EnsurePdb(string imagePath)
    {
        try
        {
            var codeView = new PeFile(imagePath).CodeView();
            if (codeView is not (string pdb, string key))
            {
                Log.Add($"CodeView yok: {imagePath}");
                return;
            }

            string target = Path.Combine(_cacheDir, pdb);
            string keyFile = target + ".anahtar";
            if (File.Exists(target) && File.Exists(keyFile) && File.ReadAllText(keyFile) == key)
                return;

            string url = $"https://msdl.microsoft.com/download/symbols/{pdb}/{key}/{pdb}";
            using HttpResponseMessage response = Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
            {
                Log.Add($"PDB indirilemedi ({(int)response.StatusCode}): {url}");
                return;
            }

            using (FileStream file = File.Create(target))
                response.Content.ReadAsStream().CopyTo(file);
            File.WriteAllText(keyFile, key);
            Log.Add($"PDB indirildi: {pdb} ({new FileInfo(target).Length / 1024} KB) <- {imagePath}");
        }
        catch (Exception ex)
        {
            Log.Add($"PDB hatası {imagePath}: {ex.Message}");
        }
    }

    /// <summary>"\Device\HarddiskVolumeN\..." ve "\SystemRoot\..." yollarını sürücü harfli yola çevirir.</summary>
    public static Func<string, string?> PathMapper()
    {
        var devices = new List<(string Device, string Drive)>();
        var buffer = new char[1024];
        foreach (string drive in Environment.GetLogicalDrives())
        {
            string letter = drive.TrimEnd('\\');
            uint n = Native.QueryDosDeviceW(letter, buffer, buffer.Length);
            if (n > 0)
                devices.Add((new string(buffer, 0, Array.IndexOf(buffer, '\0')), letter));
        }

        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return devicePath =>
        {
            if (devicePath.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
                return Path.Combine(windows, devicePath[12..]);
            if (devicePath.StartsWith(@"\??\", StringComparison.Ordinal))
                return devicePath[4..];
            foreach ((string device, string drive) in devices)
            {
                if (devicePath.StartsWith(device + @"\", StringComparison.OrdinalIgnoreCase))
                    return drive + devicePath[device.Length..];
            }

            return devicePath.Length > 2 && devicePath[1] == ':' ? devicePath : null;
        };
    }
}
