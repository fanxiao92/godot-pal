# Headless external native .pck asset packer (M11-3 #359, ADR-0010).
# Intentionally named Pack-ExternalAssets.ps1 (not Prepare-*.ps1) to stay distinct from assets prepare wrappers.
[CmdletBinding(PositionalBinding = $false)]
param(
    [Parameter(Mandatory)][string]$SourceDir,
    [Parameter(Mandatory)][string]$OutDir,
    [string]$Only = 'all',
    [string]$PrepareSignature = 'manual',
    [string]$ImportedDir = '',
    [string]$GodotPath = '',
    [int]$TimeoutSeconds = 1800
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$projectDir = Join-Path $repoRoot 'src/Pal.Game'
Import-Module (Join-Path $repoRoot 'scripts/pal/PalCommon.psm1') -Force

function Test-PathInside {
    param([string]$Child, [string]$Parent)
    $cmp = if ($IsWindows) { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
    $c = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Child))
    $p = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Parent))
    return $c.Equals($p, $cmp) -or $c.StartsWith($p + [IO.Path]::DirectorySeparatorChar, $cmp)
}

function Invoke-CheckedProcess {
    param(
        [Parameter(Mandatory)][string]$File,
        [Parameter(Mandatory)][string[]]$Arguments,
        [Parameter(Mandatory)][int]$TimeoutSec,
        [string]$RequiredMarker = '',
        [System.Collections.IDictionary]$EnvMap = $null
    )
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $File
    $info.WorkingDirectory = $projectDir
    $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    if ($null -ne $EnvMap) {
        Set-ProcessStartInfoEnvironment -StartInfo $info -EnvMap $EnvMap
    }
    foreach ($arg in $Arguments) {
        $info.ArgumentList.Add($arg)
    }

    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $info
    try {
        $null = $process.Start()
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit($TimeoutSec * 1000)) {
            $process.Kill($true)
            [void]$process.WaitForExit(5000)
            throw "Process '$File' timed out after $TimeoutSec seconds (process tree killed)."
        }
        $stdoutText = $stdoutTask.GetAwaiter().GetResult()
        $stderrText = $stderrTask.GetAwaiter().GetResult()
        $combined = $stdoutText + "`n" + $stderrText
        $plain = $combined -replace '\x1B\[[0-?]*[ -/]*[@-~]', ''
        if ($process.ExitCode -ne 0 -or $plain -match '(?im)^\s*(ERROR:|SCRIPT ERROR:|Unhandled exception|.*\berror (MSB|NU|CS)\d+)') {
            throw "Process '$File' failed (exit $($process.ExitCode)):`n$plain"
        }
        if (-not [string]::IsNullOrEmpty($RequiredMarker) -and -not $plain.Contains($RequiredMarker)) {
            throw "Process '$File' did not emit required marker '$RequiredMarker':`n$plain"
        }
        if (-not [string]::IsNullOrWhiteSpace($stdoutText)) {
            Write-Host $stdoutText.TrimEnd()
        }
    } finally {
        $process.Dispose()
    }
}

try {
    $onlyNorm = if ([string]::IsNullOrWhiteSpace($Only)) { 'all' } else { $Only.Trim().ToLowerInvariant() }
    if ($onlyNorm -notin @('assets', 'audio', 'all')) {
        throw "Invalid -Only value '$Only'. Allowed: assets, audio, all."
    }
    if ($TimeoutSeconds -lt 1 -or $TimeoutSeconds -gt 7200) {
        throw "-TimeoutSeconds must be between 1 and 7200 (got $TimeoutSeconds)."
    }
    if ([string]::IsNullOrWhiteSpace($PrepareSignature)) {
        throw '-PrepareSignature must be non-empty.'
    }

    $sourceRoot = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($SourceDir))
    $outRoot = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($OutDir))
    if (-not [IO.Directory]::Exists($sourceRoot)) {
        throw "Source directory does not exist: $sourceRoot"
    }
    if ([IO.File]::Exists($outRoot)) {
        throw "Output path is an existing file: $outRoot"
    }
    [void][IO.Directory]::CreateDirectory($outRoot)

    $isSharedOutDir = -not (Test-PathInside -Child $outRoot -Parent $repoRoot)

    Invoke-WithPalEngineSerialLock -OwnerLabel 'pack-external-assets' -RepositoryRoot $repoRoot -ScriptBlock {
        $godot = Resolve-ReadyGodotBinary -ExplicitPath $GodotPath
        $isoEnv = Get-PalIsolatedUserEnv -RepositoryRoot $repoRoot -GodotExe $godot

        if ($env:PAL_PACK_SKIP_BUILD -ne '1') {
            $gameProj = Join-Path $projectDir 'Pal.Game.csproj'
            Invoke-CheckedProcess -File 'dotnet' `
                -Arguments @('build', $gameProj, '--disable-build-servers', '--nologo', '--verbosity', 'quiet') `
                -TimeoutSec ([Math]::Min($TimeoutSeconds, 300))
        }

        $godotArgs = [Collections.Generic.List[string]]::new()
        foreach ($a in @('--headless', '--audio-driver', 'Dummy', '--path', $projectDir, 'res://Editor/PackExternalAssets.tscn', '--', '--source-dir', $sourceRoot, '--out-dir', $outRoot, '--only', $onlyNorm, '--prepare-signature', $PrepareSignature)) {
            $godotArgs.Add($a)
        }
        if (-not [string]::IsNullOrWhiteSpace($ImportedDir)) {
            $godotArgs.Add('--imported-dir')
            $godotArgs.Add([IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($ImportedDir)))
        }

        $runPack = {
            Invoke-CheckedProcess -File $godot -Arguments $godotArgs.ToArray() -TimeoutSec $TimeoutSeconds -RequiredMarker 'PAL_PACK_EXTERNAL_ASSETS:' -EnvMap $isoEnv
        }
        if ($isSharedOutDir) {
            Invoke-WithPalSharedCacheWriteLock -OwnerLabel 'pack-external-assets' -ScriptBlock $runPack
        } else {
            & $runPack
        }
    }
    Write-Host "Packed external native asset pack(s) ($onlyNorm) to $outRoot."
    exit 0
} catch {
    [Console]::Error.WriteLine("Pack-ExternalAssets failed: $($_.Exception.Message)")
    exit 1
}
