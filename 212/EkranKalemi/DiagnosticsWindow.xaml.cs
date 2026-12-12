using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using PD = EkranKalemi.PointerDiagnostics;

namespace EkranKalemi;

/// <summary>
/// Geçici kalem tanılama paneli. Tıklamaları engellemez (WS_EX_TRANSPARENT), odağı almaz.
/// Yalnızca açıkken 10 Hz yenilenir; kapatılınca zamanlayıcı durur.
/// </summary>
public partial class DiagnosticsWindow : Window
{
    private readonly DispatcherTimer _timer;

    public DiagnosticsWindow()
    {
        InitializeComponent();
        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _timer.Tick += (_, _) => Refresh();
        IsVisibleChanged += (_, e) =>
        {
            PD.Enabled = (bool)e.NewValue;
            if (PD.Enabled)
            {
                Refresh();
                _timer.Start();
            }
            else
            {
                _timer.Stop();
            }
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        OverlayStyles.SetNoActivate(hwnd);
        OverlayStyles.SetClickThrough(hwnd, true);

        Rect area = SystemParameters.WorkArea;
        Left = area.Left + 12;
        Top = area.Bottom - 300;
    }

    private void Refresh()
    {
        string kind = PD.LastKind switch
        {
            PointerKind.Pen => "KALEM",
            PointerKind.Touch => "DOKUNMA",
            _ => "-"
        };

        LiveText.Text =
            $"Son mesaj      : {PD.LastMessage}\n"
            + $"Aygıt türü     : {kind}\n"
            + $"Temas          : {(PD.LastInContact ? "evet" : "hayır")}\n"
            + $"Ham basınç     : {PD.LastRawPressure} / 1024\n"
            + $"PRESSURE maske : {(PD.LastMaskHasPressure ? "VAR" : "YOK")} (penMask=0x{PD.LastPenMask:X})\n"
            + $"Çizgi kalınlığı: {PD.LastWidth:0.0} px";

        PressureBar.Width = Math.Clamp(PD.LastRawPressure / 1024.0, 0, 1) * (360 - 20 - 2);

        if (PD.ToolIsCursor)
        {
            VerdictText.Foreground = Brushes.Orange;
            VerdictText.Text = "Araç şu an İMLEÇ: çizim penceresi geçirgen, kalem mesajı almaz. Araç çubuğundan KALEM'i seçin.";
        }
        else if (PD.PenMessages == 0)
        {
            VerdictText.Foreground = Brushes.Orange;
            VerdictText.Text = "Henüz KALEM WM_POINTER mesajı gelmedi. Kalemi ekrana yaklaştırıp çizin.";
        }
        else if (!PD.ContactSeen)
        {
            VerdictText.Foreground = Brushes.Orange;
            VerdictText.Text = "Kalem algılandı (havada). Basıncı görmek için ekrana dokunup çizin.";
        }
        else if (PD.ContactPressureUsable)
        {
            VerdictText.Foreground = Brushes.LightGreen;
            VerdictText.Text = "Gerçek basınç verisi VAR: çizgi kalınlığı buna bağlı.";
        }
        else
        {
            VerdictText.Foreground = Brushes.OrangeRed;
            VerdictText.Text = PD.ContactMaskHasPressure
                ? "Temas sırasında basınç değeri 0: basınç kullanılmıyor, sabit kalınlık."
                : "Temas sırasında aygıt basınç bildirmiyor (maske yok): sabit kalınlık. Sahte basınç üretilmez.";
        }

        string session = PD.SessionMinRaw == uint.MaxValue ? "-" : $"{PD.SessionMinRaw}..{PD.SessionMaxRaw}";
        StatsText.Text =
            $"Kalem mesajı: {PD.PenMessages}  Dokunma: {PD.TouchMessages}  Fare olayı: {PD.MouseEvents}\n"
            + $"Oturum ham basınç aralığı: {session}\n"
            + $"Son vuruş: {PD.LastStrokeSummary}";
    }
}
