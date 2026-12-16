<p align="center">
  <img src="docs/logo.png" width="96" alt="VPN Merkezi logosu">
</p>

<h1 align="center">VPN Merkezi</h1>

<p align="center">
  Bilgisayarınızdaki tüm VPN bağlantılarını tek pencerede toplayan, şifreleri güvenle saklayan<br>
  ve tek tıkla bağlanan Windows uygulaması.
</p>

<p align="center">
  <a href="https://github.com/emekksn/vpn-merkezi/releases/latest/download/VpnMerkezi-win-Setup.exe"><b>⬇ İndir (Windows 10/11)</b></a>
  &nbsp;·&nbsp;
  <a href="https://github.com/emekksn/vpn-merkezi/releases">Tüm sürümler</a>
</p>

---

Farklı müşteriler, farklı firmalar, farklı VPN programları… Her birinin ayrı penceresi, ayrı şifresi var.
**VPN Merkezi** hepsini tek listede toplar: hangisine bağlı olduğunuzu bir bakışta görür, tek tıkla bağlanır ya da kesersiniz.

## Özellikler

### 🔌 Tek yerden bağlan / kes
- Tüm VPN'leriniz tek listede, her birinin yanında **Bağlan / Kes** düğmesi.
- Canlı durum: bağlı olan satır yeşil, logo da herhangi bir VPN bağlıyken yeşile döner.
- İsteğe bağlı: bir VPN'e bağlanırken açık olan diğerlerini otomatik kapatır (çakışmayı önler).

### 🧩 Desteklenen VPN'ler
| VPN | Nasıl çalışır |
|---|---|
| **WireGuard** | Tüneli doğrudan açar / kapatır |
| **Sophos Connect** | Komut satırı aracıyla bağlanır, kayıtlı şifreyi kullanır |
| **BIG-IP Edge (F5)** | F5'in kendi aracıyla kullanıcı adı + şifreyle otomatik bağlanır |
| **Windows yerleşik VPN** | Windows'un VPN bağlantılarını kullanır |
| **FortiClient** | Programı açar, kullanıcı adı / şifre alanlarını otomatik doldurur |
| **GlobalProtect** | Programı açar, alanları otomatik doldurur |
| **Özel** | Herhangi bir VPN programını listeye ekleyip oradan başlatın |

### 🔍 Otomatik bulma
Tek tıkla bilgisayardaki VPN programlarını ve tanımlı bağlantıları tarar, listede olmayanları ekler.

### 🔐 Güvenli şifre saklama
- Şifreler **Windows Kimlik Bilgisi Yöneticisi**'nde saklanır; düz metin dosyalara asla yazılmaz.
- İsteğe bağlı **Windows Hello** (PIN, parmak izi, yüz tanıma) ile şifre kullanmadan önce doğrulama.
- Panoya kopyalanan şifre pano geçmişine düşmez ve birkaç saniye sonra otomatik silinir.
- Hiçbir bilgi internete gönderilmez; her şey sizin bilgisayarınızda kalır.

### 🔔 Tepside çalışır
- Pencereyi kapatınca sistem tepsisinde çalışmaya devam eder; simgesi bağlantı durumunu gösterir.
- Bağlantı kurulunca / koptuğunda bildirim.
- İsteğe bağlı: Windows açılınca otomatik başlar.

### ⬆ Otomatik güncelleme
Yeni sürümler arka planda indirilir; hazır olunca küçük bir şerit çıkar, **Yeniden başlat** ile kurulur. Kullanıcının hiçbir şey indirmesine gerek yoktur.

### 🎨 Modern görünüm
Windows 11 tarzı arayüz, **Açık / Koyu / Sistem** teması.

## Kurulum

1. **[VpnMerkezi-win-Setup.exe](https://github.com/emekksn/vpn-merkezi/releases/latest/download/VpnMerkezi-win-Setup.exe)** dosyasını indirip çalıştırın.
   Yönetici izni gerekmez, .NET kurmanız gerekmez.
2. Windows *"Bilgisayarınız korundu"* uyarısı verirse **Ek bilgi → Yine de çalıştır**'a tıklayın
   (uygulama henüz dijital olarak imzalı olmadığı için bu uyarı çıkar).
3. Uygulamada 🔍 simgesine basın: VPN'leriniz otomatik bulunur.
4. Şifre kaydetmek için satırdaki **⋯ → Düzenle**.

## Gereksinimler

- Windows 10 (19041 / 2004) veya Windows 11, 64-bit
- Kullanmak istediğiniz VPN programlarının kurulu olması (VPN Merkezi onları yönetir, yerlerine geçmez)

## Geliştiriciler için

.NET 10 · WPF · [Velopack](https://velopack.io) ile kurulum ve güncelleme.

```powershell
.\build.ps1                                   # dist\VpnMerkezi.exe üretir
.\release.ps1 1.1.0 -Notes "Değişiklikler"     # derler, paketler ve GitHub Releases'a yayınlar
```

---

<p align="center">© 2026 Emek Kişin</p>
