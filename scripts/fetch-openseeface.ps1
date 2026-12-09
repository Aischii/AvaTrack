# Downloads OpenSeeFace (BSD-2, github.com/emilianavt/OpenSeeFace) into unity-app/ThirdParty/OpenSeeFace.
# The player build copies Binary/, models/ and the licences into StreamingAssets for the Light tracker.
param([string]$Version = "v1.20.5")
$ErrorActionPreference = "Stop"
$root = Join-Path $PSScriptRoot "..\unity-app\ThirdParty"
$zip = Join-Path $root "OpenSeeFace-$Version.zip"
New-Item -ItemType Directory -Force $root | Out-Null
Invoke-WebRequest "https://github.com/emilianavt/OpenSeeFace/releases/download/$Version/OpenSeeFace-$Version.zip" -OutFile $zip
Expand-Archive $zip -DestinationPath (Join-Path $root "OpenSeeFace") -Force
Remove-Item $zip
Write-Host "OpenSeeFace $Version is in $root\OpenSeeFace"
