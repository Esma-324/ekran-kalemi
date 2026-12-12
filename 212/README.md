# Ekran Kalemi

BMU1301 İşletim Sistemleri dönem projesi · No 072 / C12 · Windows

Ekran Kalemi, başka uygulamaların üzerinde çizim yapmayı sağlayan yerel bir Windows uygulamasıdır. Çizimler ayrı bir katmanlı pencerede tutulur. Fiziksel kalemin WM_POINTER basınç bilgisi çizgi kalınlığını etkiler.

## Derleme ve çalıştırma

Windows 10/11 ve .NET 10 SDK gerekir. PowerShell’de depo kökünden çalıştırın.

```powershell
dotnet build .\EkranKalemi\EkranKalemi.csproj -c Release
dotnet run --project .\EkranKalemi\EkranKalemi.csproj -c Release
```

| Kısayol | İşlev |
| --- | --- |
| Ctrl+Alt+P | Kalemi aç |
| Ctrl+Alt+T | Çizimleri koru ve tıklamaları alttaki pencereye geçir |
| Ctrl+Alt+C | Tüm çizimleri temizle |

Ölçüm araçları, WPR profili ve yönetici penceresi deney betiği `IsletimSistemiAnalizi/araclar` klasöründedir.
