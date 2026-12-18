<#
.SYNOPSIS
  VPN Merkezi'nin yeni sürümünü derler, paketler ve GitHub Releases'a yayınlar.
  Kurulu tüm bilgisayarlar bu sürümü birkaç saat içinde kendiliğinden indirir.

.EXAMPLE
  .\release.ps1 1.1.0 -Notes "FortiClient otomatik doldurma iyileştirildi"
  .\release.ps1 1.1.0 -NotesFile notlar.md
  .\release.ps1 1.1.0 -LocalOnly      # sadece paketler, yüklemez (deneme için)
#>
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [string]$Notes = "",
    [string]$NotesFile = "",
    [switch]$LocalOnly
)
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:PATH = "C:\Program Files\dotnet;$env:USERPROFILE\.dotnet\tools;C:\Program Files\GitHub CLI;$env:PATH"

$root     = $PSScriptRoot
$src      = Join-Path $root 'VpnMerkezi'
$releases = Join-Path $root 'Releases'
$tmp      = Join-Path $env:TEMP 'vmb'          # WPF uzun yol sorunu nedeniyle kısa klasörde derlenir
$publish  = Join-Path $tmp 'publish'

# Depo adresini koddan oku (tek kaynak: AppInfo.RepoUrl)
$repoUrl = (Select-String -Path (Join-Path $src 'SettingsWindow.xaml.cs') -Pattern 'RepoUrl = "([^"]+)"').Matches[0].Groups[1].Value
if (-not $LocalOnly -and $repoUrl -match '/OWNER/') { throw "AppInfo.RepoUrl henüz ayarlanmamış (SettingsWindow.xaml.cs)." }

function Step($t) { Write-Host "`n==> $t" -ForegroundColor Cyan }
function Check($what) { if ($LASTEXITCODE -ne 0) { throw "$what başarısız (kod $LASTEXITCODE)." } }

Step "OpenConnect bileşenleri hazırlanıyor"
& (Join-Path $root 'tools\openconnect-runtime.ps1')

Step "Kaynak kopyalanıyor"
if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
New-Item -ItemType Directory $tmp | Out-Null
Get-ChildItem $src -Exclude bin, obj | Copy-Item -Destination $tmp -Recurse

Step "Derleniyor (sürüm $Version, bağımsız paket)"
dotnet publish "$tmp\VpnMerkezi.csproj" -c Release -r win-x64 --self-contained true `
    -p:Version=$Version -p:DebugType=none -o $publish -nologo
Check "Derleme"

$token = $null
if (-not $LocalOnly) {
    $token = (gh auth token 2>$null)
    if (-not $token) { throw "GitHub'a giriş yapılmamış. Önce şunu çalıştırın:  gh auth login" }

    Step "Önceki sürüm indiriliyor (küçük fark güncellemeleri için)"
    vpk download github --repoUrl $repoUrl --token $token -o $releases
    # İlk sürümde indirilecek bir şey yoktur; hata sayılmaz
}

Step "Paketleniyor"
$packArgs = @('pack', '--packId', 'VpnMerkezi', '--packVersion', $Version, '--packDir', $publish, '--runtime', 'win-x64',
              '--mainExe', 'VpnMerkezi.exe', '--packTitle', 'VPN Merkezi', '--packAuthors', 'Emek Kişin',
              '--icon', (Join-Path $src 'app.ico'), '-o', $releases)
$notesPath = $null
if ($NotesFile) { $notesPath = (Resolve-Path $NotesFile).Path }
elseif ($Notes) { $notesPath = Join-Path $tmp 'notes.md'; Set-Content $notesPath $Notes -Encoding utf8 }
if ($notesPath) { $packArgs += @('--releaseNotes', $notesPath) }
vpk @packArgs
Check "Paketleme"

if ($LocalOnly) {
    Write-Host "`nHazır (yüklenmedi): $releases" -ForegroundColor Green
    Write-Host "Kurulum dosyası: $releases\VpnMerkezi-win-Setup.exe"
    return
}

Step "GitHub'a yükleniyor"
vpk upload github --repoUrl $repoUrl --token $token -o $releases --publish `
    --releaseName "VPN Merkezi $Version" --tag "v$Version"
Check "Yükleme"

Write-Host "`nYayınlandı: $repoUrl/releases/tag/v$Version" -ForegroundColor Green
Write-Host "Ekibe verilecek kurulum dosyası: $repoUrl/releases/latest/download/VpnMerkezi-win-Setup.exe"
