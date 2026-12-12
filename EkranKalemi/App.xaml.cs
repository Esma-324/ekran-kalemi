using System.Windows;

namespace EkranKalemi;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        AppLog.Info($"Uygulama başlıyor. Günlük: {AppLog.FilePath}");
        AppContext.TryGetSwitch("Switch.System.Windows.Input.Stylus.DisableStylusAndTouchSupport", out bool stylusOff);
        AppLog.Info($"WPF stylus/dokunma desteği kapalı mı: {stylusOff} (kapalıysa kalem girdisi WM_POINTER ile doğrudan okunur).");
        PerformanceMetrics.Initialize();
        DispatcherUnhandledException += (_, args) =>
            AppLog.Error("Yakalanmayan arayüz hatası", args.Exception);
        base.OnStartup(e);
    }
}
