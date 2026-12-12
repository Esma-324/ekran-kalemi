# C12 Ekran Kalemi - SENTETİK girdi üreticisi (ölçüm senaryoları için).
# Bu betikle üretilen girdiler gerçek kullanıcı/kalem girdisi DEĞİLDİR; raporda "sentetik" olarak işaretlenir.
#  - Kalem: user32!InjectSyntheticPointerInput (PT_PEN, basınç maskesiyle) -> uygulamaya WM_POINTER olarak ulaşır
#  - Kısayol: keybd_event (Ctrl+Alt+P / T / C) -> RegisterHotKey üzerinden WM_HOTKEY
#  - Fare: SetCursorPos (tıklama yok)
# Kullanım:  . .\Senaryo-Girdi.ps1 ; [SentetikGirdi]::Ciz(8, $false)
Add-Type -TypeDefinition @'
using System; using System.Diagnostics; using System.Runtime.InteropServices; using System.Threading;
public static class SentetikGirdi {
 [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
 [DllImport("user32.dll")] static extern IntPtr CreateSyntheticPointerDevice(int type, uint max, int mode);
 [DllImport("user32.dll", SetLastError=true)] static extern bool InjectSyntheticPointerInput(IntPtr dev, IntPtr info, uint count);
 [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
 [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
 [DllImport("kernel32.dll", SetLastError=true)] static extern IntPtr CreateWaitableTimerExW(IntPtr attr, IntPtr name, uint flags, uint access);
 [DllImport("kernel32.dll")] static extern bool SetWaitableTimer(IntPtr timer, ref long due, int period, IntPtr cb, IntPtr arg, bool resume);
 [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
 static IntPtr dev; static readonly IntPtr buf = Marshal.AllocHGlobal(128);
 static IntPtr timer;
 public static int Hata;

 // Thread.Sleep varsayılan ~15,6 ms zamanlayıcı çözünürlüğüne yuvarlanır (penceresiz süreçlerde timeBeginPeriod
 // da garanti edilmez). CREATE_WAITABLE_TIMER_HIGH_RESOLUTION (Windows 10 1803+) ile milisaniye altı bekleme.
 public static void Bekle(int ms) {
  if (timer == IntPtr.Zero) timer = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, 0x2, 0x1F0003);
  if (timer == IntPtr.Zero) { Thread.Sleep(ms); return; }
  long due = -10000L * ms; SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false); WaitForSingleObject(timer, 0xFFFFFFFF);
 }

 // POINTER_TYPE_INFO(PT_PEN) + POINTER_PEN_INFO: flags, konum, basınç (0..1024), penMask=1 (PRESSURE)
 static void Send(uint flags, int x, int y, uint pressure) {
  for (int i=0;i<128;i+=4) Marshal.WriteInt32(buf,i,0);
  Marshal.WriteInt32(buf,0,3); Marshal.WriteInt32(buf,8,3); Marshal.WriteInt32(buf,12,9);
  Marshal.WriteInt32(buf,8+12,(int)flags);
  Marshal.WriteInt32(buf,8+32,x); Marshal.WriteInt32(buf,8+36,y);
  Marshal.WriteInt32(buf,108,1); Marshal.WriteInt32(buf,112,(int)pressure);
  if(!InjectSyntheticPointerInput(dev, buf, 1)) Hata++;
 }
 static void Ensure() { SetProcessDPIAware(); if (dev == IntPtr.Zero) dev = CreateSyntheticPointerDevice(3, 1, 1); }

 public static void Tus(params byte[] k) { foreach(var v in k) keybd_event(v,0,0,UIntPtr.Zero); Array.Reverse(k); foreach(var v in k) keybd_event(v,0,2,UIntPtr.Zero); }
 public static void KalemModu()  { Tus(0x11,0x12,0x50); Thread.Sleep(400); }   // Ctrl+Alt+P
 public static void ImlecModu()  { Tus(0x11,0x12,0x54); Thread.Sleep(400); }   // Ctrl+Alt+T
 public static void Temizle()    { Tus(0x11,0x12,0x43); Thread.Sleep(300); }   // Ctrl+Alt+C

 // Tek vuruş: n nokta, noktalar arası 'aralikMs', basınç 80..950 arasında değişir.
 static void Vurus(int x0, int y0, int x1, int y1, int n, int aralikMs, bool ilk) {
  Send(ilk ? 0x12017u : 0x12016u, x0, y0, 80); Bekle(aralikMs);
  for (int i=1;i<=n;i++){
   uint p = (uint)(80 + 870 * (0.5 - 0.5*Math.Cos(Math.PI*2*i/n)));
   Send(0x22016, x0+(x1-x0)*i/n, y0+(y1-y0)*i/n, p); Bekle(aralikMs);
  }
  Send(0x42002, x1, y1, 80);
 }

 // yogun=false: 40 noktalı vuruş, 8 ms aralık (~125 Hz), vuruşlar arası 300 ms ara (normal yazı temposu)
 // yogun=true : 80 noktalı vuruş, 4 ms aralık (~250 Hz), arasız sürekli zikzak (yoğun çizim)
 public static int Ciz(double saniye, bool yogun) {
  Ensure(); var sw = Stopwatch.StartNew(); int k = 0; bool ilk = true;
  while (sw.Elapsed.TotalSeconds < saniye) {
   int y = 260 + (k % 12) * 45;
   if (yogun) Vurus(450 + (k%2)*700, y, 1150 - (k%2)*700, y + 40, 80, 4, ilk);
   else { Vurus(450, y, 1150, y + 20, 40, 8, ilk); Thread.Sleep(300); }
   ilk = false; k++;
  }
  return k;
 }

 // Tıklama geçirgen mod senaryosu: imleç ekranda daire çizer (tıklama YOK).
 public static void FareGezdir(double saniye) {
  SetProcessDPIAware(); var sw = Stopwatch.StartNew(); double a = 0;
  while (sw.Elapsed.TotalSeconds < saniye) { SetCursorPos(800 + (int)(250*Math.Cos(a)), 520 + (int)(180*Math.Sin(a))); a += 0.08; Bekle(8); }
 }
}
'@
