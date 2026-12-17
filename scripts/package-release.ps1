<#
.SYNOPSIS
    Builds and packages AvaTrack (Windows x64 portable ZIP) and the VCC Exporter VPM repository.
.EXAMPLE
    .\scripts\package-release.ps1 -Version 0.1.0-alpha
#>
[CmdletBinding()]
param(
    [string]$Version = '0.1.0-alpha',
    [string]$BaseUrl,
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $BaseUrl) {
    $BaseUrl = "https://github.com/Aischii/AvaTrack/releases/download/v$Version"
}

$distDir = Join-Path $repoRoot 'dist'
$stagingDir = Join-Path $distDir 'staging\AvaTrack'
$vpmDir = Join-Path $distDir 'vpm'

New-Item -ItemType Directory -Force -Path $distDir | Out-Null

# 1. Build Windows x64 player unless -SkipBuild
if (-not $SkipBuild) {
    $env:AVATRACK_VERSION = $Version
    $pwshExe = Get-Command pwsh -ErrorAction SilentlyContinue
    if (-not $pwshExe) {
        throw 'PowerShell 7 (pwsh) is required to run scripts/run-unity-verify.ps1.'
    }
    & $pwshExe.Source -NoProfile -File (Join-Path $PSScriptRoot 'run-unity-verify.ps1') -ExecuteMethod 'AvaTrack.Editor.M3StudioSceneBuilder.BuildPlayer'
    if ($LASTEXITCODE -ne 0) {
        throw "Unity player build failed with exit code $LASTEXITCODE"
    }
}

$buildDir = Join-Path $repoRoot 'unity-app\Builds\AvaTrack'
$exePath = Join-Path $buildDir 'AvaTrack.exe'
if (-not (Test-Path $exePath)) {
    throw "Missing built player: $exePath"
}

# 2. Stage clean portable Windows x64 folder
if (Test-Path $stagingDir) {
    Remove-Item -Recurse -Force $stagingDir
}
New-Item -ItemType Directory -Force -Path $stagingDir | Out-Null

$excludeTop = @('*_DoNotShip', '*_BackUpThisFolder_ButDontShipItWithYourGame')
Get-ChildItem -Path $buildDir -Force | ForEach-Object {
    $skip = $false
    foreach ($pat in $excludeTop) {
        if ($_.Name -like $pat) { $skip = $true; break }
    }
    if (-not $skip) {
        Copy-Item -Path $_.FullName -Destination (Join-Path $stagingDir $_.Name) -Recurse -Force
    }
}

$licensePath = Join-Path $repoRoot 'LICENSE'
if (Test-Path $licensePath) {
    Copy-Item -Path $licensePath -Destination (Join-Path $stagingDir 'LICENSE') -Force
}
Copy-Item -Path (Join-Path $repoRoot 'packaging\README-QuickStart.txt') -Destination (Join-Path $stagingDir 'README-QuickStart.txt') -Force

# 3. Create Portable ZIP
$portableZip = Join-Path $distDir "AvaTrack-v$Version-win-x64.zip"
if (Test-Path $portableZip) { Remove-Item $portableZip -Force }

$sevenZip = Get-Command 7z -ErrorAction SilentlyContinue
if ($sevenZip) {
    Push-Location (Join-Path $distDir 'staging')
    try {
        & $sevenZip.Source a -tzip -mx=5 $portableZip 'AvaTrack' | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "7z failed with exit code $LASTEXITCODE" }
    }
    finally {
        Pop-Location
    }
}
else {
    Compress-Archive -Path $stagingDir -DestinationPath $portableZip -Force
}

# 4. Package VCC Exporter VPM ZIP + index.json
if (Test-Path $vpmDir) {
    Remove-Item -Recurse -Force $vpmDir
}
New-Item -ItemType Directory -Force -Path $vpmDir | Out-Null

$exporterSrc = Join-Path $repoRoot 'vcc-exporter\Packages\com.avatrack.exporter'
$pkgJsonPath = Join-Path $exporterSrc 'package.json'
$pkgMeta = Get-Content $pkgJsonPath -Raw | ConvertFrom-Json
$pkgName = $pkgMeta.name
$pkgVersion = $pkgMeta.version

$vpmStage = Join-Path $distDir 'staging\vpm-pkg'
if (Test-Path $vpmStage) { Remove-Item -Recurse -Force $vpmStage }
New-Item -ItemType Directory -Force -Path $vpmStage | Out-Null

foreach ($entry in @('package.json', 'package.json.meta', 'README.md', 'README.md.meta', 'Editor', 'Editor.meta')) {
    $srcItem = Join-Path $exporterSrc $entry
    if (Test-Path $srcItem) {
        Copy-Item -Path $srcItem -Destination (Join-Path $vpmStage $entry) -Recurse -Force
    }
}

$vpmZipName = "$pkgName-$pkgVersion.zip"
$vpmZipPath = Join-Path $vpmDir $vpmZipName
if ($sevenZip) {
    Push-Location $vpmStage
    try {
        & $sevenZip.Source a -tzip -mx=5 $vpmZipPath '*' | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "7z failed creating $vpmZipName" }
    }
    finally {
        Pop-Location
    }
}
else {
    Compress-Archive -Path (Join-Path $vpmStage '*') -DestinationPath $vpmZipPath -Force
}

$vpmSha = (Get-FileHash -Path $vpmZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$downloadUrl = ($BaseUrl.TrimEnd('/')) + '/' + $vpmZipName

# Build VPM repository manifest
$vpmDeps = @{}
if ($pkgMeta.vpmDependencies) {
    $pkgMeta.vpmDependencies.PSObject.Properties | ForEach-Object {
        $vpmDeps[$_.Name] = $_.Value
    }
}

$vpmIndex = [ordered]@{
    name     = 'AvaTrack VPM Repository'
    author   = 'AvaTrack Contributors'
    url      = ($BaseUrl.TrimEnd('/')) + '/index.json'
    id       = 'dev.avatrack.vpm'
    packages = [ordered]@{
        $pkgName = [ordered]@{
            versions = [ordered]@{
                $pkgVersion = [ordered]@{
                    name            = $pkgName
                    displayName     = $pkgMeta.displayName
                    version         = $pkgVersion
                    unity           = $pkgMeta.unity
                    description     = $pkgMeta.description
                    author          = $pkgMeta.author
                    license         = $pkgMeta.license
                    url             = $downloadUrl
                    zipSHA256       = $vpmSha
                    vpmDependencies = $vpmDeps
                }
            }
        }
    }
}

$vpmIndexPath = Join-Path $vpmDir 'index.json'
$vpmIndex | ConvertTo-Json -Depth 10 | Set-Content -Path $vpmIndexPath -Encoding UTF8

# 5. Write SHA256SUMS.txt
$sumFiles = @($portableZip, $vpmZipPath, $vpmIndexPath)
$sums = foreach ($f in $sumFiles) {
    $h = (Get-FileHash -Path $f -Algorithm SHA256).Hash.ToLowerInvariant()
    "$h  $(Split-Path -Leaf $f)"
}
$sumsPath = Join-Path $distDir 'SHA256SUMS.txt'
$sums | Set-Content -Path $sumsPath -Encoding UTF8

Write-Output "=== Packaging Complete ($Version) ==="
Get-Item $portableZip, $vpmZipPath, $vpmIndexPath, $sumsPath | Select-Object FullName, Length | Format-Table -AutoSize
Write-Output 'SHA256SUMS:'
Get-Content $sumsPath
