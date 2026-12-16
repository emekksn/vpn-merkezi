# VPN Merkezi'yi derler ve dist\VpnMerkezi.exe olarak yayınlar.
# WPF'in XAML derleyicisi 260 karakterden uzun yollarda dosyaları sessizce atladığı için
# kaynak kod önce kısa bir geçici klasöre kopyalanır, derleme orada yapılır.
$ErrorActionPreference = 'Stop'
$src  = Join-Path $PSScriptRoot 'VpnMerkezi'
$dist = Join-Path $PSScriptRoot 'dist'
$tmp  = Join-Path $env:TEMP 'vmb'
if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
New-Item -ItemType Directory $tmp | Out-Null
Get-ChildItem $src -Exclude bin, obj | Copy-Item -Destination $tmp -Recurse
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
dotnet publish "$tmp\VpnMerkezi.csproj" -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -o $dist -nologo
if ($LASTEXITCODE -ne 0) { throw "Derleme basarisiz. VpnMerkezi aciksa tepsiden kapatip tekrar deneyin." }
Write-Host "Hazir: $dist\VpnMerkezi.exe"
