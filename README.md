<div align="center">
  <img src="assets/logo.png" alt="AtlasDPI Logo" width="136" height="136" />
  <h1>AtlasDPI v2.1</h1>
  <p><strong>Türkiye'de Discord, Roblox, Wattpad, Archive ve özel siteler için sürücüsüz, asenkron yerel DPI/SNI atlatma aracı ve Glassy 3B arayüz.</strong></p>

  <p>
    <img src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-0ea5e9?style=for-the-badge&logo=windows" alt="Windows" />
    <img src="https://img.shields.io/badge/.NET-10.0%20WPF-6366f1?style=for-the-badge&logo=dotnet" alt=".NET 10" />
    <img src="https://img.shields.io/badge/Lisans-MIT-10b981?style=for-the-badge" alt="MIT License" />
    <img src="https://img.shields.io/badge/S%C3%BCr%C3%BCc%C3%BC-Yok-22d3ee?style=for-the-badge" alt="No Driver" />
  </p>

  <p>
    <a href="https://github.com/BatuhanKlcky/AtlasDPI/releases/latest"><strong>Son Sürümü İndir (AtlasDPI.exe)</strong></a> ·
    <a href="#ekran-görüntüleri">Ekran Görüntüleri</a> ·
    <a href="#hızlı-kurulum">Hızlı Kurulum</a> ·
    <a href="#teknik-mimari">Teknik Mimari</a>
  </p>
</div>

---

**AtlasDPI**, Türkiye'deki erişim engellerini (Discord, Roblox ve özel alan adları) aşmak için sıfırdan **asenkron ağ motoru** ve **modern Glassy 3B WPF arayüzü** ile geliştirilmiş, açık kaynaklı yerel DPI/SNI atlatma aracıdır.

- **Sürücü kurmaz** (WinDivert vb. çekirdek sürücüleri yoktur).
- **VPN değildir** — trafiğiniz uzak bir sunucuya gitmez, ping değerinizi artırmaz.
- **Şifre çözmez** — TLS trafiğinizi okumaz, kaydetmez veya değiştirmez.

---

## Ekran Görüntüleri

<div align="center">
  <img src="assets/screenshot-home.png" alt="AtlasDPI Ana Panel" width="90%" />
  <p><em>Ana Panel — Canlı 3B güç küresi, anlık bağlantı/DNS/veri metrikleri ve modern servis anahtarları</em></p>
</div>

<br />

<table>
  <tr>
    <td width="50%" align="center">
      <img src="assets/screenshot-bench.png" alt="AtlasDPI Hat Testi" width="100%" />
      <br /><em>Hat Testi — 15 DPI atlatma yöntemini paralel deneme</em>
    </td>
    <td width="50%" align="center">
      <img src="assets/screenshot-settings.png" alt="AtlasDPI Ayarlar" width="100%" />
      <br /><em>Ayarlar — Sade Türkçe yöntem açıklamaları ve ağ özeti</em>
    </td>
  </tr>
</table>

---

## Öne Çıkan Özellikler

| Özellik | Açıklama |
|---|---|
| **Ağ Motoru** | **`async/await` + havuzlanmış 64 KB `BufferPool`** |
| **TLS 1.3 HRR Koruması** | **`HelloRetryRequest` sonrası ikinci `ClientHello` da korunur** (Electron/Discord tam uyumlu) |
| **DPI Atlatma Yöntemleri** | **15 yöntem** (`oob2`, `oob`, `oob_tlsrec`, `disorder`, `disorder_sni`, `fake3/5/8/12`, `mix`, `tlsrec`, `tlsrec_mid`, `recfrag`, `multi`, `frag`) |
| **Otomatik Yöntem Seçimi** | **Öncelik + çift doğrulama (`ProbeStrategy`) + bağlantı sonrası kendini iyileştirme watchdog'u** |
| **QUIC / HTTP3 & IPv6** | **`AAAA`, `SVCB`, `HTTPS` için `NOERROR/NODATA`** |
| **HTTP Port 80** | **Yerel `301 → https://` yönlendiricisi** |
| **DoH DNS Çözümleyici** | **Otomatik sıralamalı doğrudan IP TLS (`1.1.1.1`, `8.8.8.8`, `9.9.9.9`, `94.140.14.14`)** + Stale-While-Revalidate önbellek |
| **Hazır Servis Profilleri** | **Discord, Roblox, Wattpad, Archive / Pastebin** (2×2 modern anahtar gridi) |
| **Canlı Telemetri** | **Ortalama el sıkışma gecikmesi (`avgLatencyMs`), aktif DoH sağlayıcısı ve 1 tıkla DNS önbellek temizleme** |
| **Ağ / Uyku Hafızası** | **Gateway/MAC parmak izine göre ayrı strateji hafızası** + uykudan dönüşte otomatik tazeleme |
| **Özel Siteler** | **Arayüzden ve `config.json` üzerinden canlı ekleme/çıkarma** |
| **Yerel API** | **`http://127.0.0.1:44399` JSON durum ve kontrol API'si** (`/status`, `/logs`, `/retune`, `/reload`, `/flush-dns`, `/shutdown`) |
| **Arayüz** | **Glassy 3B WPF arayüzü, karanlık cam ComboBox, renkli Hat Testi tablosu, özel simge ve sistem tepsisi** |

---

## Hızlı Kurulum

1. [Releases](https://github.com/BatuhanKlcky/AtlasDPI/releases/latest) sayfasından veya depo klasöründen **`AtlasDPI.exe`** dosyasını indirin (aynı klasörde `src/` ve `config.json` bulundurun).
2. **`AtlasDPI.exe`** dosyasına çift tıklayın.
3. **Ana Panel** ekranında **Discord** / **Roblox** anahtarlarını kontrol edin ve **`Kur / Onar`** butonuna basın *(yönetici izni yalnızca `hosts`, NRPT ve otomatik başlatma görevi için istenir)*.
4. Sağ üstte yeşil **`KORUMA AKTİF`** rozetini gördüğünüzde hazırsınız.
5. Pencereyi kapattığınızda program **sağ alttaki sistem tepsisinde** çalışmaya devam eder ve bilgisayar açıldığında sessizce başlar.

### Konsol / PowerShell Kullanımı
```powershell
# Konsol menüsü
.\AtlasDPI.bat konsol

# Doğrudan CLI komutları
powershell -ExecutionPolicy Bypass -File .\src\AtlasManager.ps1 -Action status
powershell -ExecutionPolicy Bypass -File .\src\AtlasManager.ps1 -Action test
powershell -ExecutionPolicy Bypass -File .\src\AtlasManager.ps1 -Action add-domain -Domain example.org
```

> **Gereksinim:** `AtlasDPI.exe` için Windows 10/11 üzerinde [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) gereklidir. Alternatif olarak .NET 10 olmadan `src\AtlasGui.ps1` veya `AtlasDPI.bat konsol` doğrudan çalışır.

---

## Teknik Mimari

```
AtlasDPI/
├── AtlasDPI.exe          # Derlenmiş Glassy 3B WPF masaüstü uygulaması (.NET 10)
├── AtlasDPI.bat          # Tek tık başlatıcı & konsol menüsü
├── config.json           # Portlar, servisler, özel alan adları ve mod ayarları
├── assets/               # Özel 3B simge (atlasdpi.ico, logo.png) ve ekran görüntüleri
├── src/
│   ├── AtlasProxy.cs     # Bellekte derlenen asenkron C# 5.0 SNI proxy, DNS, DoH ve API motoru
│   ├── AtlasProxy.ps1    # Proxy başlatıcı ve teşhis (-Diagnose) betiği
│   ├── AtlasManager.ps1  # hosts, NRPT, Görev Zamanlayıcı ve çakışma yöneticisi
│   └── AtlasGui.ps1      # Yedek WinForms arayüzü (sıfır bağımlılık)
└── ui/                   # Glassy 3B WPF kaynak kodu (AtlasDPI.csproj, XAML, C#)
```

### TLS 1.3 `HelloRetryRequest` Koruması
Modern Electron tabanlı uygulamalar (özellikle **Discord**) Cloudflare'e bağlanırken Post-Quantum key share nedeniyle **TLS 1.3 `HelloRetryRequest` (99 bayt)** alabilir. Klasik SNI proxy araçlarının çoğu yalnızca ilk `ClientHello` paketine müdahale ettiğinden, ikinci `ClientHello` düz geçer ve ISS DPI tarafından kesilir. **AtlasDPI**, RFC 8446 `HelloRetryRequest` sihirli baytlarını algılayıp **ikinci `ClientHello` paketine de aktif DPI atlatma yöntemini uygular**.

---

## Güvenlik ve Gizlilik

- Çekirdek sürücüsü kurmaz, sistem geneli DNS ayarınızı değiştirmez.
- Yalnızca izinli alan adlarına (`Discord`, `Roblox` ve eklediğiniz `customDomains`) aracılık eder; diğer tüm yerel DNS sorguları `REFUSED` döner.
- Proxy arka planda **yönetici yetkisi olmadan** standart kullanıcı olarak çalışır.
- İlk düzenlemeden önce orijinal `hosts` dosyası `data/hosts.atlasdpi.bak` olarak yedeklenir.
- **Ayarlar → Tamamen Kaldır** butonu tüm `hosts` kaydını, NRPT kurallarını ve zamanlanmış görevi temizler.

---

## Lisans

Bu proje [MIT Lisansı](LICENSE) ile lisanslanmıştır.
