# Conditional offline AVI (1..6.avi) -> OGV (VideoStreamTheora) transcode helper (ADR-0017).
# Scans PAL_RAW_DATA_DIR for 1..6.avi FIRST:
# - If no source AVI files exist: legally skips with exit 0 and explicit marker.
# - If source AVI files exist: requires ffmpeg and fails closed (exit 1) if ffmpeg is missing
#   or any AVI transcode fails or times out.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$AviInputPath,
    [Parameter(Mandatory = $true)][string]$OutputPath,
    [string]$FfmpegPath = '',
    [ValidateRange(1, 600)][int]$TimeoutSeconds = 120
)
$ErrorActionPreference = 'Stop'

$project = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../src/Pal.Game'))
$assets = [IO.Path]::GetFullPath((Join-Path $project 'Assets'))
$cacheRoot = if (-not [string]::IsNullOrWhiteSpace($env:PAL_CACHE_DIR)) {
    [IO.Path]::GetFullPath($env:PAL_CACHE_DIR)
} elseif ($IsWindows -and -not [string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
    [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'godot-pal-cache'))
} else {
    $homeDir = [Environment]::GetFolderPath([Environment+SpecialFolder]::UserProfile)
    if ([string]::IsNullOrWhiteSpace($homeDir)) { $homeDir = [IO.Path]::GetTempPath() }
    [IO.Path]::GetFullPath((Join-Path $homeDir '.cache/godot-pal-cache'))
}
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$comparison = if ($IsWindows) { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
function Test-Inside([string]$Child, [string]$Parent) {
    $p = $Parent.TrimEnd([IO.Path]::DirectorySeparatorChar)
    $Child.Equals($p, $comparison) -or $Child.StartsWith($p + [IO.Path]::DirectorySeparatorChar, $comparison)
}

$outputRoot = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($OutputPath))
if (-not (Test-Inside $outputRoot $assets) -and -not (Test-Inside $outputRoot $cacheRoot) -and -not (Test-Inside $outputRoot $tempRoot)) {
    [Console]::Error.WriteLine('Prepare-CutsceneVideos failed: OutputPath must be under staging cache, temp directory, or src/Pal.Game/Assets.')
    exit 1
}

if (-not [IO.Directory]::Exists($AviInputPath)) {
    Write-Host 'PAL_PREPARE_CUTSCENE_VIDEOS:transcoded=0;skipped=true;reason=avi-input-missing'
    exit 0
}

# Scan 1..6.avi FIRST before checking ffmpeg.
$searchDirs = @($AviInputPath)
$aviSubdir = Get-ChildItem -LiteralPath $AviInputPath -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -ieq 'avi' } | Select-Object -First 1
if ($aviSubdir) { $searchDirs += $aviSubdir.FullName }

$aviNames = @('1.avi', '2.avi', '3.avi', '4.avi', '5.avi', '6.avi')
$found = @()
foreach ($name in $aviNames) {
    $match = $null
    foreach ($dir in $searchDirs) {
        $match = Get-ChildItem -LiteralPath $dir -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -ieq $name } | Select-Object -First 1
        if ($match) { break }
    }
    if ($match) { $found += @{ Avi = $match.FullName; Ogv = ($name -replace '\.avi$', '.ogv'); Name = $name } }
}

if ($found.Count -eq 0) {
    Write-Host 'PAL_PREPARE_CUTSCENE_VIDEOS:transcoded=0;skipped=true;reason=no-avi-files'
    exit 0
}

# Source AVIs are present: ffmpeg is mandatory (fail-closed).
$ffmpeg = $null
if (-not [string]::IsNullOrWhiteSpace($FfmpegPath)) {
    if ([IO.File]::Exists($FfmpegPath)) { $ffmpeg = $FfmpegPath }
} else {
    $cmd = Get-Command ffmpeg -ErrorAction SilentlyContinue
    if ($cmd) { $ffmpeg = $cmd.Source }
}

if (-not $ffmpeg) {
    [Console]::Error.WriteLine("Prepare-CutsceneVideos failed: found $($found.Count) source AVI file(s) ($($found.Name -join ', ')) but ffmpeg is unavailable. Install ffmpeg on PATH or pass -FfmpegPath.")
    exit 1
}

$null = New-Item -ItemType Directory -Path $outputRoot -Force
$transcoded = 0
foreach ($item in $found) {
    $target = Join-Path $outputRoot $item.Ogv
    $psi = [Diagnostics.ProcessStartInfo]::new()
    $psi.FileName = $ffmpeg
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    foreach ($a in @('-y', '-loglevel', 'error', '-i', $item.Avi, '-pix_fmt', 'yuv420p', '-c:v', 'libtheora', '-q:v', '7', '-c:a', 'libvorbis', '-q:a', '4', $target)) {
        $psi.ArgumentList.Add($a)
    }
    $proc = [Diagnostics.Process]::new()
    $proc.StartInfo = $psi
    try {
        $null = $proc.Start()
        $outTask = $proc.StandardOutput.ReadToEndAsync()
        $errTask = $proc.StandardError.ReadToEndAsync()
        if (-not $proc.WaitForExit($TimeoutSeconds * 1000)) {
            $proc.Kill($true)
            $proc.WaitForExit()
            [Console]::Error.WriteLine("Prepare-CutsceneVideos failed: ffmpeg timed out after ${TimeoutSeconds}s transcoding $($item.Name).")
            exit 1
        }
        $null = $outTask.GetAwaiter().GetResult()
        $errText = $errTask.GetAwaiter().GetResult()
        if ($proc.ExitCode -ne 0 -or -not [IO.File]::Exists($target) -or (Get-Item -LiteralPath $target).Length -le 0) {
            [Console]::Error.WriteLine("Prepare-CutsceneVideos failed: ffmpeg exit=$($proc.ExitCode) transcoding $($item.Name): $($errText.Trim())")
            exit 1
        }
        $transcoded++
    } finally {
        $proc.Dispose()
    }
}

Write-Host "PAL_PREPARE_CUTSCENE_VIDEOS:transcoded=$transcoded;skipped=false;status=transcoded"
exit 0
