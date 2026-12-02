# Optional offline AVI (1..6.avi) -> OGV (VideoStreamTheora) transcode helper (M9-9 #314).
# Gracefully skips with exit 0 when ffmpeg is unavailable or original AVI files are absent,
# allowing runtime fallback to built-in RNG/FBP/Splash cutscenes.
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
$comparison = if ($IsWindows) { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
function Test-Inside([string]$Child, [string]$Parent) {
    $Child.Equals($Parent, $comparison) -or $Child.StartsWith($Parent.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar, $comparison)
}

$outputRoot = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($OutputPath))
if (-not (Test-Inside $outputRoot $assets)) {
    [Console]::Error.WriteLine('Prepare-CutsceneVideos failed: OutputPath must be under src/Pal.Game/Assets (gitignored local cache).')
    exit 1
}

if (-not [IO.Directory]::Exists($AviInputPath)) {
    Write-Host 'PAL_PREPARE_CUTSCENE_VIDEOS:transcoded=0;fallback=builtin;reason=avi-input-missing'
    exit 0
}

$ffmpeg = $null
if (-not [string]::IsNullOrWhiteSpace($FfmpegPath)) {
    if ([IO.File]::Exists($FfmpegPath)) { $ffmpeg = $FfmpegPath }
} else {
    $cmd = Get-Command ffmpeg -ErrorAction SilentlyContinue
    if ($cmd) { $ffmpeg = $cmd.Source }
}

if (-not $ffmpeg) {
    Write-Host 'PAL_PREPARE_CUTSCENE_VIDEOS:transcoded=0;fallback=builtin;reason=ffmpeg-unavailable'
    exit 0
}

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
    if ($match) { $found += @{ Avi = $match.FullName; Ogv = ($name -replace '\.avi$', '.ogv') } }
}

if ($found.Count -eq 0) {
    Write-Host 'PAL_PREPARE_CUTSCENE_VIDEOS:transcoded=0;fallback=builtin;reason=no-avi-files'
    exit 0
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
            continue
        }
        $null = $outTask.GetAwaiter().GetResult()
        $null = $errTask.GetAwaiter().GetResult()
        if ($proc.ExitCode -eq 0 -and [IO.File]::Exists($target) -and (Get-Item -LiteralPath $target).Length -gt 0) {
            $transcoded++
        }
    } finally {
        $proc.Dispose()
    }
}

Write-Host "PAL_PREPARE_CUTSCENE_VIDEOS:transcoded=$transcoded;fallback=$(if ($transcoded -gt 0) { 'video-available' } else { 'builtin' })"
exit 0
