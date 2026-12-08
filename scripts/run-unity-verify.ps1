#requires -Version 7.0
<#
.SYNOPSIS
    Runs a Unity Editor method (typically an AvaTrack verification suite) in batch mode and reports the result.

.DESCRIPTION
    Unity.exe is a GUI-subsystem executable, so `& Unity.exe ...` returns immediately in PowerShell.
    This script launches it with Start-Process -Wait so the caller actually blocks until Unity exits,
    then surfaces the log path and a machine-readable summary.

    The Unity version is read from ProjectSettings/ProjectVersion.txt unless -UnityPath is supplied,
    so the same command keeps working after an editor upgrade.

.PARAMETER ExecuteMethod
    Fully qualified static method, e.g. AvaTrack.Editor.M2VerificationSuite.RunAll.

.PARAMETER ProjectPath
    Unity project folder. Defaults to ..\unity-app relative to this script.

.EXAMPLE
    ./scripts/run-unity-verify.ps1 -ExecuteMethod AvaTrack.Editor.M2VerificationSuite.RunAll
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$ExecuteMethod,

    [string]$ProjectPath,

    [string]$UnityPath,

    [string]$LogName,

    [int]$TimeoutSeconds = 1800
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $ProjectPath) {
    $ProjectPath = Join-Path $repoRoot 'unity-app'
}
$ProjectPath = (Resolve-Path $ProjectPath).Path

$versionFile = Join-Path $ProjectPath 'ProjectSettings\ProjectVersion.txt'
if (-not (Test-Path $versionFile)) {
    throw "Not a Unity project (missing ProjectVersion.txt): $ProjectPath"
}

if (-not $UnityPath) {
    $editorVersion = ($(Get-Content $versionFile |
        Where-Object { $_ -match '^m_EditorVersion:' }) -split ':')[1].Trim()
    $UnityPath = Join-Path ${env:ProgramFiles} "Unity\Hub\Editor\$editorVersion\Editor\Unity.exe"
    if (-not (Test-Path $UnityPath)) {
        throw "Unity $editorVersion not found at $UnityPath. Pass -UnityPath explicitly."
    }
}
elseif (-not (Test-Path $UnityPath)) {
    throw "Unity not found at $UnityPath"
}

if (-not $LogName) {
    $LogName = ($ExecuteMethod -split '\.')[-2..-1] -join '-'
}

$logDir = Join-Path $ProjectPath 'Logs'
New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$logPath = Join-Path $logDir "$LogName.log"
if (Test-Path $logPath) {
    Remove-Item $logPath -Force
}

Write-Host "Unity:   $UnityPath"
Write-Host "Project: $ProjectPath"
Write-Host "Method:  $ExecuteMethod"
Write-Host "Log:     $logPath"

$arguments = @(
    '-batchmode'
    '-quit'
    '-projectPath', $ProjectPath
    '-logFile', $logPath
    '-executeMethod', $ExecuteMethod
)

$timer = [System.Diagnostics.Stopwatch]::StartNew()
$process = Start-Process -FilePath $UnityPath -ArgumentList $arguments -Wait -PassThru -NoNewWindow
$timer.Stop()

$log = if (Test-Path $logPath) { Get-Content $logPath -Raw } else { '' }

# Hard compile failures show up as error CS#### and abort before the method runs.
$compileErrors = @($log -split "`n" | Where-Object { $_ -match 'error CS\d+' } | Select-Object -Unique)

$suiteLines = @($log -split "`n" | Where-Object { $_ -match '\[M\d|VerificationSuite\]' })

Write-Host ''
Write-Host ("Elapsed: {0:n1}s   Exit code: {1}" -f $timer.Elapsed.TotalSeconds, $process.ExitCode)

if ($compileErrors.Count -gt 0) {
    Write-Host ''
    Write-Host "COMPILE ERRORS:" -ForegroundColor Red
    $compileErrors | ForEach-Object { Write-Host "  $_" }
}

if ($suiteLines.Count -gt 0) {
    Write-Host ''
    Write-Host "SUITE OUTPUT:"
    $suiteLines | ForEach-Object { Write-Host "  $_" }
}

$reportDirs = @(
    (Join-Path $ProjectPath 'artifacts\verification')
) | Where-Object { Test-Path $_ }

if ($reportDirs) {
    Write-Host ''
    Write-Host "REPORTS:"
    $reportDirs | ForEach-Object {
        Get-ChildItem $_ -Filter '*.json' -File -ErrorAction SilentlyContinue |
            ForEach-Object { Write-Host "  $($_.FullName)" }
    }
}

exit $process.ExitCode
