$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$modelsDir = Join-Path $repoRoot 'unity-app\Assets\StreamingAssets\MediaPipeModels'
New-Item -ItemType Directory -Force -Path $modelsDir | Out-Null

$models = @(
    @{
        Name = 'face_landmarker.task'
        Url  = 'https://storage.googleapis.com/mediapipe-models/face_landmarker/face_landmarker/float16/latest/face_landmarker.task'
    },
    @{
        Name = 'pose_landmarker_lite.task'
        Url  = 'https://storage.googleapis.com/mediapipe-models/pose_landmarker/pose_landmarker_lite/float16/latest/pose_landmarker_lite.task'
    },
    @{
        Name = 'pose_landmarker_full.task'
        Url  = 'https://storage.googleapis.com/mediapipe-models/pose_landmarker/pose_landmarker_full/float16/latest/pose_landmarker_full.task'
    },
    @{
        Name = 'hand_landmarker.task'
        Url  = 'https://storage.googleapis.com/mediapipe-models/hand_landmarker/hand_landmarker/float16/latest/hand_landmarker.task'
    }
)

foreach ($m in $models) {
    $dest = Join-Path $modelsDir $m.Name
    if (Test-Path $dest) {
        Write-Output "Already exists: $($m.Name) ($((Get-Item $dest).Length) bytes)"
        continue
    }
    Write-Output "Downloading $($m.Name)..."
    curl.exe -L --fail --silent --show-error -o $dest $m.Url
    if ($LASTEXITCODE -ne 0) {
        throw "Failed to download $($m.Name) from $($m.Url)"
    }
    Write-Output "Downloaded $($m.Name) ($((Get-Item $dest).Length) bytes)"
}

Get-ChildItem $modelsDir -Filter '*.task' | Select-Object Name, Length
