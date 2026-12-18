<#
.SYNOPSIS
  VPN Merkezi'nin içine konan OpenConnect dosyalarını (VpnMerkezi\oc-runtime) hazırlar.
  Dosyalar bu bilgisayardaki resmî OpenConnect-GUI kurulumundan alınır (imzası denetlenir).
  Klasör git'e eklenmez; yalnızca derlemeye ve sürüm paketine girer.

  OpenConnect-GUI: https://gitlab.com/openconnect/openconnect-gui/-/releases  (sürüm 1.6.2 ile denendi)
#>
$ErrorActionPreference = 'Stop'
$src = Join-Path $env:ProgramFiles 'OpenConnect-GUI'
$dst = Join-Path $PSScriptRoot '..\VpnMerkezi\oc-runtime'

$gui = Join-Path $src 'openconnect-gui.exe'
if (-not (Test-Path $gui)) { throw "OpenConnect-GUI kurulu değil ($src). Önce resmî kurulum dosyasıyla kurun." }
$sig = Get-AuthenticodeSignature $gui
if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notmatch 'Nikolaos Mavrogiannopoulos') {
    throw "OpenConnect-GUI imzası beklenen gibi değil: $($sig.Status) $($sig.SignerCertificate.Subject)"
}

if (Test-Path $dst) { Remove-Item $dst -Recurse -Force }
New-Item -ItemType Directory $dst | Out-Null

# Pencere programı (Qt) ve onun lisans dosyası alınmaz: yalnızca bağlantı kütüphanesi ve bağımlılıkları
Get-ChildItem $src -File |
    Where-Object { $_.Name -notmatch '^(Qt6|openconnect-gui|Uninstall|qt\.conf|libstdc\+\+|LICENSE)' } |
    Copy-Item -Destination $dst

@'
VPN Merkezi — OpenConnect bileşenleri
=====================================

Bu klasördeki dosyalar OpenConnect-GUI 1.6.2'nin resmî Windows kurulumundan değiştirilmeden alınmıştır
(https://gitlab.com/openconnect/openconnect-gui). VPN Merkezi bunları ayrı kütüphaneler olarak yükler.

Bileşen                         Lisans                       Kaynak kodu
------------------------------  ---------------------------  ------------------------------------------------
libopenconnect-5.dll (v9.12)    LGPL-2.1                     https://gitlab.com/openconnect/openconnect
vpnc-script.js                  GPL-2.0-or-later             https://gitlab.com/openconnect/vpnc-scripts
libgnutls-30.dll                LGPL-2.1-or-later            https://gitlab.com/gnutls/gnutls
libnettle-8.dll, libhogweed-6   LGPL-3.0+ / GPL-2.0+         https://git.lysator.liu.se/nettle/nettle
libgmp-10.dll                   LGPL-3.0+ / GPL-2.0+         https://gmplib.org
libtasn1-6.dll                  LGPL-2.1-or-later            https://gitlab.com/gnutls/libtasn1
libp11-kit-0.dll                BSD-3-Clause                 https://github.com/p11-glue/p11-kit
libidn2-0.dll                   LGPL-3.0+ / GPL-2.0+         https://gitlab.com/libidn/libidn2
libunistring-5.dll              LGPL-3.0+ / GPL-2.0+         https://www.gnu.org/software/libunistring
libiconv-2.dll, libintl-8.dll   LGPL-2.1-or-later            https://www.gnu.org/software/libiconv, gettext
libstoken-1.dll                 LGPL-2.1-or-later            https://github.com/stoken-dev/stoken
libxml2-2.dll                   MIT                          https://gitlab.gnome.org/GNOME/libxml2
libffi-8.dll                    MIT                          https://github.com/libffi/libffi
liblz4.dll                      BSD-2-Clause                 https://github.com/lz4/lz4
liblzma-5.dll                   0BSD / Public domain         https://tukaani.org/xz
zlib1.dll                       Zlib                         https://zlib.net
libgcc_s_seh-1.dll              GPL-3.0 + GCC Runtime Exc.   https://gcc.gnu.org
libwinpthread-1.dll             MIT / BSD                    https://www.mingw-w64.org
wintun.dll                      Wintun prebuilt binaries     https://www.wintun.net (değiştirilmeden dağıtılabilir)

Lisans metinleri yukarıdaki kaynak adreslerinde bulunur. LGPL kapsamındaki kütüphaneleri kendi derlediğiniz
uyumlu sürümlerle değiştirebilirsiniz: VPN Merkezi bu klasördeki dosyaları adlarıyla yükler.
'@ | Set-Content (Join-Path $dst 'NOTICE.txt') -Encoding utf8

$size = (Get-ChildItem $dst | Measure-Object Length -Sum).Sum / 1MB
Write-Host ("OpenConnect dosyaları hazır: {0} ({1:N1} MB)" -f (Resolve-Path $dst), $size) -ForegroundColor Green
