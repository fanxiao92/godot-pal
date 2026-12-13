#!/usr/bin/env pwsh
# Unified cross-platform (pwsh 7) front-door CLI for godot-pal.
# Pure 0/1 exit codes, no auto-retry, no quarantine.
# Intentionally omits [CmdletBinding()] so POSIX-style flags like --out never collide with PowerShell common parameters.
$CliArgs = @($args | ForEach-Object { [string]$_ })

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)

$script:RepoRoot = [IO.Path]::GetFullPath($PSScriptRoot)

Import-Module (Join-Path $script:RepoRoot 'scripts/pal/PalCommon.psm1') -Force -Global
Import-Module (Join-Path $script:RepoRoot 'scripts/pal/AffectedSelection.psm1') -Force
Import-Module (Join-Path $script:RepoRoot 'scripts/pal/TestReport.psm1') -Force
Import-Module (Join-Path $script:RepoRoot 'scripts/pal/T3Assets.psm1') -Force
Import-Module (Join-Path $script:RepoRoot 'scripts/pal/CapabilityLedger.psm1') -Force
Import-Module (Join-Path $script:RepoRoot 'scripts/pal/ArchAndAssets.psm1') -Force

function Import-PalLocalEnv {
    param([Parameter(Mandatory)][string]$Root)
    if ($env:PAL_NO_ENV_LOCAL -eq '1') { return }
    $allowed = @('PAL_RAW_DATA_DIR', 'PAL_REFERENCE_RUNNER_DIR', 'PAL_CACHE_DIR', 'PAL_ASSETS_PACK_DIR')
    $candidates = [Collections.Generic.List[string]]::new()
    $candidates.Add((Join-Path $Root '.env.local'))
    # Also check main repo root when invoked inside a git worktree
    $gitDot = Join-Path $Root '.git'
    if (Test-Path -LiteralPath $gitDot -PathType Leaf) {
        $line = Get-Content -LiteralPath $gitDot -TotalCount 1 -ErrorAction SilentlyContinue
        if ($line -match '^gitdir:\s*(.+)$') {
            $gd = [IO.Path]::GetFullPath($Matches[1].Trim())
            $common = Split-Path (Split-Path $gd -Parent) -Parent
            if ($common) { $candidates.Add((Join-Path $common '.env.local')) }
        }
    }
    foreach ($file in $candidates) {
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { continue }
        foreach ($rawLine in [IO.File]::ReadAllLines($file, [Text.Encoding]::UTF8)) {
            $trimmed = $rawLine.Trim()
            if ($trimmed.Length -eq 0 -or $trimmed.StartsWith('#')) { continue }
            $eq = $trimmed.IndexOf('=')
            if ($eq -le 0) { continue }
            $k = $trimmed.Substring(0, $eq).Trim()
            if ($k -notin $allowed) { continue }
            $existing = [Environment]::GetEnvironmentVariable($k, 'Process')
            if (-not [string]::IsNullOrWhiteSpace($existing)) { continue }
            $v = $trimmed.Substring($eq + 1).Trim().Trim('"').Trim("'")
            if (-not [string]::IsNullOrWhiteSpace($v)) {
                [Environment]::SetEnvironmentVariable($k, $v, 'Process')
            }
        }
    }
}
Import-PalLocalEnv -Root $script:RepoRoot

function Show-Usage {
    @'
Usage:
  pwsh -NoProfile -NonInteractive -File ./pal.ps1 <command> [subcommand] [options]

Commands:
  lint                   Compile Pal.Game + Pal.Game.Tests with mandatory resource-loading analyzers; no engine

  test affected          [T0] Incremental test selection (default when subcommand omitted)
       unit              Run Core, Analyzer, Extract and Solver Unit tests (or --project)
       integration       Run Extract CLI, Solver CLI and Prepare integration tests (or --project)
       game              Run tests/Pal.Game.Tests (Godot headless + GdUnit)
       e2e               [T3] End-to-end GPU YAML regression scenarios (--gpu required)
       full | all        Run committable full suite (map self-check + unit + integration + game)
       check-map         Run MSBuild dependency graph & tests/affected-map.psd1 self-check
       check-ledger      Verify code-derived docs/generated/capabilities-ledger.md zero-drift (--update to regenerate)
       check-arch        Run syntax + boundary + hygiene (-AllDocs) + map + ledger + guardrail build
       lint-guard        Run resource-lint front-door tests with fake compiler/engine processes

  ci   dotnet            [T1/T2 Job 1] Syntax + boundary + map self-check + Unit (coverlet) + CLI integration
       prepare           [T1/T2 Job 2] Prepare integration tests (requires Godot)
       game              [T1/T2 Job 3] Pal.Game.Tests 4 disjoint serial headless partitions (requires Godot)

  godot install          Download pinned official Godot 4.7.2-stable mono (win64/linux)
        install-templates Download & install pinned Godot 4.7.2-stable mono export templates
        locate           Resolve & verify pinned Godot executable version
        import           Warm Godot --headless --editor --import cache for Pal.Game & Pal.Game.Tests

  assets prepare         Prepare T3 shared real-asset cache (default) or wrap scripts/Prepare-*.ps1 (--kind); --scope full auto-runs assets audit
         pack            Pack prepared T3Real shared cache into external pal-assets.pck / pal-audio.pck
         audit           Layer A local real-asset closure audit (formatVersion 2; --scope full|default, supports --json)
         status          Show shared T3 asset & golden cache status
         inspect         Redacted MKF archive & T3 cache inspection (requires PAL_RAW_DATA_DIR; supports --json)

  package win64          Build & audit Windows x64 pure-engine shell .zip, SHA256SUMS.txt, pck-manifest.txt & 3 headless smokes

  report                 Render Markdown summary / PR evidence comment from run-summary.json & TRX

  solve-battle           Solve one exported setup (or --batch manifest); emit path-free JSON report(s)
                         --input <battle-setup.json> [--data <fixed-data.json>] [--equipment-plan <plan.json>]
                         [--goal win|lose|win-or-escape|continue-game] [--beam-width N]
                         [--node-limit N] [--time-limit-ms N] [--round-limit N] [--candidate-limit N] [--summary] [--out <report.json>]
                         --batch <manifest.json> --out <fresh-directory>

  inspect                Pure-.NET read-only world/script/map/corpus query (no Godot lock, no disk writes)
                         [--raw-dir <dir>] [--scene <id>] [--scene-graph <from..to>] [--script <entry> [--count N] [--include-dialog]]
                         [--walk-check <sceneId> --from x,y --to x,y [--interact]] [--team <id>] [--magic <objId>] [--corpus-audit]

Docs & Skills:
  See docs/README.md for verification matrix, M13 scope, live capability ledger, and e2e-verify / change-verify skills.

Common Options:
  --project <name>       test unit: core|analyzers|extract|solver; test integration: extract|solver|prepare
  --category <name>      test game: GdUnit [TestCategory] (repeatable)
  --filter <expr>        Test filter expression
  --base <ref>           test affected: git base ref (default merge-base origin/main HEAD)
  --explain              test affected: print file -> rule -> targets without running tests
  --all                  test affected: bypass incremental selection and run full
  --coverage             test unit: enable coverlet.collector XPlat Code Coverage
  --blame-hang           test game: enable --blame-hang-timeout 2m and normal console logger
  --no-build             test game/e2e: reuse test binaries/pack; mandatory startup lint still rebuilds
  --scenario <name|path> test e2e: scenario name, YAML file path, or all (default all)
  --phase <index>        test e2e: run only a single 0-based phase index for local debugging
  --dev-snapshot         test e2e: auto-save local dev checkpoints after each clean Exploring capture
  --resume-from <frame>  test e2e: load local dev checkpoint for <frame> and resume after that capture
  --gpu                  test e2e: real GPU mode (required for T3 E2E)
  --update-golden        test e2e: explicitly create/refresh local golden screenshots & manifest
  --assets-pck-dir <dir> test e2e: mount external read-only .pck directory directly (overrides PAL_ASSETS_PACK_DIR; fail-closed)
  --godot-path <path>    Explicit Godot executable path (overrides GODOT_BIN)
  --platform <p>         godot install: auto|win64|linux
  --destination <dir>    godot install / install-templates: target directory
  --kind <name>          assets prepare: scene|dialogue|battle-data|battle-context|fire-effects|item-bitmaps|campaign-data|story|world|audio|cutscenes
  --mode <name>          assets prepare (fire-effects): fire|effect|summon|abc|f (default fire)
  --scope <name>         assets prepare/status/pack/audit, test e2e: default (prepare:v4) or full (prepare:v4-full; default for pack/audit)
  --only <name>          assets pack: assets|audio|all (default all)
  --input <path>         assets prepare: input package directory
  --output <path>        assets prepare: output Assets directory
  --static-resources <p> assets prepare (battle-context): static resources directory
  --static-profile <p>   assets prepare (battle-context): static profile .tres path
  --battle-resources <p> assets prepare (battle-context): optional battle resources directory
  --from <dir>           report: artifact directory (repeatable)
  --format <fmt>         report: pr-comment|summary (default pr-comment)
  --version <ver>        package win64: package version tag (default v0.0.0-dev.<short-sha>)
  --out <path>           Artifact output directory (or report output file)
  --repo-root <dir>      Override repository root directory
  --json                 Print PAL_SUMMARY_JSON=<path> to stdout
  --help, -h             Show this help text

Exit Codes:
  0  Passed (or test affected no-op for pure docs / no changes)
  1  Failed or error (errorMsg written to stderr and run-summary.json)
'@ | Write-Output
}

function Parse-Options {
    param([string[]]$Tokens)
    $positionals = [Collections.Generic.List[string]]::new()
    $flags = @{}
    $multi = @{ category = [Collections.Generic.List[string]]::new(); from = [Collections.Generic.List[string]]::new() }
    $valueOptions = @(
        'project', 'category', 'filter', 'base', 'scenario', 'phase', 'resume-from', 'godot-path',
        'assets-pck-dir', 'out', 'platform', 'destination', 'kind', 'mode', 'scope', 'only', 'input', 'output',
        'static-resources', 'static-profile', 'battle-resources',
        'from', 'format', 'version', 'repo-root'
    )
    $switchOptions = @('explain', 'all', 'coverage', 'blame-hang', 'no-build', 'gpu', 'update-golden', 'dev-snapshot', 'update', 'json', 'help', 'include-real-assets')

    $i = 0
    while ($i -lt $Tokens.Count) {
        $tok = [string]$Tokens[$i]
        if ($tok -eq '-h' -or $tok -eq '--help') {
            $flags['help'] = $true
            $i++
            continue
        }
        if ($tok.StartsWith('--')) {
            $name = $tok.Substring(2)
            if ($name -in $switchOptions) {
                $flags[$name] = $true
                $i++
                continue
            }
            if ($name -in $valueOptions) {
                if (($i + 1) -ge $Tokens.Count -or [string]::IsNullOrWhiteSpace($Tokens[$i + 1])) {
                    throw "Option '--$name' requires a non-empty value."
                }
                $val = [string]$Tokens[$i + 1]
                if ($multi.ContainsKey($name)) {
                    $multi[$name].Add($val)
                } else {
                    $flags[$name] = $val
                }
                $i += 2
                continue
            }
            throw "Unknown option: $tok"
        }
        $positionals.Add($tok)
        $i++
    }
    return @{
        Positionals = @($positionals)
        Flags       = $flags
        Multi       = $multi
    }
}

function Get-CurrentCommitSha {
    param([string]$Root)
    Push-Location $Root
    try {
        $sha = (& git rev-parse --short HEAD 2>$null | Out-String).Trim()
        if ($LASTEXITCODE -eq 0 -and $sha) { return $sha }
        return ''
    } finally { Pop-Location }
}

function New-ArtifactsDirectory {
    param(
        [string]$Root,
        [string]$ExplicitOut,
        [string]$Label
    )
    if (-not [string]::IsNullOrWhiteSpace($ExplicitOut)) {
        $full = Resolve-PathUnderRoot -Root $Root -Path $ExplicitOut
        [void][IO.Directory]::CreateDirectory($full)
        return $full
    }
    $stamp = (Get-Date).ToString('yyyyMMdd-HHmmss')
    $safe = ($Label -replace '[^a-zA-Z0-9_-]', '-')
    $dir = Join-Path $Root ".artifacts/pal/$stamp-$safe"
    [void][IO.Directory]::CreateDirectory($dir)
    return [IO.Path]::GetFullPath($dir)
}

function Get-RelativeArtifactPath {
    param([string]$BaseDir, [string]$TargetPath)
    return ([IO.Path]::GetRelativePath($BaseDir, $TargetPath) -replace '\\', '/')
}

function Invoke-DotnetTestStep {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string]$ProjectRelPath,
        [Parameter(Mandatory)][string]$ArtifactsDir,
        [string]$RunSettingsRelPath = '',
        [ValidateRange(0, 2147483647)][int]$SessionTimeoutMs = 0,
        [string]$Filter = '',
        [switch]$CollectCoverage,
        [string]$CoveragePackage = '',
        [switch]$EmitJunit,
        [switch]$BlameHang,
        [switch]$NoBuild,
        [switch]$CheckL1Anomalies,
        [string]$GodotExe = '',
        [Parameter(Mandatory)][hashtable]$State
    )
    $projFull = Join-Path $script:RepoRoot $ProjectRelPath
    $rawDir = Join-Path $ArtifactsDir "raw/$Name"
    if (Test-Path -LiteralPath $rawDir) { Remove-Item -LiteralPath $rawDir -Recurse -Force }
    [void][IO.Directory]::CreateDirectory($rawDir)
    $trxDir = Join-Path $ArtifactsDir 'trx'
    [void][IO.Directory]::CreateDirectory($trxDir)
    $trxName = "$Name.trx"
    $rawTrxPath = Join-Path $rawDir $trxName
    $trxPath = Join-Path $trxDir $trxName

    $argsList = [Collections.Generic.List[string]]::new()
    $argsList.Add('test')
    $argsList.Add($projFull)
    $argsList.Add('--configuration')
    $argsList.Add('Debug')
    if ($NoBuild) {
        $argsList.Add('--no-build')
    }
    if ($RunSettingsRelPath) {
        $argsList.Add('--settings')
        $argsList.Add((Join-Path $script:RepoRoot $RunSettingsRelPath))
    }
    if ($Filter) {
        $argsList.Add('--filter')
        $argsList.Add($Filter)
    }
    $argsList.Add('--logger')
    $argsList.Add("trx;LogFileName=$trxName")
    if ($BlameHang -or $Name -eq 'Pal.BattleSolver.IntegrationTests') {
        $argsList.Add('--logger')
        $argsList.Add('console;verbosity=normal')
    }
    if ($BlameHang) {
        $argsList.Add('--blame-hang')
        $argsList.Add('--blame-hang-timeout')
        $argsList.Add('2m')
        $argsList.Add('--blame-hang-dump-type')
        $argsList.Add('mini')
    }
    $argsList.Add('--results-directory')
    $argsList.Add($rawDir)
    if ($CollectCoverage) {
        $argsList.Add('--collect:XPlat Code Coverage')
    }
    if (-not $RunSettingsRelPath -or $SessionTimeoutMs -gt 0) {
        $argsList.Add('--')
        if (-not $RunSettingsRelPath) { $argsList.Add('RunConfiguration.TreatNoTestsAsError=true') }
        if ($SessionTimeoutMs -gt 0) { $argsList.Add("RunConfiguration.TestSessionTimeout=$SessionTimeoutMs") }
    }

    $previousArtifacts = $env:PAL_ARTIFACTS_DIR
    $prevGodot = $env:GODOT_BIN
    $prevPalGodot = $env:PAL_TEST_GODOT
    $consoleLogPath = Join-Path $rawDir 'console.log'
    $stepSw = [Diagnostics.Stopwatch]::StartNew()
    $rcBox = @{ ExitCode = 0 }
    $runDotnet = {
        $env:PAL_ARTIFACTS_DIR = $ArtifactsDir
        if ($GodotExe) {
            $env:GODOT_BIN = $GodotExe
            $env:PAL_TEST_GODOT = $GodotExe
        }
        Write-Host "==> dotnet $($argsList -join ' ')"
        if ($CheckL1Anomalies) {
            $capturedLines = [Collections.Generic.List[string]]::new()
            & dotnet @argsList 2>&1 | ForEach-Object {
                $lineStr = [string]$_
                $capturedLines.Add($lineStr)
                Write-Host $lineStr
            }
            $rcBox.ExitCode = $LASTEXITCODE
            [IO.File]::WriteAllText($consoleLogPath, (($capturedLines -join "`n") + "`n"), [Text.UTF8Encoding]::new($false))
        } elseif ($Name -eq 'Pal.BattleSolver.IntegrationTests') {
            # Keep incremental synthetic process-suite progress even if the outer CI job is canceled.
            & dotnet @argsList 2>&1 | Tee-Object -FilePath $consoleLogPath
            $rcBox.ExitCode = $LASTEXITCODE
        } else {
            & dotnet @argsList
            $rcBox.ExitCode = $LASTEXITCODE
        }
    }
    try {
        if ($GodotExe) {
            Invoke-WithPalIsolatedUserEnv -RepositoryRoot $script:RepoRoot -GodotExe $GodotExe -ScriptBlock $runDotnet
        } else {
            & $runDotnet
        }
        $exitCode = [int]$rcBox.ExitCode
    } finally {
        $stepSw.Stop()
        $env:GODOT_BIN = $prevGodot
        $env:PAL_TEST_GODOT = $prevPalGodot
        $env:PAL_ARTIFACTS_DIR = $previousArtifacts
    }

    $trxCounts = $null
    if (Test-Path -LiteralPath $rawTrxPath -PathType Leaf) {
        Copy-Item -LiteralPath $rawTrxPath -Destination $trxPath -Force
        $State.TrxFiles.Add((Get-RelativeArtifactPath -BaseDir $ArtifactsDir -TargetPath $trxPath))
        $trxCounts = Read-TrxSummary -TrxPath $trxPath
        $State.Total += $trxCounts.total
        $State.Passed += $trxCounts.passed
        $State.Failed += $trxCounts.failed
        $State.Skipped += $trxCounts.skipped
        $State.Steps.Add([ordered]@{
            name        = $Name
            total       = $trxCounts.total
            passed      = $trxCounts.passed
            failed      = $trxCounts.failed
            skipped     = $trxCounts.skipped
            durationSec = [Math]::Round($stepSw.Elapsed.TotalSeconds, 2)
        })
        if ($EmitJunit) {
            $junitPath = Join-Path (Join-Path $ArtifactsDir 'junit') "$Name.xml"
            Convert-TrxToJunit -TrxPath $trxPath -JunitPath $junitPath
        }
    } elseif ($exitCode -eq 0) {
        throw "Test step '$Name' exited 0 but did not produce expected TRX: $rawTrxPath"
    }

    if ($CollectCoverage) {
        $covFiles = @(Get-ChildItem -LiteralPath $rawDir -Recurse -File -Filter 'coverage.cobertura.xml' -ErrorAction SilentlyContinue)
        $covOutDir = Join-Path $ArtifactsDir "coverage/$Name"
        [void][IO.Directory]::CreateDirectory($covOutDir)
        foreach ($cf in $covFiles) {
            $dest = Join-Path $covOutDir 'coverage.cobertura.xml'
            Copy-Item -LiteralPath $cf.FullName -Destination $dest -Force
            $relCov = Get-RelativeArtifactPath -BaseDir $ArtifactsDir -TargetPath $dest
            if (-not $State.CoverageFiles.Contains($relCov)) { $State.CoverageFiles.Add($relCov) }
            foreach ($entry in @(Read-CoberturaCoverage -CoveragePath $dest)) {
                if (-not $CoveragePackage -or ([string]$entry.package -ieq $CoveragePackage)) {
                    $State.Coverage.Add($entry)
                }
            }
        }
    }

    if ($BlameHang) {
        $blameFiles = @(Get-ChildItem -LiteralPath $rawDir -Recurse -File -Include 'Sequence*.xml', '*.dmp' -ErrorAction SilentlyContinue)
        if ($blameFiles.Count -gt 0) {
            $blameDir = Join-Path $ArtifactsDir 'blame'
            [void][IO.Directory]::CreateDirectory($blameDir)
            foreach ($bf in $blameFiles) {
                Copy-Item -LiteralPath $bf.FullName -Destination (Join-Path $blameDir $bf.Name) -Force
            }
        }
    }

    if ($CheckL1Anomalies) {
        $scanParts = [Collections.Generic.List[string]]::new()
        if (Test-Path -LiteralPath $consoleLogPath -PathType Leaf) {
            $scanParts.Add([IO.File]::ReadAllText($consoleLogPath, [Text.Encoding]::UTF8))
        }
        if (Test-Path -LiteralPath $trxPath -PathType Leaf) {
            $scanParts.Add([IO.File]::ReadAllText($trxPath, [Text.Encoding]::UTF8))
        }
        $anomalies = @(Find-L1EngineLogAnomalies -LogText ($scanParts -join "`n"))
        foreach ($anom in $anomalies) {
            if ($State.ContainsKey('L1Anomalies') -and -not $State.L1Anomalies.Contains($anom)) {
                $State.L1Anomalies.Add($anom)
            }
        }
        if ($anomalies.Count -gt 0 -and $exitCode -eq 0) {
            $State.Status = 'failed'
            throw "L1 engine/script anomaly detected in '$Name' ($($anomalies.Count) match(es)): $($anomalies[0])"
        }
    }

    if ($exitCode -ne 0) {
        $State.Status = 'failed'
        throw "Test step '$Name' failed with exit code $exitCode."
    }
    if ($trxCounts -and ($trxCounts.failed -gt 0 -or ($trxCounts.outcome -notin @('Completed', 'Passed')))) {
        $State.Status = 'failed'
        throw "Test step '$Name' TRX reported non-passing outcome '$($trxCounts.outcome)' (failed=$($trxCounts.failed))."
    }
}

function Invoke-UnitTarget {
    param(
        [string]$ProjectScope,
        [string]$Filter,
        [switch]$Coverage,
        [switch]$EmitJunit,
        [string]$ArtifactsDir,
        [hashtable]$State
    )
    $selected = switch ($ProjectScope) {
        'core'      {
            if (-not [string]::IsNullOrWhiteSpace($Filter)) {
                @(@{ Name = 'Pal.Core.UnitTests'; Path = 'tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj'; Package = 'Pal.Core' })
            } else {
                @(
                    @{ Name = 'Pal.Core.UnitTests'; Path = 'tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj'; Package = 'Pal.Core' },
                    @{ Name = 'Pal.Analyzers.Tests'; Path = 'tests/Pal.Analyzers.Tests/Pal.Analyzers.Tests.csproj'; Package = 'Pal.Analyzers' }
                )
            }
        }
        'analyzers' { @(@{ Name = 'Pal.Analyzers.Tests'; Path = 'tests/Pal.Analyzers.Tests/Pal.Analyzers.Tests.csproj'; Package = 'Pal.Analyzers' }) }
        'solver'    { @(@{ Name = 'Pal.BattleSolver.UnitTests'; Path = 'tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj'; Package = 'Pal.BattleSolver' }) }
        'extract'   { @(@{ Name = 'Pal.Extract.UnitTests'; Path = 'tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj'; Package = 'Pal.Extract' }) }
        ''          { @(
            @{ Name = 'Pal.Core.UnitTests'; Path = 'tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj'; Package = 'Pal.Core' },
            @{ Name = 'Pal.Analyzers.Tests'; Path = 'tests/Pal.Analyzers.Tests/Pal.Analyzers.Tests.csproj'; Package = 'Pal.Analyzers' },
            @{ Name = 'Pal.Extract.UnitTests'; Path = 'tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj'; Package = 'Pal.Extract' },
            @{ Name = 'Pal.BattleSolver.UnitTests'; Path = 'tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj'; Package = 'Pal.BattleSolver' }
        ) }
        default     { throw "Unknown unit project '$ProjectScope'. Allowed: core, analyzers, extract, solver." }
    }
    foreach ($item in $selected) {
        Invoke-DotnetTestStep -Name $item.Name -ProjectRelPath $item.Path -ArtifactsDir $ArtifactsDir `
            -RunSettingsRelPath 'tests/unit.runsettings' -Filter $Filter -CollectCoverage:$Coverage `
            -CoveragePackage $item.Package -EmitJunit:$EmitJunit -State $State
    }
}

function Invoke-IntegrationTarget {
    param(
        [string]$ProjectScope,
        [string]$Filter,
        [string]$GodotPathOpt,
        [switch]$EmitJunit,
        [string]$ArtifactsDir,
        [hashtable]$State
    )
    $selected = switch ($ProjectScope) {
        'extract' { @('extract') }
        'solver' { @('solver') }
        'prepare' { @('prepare') }
        ''        { @('extract', 'solver', 'prepare') }
        default   { throw "Unknown integration project '$ProjectScope'. Allowed: extract, solver, prepare." }
    }
    if ('solver' -in $selected) {
        Invoke-DotnetTestStep -Name 'Pal.BattleSolver.IntegrationTests' `
            -ProjectRelPath 'tests/Pal.BattleSolver.IntegrationTests/Pal.BattleSolver.IntegrationTests.csproj' `
            -ArtifactsDir $ArtifactsDir -Filter $Filter -EmitJunit:$EmitJunit -State $State
    }
    if ('extract' -in $selected) {
        Invoke-DotnetTestStep -Name 'Pal.Extract.IntegrationTests' `
            -ProjectRelPath 'tests/Pal.Extract.IntegrationTests/Pal.Extract.IntegrationTests.csproj' `
            -ArtifactsDir $ArtifactsDir -Filter $Filter -EmitJunit:$EmitJunit -State $State
    }
    if ('prepare' -in $selected) {
        Invoke-PalLintOnce
        Invoke-WithPalEngineSerialLock -OwnerLabel 'integration-prepare' -RepositoryRoot $script:RepoRoot -ScriptBlock {
            $godot = Resolve-ReadyGodotBinary -ExplicitPath $GodotPathOpt
            Invoke-DotnetTestStep -Name 'Pal.Prepare.Tests' `
                -ProjectRelPath 'tests/Pal.Prepare.Tests/Pal.Prepare.Tests.csproj' `
                -ArtifactsDir $ArtifactsDir -Filter $Filter -EmitJunit:$EmitJunit -GodotExe $godot -State $State
        }
    }
}

function Invoke-GameTarget {
    param(
        [string[]]$Categories,
        [string]$Filter,
        [string]$GodotPathOpt,
        [switch]$IncludeRealAssets,
        [switch]$EmitJunit,
        [switch]$BlameHang,
        [switch]$NoBuild,
        [string]$ArtifactsDir,
        [hashtable]$State
    )
    Invoke-PalLintOnce
    Invoke-WithPalEngineSerialLock -OwnerLabel 'test-game' -RepositoryRoot $script:RepoRoot -ScriptBlock {
        Ensure-GodotImportCache -GodotPathOpt $GodotPathOpt
        $godot = Resolve-ReadyGodotBinary -ExplicitPath $GodotPathOpt

        $parts = [Collections.Generic.List[string]]::new()
        $explicitRealAssets = $IncludeRealAssets -or (@($Categories | Where-Object { $_ -ieq 'RealAssets' }).Count -gt 0)
        $explicitE2E = (@($Categories | Where-Object { $_ -ieq 'E2E' }).Count -gt 0)
        if ($Categories -and $Categories.Count -gt 0) {
            $catExpr = (@($Categories | ForEach-Object { "TestCategory=$_" }) -join '|')
            $parts.Add("($catExpr)")
        }
        if (-not $explicitRealAssets) {
            $parts.Add('TestCategory!=RealAssets')
        }
        if (-not $explicitE2E) {
            $parts.Add('TestCategory!=E2E')
        }
        if (-not [string]::IsNullOrWhiteSpace($Filter)) {
            $parts.Add("($Filter)")
        }
        $combinedFilter = ($parts -join '&')

        $prevAssetsPackDir = $env:PAL_ASSETS_PACK_DIR
        $clearAssetsPackDir = (-not $explicitRealAssets) -and (-not $explicitE2E)
        try {
            if ($clearAssetsPackDir) {
                Remove-Item Env:PAL_ASSETS_PACK_DIR -ErrorAction SilentlyContinue
            }
            Invoke-DotnetTestStep -Name 'Pal.Game.Tests' `
                -ProjectRelPath 'tests/Pal.Game.Tests/Pal.Game.Tests.csproj' `
                -ArtifactsDir $ArtifactsDir -RunSettingsRelPath 'tests/Pal.Game.Tests/game.runsettings' `
                -Filter $combinedFilter -EmitJunit:$EmitJunit -BlameHang:($EmitJunit -or $BlameHang) -NoBuild:$NoBuild -GodotExe $godot -State $State
        } finally {
            if ($clearAssetsPackDir) {
                if ($null -eq $prevAssetsPackDir) { Remove-Item Env:PAL_ASSETS_PACK_DIR -ErrorAction SilentlyContinue }
                else { $env:PAL_ASSETS_PACK_DIR = $prevAssetsPackDir }
            }
        }
    }
}

function Invoke-MapSelfCheck {
    Write-Host '==> Checking MSBuild dependency graph and tests/affected-map.psd1'
    $result = Test-AffectedMapIntegrity -RepositoryRoot $script:RepoRoot
    if (-not $result.Passed) {
        throw ("Affected map self-check failed:`n - " + ($result.Errors -join "`n - "))
    }
    Write-Host "PASS map self-check: $($result.CheckedProjects) solution projects verified."
}

function Invoke-FullTestSuite {
    param(
        [switch]$Coverage,
        [string]$GodotPathOpt,
        [switch]$IncludeRealAssets,
        [string]$ArtifactsDir,
        [hashtable]$State
    )
    Invoke-MapSelfCheck
    Invoke-PalLintOnce
    Invoke-UnitTarget -ProjectScope '' -Filter '' -Coverage:$Coverage -ArtifactsDir $ArtifactsDir -State $State
    Invoke-IntegrationTarget -ProjectScope '' -Filter '' -GodotPathOpt $GodotPathOpt -ArtifactsDir $ArtifactsDir -State $State
    Invoke-GameTarget -Categories @() -Filter '' -GodotPathOpt $GodotPathOpt -IncludeRealAssets:$IncludeRealAssets -ArtifactsDir $ArtifactsDir -State $State
}

function Read-E2EPhaseBudgets {
    param([Parameter(Mandatory)][string]$YamlPath)
    # Initialize-T3Assets has already invoked mandatory Debug lint/Rebuild, even for
    # --no-build/cache-hit. Load the pinned dependency from that exact project output.
    $dependency = Join-Path $script:RepoRoot 'tests/Pal.Game.Tests/.godot/mono/temp/bin/Debug/YamlDotNet.dll'
    if (-not (Test-Path -LiteralPath $dependency -PathType Leaf)) {
        throw 'The mandatory Game.Tests lint build did not produce its pinned YamlDotNet dependency.'
    }
    Add-Type -LiteralPath $dependency -ErrorAction Stop
    $yaml = [YamlDotNet.RepresentationModel.YamlStream]::new()
    $reader = [IO.StringReader]::new([IO.File]::ReadAllText($YamlPath, [Text.Encoding]::UTF8))
    try { $yaml.Load($reader) } finally { $reader.Dispose() }
    if ($yaml.Documents.Count -ne 1 -or $yaml.Documents[0].RootNode -isnot [YamlDotNet.RepresentationModel.YamlMappingNode]) {
        throw 'An E2E scenario must contain one YAML mapping document.'
    }
    function Read-DecimalBudgetValue($Mapping, [string]$Key, $Default, [int]$Minimum) {
        $nodeKey = [YamlDotNet.RepresentationModel.YamlScalarNode]::new($Key)
        if (-not $Mapping.Children.ContainsKey($nodeKey)) { return $Default }
        $node = $Mapping.Children[$nodeKey]
        $number = 0
        if ($node -isnot [YamlDotNet.RepresentationModel.YamlScalarNode] -or
            -not [int]::TryParse($node.Value, [Globalization.NumberStyles]::Integer,
                [Globalization.CultureInfo]::InvariantCulture, [ref]$number) -or $number -lt $Minimum) {
            throw "$Key must be a decimal integer in the supported nonnegative milliseconds scope."
        }
        return $number
    }
    $document = $yaml.Documents[0].RootNode
    $timeoutSeconds = Read-DecimalBudgetValue $document 'timeoutSeconds' 90 1
    $defaultCapacity = Read-DecimalBudgetValue $document 'battleCapacity' $null 0
    $phaseKey = [YamlDotNet.RepresentationModel.YamlScalarNode]::new('phases')
    $phases = ,$document
    if ($document.Children.ContainsKey($phaseKey)) {
        $phaseSequence = $document.Children[$phaseKey]
        if ($phaseSequence -isnot [YamlDotNet.RepresentationModel.YamlSequenceNode]) { throw 'phases must be a YAML sequence.' }
        if ($phaseSequence.Children.Count -gt 0) { $phases = @($phaseSequence.Children) }
    }
    $settingsPath = Join-Path $script:RepoRoot 'tests/Pal.Game.Tests/e2e-gpu.runsettings'
    [xml]$settings = [IO.File]::ReadAllText($settingsPath, [Text.Encoding]::UTF8)
    $existingSession = [long]$settings.SelectSingleNode('/RunSettings/RunConfiguration/TestSessionTimeout').InnerText
    $compileTimeout = [long]$settings.SelectSingleNode('/RunSettings/GdUnit4/CompileProcessTimeout').InnerText
    $connectTimeout = [long]$settings.SelectSingleNode('/RunSettings/GdUnit4/GodotConnectTimeout').InnerText
    if ($existingSession -le 0 -or $compileTimeout -le 0 -or $connectTimeout -le 0) { throw 'E2E timeout settings must be positive.' }
    $budgets = [Collections.Generic.List[object]]::new()
    foreach ($phase in $phases) {
        if ($phase -isnot [YamlDotNet.RepresentationModel.YamlMappingNode]) { throw 'Each E2E phase must be a YAML mapping.' }
        $capacity = Read-DecimalBudgetValue $phase 'battleCapacity' $defaultCapacity 0
        if ($null -eq $capacity) { throw 'Each E2E phase requires an explicit battleCapacity, directly or as the document per-phase default.' }
        [long]$explorationMs = [long][Math]::Max(10, $timeoutSeconds) * 1000L
        [long]$phaseEnvelope = $explorationMs + [long]$capacity * 3600000L + 30000L
        [long]$requiredSession = [Math]::Max($existingSession, $phaseEnvelope + 30000L + $compileTimeout + $connectTimeout + 60000L)
        if ($requiredSession -gt [int]::MaxValue) { throw 'The declared phase budget exceeds the supported VSTest milliseconds range.' }
        $budgets.Add([ordered]@{ Capacity = $capacity; PhaseEnvelopeMs = $phaseEnvelope; SessionTimeoutMs = [int]$requiredSession })
    }
    return [ordered]@{ Phases = $budgets.ToArray() }
}

function Resolve-E2EScenarioFiles {
    param(
        [Parameter(Mandatory)][string]$RepositoryRoot,
        [string]$ScenarioOpt = ''
    )
    $scenariosDir = Join-Path $RepositoryRoot 'tests/Pal.Game.Tests/E2E/Scenarios'
    $canonical = @(
        'boot-and-explore',
        'real-dialogue-bilingual',
        'battle-closure',
        'save-load-restore',
        'dynamic-scene',
        'world-new-game-cross-scene',
        'm9a-rendering-and-audio',
        'm9b-title-cutscene-and-ending',
        'm9b-battle-spell-vfx'
    )
    if ([string]::IsNullOrWhiteSpace($ScenarioOpt) -or $ScenarioOpt -ieq 'all') {
        $list = [Collections.Generic.List[string]]::new()
        foreach ($name in $canonical) {
            $p = Join-Path $scenariosDir "$name.yaml"
            if (-not (Test-Path -LiteralPath $p -PathType Leaf)) {
                throw "Canonical E2E scenario file not found: $p"
            }
            $list.Add([IO.Path]::GetFullPath($p))
        }
        return @($list)
    }
    $tokens = @($ScenarioOpt -split ',' | ForEach-Object { $_.Trim() } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    if ($tokens.Count -eq 0) {
        throw "E2E scenario not found: '$ScenarioOpt'."
    }
    $resolved = [Collections.Generic.List[string]]::new()
    foreach ($token in $tokens) {
        if (Test-Path -LiteralPath $token -PathType Leaf) {
            $resolved.Add([IO.Path]::GetFullPath($token))
            continue
        }
        $resolvedPath = Resolve-PathUnderRoot -Root $RepositoryRoot -Path $token
        if (Test-Path -LiteralPath $resolvedPath -PathType Leaf) {
            $resolved.Add($resolvedPath)
            continue
        }
        $byName = Join-Path $scenariosDir "$token.yaml"
        if (Test-Path -LiteralPath $byName -PathType Leaf) {
            $resolved.Add([IO.Path]::GetFullPath($byName))
            continue
        }
        throw "E2E scenario not found: '$token'. Expected one of ($($canonical -join ', ')) or an existing .yaml file path."
    }
    return @($resolved)
}

function Invoke-E2ETarget {
    param(
        [switch]$Gpu,
        [switch]$UpdateGolden,
        [string]$ScenarioOpt,
        [string]$PhaseOpt = '',
        [switch]$DevSnapshot,
        [string]$ResumeFromOpt = '',
        [string]$Filter = '',
        [switch]$NoBuild,
        [string]$GodotPathOpt,
        [string]$ScopeOpt = 'default',
        [AllowNull()][object]$AssetsPckDirOpt = $null,
        [Parameter(Mandatory)][string]$ArtifactsDir,
        [Parameter(Mandatory)][hashtable]$State
    )
    if (-not $Gpu) {
        $State.Status = 'error'
        throw 'T3 E2E scenarios require real GPU rendering: pass --gpu (T3 E2E is local GPU-only and never runs headless).'
    }
    if (-not [string]::IsNullOrWhiteSpace($Filter) -and
        (-not [string]::IsNullOrWhiteSpace($ScenarioOpt) -or -not [string]::IsNullOrWhiteSpace($PhaseOpt) -or
         -not [string]::IsNullOrWhiteSpace($env:PAL_E2E_SCENARIO_PATH))) {
        throw 'Filtered tests do not support configured YAML budgets; use --scenario and --phase instead.'
    }
    Invoke-WithPalEngineSerialLock -OwnerLabel 'test-e2e' -RepositoryRoot $script:RepoRoot -ScriptBlock {
    Invoke-WithPalGpuSlotLock -OwnerLabel 'test-e2e' -RepositoryRoot $script:RepoRoot -ScriptBlock {
    $e2eBody = {
    $packConfig = Resolve-T3ExternalAssetPackConfig -RepositoryRoot $script:RepoRoot -ExplicitPackDir $AssetsPckDirOpt -Scope $ScopeOpt
    $assetSourceLabel = if ($packConfig.Enabled) { "external-pck:$($packConfig.Source)" } else { 'shared-cache' }
    if ($packConfig.Enabled) {
        $cacheInfo = $packConfig
        [void][IO.Directory]::CreateDirectory($cacheInfo.GoldensDir)
        Write-Host "==> Using external read-only .pck asset packs ($($packConfig.Source); shared cache prepare & T3Real link skipped)"
    } else {
        $cacheInfo = Initialize-T3Assets -RepositoryRoot $script:RepoRoot -GodotPath $GodotPathOpt -Scope $ScopeOpt -BeforeResourceLoad { Invoke-PalLintOnce }
    }

    $prevAssetsPackDir = $env:PAL_ASSETS_PACK_DIR
    try {
        if ($packConfig.Enabled) {
            $env:PAL_ASSETS_PACK_DIR = $packConfig.PackDir
        }
    $godot = Resolve-ReadyGodotBinary -ExplicitPath $GodotPathOpt
    if ($packConfig.Enabled) { Invoke-PalLintOnce }
    if (-not [string]::IsNullOrWhiteSpace($Filter)) {
        $filteredSw = [Diagnostics.Stopwatch]::StartNew()
        $filteredStatus = 'passed'
        $filteredError = $null
        $prevFilteredUpdateGolden = $env:PAL_E2E_UPDATE_GOLDEN
        try {
            $env:PAL_E2E_UPDATE_GOLDEN = if ($UpdateGolden) { '1' } else { '0' }
            Invoke-DotnetTestStep -Name 'e2e-filtered' `
                -ProjectRelPath 'tests/Pal.Game.Tests/Pal.Game.Tests.csproj' `
                -ArtifactsDir $ArtifactsDir `
                -RunSettingsRelPath 'tests/Pal.Game.Tests/e2e-gpu.runsettings' `
                -Filter $Filter -NoBuild:$NoBuild -CheckL1Anomalies `
                -GodotExe $godot -State $State
        } catch {
            $filteredStatus = 'failed'
            $filteredError = $_.Exception.Message
        } finally {
            if ($null -eq $prevFilteredUpdateGolden) { Remove-Item -Path 'Env:PAL_E2E_UPDATE_GOLDEN' -ErrorAction SilentlyContinue }
            else { Set-Item -Path 'Env:PAL_E2E_UPDATE_GOLDEN' -Value $prevFilteredUpdateGolden }
            $filteredSw.Stop()
        }

        $checksumPath = Join-Path $ArtifactsDir 'checksums.json'
        if (-not (Test-Path -LiteralPath $checksumPath -PathType Leaf)) {
            [IO.File]::WriteAllText($checksumPath, "[]`n", [Text.UTF8Encoding]::new($false))
        }
        $contactSheetRel = if (Test-Path -LiteralPath (Join-Path $ArtifactsDir 'contact-sheet.png') -PathType Leaf) { 'contact-sheet.png' } else { $null }
        $l1List = @(if ($State.ContainsKey('L1Anomalies')) { $State.L1Anomalies })
        $l1Passed = ($filteredStatus -eq 'passed') -and ($l1List.Count -eq 0)
        $State.E2E = [ordered]@{
            mode         = 'filtered'
            filter       = $Filter
            assetSource  = $assetSourceLabel
            cacheKey     = $cacheInfo.CacheKey
            scope        = $cacheInfo.Scope
            updateGolden = [bool]$UpdateGolden
            l1Passed     = $l1Passed
            l1Anomalies  = $l1List
            contactSheet = $contactSheetRel
            checksums    = 'checksums.json'
            scenarios    = @(
                [ordered]@{
                    scenario    = 'e2e-filtered'
                    phases      = 1
                    status      = $filteredStatus
                    probePassed = ($filteredStatus -eq 'passed')
                    durationSec = [Math]::Round($filteredSw.Elapsed.TotalSeconds, 2)
                    error       = $filteredError
                    frames      = @()
                }
            )
        }
        if ($filteredError) {
            $State.Status = 'failed'
            throw $filteredError
        }
        return
    }
    $scenarioFiles = Resolve-E2EScenarioFiles -RepositoryRoot $script:RepoRoot -ScenarioOpt $ScenarioOpt
    $commitSha = Get-CurrentCommitSha -Root $script:RepoRoot

    $e2eScenarios = [Collections.Generic.List[object]]::new()
    $checksumEntries = [Collections.Generic.List[object]]::new()
    $firstFailure = $null

    foreach ($yamlFile in $scenarioFiles) {
        $scenarioName = [IO.Path]::GetFileNameWithoutExtension($yamlFile)
        $phaseBudgets = Read-E2EPhaseBudgets -YamlPath $yamlFile
        $phaseCount = $phaseBudgets.Phases.Count
        $mergedFrames = [Collections.Generic.List[object]]::new()
        $mergedDuration = 0.0
        $mergedProbe = $true
        $mergedStatus = 'passed'
        $mergedError = $null
        $verificationPhases = [Collections.Generic.List[object]]::new()

        $phaseIndices = @()
        if (-not [string]::IsNullOrWhiteSpace($PhaseOpt)) {
            $parsedPhase = 0
            if (-not [int]::TryParse($PhaseOpt.Trim(), [ref]$parsedPhase) -or $parsedPhase -lt 0 -or $parsedPhase -ge $phaseCount) {
                throw "Invalid --phase '$PhaseOpt' for scenario '$scenarioName' (expected 0..$($phaseCount - 1))."
            }
            $phaseIndices = @($parsedPhase)
        } else {
            $phaseIndices = @(0..($phaseCount - 1))
        }

        if ($phaseCount -gt 1) {
            # Remove stale single-phase TRX artifacts from earlier runs in the same --out directory.
            $staleSingleRaw = Join-Path $ArtifactsDir "raw/e2e-$scenarioName"
            $staleSingleTrx = Join-Path $ArtifactsDir "trx/e2e-$scenarioName.trx"
            if (Test-Path -LiteralPath $staleSingleRaw) { Remove-Item -LiteralPath $staleSingleRaw -Recurse -Force -ErrorAction SilentlyContinue }
            if (Test-Path -LiteralPath $staleSingleTrx) { Remove-Item -LiteralPath $staleSingleTrx -Force -ErrorAction SilentlyContinue }
        }
        foreach ($pIdx in $phaseIndices) {
            $stepTag = if ($phaseCount -gt 1) { "e2e-$scenarioName-phase$pIdx" } else { "e2e-$scenarioName" }
            $staleRaw = Join-Path $ArtifactsDir "raw/$stepTag"
            $staleTrx = Join-Path $ArtifactsDir "trx/$stepTag.trx"
            if (Test-Path -LiteralPath $staleRaw) { Remove-Item -LiteralPath $staleRaw -Recurse -Force -ErrorAction SilentlyContinue }
            if (Test-Path -LiteralPath $staleTrx) { Remove-Item -LiteralPath $staleTrx -Force -ErrorAction SilentlyContinue }
        }

        foreach ($phaseIdx in $phaseIndices) {
            $stepName = if ($phaseCount -gt 1) { "e2e-$scenarioName-phase$phaseIdx" } else { "e2e-$scenarioName" }
            $prevEnv = @{
                PAL_E2E_SCENARIO_PATH     = $env:PAL_E2E_SCENARIO_PATH
                PAL_E2E_PHASE_INDEX       = $env:PAL_E2E_PHASE_INDEX
                PAL_E2E_ARTIFACTS_DIR     = $env:PAL_E2E_ARTIFACTS_DIR
                PAL_E2E_GOLDEN_DIR        = $env:PAL_E2E_GOLDEN_DIR
                PAL_E2E_UPDATE_GOLDEN     = $env:PAL_E2E_UPDATE_GOLDEN
                PAL_E2E_DEV_SNAPSHOT      = $env:PAL_E2E_DEV_SNAPSHOT
                PAL_E2E_RESUME_FROM       = $env:PAL_E2E_RESUME_FROM
                PAL_E2E_COMMIT_SHA        = $env:PAL_E2E_COMMIT_SHA
                PAL_E2E_AUDIO_MANIFEST    = $env:PAL_E2E_AUDIO_MANIFEST
                PAL_E2E_CUTSCENE_MANIFEST = $env:PAL_E2E_CUTSCENE_MANIFEST
                PAL_E2E_CAMPAIGN_DATA     = $env:PAL_E2E_CAMPAIGN_DATA
                PAL_E2E_SCOPE             = $env:PAL_E2E_SCOPE
            }
            $stepFailed = $false
            try {
                $env:PAL_E2E_SCENARIO_PATH = $yamlFile
                $env:PAL_E2E_PHASE_INDEX = [string]$phaseIdx
                $env:PAL_E2E_ARTIFACTS_DIR = $ArtifactsDir
                $env:PAL_E2E_GOLDEN_DIR = $cacheInfo.GoldensDir
                $env:PAL_E2E_UPDATE_GOLDEN = if ($UpdateGolden) { '1' } else { '0' }
                $env:PAL_E2E_DEV_SNAPSHOT = if ($DevSnapshot) { '1' } else { '0' }
                $env:PAL_E2E_RESUME_FROM = $ResumeFromOpt
                $env:PAL_E2E_COMMIT_SHA = $commitSha
                $env:PAL_E2E_AUDIO_MANIFEST = $cacheInfo.AudioManifestUri
                $env:PAL_E2E_CUTSCENE_MANIFEST = $cacheInfo.CutsceneManifestUri
                $env:PAL_E2E_CAMPAIGN_DATA = $cacheInfo.CampaignDataUri
                $env:PAL_E2E_SCOPE = $cacheInfo.Scope

                Invoke-DotnetTestStep -Name $stepName `
                    -ProjectRelPath 'tests/Pal.Game.Tests/Pal.Game.Tests.csproj' `
                    -ArtifactsDir $ArtifactsDir `
                    -RunSettingsRelPath 'tests/Pal.Game.Tests/e2e-gpu.runsettings' `
                    -SessionTimeoutMs $phaseBudgets.Phases[$phaseIdx].SessionTimeoutMs `
                    -Filter 'FullyQualifiedName=Pal.Game.Tests.E2E.E2EScenarioSuite.Run_configured_yaml_scenario' `
                    -NoBuild:$NoBuild -CheckL1Anomalies `
                    -GodotExe $godot -State $State
            } catch {
                $stepFailed = $true
                $mergedStatus = 'failed'
                $mergedError = $_.Exception.Message
                if (-not $firstFailure) { $firstFailure = $mergedError }
            } finally {
                foreach ($k in $prevEnv.Keys) {
                    if ($null -eq $prevEnv[$k]) { Remove-Item -Path "Env:$k" -ErrorAction SilentlyContinue }
                    else { Set-Item -Path "Env:$k" -Value $prevEnv[$k] }
                }
            }

            $resFile = Join-Path $ArtifactsDir "e2e-results/$scenarioName.phase$phaseIdx.json"
            if (Test-Path -LiteralPath $resFile -PathType Leaf) {
                $phaseRes = [IO.File]::ReadAllText($resFile, [Text.Encoding]::UTF8) | ConvertFrom-Json
                $verificationPhases.Add($phaseRes)
                $mergedDuration += [double]$phaseRes.DurationSec
                if (-not $phaseRes.ProbePassed) { $mergedProbe = $false }
                if ($phaseRes.Status -ne 'passed') {
                    $mergedStatus = 'failed'
                    if ($phaseRes.Error) { $mergedError = [string]$phaseRes.Error }
                }
                foreach ($fr in @($phaseRes.Frames)) {
                    $frameObj = [ordered]@{
                        frameName        = [string]$fr.FrameName
                        status           = [string]$fr.Status
                        error            = $fr.Error
                        actualPath       = [string]$fr.ActualPath
                        actualSha256     = [string]$fr.ActualSha256
                        goldenSha256     = $fr.GoldenSha256
                        diffPath         = $fr.DiffPath
                        diffPercent      = [double]$fr.DiffPercent
                        tolerancePercent = [double]$fr.TolerancePercent
                        verification     = if ($fr.PSObject.Properties['Verification']) { $fr.Verification } else { $null }
                    }
                    $mergedFrames.Add($frameObj)
                    $checksumEntries.Add([ordered]@{
                        scenario     = $scenarioName
                        frame        = [string]$fr.FrameName
                        actualPath   = [string]$fr.ActualPath
                        actualSha256 = [string]$fr.ActualSha256
                        goldenSha256 = $fr.GoldenSha256
                        diffPercent  = [double]$fr.DiffPercent
                        status       = [string]$fr.Status
                        verification = if ($fr.PSObject.Properties['Verification']) { $fr.Verification } else { $null }
                    })
                }
            } elseif ($stepFailed) {
                $mergedProbe = $false
            }
            if ($stepFailed) { break }
        }

        $verification = Merge-E2EVerificationScope -Phases @($verificationPhases) -ExpectedPhaseCount $phaseCount
        $e2eScenarios.Add([ordered]@{
            verificationMode = $verification.verificationMode
            gameplayEligible = $verification.gameplayEligible
            containsPresentation = $verification.containsPresentation
            scopeComplete = $verification.scopeComplete
            scopeMeaning = $verification.scopeMeaning
            verificationScopes = $verification.verificationScopes
            scenario    = $scenarioName
            phases      = $phaseCount
            status      = $mergedStatus
            probePassed = $mergedProbe
            durationSec = [Math]::Round($mergedDuration, 2)
            error       = $mergedError
            frames      = @($mergedFrames)
        })
    }

    $checksumPath = Join-Path $ArtifactsDir 'checksums.json'
    [IO.File]::WriteAllText(
        $checksumPath,
        ((ConvertTo-Json -InputObject @($checksumEntries) -Depth 6) + "`n"),
        [Text.UTF8Encoding]::new($false)
    )
    $contactSheetRel = if (Test-Path -LiteralPath (Join-Path $ArtifactsDir 'contact-sheet.png') -PathType Leaf) { 'contact-sheet.png' } else { $null }
    $consumedAssetsPath = Join-Path $ArtifactsDir 'consumed-assets.json'
    $gateScript = Join-Path $script:RepoRoot 'scripts/Test-ConsumedAssetsGate.ps1'
    $scenarioKey = if ($ScenarioOpt -eq 'all') { 'all' } elseif (-not [string]::IsNullOrWhiteSpace($ScenarioOpt)) { [IO.Path]::GetFileNameWithoutExtension($ScenarioOpt) } else { '' }
    $gateProfile = if ($scenarioKey -eq 'all') { 'all' } elseif ($scenarioKey -match 'title') { 'title' } elseif ($scenarioKey -match 'battle') { 'battle' } elseif ($scenarioKey -match 'menu') { 'menu' } else { 'summary' }
    if (Test-Path -LiteralPath $consumedAssetsPath -PathType Leaf) {
        if (Test-Path -LiteralPath $gateScript -PathType Leaf) {
            & $gateScript -ConsumedJsonPath $consumedAssetsPath -Profile $gateProfile
            if ($LASTEXITCODE -ne 0) {
                throw "Layer C consumed-assets gate failed for profile '$gateProfile' (exit $LASTEXITCODE)."
            }
        }
    } elseif ($gateProfile -ne 'summary' -and $e2eScenarios.Count -gt 0 -and (@($e2eScenarios | Where-Object { $_.status -ne 'passed' }).Count -eq 0)) {
        throw "Layer C consumed-assets gate failed: expected sanitized consumed-assets.json at $consumedAssetsPath after passing E2E scenarios."
    }
    $l1List = @(if ($State.ContainsKey('L1Anomalies')) { $State.L1Anomalies })
    $State.E2E = [ordered]@{
        mode         = 'yaml'
        assetSource  = $assetSourceLabel
        cacheKey     = $cacheInfo.CacheKey
        scope        = $cacheInfo.Scope
        updateGolden = [bool]$UpdateGolden
        l1Passed     = ($null -eq $firstFailure) -and ($l1List.Count -eq 0)
        l1Anomalies  = $l1List
        contactSheet = $contactSheetRel
        checksums    = 'checksums.json'
        scenarios    = @($e2eScenarios)
        verificationCounts = [ordered]@{
            gameplayPassed = @($e2eScenarios | Where-Object { $_.status -eq 'passed' -and $_.gameplayEligible }).Count
            presentationPassed = @($e2eScenarios | Where-Object { $_.status -eq 'passed' -and $_.verificationMode -ceq 'presentation' }).Count
        }
    }
    if ($firstFailure) {
        $State.Status = 'failed'
        throw $firstFailure
    }
    } finally {
        if ($null -eq $prevAssetsPackDir) { Remove-Item Env:PAL_ASSETS_PACK_DIR -ErrorAction SilentlyContinue }
        else { $env:PAL_ASSETS_PACK_DIR = $prevAssetsPackDir }
    }
    } # end $e2eBody
    if ($UpdateGolden) {
        Invoke-WithPalGoldenWriteLock -OwnerLabel 'test-e2e-update-golden' -RepositoryRoot $script:RepoRoot -ScriptBlock $e2eBody
    } else {
        & $e2eBody
    }
    } # end Invoke-WithPalGpuSlotLock
    } # end Invoke-WithPalEngineSerialLock
}

function Ensure-GodotImportCache {
    param([string]$GodotPathOpt = '')
    $gameCache = Join-Path $script:RepoRoot 'src/Pal.Game/.godot'
    $testsCache = Join-Path $script:RepoRoot 'tests/Pal.Game.Tests/.godot'
    if ((Test-Path -LiteralPath $gameCache -PathType Container) -and (Test-Path -LiteralPath $testsCache -PathType Container)) {
        return
    }
    Invoke-GodotImportWarmup -GodotPathOpt $GodotPathOpt
}

function Invoke-GodotImportWarmup {
    param([string]$GodotPathOpt)
    Invoke-PalLintOnce
    Invoke-WithPalEngineSerialLock -OwnerLabel 'godot-import' -RepositoryRoot $script:RepoRoot -ScriptBlock {
        $godot = Resolve-ReadyGodotBinary -ExplicitPath $GodotPathOpt
        foreach ($relProj in @('src/Pal.Game', 'tests/Pal.Game.Tests')) {
            $projDir = Join-Path $script:RepoRoot $relProj
            if (-not (Test-Path -LiteralPath (Join-Path $projDir 'project.godot') -PathType Leaf)) { continue }
            Write-Host "==> Godot import warmup: $relProj"
            $importRcBox = @{ ExitCode = 0 }
            Invoke-WithPalIsolatedUserEnv -RepositoryRoot $script:RepoRoot -GodotExe $godot -ScriptBlock {
                & $godot --headless --path $projDir --editor --import
                $importRcBox.ExitCode = $LASTEXITCODE
            }
            if ($importRcBox.ExitCode -ne 0) {
                throw "Godot import warmup failed for $relProj (exit $($importRcBox.ExitCode))."
            }
        }
    }
}

function Invoke-PalLintOnce {
    param([ValidateSet('Debug', 'Release')][string]$Configuration = 'Debug')
    if ($script:ResourceLintPassed) { return }
    Invoke-ResourceLint -RepositoryRoot $script:RepoRoot -Configuration $Configuration
    $script:ResourceLintPassed = $true
}

function Invoke-LintGuardSelfTest {
    param([Parameter(Mandatory)][string]$ArtifactsDir)
    # The self-test remains a fake-process boundary. Its pinned YAML fixture is
    # materialized by the same formal producer even on a clean independent entry.
    Invoke-PalLintOnce
    & pwsh -NoProfile -NonInteractive -File (Join-Path $script:RepoRoot 'tests/PalLint.Tests.ps1') `
        -EvidenceDirectory (Join-Path $ArtifactsDir 'lint-guard-selftest')
    if ($LASTEXITCODE -ne 0) { throw "PalLint.Tests.ps1 failed (exit $LASTEXITCODE)." }
}

$script:ResourceLintPassed = $false
if ($CliArgs.Count -gt 0 -and $CliArgs[0] -eq 'solve-battle') {
    # This report-producing command validates its own arguments before any .NET process.
    # In particular, its --out names a report file rather than a test artifact directory.
    $usage = 'Use solve-battle --input <battle-setup.json> [--data <fixed-data.json>] [--equipment-plan <plan.json>] [--goal win|lose|win-or-escape|continue-game] [--beam-width N] [--node-limit N] [--time-limit-ms N] [--round-limit N] [--candidate-limit N] [--out <report.json>], or solve-battle --batch <manifest.json> --out <report-directory>.'
    if ($CliArgs.Count -eq 2 -and $CliArgs[1] -eq '--help') { Write-Output $usage; exit 0 }
    $options = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    $allowed = @('input', 'data', 'equipment-plan', 'batch', 'goal', 'beam-width', 'node-limit', 'time-limit-ms', 'round-limit', 'candidate-limit', 'out', 'repo-root')
    $script:SolveBattleArtifactsDirectory = ''
    $solveClock = [Diagnostics.Stopwatch]::StartNew()
    function Get-SolveBattleArtifactsDirectory {
        if (-not $script:SolveBattleArtifactsDirectory) {
            $summaryOut = if ($env:PAL_ARTIFACTS_DIR) { Join-Path $env:PAL_ARTIFACTS_DIR ('solve-battle-host/' + [guid]::NewGuid().ToString('N')) } else { '' }
            $script:SolveBattleArtifactsDirectory = New-ArtifactsDirectory -Root $script:RepoRoot -ExplicitOut $summaryOut -Label 'solve-battle'
        }
        return $script:SolveBattleArtifactsDirectory
    }
    function Write-SolveBattleStage {
        param([string]$Phase, [Nullable[int]]$NativeExitCode = $null)
        $reportExists = $false
        if ($options.ContainsKey('out')) {
            $reportPath = if ($options.ContainsKey('batch')) { Join-Path $options['out'] 'summary.json' } else { $options['out'] }
            $reportExists = [IO.File]::Exists($reportPath)
        }
        $stage = [ordered]@{
            phase = $Phase
            elapsedMs = $solveClock.Elapsed.TotalMilliseconds
            reportExists = $reportExists
        }
        if ($null -ne $NativeExitCode) { $stage['nativeExitCode'] = $NativeExitCode }
        $directory = Get-SolveBattleArtifactsDirectory
        [IO.File]::AppendAllText((Join-Path $directory 'stages.jsonl'), ((ConvertTo-Json -InputObject $stage -Compress) + "`n"), [Text.UTF8Encoding]::new($false))
    }
    function Write-SolveBattleRunSummary {
        param([string]$Status, [string]$ErrorMsg = '', [Nullable[int]]$NativeExitCode = $null)
        $summaryDirectory = Get-SolveBattleArtifactsDirectory
        $summary = New-RunSummaryObject -Command 'solve-battle' -Status $Status -ErrorMsg $ErrorMsg `
            -ArtifactsDir (ConvertTo-RepoRelativePath -RepositoryRoot $script:RepoRoot -Path $summaryDirectory)
        if ($null -ne $NativeExitCode) { $summary['nativeExitCode'] = $NativeExitCode }
        [void](Write-RunSummaryJson -ArtifactsDir $summaryDirectory -Summary $summary)
        if ($ErrorMsg) { [Console]::Error.WriteLine($ErrorMsg) }
    }
    $emitSummary = $false
    try {
        for ($i = 1; $i -lt $CliArgs.Count;) {
            $token = $CliArgs[$i]
            if (-not $token.StartsWith('--')) { throw 'option' }
            $key = $token.Substring(2)
            if ($key -ceq 'summary') {
                if ($emitSummary) { throw 'option' }
                $emitSummary = $true
                $i += 1
                continue
            }
            if ($key -cnotin $allowed -or $i + 1 -ge $CliArgs.Count -or [string]::IsNullOrWhiteSpace($CliArgs[$i + 1]) -or
                $CliArgs[$i + 1].StartsWith('--') -or -not $options.TryAdd($key, $CliArgs[$i + 1])) { throw 'option' }
            if ($key -eq 'repo-root') { $script:RepoRoot = [IO.Path]::GetFullPath($options[$key]) }
            $i += 2
        }
        if ($options.ContainsKey('input') -eq $options.ContainsKey('batch')) { throw 'input' }
        if ($options.ContainsKey('batch')) {
            if ($emitSummary -or -not $options.ContainsKey('out') -or @($options.Keys | Where-Object { $_ -notin @('batch', 'out', 'repo-root') }).Count -gt 0) { throw 'batch' }
        }
        if ($options.ContainsKey('goal') -and $options['goal'] -cnotin @('win', 'lose', 'win-or-escape', 'continue-game')) { throw 'goal' }
        foreach ($key in @('beam-width', 'node-limit', 'time-limit-ms', 'round-limit', 'candidate-limit')) {
            if (-not $options.ContainsKey($key)) { continue }
            $number = 0L
            $minimum = if ($key -in @('time-limit-ms', 'round-limit')) { 0L } else { 1L }
            $maximum = if ($key -eq 'time-limit-ms') { [long]::MaxValue } else { [int]::MaxValue }
            if (-not [long]::TryParse($options[$key], [Globalization.NumberStyles]::None, [Globalization.CultureInfo]::InvariantCulture, [ref]$number) -or
                $number -lt $minimum -or $number -gt $maximum) { throw 'budget' }
        }
    } catch {
        Write-SolveBattleRunSummary -Status 'error' -ErrorMsg "Check required input and option values. $usage"
        exit 1
    }
    $solverArguments = [Collections.Generic.List[string]]::new()
    foreach ($key in $allowed) {
        if ($key -ne 'repo-root' -and $options.ContainsKey($key)) {
            $solverArguments.Add("--$key")
            $solverArguments.Add($options[$key])
        }
    }
    if ($emitSummary) { $solverArguments.Add('--summary') }
    $project = Join-Path $script:RepoRoot 'tools/Pal.SolveBattle/Pal.SolveBattle.csproj'
    Write-SolveBattleStage -Phase 'build-enter'
    & dotnet build $project --configuration Debug --nologo --verbosity quiet --disable-build-servers | ForEach-Object { [Console]::Error.WriteLine([string]$_) }
    $buildExit = $LASTEXITCODE
    Write-SolveBattleStage -Phase 'build-returned' -NativeExitCode $buildExit
    if ($buildExit -ne 0) {
        Write-SolveBattleRunSummary -Status 'failed' -ErrorMsg 'Solver CLI build failed; inspect the compiler diagnostics.' -NativeExitCode $buildExit
        exit 1
    }
    Write-SolveBattleStage -Phase 'solver-enter'
    & dotnet (Join-Path $script:RepoRoot 'tools/Pal.SolveBattle/bin/Debug/net10.0/Pal.SolveBattle.dll') @solverArguments
    $solverExit = $LASTEXITCODE
    Write-SolveBattleStage -Phase 'solver-returned' -NativeExitCode $solverExit
    if ($solverExit -ne 0) {
        Write-SolveBattleRunSummary -Status 'error' -ErrorMsg "Solver CLI returned exit code $solverExit. Check input and fixed data. $usage" -NativeExitCode $solverExit
        exit 1
    }
    Write-SolveBattleRunSummary -Status 'passed' -NativeExitCode 0
    exit 0
}
if ($CliArgs.Count -gt 0 -and $CliArgs[0] -eq 'inspect') {
    $inspectUsage = 'Use inspect [--raw-dir <dir>] [--scene <id>] [--scene-graph <from..to>] [--script <entry> [--count N] [--include-dialog]] [--walk-check <sceneId> --from x,y --to x,y [--interact]] [--team <id>] [--magic <objId>] [--corpus-audit].'
    $rawDir = ''
    $forwarded = [Collections.Generic.List[string]]::new()
    for ($i = 1; $i -lt $CliArgs.Count; $i++) {
        $tok = $CliArgs[$i]
        if ($tok -eq '--raw-dir') {
            if ($i + 1 -ge $CliArgs.Count -or [string]::IsNullOrWhiteSpace($CliArgs[$i + 1])) {
                [Console]::Error.WriteLine("inspect: --raw-dir requires a directory path. $inspectUsage")
                exit 1
            }
            $rawDir = $CliArgs[++$i]
            continue
        }
        $forwarded.Add($tok)
    }
    if ($forwarded.Contains('--help')) {
        Write-Output $inspectUsage
        exit 0
    }
    if ([string]::IsNullOrWhiteSpace($rawDir)) { $rawDir = [string]$env:PAL_RAW_DATA_DIR }
    if ([string]::IsNullOrWhiteSpace($rawDir) -or -not (Test-Path -LiteralPath $rawDir -PathType Container)) {
        [Console]::Error.WriteLine("inspect: raw MKF directory is required via --raw-dir <dir> or PAL_RAW_DATA_DIR. $inspectUsage")
        exit 1
    }
    $extractProject = Join-Path $script:RepoRoot 'tools/Pal.Extract/Pal.Extract.csproj'
    & dotnet build $extractProject --configuration Debug --nologo --verbosity quiet --disable-build-servers | ForEach-Object { [Console]::Error.WriteLine([string]$_) }
    if ($LASTEXITCODE -ne 0) { exit 1 }
    $extractDll = Join-Path $script:RepoRoot 'tools/Pal.Extract/bin/Debug/net10.0/Pal.Extract.dll'
    & dotnet $extractDll query-world --input $rawDir @forwarded
    exit $LASTEXITCODE
}
$parsed = $null
try {
    $parsed = Parse-Options -Tokens $CliArgs
} catch {
    $errMsg = $_.Exception.Message
    [Console]::Error.WriteLine("pal.ps1 error: $errMsg")
    $art = New-ArtifactsDirectory -Root $script:RepoRoot -ExplicitOut '' -Label 'error'
    $sum = New-RunSummaryObject -Command ($CliArgs -join ' ') -Status 'error' -ErrorMsg $errMsg `
        -ArtifactsDir (ConvertTo-RepoRelativePath -RepositoryRoot $script:RepoRoot -Path $art)
    [void](Write-RunSummaryJson -ArtifactsDir $art -Summary $sum)
    exit 1
}

if ($parsed.Flags.ContainsKey('repo-root')) {
    $script:RepoRoot = [IO.Path]::GetFullPath([string]$parsed.Flags['repo-root'])
}

if ($parsed.Flags.ContainsKey('help') -or $parsed.Positionals.Count -eq 0) {
    Show-Usage
    exit 0
}

$cmd = $parsed.Positionals[0].ToLowerInvariant()
$sub = if ($parsed.Positionals.Count -ge 2) { $parsed.Positionals[1].ToLowerInvariant() } else { '' }
$commandLabel = if ($sub) { "$cmd $sub" } else { $cmd }

# report writes a markdown file (not an artifacts directory) when --out is a file path
if ($cmd -eq 'report') {
    try {
        $fromDirs = @($parsed.Multi['from'])
        if ($fromDirs.Count -eq 0) { throw 'report requires at least one --from <artifacts-dir>.' }
        $summaries = [Collections.Generic.List[object]]::new()
        $trxFailures = [Collections.Generic.List[object]]::new()
        foreach ($d in $fromDirs) {
            $fullDir = Resolve-PathUnderRoot -Root $script:RepoRoot -Path $d
            $sumFile = Join-Path $fullDir 'run-summary.json'
            if (-not (Test-Path -LiteralPath $sumFile -PathType Leaf)) {
                throw "run-summary.json not found in $fullDir"
            }
            $sumObj = [IO.File]::ReadAllText($sumFile, [Text.Encoding]::UTF8) | ConvertFrom-Json
            $summaries.Add($sumObj)
            if ($sumObj.PSObject.Properties['trxFiles'] -and $sumObj.trxFiles) {
                foreach ($relTrx in @($sumObj.trxFiles)) {
                    $trxFull = Resolve-PathUnderRoot -Root $fullDir -Path ([string]$relTrx)
                    foreach ($failItem in @(Read-TrxFailures -TrxPath $trxFull)) {
                        $trxFailures.Add($failItem)
                    }
                }
            }
        }
        $fmt = if ($parsed.Flags.ContainsKey('format')) { [string]$parsed.Flags['format'] } else { 'pr-comment' }
        if ($fmt -notin @('pr-comment', 'summary')) { throw "Unsupported --format '$fmt'. Allowed: pr-comment, summary." }
        $sha = Get-CurrentCommitSha -Root $script:RepoRoot
        $md = Format-MarkdownReport -Summaries $summaries.ToArray() -CommitSha $sha -Format $fmt -TrxFailures $trxFailures.ToArray()
        if ($parsed.Flags.ContainsKey('out')) {
            $outFile = Resolve-PathUnderRoot -Root $script:RepoRoot -Path ([string]$parsed.Flags['out'])
            $parent = Split-Path $outFile -Parent
            if ($parent) { [void][IO.Directory]::CreateDirectory($parent) }
            [IO.File]::WriteAllText($outFile, $md, [Text.UTF8Encoding]::new($false))
            Write-Host "Report written to $outFile"
        } else {
            Write-Output $md
        }
        exit 0
    } catch {
        $errMsg = $_.Exception.Message
        [Console]::Error.WriteLine("pal.ps1 report error: $errMsg")
        $art = New-ArtifactsDirectory -Root $script:RepoRoot -ExplicitOut '' -Label 'report-error'
        $sum = New-RunSummaryObject -Command 'report' -Status 'error' -ErrorMsg $errMsg `
            -ArtifactsDir (ConvertTo-RepoRelativePath -RepositoryRoot $script:RepoRoot -Path $art)
        $sumPath = Write-RunSummaryJson -ArtifactsDir $art -Summary $sum
        if ($parsed.Flags.ContainsKey('json')) { Write-Output "PAL_SUMMARY_JSON=$sumPath" }
        exit 1
    }
}

$sw = [Diagnostics.Stopwatch]::StartNew()
$explicitOut = if ($parsed.Flags.ContainsKey('out')) {
    [string]$parsed.Flags['out']
} elseif ($cmd -eq 'assets' -and $sub -eq 'pack') {
    '.artifacts/asset-packs'
} elseif ($cmd -eq 'package' -and $sub -eq 'win64') {
    '.artifacts/package/win64'
} else {
    ''
}
$artifactsDir = New-ArtifactsDirectory -Root $script:RepoRoot -ExplicitOut $explicitOut -Label ($commandLabel -replace '\s+', '-')
$state = @{
    Status        = 'passed'
    ErrorMsg      = $null
    Total         = 0
    Passed        = 0
    Failed        = 0
    Skipped       = 0
    Steps         = [Collections.Generic.List[object]]::new()
    TrxFiles      = [Collections.Generic.List[string]]::new()
    CoverageFiles = [Collections.Generic.List[string]]::new()
    Coverage      = [Collections.Generic.List[object]]::new()
    L1Anomalies   = [Collections.Generic.List[string]]::new()
    E2E           = $null
}

try {
    $godotOpt = if ($parsed.Flags.ContainsKey('godot-path')) { [string]$parsed.Flags['godot-path'] } else { '' }
    $filterOpt = if ($parsed.Flags.ContainsKey('filter')) { [string]$parsed.Flags['filter'] } else { '' }
    $projectOpt = if ($parsed.Flags.ContainsKey('project')) { [string]$parsed.Flags['project'] } else { '' }

    switch ($cmd) {
        'lint' {
            Invoke-PalLintOnce
        }
        'test' {
            $testSub = if ($sub) { $sub } else { 'affected' }
            $commandLabel = "test $testSub"
            switch ($testSub) {
                'affected' {
                    $baseOpt = if ($parsed.Flags.ContainsKey('base')) { [string]$parsed.Flags['base'] } else { '' }
                    $forceAll = $parsed.Flags.ContainsKey('all')
                    $explainOnly = $parsed.Flags.ContainsKey('explain')
                    $gitInfo = Get-ChangedFilesFromGit -RepositoryRoot $script:RepoRoot -BaseRef $baseOpt
                    $sel = Resolve-AffectedSelection -RepositoryRoot $script:RepoRoot -ChangedFiles $gitInfo.Files -ForceAll:$forceAll

                    Write-Host "Affected selection (map v$($sel.MapVersion), base $($gitInfo.BaseCommit)): mode=$($sel.Mode)"
                    Write-Host "Reason: $($sel.Reason)"
                    foreach ($dec in $sel.FileDecisions) {
                        $rText = if ($dec.rules.Count -gt 0) { $dec.rules -join ',' } else { '<unmatched>' }
                        $tText = if ($dec.targets.Count -gt 0) { $dec.targets -join ',' } else { 'none' }
                        Write-Host "  $($dec.file) -> [$rText] -> $tText"
                    }
                    Write-Host "Selected targets: $(if ($sel.Targets.Count -gt 0) { $sel.Targets -join ', ' } else { '<none (no-op)>' })"

                    if ($explainOnly -or $sel.Mode -eq 'no-op') {
                        if ($sel.Mode -eq 'no-op') { Write-Host 'NO-OP: No tests required for this change set.' }
                        break
                    }

                    if ($sel.Mode -ne 'full' -and ('prepare' -in $sel.Targets -or @($sel.Targets | Where-Object { $_ -like 'game:*' }).Count -gt 0)) {
                        Invoke-PalLintOnce
                    }

                    if ($sel.Mode -eq 'full') {
                        Invoke-FullTestSuite -Coverage:$parsed.Flags.ContainsKey('coverage') -GodotPathOpt $godotOpt -IncludeRealAssets:$parsed.Flags.ContainsKey('include-real-assets') -ArtifactsDir $artifactsDir -State $state
                    } else {
                        if ('core-unit' -in $sel.Targets) {
                            Invoke-UnitTarget -ProjectScope 'core' -Filter $filterOpt -Coverage:$parsed.Flags.ContainsKey('coverage') -ArtifactsDir $artifactsDir -State $state
                        }
                        if ('extract-unit' -in $sel.Targets) {
                            Invoke-UnitTarget -ProjectScope 'extract' -Filter $filterOpt -Coverage:$parsed.Flags.ContainsKey('coverage') -ArtifactsDir $artifactsDir -State $state
                        }
                        if ('solver-unit' -in $sel.Targets) {
                            Invoke-UnitTarget -ProjectScope 'solver' -Filter $filterOpt -Coverage:$parsed.Flags.ContainsKey('coverage') -ArtifactsDir $artifactsDir -State $state
                        }
                        if ('solver-integration' -in $sel.Targets) {
                            Invoke-IntegrationTarget -ProjectScope 'solver' -Filter $filterOpt -GodotPathOpt '' -ArtifactsDir $artifactsDir -State $state
                        }
                        if ('extract-integration' -in $sel.Targets) {
                            Invoke-IntegrationTarget -ProjectScope 'extract' -Filter $filterOpt -GodotPathOpt $godotOpt -ArtifactsDir $artifactsDir -State $state
                        }
                        if ('prepare' -in $sel.Targets) {
                            Invoke-IntegrationTarget -ProjectScope 'prepare' -Filter $filterOpt -GodotPathOpt $godotOpt -ArtifactsDir $artifactsDir -State $state
                        }
                        $gameTargets = @($sel.Targets | Where-Object { $_.StartsWith('game:', [StringComparison]::OrdinalIgnoreCase) })
                        if ($gameTargets.Count -gt 0) {
                            $cats = if ('game:*' -in $gameTargets) { @() } else { @($gameTargets | ForEach-Object { $_.Substring(5) }) }
                            Invoke-GameTarget -Categories $cats -Filter $filterOpt -GodotPathOpt $godotOpt -IncludeRealAssets:$parsed.Flags.ContainsKey('include-real-assets') -ArtifactsDir $artifactsDir -State $state
                        }
                    }
                }
                'unit' {
                    Invoke-UnitTarget -ProjectScope $projectOpt -Filter $filterOpt -Coverage:$parsed.Flags.ContainsKey('coverage') -ArtifactsDir $artifactsDir -State $state
                }
                'integration' {
                    Invoke-IntegrationTarget -ProjectScope $projectOpt -Filter $filterOpt -GodotPathOpt $godotOpt -ArtifactsDir $artifactsDir -State $state
                }
                'game' {
                    Invoke-GameTarget -Categories $parsed.Multi['category'].ToArray() -Filter $filterOpt -GodotPathOpt $godotOpt -IncludeRealAssets:$parsed.Flags.ContainsKey('include-real-assets') -BlameHang:$parsed.Flags.ContainsKey('blame-hang') -NoBuild:$parsed.Flags.ContainsKey('no-build') -ArtifactsDir $artifactsDir -State $state
                }
                'check-map' {
                    Invoke-MapSelfCheck
                }
                'check-ledger' {
                    Invoke-CapabilityLedgerCheck -RepositoryRoot $script:RepoRoot -Update:$parsed.Flags.ContainsKey('update')
                }
                'check-arch' {
                    Invoke-ArchCheck -RepositoryRoot $script:RepoRoot
                }
                'lint-guard' {
                    Invoke-LintGuardSelfTest -ArtifactsDir $artifactsDir
                }
                'e2e' {
                    $scenarioOpt = if ($parsed.Flags.ContainsKey('scenario')) { [string]$parsed.Flags['scenario'] } else { '' }
                    $phaseOpt = if ($parsed.Flags.ContainsKey('phase')) { [string]$parsed.Flags['phase'] } else { '' }
                    $resumeFromOpt = if ($parsed.Flags.ContainsKey('resume-from')) { [string]$parsed.Flags['resume-from'] } else { '' }
                    $scopeOpt = if ($parsed.Flags.ContainsKey('scope')) { [string]$parsed.Flags['scope'] } else { 'default' }
                    $assetsPckDirOpt = if ($parsed.Flags.ContainsKey('assets-pck-dir')) { [string]$parsed.Flags['assets-pck-dir'] } else { $null }
                    Invoke-E2ETarget -Gpu:$parsed.Flags.ContainsKey('gpu') `
                        -UpdateGolden:$parsed.Flags.ContainsKey('update-golden') `
                        -ScenarioOpt $scenarioOpt -PhaseOpt $phaseOpt `
                        -DevSnapshot:$parsed.Flags.ContainsKey('dev-snapshot') `
                        -ResumeFromOpt $resumeFromOpt `
                        -Filter $filterOpt -NoBuild:$parsed.Flags.ContainsKey('no-build') `
                        -GodotPathOpt $godotOpt -ScopeOpt $scopeOpt `
                        -AssetsPckDirOpt $assetsPckDirOpt `
                        -ArtifactsDir $artifactsDir -State $state
                }
                { $_ -in @('full', 'all') } {
                    Invoke-FullTestSuite -Coverage:$parsed.Flags.ContainsKey('coverage') -GodotPathOpt $godotOpt -IncludeRealAssets:$parsed.Flags.ContainsKey('include-real-assets') -ArtifactsDir $artifactsDir -State $state
                }
                default {
                    $state.Status = 'error'
                    throw "Unknown test subcommand '$testSub'. Expected: affected, unit, integration, game, e2e, full, all, check-map, check-ledger, check-arch, lint-guard."
                }
            }
        }
        'ci' {
            switch ($sub) {
                'dotnet' {
                    Write-Host '==> Guard: No Git LFS pointers in committable trees (src/tests/tools)'
                    Push-Location $script:RepoRoot
                    try {
                        $pointers = @(& git grep --cached -l -e 'version https://git-lfs' -- src tests tools)
                        $grepExit = $LASTEXITCODE
                        if ($grepExit -gt 1) { throw "git grep failed with exit $grepExit." }
                        if ($grepExit -eq 0 -and $pointers.Count -gt 0) {
                            throw "LFS pointers inside committable trees (src/tests/tools): $($pointers -join ', ')"
                        }
                    } finally { Pop-Location }

                    Write-Host '==> Guard: PowerShell syntax'
                    & pwsh -NoProfile -NonInteractive -File (Join-Path $script:RepoRoot 'scripts/Test-PowerShellSyntax.ps1') -RepositoryRoot $script:RepoRoot
                    if ($LASTEXITCODE -ne 0) { throw "Test-PowerShellSyntax.ps1 failed (exit $LASTEXITCODE)." }

                    Write-Host '==> Guard: Unit boundary'
                    & pwsh -NoProfile -NonInteractive -File (Join-Path $script:RepoRoot 'scripts/Test-UnitBoundary.ps1') -RepositoryRoot $script:RepoRoot
                    if ($LASTEXITCODE -ne 0) { throw "Test-UnitBoundary.ps1 failed (exit $LASTEXITCODE)." }

                    Write-Host '==> Guard: Repo hygiene'
                    & pwsh -NoProfile -NonInteractive -File (Join-Path $script:RepoRoot 'scripts/Test-RepoHygiene.ps1') -RepositoryRoot $script:RepoRoot -AllDocs
                    if ($LASTEXITCODE -ne 0) { throw "Test-RepoHygiene.ps1 failed (exit $LASTEXITCODE)." }

                    Write-Host '==> Self-test: PalFrontDoor.Tests.ps1'
                    & pwsh -NoProfile -NonInteractive -File (Join-Path $script:RepoRoot 'tests/PalFrontDoor.Tests.ps1')
                    if ($LASTEXITCODE -ne 0) { throw "PalFrontDoor.Tests.ps1 failed (exit $LASTEXITCODE)." }

                    Write-Host '==> Self-test: PalLint.Tests.ps1'
                    Invoke-LintGuardSelfTest -ArtifactsDir $artifactsDir

                    Write-Host '==> Self-test: Test-PowerShellSyntax.Tests.ps1'
                    & pwsh -NoProfile -NonInteractive -File (Join-Path $script:RepoRoot 'tests/Test-PowerShellSyntax.Tests.ps1')
                    if ($LASTEXITCODE -ne 0) { throw "Test-PowerShellSyntax.Tests.ps1 failed (exit $LASTEXITCODE)." }

                    Write-Host '==> Self-test: UnitBoundary.Tests.ps1'
                    & pwsh -NoProfile -NonInteractive -File (Join-Path $script:RepoRoot 'tests/UnitBoundary.Tests.ps1')
                    if ($LASTEXITCODE -ne 0) { throw "UnitBoundary.Tests.ps1 failed (exit $LASTEXITCODE)." }

                    Write-Host '==> Self-test: RepoHygiene.Tests.ps1'
                    & pwsh -NoProfile -NonInteractive -File (Join-Path $script:RepoRoot 'tests/RepoHygiene.Tests.ps1')
                    if ($LASTEXITCODE -ne 0) { throw "RepoHygiene.Tests.ps1 failed (exit $LASTEXITCODE)." }
                    Invoke-MapSelfCheck
                    Invoke-CapabilityLedgerCheck -RepositoryRoot $script:RepoRoot
                    Invoke-UnitTarget -ProjectScope '' -Filter '' -Coverage -EmitJunit -ArtifactsDir $artifactsDir -State $state
                    Invoke-IntegrationTarget -ProjectScope 'extract' -Filter '' -GodotPathOpt '' -EmitJunit -ArtifactsDir $artifactsDir -State $state
                    Invoke-IntegrationTarget -ProjectScope 'solver' -Filter '' -GodotPathOpt '' -EmitJunit -ArtifactsDir $artifactsDir -State $state
                }
                'prepare' {
                    Invoke-IntegrationTarget -ProjectScope 'prepare' -Filter '' -GodotPathOpt $godotOpt -EmitJunit -ArtifactsDir $artifactsDir -State $state
                }
                'game' {
                    # Partition into four disjoint Godot sessions: Profiles+Prepare, World+Cutscene+Audio+Dialogue (M10 heavy world/soak + dialogue fixtures),
                    # Process (child-process CLI/mount suites), and remaining Runtime/Scene/Battle, so no single process
                    # accumulates enough RefCounted Gen2 wrappers to trigger Godot 4.7.2's mono_object_disposed_baseref GC crash on Linux
                    # or exceeds the 600s per-host test timeout.
                    Invoke-PalLintOnce
                    Invoke-WithPalEngineSerialLock -OwnerLabel 'ci-game' -RepositoryRoot $script:RepoRoot -ScriptBlock {
                        $prevCiGameAssetsPackDir = $env:PAL_ASSETS_PACK_DIR
                        try {
                            Remove-Item Env:PAL_ASSETS_PACK_DIR -ErrorAction SilentlyContinue
                            Ensure-GodotImportCache -GodotPathOpt $godotOpt
                            $godot = Resolve-ReadyGodotBinary -ExplicitPath $godotOpt
                            Invoke-DotnetTestStep -Name 'Pal.Game.Tests.ProfilesPrepare' `
                                -ProjectRelPath 'tests/Pal.Game.Tests/Pal.Game.Tests.csproj' `
                                -ArtifactsDir $artifactsDir -RunSettingsRelPath 'tests/Pal.Game.Tests/game.runsettings' `
                                -Filter '(TestCategory=Profiles|TestCategory=Prepare)&TestCategory!=RealAssets&TestCategory!=E2E' -EmitJunit -BlameHang -GodotExe $godot -State $state
                            Invoke-DotnetTestStep -Name 'Pal.Game.Tests.WorldAndCutscene' `
                                -ProjectRelPath 'tests/Pal.Game.Tests/Pal.Game.Tests.csproj' `
                                -ArtifactsDir $artifactsDir -RunSettingsRelPath 'tests/Pal.Game.Tests/game.runsettings' `
                                -Filter '(TestCategory=MultiScene|TestCategory=Audio|TestCategory=Cutscene|TestCategory=Dialogue)&TestCategory!=Profiles&TestCategory!=Prepare&TestCategory!=RealAssets&TestCategory!=E2E' -EmitJunit -BlameHang -GodotExe $godot -State $state
                            Invoke-DotnetTestStep -Name 'Pal.Game.Tests.Process' `
                                -ProjectRelPath 'tests/Pal.Game.Tests/Pal.Game.Tests.csproj' `
                                -ArtifactsDir $artifactsDir -RunSettingsRelPath 'tests/Pal.Game.Tests/game.runsettings' `
                                -Filter 'TestCategory=Process&TestCategory!=Profiles&TestCategory!=Prepare&TestCategory!=MultiScene&TestCategory!=Audio&TestCategory!=Cutscene&TestCategory!=Dialogue&TestCategory!=RealAssets&TestCategory!=E2E' -EmitJunit -BlameHang -GodotExe $godot -State $state
                            Invoke-DotnetTestStep -Name 'Pal.Game.Tests.Runtime' `
                                -ProjectRelPath 'tests/Pal.Game.Tests/Pal.Game.Tests.csproj' `
                                -ArtifactsDir $artifactsDir -RunSettingsRelPath 'tests/Pal.Game.Tests/game.runsettings' `
                                -Filter 'TestCategory!=Profiles&TestCategory!=Prepare&TestCategory!=MultiScene&TestCategory!=Audio&TestCategory!=Cutscene&TestCategory!=Dialogue&TestCategory!=Process&TestCategory!=RealAssets&TestCategory!=E2E' -EmitJunit -BlameHang -GodotExe $godot -State $state
                        } finally {
                            if ($null -eq $prevCiGameAssetsPackDir) { Remove-Item Env:PAL_ASSETS_PACK_DIR -ErrorAction SilentlyContinue }
                            else { $env:PAL_ASSETS_PACK_DIR = $prevCiGameAssetsPackDir }
                        }
                    }
                }
                default {
                    $state.Status = 'error'
                    throw "Unknown ci subcommand '$sub'. Expected: dotnet, prepare, game."
                }
            }
        }
        'godot' {
            switch ($sub) {
                'install' {
                    $dest = if ($parsed.Flags.ContainsKey('destination')) { [string]$parsed.Flags['destination'] } else { Join-Path ([IO.Path]::GetTempPath()) ('godot-4.7.2-' + [guid]::NewGuid().ToString('N')) }
                    $plat = if ($parsed.Flags.ContainsKey('platform')) { [string]$parsed.Flags['platform'] } else { 'auto' }
                    $exe = & (Join-Path $script:RepoRoot 'scripts/Get-Godot.ps1') -Destination $dest -Platform $plat
                    if ([string]::IsNullOrWhiteSpace([string]$exe)) { throw 'scripts/Get-Godot.ps1 failed.' }
                    Write-Output $exe
                    if ($env:GITHUB_ENV) {
                        [IO.File]::AppendAllText($env:GITHUB_ENV, "GODOT_BIN=$exe`n")
                    }
                }
                'install-templates' {
                    $tplArgs = @{}
                    if ($parsed.Flags.ContainsKey('destination')) {
                        $tplArgs['Destination'] = [string]$parsed.Flags['destination']
                    }
                    $installedDir = & (Join-Path $script:RepoRoot 'scripts/Get-GodotExportTemplates.ps1') @tplArgs
                    if ([string]::IsNullOrWhiteSpace([string]$installedDir)) {
                        throw 'scripts/Get-GodotExportTemplates.ps1 failed.'
                    }
                    Write-Output $installedDir
                }
                'locate' {
                    $exe = Resolve-GodotBinary -ExplicitPath $godotOpt
                    $ver = Assert-PinnedGodotVersion -GodotExe $exe
                    Write-Output "$exe ($ver)"
                }
                'import' {
                    Invoke-GodotImportWarmup -GodotPathOpt $godotOpt
                }
                default {
                    $state.Status = 'error'
                    throw "Unknown godot subcommand '$sub'. Expected: install, install-templates, locate, import."
                }
            }
        }
        'assets' {
            switch ($sub) {
                'prepare' {
                    $kind = if ($parsed.Flags.ContainsKey('kind')) { [string]$parsed.Flags['kind'] } else { '' }
                    $scopeOpt = if ($parsed.Flags.ContainsKey('scope')) { [string]$parsed.Flags['scope'] } else { 'default' }
                    if (-not $kind) {
                        $info = Invoke-WithPalEngineSerialLock -OwnerLabel 'assets-prepare' -RepositoryRoot $script:RepoRoot -ScriptBlock {
                            Initialize-T3Assets -RepositoryRoot $script:RepoRoot -GodotPath $godotOpt -Scope $scopeOpt -BeforeResourceLoad { Invoke-PalLintOnce }
                        }
                        $hitText = if ($info.PreparedNow) { 'built and cached' } else { 'cache hit' }
                        Write-Output "T3 shared asset cache ready: $($info.CacheKey) ($hitText, worktree=$($info.LinkMode))"
                        if ($info.Scope -eq 'full') {
                            Write-Host '==> Running Layer A full closure audit after assets prepare --scope full'
                            Invoke-AssetsAudit -RepositoryRoot $script:RepoRoot -Scope 'full' -ArtifactsDir $artifactsDir
                        }
                        break
                    }
                    $scriptMap = @{
                        'scene'          = 'scripts/Prepare-GameScene.ps1'
                        'dialogue'       = 'scripts/Prepare-DialoguePackage.ps1'
                        'battle-data'    = 'scripts/Prepare-BattleData.ps1'
                        'battle-context' = 'scripts/Prepare-BattleContext.ps1'
                        'fire-effects'   = 'scripts/Prepare-FireEffects.ps1'
                        'item-bitmaps'   = 'scripts/Prepare-ItemBitmaps.ps1'
                        'campaign-data'  = 'scripts/Prepare-CampaignData.ps1'
                        'story'          = 'scripts/Prepare-StoryPackage.ps1'
                        'world'          = 'scripts/Prepare-World.ps1'
                        'audio'          = 'scripts/Prepare-Audio.ps1'
                        'cutscenes'      = 'scripts/Prepare-Cutscenes.ps1'
                    }
                    if (-not $scriptMap.ContainsKey($kind)) {
                        $state.Status = 'error'
                        throw "assets prepare --kind must be one of <$($scriptMap.Keys -join '|')>."
                    }
                    if (-not $parsed.Flags.ContainsKey('input') -or -not $parsed.Flags.ContainsKey('output')) {
                        $state.Status = 'error'
                        throw 'assets prepare requires --input <dir> and --output <dir>.'
                    }
                    $prepArgs = @('-InputPath', [string]$parsed.Flags['input'], '-OutputPath', [string]$parsed.Flags['output'])
                    if ($parsed.Flags.ContainsKey('mode')) {
                        if ($kind -ne 'fire-effects') {
                            $state.Status = 'error'
                            throw "Option '--mode' is only supported for assets prepare --kind fire-effects."
                        }
                        $modeOpt = ([string]$parsed.Flags['mode']).Trim().ToLowerInvariant()
                        if ($modeOpt -notin @('fire', 'effect', 'summon', 'abc', 'f')) {
                            $state.Status = 'error'
                            throw "assets prepare --kind fire-effects --mode must be one of <fire|effect|summon|abc|f>."
                        }
                        $prepArgs += @('-Mode', $modeOpt)
                    }
                    if ($kind -eq 'battle-context') {
                        if (-not $parsed.Flags.ContainsKey('static-resources') -or -not $parsed.Flags.ContainsKey('static-profile')) {
                            $state.Status = 'error'
                            throw 'assets prepare --kind battle-context requires --static-resources <dir> and --static-profile <path>.'
                        }
                        $prepArgs += @('-StaticResources', [string]$parsed.Flags['static-resources'], '-StaticProfile', [string]$parsed.Flags['static-profile'])
                        if ($parsed.Flags.ContainsKey('battle-resources')) {
                            $prepArgs += @('-BattleResources', [string]$parsed.Flags['battle-resources'])
                        }
                    }
                    if ($godotOpt) { $prepArgs += @('-GodotPath', $godotOpt) }
                    Invoke-PalLintOnce
                    Invoke-WithPalEngineSerialLock -OwnerLabel "assets-prepare-$kind" -RepositoryRoot $script:RepoRoot -ScriptBlock {
                        & pwsh -NoProfile -NonInteractive -File (Join-Path $script:RepoRoot $scriptMap[$kind]) @prepArgs
                        if ($LASTEXITCODE -ne 0) { throw "Asset preparation '$kind' failed with exit code $LASTEXITCODE." }
                    }
                }
                'status' {
                    $scopeOpt = if ($parsed.Flags.ContainsKey('scope')) { [string]$parsed.Flags['scope'] } else { 'default' }
                    $info = Get-T3CacheInfo -RepositoryRoot $script:RepoRoot -Scope $scopeOpt
                    if (-not $info.Configured) {
                        Write-Output 'T3 shared asset cache: PAL_RAW_DATA_DIR not configured (set PAL_RAW_DATA_DIR to enable T3).'
                    } else {
                        $assetState = if ($info.AssetsHit) { 'HIT' } else { 'MISS' }
                        $goldenState = if ($info.GoldensHit) { 'HIT' } else { 'MISS' }
                        Write-Output "T3 shared asset cache: key=$($info.CacheKey) assets=$assetState goldens=$goldenState (private paths omitted)"
                    }
                }
                'inspect' {
                    Invoke-AssetsInspect -RepositoryRoot $script:RepoRoot -AsJson:$parsed.Flags.ContainsKey('json')
                }
                'audit' {
                    $scopeOpt = if ($parsed.Flags.ContainsKey('scope')) { [string]$parsed.Flags['scope'] } else { 'full' }
                    Invoke-AssetsAudit -RepositoryRoot $script:RepoRoot -Scope $scopeOpt -ArtifactsDir $artifactsDir -AsJson:$parsed.Flags.ContainsKey('json')
                }
                'pack' {
                    $scopeOpt = if ($parsed.Flags.ContainsKey('scope')) { [string]$parsed.Flags['scope'] } else { 'full' }
                    $onlyOpt = if ($parsed.Flags.ContainsKey('only')) { ([string]$parsed.Flags['only']).Trim().ToLowerInvariant() } else { 'all' }
                    if ($onlyOpt -notin @('assets', 'audio', 'all')) {
                        $state.Status = 'error'
                        throw "assets pack --only must be one of <assets|audio|all>, got '$onlyOpt'."
                    }
                    $scopeInfo = Resolve-T3PrepareScope -Scope $scopeOpt
                    $prepareHint = "./pal.ps1 assets prepare --scope $($scopeInfo.Scope)"
                    $info = Get-T3CacheInfo -RepositoryRoot $script:RepoRoot -Scope $scopeInfo.Scope
                    if (-not $info.Configured) {
                        $state.Status = 'error'
                        throw "Cannot pack external assets: PAL_RAW_DATA_DIR is not configured or does not exist. Set PAL_RAW_DATA_DIR and run ``$prepareHint`` first."
                    }
                    if (-not $info.AssetsHit) {
                        $state.Status = 'error'
                        throw "Cannot pack external assets: T3 shared asset cache for scope '$($scopeInfo.Scope)' ($($info.CacheKey)) is not prepared. Run ``$prepareHint`` first."
                    }
                    $rawFileHashes = Get-T3RawArchiveMap -RawDataDir (Get-T3RawDataDirectory)
                    $subdomainPlan = Get-T3SubdomainPlan -ScopeInfo $scopeInfo -RawFileHashes $rawFileHashes
                    $missingSubdomains = [Collections.Generic.List[string]]::new()
                    foreach ($sd in $subdomainPlan) {
                        $isAudioSub = ([string]$sd.Name -ieq 'audio')
                        $needed = ($onlyOpt -eq 'all') -or ($onlyOpt -eq 'audio' -and $isAudioSub) -or ($onlyOpt -eq 'assets' -and -not $isAudioSub)
                        if (-not $needed) { continue }
                        if (-not (Test-T3SubdomainCacheHit -AssetsDir $info.AssetsDir -Subdomain $sd)) {
                            $missingSubdomains.Add([string]$sd.Name)
                        }
                    }
                    if ($missingSubdomains.Count -gt 0) {
                        $state.Status = 'error'
                        throw "Cannot pack external assets: T3 shared cache for scope '$($scopeInfo.Scope)' is missing or stale required subdomain(s): $($missingSubdomains -join ', '). Run ``$prepareHint`` first."
                    }
                    $packArgs = @(
                        '-SourceDir', $info.AssetsDir,
                        '-OutDir', $artifactsDir,
                        '-Only', $onlyOpt,
                        '-PrepareSignature', $info.CacheKey
                    )
                    if ($godotOpt) { $packArgs += @('-GodotPath', $godotOpt) }
                    Invoke-PalLintOnce
                    Invoke-WithPalEngineSerialLock -OwnerLabel 'assets-pack' -RepositoryRoot $script:RepoRoot -ScriptBlock {
                        & pwsh -NoProfile -NonInteractive -File (Join-Path $script:RepoRoot 'scripts/Pack-ExternalAssets.ps1') @packArgs
                        if ($LASTEXITCODE -ne 0) { throw "External asset packing failed with exit code $LASTEXITCODE." }
                    }
                }
                default {
                    $state.Status = 'error'
                    throw "Unknown assets subcommand '$sub'. Expected: prepare, status, inspect, pack, audit."
                }
            }
        }
        'package' {
            switch ($sub) {
                'win64' {
                    $versionOpt = if ($parsed.Flags.ContainsKey('version')) {
                        Assert-SafePackageVersion -Version ([string]$parsed.Flags['version']) -OptionName '--version'
                    } else { '' }
                    $pkgArgs = @('-OutDir', $artifactsDir)
                    if ($versionOpt) { $pkgArgs += @('-Version', $versionOpt) }
                    if ($godotOpt) { $pkgArgs += @('-GodotPath', $godotOpt) }
                    Invoke-PalLintOnce -Configuration Release
                    Invoke-WithPalEngineSerialLock -OwnerLabel 'package-win64' -RepositoryRoot $script:RepoRoot -ScriptBlock {
                        & pwsh -NoProfile -NonInteractive -File (Join-Path $script:RepoRoot 'scripts/Package-Win64.ps1') @pkgArgs
                        if ($LASTEXITCODE -ne 0) { throw "Windows x64 shell packaging failed with exit code $LASTEXITCODE." }
                    }
                }
                default {
                    $state.Status = 'error'
                    throw "Unknown package subcommand '$sub'. Expected: win64."
                }
            }
        }
        default {
            $state.Status = 'error'
            throw "Unknown command '$cmd'. Expected: lint, test, ci, godot, assets, package, report, solve-battle, inspect."
        }
    }
} catch {
    if ($state.Status -eq 'passed') { $state.Status = 'error' }
    $state.ErrorMsg = $_.Exception.Message
    [Console]::Error.WriteLine("pal.ps1 ($commandLabel) failed: $($state.ErrorMsg)")
} finally {
    $sw.Stop()
}

$summaryObj = New-RunSummaryObject -Command $commandLabel -Status $state.Status -ErrorMsg $state.ErrorMsg `
    -DurationSec $sw.Elapsed.TotalSeconds -Total $state.Total -Passed $state.Passed -Failed $state.Failed `
    -Skipped $state.Skipped -Steps $state.Steps.ToArray() -TrxFiles $state.TrxFiles.ToArray() -CoverageFiles $state.CoverageFiles.ToArray() `
    -Coverage $state.Coverage.ToArray() -E2E $state.E2E `
    -ArtifactsDir (ConvertTo-RepoRelativePath -RepositoryRoot $script:RepoRoot -Path $artifactsDir)

$summaryPath = Write-RunSummaryJson -ArtifactsDir $artifactsDir -Summary $summaryObj

if ($cmd -eq 'ci') {
    $sha = Get-CurrentCommitSha -Root $script:RepoRoot
    $ciFailures = [Collections.Generic.List[object]]::new()
    foreach ($relTrx in $state.TrxFiles) {
        $trxFull = Resolve-PathUnderRoot -Root $artifactsDir -Path $relTrx
        foreach ($failItem in @(Read-TrxFailures -TrxPath $trxFull)) {
            $ciFailures.Add($failItem)
        }
    }
    $md = Format-MarkdownReport -Summaries @(([PSCustomObject]$summaryObj)) -CommitSha $sha -Format 'summary' -TrxFailures $ciFailures.ToArray()
    $mdPath = Join-Path $artifactsDir 'summary.md'
    [IO.File]::WriteAllText($mdPath, $md, [Text.UTF8Encoding]::new($false))
    if ($env:GITHUB_STEP_SUMMARY) {
        [IO.File]::AppendAllText($env:GITHUB_STEP_SUMMARY, $md, [Text.UTF8Encoding]::new($false))
    }
}

if ($parsed.Flags.ContainsKey('json') -and -not ($cmd -eq 'assets' -and $sub -in @('inspect', 'audit'))) {
    Write-Output "PAL_SUMMARY_JSON=$summaryPath"
}

if ($state.Status -eq 'passed') { exit 0 }
exit 1
