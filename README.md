<p align="center">
  <img src="docs/logo.png" width="96" alt="VPN Merkezi logosu">
</p>

<h1 align="center">VPN Merkezi</h1>

<p align="center">
  Bilgisayarınızdaki tüm VPN bağlantılarını tek pencerede toplayan, şifreleri güvenle saklayan<br>
  ve tek tıkla bağlanan Windows uygulaması.
</p>

<p align="center">
  <a href="https://github.com/emekksn/vpn-merkezi/releases/latest/download/VpnMerkezi-win-Setup.exe"><img src="docs/indir-windows.svg" height="56" alt="Windows 10/11 için indir"></a>
  <a href="https://github.com/emekksn/vpn-merkezi/releases/download/mac-v0.1.0/VpnMerkezi-mac-apple-silicon-0.1.0.zip"><img src="docs/indir-mac-apple-silicon.svg" height="56" alt="Mac (deneme): Apple Silicon için indir"></a>
  <a href="https://github.com/emekksn/vpn-merkezi/releases/download/mac-v0.1.0/VpnMerkezi-mac-intel-0.1.0.zip"><img src="docs/indir-mac-intel.svg" height="56" alt="Mac (deneme): Intel için indir"></a>
</p>

<p align="center">
  <a href="https://github.com/emekksn/vpn-merkezi/releases">Tüm sürümler</a>
</p>

---

Farklı müşteriler, farklı firmalar, farklı VPN programları… Her birinin ayrı penceresi, ayrı şifresi var.
**VPN Merkezi** hepsini tek listede toplar: hangisine bağlı olduğunuzu bir bakışta görür, tek tıkla bağlanır ya da kesersiniz.

## Özellikler

### 🔌 Tek yerden bağlan / kes
- Tüm VPN'leriniz tek listede, her birinin yanında **Bağlan / Kes** düğmesi.
- Canlı durum: bağlı olan satır yeşil, logo da herhangi bir VPN bağlıyken yeşile döner.
- **Son kullanılanlar** listenin ve tepsi menüsünün en üstünde.
- İsteğe bağlı: kopunca ağ geri gelince bir kez yeniden bağlanır (Sophos, F5, Windows VPN ve FortiClient SSL).
- Başka bir VPN'e geçerken hangi bağlantının kopacağını sorar, onaylarsanız açık olanı kapatır (Ayarlar'dan kapatılabilir).
- **Ağ çakışması uyarısı:** aynı ağları kullanan iki VPN birlikte açılacaksa önce hangi ağların çalışmayabileceğini gösterir; ikisini de açık tutabilir ya da birini kesebilirsiniz. Bağlıyken satırda kaç ağın etkilendiği ve hangi VPN'i kesmeniz gerektiği yazar.
- Forti (OpenConnect) bağlantısında yazdığınız alan adları, başka VPN açıkken de o VPN'in kendi DNS sunucusuna sorulur.
- **Favoriler** sekmesi ve yalnızca bağlı olanları gösteren **Bağlı** süzgeci.
- Her bağlantıya not ekleyebilirsiniz.

### 🧩 Desteklenen VPN'ler
| VPN | Nasıl çalışır |
|---|---|
| **WireGuard** | Tüneli doğrudan açar / kapatır |
| **Sophos Connect** | Komut satırı aracıyla bağlanır, kayıtlı şifreyi kullanır |
| **BIG-IP Edge (F5)** | F5'in kendi aracıyla kullanıcı adı + şifreyle otomatik bağlanır |
| **Windows yerleşik VPN** | Windows'un VPN bağlantılarını kullanır |
| **FortiClient (SSL VPN)** | FortiClient'ı açmadan, birlikte gelen OpenConnect ile arka planda bağlanır; kullanıcı adı ve şifre kayıtlı değilse ya da doğrulama kodu (token) istenirse sorar. İsterseniz FortiClient ile de bağlanır |
| **FortiClient (IPsec)** | Tanımlı bağlantıları bulur, FortiClient penceresini açıp bilgileri doldurur |
| **OpenVPN** | OpenVPN GUI'deki profilleri bulur ve tek tıkla bağlar |
| **GlobalProtect** | Kayıtlı portalları ayrı satır olarak bulur; tek tıkla doğru portalı seçip bağlanır, giriş ekranını doldurur ve bağlantıyı keser. Portalı doğrulayamazsa şifre yazmaz |
| **Özel** | Herhangi bir VPN programını listeye ekleyip oradan başlatın |

### 🔍 Otomatik bulma
Tek tıkla bilgisayardaki VPN programlarını ve tanımlı bağlantıları tarar, listede olmayanları ekler. Ayarlar'daki **VPN'leri tekrar tara** ise değişen FortiClient sunucu adreslerini de günceller.

### 🔐 Güvenli şifre saklama
- Şifreler **Windows Kimlik Bilgisi Yöneticisi**'nde saklanır; düz metin dosyalara asla yazılmaz.
- İsteğe bağlı **Windows Hello** (PIN, parmak izi, yüz tanıma) ile şifre kullanmadan önce doğrulama; bu korumayı kapatmak da onay ister.
- Panoya kopyalanan şifre pano geçmişine düşmez ve birkaç saniye sonra otomatik silinir.
- Sophos, F5 ve Windows VPN'de şifre, bağlanırken üreticinin komut satırı aracına parametre olarak verilir; o kısa sürede
  aynı bilgisayardaki başka programlar süreç listesinden görebilir.
- Windows'un güvenmediği bir sunucu sertifikası ilk görüldüğünde, şifre gönderilmeden önce onayınız istenir (OpenConnect bağlantılarında).
- Hiçbir bilgi internete gönderilmez; her şey sizin bilgisayarınızda kalır.

### 💾 Yedekleme ve taşıma
- **Tam yedek:** liste, şifreler, FortiClient tanımları ve WireGuard tünelleri, belirlediğiniz parolayla şifrelenmiş tek dosyada (Sophos tanımları henüz dahil değil).
- **Listeyi dışa / içe aktarma:** bağlantı listesini şifreler olmadan başka bilgisayara taşıyın.

### 🔔 Tepside çalışır
- Pencereyi kapatınca sistem tepsisinde çalışmaya devam eder; simgesi bağlantı durumunu gösterir.
- Bağlantı kurulunca / koptuğunda bildirim.
- İsteğe bağlı: bağlanınca görev çubuğunun üstünde küçük bir bilgi şeridine dönüşür; görev çubuğu simgesi de bağlantı durumunu gösterir.
- İsteğe bağlı: Windows açılınca otomatik başlar.

### ⬆ Otomatik güncelleme
Yeni sürümler arka planda indirilir; hazır olunca küçük bir şerit çıkar, **Yeniden başlat** ile kurulur. Kullanıcının hiçbir şey indirmesine gerek yoktur.

### 🎨 Modern görünüm
Windows 11 tarzı arayüz, **Açık / Koyu / Sistem** teması.

## Kurulum

1. **[VpnMerkezi-win-Setup.exe](https://github.com/emekksn/vpn-merkezi/releases/latest/download/VpnMerkezi-win-Setup.exe)** dosyasını indirip çalıştırın.
   Kurulum için yönetici izni ve .NET gerekmez.
2. Windows *"Bilgisayarınız korundu"* uyarısı verirse **Ek bilgi → Yine de çalıştır**'a tıklayın
   (uygulama henüz dijital olarak imzalı olmadığı için bu uyarı çıkar).
3. Uygulamada 🔍 simgesine basın: VPN'leriniz otomatik bulunur.
4. Şifre kaydetmek için satırdaki **⋯ → Düzenle**.
5. İlk OpenConnect (Forti) bağlantısında Windows bir kez yönetici izni ister: bağlantıyı arka planda kuran yardımcı servis kurulur.

## Gereksinimler

- Windows 10 (19041 / 2004) veya Windows 11, 64-bit
- Kullanmak istediğiniz VPN programlarının kurulu olması. Forti SSL VPN için FortiClient gerekmez; Windows VPN için ek program gerekmez.

**Mac:** Deneme sürümü [buradan indirilebilir](https://github.com/emekksn/vpn-merkezi/releases/tag/mac-v0.1.0) (macOS 12 ve üstü; Apple Silicon ve Intel). Henüz gerçek bir Mac'te denenmedi; Forti, macOS'ta tanımlı VPN'ler ve WireGuard desteklenir.

## Katkıda bulunanlar

VPN Merkezi, **[@emekksn](https://github.com/emekksn)** (Emek Kişin) tarafından geliştirilir.

| Sürüm | Öne çıkanlar | Katkı |
|:---:|---|---|
| **1.4.0** | Ağ çakışması uyarısı, VPN'e özel DNS alan adları | [@coraspirin](https://github.com/coraspirin) |
| **1.3.3** | GlobalProtect kesilirken ikinci basış düzeltmesi, güncel .NET | [@emekksn](https://github.com/emekksn) |
| **1.3.2** | GlobalProtect'e tek tıkla bağlanma ve kesme | [@coraspirin](https://github.com/coraspirin) |
| **1.3.1** | Bilgi şeridi, görev çubuğunda bağlantı durumu | [@coraspirin](https://github.com/coraspirin) |
| **1.3.1** | Kayıtlı şifre yoksa bağlanırken sorma | [@emekksn](https://github.com/emekksn) |
| **1.3.0** | Tam yedek, kopunca yeniden bağlanma, GlobalProtect ve IPsec | [@coraspirin](https://github.com/coraspirin) |
| **1.2.0** | FortiClient olmadan Forti bağlantısı, token, OpenVPN, notlar | [@emekksn](https://github.com/emekksn) |
| **1.1.1** | Güncelleme notları penceresi | [@emekksn](https://github.com/emekksn) |
| **1.1.0** | Sekmeler, favoriler, FortiClient ve WireGuard geliştirmeleri | [@emekksn](https://github.com/emekksn) |
| **1.0.0** | İlk sürüm: tek liste, güvenli şifre saklama, otomatik güncelleme | [@emekksn](https://github.com/emekksn) |

---

<p align="center">© 2026 Emek Kişin</p>
