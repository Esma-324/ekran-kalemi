using System.Text;

namespace OlcumAraci;

/// <summary>Diskteki PE32+ dosyasını okuyan küçük yardımcı: dışa aktarımlar, içe aktarımlar, CodeView (PDB) kimliği.</summary>
internal sealed class PeFile
{
    private readonly byte[] _data;
    private readonly List<(uint Va, uint VSize, uint Raw, uint RawSize)> _sections = [];
    private readonly int _dataDirs;

    public PeFile(string path)
    {
        Path = path;
        _data = File.ReadAllBytes(path);
        int pe = BitConverter.ToInt32(_data, 0x3C);
        if (BitConverter.ToUInt32(_data, pe) != 0x00004550)
            throw new InvalidDataException("PE imzası yok: " + path);

        int sectionCount = BitConverter.ToUInt16(_data, pe + 6);
        int optionalSize = BitConverter.ToUInt16(_data, pe + 20);
        int optional = pe + 24;
        if (BitConverter.ToUInt16(_data, optional) != 0x20B)
            throw new InvalidDataException("PE32+ değil: " + path);

        _dataDirs = optional + 112;
        TimeDateStamp = BitConverter.ToUInt32(_data, pe + 8);
        ImageSize = BitConverter.ToUInt32(_data, optional + 56);
        int sections = optional + optionalSize;
        for (int i = 0; i < sectionCount; i++)
        {
            int s = sections + i * 40;
            _sections.Add((BitConverter.ToUInt32(_data, s + 12), BitConverter.ToUInt32(_data, s + 8),
                BitConverter.ToUInt32(_data, s + 20), BitConverter.ToUInt32(_data, s + 16)));
        }
    }

    public string Path { get; }
    public uint TimeDateStamp { get; }
    public uint ImageSize { get; }

    public Dictionary<string, uint> Exports()
    {
        var result = new Dictionary<string, uint>(StringComparer.Ordinal);
        (uint rva, _) = Directory(0);
        if (rva == 0)
            return result;

        int dir = Offset(rva);
        int names = (int)BitConverter.ToUInt32(_data, dir + 24);
        int functions = Offset(BitConverter.ToUInt32(_data, dir + 28));
        int nameTable = Offset(BitConverter.ToUInt32(_data, dir + 32));
        int ordinals = Offset(BitConverter.ToUInt32(_data, dir + 36));
        for (int i = 0; i < names; i++)
        {
            string name = ReadAscii(Offset(BitConverter.ToUInt32(_data, nameTable + i * 4)));
            int ordinal = BitConverter.ToUInt16(_data, ordinals + i * 2);
            result[name] = BitConverter.ToUInt32(_data, functions + ordinal * 4);
        }

        return result;
    }

    public byte[] Bytes(uint rva, int count)
    {
        int o = Offset(rva);
        return o < 0 ? [] : _data.AsSpan(o, Math.Min(count, _data.Length - o)).ToArray();
    }

    // Bu x64 Zw biçimi KiServiceLinkage adresini RIP tabanlı LEA ile yükler.
    // Üç bağımsız saplama aynı hedefi göstermedikçe adresi kullanma.
    public uint? ZwLinkageRva()
    {
        ReadOnlySpan<byte> prefix = [0x48, 0x8B, 0xC4, 0xFA, 0x48, 0x83, 0xEC, 0x10, 0x50, 0x9C,
            0x6A, 0x10, 0x48, 0x8D, 0x05];
        Dictionary<string, uint> exports = Exports();
        uint? linkage = null;
        foreach (string name in new[] { "ZwClose", "ZwOpenProcess", "ZwQuerySystemInformation" })
        {
            if (!exports.TryGetValue(name, out uint rva))
                return null;
            ReadOnlySpan<byte> code = Bytes(rva, 20);
            if (code.Length != 20 || !code.StartsWith(prefix) || code[19] != 0x50)
                return null;

            uint target = unchecked((uint)(rva + 19L + BitConverter.ToInt32(code[15..19])));
            if (linkage.HasValue && linkage.Value != target)
                return null;
            linkage = target;
        }

        return linkage;
    }

    /// <summary>Export adresi export dizininin içindeyse kod değil yönlendirme metnidir (ör. "win32u.NtUserGetPointerType").</summary>
    public string? Forwarder(uint rva)
    {
        (uint dir, uint size) = Directory(0);
        return rva >= dir && rva < dir + size ? ReadAscii(Offset(rva)) : null;
    }

    /// <summary>Bir dışa aktarılmış fonksiyon "mov r10,rcx; mov eax,N" ile başlıyorsa N'yi (syscall numarası) döndürür.</summary>
    public (int? Number, bool HasSyscall) SyscallStub(uint rva)
    {
        int o = Offset(rva);
        if (o < 0 || o + 32 > _data.Length)
            return (null, false);

        int? number = _data[o] == 0x4C && _data[o + 1] == 0x8B && _data[o + 2] == 0xD1 && _data[o + 3] == 0xB8
            ? BitConverter.ToInt32(_data, o + 4)
            : null;
        bool syscall = false;
        for (int i = 0; i < 31; i++)
        {
            if (_data[o + i] == 0x0F && _data[o + i + 1] == 0x05)
            {
                syscall = true;
                break;
            }
        }

        return (number, syscall);
    }

    /// <summary>Normal ve gecikmeli içe aktarımlar: (DLL adı küçük harf, fonksiyon adı).</summary>
    public HashSet<(string Dll, string Function)> Imports()
    {
        var result = new HashSet<(string, string)>();
        (uint rva, _) = Directory(1);
        if (rva != 0)
        {
            for (int d = Offset(rva); BitConverter.ToUInt32(_data, d + 12) != 0; d += 20)
            {
                string dll = ReadAscii(Offset(BitConverter.ToUInt32(_data, d + 12))).ToLowerInvariant();
                uint thunks = BitConverter.ToUInt32(_data, d);
                if (thunks == 0)
                    thunks = BitConverter.ToUInt32(_data, d + 16);
                ReadThunks(dll, thunks, result);
            }
        }

        (uint delay, _) = Directory(13);
        if (delay != 0)
        {
            for (int d = Offset(delay); BitConverter.ToUInt32(_data, d + 4) != 0; d += 32)
            {
                string dll = ReadAscii(Offset(BitConverter.ToUInt32(_data, d + 4))).ToLowerInvariant();
                ReadThunks(dll, BitConverter.ToUInt32(_data, d + 16), result);
            }
        }

        return result;
    }

    /// <summary>CodeView RSDS kaydı: PDB adı, GUID ve yaş (Microsoft sembol sunucusu anahtarı).</summary>
    public (string Pdb, string Key)? CodeView()
    {
        (uint rva, uint size) = Directory(6);
        if (rva == 0)
            return null;

        int dir = Offset(rva);
        for (int i = 0; i + 28 <= size; i += 28)
        {
            if (BitConverter.ToUInt32(_data, dir + i + 12) != 2)
                continue;

            int raw = (int)BitConverter.ToUInt32(_data, dir + i + 24);
            if (BitConverter.ToUInt32(_data, raw) != 0x53445352)
                continue;

            var guid = new Guid(_data.AsSpan(raw + 4, 16));
            uint age = BitConverter.ToUInt32(_data, raw + 20);
            string pdb = System.IO.Path.GetFileName(ReadAscii(raw + 24));
            return (pdb, guid.ToString("N").ToUpperInvariant() + age.ToString("X"));
        }

        return null;
    }

    private void ReadThunks(string dll, uint rva, HashSet<(string, string)> result)
    {
        if (rva == 0)
            return;

        for (int t = Offset(rva); ; t += 8)
        {
            ulong thunk = BitConverter.ToUInt64(_data, t);
            if (thunk == 0)
                break;
            if ((thunk & 0x8000000000000000UL) != 0)
                continue;
            result.Add((dll, ReadAscii(Offset((uint)thunk) + 2)));
        }
    }

    private (uint Rva, uint Size) Directory(int index) =>
        (BitConverter.ToUInt32(_data, _dataDirs + index * 8), BitConverter.ToUInt32(_data, _dataDirs + index * 8 + 4));

    private int Offset(uint rva)
    {
        foreach (var s in _sections)
        {
            if (rva >= s.Va && rva < s.Va + Math.Max(s.VSize, s.RawSize))
                return (int)(rva - s.Va + s.Raw);
        }

        return -1;
    }

    private string ReadAscii(int offset)
    {
        int end = offset;
        while (end < _data.Length && _data[end] != 0)
            end++;
        return Encoding.ASCII.GetString(_data, offset, end - offset);
    }
}
