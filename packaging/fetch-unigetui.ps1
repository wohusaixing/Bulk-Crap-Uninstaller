param(
    [string]$Version = 'v2027.1.0',
    [string]$Destination = (Join-Path (Split-Path -Parent $PSScriptRoot) 'bin\Release\AnyCPU\unigetui'),
    [string]$CacheDirectory = (Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\cache\unigetui')
)
$ErrorActionPreference = 'Stop'

# Official Devolutions/UniGetUI x64 portable release, pinned for reproducible backend bundles.
# The archive is redistributed under its MIT license together with its bundled third-party notices.
if ($Version -ne 'v2027.1.0') {
    throw "This build pins UniGetUI v2027.1.0. Review and update the expected checksum and notices before changing the version."
}
$expectedSha256 = 'c5cba7e3435b7204f54b36b6a2149b14e6a4297d37eb0fab4f8081d908b30b5c'
$assetName = 'UniGetUI.x64.zip'
$url = "https://github.com/Devolutions/UniGetUI/releases/download/$Version/$assetName"
$zipPath = Join-Path $CacheDirectory $assetName
$checksumPath = Join-Path $CacheDirectory 'checksums.txt'

New-Item -ItemType Directory -Force -Path $CacheDirectory | Out-Null
if (-not (Test-Path -LiteralPath $zipPath)) {
    if (Get-Command gh -ErrorAction SilentlyContinue) {
        gh release download $Version --repo Devolutions/UniGetUI --pattern $assetName --dir $CacheDirectory | Out-Host
    } else {
        Invoke-WebRequest -Uri $url -OutFile $zipPath -UseBasicParsing
    }
}
if (-not (Test-Path -LiteralPath $zipPath)) { throw "UniGetUI archive was not downloaded: $url" }
$actual = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
if ($actual -ne $expectedSha256) { throw "UniGetUI archive checksum mismatch: expected $expectedSha256, got $actual" }

if (-not (Test-Path -LiteralPath $checksumPath)) {
    try { Invoke-WebRequest -Uri "https://github.com/Devolutions/UniGetUI/releases/download/$Version/checksums.txt" -OutFile $checksumPath -UseBasicParsing } catch { Write-Warning 'Official checksums.txt not fetched; pinned archive hash was still verified.' }
}
if ((Test-Path -LiteralPath $checksumPath) -and -not (Select-String -Path $checksumPath -Pattern $expectedSha256 -SimpleMatch -Quiet)) {
    throw 'Pinned checksum was not found in official checksums.txt.'
}

if (Test-Path -LiteralPath $Destination) { Remove-Item -LiteralPath $Destination -Recurse -Force }
New-Item -ItemType Directory -Force -Path $Destination | Out-Null
Expand-Archive -LiteralPath $zipPath -DestinationPath $Destination -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'UNIGETUI-LICENSE.txt') -Destination (Join-Path $Destination 'LICENSE') -Force
foreach ($required in 'UniGetUI.exe', 'uniget.exe', 'LICENSE', 'THIRD-PARTY-NOTICES.txt') {
    if (-not (Test-Path -LiteralPath (Join-Path $Destination $required))) { throw "UniGetUI bundle is incomplete: missing $required" }
}
Write-Output "UniGetUI $Version verified and extracted to $Destination"
