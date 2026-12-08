# Windows x64 pure-engine shell exporter, zero-copyright GDPC/Zip auditor, and headless smoke runner (M11-4 #360, ADR-0010).
# Intentionally named Package-Win64.ps1 (not Prepare-*.ps1) to stay distinct from assets prepare wrappers.
[CmdletBinding(PositionalBinding = $false)]
param(
    [string]$Version = '',
    [string]$OutDir = '',
    [string]$GodotPath = '',
    [string]$TemplatesDir = '',
    [int]$TimeoutSeconds = 600
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$gameProjectDir = Join-Path $repoRoot 'src/Pal.Game'
$gameCsproj = Join-Path $gameProjectDir 'Pal.Game.csproj'
$extractCsproj = Join-Path $repoRoot 'tools/Pal.Extract/Pal.Extract.csproj'
$utf8NoBom = [Text.UTF8Encoding]::new($false)

Import-Module (Join-Path $repoRoot 'scripts/pal/PalCommon.psm1') -Force

$script:TemplateVersionDirName = Get-PinnedGodotTemplateVersionDirName
$script:PinnedGodotVersion = Get-PinnedGodotVersion

function Assert-ExportTemplatesReady {
    param(
        [string]$ExplicitDir,
        [string]$GodotExe = ''
    )
    $isSelfContained = [string]::IsNullOrWhiteSpace($ExplicitDir) -and (Test-GodotSelfContainedMode -GodotExe $GodotExe)
    $dir = if ([string]::IsNullOrWhiteSpace($ExplicitDir)) {
        Resolve-GodotExportTemplateDirectory -GodotExe $GodotExe
    } else {
        [IO.Path]::GetFullPath($ExplicitDir)
    }
    $installHint = if ($isSelfContained) {
        "./pal.ps1 godot install-templates --destination `"$dir`""
    } else {
        './pal.ps1 godot install-templates'
    }
    if (-not (Test-CompleteGodotExportTemplates -DirPath $dir)) {
        throw "Godot export templates ($script:TemplateVersionDirName) not ready in $dir. Run ``$installHint`` first."
    }
    return $dir
}

function Invoke-ProcessWithTimeout {
    param(
        [Parameter(Mandatory)][string]$File,
        [Parameter(Mandatory)][string[]]$Arguments,
        [Parameter(Mandatory)][string]$WorkingDirectory,
        [Parameter(Mandatory)][int]$TimeoutSec,
        [string[]]$RemoveEnvVars = @(),
        [hashtable]$SetEnvVars = @{}
    )
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = $File
    $info.WorkingDirectory = $WorkingDirectory
    $info.UseShellExecute = $false
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $info.StandardOutputEncoding = $utf8NoBom
    $info.StandardErrorEncoding = $utf8NoBom
    foreach ($arg in $Arguments) {
        $info.ArgumentList.Add($arg)
    }
    foreach ($envName in $RemoveEnvVars) {
        [void]$info.Environment.Remove($envName)
    }
    foreach ($k in $SetEnvVars.Keys) {
        $info.Environment[[string]$k] = [string]$SetEnvVars[$k]
    }

    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $info
    try {
        $null = $process.Start()
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit($TimeoutSec * 1000)) {
            try { $process.Kill($true) } catch { }
            [void]$process.WaitForExit(5000)
            $partialOut = if ($stdoutTask.Wait(2000)) { $stdoutTask.Result } else { '<stdout unavailable>' }
            $partialErr = if ($stderrTask.Wait(2000)) { $stderrTask.Result } else { '<stderr unavailable>' }
            throw "Process '$File' timed out after $TimeoutSec seconds (process tree killed).`nPartial stdout:`n$partialOut`nPartial stderr:`n$partialErr"
        }
        return [ordered]@{
            ExitCode = $process.ExitCode
            StdOut   = $stdoutTask.GetAwaiter().GetResult()
            StdErr   = $stderrTask.GetAwaiter().GetResult()
        }
    } finally {
        $process.Dispose()
    }
}

function Get-DefaultDevVersion {
    param([string]$Root)
    Push-Location $Root
    try {
        $sha = (& git rev-parse --short HEAD 2>$null | Out-String).Trim()
        if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($sha)) {
            return "v0.0.0-dev.$sha"
        }
        return 'v0.0.0-dev.local'
    } finally {
        Pop-Location
    }
}

function Get-ReadmeAssetsContent {
    param([Parameter(Mandatory)][string]$PackageVersion)
    $template = @'
godot-pal (__VERSION__) — Windows x64 Pure-Engine Shell Package
====================================================================

1. Zero-Copyright Declaration / 零版权声明
-------------------------------------------
This portable package contains ONLY the godot-pal engine runtime and scripts.
It contains ZERO original copyrighted game archives (*.MKF, *.SLF, M.MSG, WORD.DAT)
and ZERO derived T3Real assets, audio, or videos.

本便携发行包仅包含 godot-pal 纯引擎运行时与脚本，不包含任何原版游戏数据（*.MKF、
*.SLF、M.MSG、WORD.DAT）或任何派生美术、音频、过场视频资产。

2. Required External Asset Packs / 必需外部原生资产包
------------------------------------------------------
To play, you must generate the following two required external packs locally from
your own legally obtained original game data:

  - pal-assets.pck  (scenes, sprites, dialogue, data tables, cutscenes)
  - pal-audio.pck   (full BGM & SFX audio)

Optional incremental override packs named `pal-patch-*.pck` placed in the same
directory are mounted automatically in ascending filename order.

3. How to Generate External Packs / 本机生成外部资产包命令
----------------------------------------------------------
From the godot-pal repository root, set PAL_RAW_DATA_DIR to your local original
game data directory, then run:

  pwsh -NoProfile -NonInteractive -File ./pal.ps1 assets prepare --scope full
  pwsh -NoProfile -NonInteractive -File ./pal.ps1 assets pack --scope full

Output files will be written to `.artifacts/asset-packs/`.

4. Placement & Lookup Order / 放置路径与查找优先级
---------------------------------------------------
At startup, the exported client looks for `pal-assets.pck` and `pal-audio.pck`
in the following strict fail-closed priority order (no silent fallback):

  1) CLI argument:           Pal.Game.exe -- --assets-pck-dir <dir>
  2) Environment variable:   PAL_ASSETS_PACK_DIR=<dir>
  3) Executable directory:   Same folder as Pal.Game.exe (top-level only)

5. Saves & Settings / 存档与设置落盘位置
-----------------------------------------
Player saves and desktop settings are stored in Godot's `user://` directory:
  %APPDATA%\Godot\app_userdata\godot-pal\
This package directory can remain read-only after extraction.
'@
    return $template.Replace('__VERSION__', $PackageVersion)
}

$stagingBase = ''
$smokeBase = ''
$createdEphemeralSln = $false
$ephemeralSlnPath = Join-Path $gameProjectDir 'Pal.Game.sln'

try {
    if ($TimeoutSeconds -lt 30 -or $TimeoutSeconds -gt 7200) {
        throw "-TimeoutSeconds must be between 30 and 7200 (got $TimeoutSeconds)."
    }

    $resolvedVersion = if ([string]::IsNullOrWhiteSpace($Version)) {
        Get-DefaultDevVersion -Root $repoRoot
    } else {
        Assert-SafePackageVersion -Version $Version -OptionName '-Version'
    }

    $resolvedOutDir = if ([string]::IsNullOrWhiteSpace($OutDir)) {
        [IO.Path]::GetFullPath((Join-Path $repoRoot '.artifacts/package/win64'))
    } else {
        Resolve-PathUnderRoot -Root $repoRoot -Path $OutDir
    }
    if ([IO.File]::Exists($resolvedOutDir)) {
        throw "Output path is an existing file: $resolvedOutDir"
    }

    Invoke-WithPalEngineSerialLock -OwnerLabel 'package-win64' -RepositoryRoot $repoRoot -ScriptBlock {
    # Step 1: Verify pinned Godot 4.7.2 .NET and 4.7.2.stable.mono export templates BEFORE redirecting user:// env vars
    Write-Host '==> [1/7] Verifying Godot 4.7.2 .NET and export templates (4.7.2.stable.mono)'
    $godot = Resolve-ReadyGodotBinary -ExplicitPath $GodotPath
    $tplDir = Assert-ExportTemplatesReady -ExplicitDir $TemplatesDir -GodotExe $godot
    $isoEnv = Get-PalIsolatedUserEnv -RepositoryRoot $repoRoot -GodotExe $godot -LinkExportTemplates -ExplicitExportTemplatesDir $tplDir
    $isoEnvTable = @{}
    foreach ($k in $isoEnv.Keys) { $isoEnvTable[[string]$k] = [string]$isoEnv[$k] }
    Write-Host "Godot ready: $script:PinnedGodotVersion; templates ready: $script:TemplateVersionDirName"

    # Step 2: Godot headless import warmup
    Write-Host '==> [2/7] Running Godot headless import for src/Pal.Game'
    $importRes = Invoke-ProcessWithTimeout -File $godot `
        -Arguments @('--headless', '--path', $gameProjectDir, '--editor', '--import') `
        -WorkingDirectory $repoRoot -TimeoutSec $TimeoutSeconds `
        -SetEnvVars $isoEnvTable
    if ($importRes.ExitCode -ne 0) {
        throw "Godot import failed (exit $($importRes.ExitCode)):`n$($importRes.StdOut)`n$($importRes.StdErr)"
    }

    # Step 3: Release build of Pal.Game (and Pal.Extract for pure .NET audit)
    Write-Host '==> [3/7] Building src/Pal.Game/Pal.Game.csproj (Release)'
    $buildRes = Invoke-ProcessWithTimeout -File 'dotnet' `
        -Arguments @('build', $gameCsproj, '-c', 'Release', '--disable-build-servers', '--nologo') `
        -WorkingDirectory $repoRoot -TimeoutSec ([Math]::Min($TimeoutSeconds, 300))
    if ($buildRes.ExitCode -ne 0) {
        throw "dotnet build Pal.Game.csproj (Release) failed (exit $($buildRes.ExitCode)):`n$($buildRes.StdOut)`n$($buildRes.StdErr)"
    }
    $extractBuildRes = Invoke-ProcessWithTimeout -File 'dotnet' `
        -Arguments @('build', $extractCsproj, '-c', 'Release', '--disable-build-servers', '--nologo', '--verbosity', 'quiet') `
        -WorkingDirectory $repoRoot -TimeoutSec ([Math]::Min($TimeoutSeconds, 300))
    if ($extractBuildRes.ExitCode -ne 0) {
        throw "dotnet build Pal.Extract.csproj (Release) failed (exit $($extractBuildRes.ExitCode)):`n$($extractBuildRes.StdOut)`n$($extractBuildRes.StdErr)"
    }
    $extractDll = Join-Path $repoRoot 'tools/Pal.Extract/bin/Release/net10.0/Pal.Extract.dll'
    if (-not (Test-Path -LiteralPath $extractDll -PathType Leaf)) {
        throw "Expected built Pal.Extract.dll not found: $extractDll"
    }

    # Step 4: Headless Windows Desktop Release export into clean staging directory
    $topDirName = "godot-pal-$resolvedVersion-win-x64"
    $zipFileName = "godot-pal-$resolvedVersion-win-x64-engine.zip"
    $stagingBase = Join-Path ([IO.Path]::GetTempPath()) ('pal-win64-stage-' + [guid]::NewGuid().ToString('N'))
    $stagingZipRoot = Join-Path $stagingBase 'ziproot'
    $stagingTopDir = Join-Path $stagingZipRoot $topDirName
    [void][IO.Directory]::CreateDirectory($stagingTopDir)

    $exportExePath = Join-Path $stagingTopDir 'Pal.Game.exe'
    Write-Host "==> [4/7] Exporting headless Windows Desktop Release shell ($topDirName)"
    # GodotTools.Export.ExportPlugin requires <projectDir>/<assembly_name>.sln to exist before it will
    # publish data_Pal.Game_windows_x86_64/ and strip .cs files; repo keeps a single GodotPal.sln at root,
    # so stage an ephemeral Pal.Game.sln for the duration of the export and remove it in finally.
    if (-not (Test-Path -LiteralPath $ephemeralSlnPath -PathType Leaf)) {
        $ephemeralSlnContent = @'
Microsoft Visual Studio Solution File, Format Version 12.00
# Visual Studio Version 17
Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Pal.Game", "Pal.Game.csproj", "{A9DDA4B9-98B1-438F-A942-1779F3663AA6}"
EndProject
Global
	GlobalSection(SolutionConfigurationPlatforms) = preSolution
		Debug|Any CPU = Debug|Any CPU
		ExportDebug|Any CPU = ExportDebug|Any CPU
		ExportRelease|Any CPU = ExportRelease|Any CPU
		Release|Any CPU = Release|Any CPU
	EndGlobalSection
	GlobalSection(ProjectConfigurationPlatforms) = postSolution
		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.Debug|Any CPU.ActiveCfg = Debug|Any CPU
		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.Debug|Any CPU.Build.0 = Debug|Any CPU
		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.ExportDebug|Any CPU.ActiveCfg = ExportDebug|Any CPU
		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.ExportDebug|Any CPU.Build.0 = ExportDebug|Any CPU
		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.ExportRelease|Any CPU.ActiveCfg = ExportRelease|Any CPU
		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.ExportRelease|Any CPU.Build.0 = ExportRelease|Any CPU
		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.Release|Any CPU.ActiveCfg = Release|Any CPU
		{A9DDA4B9-98B1-438F-A942-1779F3663AA6}.Release|Any CPU.Build.0 = Release|Any CPU
	EndGlobalSection
EndGlobal
'@
        [IO.File]::WriteAllText($ephemeralSlnPath, $ephemeralSlnContent, $utf8NoBom)
        $createdEphemeralSln = $true
    }
    $exportEnvVars = @{
        DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER = '1'
        MSBUILDDISABLENODEREUSE              = '1'
        UseSharedCompilation                 = 'false'
    }
    foreach ($k in $isoEnvTable.Keys) { $exportEnvVars[$k] = $isoEnvTable[$k] }
    $exportRes = Invoke-ProcessWithTimeout -File $godot `
        -Arguments @('--headless', '--path', $gameProjectDir, '--export-release', 'Windows Desktop', $exportExePath) `
        -WorkingDirectory $repoRoot -TimeoutSec $TimeoutSeconds `
        -SetEnvVars $exportEnvVars
    $exportCombined = ($exportRes.StdOut + "`n" + $exportRes.StdErr) -replace '\x1B\[[0-?]*[ -/]*[@-~]', ''
    if ($exportRes.ExitCode -ne 0 -or $exportCombined -match '(?im)^\s*(ERROR:|Unhandled exception)') {
        throw "Godot headless export failed (exit $($exportRes.ExitCode)):`n$exportCombined"
    }

    $readmePath = Join-Path $stagingTopDir 'README-ASSETS.txt'
    [IO.File]::WriteAllText($readmePath, (Get-ReadmeAssetsContent -PackageVersion $resolvedVersion), $utf8NoBom)

    # Step 5 & 6: Create portable .zip, run pure .NET GDPC/Zip zero-copyright audit, and emit SHA256SUMS.txt + pck-manifest.txt
    Write-Host '==> [5/7] Creating portable zip and running pure .NET GDPC/Zip zero-copyright audit'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $stagedZipPath = Join-Path $stagingBase $zipFileName
    $stagedManifestPath = Join-Path $stagingBase 'pck-manifest.txt'
    [IO.Compression.ZipFile]::CreateFromDirectory($stagingZipRoot, $stagedZipPath, [IO.Compression.CompressionLevel]::Optimal, $false)

    $auditRes = Invoke-ProcessWithTimeout -File 'dotnet' `
        -Arguments @(
            'exec', $extractDll,
            'audit-shell-package',
            '--export-dir', $stagingTopDir,
            '--zip', $stagedZipPath,
            '--top-level', $topDirName,
            '--manifest-out', $stagedManifestPath
        ) `
        -WorkingDirectory $repoRoot -TimeoutSec 120
    if (-not [string]::IsNullOrWhiteSpace($auditRes.StdOut)) {
        Write-Host $auditRes.StdOut.TrimEnd()
    }
    if ($auditRes.ExitCode -ne 0) {
        throw "Zero-copyright GDPC/Zip audit failed (exit $($auditRes.ExitCode)):`n$($auditRes.StdErr)"
    }

    Write-Host "==> [6/7] Publishing portable package, SHA256SUMS.txt, and pck-manifest.txt to $resolvedOutDir"
    [void][IO.Directory]::CreateDirectory($resolvedOutDir)
    $finalZipPath = Join-Path $resolvedOutDir $zipFileName
    $finalManifestPath = Join-Path $resolvedOutDir 'pck-manifest.txt'
    $finalShaPath = Join-Path $resolvedOutDir 'SHA256SUMS.txt'

    Copy-Item -LiteralPath $stagedZipPath -Destination $finalZipPath -Force
    Copy-Item -LiteralPath $stagedManifestPath -Destination $finalManifestPath -Force
    $zipSha256 = (Get-FileHash -LiteralPath $finalZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    [IO.File]::WriteAllText($finalShaPath, "$zipSha256  $zipFileName`n", $utf8NoBom)
    Write-Host "SHA256 ($zipFileName): $zipSha256"

    # Step 7: Three headless smoke checks from an extracted independent directory
    Write-Host '==> [7/7] Running 3 headless smoke checks from extracted zip'
    $smokeBase = Join-Path ([IO.Path]::GetTempPath()) ('pal-win64-smoke-' + [guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($smokeBase)
    [IO.Compression.ZipFile]::ExtractToDirectory($finalZipPath, $smokeBase)

    $smokeTopDir = Join-Path $smokeBase $topDirName
    $consoleExe = Join-Path $smokeTopDir 'Pal.Game.console.exe'
    if (-not (Test-Path -LiteralPath $consoleExe -PathType Leaf)) {
        throw "Extracted zip is missing expected console wrapper: $consoleExe"
    }

    # Smoke 1: Default no-arg headless -> exit 1 + expected missing-assets diagnostic on stderr (never blocks on modal alert)
    Write-Host '  [smoke 1/3] Pal.Game.console.exe --headless (expect exit 1 + missing-assets stderr)'
    $smoke1 = Invoke-ProcessWithTimeout -File $consoleExe `
        -Arguments @('--headless') `
        -WorkingDirectory $smokeTopDir -TimeoutSec 60 `
        -RemoveEnvVars @('PAL_ASSETS_PACK_DIR') `
        -SetEnvVars $isoEnvTable
    if ($smoke1.ExitCode -ne 1) {
        throw "Smoke 1 failed: expected exit code 1, got $($smoke1.ExitCode).`nstdout:`n$($smoke1.StdOut)`nstderr:`n$($smoke1.StdErr)"
    }
    if ($smoke1.StdErr -notmatch 'pal-assets\.pck' -or $smoke1.StdErr -notmatch 'Missing required external asset pack') {
        throw "Smoke 1 failed: stderr did not contain expected missing-assets diagnostic.`nstderr:`n$($smoke1.StdErr)"
    }
    Write-Host '  PASS smoke 1/3 (default no-arg fail-closed on missing external .pck)'

    # Smoke 2: Invalid user CLI flag -> exit 1 + flag-specific diagnostic on stderr (must not false-pass on missing-assets stderr)
    Write-Host '  [smoke 2/3] Pal.Game.console.exe --headless -- --unknown-smoke-flag (expect exit 1 + diagnostic stderr)'
    $smoke2 = Invoke-ProcessWithTimeout -File $consoleExe `
        -Arguments @('--headless', '--', '--unknown-smoke-flag') `
        -WorkingDirectory $smokeTopDir -TimeoutSec 60 `
        -RemoveEnvVars @('PAL_ASSETS_PACK_DIR') `
        -SetEnvVars $isoEnvTable
    if ($smoke2.ExitCode -ne 1) {
        throw "Smoke 2 failed: expected exit code 1, got $($smoke2.ExitCode).`nstdout:`n$($smoke2.StdOut)`nstderr:`n$($smoke2.StdErr)"
    }
    if ($smoke2.StdErr -notmatch '--unknown-smoke-flag' -or $smoke2.StdErr -match 'Missing required external asset pack') {
        throw "Smoke 2 failed: expected invalid-flag diagnostic mentioning '--unknown-smoke-flag' (not missing-assets error).`nstderr:`n$($smoke2.StdErr)"
    }
    Write-Host '  PASS smoke 2/3 (invalid flag fail-closed)'

    # Smoke 3: Version check -> exit 0 + exact pinned Godot version string
    Write-Host '  [smoke 3/3] Pal.Game.console.exe --version (expect exit 0 + pinned Godot 4.7.2 version)'
    $smoke3 = Invoke-ProcessWithTimeout -File $consoleExe `
        -Arguments @('--version') `
        -WorkingDirectory $smokeTopDir -TimeoutSec 30 `
        -RemoveEnvVars @('PAL_ASSETS_PACK_DIR') `
        -SetEnvVars $isoEnvTable
    $smoke3Version = ($smoke3.StdOut + "`n" + $smoke3.StdErr).Trim()
    if ($smoke3.ExitCode -ne 0 -or $smoke3Version -cne $script:PinnedGodotVersion) {
        throw "Smoke 3 failed: expected exit 0 and version '$script:PinnedGodotVersion', got exit $($smoke3.ExitCode) and output '$smoke3Version'."
    }
    Write-Host "  PASS smoke 3/3 (version=$smoke3Version)"

    Write-Host "PASS package win64: $zipFileName (all 7 steps passed)"
    } # end Invoke-WithPalEngineSerialLock
    exit 0
} catch {
    [Console]::Error.WriteLine("Package-Win64 failed: $($_.Exception.Message)")
    exit 1
} finally {
    if ($createdEphemeralSln -and (Test-Path -LiteralPath $ephemeralSlnPath -PathType Leaf)) {
        Remove-Item -LiteralPath $ephemeralSlnPath -Force -ErrorAction SilentlyContinue
    }
    foreach ($tmpDir in @($smokeBase, $stagingBase)) {
        if (-not [string]::IsNullOrWhiteSpace($tmpDir) -and (Test-Path -LiteralPath $tmpDir)) {
            Remove-Item -LiteralPath $tmpDir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}
