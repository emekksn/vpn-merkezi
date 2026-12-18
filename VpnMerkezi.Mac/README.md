# VPN Merkezi — Mac sürümü (deneme)

Windows sürümünün macOS karşılığı. **Henüz gerçek bir Mac'te denenmedi**; hata bulursanız bildirin.

## Kurulum

1. GitHub'da **Actions › Mac sürümü** altındaki son çalışmadan Mac'inize uygun dosyayı indirin:
   - Apple Silicon (M1/M2/M3/M4): `VpnMerkezi-mac-osx-arm64`
   - Intel: `VpnMerkezi-mac-osx-x64`
2. Zip'i açın, **VPN Merkezi** uygulamasını **Uygulamalar** klasörüne sürükleyin.
3. Uygulama Apple tarafından imzalanmadığı için ilk açılışta macOS engeller. Terminal'de bir kez şunu çalıştırın:

   ```
   xattr -dr com.apple.quarantine "/Applications/VPN Merkezi.app"
   ```

   (Ya da uygulamaya sağ tıklayıp **Aç** deyin; macOS 15 ve sonrasında **Sistem Ayarları › Gizlilik ve Güvenlik** altından **Yine de Aç**'a basın.)

4. Forti bağlantıları için OpenConnect gerekir ([Homebrew](https://brew.sh) ile):

   ```
   brew install openconnect
   ```

## Neler var

| Tür | Nasıl bağlanır |
|---|---|
| Forti | OpenConnect ile; şifre Anahtar Zinciri'nde, token sorulursa pencere açılır. Tünel için macOS bir kez yönetici şifrenizi sorar. |
| macOS VPN (IKEv2 / IPsec / L2TP) | Sistem Ayarları › VPN'deki bağlantıyı `scutil` ile açar. |
| WireGuard | WireGuard uygulamasındaki tünelleri sistem VPN'i olarak açar. |

**Mac'teki VPN'leri bul** düğmesi, macOS'ta tanımlı VPN'leri ve WireGuard tünellerini listeye ekler.
Profiller `~/Library/Application Support/VpnMerkezi`, OpenConnect günlüğü `~/Library/Logs/VpnMerkezi` altındadır.

## Henüz yok

Sophos, GlobalProtect, F5 BIG-IP, OpenVPN; otomatik güncelleme; Touch ID.
