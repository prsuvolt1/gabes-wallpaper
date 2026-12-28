# Builds dist\GabesWallpaper-Setup-<version>.exe
# Needs the .NET 11 SDK. The first run downloads Inno Setup and the WebView2 setup into tools\.
param([switch]$SkipTests)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = 'Tls12'

$root = $PSScriptRoot
$tools = Join-Path $root 'tools'
$dist = Join-Path $root 'dist'
$artifacts = if ($env:GW_ARTIFACTS) { $env:GW_ARTIFACTS } else { Join-Path $root 'artifacts' }

$mpvArchive = Join-Path $root 'third_party\libmpv\mpv-dev-lgpl-x86_64-20261228-git-ec8b33a694.7z'
$mpvHash = 'D28D36B846BED40E1CDA4AB9BDC8EE25C9E8AD7E370F0EDA8AA118BB6DAAC237'
$innoUrl = 'https://github.com/jrsoftware/issrc/releases/download/is-7_1_1/innosetup-7.1.1-x64.exe'
$innoHash = '8A5A6711C3766A6E5FB74F280BA0E3551E719CE94538D901FDBD1F8F9920B3F0'
$webView2Url = 'https://go.microsoft.com/fwlink/p/?LinkId=2124703'

function Step($text) { Write-Host "`n$text" -ForegroundColor Cyan }

function Run($exe) {
    & $exe @args
    if ($LASTEXITCODE -ne 0) { throw "$exe failed ($LASTEXITCODE)" }
}

function Assert-Hash($file, $hash) {
    if ((Get-FileHash $file -Algorithm SHA256).Hash -ne $hash) { throw "$file doesn't match its expected hash" }
}

Step 'libmpv'
$mpv = Join-Path $artifacts 'libmpv'
$dll = Join-Path $mpv 'libmpv-2.dll'
if (-not (Test-Path $dll)) {
    Assert-Hash $mpvArchive $mpvHash
    New-Item -ItemType Directory -Force $mpv | Out-Null
    Run "$env:SystemRoot\System32\tar.exe" -xf $mpvArchive -C $mpv libmpv-2.dll
}
# a GPL build can't ship like this, so make sure nobody swapped one in
if (-not (Select-String -Path $dll -Pattern '-Dgpl=false' -SimpleMatch -Quiet)) { throw 'libmpv-2.dll is not an LGPL build' }

if (-not $SkipTests) {
    Step 'Tests'
    Run dotnet build (Join-Path $root 'tests\GabesWallpaper.Tests') -v q --nologo
    Run (Join-Path $artifacts 'bin\GabesWallpaper.Tests\debug\GabesWallpaper.Tests.exe')
}

Step 'Publish'
$app = Join-Path $artifacts 'app'
if (Test-Path $app) { Remove-Item $app -Recurse -Force }
Run dotnet publish (Join-Path $root 'src\GabesWallpaper') -c Release -o $app -v q --nologo -p:PublishReadyToRun=true -p:DebugType=none
Copy-Item (Join-Path $root 'THIRD-PARTY-NOTICES.txt') $app
Copy-Item (Join-Path $root 'licenses') $app -Recurse

Step 'Installer tools'
New-Item -ItemType Directory -Force $tools | Out-Null
$iscc = Join-Path $tools 'inno\ISCC.exe'
if (-not (Test-Path $iscc)) {
    $setup = Join-Path $tools 'innosetup.exe'
    Invoke-WebRequest $innoUrl -OutFile $setup -UseBasicParsing
    Assert-Hash $setup $innoHash
    # portable: just unpacks into tools\inno
    Start-Process $setup -Wait -ArgumentList '/PORTABLE=1 /CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /NORESTART', "/DIR=`"$tools\inno`""
}

$webView2 = Join-Path $tools 'MicrosoftEdgeWebview2Setup.exe'
if (-not (Test-Path $webView2)) { Invoke-WebRequest $webView2Url -OutFile $webView2 -UseBasicParsing }
# Microsoft updates this file in place, so check who signed it instead of a hash
$signature = Get-AuthenticodeSignature $webView2
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') {
    throw 'The WebView2 setup is not signed by Microsoft'
}

Step 'Installer'
$version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version
Run $iscc -q "-dVersion=$version" "-dAppFiles=$app" "-dWebView2Setup=$webView2" "-o$dist" (Join-Path $root 'installer\GabesWallpaper.iss')

$result = Get-Item (Join-Path $dist "GabesWallpaper-Setup-$version.exe")
Write-Host ("`nDone: {0} ({1:N0} MB)" -f $result.FullName, ($result.Length / 1MB)) -ForegroundColor Green
