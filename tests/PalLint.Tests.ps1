# Public CLI tests with fake process boundaries. Never starts a real Godot or dotnet.
[CmdletBinding()]
param(
    [ValidateSet('lint', 'gate', 'solver', 'all')][string]$Case = 'all',
    [Parameter(Mandatory)][string]$EvidenceDirectory
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$evidence = [IO.Path]::GetFullPath($EvidenceDirectory)
if (Test-Path -LiteralPath $evidence) { throw "EvidenceDirectory must be new: $evidence" }
[void][IO.Directory]::CreateDirectory($evidence)
$fakeRoot = Join-Path $evidence 'repo'
$bin = Join-Path $evidence 'bin'
[void][IO.Directory]::CreateDirectory($bin)
foreach ($dir in @('src/Pal.Game', 'tests/Pal.Game.Tests')) {
    [void][IO.Directory]::CreateDirectory((Join-Path $fakeRoot $dir))
    Set-Content -LiteralPath (Join-Path $fakeRoot "$dir/project.godot") -Value '; fake project'
}
Copy-Item -LiteralPath (Join-Path $root 'GodotPal.sln') -Destination (Join-Path $fakeRoot 'GodotPal.sln')
Copy-Item -LiteralPath (Join-Path $root 'tests/affected-map.psd1') -Destination (Join-Path $fakeRoot 'tests/affected-map.psd1')
foreach ($line in Get-Content -LiteralPath (Join-Path $root 'GodotPal.sln')) {
    if ($line -match '^Project\(.*\) = "[^"]+", "([^"]+\.csproj)"') {
        $relative = $Matches[1].Replace('\', '/')
        $dest = Join-Path $fakeRoot $relative
        [void][IO.Directory]::CreateDirectory((Split-Path $dest -Parent))
        Copy-Item -LiteralPath (Join-Path $root $relative) -Destination $dest
    }
}
$fakeGit = @'
if ($args[0] -eq 'diff') { Write-Output ("M`t" + $(if ($env:PAL_LINT_TEST_CHANGED) { $env:PAL_LINT_TEST_CHANGED } else { 'pal.ps1' })) }
elseif ($args[0] -ne 'ls-files') { Write-Output '939ac6c782fe29f1b1ee3d384ac3467dc3ca00c3' }
exit 0
'@
Set-Content -LiteralPath (Join-Path $bin 'git.ps1') -Value $fakeGit
$fakeDotnet = @'
if ($args[0] -eq 'msbuild') {
    # Read-only project metadata is a different process contract from compilation.
    [xml]$project = Get-Content -LiteralPath $args[1] -Raw
    $projectDir = Split-Path $args[1] -Parent
    $refs = @($project.SelectNodes('//ProjectReference') | ForEach-Object {
        @{ Identity = $_.Include; FullPath = [IO.Path]::GetFullPath((Join-Path $projectDir $_.Include)) }
    })
    @{ Items = @{ ProjectReference = $refs; Compile = @() } } | ConvertTo-Json -Depth 5
    exit 0
}
[IO.File]::AppendAllText($env:PAL_LINT_TEST_CALLS, "dotnet " + ($args -join ' ') + "`n")
if ($env:PAL_LINT_TEST_TRX -eq '1' -and $args[0] -eq 'test' -and [int]$env:PAL_LINT_TEST_EXIT -eq 0) {
    $directory = $args[[Array]::IndexOf($args, '--results-directory') + 1]
    $logger = @($args | Where-Object { $_ -like 'trx;LogFileName=*' })[0]
    [void][IO.Directory]::CreateDirectory($directory)
    $xml = '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Results><UnitTestResult testName="SyntheticProcessBoundary" outcome="Passed" duration="00:00:00.001" /></Results><ResultSummary outcome="Completed"><Counters total="1" executed="1" passed="1" failed="0" error="0" timeout="0" aborted="0" /></ResultSummary></TestRun>'
    [IO.File]::WriteAllText((Join-Path $directory $logger.Substring('trx;LogFileName='.Length)), $xml)
}
if ($args[0] -like '*Pal.SolveBattle.dll' -and [int]$env:PAL_LINT_TEST_EXIT -eq 0) {
    $json = '{"conclusion":"found"}'
    if ($args -contains '--out') { [IO.File]::WriteAllText($args[[Array]::IndexOf($args, '--out') + 1], $json) }
    Write-Output $json
}
exit ([int]$env:PAL_LINT_TEST_EXIT)
'@
Set-Content -LiteralPath (Join-Path $bin 'dotnet.ps1') -Value $fakeDotnet
$fakeGodot = @'
[IO.File]::AppendAllText($env:PAL_LINT_TEST_CALLS, "godot " + ($args -join ' ') + "`n")
if ($args -contains '--version') { Write-Output '4.7.2.stable.mono.official.ed1daf0bf' }
exit 0
'@
Set-Content -LiteralPath (Join-Path $bin 'fake-godot.ps1') -Value $fakeGodot
$saved = @{}
foreach ($name in @('PATH', 'PAL_NO_ENV_LOCAL', 'PAL_ARTIFACTS_DIR', 'PAL_LINT_TEST_CALLS', 'PAL_LINT_TEST_EXIT', 'PAL_LINT_TEST_TRX', 'PAL_LINT_TEST_CHANGED', 'RunAnalyzers', 'RunAnalyzersDuringBuild', 'PAL_RAW_DATA_DIR', 'PAL_CACHE_DIR')) {
    $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
}
$hostExe = (Get-Process -Id $PID).Path
$number = 0
function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "ASSERTION FAILED: $Message" }
}
function Invoke-TestPal([string[]]$Arguments, [int]$BuildExit = 0) {
    $script:number++
    $name = "case-$script:number"
    $calls = Join-Path $evidence "$name.calls.log"
    $env:PAL_LINT_TEST_CALLS = $calls
    $env:PAL_LINT_TEST_EXIT = [string]$BuildExit
    $out = Join-Path $evidence "$name.stdout.log"
    $err = Join-Path $evidence "$name.stderr.log"
    $summary = Join-Path $evidence $name
    if ($Arguments[0] -eq 'solve-battle') {
        $beforeSummaries = @(Get-ChildItem -LiteralPath (Join-Path $fakeRoot '.artifacts') -Recurse -Filter 'run-summary.json' -File -ErrorAction SilentlyContinue | ForEach-Object FullName)
        & $hostExe -NoProfile -NonInteractive -File (Join-Path $root 'pal.ps1') solve-battle --repo-root $fakeRoot @($Arguments | Select-Object -Skip 1) 1> $out 2> $err
    } else {
        & $hostExe -NoProfile -NonInteractive -File (Join-Path $root 'pal.ps1') @Arguments --repo-root $fakeRoot --godot-path (Join-Path $bin 'fake-godot.ps1') --out $summary --json 1> $out 2> $err
    }
    $code = $LASTEXITCODE
    $summaryFile = Join-Path $summary 'run-summary.json'
    if ($Arguments[0] -eq 'solve-battle') {
        $createdSummaries = @(Get-ChildItem -LiteralPath (Join-Path $fakeRoot '.artifacts') -Recurse -Filter 'run-summary.json' -File -ErrorAction SilentlyContinue | Where-Object { $_.FullName -notin $beforeSummaries })
        if ($createdSummaries.Count -eq 1) { $summaryFile = $createdSummaries[0].FullName }
    }
    Set-Content -LiteralPath (Join-Path $evidence "$name.exit.txt") -Value $code
    return @{
        Code = $code
        Calls = @(if (Test-Path -LiteralPath $calls) { Get-Content -LiteralPath $calls })
        Error = Get-Content -LiteralPath $err -Raw
        Output = Get-Content -LiteralPath $out -Raw
        Summary = $summaryFile
        Stages = @(if (Test-Path -LiteralPath (Join-Path (Split-Path $summaryFile -Parent) 'stages.jsonl')) {
            Get-Content -LiteralPath (Join-Path (Split-Path $summaryFile -Parent) 'stages.jsonl') | ForEach-Object { $_ | ConvertFrom-Json }
        })
    }
}
try {
    $env:PATH = $bin + [IO.Path]::PathSeparator + $env:PATH
    $env:PAL_NO_ENV_LOCAL = '1'
    $env:PAL_ARTIFACTS_DIR = Join-Path $fakeRoot '.artifacts/process-evidence'
    # Hostile inherited build switches must be overridden by the front door.
    $env:RunAnalyzers = 'false'
    $env:RunAnalyzersDuringBuild = 'false'
    if ($Case -in @('solver', 'all')) {
        $solverFailures = [Collections.Generic.List[string]]::new()
        $missing = Invoke-TestPal @('solve-battle')
        if ($missing.Code -ne 1 -or $missing.Calls.Count -ne 0 -or $missing.Error -notmatch '--input') {
            $solverFailures.Add('solver_missing_input_precedes_all_processes')
        }
        Assert-True (Test-Path -LiteralPath $missing.Summary -PathType Leaf) 'solver argument errors must persist a safe run-summary'
        $missingSummary = Get-Content -Raw -LiteralPath $missing.Summary | ConvertFrom-Json
        Assert-True ($missingSummary.status -eq 'error' -and $missingSummary.command -eq 'solve-battle' -and $missingSummary.errorMsg -match '--input') 'solver argument summary must preserve its safe actionable error'
        $env:PAL_LINT_TEST_TRX = '1'
        $unit = Invoke-TestPal @('test', 'unit')
        $expected = @('Pal.Core.UnitTests', 'Pal.Analyzers.Tests', 'Pal.Extract.UnitTests', 'Pal.BattleSolver.UnitTests')
        $observed = @($unit.Calls | ForEach-Object { if ($_ -match '^dotnet test .*[/\\]([^/\\]+)\.csproj ') { $Matches[1] } })
        if ($unit.Code -ne 0 -or ($observed -join ',') -cne ($expected -join ',')) {
            $solverFailures.Add('default_unit_includes_solver_once')
        }
        $inputPath = Join-Path $evidence '中文 battle setup.json'
        $reportPath = Join-Path $evidence '中文 report.json'
        $solve = Invoke-TestPal @('solve-battle', '--input', $inputPath, '--goal', 'win', '--round-limit', '1', '--out', $reportPath)
        if ($solve.Code -ne 0 -or $solve.Calls.Count -ne 2 -or $solve.Calls[0] -notmatch '^dotnet build .*Pal.SolveBattle.csproj' -or
            $solve.Calls[1] -notmatch '^dotnet .*Pal.SolveBattle.dll' -or $solve.Calls[1] -notlike "*--input $inputPath*" -or
            $solve.Output.Trim() -cne '{"conclusion":"found"}' -or -not (Test-Path -LiteralPath $reportPath)) {
            $solverFailures.Add('solve_battle_builds_and_runs_only_its_cli')
        }
        Assert-True ($solverFailures.Count -eq 0) ($solverFailures -join '; ')
        Assert-True ($solve.Calls[0] -match '(?:^| )--disable-build-servers(?: |$)') 'solve_battle_avoids_persistent_build_servers_at_the_public_process_boundary'
        Assert-True (($solve.Stages.phase -join ',') -ceq 'build-enter,build-returned,solver-enter,solver-returned') 'solve stages distinguish a returned build pipeline from a solver that actually started'
        Assert-True ($solve.Stages[1].nativeExitCode -eq 0 -and $solve.Stages[3].nativeExitCode -eq 0 -and $solve.Stages[3].reportExists) 'successful public solve stages preserve native exits and report existence'
        $lastSolveElapsed = -1.0
        foreach ($stage in $solve.Stages) {
            Assert-True ($stage.elapsedMs -ge $lastSolveElapsed) 'solve stage evidence uses one monotonic elapsed clock'
            Assert-True (($stage.PSObject.Properties.Name | Sort-Object) -join ',' -in @('elapsedMs,phase,reportExists', 'elapsedMs,nativeExitCode,phase,reportExists')) 'solve stage evidence contains only phase, elapsed, exit and report-existence metadata'
            $lastSolveElapsed = $stage.elapsedMs
        }
        Assert-True ((Get-Content -Raw -LiteralPath $solve.Summary | ConvertFrom-Json).status -eq 'passed') 'successful solve persists its summary without polluting JSON stdout'
        foreach ($item in @(
            @{ Args = @('solve-battle', '--input') },
            @{ Args = @('solve-battle', '--input', '--goal', 'win') },
            @{ Args = @('solve-battle', '--input', $inputPath, '--goal', 'bogus') },
            @{ Args = @('solve-battle', '--input', $inputPath, '--node-limit', '0') },
            @{ Args = @('solve-battle', '--input', $inputPath, '--round-limit', '-1') },
            @{ Args = @('solve-battle', '--input', $inputPath, '--beam-width', '999999999999999999999') },
            @{ Args = @('solve-battle', '--input', $inputPath, '--time-limit-ms', '-1') },
            @{ Args = @('solve-battle', '--input', $inputPath, '--input', $inputPath) },
            @{ Args = @('solve-battle', '--input', $inputPath, '--unknown', '1') }
        )) {
            $invalid = Invoke-TestPal $item.Args
            Assert-True ($invalid.Code -eq 1 -and $invalid.Calls.Count -eq 0 -and $invalid.Error -match '--input') 'solver invalid parameters must fail with actionable help before all processes'
            Assert-True ((Get-Content -Raw -LiteralPath $invalid.Summary | ConvertFrom-Json).status -eq 'error') 'every solver preflight failure persists an error summary'
        }
        $buildFailure = Invoke-TestPal -Arguments @('solve-battle', '--input', $inputPath) -BuildExit 72
        Assert-True ($buildFailure.Code -eq 1 -and $buildFailure.Calls.Count -eq 1 -and $buildFailure.Calls[0] -match '^dotnet build ') 'failed solver build must never run an old CLI binary'
        $failedBuildSummary = Get-Content -Raw -LiteralPath $buildFailure.Summary | ConvertFrom-Json
        Assert-True ($failedBuildSummary.status -eq 'failed' -and $failedBuildSummary.nativeExitCode -eq 72) 'failed solver build summary preserves the exact native exit'
        Assert-True (($buildFailure.Stages.phase -join ',') -ceq 'build-enter,build-returned' -and $buildFailure.Stages[1].nativeExitCode -eq 72) 'failed build stages must stop before solver entry and preserve its original native exit'
        foreach ($kind in @('unit', 'integration')) {
            $scoped = Invoke-TestPal @('test', $kind, '--project', 'solver')
            $identity = if ($kind -eq 'unit') { 'Pal.BattleSolver.UnitTests' } else { 'Pal.BattleSolver.IntegrationTests' }
            Assert-True ($scoped.Code -eq 0 -and $scoped.Calls.Count -eq 1 -and $scoped.Calls[0] -match ("^dotnet test .*" + [regex]::Escape($identity) + '\.csproj ')) 'scoped solver routing must run exactly its declared project without engine or lint'
        }
        $env:PAL_LINT_TEST_CHANGED = 'src/Pal.BattleSolver/BattleSolver.cs'
        $affected = Invoke-TestPal @('test', 'affected', '--base', 'HEAD')
        Assert-True ($affected.Code -eq 0 -and $affected.Calls.Count -eq 2 -and
            $affected.Calls[0] -match '^dotnet test .*Pal.BattleSolver.UnitTests.csproj ' -and
            $affected.Calls[1] -match '^dotnet test .*Pal.BattleSolver.IntegrationTests.csproj ') 'affected solver change must execute both exact consumers'
        Remove-Item Env:PAL_LINT_TEST_CHANGED
        $full = Invoke-TestPal @('test', 'full')
        $fullProjects = @($full.Calls | ForEach-Object { if ($_ -match '^dotnet test .*[/\\]([^/\\]+)\.csproj ') { $Matches[1] } })
        $expectedFull = @('Pal.Core.UnitTests', 'Pal.Analyzers.Tests', 'Pal.Extract.UnitTests', 'Pal.BattleSolver.UnitTests',
            'Pal.Extract.IntegrationTests', 'Pal.BattleSolver.IntegrationTests', 'Pal.Prepare.Tests', 'Pal.Game.Tests')
        Assert-True ($full.Code -eq 0 -and $fullProjects.Count -eq 8 -and
            ((@($fullProjects | Sort-Object) -join ',') -ceq (@($expectedFull | Sort-Object) -join ','))) 'full routing must execute the exact eight test projects including both solver consumers'
        Assert-True ((Get-Content -Raw -LiteralPath $full.Summary | ConvertFrom-Json).counts.total -eq 8) 'synthetic full TRX results must be counted rather than bypassed'
        Remove-Item Env:PAL_LINT_TEST_TRX
        Write-Output 'PASS solver_missing_input_precedes_all_processes; default_unit_includes_solver_once; solve_battle_builds_and_runs_only_its_cli; scoped/affected/full exact routes and failure-before-old-binary'
    }
    if ($Case -in @('lint', 'all')) {
        $result = Invoke-TestPal @('lint')
        Assert-True ($result.Code -eq 0) 'lint must succeed with a passing compiler'
        Assert-True (@($result.Calls).Count -eq 1) 'lint must run one compilation and no Godot'
        Assert-True ($result.Calls[0] -match 'dotnet build .*Pal.Game.Tests.csproj' -and $result.Calls[0] -match 'Rebuild') 'lint must rebuild Game.Tests and its Game reference'
        Assert-True ($result.Calls[0] -match 'RunAnalyzers=true' -and $result.Calls[0] -match 'RunAnalyzersDuringBuild=true' -and $result.Calls[0] -match 'BuildProjectReferences=true') 'lint must force analyzers and covered project references'
        Assert-True ((Get-Content -LiteralPath $result.Summary -Raw | ConvertFrom-Json).status -eq 'passed') 'lint must publish a passing summary'
        Write-Output 'PASS lint_compiles_covered_projects_without_engine'
    }
    if ($Case -in @('gate', 'all')) {
        Remove-Item Env:PAL_RAW_DATA_DIR -ErrorAction SilentlyContinue
        $preflightCases = @(
            @{ Args = @('assets', 'pack'); Error = 'PAL_RAW_DATA_DIR.*prepare --scope full' },
            @{ Args = @('assets', 'pack', '--scope', 'bogus'); Error = 'Unsupported T3 assets scope' },
            @{ Args = @('assets', 'prepare'); Error = 'PAL_RAW_DATA_DIR' },
            @{ Args = @('test', 'e2e', '--gpu', '--scope', 'bogus'); Error = 'Unsupported T3 assets scope' }
        )
        $preflightFailures = [Collections.Generic.List[string]]::new()
        foreach ($item in $preflightCases) {
            $result = Invoke-TestPal -Arguments $item.Args -BuildExit 72
            if ($result.Code -ne 1 -or $result.Error -notmatch $item.Error -or $result.Calls.Count -ne 0) {
                $preflightFailures.Add(($item.Args -join ' ') + ': read-only preflight must precede lint')
            }
        }
        Assert-True ($preflightFailures.Count -eq 0) ($preflightFailures -join '; ')
        Write-Output 'PASS readonly_parameter_and_cache_errors_precede_lint'

        # Entirely synthetic metadata: no resource preparation, imports or real assets.
        Import-Module (Join-Path $root 'scripts/pal/T3Assets.psm1') -Force
        $env:PAL_RAW_DATA_DIR = Join-Path $evidence 'synthetic-raw'
        $env:PAL_CACHE_DIR = Join-Path $evidence 'synthetic-cache'
        [void][IO.Directory]::CreateDirectory($env:PAL_RAW_DATA_DIR)
        foreach ($name in @('sss.mkf', 'data.mkf', 'map.mkf', 'gop.mkf', 'mgo.mkf', 'pat.mkf', 'rgm.mkf', 'm_chs.slf', 'm_eng.slf', 'mus.mkf', 'sounds.mkf')) {
            Set-Content -LiteralPath (Join-Path $env:PAL_RAW_DATA_DIR $name) -Value 'synthetic metadata only'
        }
        $info = Get-T3CacheInfo -RepositoryRoot $fakeRoot -Scope full
        [void][IO.Directory]::CreateDirectory($info.AssetsDir)
        Set-Content -LiteralPath (Join-Path $info.AssetsDir 'cache-manifest.json') -Value '{}'
        $rawHashes = Get-T3RawArchiveMap -RawDataDir $env:PAL_RAW_DATA_DIR
        foreach ($sub in @(Get-T3SubdomainPlan -ScopeInfo (Resolve-T3PrepareScope -Scope full) -RawFileHashes $rawHashes)) {
            if ($sub.MarkerRelPath) {
                $marker = Join-Path $info.AssetsDir $sub.MarkerRelPath
                [void][IO.Directory]::CreateDirectory((Split-Path $marker -Parent))
                Set-Content -LiteralPath $marker -Value 'synthetic metadata only'
            }
            Write-T3SubdomainStamp -AssetsDir $info.AssetsDir -Subdomain $sub
        }
        $routes = @(
            @{ Args = @('godot', 'import') },
            @{ Args = @('test', 'game', '--no-build') },
            @{ Args = @('test', 'integration', '--project', 'prepare') },
            @{ Args = @('test', 'e2e', '--gpu', '--no-build') },
            @{ Args = @('ci', 'prepare') },
            @{ Args = @('ci', 'game') },
            @{ Args = @('test', 'full') },
            @{ Args = @('test', 'affected', '--all', '--base', 'HEAD') },
            @{ Args = @('assets', 'prepare') },
            @{ Args = @('assets', 'prepare', '--kind', 'dialogue', '--input', $fakeRoot, '--output', (Join-Path $fakeRoot 'prepared')) },
            @{ Args = @('assets', 'pack') },
            @{ Args = @('package', 'win64') }
        )
        $failures = [Collections.Generic.List[string]]::new()
        foreach ($route in $routes) {
            $result = Invoke-TestPal -Arguments $route.Args -BuildExit 72
            $label = $route.Args -join ' '
            if ($result.Code -ne 1 -or $result.Error -notmatch 'lint failed' -or @($result.Calls).Count -ne 1 -or $result.Calls[0] -notmatch '^dotnet build ') {
                $failures.Add("$label must fail lint before invoking Godot or other work")
            }
            if ($label -eq 'package win64' -and ($result.Calls.Count -eq 0 -or $result.Calls[0] -notmatch '--configuration Release')) {
                $failures.Add('package win64 must lint the Release build configuration')
            }
        }
        Assert-True ($failures.Count -eq 0) ($failures -join '; ')
        Write-Output 'PASS resource_routes_fail_lint_before_engine_including_no_build'
        $import = Invoke-TestPal @('godot', 'import')
        Assert-True ($import.Code -eq 0) 'passing lint must permit fake import'
        Assert-True ($import.Calls[0] -match '^dotnet build ') 'lint must precede first engine call'
        Assert-True (@($import.Calls | Where-Object { $_ -match '^dotnet build ' }).Count -eq 1) 'two imports in one invocation must lint once'
        Assert-True (@($import.Calls | Where-Object { $_ -match '^godot .*--import' }).Count -eq 2) 'both covered projects must import after lint'
        $preview = Invoke-TestPal @('test', 'affected', '--all', '--explain', '--base', 'HEAD')
        Assert-True ($preview.Code -eq 0 -and $preview.Calls.Count -eq 0) 'explain must not compile or start Godot'
        $help = Invoke-TestPal @('--help')
        Assert-True ($help.Code -eq 0 -and $help.Calls.Count -eq 0) 'help must not compile or start Godot'
        $unit = Invoke-TestPal -Arguments @('test', 'unit', '--project', 'extract') -BuildExit 72
        Assert-True ($unit.Calls.Count -eq 1 -and $unit.Calls[0] -match '^dotnet test ') 'pure Unit must not run resource lint'
        Write-Output 'PASS one_lint_per_command_and_no_lint_for_help_explain_or_unit'
    }
} finally {
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
}
