# C12 Ekran Kalemi - çekirdek ETW izlemesi (YÖNETİCİ olarak çalıştırılır; yalnızca wpr.exe yetki ister).
# Ekran Kalemi uygulaması normal (yönetici olmayan) yetkide çalışmaya devam eder.
# Senaryolar (girdiler SENTETİK): bos (imleç modu, girdi yok), cizim (kalem modu, ~118 Hz sentetik kalem),
# gecirgen (imleç/tıklama geçirgen mod, imleç hareketi), cizim_yigin (system call yığınlarıyla kısa çizim).
param(
    [Parameter(Mandatory)] [string]$Klasor,     # ETL ve günlük klasörü
    [int]$Sure = 8,
    [int]$YiginSure = 2
)

New-Item -ItemType Directory -Force $Klasor | Out-Null
$profilDosyasi = Join-Path $Klasor "EkranKalemiSyscall.wprp"
Copy-Item (Join-Path $PSScriptRoot "EkranKalemiSyscall.wprp") $profilDosyasi -Force
Start-Transcript -Path (Join-Path $Klasor "izleme_gunlugu.txt") -Force | Out-Null
. (Join-Path $PSScriptRoot "Senaryo-Girdi.ps1")

function Izle([string]$Ad, [string]$ProfilAdi, [int]$Saniye, [scriptblock]$Hazirlik, [scriptblock]$Etkinlik) {
    & $Hazirlik
    Start-Sleep -Milliseconds 1200
    Write-Host "[$(Get-Date -Format HH:mm:ss.fff)] $Ad : wpr -start $ProfilAdi"
    wpr -start "$profilDosyasi!$ProfilAdi" -filemode
    if ($LASTEXITCODE -ne 0) { Write-Host "  wpr -start başarısız ($LASTEXITCODE)"; cmd /c "wpr -cancel >nul 2>&1"; return }
    $bas = Get-Date
    & $Etkinlik $Saniye
    $bit = Get-Date
    Write-Host "[$(Get-Date -Format HH:mm:ss.fff)] $Ad : etkinlik $([int]($bit - $bas).TotalMilliseconds) ms; wpr -stop"
    wpr -stop (Join-Path $Klasor "$Ad.etl") "C12 Ekran Kalemi $Ad" -skipPdbGen
    Write-Host "  çıkış kodu $LASTEXITCODE; başlangıç $($bas.ToString('HH:mm:ss.fff')) bitiş $($bit.ToString('HH:mm:ss.fff'))"
}

try {
    cmd /c "wpr -cancel >nul 2>&1"
    $hedef = Get-Process EkranKalemi | Select-Object -First 1
    Write-Host "Hedef EkranKalemi PID $($hedef.Id); bu betik yönetici: $(([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole('Administrators'))"

    Izle "bos" "EkranKalemiSyscall" $Sure { [SentetikGirdi]::ImlecModu(); [SentetikGirdi]::Temizle() } { param($s) Start-Sleep -Seconds $s }
    Izle "cizim" "EkranKalemiSyscall" $Sure { [SentetikGirdi]::ImlecModu(); [SentetikGirdi]::Temizle(); [SentetikGirdi]::KalemModu() } { param($s) $n = [SentetikGirdi]::Ciz($s, $false); Write-Host "  $n sentetik vuruş" }
    Izle "gecirgen" "EkranKalemiSyscall" $Sure { [SentetikGirdi]::Temizle(); [SentetikGirdi]::ImlecModu() } { param($s) [SentetikGirdi]::FareGezdir($s) }
    Izle "cizim_yigin" "EkranKalemiSyscallStacks" $YiginSure { [SentetikGirdi]::ImlecModu(); [SentetikGirdi]::Temizle(); [SentetikGirdi]::KalemModu() } { param($s) $n = [SentetikGirdi]::Ciz($s, $false); Write-Host "  $n sentetik vuruş" }
}
finally {
    cmd /c "wpr -cancel >nul 2>&1"
    [SentetikGirdi]::Temizle(); [SentetikGirdi]::ImlecModu()
    Write-Host "wpr oturum durumu:"; wpr -status
    Stop-Transcript | Out-Null
    Set-Content -Path (Join-Path $Klasor "BITTI.txt") -Value (Get-Date -Format o)
}
