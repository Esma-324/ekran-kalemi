# C12 Ekran Kalemi - user/kernel CPU süresi ve context switch ölçümü (YÖNETİCİ GEREKMEZ).
# Ölçüm: OlcumAraci.exe cpu (GetProcessTimes, QueryProcessCycleTime, NtQuerySystemInformation).
# Girdi: Senaryo-Girdi.ps1 (SENTETİK). Gerçek kalem ölçümü için -Etiket GERCEK ve -SadeceOlcum kullanın.
param(
    [int]$Sure = 15,
    [int]$Tekrar = 3,
    [string]$Etiket = "SENTETIK",
    [string]$Cikti = "$PSScriptRoot\..\veriler\cpu_context_switch_olcumleri.csv",
    [string[]]$Senaryolar = @("bos", "cizim", "yogun_cizim", "gecirgen"),
    [switch]$SadeceOlcum   # girdi üretme; kullanıcı ölçüm süresince kendisi çizer
)

$ErrorActionPreference = "Stop"
$arac = "$PSScriptRoot\OlcumAraci\bin\Release\net10.0-windows\OlcumAraci.exe"
$proc = Get-Process EkranKalemi -ErrorAction Stop | Select-Object -First 1
if (-not $SadeceOlcum) { . "$PSScriptRoot\Senaryo-Girdi.ps1" }
Write-Host "Hedef: EkranKalemi PID $($proc.Id)  |  süre $Sure s x $Tekrar tekrar  |  etiket $Etiket"

if (-not $SadeceOlcum) {
    # Ölçülmeyen ısınma turu: ilk çizimdeki JIT derlemesi ve render kaynaklarının hazırlanması sonuçlara karışmasın.
    [SentetikGirdi]::ImlecModu(); [SentetikGirdi]::KalemModu()
    [void][SentetikGirdi]::Ciz(4, $true)
    [SentetikGirdi]::Temizle(); [SentetikGirdi]::ImlecModu()
    Start-Sleep -Seconds 2
}

foreach ($t in 1..$Tekrar) {
    foreach ($s in $Senaryolar) {
        if (-not $SadeceOlcum) {
            [SentetikGirdi]::ImlecModu(); [SentetikGirdi]::Temizle()
            if ($s -in "cizim", "yogun_cizim") { [SentetikGirdi]::KalemModu() }
            Start-Sleep -Milliseconds 1500   # önceki işlerin sönmesi için
        }
        else {
            Read-Host "[$s / tekrar $t] Hazır olunca Enter'a basın; ölçüm $Sure s sürecek"
        }

        $olcum = Start-Process -FilePath $arac -PassThru -NoNewWindow -ArgumentList @(
            "cpu", "--pid", $proc.Id, "--sure", $Sure, "--senaryo", $s, "--cikti", "`"$Cikti`"", "--etiket", $Etiket)
        if (-not $SadeceOlcum) {
            switch ($s) {
                "cizim"       { $n = [SentetikGirdi]::Ciz($Sure + 0.5, $false); Write-Host "  ($n sentetik vuruş)" }
                "yogun_cizim" { $n = [SentetikGirdi]::Ciz($Sure + 0.5, $true);  Write-Host "  ($n sentetik vuruş)" }
                "gecirgen"    { [SentetikGirdi]::FareGezdir($Sure + 0.5) }
            }
        }
        $olcum.WaitForExit()
    }
}

if (-not $SadeceOlcum) { [SentetikGirdi]::Temizle(); [SentetikGirdi]::ImlecModu() }
Write-Host "Bitti -> $Cikti"
