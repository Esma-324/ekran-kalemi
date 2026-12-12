using System.Runtime.InteropServices;

namespace EkranKalemi;

internal sealed class GlobalHotkeys : IDisposable
{
    public const int IdPen = 1;
    public const int IdClickThrough = 2;
    public const int IdClear = 3;
    public const int IdExit = 4;
    public const int IdDiagnostics = 5;

    private readonly IntPtr _hwnd;
    private readonly List<int> _registeredIds = [];
    private readonly List<string> _errors = [];

    public GlobalHotkeys(IntPtr hwnd)
    {
        _hwnd = hwnd;
    }

    public IReadOnlyList<string> Errors => _errors;

    public bool AllRegistered => _errors.Count == 0;

    public void RegisterAll()
    {
        TryRegister(IdPen, 0x50, "Ctrl+Alt+P");
        TryRegister(IdClickThrough, 0x54, "Ctrl+Alt+T");
        TryRegister(IdClear, 0x43, "Ctrl+Alt+C");
        TryRegister(IdExit, 0x51, "Ctrl+Alt+Q");
        TryRegister(IdDiagnostics, 0x44, "Ctrl+Alt+D");
    }

    public void Dispose()
    {
        foreach (int id in _registeredIds)
            NativeMethods.UnregisterHotKey(_hwnd, id);

        _registeredIds.Clear();
    }

    private void TryRegister(int id, uint virtualKey, string name)
    {
        uint modifiers = NativeMethods.ModControl | NativeMethods.ModAlt | NativeMethods.ModNoRepeat;
        if (NativeMethods.RegisterHotKey(_hwnd, id, modifiers, virtualKey))
        {
            _registeredIds.Add(id);
            return;
        }

        int error = Marshal.GetLastWin32Error();
        _errors.Add($"{name} kaydedilemedi. Win32 hata {error}: {Describe(error)}");
    }

    private static string Describe(int error) => error switch
    {
        1409 => "bu kısayol başka bir programda kullanılıyor",
        5 => "erişim engellendi",
        _ => "RegisterHotKey başarısız"
    };
}
