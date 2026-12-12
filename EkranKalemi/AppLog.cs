using System.IO;

namespace EkranKalemi;

/// <summary>
/// Teknik bilgileri ekranda göstermek yerine dosyaya yazar.
/// Konum: %LOCALAPPDATA%\EkranKalemi\ekran-kalemi.log (512 KB'ı geçince .old.log olarak devredilir).
/// </summary>
internal static class AppLog
{
    private const long MaxBytes = 512 * 1024;
    private static readonly object Gate = new();

    public static string FilePath { get; } = BuildPath();

    public static void Info(string message) => Write("INFO ", message);

    public static void Warn(string message) => Write("WARN ", message);

    public static void Error(string message, Exception? exception = null) =>
        Write("ERROR", exception == null ? message : $"{message} | {exception}");

    private static string BuildPath()
    {
        string folder = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "EkranKalemi");
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch
        {
            // Günlük yazılamazsa uygulama yine de çalışmalı.
        }

        return System.IO.Path.Combine(folder, "ekran-kalemi.log");
    }

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > MaxBytes)
                    File.Move(FilePath, FilePath + ".old.log", overwrite: true);

                File.AppendAllText(
                    FilePath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Günlükleme hiçbir zaman uygulamayı durdurmamalı.
        }
    }
}
