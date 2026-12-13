# Cross-platform offline regression tests for ./pal.ps1, T0 affected selection, report, and script hygiene.
[CmdletBinding()]
param([string]$EvidenceDirectory)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$palEntry = Join-Path $repoRoot 'pal.ps1'
$hostPath = (Get-Process -Id $PID).Path
$utf8 = [Text.UTF8Encoding]::new($false)

Import-Module (Join-Path $repoRoot 'scripts/pal/AffectedSelection.psm1') -Force
Import-Module (Join-Path $repoRoot 'scripts/pal/TestReport.psm1') -Force

$workDir = if ($EvidenceDirectory) {
    [IO.Path]::GetFullPath($EvidenceDirectory)
} else {
    Join-Path ([IO.Path]::GetTempPath()) ('pal-front-door-test-' + [guid]::NewGuid().ToString('N'))
}
if (Test-Path -LiteralPath $workDir) { throw "EvidenceDirectory must be new: $workDir" }
[void][IO.Directory]::CreateDirectory($workDir)

$passedCount = 0
function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw "ASSERTION FAILED: $Message" }
}
function Normalize-Diag([string]$Text) {
    if ($null -eq $Text) { return '' }
    return ($Text -replace '\s+', ' ')
}
function Assert-Equal($Expected, $Actual, [string]$Message) {
    if ($Expected -cne $Actual) { throw "ASSERTION FAILED: $Message (expected '$Expected', got '$Actual')" }
}
function Assert-SetEqual([string[]]$Expected, [string[]]$Actual, [string]$Message) {
    $e = (@($Expected | Sort-Object -Unique) -join ',')
    $a = (@($Actual | Sort-Object -Unique) -join ',')
    if ($e -ine $a) { throw "ASSERTION FAILED: $Message (expected [$e], got [$a])" }
}
function Pass([string]$Name) {
    $script:passedCount++
    Write-Host "PASS $Name"
}

function Invoke-PowerShellScript {
    param(
        [Parameter(Mandatory)][string]$ScriptPath,
        [string[]]$Arguments = @()
    )
    $outFile = Join-Path $workDir ("cmd-$script:passedCount-" + [guid]::NewGuid().ToString('N') + '.out')
    $errFile = Join-Path $workDir ("cmd-$script:passedCount-" + [guid]::NewGuid().ToString('N') + '.err')
    & $hostPath -NoProfile -NonInteractive -File $ScriptPath @Arguments 1> $outFile 2> $errFile
    $code = $LASTEXITCODE
    return @{
        ExitCode = $code
        StdOut   = [IO.File]::ReadAllText($outFile, $utf8)
        StdErr   = [IO.File]::ReadAllText($errFile, $utf8)
    }
}

function Invoke-Pal {
    param([string[]]$Arguments)
    $prevNoEnv = $env:PAL_NO_ENV_LOCAL
    try {
        $env:PAL_NO_ENV_LOCAL = '1'
        return Invoke-PowerShellScript -ScriptPath $palEntry -Arguments $Arguments
    } finally {
        if ($null -eq $prevNoEnv) { Remove-Item Env:PAL_NO_ENV_LOCAL -ErrorAction SilentlyContinue }
        else { $env:PAL_NO_ENV_LOCAL = $prevNoEnv }
    }
}

$completed = $false
try {
    # 1. Help & CLI routing
    $helpRes = Invoke-Pal @('--help')
    Assert-Equal 0 $helpRes.ExitCode 'pal --help should exit 0'
    Assert-True ($helpRes.StdOut -match 'test affected' -and $helpRes.StdOut -match 'ci\s+dotnet' -and $helpRes.StdOut -match 'godot install' -and $helpRes.StdOut -match 'assets prepare' -and $helpRes.StdOut -match 'report' -and $helpRes.StdOut -match 'solve-battle') 'help output must include the public solve-battle command'
    Pass 'help lists the public commands including solve-battle'

    # 2. Unknown command -> exit 1 + run-summary.json with status=error and errorMsg
    $badOut = Join-Path $workDir 'bad-cmd-out'
    $badRes = Invoke-Pal @('bogus', '--out', $badOut, '--json')
    Assert-Equal 1 $badRes.ExitCode 'unknown command must exit 1'
    Assert-True ($badRes.StdErr -match "Unknown command 'bogus'") 'stderr must contain clear errorMsg'
    $badSumPath = Join-Path $badOut 'run-summary.json'
    Assert-True (Test-Path -LiteralPath $badSumPath -PathType Leaf) 'run-summary.json must be written on error'
    $badSum = [IO.File]::ReadAllText($badSumPath, $utf8) | ConvertFrom-Json
    Assert-Equal 'error' $badSum.status 'bad command status must be error'
    Assert-True ([string]$badSum.errorMsg -match "Unknown command 'bogus'") 'run-summary.json must persist errorMsg'
    Assert-True ($badRes.StdOut -match 'PAL_SUMMARY_JSON=') '--json must emit PAL_SUMMARY_JSON'
    Pass 'unknown command returns exit 1 with errorMsg in stderr and run-summary.json'

    # 3. test e2e without --gpu -> exit 1 with clear --gpu requirement
    $e2eOut = Join-Path $workDir 'e2e-out'
    $e2eRes = Invoke-Pal @('test', 'e2e', '--out', $e2eOut)
    Assert-Equal 1 $e2eRes.ExitCode 'test e2e without --gpu must exit 1'
    $e2eSum = [IO.File]::ReadAllText((Join-Path $e2eOut 'run-summary.json'), $utf8) | ConvertFrom-Json
    Assert-Equal 'error' $e2eSum.status 'test e2e without --gpu status must be error'
    Assert-True ([string]$e2eSum.errorMsg -match '--gpu') 'test e2e without --gpu errorMsg must mention --gpu'
    Pass 'test e2e without --gpu fails cleanly with exit 1'

    # 4. Unit tests for T0 Resolve-AffectedSelection against real repository graph & map
    $selNone = Resolve-AffectedSelection -RepositoryRoot $repoRoot -ChangedFiles @()
    Assert-Equal 'no-op' $selNone.Mode 'empty change set -> no-op'
    Assert-SetEqual @() $selNone.Targets 'empty change set -> no targets'
    Pass 'affected selection: empty changes -> no-op'

    $selDocs = Resolve-AffectedSelection -RepositoryRoot $repoRoot -ChangedFiles @('docs/README.md', 'README.md', 'AGENTS.md')
    Assert-Equal 'no-op' $selDocs.Mode 'pure docs -> no-op'
    Assert-SetEqual @() $selDocs.Targets 'pure docs -> no targets'
    Pass 'affected selection: pure docs -> no-op'

    $selCore = Resolve-AffectedSelection -RepositoryRoot $repoRoot -ChangedFiles @('src/Pal.Core/Battle/BattleEngine.cs')
    Assert-Equal 'targeted' $selCore.Mode 'Pal.Core only -> targeted'
    Assert-SetEqual @('core-unit', 'extract-unit', 'extract-integration', 'solver-unit', 'solver-integration', 'prepare', 'game:Smoke') $selCore.Targets 'Pal.Core only -> Core/Extract/Solver/Prepare + game:Smoke'
    Pass 'affected selection: Pal.Core includes Solver reverse dependencies'

    foreach ($case in @(
        @{ Path = 'src/Pal.BattleSolver/BattleSolver.cs'; Targets = @('solver-unit', 'solver-integration', 'prepare', 'game:*') },
        @{ Path = 'tools/Pal.SolveBattle/Program.cs'; Targets = @('solver-integration') },
        @{ Path = 'tests/Fixtures/SolverBattleFixture.cs'; Targets = @('solver-unit', 'solver-integration') },
        @{ Path = 'tests/Pal.BattleSolver.UnitTests/BattleSolverTests.cs'; Targets = @('solver-unit') },
        @{ Path = 'tests/Pal.BattleSolver.IntegrationTests/SolverCliTests.cs'; Targets = @('solver-integration') }
    )) {
        $selection = Resolve-AffectedSelection -RepositoryRoot $repoRoot -ChangedFiles @($case.Path)
        Assert-Equal 'targeted' $selection.Mode "$($case.Path) must be targeted"
        Assert-SetEqual $case.Targets $selection.Targets "$($case.Path) exact consumers"
    }
    Pass 'affected selection: Solver library, CLI, tests and shared fixture select their exact consumers'

    $selExtract = Resolve-AffectedSelection -RepositoryRoot $repoRoot -ChangedFiles @('tools/Pal.Extract/Program.cs')
    Assert-Equal 'targeted' $selExtract.Mode 'Pal.Extract -> targeted'
    Assert-SetEqual @('extract-unit', 'extract-integration', 'prepare') $selExtract.Targets 'Pal.Extract -> extract-unit, extract-integration, prepare'
    Pass 'affected selection: Pal.Extract -> extract-unit, extract-integration, prepare'

    $selLinked = Resolve-AffectedSelection -RepositoryRoot $repoRoot -ChangedFiles @('tests/Fixtures/BattleContextTestFixture.cs')
    Assert-Equal 'targeted' $selLinked.Mode 'BattleContextTestFixture -> targeted'
    Assert-SetEqual @('core-unit', 'prepare', 'game:*') $selLinked.Targets 'BattleContextTestFixture -> core-unit, prepare, game:*'
    Pass 'affected selection: linked BattleContextTestFixture -> core-unit, prepare, game:*'

    $selProfiles = Resolve-AffectedSelection -RepositoryRoot $repoRoot -ChangedFiles @('src/Pal.Game/Scripts/Profiles/PalExplorationProfile.cs')
    Assert-Equal 'targeted' $selProfiles.Mode 'Game Profiles -> targeted'
    Assert-SetEqual @('game:*', 'prepare') $selProfiles.Targets 'Game Profiles (also under src/Pal.Game/**) -> game:*, prepare'
    Pass 'affected selection: Game Profiles -> game:*, prepare'

    $selMenuTest = Resolve-AffectedSelection -RepositoryRoot $repoRoot -ChangedFiles @('tests/Pal.Game.Tests/Tests/MenuSceneTests.cs')
    Assert-Equal 'targeted' $selMenuTest.Mode 'single Game test file -> targeted'
    Assert-SetEqual @('game:Menu') $selMenuTest.Targets 'MenuSceneTests.cs -> game:Menu'
    $selMultiCat = Resolve-AffectedSelection -RepositoryRoot $repoRoot -ChangedFiles @('tests/Pal.Game.Tests/Tests/ExplorationSceneTests.cs')
    Assert-Equal 'targeted' $selMultiCat.Mode 'multi-category Game test file -> targeted'
    Assert-SetEqual @('game:Exploration', 'game:Smoke') $selMultiCat.Targets 'comma-separated [TestCategory] must preserve all categories'
    Pass 'affected selection: single Game test file narrows to all its TestCategories'

    foreach ($fullPath in @('GodotPal.sln', 'src/Pal.Core/Pal.Core.csproj', 'tests/unit.runsettings', 'src/Pal.Game/project.godot', 'pal.ps1', 'tests/affected-map.psd1', '.github/workflows/ci.yml', '.gitignore')) {
        $selFull = Resolve-AffectedSelection -RepositoryRoot $repoRoot -ChangedFiles @($fullPath)
        Assert-Equal 'full' $selFull.Mode "infra path '$fullPath' must trigger full fallback"
        Assert-Equal $fullPath $selFull.FileDecisions[0].file "dotfile/infra path '$fullPath' must not lose leading dot"
    }
    Pass 'affected selection: build/infra/front-door paths trigger full fallback'

    $selUnknown = Resolve-AffectedSelection -RepositoryRoot $repoRoot -ChangedFiles @('unmapped/random.txt')
    Assert-Equal 'full' $selUnknown.Mode 'unmatched path must safely fallback to full'
    $fullTargets = @('core-unit', 'extract-unit', 'extract-integration', 'solver-unit', 'solver-integration', 'prepare', 'game:*')
    Assert-SetEqual $fullTargets $selUnknown.Targets 'safe full fallback declares Solver targets'
    Assert-SetEqual @('unmapped/random.txt') $selUnknown.UnmatchedFiles 'unmatched path must be reported'
    Pass 'affected selection: unknown path safely falls back to full'

    $selForceAll = Resolve-AffectedSelection -RepositoryRoot $repoRoot -ChangedFiles @('docs/README.md') -ForceAll
    Assert-Equal 'full' $selForceAll.Mode '--all must override pure docs to full'
    Assert-SetEqual $fullTargets $selForceAll.Targets 'explicit full declares Solver targets'
    Pass 'affected selection: --all forces full'

    # 5. End-to-end git repo test for `./pal.ps1 test affected` (pure docs no-op + rename/delete)
    $fakeRepo = Join-Path $workDir 'fake-git-repo'
    [void][IO.Directory]::CreateDirectory($fakeRepo)
    [void][IO.Directory]::CreateDirectory((Join-Path $fakeRepo 'docs'))
    [void][IO.Directory]::CreateDirectory((Join-Path $fakeRepo 'src/Pal.Core'))
    [void][IO.Directory]::CreateDirectory((Join-Path $fakeRepo 'tests'))
    Copy-Item -LiteralPath (Join-Path $repoRoot 'GodotPal.sln') -Destination (Join-Path $fakeRepo 'GodotPal.sln')
    Copy-Item -LiteralPath (Join-Path $repoRoot 'tests/affected-map.psd1') -Destination (Join-Path $fakeRepo 'tests/affected-map.psd1')
    foreach ($projRel in (Get-SolutionProjects -RepositoryRoot $repoRoot)) {
        $destProj = Join-Path $fakeRepo $projRel
        [void][IO.Directory]::CreateDirectory((Split-Path $destProj -Parent))
        Copy-Item -LiteralPath (Join-Path $repoRoot $projRel) -Destination $destProj
    }
    [IO.File]::WriteAllText((Join-Path $fakeRepo 'docs/note.md'), "# note`n", $utf8)
    [IO.File]::WriteAllText((Join-Path $fakeRepo 'src/Pal.Core/Old.cs'), "class Old {}`n", $utf8)

    Push-Location $fakeRepo
    try {
        & git init -b main | Out-Null
        & git config user.email 'test@example.com'
        & git config user.name 'Test'
        & git add -A | Out-Null
        & git commit -m 'base' | Out-Null

        # Pure docs change -> exit 0 no-op
        [IO.File]::WriteAllText((Join-Path $fakeRepo 'docs/note.md'), "# updated note`n", $utf8)
        $noopOut = Join-Path $workDir 'noop-out'
        $noopRes = Invoke-Pal @('test', 'affected', '--repo-root', $fakeRepo, '--base', 'main', '--out', $noopOut)
        Assert-Equal 0 $noopRes.ExitCode 'pure docs test affected must exit 0'
        Assert-True ($noopRes.StdOut -match 'NO-OP') 'pure docs test affected must print NO-OP'
        $noopSum = [IO.File]::ReadAllText((Join-Path $noopOut 'run-summary.json'), $utf8) | ConvertFrom-Json
        Assert-Equal 'passed' $noopSum.status 'pure docs run-summary status must be passed'
        Assert-Equal 0 ([int]$noopSum.counts.total) 'pure docs counts.total must be 0'
        Pass 'end-to-end pal.ps1 test affected: pure docs returns exit 0 no-op'

        # Rename Pal.Core file -> --explain shows Pal.Core targets
        & git mv src/Pal.Core/Old.cs src/Pal.Core/New.cs | Out-Null
        $expOut = Join-Path $workDir 'explain-out'
        $expRes = Invoke-Pal @('test', 'affected', '--explain', '--repo-root', $fakeRepo, '--base', 'main', '--out', $expOut)
        Assert-Equal 0 $expRes.ExitCode 'test affected --explain must exit 0'
        Assert-True ($expRes.StdOut -match 'game:Smoke' -and $expRes.StdOut -match 'core-unit') '--explain must list core-unit and game:Smoke'
        Pass 'end-to-end pal.ps1 test affected --explain handles renamed Pal.Core file'
    } finally {
        Pop-Location
    }

    # 6. TRX -> JUnit + Cobertura + report subcommand
    $repDir = Join-Path $workDir 'rep-source'
    [void][IO.Directory]::CreateDirectory($repDir)
    $trxSample = Join-Path $repDir 'sample.trx'
    [IO.File]::WriteAllText($trxSample, @'
<?xml version="1.0" encoding="utf-8"?>
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <Results>
    <UnitTestResult testName="PassCase" outcome="Passed" duration="00:00:00.1230000" />
    <UnitTestResult testName="FailCase" outcome="Failed" duration="00:00:00.0500000">
      <Output><ErrorInfo><Message>Expected 1 got 2</Message></ErrorInfo></Output>
    </UnitTestResult>
  </Results>
  <ResultSummary outcome="Failed">
    <Counters total="2" executed="2" passed="1" failed="1" error="0" timeout="0" aborted="0" />
  </ResultSummary>
</TestRun>
'@, $utf8)
    $trxCounts = Read-TrxSummary -TrxPath $trxSample
    Assert-Equal 2 $trxCounts.total 'TRX total'
    Assert-Equal 1 $trxCounts.passed 'TRX passed'
    Assert-Equal 1 $trxCounts.failed 'TRX failed'
    $junitOut = Join-Path $repDir 'sample.junit.xml'
    Convert-TrxToJunit -TrxPath $trxSample -JunitPath $junitOut
    Assert-True (Test-Path -LiteralPath $junitOut -PathType Leaf) 'JUnit XML must be created'
    [xml]$junitXml = [IO.File]::ReadAllText($junitOut, $utf8)
    Assert-Equal '2' $junitXml.testsuites.testsuite.tests 'JUnit tests attribute'
    Assert-Equal '1' $junitXml.testsuites.testsuite.failures 'JUnit failures attribute'

    $covSample = Join-Path $repDir 'coverage.cobertura.xml'
    [IO.File]::WriteAllText($covSample, @'
<?xml version="1.0" encoding="utf-8"?>
<coverage line-rate="0.842" branch-rate="0.765">
  <packages>
    <package name="Pal.Core" line-rate="0.842" branch-rate="0.765" />
  </packages>
</coverage>
'@, $utf8)
    $covEntries = @(Read-CoberturaCoverage -CoveragePath $covSample)
    Assert-Equal 1 $covEntries.Count 'coverage package count'
    Assert-Equal 'Pal.Core' $covEntries[0].package 'coverage package name'
    Assert-Equal 84.2 $covEntries[0].lineRate 'coverage lineRate'

    $repSum = [ordered]@{
        command = 'ci dotnet'
        status = 'failed'
        errorMsg = "Test step 'sample' failed with exit code 1."
        durationSec = 12.5
        counts = [ordered]@{ total = 2; passed = 1; failed = 1; skipped = 0 }
        steps = @(
            [ordered]@{ name = 'Pal.Game.Tests.ProfilesPrepare'; total = 775; passed = 775; failed = 0; skipped = 0; durationSec = 91.2 }
            [ordered]@{ name = 'Pal.Game.Tests.Runtime'; total = 321; passed = 320; failed = 1; skipped = 0; durationSec = 240.4 }
        )
        trxFiles = @('sample.trx')
        coverageFiles = @('coverage/Pal.Core.UnitTests/coverage.cobertura.xml')
        coverage = @($covEntries) + @([ordered]@{ package = 'Pal.Core'; lineRate = 15.1; branchRate = 15.4 })
        artifactsDir = '.artifacts/pal/sample'
    }
    [void](Write-RunSummaryJson -ArtifactsDir $repDir -Summary $repSum)
    $mdOut = Join-Path $workDir 'pr-comment.md'
    $repRes = Invoke-Pal @('report', '--from', $repDir, '--out', $mdOut)
    Assert-Equal 0 $repRes.ExitCode 'pal.ps1 report must exit 0'
    $mdText = [IO.File]::ReadAllText($mdOut, $utf8)
    Assert-True ($mdText -match 'ci dotnet' -and $mdText -match 'Pal\.Game\.Tests\.ProfilesPrepare' -and $mdText -match '775' -and $mdText -match 'Pal\.Game\.Tests\.Runtime' -and $mdText -match '84\.2%' -and $mdText -notmatch '15\.1%' -and $mdText -match 'FailCase' -and $mdText -match 'Expected 1 got 2' -and $mdText -match 'T3') 'report markdown must include per-step breakdown, TRX failure details, highest package coverage, command, and T3 placeholder'
    Pass 'TRX/JUnit/Cobertura parsing and pal.ps1 report generation'

    # 7. Script hygiene: Get-Godot.ps1 Linux support & Prepare-DialoguePackage.ps1 cleanup
    $getGodotText = [IO.File]::ReadAllText((Join-Path $repoRoot 'scripts/Get-Godot.ps1'), $utf8)
    Assert-True ($getGodotText -match 'Godot_v4\.7\.2-stable_mono_linux_x86_64\.zip') 'Get-Godot.ps1 must support official Linux zip'
    Assert-True ($getGodotText -match '1855960b27ee3ef5e66e5e228cced69d55637b24334a7411162687dcd077d8f9f645348cdb8eae984bec8135d49ed855a1e3a16476786b8bce60774fd8402d13') 'Get-Godot.ps1 must pin official Linux SHA512'
    Assert-True ($getGodotText -match 'chmod \+x') 'Get-Godot.ps1 must chmod +x on Linux'
    Pass 'Get-Godot.ps1 cross-platform Linux contract verified'

    $prepDlgText = [IO.File]::ReadAllText((Join-Path $repoRoot 'scripts/Prepare-DialoguePackage.ps1'), $utf8)
    Assert-True ($prepDlgText -notmatch 'xiaofan') 'Prepare-DialoguePackage.ps1 must not contain personal paths'
    Assert-True ($prepDlgText -notmatch 'Get-TestProcesses\.ps1') 'Prepare-DialoguePackage.ps1 must not depend on Get-TestProcesses.ps1'
    Assert-True ($prepDlgText -match 'Resolve-ReadyGodotBinary') 'Prepare-DialoguePackage.ps1 must call shared PID/Name-only Godot preflight guard'
    Pass 'Prepare-DialoguePackage.ps1 personal path and legacy process-script coupling removed'

    # 8. report error path writes run-summary.json with errorMsg
    $repErrRes = Invoke-Pal @('report', '--repo-root', $workDir, '--json')
    Assert-Equal 1 $repErrRes.ExitCode 'report without --from must exit 1'
    Assert-True ($repErrRes.StdOut -match 'PAL_SUMMARY_JSON=(.+)') 'report error with --json must emit summary path'
    $repErrSumPath = $Matches[1].Trim()
    Assert-True (Test-Path -LiteralPath $repErrSumPath -PathType Leaf) 'report error must write run-summary.json'
    $repErrSum = [IO.File]::ReadAllText($repErrSumPath, $utf8) | ConvertFrom-Json
    Assert-Equal 'error' $repErrSum.status 'report error summary status must be error'
    Assert-True ([string]$repErrSum.errorMsg -match '--from') 'report error summary must contain errorMsg'
    Pass 'report error persists errorMsg to run-summary.json'

    # 9. assets status, missing PAL_RAW_DATA_DIR, battle-context flag validation, and T3 report rendering
    $prevRaw = $env:PAL_RAW_DATA_DIR
    try {
        Remove-Item Env:PAL_RAW_DATA_DIR -ErrorAction SilentlyContinue
        $assetsOut = Join-Path $workDir 'assets-status-out'
        $assetsRes = Invoke-Pal @('assets', 'status', '--out', $assetsOut)
        Assert-Equal 0 $assetsRes.ExitCode 'assets status must exit 0'
        $missingRawOut = Join-Path $workDir 'assets-missing-raw-out'
        $missingRawRes = Invoke-Pal @('assets', 'prepare', '--out', $missingRawOut)
        Assert-Equal 1 $missingRawRes.ExitCode 'assets prepare without PAL_RAW_DATA_DIR must exit 1'
        Assert-True ($missingRawRes.StdErr -match 'PAL_RAW_DATA_DIR') 'missing PAL_RAW_DATA_DIR error must name PAL_RAW_DATA_DIR'
    } finally {
        if ($null -ne $prevRaw) { $env:PAL_RAW_DATA_DIR = $prevRaw }
    }
    $bcOut = Join-Path $workDir 'assets-bc-out'
    $bcRes = Invoke-Pal @('assets', 'prepare', '--kind', 'battle-context', '--input', 'a', '--output', 'b', '--out', $bcOut)
    Assert-Equal 1 $bcRes.ExitCode 'battle-context without --static-resources/--static-profile must exit 1'
    Assert-True ($bcRes.StdErr -match '--static-resources' -and $bcRes.StdErr -match '--static-profile') 'battle-context error must name required static flags'

    # Verify cutscenes kind and fire-effects --mode signature forwarding
    Assert-True ($helpRes.StdOut -match 'cutscenes' -and $helpRes.StdOut -match '--mode') 'help output must document cutscenes kind and --mode option'
    $cutOut = Join-Path $workDir 'assets-cutscenes-out'
    $cutRes = Invoke-Pal @('assets', 'prepare', '--kind', 'cutscenes', '--out', $cutOut)
    Assert-Equal 1 $cutRes.ExitCode 'cutscenes without --input/--output must exit 1'
    Assert-True ($cutRes.StdErr -match '--input' -and $cutRes.StdErr -match '--output') 'cutscenes error must name required --input/--output flags (proving kind is accepted)'
    $badModeOut = Join-Path $workDir 'assets-bad-mode-out'
    $badModeRes = Invoke-Pal @('assets', 'prepare', '--kind', 'fire-effects', '--input', 'a', '--output', 'b', '--mode', 'bogus', '--out', $badModeOut)
    Assert-Equal 1 $badModeRes.ExitCode 'fire-effects with invalid --mode must exit 1'
    Assert-True ($badModeRes.StdErr -match 'fire\|effect\|summon\|abc\|f') 'invalid --mode error must list allowed values'
    $wrongKindModeOut = Join-Path $workDir 'assets-wrong-kind-mode-out'
    $wrongKindModeRes = Invoke-Pal @('assets', 'prepare', '--kind', 'cutscenes', '--input', 'a', '--output', 'b', '--mode', 'fire', '--out', $wrongKindModeOut)
    Assert-Equal 1 $wrongKindModeRes.ExitCode '--mode on non-fire-effects kind must exit 1'
    Assert-True ($wrongKindModeRes.StdErr -match 'fire-effects') 'misplaced --mode error must name fire-effects'

    $t3Dir = Join-Path $workDir 't3-rep-source'
    [void][IO.Directory]::CreateDirectory($t3Dir)
    # Verify prepare:v4 / prepare:v4-full cache key isolation, audio scope, raw archive hashing (mus/sounds/rng), and --scope validation
    Import-Module (Join-Path $repoRoot 'scripts/pal/T3Assets.psm1') -Force
    $defScope = Resolve-T3PrepareScope -Scope 'default'
    Assert-Equal 'v4' $defScope.VersionTag 'default T3 prepare scope must use v4'
    Assert-Equal 'v4-r2' $defScope.CacheDirSuffix 'default T3 prepare scope must salt cache dir to v4-r2 for lossless native role metadata'
    Assert-Equal $true $defScope.IncludeLegacySlices 'default T3 prepare scope must retain legacy Scene4 and authored story slices'
    Assert-Equal $false $defScope.IncludeFullCampaignDomains 'default T3 prepare scope must skip heavy full-campaign-only domains'
    Assert-Equal '1,2,3,4,5,6' $defScope.ScenesArg 'default T3 prepare scope must select default E2E scenes 1..6'
    Assert-True (-not [string]::IsNullOrWhiteSpace($defScope.BgmIdsArg) -and $defScope.BgmIdsArg -ne 'all') 'default T3 prepare scope must select T3-hit BGM subset'
    Assert-True (-not [string]::IsNullOrWhiteSpace($defScope.SfxIdsArg) -and $defScope.SfxIdsArg -ne 'all') 'default T3 prepare scope must select T3-hit SFX subset'
    Assert-True (-not [string]::IsNullOrWhiteSpace($defScope.CutsceneRngIds) -and $defScope.CutsceneRngIds -ne 'all') 'default T3 prepare scope must select fast RNG subset'
    Assert-Equal 'default' $defScope.CutsceneFbpIds 'default T3 prepare scope must use default FBP baseline (0..4, 59..77)'
    Assert-Equal 'default' $defScope.CutsceneMgoIds 'default T3 prepare scope must use default cutscene-only MGO baseline'
    Assert-Equal $false $defScope.TranscodeVideos 'default T3 prepare scope must skip heavy AVI transcode'
    $fullScope = Resolve-T3PrepareScope -Scope 'full'
    Assert-Equal 'v4-full' $fullScope.VersionTag 'full T3 prepare scope must use v4-full'
    Assert-Equal 'v4-full-r2' $fullScope.CacheDirSuffix 'full T3 prepare scope must salt cache dir to v4-full-r2'
    Assert-Equal $true $fullScope.IncludeLegacySlices 'full T3 prepare scope must retain Scene4 and authored story slices as a superset for canonical E2E and assets pack'
    Assert-Equal $true $fullScope.IncludeFullCampaignDomains 'full T3 prepare scope must enable full campaign domains (ABC/BALL/CampaignData)'
    Assert-Equal 'all' $fullScope.ScenesArg 'full T3 prepare scope must select all scenes'
    Assert-Equal 'all' $fullScope.BgmIdsArg 'full T3 prepare scope must select all BGM tracks'
    Assert-Equal 'all' $fullScope.SfxIdsArg 'full T3 prepare scope must select all SFX tracks'
    Assert-Equal 'all' $fullScope.CutsceneRngIds 'full T3 prepare scope must select all RNG cutscenes'
    Assert-Equal 'all' $fullScope.CutsceneFbpIds 'full T3 prepare scope must select all FBP bitmaps'
    Assert-Equal 'default' $fullScope.CutsceneMgoIds 'full T3 prepare scope must export only the 5 cutscene-dedicated MGO sprites without duplicating world MGOs'
    Assert-Equal $true $fullScope.TranscodeVideos 'full T3 prepare scope must enable optional AVI->OGV transcode'

    # Verify per-subdomain incremental cache plan, isolation, and hit/miss behavior
    $subRawHashes = @{
        'sss.mkf' = 'sss.mkf|4|aaaa'; 'data.mkf' = 'data.mkf|4|bbbb'; 'map.mkf' = 'map.mkf|4|cccc'
        'gop.mkf' = 'gop.mkf|4|dddd'; 'mgo.mkf' = 'mgo.mkf|4|eeee'; 'pat.mkf' = 'pat.mkf|4|ffff'
        'rgm.mkf' = 'rgm.mkf|4|1111'; 'm_chs.slf' = 'm_chs.slf|4|2222'; 'm_eng.slf' = 'm_eng.slf|4|3333'
        'mus.mkf' = 'mus.mkf|4|4444'; 'sounds.mkf' = 'sounds.mkf|4|5555'
    }
    $defPlan = Get-T3SubdomainPlan -ScopeInfo $defScope -RawFileHashes $subRawHashes
    $defPlanNames = @($defPlan | ForEach-Object { $_.Name })
    Assert-True ('scene4' -in $defPlanNames -and 'story-packages' -in $defPlanNames) 'default plan must include legacy scene4 and story-packages'
    Assert-True ('fighter-sprites' -in $defPlanNames) 'default plan must include unified fighter-sprites (F.MKF 0..18)'
    Assert-True ('summon-sprites' -notin $defPlanNames) 'default plan must omit deprecated summon-sprites subdomain'
    Assert-True ('campaign-data' -notin $defPlanNames -and 'enemy-sprites' -notin $defPlanNames) 'default plan must omit full-only domains'

    $fullPlan = Get-T3SubdomainPlan -ScopeInfo $fullScope -RawFileHashes $subRawHashes
    $fullPlanNames = @($fullPlan | ForEach-Object { $_.Name })
    Assert-True ('scene4' -in $fullPlanNames -and 'events' -in $fullPlanNames -and 'scene4-profiles' -in $fullPlanNames -and 'story-packages' -in $fullPlanNames) 'full plan must include Scene4, Events, and story-packages alongside full campaign domains'
    Assert-True ('summon-sprites' -notin $fullPlanNames) 'full plan must omit deprecated summon-sprites subdomain'
    Assert-True ('world' -in $fullPlanNames -and 'dialogue' -in $fullPlanNames -and 'audio' -in $fullPlanNames -and 'cutscenes' -in $fullPlanNames -and 'enemy-sprites' -in $fullPlanNames -and 'fighter-sprites' -in $fullPlanNames -and 'item-bitmaps' -in $fullPlanNames -and 'campaign-data' -in $fullPlanNames) 'full plan must include all campaign domains'

    # Frozen r2 synthetic identities (aligned with M14-2 Win95AssetBaseline default scope and fighter-sprites unification):
    # only the authored equipment serialization contract migrates.
    $expectedDefaultIdentities = @(
        'scene4=9b9618b805970fb9', 'events=b33c48465c9b5a06', 'dialogue=f3f759395f2eeaa5',
        'scene4-profiles=0d264c93bb332f77', 'world=8399af1f48c60624', 'audio=22a296c30450b4bd',
        'cutscenes=4aa561cac72f0ca0', 'fire-effects=e03fc77878c4707f', 'effect-sprite=4718c877d550ec66',
        'ui-sprite=f0244e9954b8ba47', 'fighter-sprites=28d900c657d77116'
    )
    $expectedFullIdentities = @(
        'scene4=8630a390d6e04df3', 'events=22c8d2c1f7570fbb', 'dialogue=7122f1c1a5bd1312', 'scene4-profiles=884c3e2e277e56b4',
        'world=6fbc38a6ab730591', 'audio=fdb8641d4ad0c8bd',
        'cutscenes=31f85c8b0df35de5', 'cutscene-videos=9a180b9064fc49bc', 'fire-effects=b65b02fc84934a47',
        'effect-sprite=704b3df816daf7bd', 'ui-sprite=63aef2f6730c798c',
        'enemy-sprites=ecc99281d4cb0025', 'fighter-sprites=7e865d74066b7863', 'item-bitmaps=3d490ad7887797d7',
        'campaign-data=6134a7c1c78a3da4', 'story-packages=b0c7083fc7c6aa76'
    )
    Assert-SetEqual $expectedDefaultIdentities @($defPlan | Where-Object Name -ne 'story-packages' | ForEach-Object { "$($_.Name)=$($_.Hash)" }) 'equipment serialization migration must retain every unrelated default r2 domain identity'
    Assert-SetEqual $expectedFullIdentities @($fullPlan | ForEach-Object { "$($_.Name)=$($_.Hash)" }) 'full r2 plan must retain every campaign identity and include Scene4/Events/story-packages'
    Write-Host 'CHECK story-packages producer serialization contract'
    $storySub = @($defPlan | Where-Object Name -eq 'story-packages')[0]
    Assert-Equal '2ca2d27b8e73f735' $storySub.Hash 'story-packages must encode lossless equipment WORD serialization'
    $storyCache = Join-Path $workDir 't3-story-serialization-cache'
    foreach ($reqMarker in @($storySub.RequiredMarkerRelPaths)) {
        $markerPath = Join-Path $storyCache $reqMarker
        [void][IO.Directory]::CreateDirectory((Split-Path -Path $markerPath -Parent))
        [IO.File]::WriteAllText($markerPath, "synthetic native story marker`n", $utf8)
    }
    $legacyStorySub = $storySub.Clone()
    $legacyStorySub.Hash = '7a55a165fd85dc73'
    Write-T3SubdomainStamp -AssetsDir $storyCache -Subdomain $legacyStorySub
    Assert-Equal $true (Test-T3SubdomainCacheHit -AssetsDir $storyCache -Subdomain $legacyStorySub) 'the old authored contract stamp must remain independently readable'
    Assert-Equal $false (Test-T3SubdomainCacheHit -AssetsDir $storyCache -Subdomain $storySub) 'the old authored contract stamp must be dirty for equipment WORD serialization'
    Write-T3SubdomainStamp -AssetsDir $storyCache -Subdomain $storySub
    Assert-Equal $true (Test-T3SubdomainCacheHit -AssetsDir $storyCache -Subdomain $storySub) 'the current authored contract must hit after its producer stamp is written'
    $storyAgain = @(Get-T3SubdomainPlan -ScopeInfo $defScope -RawFileHashes $subRawHashes | Where-Object Name -eq 'story-packages')[0]
    Assert-Equal $storySub.Hash $storyAgain.Hash 'the current authored producer contract must be stable'
    Assert-Equal $true (Test-T3SubdomainCacheHit -AssetsDir $storyCache -Subdomain $storyAgain) 'the stable current authored contract must keep its cache hit'
    [IO.File]::Delete((Join-Path $storyCache 'BattleStory/Story/Story.tres'))
    Assert-Equal $false (Test-T3SubdomainCacheHit -AssetsDir $storyCache -Subdomain $storyAgain) 'missing BattleStory/Story/Story.tres must invalidate story-packages cache hit'
    Pass 'story-packages producer serialization revision preserves unrelated domains and rejects only the old contract or missing BattleStory'
    $subCacheDir = Join-Path $workDir 't3-subdomain-cache'
    [void][IO.Directory]::CreateDirectory((Join-Path $subCacheDir 'Audio'))
    [IO.File]::WriteAllText((Join-Path $subCacheDir 'Audio/PalAudioManifest.tres'), "stub`n", $utf8)
    $audioSub = @($fullPlan | Where-Object { $_.Name -eq 'audio' })[0]
    Assert-Equal $false (Test-T3SubdomainCacheHit -AssetsDir $subCacheDir -Subdomain $audioSub) 'audio subdomain must miss before stamp written'
    Write-T3SubdomainStamp -AssetsDir $subCacheDir -Subdomain $audioSub
    Assert-Equal $true (Test-T3SubdomainCacheHit -AssetsDir $subCacheDir -Subdomain $audioSub) 'audio subdomain must hit after stamp written'
    $mutatedHashes = $subRawHashes.Clone()
    $mutatedHashes['mus.mkf'] = 'mus.mkf|4|9999'
    $fullPlanMut = Get-T3SubdomainPlan -ScopeInfo $fullScope -RawFileHashes $mutatedHashes
    $audioSubMut = @($fullPlanMut | Where-Object { $_.Name -eq 'audio' })[0]
    $worldSubOrig = @($fullPlan | Where-Object { $_.Name -eq 'world' })[0]
    $worldSubMut = @($fullPlanMut | Where-Object { $_.Name -eq 'world' })[0]
    Assert-Equal $false (Test-T3SubdomainCacheHit -AssetsDir $subCacheDir -Subdomain $audioSubMut) 'mutating mus.mkf must invalidate audio subdomain'
    Assert-Equal $worldSubOrig.Hash $worldSubMut.Hash 'mutating mus.mkf must NOT invalidate unrelated world subdomain'

    $scene4Sub = @($defPlan | Where-Object { $_.Name -eq 'scene4' })[0]
    $scene4Layout = Join-Path $workDir 't3-native-scene4-layout'
    [void][IO.Directory]::CreateDirectory((Join-Path $scene4Layout 'Scene4/Scenes'))
    $nativeScene = Join-Path $scene4Layout 'Scene4/Scenes/Scene.tscn'
    [IO.File]::WriteAllText($nativeScene, "[gd_scene format=3]`n", $utf8)
    [IO.File]::WriteAllText((Join-Path $scene4Layout 'Scene4/Exploration.tres'), "native profile`n", $utf8)
    [IO.File]::WriteAllText((Join-Path $scene4Layout 'Scene4/NpcInteraction.tres'), "native interaction`n", $utf8)
    Write-T3SubdomainStamp -AssetsDir $scene4Layout -Subdomain $scene4Sub
    Assert-Equal $true (Test-T3SubdomainCacheHit -AssetsDir $scene4Layout -Subdomain $scene4Sub) 'prepared native Scene4 nested scene and profiles must hit without rebuilding the parent directory'
    $spriteDir = Join-Path $scene4Layout 'Scene4/Sprites/2'
    [void][IO.Directory]::CreateDirectory($spriteDir)
    [IO.File]::WriteAllText((Join-Path $spriteDir '0.png.import'), "[remap]`npath=`"res://.godot/imported/synthetic-native-scene4.ctex`"`n", $utf8)
    Assert-Equal $false (Test-T3SubdomainCacheHit -AssetsDir $scene4Layout -Subdomain $scene4Sub) 'native Scene4 must not report cache-hit/ready while its declared ctex dependency is missing'
    $importDir = Join-Path $scene4Layout 'Scene4/.godot/imported'
    [void][IO.Directory]::CreateDirectory($importDir)
    [IO.File]::WriteAllText((Join-Path $importDir 'synthetic-native-scene4.ctex'), "synthetic imported bytes`n", $utf8)
    Assert-Equal $true (Test-T3SubdomainCacheHit -AssetsDir $scene4Layout -Subdomain $scene4Sub) 'native Scene4 with its complete declared imported dependency must remain a cache hit'
    [IO.File]::WriteAllText((Join-Path $spriteDir '0.png.import'), "[remap]`npath=`"res://.godot/imported/../escape.ctex`"`n", $utf8)
    Assert-Equal $false (Test-T3SubdomainCacheHit -AssetsDir $scene4Layout -Subdomain $scene4Sub) 'native import declarations must reject parent traversal'
    [IO.File]::WriteAllText((Join-Path $spriteDir '0.png.import'), "[remap]`npath=`"/outside/synthetic.ctex`"`n", $utf8)
    Assert-Equal $false (Test-T3SubdomainCacheHit -AssetsDir $scene4Layout -Subdomain $scene4Sub) 'native import declarations must reject arbitrary absolute paths'
    [IO.File]::WriteAllText((Join-Path $spriteDir '0.png.import'), "[remap]`npath=`"res://.godot/imported/synthetic-native-scene4.ctex`"`n[deps]`ndest_files=[`"res://.godot/imported/synthetic-native-scene4.ctex`"]`n", $utf8)
    Assert-Equal $true (Test-T3SubdomainCacheHit -AssetsDir $scene4Layout -Subdomain $scene4Sub) 'repeated declarations of the same complete native import must remain valid'
    [IO.File]::Delete($nativeScene)
    [IO.File]::WriteAllText((Join-Path $scene4Layout 'Scene4/Scene.tscn'), "wrong root decoy`n", $utf8)
    Assert-Equal $false (Test-T3SubdomainCacheHit -AssetsDir $scene4Layout -Subdomain $scene4Sub) 'a root Scene4 decoy must not satisfy the native nested scene marker'

    # Verify test e2e forwards --scope to T3 scope validation
    $e2eScopeOut = Join-Path $workDir 'e2e-bad-scope-out'
    $prevGpuLockDirScope = $env:PAL_GPU_SLOT_LOCK_DIR
    try {
        $env:PAL_GPU_SLOT_LOCK_DIR = Join-Path $workDir 'e2e-bad-scope-gpu-slots'
        $e2eScopeRes = Invoke-Pal @('test', 'e2e', '--gpu', '--scope', 'bogus', '--out', $e2eScopeOut)
    } finally {
        if ($null -eq $prevGpuLockDirScope) { Remove-Item Env:PAL_GPU_SLOT_LOCK_DIR -ErrorAction SilentlyContinue } else { $env:PAL_GPU_SLOT_LOCK_DIR = $prevGpuLockDirScope }
    }
    Assert-Equal 1 $e2eScopeRes.ExitCode 'test e2e --gpu --scope bogus must exit 1'
    Assert-True ($e2eScopeRes.StdErr -match 'Unsupported T3 assets scope') 'test e2e must forward --scope to Resolve-T3PrepareScope'

    # Verify mus.mkf, sounds.mkf, and rng.mkf affect Get-T3RawDataHash
    $hashDir = Join-Path $workDir 't3-hash-raw'
    [void][IO.Directory]::CreateDirectory($hashDir)
    foreach ($req in @('sss.mkf', 'data.mkf', 'map.mkf', 'gop.mkf', 'mgo.mkf', 'pat.mkf', 'rgm.mkf', 'm_chs.slf', 'm_eng.slf', 'mus.mkf', 'sounds.mkf')) {
        [IO.File]::WriteAllBytes((Join-Path $hashDir $req), [byte[]]@(1, 2, 3, 4))
    }
    $hashBase = Get-T3RawDataHash -RawDataDir $hashDir
    [IO.File]::WriteAllBytes((Join-Path $hashDir 'mus.mkf'), [byte[]]@(1, 2, 3, 5))
    $hashMus = Get-T3RawDataHash -RawDataDir $hashDir
    Assert-True ($hashBase -cne $hashMus) 'Get-T3RawDataHash must include mus.mkf'
    [IO.File]::WriteAllBytes((Join-Path $hashDir 'sounds.mkf'), [byte[]]@(1, 2, 3, 6))
    $hashSounds = Get-T3RawDataHash -RawDataDir $hashDir
    Assert-True ($hashMus -cne $hashSounds) 'Get-T3RawDataHash must include sounds.mkf'
    [IO.File]::WriteAllBytes((Join-Path $hashDir 'rng.mkf'), [byte[]]@(9, 8, 7, 6))
    $hashRng = Get-T3RawDataHash -RawDataDir $hashDir
    Assert-True ($hashSounds -cne $hashRng) 'Get-T3RawDataHash must include rng.mkf'
    $badScopeOut = Join-Path $workDir 'assets-bad-scope-out'
    $badScopeRes = Invoke-Pal @('assets', 'status', '--scope', 'bogus', '--out', $badScopeOut)
    Assert-Equal 1 $badScopeRes.ExitCode 'assets status --scope bogus must exit 1'
    Assert-True ($badScopeRes.StdErr -match 'Unsupported T3 assets scope') 'invalid --scope must report clear error'
    $t3Sum = [ordered]@{
        command = 'test e2e'
        status = 'passed'
        errorMsg = $null
        durationSec = 42.1
        counts = [ordered]@{ total = 5; passed = 5; failed = 0; skipped = 0 }
        trxFiles = @()
        coverageFiles = @()
        coverage = @()
        artifactsDir = '.artifacts/pal/sample-t3'
        e2e = [ordered]@{
            cacheKey = 'raw:sha256-0123456789abcdef + prepare:v1'
            updateGolden = $false
            contactSheet = 'contact-sheet.png'
            scenarios = @(
                [ordered]@{
                    scenario = 'boot-and-explore'
                    status = 'passed'
                    probePassed = $true
                    durationSec = 1.2
                    frames = @(
                        [ordered]@{
                            frameName = '01-boot-scene4'
                            status = 'passed'
                            actualSha256 = 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa'
                            goldenSha256 = 'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa'
                            diffPercent = 0.0
                            tolerancePercent = 1.0
                            diffPath = $null
                        }
                    )
                }
            )
        }
    }
    [void](Write-RunSummaryJson -ArtifactsDir $t3Dir -Summary $t3Sum)
    $t3MdOut = Join-Path $workDir 't3-pr-comment.md'
    $t3RepRes = Invoke-Pal @('report', '--from', $t3Dir, '--out', $t3MdOut)
    Assert-Equal 0 $t3RepRes.ExitCode 'T3 report must exit 0'
    $t3Md = [IO.File]::ReadAllText($t3MdOut, $utf8)
    Assert-True ($t3Md -match 'raw:sha256-0123456789abcdef \+ prepare:v1' -and $t3Md -match 'boot-and-explore/01-boot-scene4' -and $t3Md -match 'contact-sheet\.png' -and $t3Md -match '人工 5 分钟审阅清单') 'T3 report must render cacheKey, frame SHA256/diff table, contact sheet, and manual review checklist'
    Pass 'assets T3 validation and T3 PR evidence report rendering succeed'

    # Presentation evidence is deliberately ineligible for a gameplay-flow PASS.
    $presentationSum = ($t3Sum | ConvertTo-Json -Depth 12) | ConvertFrom-Json
    $presentationSum.e2e.scenarios[0] | Add-Member -NotePropertyName verificationMode -NotePropertyValue 'presentation'
    $presentationSum.e2e.scenarios[0] | Add-Member -NotePropertyName gameplayEligible -NotePropertyValue $false
    $presentationSum.e2e.scenarios[0] | Add-Member -NotePropertyName scopeMeaning -NotePropertyValue '表现验证，未走真实流程'
    $presentationReport = Format-MarkdownReport -Summaries @($presentationSum)
    Assert-True ($presentationReport.Contains('表现验证，未走真实流程') -and $presentationReport.Contains('玩法流程通过：0') -and $presentationReport.Contains('表现检查通过：1')) 'Presentation evidence must retain its exact scope and contribute zero gameplay passes'
    Assert-Equal 5 $presentationSum.counts.passed 'Presentation scope must not rewrite raw test counters'
    $gameplayPhase = [pscustomobject]@{ PhaseIndex = 0; VerificationMode = 'gameplay'; GameplayEligible = $true; VerificationSessions = @([pscustomobject]@{ Mode = 'gameplay' }) }
    $presentationPhase = [pscustomobject]@{ PhaseIndex = 1; VerificationMode = 'presentation'; GameplayEligible = $false; VerificationSessions = @([pscustomobject]@{ Mode = 'presentation' }) }
    $gameplayScope = Merge-E2EVerificationScope -Phases @($gameplayPhase) -ExpectedPhaseCount 1
    Assert-True ($gameplayScope.gameplayEligible -and $gameplayScope.scopeComplete) 'Complete declared gameplay phase retains its own gameplay eligibility'
    $mixedScope = Merge-E2EVerificationScope -Phases @($gameplayPhase, $presentationPhase) -ExpectedPhaseCount 2
    Assert-True ($mixedScope.verificationMode -ceq 'mixed' -and -not $mixedScope.gameplayEligible -and $mixedScope.containsPresentation) 'Presentation phase cannot be erased by another phase or enter gameplay counts'
    $unknownScope = Merge-E2EVerificationScope -Phases @([pscustomobject]@{ PhaseIndex = 0 }) -ExpectedPhaseCount 1
    Assert-True ($unknownScope.verificationMode -ceq 'unknown' -and -not $unknownScope.gameplayEligible) 'Missing phase provenance must fail closed for gameplay eligibility'
    $partialScope = Merge-E2EVerificationScope -Phases @($gameplayPhase) -ExpectedPhaseCount 2
    Assert-True (-not $partialScope.scopeComplete -and -not $partialScope.gameplayEligible) 'A partial phase run cannot claim complete gameplay validation'
    $mixedSum = ($presentationSum | ConvertTo-Json -Depth 12) | ConvertFrom-Json
    $mixedSum.e2e.scenarios[0].verificationMode = 'mixed'
    $mixedSum.e2e.scenarios[0].scopeMeaning = $mixedScope.scopeMeaning
    $mixedSum.e2e.scenarios[0] | Add-Member -NotePropertyName containsPresentation -NotePropertyValue $true
    $mixedReport = Format-MarkdownReport -Summaries @($mixedSum)
    Assert-True ($mixedReport.Contains('表现验证，未走真实流程') -and $mixedReport.Contains('玩法流程通过：0')) 'Mixed report must preserve presentation meaning and remain ineligible for gameplay passes'
    Pass 'presentation report preserves scope and excludes gameplay passes'

    # Case 22: check-ledger passes when synced and detects drift on an isolated copy (never mutates tracked repo files)
    $ledgerRes = Invoke-Pal @('test', 'check-ledger')
    Assert-Equal 0 $ledgerRes.ExitCode "check-ledger on synced repo must exit 0; stderr=$($ledgerRes.Stderr)"
    Import-Module (Join-Path $repoRoot 'scripts/pal/CapabilityLedger.psm1') -Force
    $freshLedger = Join-Path $workDir 'fresh-capabilities-ledger.md'
    Invoke-CapabilityLedgerCheck -RepositoryRoot $repoRoot -LedgerPath $freshLedger -Update
    Invoke-CapabilityLedgerCheck -RepositoryRoot $repoRoot -LedgerPath $freshLedger
    $tamperedLedger = Join-Path $workDir 'tampered-capabilities-ledger.md'
    $origLedgerText = [IO.File]::ReadAllText($freshLedger, $utf8)
    [IO.File]::WriteAllText($tamperedLedger, ($origLedgerText + "`n<!-- tampered -->`n"), $utf8)
    $driftThrew = $false
    $driftMsg = ''
    try {
        Invoke-CapabilityLedgerCheck -RepositoryRoot $repoRoot -LedgerPath $tamperedLedger
    } catch {
        $driftThrew = $true
        $driftMsg = $_.Exception.Message
    }
    Assert-True $driftThrew 'tampered isolated ledger copy must throw drift error'
    Assert-True ($driftMsg -match 'check-ledger --update') "drift error must include regeneration command; got: $driftMsg"
    Assert-True ($helpRes.StdOut -match 'prepare:v4') 'pal.ps1 --help must reflect current T3PrepareVersion (prepare:v4)'
    Pass 'test check-ledger passes when synced and detects drift on isolated copy'

    # Case 23: assets inspect fails cleanly when PAL_RAW_DATA_DIR is unset, and outputs pure redacted JSON on synthetic MKF fixture
    $prevRaw = $env:PAL_RAW_DATA_DIR
    try {
        Remove-Item Env:PAL_RAW_DATA_DIR -ErrorAction SilentlyContinue
        $unsetRes = Invoke-Pal @('assets', 'inspect')
        Assert-Equal 1 $unsetRes.ExitCode 'assets inspect without PAL_RAW_DATA_DIR must exit 1'
        Assert-True ($unsetRes.Stderr -match 'PAL_RAW_DATA_DIR') "unset stderr must mention PAL_RAW_DATA_DIR; got: $($unsetRes.Stderr)"

        $synthRaw = Join-Path $workDir 'secret-private-raw-dir'
        [void][IO.Directory]::CreateDirectory($synthRaw)
        # Minimal valid 1-chunk MKF (offset table: [8, 12] + 4-byte payload)
        [byte[]]$mkfBytes = @(
            0x08, 0x00, 0x00, 0x00,
            0x0C, 0x00, 0x00, 0x00,
            0x01, 0x02, 0x03, 0x04
        )
        foreach ($mkfName in @('data.mkf', 'gop.mkf', 'map.mkf', 'mgo.mkf', 'pat.mkf', 'sss.mkf')) {
            [IO.File]::WriteAllBytes((Join-Path $synthRaw $mkfName), $mkfBytes)
        }
        $env:PAL_RAW_DATA_DIR = $synthRaw
        $insRes = Invoke-Pal @('assets', 'inspect', '--json')
        Assert-Equal 0 $insRes.ExitCode "assets inspect --json on synthetic MKF must exit 0; stderr=$($insRes.Stderr)"
        Assert-True ($insRes.Stdout -notmatch 'secret-private-raw-dir') "assets inspect output MUST NOT leak private directory path; got: $($insRes.Stdout)"
        Assert-True ($insRes.Stdout -notmatch '[A-Za-z]:[\\/]') "assets inspect --json MUST NOT leak any local absolute path; got: $($insRes.Stdout)"
        $insObj = $insRes.Stdout | ConvertFrom-Json
        Assert-Equal '<redacted:PAL_RAW_DATA_DIR>' ([string]$insObj.source) 'assets inspect --json must report redacted source'
        Assert-Equal 6 ([int]$insObj.archiveCount) 'assets inspect --json must report all 6 synthetic archives'
    } finally {
        if ($null -eq $prevRaw) { Remove-Item Env:PAL_RAW_DATA_DIR -ErrorAction SilentlyContinue }
        else { $env:PAL_RAW_DATA_DIR = $prevRaw }
    }
    Pass 'assets inspect handles unset env and outputs valid redacted JSON without absolute paths'

    # Case 24: scripts/Sync-AgentSkills.ps1 is idempotent in a temp repo
    $syncRepo = Join-Path $workDir 'sync-skills-repo'
    [void][IO.Directory]::CreateDirectory((Join-Path $syncRepo '.agents/skills/sample-skill'))
    [IO.File]::WriteAllText((Join-Path $syncRepo '.agents/skills/sample-skill/SKILL.md'), "# sample-skill`n", $utf8)
    $syncScript = Join-Path $repoRoot 'scripts/Sync-AgentSkills.ps1'
    & pwsh -NoProfile -NonInteractive -File $syncScript -RepositoryRoot $syncRepo | Out-Null
    Assert-Equal 0 $LASTEXITCODE 'first Sync-AgentSkills.ps1 run must exit 0'
    Assert-True (Test-Path -LiteralPath (Join-Path $syncRepo '.claude/skills/sample-skill/SKILL.md') -PathType Leaf) 'bridged .claude/skills/sample-skill/SKILL.md must be readable'
    & pwsh -NoProfile -NonInteractive -File $syncScript -RepositoryRoot $syncRepo | Out-Null
    Assert-Equal 0 $LASTEXITCODE 'second Sync-AgentSkills.ps1 run must be idempotent and exit 0'
    Pass 'scripts/Sync-AgentSkills.ps1 bridges .claude/skills idempotently'

    # Case 25: pal.ps1 test check-arch passes end-to-end
    $archRes = Invoke-Pal @('test', 'check-arch')
    Assert-Equal 0 $archRes.ExitCode "pal.ps1 test check-arch must exit 0; stderr=$($archRes.Stderr)"
    Assert-True ($archRes.Stdout -match 'PASS check-arch') "check-arch stdout must report PASS; got: $($archRes.Stdout)"
    Pass 'test check-arch runs syntax, boundary, hygiene, map, ledger, and guardrail build end-to-end'

    # Case 26: every scripts/Prepare-*.ps1 (except optional Prepare-CutsceneVideos.ps1) is registered in pal.ps1 assets prepare
    $palText = [IO.File]::ReadAllText((Join-Path $repoRoot 'pal.ps1'), $utf8)
    $excludedPrepareScripts = @('Prepare-CutsceneVideos.ps1')
    $prepareScripts = @(Get-ChildItem -LiteralPath (Join-Path $repoRoot 'scripts') -Filter 'Prepare-*.ps1' | Select-Object -ExpandProperty Name)
    Assert-True ($prepareScripts.Count -gt 0) 'scripts/Prepare-*.ps1 must exist'
    $missingFromPal = @()
    foreach ($psName in $prepareScripts) {
        if ($psName -in $excludedPrepareScripts) { continue }
        if ($palText -notmatch [regex]::Escape("scripts/$psName")) {
            $missingFromPal += $psName
        }
    }
    Assert-Equal 0 $missingFromPal.Count "Unregistered Prepare-*.ps1 in pal.ps1 assets prepare: $($missingFromPal -join ', ')"
    Pass 'all scripts/Prepare-*.ps1 entrypoints are registered in pal.ps1 assets prepare'

    # Case 27: every Godot.NET.Sdk project under src/ and tests/ must reference Pal.Analyzers as an Analyzer
    $godotProjects = @()
    foreach ($scanRoot in @('src', 'tests')) {
        $dir = Join-Path $repoRoot $scanRoot
        if (Test-Path -LiteralPath $dir -PathType Container) {
            $godotProjects += Get-ChildItem -LiteralPath $dir -Recurse -Filter '*.csproj' | Where-Object {
                ([IO.File]::ReadAllText($_.FullName, $utf8)) -match 'Sdk="Godot\.NET\.Sdk'
            }
        }
    }
    Assert-True ($godotProjects.Count -ge 2) "Expected at least 2 Godot.NET.Sdk projects; found $($godotProjects.Count)"
    $missingAnalyzer = @()
    foreach ($proj in $godotProjects) {
        $projText = [IO.File]::ReadAllText($proj.FullName, $utf8)
        if ($projText -notmatch 'Pal\.Analyzers\.csproj' -or $projText -notmatch 'OutputItemType="Analyzer"') {
            $missingAnalyzer += $proj.Name
        }
    }
    Assert-Equal 0 $missingAnalyzer.Count "Godot.NET.Sdk project(s) missing Pal.Analyzers reference: $($missingAnalyzer -join ', ')"
    Pass 'all Godot.NET.Sdk projects reference Pal.Analyzers as an Analyzer'

    # Case 28: assets pack CLI contract, defaults, invalid --only/--scope, and unprepared cache fail-closed
    Assert-True ($helpRes.StdOut -match 'assets prepare' -and $helpRes.StdOut -match 'pack\s+Pack prepared' -and $helpRes.StdOut -match '--only') 'help output must document assets pack and --only'

    $badOnlyOut = Join-Path $workDir 'assets-pack-bad-only'
    $badOnlyRes = Invoke-Pal @('assets', 'pack', '--only', 'bogus', '--out', $badOnlyOut)
    Assert-Equal 1 $badOnlyRes.ExitCode 'assets pack --only bogus must exit 1'
    Assert-True ($badOnlyRes.StdErr -match 'assets\|audio\|all') "invalid --only error must list allowed values; got: $($badOnlyRes.StdErr)"
    $badOnlySum = [IO.File]::ReadAllText((Join-Path $badOnlyOut 'run-summary.json'), $utf8) | ConvertFrom-Json
    Assert-Equal 'error' $badOnlySum.status 'invalid --only run-summary status must be error'

    $badPackScopeOut = Join-Path $workDir 'assets-pack-bad-scope'
    $badPackScopeRes = Invoke-Pal @('assets', 'pack', '--scope', 'bogus', '--out', $badPackScopeOut)
    Assert-Equal 1 $badPackScopeRes.ExitCode 'assets pack --scope bogus must exit 1'
    Assert-True ($badPackScopeRes.StdErr -match 'Unsupported T3 assets scope') "invalid --scope error must report unsupported scope; got: $($badPackScopeRes.StdErr)"

    $prevRawPack = $env:PAL_RAW_DATA_DIR
    $prevCachePack = $env:PAL_CACHE_DIR
    try {
        # Unset PAL_RAW_DATA_DIR + default --out -> writes run-summary.json under .artifacts/asset-packs/ and hints --scope full
        Remove-Item Env:PAL_RAW_DATA_DIR -ErrorAction SilentlyContinue
        $packDefaultRepo = Join-Path $workDir 'assets-pack-default-root'
        [void][IO.Directory]::CreateDirectory($packDefaultRepo)
        $noRawPackRes = Invoke-Pal @('assets', 'pack', '--repo-root', $packDefaultRepo)
        Assert-Equal 1 $noRawPackRes.ExitCode 'assets pack without PAL_RAW_DATA_DIR must exit 1'
        Assert-True ($noRawPackRes.StdErr -match 'PAL_RAW_DATA_DIR' -and $noRawPackRes.StdErr -match '\./pal\.ps1 assets prepare --scope full') "unconfigured assets pack must mention PAL_RAW_DATA_DIR and prepare --scope full; got: $($noRawPackRes.StdErr)"
        $defaultPackSummary = Join-Path $packDefaultRepo '.artifacts/asset-packs/run-summary.json'
        Assert-True (Test-Path -LiteralPath $defaultPackSummary -PathType Leaf) 'assets pack default --out must resolve to .artifacts/asset-packs/'

        # Configured PAL_RAW_DATA_DIR + empty PAL_CACHE_DIR -> unprepared cache fail-closed
        $packCacheRoot = Join-Path $workDir 'assets-pack-empty-cache'
        [void][IO.Directory]::CreateDirectory($packCacheRoot)
        $env:PAL_RAW_DATA_DIR = $hashDir
        $env:PAL_CACHE_DIR = $packCacheRoot
        $unprepOut = Join-Path $workDir 'assets-pack-unprepared'
        $unprepRes = Invoke-Pal @('assets', 'pack', '--out', $unprepOut)
        Assert-Equal 1 $unprepRes.ExitCode 'assets pack with unprepared cache must exit 1'
        Assert-True ($unprepRes.StdErr -match '\./pal\.ps1 assets prepare --scope full') "unprepared cache error must prompt ./pal.ps1 assets prepare --scope full; got: $($unprepRes.StdErr)"

        # cache-manifest.json exists but required subdomain stamps/markers are missing -> fail-closed
        # Omitting --only defaults to 'all' (must report both non-audio e.g. 'world' and 'audio' missing)
        $cacheInfoForPack = Get-T3CacheInfo -RepositoryRoot $repoRoot -Scope 'full'
        [void][IO.Directory]::CreateDirectory($cacheInfoForPack.AssetsDir)
        [IO.File]::WriteAllText((Join-Path $cacheInfoForPack.AssetsDir 'cache-manifest.json'), "{}`n", $utf8)
        $staleAllOut = Join-Path $workDir 'assets-pack-stale-all'
        $staleAllRes = Invoke-Pal @('assets', 'pack', '--out', $staleAllOut)
        Assert-Equal 1 $staleAllRes.ExitCode 'assets pack (default --only all) with missing subdomains must exit 1'
        Assert-True ($staleAllRes.StdErr -match 'world' -and $staleAllRes.StdErr -match 'audio' -and $staleAllRes.StdErr -match 'story-packages' -and $staleAllRes.StdErr -match 'scene4' -and $staleAllRes.StdErr -match '\./pal\.ps1 assets prepare --scope full') "default --only all missing subdomains error must name world, audio, story-packages, scene4, and prepare command; got: $($staleAllRes.StdErr)"

        $staleOut = Join-Path $workDir 'assets-pack-stale'
        $staleRes = Invoke-Pal @('assets', 'pack', '--only', 'audio', '--out', $staleOut)
        Assert-Equal 1 $staleRes.ExitCode 'assets pack with missing required subdomain must exit 1'
        Assert-True ($staleRes.StdErr -match 'audio' -and $staleRes.StdErr -notmatch '\bworld\b' -and $staleRes.StdErr -match '\./pal\.ps1 assets prepare --scope full') "missing audio subdomain error must name audio (not world) and prepare command; got: $($staleRes.StdErr)"

        # Anti-regression: every res://Assets/T3Real/<Subdir> referenced by canonical E2E YAML scenarios
        # must be covered by full-scope subdomain plan outputs (so assets pack never omits BattleStory/Scene4/etc.)
        $fullProducedSubdirs = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($sd in @(Get-T3SubdomainPlan -ScopeInfo (Resolve-T3PrepareScope -Scope 'full') -RawFileHashes $subRawHashes)) {
            [void]$fullProducedSubdirs.Add([string]$sd.Subdir)
            if ($sd.Contains('ProducedSubdirs') -and $null -ne $sd.ProducedSubdirs) {
                foreach ($extraDir in @($sd.ProducedSubdirs)) {
                    [void]$fullProducedSubdirs.Add([string]$extraDir)
                }
            }
        }
        $canonicalMatch = [regex]::Match($palText, '\$canonical\s*=\s*@\((?<body>[^)]*)\)')
        Assert-True $canonicalMatch.Success 'pal.ps1 must define the canonical E2E scenario list'
        $canonicalNames = @([regex]::Matches($canonicalMatch.Groups['body'].Value, '''([^'']+)''') | ForEach-Object { $_.Groups[1].Value })
        Assert-True ($canonicalNames.Count -ge 9) "Expected at least 9 canonical E2E scenarios in pal.ps1; got $($canonicalNames.Count)"
        $scenariosRoot = Join-Path $repoRoot 'tests/Pal.Game.Tests/E2E/Scenarios'
        $referencedT3Subdirs = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($canonName in $canonicalNames) {
            $yamlFile = Join-Path $scenariosRoot "$canonName.yaml"
            Assert-True (Test-Path -LiteralPath $yamlFile -PathType Leaf) "Canonical E2E scenario file not found: $yamlFile"
            $yamlText = [IO.File]::ReadAllText($yamlFile, $utf8)
            foreach ($m in [regex]::Matches($yamlText, 'res://Assets/T3Real/([A-Za-z0-9_-]+)')) {
                [void]$referencedT3Subdirs.Add($m.Groups[1].Value)
            }
        }
        Assert-True ($referencedT3Subdirs.Contains('BattleStory') -and $referencedT3Subdirs.Contains('LostReloadStory') -and $referencedT3Subdirs.Contains('DynamicStory') -and $referencedT3Subdirs.Contains('Scene4')) 'canonical E2E scenarios must exercise BattleStory, LostReloadStory, DynamicStory, and Scene4'
        $uncoveredSubdirs = @($referencedT3Subdirs | Where-Object { -not $fullProducedSubdirs.Contains($_) } | Sort-Object)
        Assert-Equal 0 $uncoveredSubdirs.Count "Canonical E2E T3Real subdirectory(ies) missing from full-scope prepare/pack plan: $($uncoveredSubdirs -join ', ')"
    } finally {
        if ($null -eq $prevRawPack) { Remove-Item Env:PAL_RAW_DATA_DIR -ErrorAction SilentlyContinue }
        else { $env:PAL_RAW_DATA_DIR = $prevRawPack }
        if ($null -eq $prevCachePack) { Remove-Item Env:PAL_CACHE_DIR -ErrorAction SilentlyContinue }
        else { $env:PAL_CACHE_DIR = $prevCachePack }
    }
    Pass 'assets pack CLI parsing, default .artifacts/asset-packs output, invalid --only/--scope, and unprepared fail-closed'

    # Case 29: godot install-templates CLI contract, static SHA512, idempotent skip, SHA512 mismatch fail-closed, and export_presets.cfg hygiene
    Assert-True ($helpRes.StdOut -match 'install-templates') 'help output must document godot install-templates'

    $getTplScript = Join-Path $repoRoot 'scripts/Get-GodotExportTemplates.ps1'
    $getTplText = [IO.File]::ReadAllText($getTplScript, $utf8)
    Assert-True ($getTplText -match 'Godot_v4\.7\.2-stable_mono_export_templates\.tpz') 'Get-GodotExportTemplates.ps1 must target official 4.7.2-stable mono export templates .tpz'
    Assert-True ($getTplText -match 'bb5c41d72370ed743660361f6228006f808ab04ca33abdc545d740b044f3fe057f32ae8cb7873a1bc86ddcd82ae683b9f6dfdfe4179852f2c0f1acde2ff6bd5a') 'Get-GodotExportTemplates.ps1 must statically pin official SHA512'
    Assert-True ($getTplText -notmatch 'Invoke-(?:WebRequest|RestMethod)[^\r\n]*SHA512-SUMS') 'Get-GodotExportTemplates.ps1 must never fetch SHA512-SUMS dynamically at runtime'

    # Idempotent skip when complete 4.7.2.stable.mono templates already exist
    $tplReadyDir = Join-Path $workDir 'godot-tpl-ready/4.7.2.stable.mono'
    [void][IO.Directory]::CreateDirectory($tplReadyDir)
    [IO.File]::WriteAllText((Join-Path $tplReadyDir 'version.txt'), "4.7.2.stable.mono`n", $utf8)
    foreach ($tplBin in @('windows_release_x86_64.exe', 'windows_debug_x86_64.exe', 'windows_release_x86_64_console.exe', 'windows_debug_x86_64_console.exe')) {
        [IO.File]::WriteAllBytes((Join-Path $tplReadyDir $tplBin), [byte[]]@(0x4D, 0x5A))
    }
    $tplIdemOut = Join-Path $workDir 'godot-tpl-idem-out'
    $tplIdemRes = Invoke-Pal @('godot', 'install-templates', '--destination', $tplReadyDir, '--out', $tplIdemOut)
    Assert-Equal 0 $tplIdemRes.ExitCode "godot install-templates on complete directory must exit 0; stderr=$($tplIdemRes.StdErr)"
    Assert-True ($tplIdemRes.StdOut -match [regex]::Escape($tplReadyDir)) "godot install-templates must output target directory; got: $($tplIdemRes.StdOut)"

    # SHA512 mismatch on local archive must fail-closed without leaving partial directory
    $badTpz = Join-Path $workDir 'bad-templates.tpz'
    [IO.File]::WriteAllBytes($badTpz, [byte[]]@(0x50, 0x4B, 0x05, 0x06))
    $tplBadDest = Join-Path $workDir 'godot-tpl-bad-dest'
    $tplBadRes = Invoke-PowerShellScript -ScriptPath $getTplScript -Arguments @('-Destination', $tplBadDest, '-ArchivePath', $badTpz)
    Assert-True ($tplBadRes.ExitCode -ne 0) 'Get-GodotExportTemplates.ps1 with mismatched SHA512 archive must exit non-zero'
    Assert-True ($tplBadRes.StdErr -match 'SHA512') "SHA512 mismatch error must mention SHA512; got: $($tplBadRes.StdErr)"
    Assert-True (-not (Test-Path -LiteralPath $tplBadDest)) 'failed SHA512 check must not create destination directory'

    # -Force bypasses idempotent skip and preserves existing complete directory on failure
    $tplForceRes = Invoke-PowerShellScript -ScriptPath $getTplScript -Arguments @('-Destination', $tplReadyDir, '-ArchivePath', $badTpz, '-Force')
    Assert-True ($tplForceRes.ExitCode -ne 0) 'Get-GodotExportTemplates.ps1 -Force with bad archive must not skip and must fail'
    Assert-True ($tplForceRes.StdErr -match 'SHA512') "forced bad archive error must mention SHA512; got: $($tplForceRes.StdErr)"
    Assert-True (Test-Path -LiteralPath (Join-Path $tplReadyDir 'version.txt') -PathType Leaf) 'failed -Force reinstall must preserve existing complete template directory'

    # Unknown godot subcommand error mentions install-templates
    $badGodotOut = Join-Path $workDir 'godot-bad-sub'
    $badGodotRes = Invoke-Pal @('godot', 'bogus', '--out', $badGodotOut)
    Assert-Equal 1 $badGodotRes.ExitCode 'unknown godot subcommand must exit 1'
    Assert-True ($badGodotRes.StdErr -match 'install-templates') "unknown godot subcommand error must list install-templates; got: $($badGodotRes.StdErr)"

    # src/Pal.Game/export_presets.cfg contract and zero local path / zero signing hygiene
    $exportPresetsPath = Join-Path $repoRoot 'src/Pal.Game/export_presets.cfg'
    Assert-True (Test-Path -LiteralPath $exportPresetsPath -PathType Leaf) 'src/Pal.Game/export_presets.cfg must exist'
    $exportPresetsText = [IO.File]::ReadAllText($exportPresetsPath, $utf8)
    Assert-True ($exportPresetsText -match 'name="Windows Desktop"') 'export_presets.cfg must define Windows Desktop preset'
    Assert-True ($exportPresetsText -match 'binary_format/embed_pck=false') 'export_presets.cfg must set binary_format/embed_pck=false'
    Assert-True ($exportPresetsText -match 'binary_format/export_console_wrapper=2') 'export_presets.cfg must set binary_format/export_console_wrapper=2'
    Assert-True ($exportPresetsText -match 'exclude_filter="Assets/\*, Editor/\*, Samples/\*, gdunit4_testadapter_v5/\*"') 'export_presets.cfg must exclude Assets, Editor, Samples, and gdunit4_testadapter_v5'
    Assert-True ($exportPresetsText -match 'export_path=""') 'export_presets.cfg must keep export_path empty'
    Assert-True ($exportPresetsText -match 'codesign/enable=false') 'export_presets.cfg must keep codesign disabled'
    Assert-True ($exportPresetsText -notmatch '[A-Za-z]:[\\/]') 'export_presets.cfg must not contain any local absolute Windows path'
    $selExportPresets = Resolve-AffectedSelection -RepositoryRoot $repoRoot -ChangedFiles @('src/Pal.Game/export_presets.cfg')
    Assert-Equal 'full' $selExportPresets.Mode 'src/Pal.Game/export_presets.cfg must trigger full fallback in affected-map.psd1'
    Pass 'godot install-templates contract, SHA512 fail-closed, idempotent skip, and export_presets.cfg hygiene'

    # Case 30: package win64 CLI contract, default .artifacts/package/win64 output, invalid --version / subcommand fail-closed
    Assert-True ($helpRes.StdOut -match 'package win64' -and $helpRes.StdOut -match '--version') 'help output must document package win64 and --version'

    $badPkgSubOut = Join-Path $workDir 'package-bad-sub'
    $badPkgSubRes = Invoke-Pal @('package', 'bogus', '--out', $badPkgSubOut)
    Assert-Equal 1 $badPkgSubRes.ExitCode 'unknown package subcommand must exit 1'
    Assert-True ($badPkgSubRes.StdErr -match 'win64') "unknown package subcommand error must list win64; got: $($badPkgSubRes.StdErr)"
    $badPkgSubSum = [IO.File]::ReadAllText((Join-Path $badPkgSubOut 'run-summary.json'), $utf8) | ConvertFrom-Json
    Assert-Equal 'error' $badPkgSubSum.status 'unknown package subcommand run-summary status must be error'

    $pkgDefaultRepo = Join-Path $workDir 'package-default-root'
    [void][IO.Directory]::CreateDirectory($pkgDefaultRepo)
    $badVerRes = Invoke-Pal @('package', 'win64', '--version', '../escape', '--repo-root', $pkgDefaultRepo)
    Assert-Equal 1 $badVerRes.ExitCode 'package win64 with unsafe --version must exit 1'
    Assert-True ($badVerRes.StdErr -match 'Invalid --version') "invalid --version error must report Invalid --version; got: $($badVerRes.StdErr)"
    $defaultPkgSummary = Join-Path $pkgDefaultRepo '.artifacts/package/win64/run-summary.json'
    Assert-True (Test-Path -LiteralPath $defaultPkgSummary -PathType Leaf) 'package win64 default --out must resolve to .artifacts/package/win64/'
    $defaultPkgSumObj = [IO.File]::ReadAllText($defaultPkgSummary, $utf8) | ConvertFrom-Json
    Assert-Equal 'error' $defaultPkgSumObj.status 'package win64 invalid --version run-summary status must be error'

    $pkgScript = Join-Path $repoRoot 'scripts/Package-Win64.ps1'
    Assert-True (Test-Path -LiteralPath $pkgScript -PathType Leaf) 'scripts/Package-Win64.ps1 must exist'
    $pkgScriptText = [IO.File]::ReadAllText($pkgScript, $utf8)
    Assert-True ($pkgScriptText -match "UseSharedCompilation\s*=\s*'false'") 'Package-Win64.ps1 must set UseSharedCompilation=false to prevent Roslyn VBCSCompiler server hangs during headless export'
    $badTimeoutRes = Invoke-PowerShellScript -ScriptPath $pkgScript -Arguments @('-TimeoutSeconds', '5')
    Assert-Equal 1 $badTimeoutRes.ExitCode 'Package-Win64.ps1 with invalid -TimeoutSeconds must exit 1'
    Assert-True ($badTimeoutRes.StdErr -match '-TimeoutSeconds') "invalid -TimeoutSeconds error must name -TimeoutSeconds; got: $($badTimeoutRes.StdErr)"
    $badDirectVerRes = Invoke-PowerShellScript -ScriptPath $pkgScript -Arguments @('-Version', 'bad/ver')
    Assert-Equal 1 $badDirectVerRes.ExitCode 'Package-Win64.ps1 with unsafe -Version must exit 1'
    Assert-True ($badDirectVerRes.StdErr -match 'Invalid -Version') "invalid -Version error must report Invalid -Version; got: $($badDirectVerRes.StdErr)"
    Pass 'package win64 CLI routing, default .artifacts/package/win64 output, and invalid flag fail-closed'

    # Case 31: .github/workflows/package.yml SHA pinning, trigger filters, least-privilege permissions, caching, and release contract
    $pkgWorkflowPath = Join-Path $repoRoot '.github/workflows/package.yml'
    Assert-True (Test-Path -LiteralPath $pkgWorkflowPath -PathType Leaf) '.github/workflows/package.yml must exist'
    $pkgWorkflowText = [IO.File]::ReadAllText($pkgWorkflowPath, $utf8)
    $usesMatches = @([regex]::Matches($pkgWorkflowText, '(?m)^\s*-?\s*uses:\s*([^\s#]+)'))
    Assert-True ($usesMatches.Count -ge 5) "package.yml must reference at least 5 pinned actions; found $($usesMatches.Count)"
    foreach ($um in $usesMatches) {
        $actionRef = $um.Groups[1].Value
        Assert-True ($actionRef -match '^[^@]+@[0-9a-f]{40}$') "package.yml action must be pinned to a 40-char commit SHA: $actionRef"
    }
    Assert-True ($pkgWorkflowText -match '(?m)^permissions:\s*\r?\n\s+contents:\s*read\b') 'package.yml top-level permissions must be contents: read'
    Assert-True ($pkgWorkflowText -match '(?m)^\s+workflow_dispatch:') 'package.yml must support workflow_dispatch trigger'
    Assert-True ($pkgWorkflowText -match '(?m)^\s+pull_request:') 'package.yml must support pull_request trigger'
    Assert-True ($pkgWorkflowText -match '(?m)^\s+push:\s*\r?\n\s+tags:\s*\r?\n\s+-\s*''?v\*''?') 'package.yml must trigger on v* tag pushes'
    foreach ($reqPath in @(
        'src/Pal.Game/**',
        'src/Pal.Core/**',
        'global.json',
        'scripts/Get-Godot*.ps1',
        'scripts/Package-*.ps1',
        'scripts/pal/**',
        'pal.ps1',
        '.github/workflows/package.yml'
    )) {
        Assert-True ($pkgWorkflowText -match [regex]::Escape($reqPath)) "package.yml pull_request paths must include $reqPath"
    }
    Assert-True ($pkgWorkflowText -match 'runs-on:\s*windows-latest') 'package.yml build job must run on windows-latest'
    Assert-True ($pkgWorkflowText -match 'global-json-file:\s*global\.json') 'package.yml must setup .NET SDK from global.json'
    Assert-True ($pkgWorkflowText -match '\./pal\.ps1 godot install --platform win64') 'package.yml must invoke ./pal.ps1 godot install --platform win64'
    Assert-True ($pkgWorkflowText -match '\./pal\.ps1 godot locate --godot-path ') 'package.yml must verify cached Godot with --godot-path'
    Assert-True ($pkgWorkflowText -match '\./pal\.ps1 godot install-templates') 'package.yml must invoke ./pal.ps1 godot install-templates'
    Assert-True ($pkgWorkflowText -match '\./pal\.ps1 package win64') 'package.yml must invoke ./pal.ps1 package win64'
    Assert-True ($pkgWorkflowText -match 'actions/cache@') 'package.yml must cache Godot/templates/NuGet via actions/cache'
    Assert-True ($pkgWorkflowText -match 'SHA256SUMS\.txt' -and $pkgWorkflowText -match 'pck-manifest\.txt' -and $pkgWorkflowText -match 'win-x64-engine\.zip') 'package.yml must upload .zip, SHA256SUMS.txt, and pck-manifest.txt'
    Assert-True ($pkgWorkflowText -match 'v0\.0\.0-dev\.') 'package.yml must default non-tag version to v0.0.0-dev.<short-sha>'
    Assert-True ($pkgWorkflowText -match '(?m)^\s{2}release:\s*$') 'package.yml must define separate release job'
    Assert-True ($pkgWorkflowText -match "github\.event_name == 'push' && startsWith\(github\.ref, 'refs/tags/v'\)") 'release job must only run on v* tag pushes'
    Assert-True ($pkgWorkflowText -match 'contents:\s*write') 'release job must grant contents: write'
    Assert-True ($pkgWorkflowText -match 'gh release create') 'release job must publish via gh release create'
    Assert-True ($pkgWorkflowText -match '--generate-notes') 'release job must pass --generate-notes'
    Assert-True ($pkgWorkflowText -match '--prerelease') 'release job must mark hyphenated tags as prerelease'
    Assert-True ($pkgWorkflowText -match 'pal-assets\.pck' -and $pkgWorkflowText -match 'pal-audio\.pck' -and $pkgWorkflowText -match '\./pal\.ps1 assets pack') 'release notes header must include zero-copyright declaration and external .pck preparation steps'
    $selPkgWorkflow = Resolve-AffectedSelection -RepositoryRoot $repoRoot -ChangedFiles @('.github/workflows/package.yml')
    Assert-Equal 'full' $selPkgWorkflow.Mode '.github/workflows/package.yml must trigger full fallback in affected-map.psd1'
    Pass 'package.yml workflow SHA pinning, path filters, least-privilege release job, and front-door invocation'

    # Case 32: Worktree-level engine serial lock (dual worktree concurrent, same-worktree fail-closed, parent->child token re-entrancy) & L1 anomaly scanner
    $prevLockEnv = $env:PAL_ENGINE_LOCK_PATH
    $prevLockHeldEnv = $env:PAL_WORKTREE_LOCK_HELD_PATH
    $prevLockTokenEnv = $env:PAL_WORKTREE_LOCK_TOKEN
    $wtA = Join-Path $workDir 'wt-alpha'
    $wtB = Join-Path $workDir 'wt-beta'
    [void][IO.Directory]::CreateDirectory($wtA)
    [void][IO.Directory]::CreateDirectory($wtB)
    try {
        Remove-Item Env:PAL_ENGINE_LOCK_PATH -ErrorAction SilentlyContinue
        Remove-Item Env:PAL_WORKTREE_LOCK_HELD_PATH -ErrorAction SilentlyContinue
        Remove-Item Env:PAL_WORKTREE_LOCK_TOKEN -ErrorAction SilentlyContinue

        $keyA1 = Get-PalWorktreeLockKey -RepositoryRoot $wtA
        $keyA2 = Get-PalWorktreeLockKey -RepositoryRoot ($wtA + [IO.Path]::DirectorySeparatorChar)
        $keyB = Get-PalWorktreeLockKey -RepositoryRoot $wtB
        Assert-True ($keyA1 -match '^[0-9a-f]{16}$') "worktree lock key must be 16 lowercase hex chars; got: $keyA1"
        Assert-Equal $keyA1 $keyA2 'trailing separator must normalize to identical worktree lock key'
        if ($IsWindows) {
            $keyAUpper = Get-PalWorktreeLockKey -RepositoryRoot ($wtA.ToUpperInvariant().Replace('\', '/'))
            Assert-Equal $keyA1 $keyAUpper 'Windows case and slash differences must normalize to identical worktree lock key'
        }
        Assert-True ($keyA1 -ne $keyB) 'distinct worktree roots must produce distinct worktree lock keys'

        $lockPathA = Get-PalEngineLockPath -RepositoryRoot $wtA
        $lockPathB = Get-PalEngineLockPath -RepositoryRoot $wtB
        Assert-True ($lockPathA -ne $lockPathB) 'distinct worktree roots must map to distinct lock file paths'

        # Same-process re-entrancy succeeds and releases cleanly
        $reentrantVal = Invoke-WithPalEngineSerialLock -OwnerLabel 'outer-test' -RepositoryRoot $wtA -ScriptBlock {
            Invoke-WithPalEngineSerialLock -OwnerLabel 'inner-test' -RepositoryRoot $wtA -ScriptBlock { 'ok-reentrant' }
        }
        Assert-Equal 'ok-reentrant' $reentrantVal 'same-process re-entrant worktree lock must succeed'
        Assert-True (-not (Test-Path -LiteralPath "$lockPathA.owner.json")) 'owner metadata sidecar must be removed after lock release'

        $commonPathEsc = (Join-Path $repoRoot 'scripts/pal/PalCommon.psm1').Replace("'", "''")
        $independentScript = Join-Path $workDir 'try-lock-independent.ps1'
        [IO.File]::WriteAllText($independentScript, @"
param([string]`$Root)
Remove-Item Env:PAL_WORKTREE_LOCK_HELD_PATH -ErrorAction SilentlyContinue
Remove-Item Env:PAL_WORKTREE_LOCK_TOKEN -ErrorAction SilentlyContinue
Import-Module '$commonPathEsc' -Force
Enter-PalEngineSerialLock -OwnerLabel 'contender' -RepositoryRoot `$Root
Exit-PalEngineSerialLock
"@, $utf8)

        $inheritedScript = Join-Path $workDir 'try-lock-inherited.ps1'
        [IO.File]::WriteAllText($inheritedScript, @"
param([string]`$Root)
Import-Module '$commonPathEsc' -Force
Invoke-WithPalEngineSerialLock -OwnerLabel 'child-step' -RepositoryRoot `$Root -ScriptBlock { Write-Output 'child-ok' }
"@, $utf8)

        Invoke-WithPalEngineSerialLock -OwnerLabel 'holder-test' -RepositoryRoot $wtA -ScriptBlock {
            # Different worktree acquires concurrently without blocking
            $otherWtRes = Invoke-PowerShellScript -ScriptPath $independentScript -Arguments @('-Root', $wtB)
            Assert-Equal 0 $otherWtRes.ExitCode "second worktree must acquire its own lock concurrently; stderr=$($otherWtRes.StdErr)"

            # Independent process on SAME worktree fails closed with owner diagnostic metadata
            $contendRes = Invoke-PowerShellScript -ScriptPath $independentScript -Arguments @('-Root', $wtA)
            Assert-True ($contendRes.ExitCode -ne 0) 'independent contending process on same worktree must fail-closed'
            Assert-True ($contendRes.StdErr -match 'Worktree engine serial lock is already held' -and $contendRes.StdErr -match 'holder-test') "lock contention error must report sanitized owner; got: $($contendRes.StdErr)"

            # Child process inheriting parent token on SAME worktree succeeds without self-deadlock and preserves parent sidecar
            $childRes = Invoke-PowerShellScript -ScriptPath $inheritedScript -Arguments @('-Root', $wtA)
            Assert-Equal 0 $childRes.ExitCode "child process inheriting parent worktree lock token must succeed; stderr=$($childRes.StdErr)"
            Assert-True ($childRes.StdOut -match 'child-ok') 'child re-entrant lock must execute body'
            Assert-True (Test-Path -LiteralPath "$lockPathA.owner.json" -PathType Leaf) 'child exit must not delete parent owner sidecar'

            # Same-process nested acquisition on a DIFFERENT worktree fails closed without leaking or corrupting the held lock
            $nestedDiffErr = ''
            try {
                Invoke-WithPalEngineSerialLock -OwnerLabel 'nested-diff-wt' -RepositoryRoot $wtB -ScriptBlock { 'unreachable' } | Out-Null
            } catch {
                $nestedDiffErr = $_.Exception.Message
            }
            Assert-True ($nestedDiffErr -match 'already held in this process' -and $nestedDiffErr -match 'different lock path') "nested lock for different worktree must fail-closed; got: $nestedDiffErr"
            Assert-True (Test-Path -LiteralPath "$lockPathA.owner.json" -PathType Leaf) 'failed nested different-path lock must preserve outer owner sidecar'
            $contendAfterNested = Invoke-PowerShellScript -ScriptPath $independentScript -Arguments @('-Root', $wtA)
            Assert-True ($contendAfterNested.ExitCode -ne 0) 'outer lock must remain actively held after failed nested different-path acquisition'
            $otherWtAfterNested = Invoke-PowerShellScript -ScriptPath $independentScript -Arguments @('-Root', $wtB)
            Assert-Equal 0 $otherWtAfterNested.ExitCode "failed nested different-path acquisition must not leak lock on second worktree; stderr=$($otherWtAfterNested.StdErr)"
        }

        # After release, independent process on wtA can acquire cleanly
        $afterRelRes = Invoke-PowerShellScript -ScriptPath $independentScript -Arguments @('-Root', $wtA)
        Assert-Equal 0 $afterRelRes.ExitCode "independent process must acquire worktree lock after release; stderr=$($afterRelRes.StdErr)"

        # L1 engine/script anomaly scanner
        Assert-Equal 0 (@(Find-L1EngineLogAnomalies -LogText "PAL_GAME_READY:Core ready`nPassed! 10/10")).Count 'clean log must yield 0 L1 anomalies'
        $dirtyLog = "INFO ok`nERROR: SCRIPT ERROR: NullReferenceException`nShader compilation failed: pal_final_lut`nFailed loading resource: res://missing.tres`nWorldLoadFailureTerminal=true"
        $foundAnoms = @(Find-L1EngineLogAnomalies -LogText $dirtyLog)
        Assert-Equal 4 $foundAnoms.Count "dirty log must yield 4 L1 anomalies; got $($foundAnoms.Count)"
    } finally {
        if ($null -eq $prevLockEnv) { Remove-Item Env:PAL_ENGINE_LOCK_PATH -ErrorAction SilentlyContinue }
        else { $env:PAL_ENGINE_LOCK_PATH = $prevLockEnv }
        if ($null -eq $prevLockHeldEnv) { Remove-Item Env:PAL_WORKTREE_LOCK_HELD_PATH -ErrorAction SilentlyContinue }
        else { $env:PAL_WORKTREE_LOCK_HELD_PATH = $prevLockHeldEnv }
        if ($null -eq $prevLockTokenEnv) { Remove-Item Env:PAL_WORKTREE_LOCK_TOKEN -ErrorAction SilentlyContinue }
        else { $env:PAL_WORKTREE_LOCK_TOKEN = $prevLockTokenEnv }
    }
    Pass 'Worktree-level engine serial lock (concurrent dual worktree, same-worktree fail-closed, child token re-entrancy) and L1 anomaly scanner'

    # Case 33: M12-5 Reference Oracle out-of-repo boundary, serial lock, and L4ReviewContract schema/sanitization
    Import-Module (Join-Path $repoRoot 'scripts/pal/L4ReviewContract.psm1') -Force
    $oracleScript = Join-Path $repoRoot 'scripts/Compare-ReferenceOracle.ps1'
    $prevOracleDir = $env:PAL_REFERENCE_RUNNER_DIR
    $prevLockEnv33 = $env:PAL_ENGINE_LOCK_PATH
    $prevGpuPoolEnv33 = $env:PAL_GPU_SLOT_LOCK_DIR
    $prevOracleLockEnv33 = $env:PAL_ORACLE_LOCK_PATH
    try {
        $env:PAL_ENGINE_LOCK_PATH = Join-Path $workDir 'm12-oracle-test.lock'
        $env:PAL_GPU_SLOT_LOCK_DIR = Join-Path $workDir 'm12-gpu-pool'
        $env:PAL_ORACLE_LOCK_PATH = Join-Path $workDir 'm12-oracle-mutex.lock'
        # Unset PAL_REFERENCE_RUNNER_DIR -> fail-closed
        Remove-Item Env:PAL_REFERENCE_RUNNER_DIR -ErrorAction SilentlyContinue
        $unsetOracleRes = Invoke-PowerShellScript -ScriptPath $oracleScript -Arguments @('-Action', 'status', '-RepositoryRoot', $repoRoot)
        Assert-True ($unsetOracleRes.ExitCode -ne 0) 'Compare-ReferenceOracle without PAL_REFERENCE_RUNNER_DIR must fail-closed'

        # Pointing inside repo (reference/sdlpal) -> fail-closed!
        $env:PAL_REFERENCE_RUNNER_DIR = Join-Path $repoRoot 'reference/sdlpal'
        $inRepoOracleRes = Invoke-PowerShellScript -ScriptPath $oracleScript -Arguments @('-Action', 'status', '-RepositoryRoot', $repoRoot)
        Assert-True ($inRepoOracleRes.ExitCode -ne 0) 'Compare-ReferenceOracle pointing inside repository must fail-closed'
        Assert-True ($inRepoOracleRes.StdErr -match 'strictly OUTSIDE') "in-repo oracle error must state strictly OUTSIDE; got: $($inRepoOracleRes.StdErr)"

        # Valid out-of-repo temp dir -> succeeds with redacted output
        $fakeOracleDir = Join-Path $workDir 'fake-out-of-repo-oracle'
        [void][IO.Directory]::CreateDirectory($fakeOracleDir)
        $env:PAL_REFERENCE_RUNNER_DIR = $fakeOracleDir
        $okOracleRes = Invoke-PowerShellScript -ScriptPath $oracleScript -Arguments @('-Action', 'status', '-RepositoryRoot', $repoRoot)
        Assert-Equal 0 $okOracleRes.ExitCode "valid out-of-repo oracle status must exit 0; stderr=$($okOracleRes.StdErr)"
        Assert-True ($okOracleRes.StdOut -match 'outsideRepo=true') "oracle status must confirm outsideRepo=true; got: $($okOracleRes.StdOut)"

        # L4ReviewContract validation & sanitized Markdown rendering
        $validL4 = [pscustomobject]@{
            schemaVersion  = 1
            bundleManifest = '.artifacts/pal/run/diagnostic-bundle/checkpoint-manifest.json'
            commitSha      = 'abc1234'
            reviewedAtUtc  = '2026-12-03T00:00:00Z'
            anchorsChecked = @(
                [pscustomobject]@{ anchorId = 'S0/01-inn'; segment = 'S0'; visual = 'pass'; state = 'pass'; audio = 'pass'; verdict = 'pass' }
            )
            findings       = @(
                [pscustomobject]@{ id = 'F-01'; checkpointId = 'S1/02-town'; severity = 'P2'; oracleArbitrated = $true; summary = '1px shadow alignment variance' }
            )
            summary        = [pscustomobject]@{ p0Count = 0; p1Count = 0; p2Count = 1; exemptCount = 0; p0P1Zeroed = $true }
        }
        $l4Check = Test-L4ReviewReport -Report $validL4
        Assert-True $l4Check.valid "valid L4 review report must pass validation: $($l4Check.errors -join '; ')"
        $l4Md = Format-L4ReviewMarkdown -Report $validL4
        Assert-True ($l4Md -match 'P0=0, P1=0, P2=1, Exempt=0' -and $l4Md -match 'P0/P1 Zeroed\*\*: YES') 'L4 markdown must render sanitized severity counts'

        # Invalid severity & private path must fail validation
        $badL4 = [pscustomobject]@{
            schemaVersion  = 1
            bundleManifest = 'C:\Users\secret\manifest.json'
            commitSha      = 'abc1234'
            reviewedAtUtc  = '2026-12-03T00:00:00Z'
            anchorsChecked = @()
            findings       = @([pscustomobject]@{ id = 'F-99'; checkpointId = 'S0/x'; severity = 'CRITICAL'; oracleArbitrated = $false; summary = 'bad' })
            summary        = [pscustomobject]@{ p0Count = 0; p1Count = 0; p2Count = 0; exemptCount = 0; p0P1Zeroed = $true }
        }
        $badCheck = Test-L4ReviewReport -Report $badL4
        Assert-True (-not $badCheck.valid) 'L4 report with private path or invalid severity must fail validation'
    } finally {
        if ($null -eq $prevOracleDir) { Remove-Item Env:PAL_REFERENCE_RUNNER_DIR -ErrorAction SilentlyContinue }
        else { $env:PAL_REFERENCE_RUNNER_DIR = $prevOracleDir }
        if ($null -eq $prevLockEnv33) { Remove-Item Env:PAL_ENGINE_LOCK_PATH -ErrorAction SilentlyContinue }
        else { $env:PAL_ENGINE_LOCK_PATH = $prevLockEnv33 }
        if ($null -eq $prevGpuPoolEnv33) { Remove-Item Env:PAL_GPU_SLOT_LOCK_DIR -ErrorAction SilentlyContinue }
        else { $env:PAL_GPU_SLOT_LOCK_DIR = $prevGpuPoolEnv33 }
        if ($null -eq $prevOracleLockEnv33) { Remove-Item Env:PAL_ORACLE_LOCK_PATH -ErrorAction SilentlyContinue }
        else { $env:PAL_ORACLE_LOCK_PATH = $prevOracleLockEnv33 }
    }
    Pass 'M12-5 out-of-repo Reference Oracle boundary, serial lock, and L4ReviewContract validation'

    # Case 34-M14-8: M14-8 Layer A assets audit (--scope full|default), sanitization, fail-closed, and prepare --scope full auto-audit hook
    Assert-True ($helpRes.StdOut -match 'audit\s+Layer A local real-asset closure audit') 'help output must document assets audit'
    Assert-True ($palText -match 'if \(\$info\.Scope -eq ''full''\)\s*\{[\s\S]*?Invoke-AssetsAudit') 'assets prepare --scope full must automatically invoke Invoke-AssetsAudit'

    $badAuditScopeOut = Join-Path $workDir 'assets-audit-bad-scope'
    $badAuditScopeRes = Invoke-Pal @('assets', 'audit', '--scope', 'bogus', '--out', $badAuditScopeOut)
    Assert-Equal 1 $badAuditScopeRes.ExitCode 'assets audit --scope bogus must exit 1'
    Assert-True ($badAuditScopeRes.StdErr -match 'Unsupported T3 assets scope') "invalid audit --scope must report unsupported scope; got: $($badAuditScopeRes.StdErr)"

    $prevRawAudit = $env:PAL_RAW_DATA_DIR
    $prevCacheAudit = $env:PAL_CACHE_DIR
    try {
        Remove-Item Env:PAL_RAW_DATA_DIR -ErrorAction SilentlyContinue
        $noRawAuditOut = Join-Path $workDir 'assets-audit-no-raw'
        $noRawAuditRes = Invoke-Pal @('assets', 'audit', '--out', $noRawAuditOut)
        Assert-Equal 1 $noRawAuditRes.ExitCode 'assets audit without PAL_RAW_DATA_DIR must exit 1'
        Assert-True ($noRawAuditRes.StdErr -match 'PAL_RAW_DATA_DIR') "unset PAL_RAW_DATA_DIR audit error must mention PAL_RAW_DATA_DIR; got: $($noRawAuditRes.StdErr)"

        # Build synthetic 15-MKF raw directory + prepared cache for both default and full scopes
        function Write-SynthMkf {
            param([string]$Dir, [string]$Name, [object[]]$Chunks)
            $ms = [IO.MemoryStream]::new()
            $headerBytes = [uint32](($Chunks.Count + 1) * 4)
            $offset = $headerBytes
            $buf = [byte[]]::new(4)
            [Buffers.Binary.BinaryPrimitives]::WriteUInt32LittleEndian($buf, $offset)
            $ms.Write($buf, 0, 4)
            foreach ($c in $Chunks) {
                $bytes = [byte[]]$c
                $offset = [uint32]($offset + $bytes.Length)
                [Buffers.Binary.BinaryPrimitives]::WriteUInt32LittleEndian($buf, $offset)
                $ms.Write($buf, 0, 4)
            }
            foreach ($c in $Chunks) {
                $bytes = [byte[]]$c
                if ($bytes.Length -gt 0) { $ms.Write($bytes, 0, $bytes.Length) }
            }
            [IO.File]::WriteAllBytes((Join-Path $Dir $Name), $ms.ToArray())
            $ms.Dispose()
        }

        $auditRaw = Join-Path $workDir 'secret-audit-raw-dir'
        $auditCacheRoot = Join-Path $workDir 'secret-audit-cache-root'
        [void][IO.Directory]::CreateDirectory($auditRaw)
        [void][IO.Directory]::CreateDirectory($auditCacheRoot)

        function Write-U16 {
            param([byte[]]$Buffer, [int]$Offset, [uint16]$Value)
            $Buffer[$Offset] = [byte]($Value -band 0xFF)
            $Buffer[$Offset + 1] = [byte](($Value -shr 8) -band 0xFF)
        }

        $evObj = [byte[]]::new(32)
        Write-U16 $evObj 16 10
        $scenes = [byte[]]::new(24)
        Write-U16 $scenes 0 1
        Write-U16 $scenes 8 2
        Write-U16 $scenes 14 1
        Write-U16 $scenes 22 1
        $objs = [byte[]]::new(15 * 14)
        $scripts = [byte[]]::new(16)
        Write-U16 $scripts 0 0x0099
        Write-U16 $scripts 2 1
        Write-U16 $scripts 4 50
        Write-U16 $scripts 8 0x0034
        Write-SynthMkf -Dir $auditRaw -Name 'SSS.MKF' -Chunks @($evObj, $scenes, $objs, [byte[]]@(1, 2), $scripts)

        $roles = [byte[]]::new(900)
        for ($r = 0; $r -lt 6; $r++) {
            Write-U16 $roles ((1 * 6 + $r) * 2) ([uint16]$r)
            Write-U16 $roles ((2 * 6 + $r) * 2) ([uint16]($r + 1))
        }
        $empty = [byte[]]@()
        $one = [byte[]]@(1)
        Write-SynthMkf -Dir $auditRaw -Name 'DATA.MKF' -Chunks @(
            [byte[]]::new(18), [byte[]]::new(70), [byte[]]::new(10), $roles,
            [byte[]]::new(32), [byte[]]::new(12), [byte[]]::new(20),
            $empty, $empty, [byte[]]@(1, 2), [byte[]]@(1, 2, 3, 4),
            [byte[]]::new(40), [byte[]]@(1, 2), [byte[]]::new(100), [byte[]]::new(200)
        )
        Write-SynthMkf -Dir $auditRaw -Name 'PAT.MKF' -Chunks @($one, $empty, $empty, $empty, $empty, $empty, $empty, $empty, $empty)
        Write-SynthMkf -Dir $auditRaw -Name 'RNG.MKF' -Chunks @($empty, $empty, $empty, $empty, $empty, $empty, $empty, $empty, $empty, $empty, $empty, $empty)
        $mapChunks = @(for ($i = 0; $i -le 50; $i++) { if ($i -in @(1, 2, 50)) { $one } else { $empty } })
        Write-SynthMkf -Dir $auditRaw -Name 'MAP.MKF' -Chunks $mapChunks
        Write-SynthMkf -Dir $auditRaw -Name 'GOP.MKF' -Chunks $mapChunks
        $mgoChunks = @(for ($i = 0; $i -le 11; $i++) { if ($i -in @(1, 2, 3, 4, 5, 6, 10)) { $one } else { $empty } })
        Write-SynthMkf -Dir $auditRaw -Name 'MGO.MKF' -Chunks $mgoChunks
        Write-SynthMkf -Dir $auditRaw -Name 'ABC.MKF' -Chunks @($empty)
        Write-SynthMkf -Dir $auditRaw -Name 'F.MKF' -Chunks @($one, $one, $one, $one, $one, $one)
        Write-SynthMkf -Dir $auditRaw -Name 'FIRE.MKF' -Chunks @($empty)
        Write-SynthMkf -Dir $auditRaw -Name 'BALL.MKF' -Chunks @($empty)
        Write-SynthMkf -Dir $auditRaw -Name 'FBP.MKF' -Chunks @($one, $empty, $one)
        Write-SynthMkf -Dir $auditRaw -Name 'RGM.MKF' -Chunks @($empty)
        Write-SynthMkf -Dir $auditRaw -Name 'MUS.MKF' -Chunks @($empty)
        Write-SynthMkf -Dir $auditRaw -Name 'SOUNDS.MKF' -Chunks @($empty)
        [IO.File]::WriteAllText((Join-Path $auditRaw 'm_chs.slf'), "[BEGIN MESSAGE]`n[END MESSAGE]`n", $utf8)
        [IO.File]::WriteAllText((Join-Path $auditRaw 'm_eng.slf'), "[BEGIN MESSAGE]`n[END MESSAGE]`n", $utf8)

        $env:PAL_RAW_DATA_DIR = $auditRaw
        $env:PAL_CACHE_DIR = $auditCacheRoot

        # Unprepared cache -> fail-closed prompting ./pal.ps1 assets prepare --scope full
        $unprepAuditOut = Join-Path $workDir 'assets-audit-unprepared'
        $unprepAuditRes = Invoke-Pal @('assets', 'audit', '--out', $unprepAuditOut)
        Assert-Equal 1 $unprepAuditRes.ExitCode 'assets audit with unprepared cache must exit 1'
        Assert-True ($unprepAuditRes.StdErr -match '\./pal\.ps1 assets prepare --scope full') "unprepared audit error must prompt prepare --scope full; got: $($unprepAuditRes.StdErr)"

        # Populate synthetic prepared cache for default scope (hardcoded baseline only) and full scope
        $defAuditInfo = Get-T3CacheInfo -RepositoryRoot $repoRoot -Scope 'default'
        $fullAuditInfo = Get-T3CacheInfo -RepositoryRoot $repoRoot -Scope 'full'
        function Seed-AuditPreparedDir {
            param([string]$Dir, [bool]$IncludeFull)
            [void][IO.Directory]::CreateDirectory($Dir)
            [IO.File]::WriteAllText((Join-Path $Dir 'cache-manifest.json'), "{}`n", $utf8)
            $files = @(
                'World/Palettes/Palette-0.tres',
                'Cutscenes/Fbp/fbp_0000.res',
                'Cutscenes/Fbp/fbp_0002.res',
                'UiSprite/Sprites/9.res',
                'EffectSprite/Sprites/10.res',
                'Dialogue/Dialogue/Prompt-00.tres',
                'FighterSprites/Sprites/0.res',
                'FighterSprites/Sprites/1.res',
                'FighterSprites/Sprites/2.res',
                'FighterSprites/Sprites/3.res',
                'FighterSprites/Sprites/4.res',
                'FighterSprites/Sprites/5.res'
            )
            if ($IncludeFull) {
                $files += @(
                    'World/Maps/Map-1.tres', 'World/Maps/Map-2.tres', 'World/Maps/Map-50.tres',
                    'World/Sprites/Sprite-1.tres', 'World/Sprites/Sprite-2.tres', 'World/Sprites/Sprite-3.tres',
                    'World/Sprites/Sprite-4.tres', 'World/Sprites/Sprite-5.tres', 'World/Sprites/Sprite-6.tres',
                    'World/Sprites/Sprite-10.tres'
                )
            }
            foreach ($rel in $files) {
                $p = Join-Path $Dir $rel
                [void][IO.Directory]::CreateDirectory((Split-Path $p -Parent))
                [IO.File]::WriteAllText($p, "stub`n", $utf8)
            }
            if ($IncludeFull) {
                $cd = Join-Path $Dir 'CampaignData/PalCampaignData.tres'
                [void][IO.Directory]::CreateDirectory((Split-Path $cd -Parent))
                [IO.File]::WriteAllText($cd, "[gd_resource type=`"Resource`" format=3]`nStoreId = 0`n", $utf8)
            }
        }

        Seed-AuditPreparedDir -Dir $defAuditInfo.AssetsDir -IncludeFull:$false
        Seed-AuditPreparedDir -Dir $fullAuditInfo.AssetsDir -IncludeFull:$true

        $defAuditOut = Join-Path $workDir 'assets-audit-default-ok'
        $defAuditRes = Invoke-Pal @('assets', 'audit', '--scope', 'default', '--json', '--out', $defAuditOut)
        Assert-Equal 0 $defAuditRes.ExitCode "assets audit --scope default --json must exit 0; stderr=$($defAuditRes.StdErr)"
        Assert-True ($defAuditRes.StdOut -notmatch 'secret-audit-raw-dir' -and $defAuditRes.StdOut -notmatch 'secret-audit-cache-root') 'assets audit --json must not leak private paths'
        $defAuditObj = $defAuditRes.StdOut | ConvertFrom-Json
        Assert-Equal 2 ([int]$defAuditObj.formatVersion) 'assets audit must emit formatVersion 2'
        Assert-Equal 'default' ([string]$defAuditObj.scope) 'assets audit --scope default must report default scope'
        Assert-True ([bool]$defAuditObj.passed) 'assets audit --scope default must pass on complete hardcoded baseline'

        $fullAuditOut = Join-Path $workDir 'assets-audit-full-ok'
        $fullAuditRes = Invoke-Pal @('assets', 'audit', '--scope', 'full', '--json', '--out', $fullAuditOut)
        Assert-Equal 0 $fullAuditRes.ExitCode "assets audit --scope full --json must exit 0; stderr=$($fullAuditRes.StdErr)"
        $fullAuditObj = $fullAuditRes.StdOut | ConvertFrom-Json
        Assert-Equal 2 ([int]$fullAuditObj.formatVersion) 'assets audit full must emit formatVersion 2'
        Assert-Equal 'full' ([string]$fullAuditObj.scope) 'assets audit --scope full must report full scope'
        Assert-True ([bool]$fullAuditObj.passed) 'assets audit --scope full must pass on complete closure'

        # Unregistered MKF in PAL_RAW_DATA_DIR -> fail-closed
        Write-SynthMkf -Dir $auditRaw -Name 'EXTRA.MKF' -Chunks @($one)
        $rogueAuditOut = Join-Path $workDir 'assets-audit-rogue'
        $rogueAuditRes = Invoke-Pal @('assets', 'audit', '--scope', 'default', '--out', $rogueAuditOut)
        Assert-Equal 1 $rogueAuditRes.ExitCode 'assets audit with unregistered MKF must fail-closed with exit 1'
    } finally {
        if ($null -eq $prevRawAudit) { Remove-Item Env:PAL_RAW_DATA_DIR -ErrorAction SilentlyContinue }
        else { $env:PAL_RAW_DATA_DIR = $prevRawAudit }
        if ($null -eq $prevCacheAudit) { Remove-Item Env:PAL_CACHE_DIR -ErrorAction SilentlyContinue }
        else { $env:PAL_CACHE_DIR = $prevCacheAudit }
    }
    Pass 'M14-8 assets audit (--scope full|default), sanitization, fail-closed, and prepare --scope full auto-audit hook'

    # Case 34: Global shared cache write lock (exclusive on write contention; T3 cache-hit read-only path does NOT acquire write lock)
    $prevCacheLockEnv = $env:PAL_CACHE_WRITE_LOCK_PATH
    $prevCacheLockHeldEnv = $env:PAL_CACHE_WRITE_LOCK_HELD_PATH
    $prevCacheLockTokenEnv = $env:PAL_CACHE_WRITE_LOCK_TOKEN
    $prevRaw34 = $env:PAL_RAW_DATA_DIR
    $prevCache34 = $env:PAL_CACHE_DIR
    $testCacheLockPath = Join-Path $workDir 'shared-cache-write-test.lock'
    try {
        Remove-Item Env:PAL_CACHE_WRITE_LOCK_PATH -ErrorAction SilentlyContinue
        Remove-Item Env:PAL_CACHE_WRITE_LOCK_HELD_PATH -ErrorAction SilentlyContinue
        Remove-Item Env:PAL_CACHE_WRITE_LOCK_TOKEN -ErrorAction SilentlyContinue
        $defaultCacheLockPath = Get-PalSharedCacheWriteLockPath
        Assert-True ($defaultCacheLockPath -match 'godot-pal-shared-cache-write\.lock$') "default shared cache write lock path unexpected: $defaultCacheLockPath"

        $env:PAL_CACHE_WRITE_LOCK_PATH = $testCacheLockPath
        Assert-Equal ([IO.Path]::GetFullPath($testCacheLockPath)) (Get-PalSharedCacheWriteLockPath) 'PAL_CACHE_WRITE_LOCK_PATH override must take effect'

        $reentrantCacheVal = Invoke-WithPalSharedCacheWriteLock -OwnerLabel 'cache-outer' -ScriptBlock {
            Invoke-WithPalSharedCacheWriteLock -OwnerLabel 'cache-inner' -ScriptBlock { 'cache-ok' }
        }
        Assert-Equal 'cache-ok' $reentrantCacheVal 'same-process re-entrant shared cache write lock must succeed'
        Assert-True (-not (Test-Path -LiteralPath "$testCacheLockPath.owner.json")) 'shared cache write lock sidecar must be cleaned on release'

        $commonPathEsc34 = (Join-Path $repoRoot 'scripts/pal/PalCommon.psm1').Replace("'", "''")
        $t3PathEsc34 = (Join-Path $repoRoot 'scripts/pal/T3Assets.psm1').Replace("'", "''")
        $cacheContendScript = Join-Path $workDir 'try-cache-lock.ps1'
        [IO.File]::WriteAllText($cacheContendScript, @"
Remove-Item Env:PAL_CACHE_WRITE_LOCK_HELD_PATH -ErrorAction SilentlyContinue
Remove-Item Env:PAL_CACHE_WRITE_LOCK_TOKEN -ErrorAction SilentlyContinue
Import-Module '$commonPathEsc34' -Force
Enter-PalSharedCacheWriteLock -OwnerLabel 'cache-contender'
Exit-PalSharedCacheWriteLock
"@, $utf8)

        # Build a synthetic T3 raw + pre-populated cache + fake worktree to verify cache-hit skips write lock & cache-miss enforces it
        $fakeRaw34 = Join-Path $workDir 'fake-raw-34'
        $fakeCache34 = Join-Path $workDir 'fake-cache-34'
        $fakeWt34 = Join-Path $workDir 'fake-wt-34'
        [void][IO.Directory]::CreateDirectory($fakeRaw34)
        [void][IO.Directory]::CreateDirectory($fakeCache34)
        [void][IO.Directory]::CreateDirectory((Join-Path $fakeWt34 'src/Pal.Game/Assets'))
        foreach ($arch in @('sss.mkf', 'data.mkf', 'map.mkf', 'gop.mkf', 'mgo.mkf', 'pat.mkf', 'rgm.mkf', 'm_chs.slf', 'm_eng.slf', 'mus.mkf', 'sounds.mkf')) {
            [IO.File]::WriteAllText((Join-Path $fakeRaw34 $arch), "dummy-$arch", $utf8)
        }
        $env:PAL_RAW_DATA_DIR = $fakeRaw34
        $env:PAL_CACHE_DIR = $fakeCache34

        $scopeInfo34 = Resolve-T3PrepareScope -Scope 'default'
        $rawMap34 = Get-T3RawArchiveMap -RawDataDir $fakeRaw34
        $cacheInfo34 = Get-T3CacheInfo -RepositoryRoot $fakeWt34 -Scope 'default' -RequireRawData
        $plan34 = Get-T3SubdomainPlan -ScopeInfo $scopeInfo34 -RawFileHashes $rawMap34
        [void][IO.Directory]::CreateDirectory((Join-Path $cacheInfo34.AssetsDir '.stamps'))
        [IO.File]::WriteAllText((Join-Path $cacheInfo34.AssetsDir 'cache-manifest.json'), '{"formatVersion":4}', $utf8)
        foreach ($sd in $plan34) {
            $markerRels = [Collections.Generic.List[string]]::new()
            if (-not [string]::IsNullOrWhiteSpace($sd.MarkerRelPath)) {
                $markerRels.Add([string]$sd.MarkerRelPath)
            }
            if ($sd.Contains('RequiredMarkerRelPaths') -and $null -ne $sd.RequiredMarkerRelPaths) {
                foreach ($reqRel in @($sd.RequiredMarkerRelPaths)) {
                    if (-not [string]::IsNullOrWhiteSpace($reqRel)) {
                        $markerRels.Add([string]$reqRel)
                    }
                }
            }
            foreach ($rel in $markerRels) {
                $mFull = Join-Path $cacheInfo34.AssetsDir $rel
                if ($rel -match '\.[A-Za-z0-9]+$') {
                    [void][IO.Directory]::CreateDirectory((Split-Path -Path $mFull -Parent))
                    [IO.File]::WriteAllText($mFull, 'marker', $utf8)
                } else {
                    [void][IO.Directory]::CreateDirectory($mFull)
                }
            }
            $stampJson = (@{ name = $sd.Name; subdir = $sd.Subdir; hash = $sd.Hash; updatedAtUtc = '2026-12-07T00:00:00Z' } | ConvertTo-Json -Compress) + "`n"
            [IO.File]::WriteAllText((Join-Path (Join-Path $cacheInfo34.AssetsDir '.stamps') "$($sd.Name).json"), $stampJson, $utf8)
        }

        $t3InitScript = Join-Path $workDir 'try-t3-init.ps1'
        [IO.File]::WriteAllText($t3InitScript, @"
param([string]`$Root)
Remove-Item Env:PAL_CACHE_WRITE_LOCK_HELD_PATH -ErrorAction SilentlyContinue
Remove-Item Env:PAL_CACHE_WRITE_LOCK_TOKEN -ErrorAction SilentlyContinue
Import-Module '$commonPathEsc34' -Force
Import-Module '$t3PathEsc34' -Force
`$res = Initialize-T3Assets -RepositoryRoot `$Root -Scope 'default'
Write-Output ("preparedNow=" + `$res.PreparedNow)
"@, $utf8)

        Invoke-WithPalSharedCacheWriteLock -OwnerLabel 'cache-writer-test' -ScriptBlock {
            # Independent cache writer contends and fails closed
            $cRes = Invoke-PowerShellScript -ScriptPath $cacheContendScript -Arguments @()
            Assert-True ($cRes.ExitCode -ne 0) 'contending cache writer must fail-closed when shared cache write lock is held'
            Assert-True ($cRes.StdErr -match 'Global shared cache write lock is already held' -and $cRes.StdErr -match 'cache-writer-test') "cache write lock error must report owner; got: $($cRes.StdErr)"

            # Cache-HIT read-only Initialize-T3Assets MUST succeed without acquiring the write lock!
            $hitRes = Invoke-PowerShellScript -ScriptPath $t3InitScript -Arguments @('-Root', $fakeWt34)
            Assert-Equal 0 $hitRes.ExitCode "cache-hit Initialize-T3Assets must not acquire shared cache write lock; stderr=$($hitRes.StdErr)"
            Assert-True ($hitRes.StdOut -match 'preparedNow=False') "cache-hit Initialize-T3Assets must report preparedNow=False; got: $($hitRes.StdOut)"

            # Remove one stamp to force a cache-MISS -> MUST fail closed on shared cache write lock before building/launching Godot!
            Remove-Item -LiteralPath (Join-Path (Join-Path $cacheInfo34.AssetsDir '.stamps') 'world.json') -Force
            $missRes = Invoke-PowerShellScript -ScriptPath $t3InitScript -Arguments @('-Root', $fakeWt34)
            Assert-True ($missRes.ExitCode -ne 0) 'cache-miss Initialize-T3Assets must fail-closed when shared cache write lock is held'
            Assert-True ($missRes.StdErr -match 'Global shared cache write lock is already held' -and $missRes.StdErr -match 'cache-writer-test') "cache-miss must report shared cache write lock contention; got: $($missRes.StdErr)"
        }
    } finally {
        if ($null -eq $prevCacheLockEnv) { Remove-Item Env:PAL_CACHE_WRITE_LOCK_PATH -ErrorAction SilentlyContinue }
        else { $env:PAL_CACHE_WRITE_LOCK_PATH = $prevCacheLockEnv }
        if ($null -eq $prevCacheLockHeldEnv) { Remove-Item Env:PAL_CACHE_WRITE_LOCK_HELD_PATH -ErrorAction SilentlyContinue }
        else { $env:PAL_CACHE_WRITE_LOCK_HELD_PATH = $prevCacheLockHeldEnv }
        if ($null -eq $prevCacheLockTokenEnv) { Remove-Item Env:PAL_CACHE_WRITE_LOCK_TOKEN -ErrorAction SilentlyContinue }
        else { $env:PAL_CACHE_WRITE_LOCK_TOKEN = $prevCacheLockTokenEnv }
        if ($null -eq $prevRaw34) { Remove-Item Env:PAL_RAW_DATA_DIR -ErrorAction SilentlyContinue }
        else { $env:PAL_RAW_DATA_DIR = $prevRaw34 }
        if ($null -eq $prevCache34) { Remove-Item Env:PAL_CACHE_DIR -ErrorAction SilentlyContinue }
        else { $env:PAL_CACHE_DIR = $prevCache34 }
    }
    Pass 'Global shared cache write lock (exclusive on miss/write, skipped on T3 cache-hit read-only path)'

    # Case 35: Process-level user:// & shader cache env isolation with pre-redirection pinning & export template linking
    $wtIso = Join-Path $workDir 'wt-iso-35'
    $fakeGodotDir35 = Join-Path $workDir 'fake-godot-35'
    $fakeGodotExe35 = Join-Path $fakeGodotDir35 'godot-mono.console.exe'
    $fakeRawDir35 = Join-Path $workDir 'fake-raw-35'
    $fakeHostTpl35 = Join-Path $workDir 'fake-host-templates-35/4.7.2.stable.mono'
    [void][IO.Directory]::CreateDirectory($wtIso)
    [void][IO.Directory]::CreateDirectory($fakeGodotDir35)
    [void][IO.Directory]::CreateDirectory($fakeRawDir35)
    [void][IO.Directory]::CreateDirectory($fakeHostTpl35)
    [IO.File]::WriteAllText($fakeGodotExe35, 'fake-godot', $utf8)
    [IO.File]::WriteAllText((Join-Path $fakeHostTpl35 'version.txt'), "4.7.2.stable.mono`n", $utf8)

    $prevEnv35 = @{}
    foreach ($k in @('PAL_RAW_DATA_DIR', 'PAL_CACHE_DIR', 'GODOT_BIN', 'PAL_TEST_GODOT', 'APPDATA', 'LOCALAPPDATA', 'XDG_DATA_HOME', 'XDG_CONFIG_HOME', 'XDG_CACHE_HOME')) {
        $prevEnv35[$k] = [Environment]::GetEnvironmentVariable($k)
    }
    try {
        $env:PAL_RAW_DATA_DIR = $fakeRawDir35
        Remove-Item Env:PAL_CACHE_DIR -ErrorAction SilentlyContinue
        $expectedPinnedCache = Get-T3CacheRoot
        $isoBase = [IO.Path]::GetFullPath((Join-Path $wtIso '.artifacts/pal/user-home'))

        $isoMap = Get-PalIsolatedUserEnv -RepositoryRoot $wtIso -GodotExe $fakeGodotExe35 -LinkExportTemplates -ExplicitExportTemplatesDir $fakeHostTpl35
        Assert-Equal ([IO.Path]::GetFullPath($fakeRawDir35)) $isoMap['PAL_RAW_DATA_DIR'] 'PAL_RAW_DATA_DIR must be pinned before user:// redirection'
        Assert-Equal $expectedPinnedCache $isoMap['PAL_CACHE_DIR'] 'PAL_CACHE_DIR must be pinned to pre-redirection shared cache root'
        Assert-Equal ([IO.Path]::GetFullPath($fakeGodotExe35)) $isoMap['GODOT_BIN'] 'GODOT_BIN must be pinned'
        Assert-Equal ([IO.Path]::GetFullPath($fakeGodotExe35)) $isoMap['PAL_TEST_GODOT'] 'PAL_TEST_GODOT must be pinned'
        foreach ($envKey in @('APPDATA', 'LOCALAPPDATA', 'XDG_DATA_HOME', 'XDG_CONFIG_HOME', 'XDG_CACHE_HOME')) {
            Assert-True ($isoMap.Contains($envKey)) "isolated env map must define $envKey"
            Assert-True ($isoMap[$envKey].StartsWith($isoBase, [StringComparison]::OrdinalIgnoreCase)) "$envKey must reside under worktree .artifacts/pal/user-home; got: $($isoMap[$envKey])"
            Assert-True (Test-Path -LiteralPath $isoMap[$envKey] -PathType Container) "$envKey target directory must be created"
        }
        $linkedTplCheck = if ($IsWindows) {
            Join-Path $isoMap['APPDATA'] 'Godot/export_templates/4.7.2.stable.mono/version.txt'
        } else {
            Join-Path $isoMap['XDG_DATA_HOME'] 'godot/export_templates/4.7.2.stable.mono/version.txt'
        }
        Assert-True (Test-Path -LiteralPath $linkedTplCheck -PathType Leaf) "isolated user dir must expose linked export templates at $linkedTplCheck"

        # Child process spawned inside Invoke-WithPalIsolatedUserEnv observes isolated user:// vars and pinned cache/raw/godot vars
        $probeEnvScript = Join-Path $workDir 'probe-iso-env.ps1'
        [IO.File]::WriteAllText($probeEnvScript, @'
$out = [ordered]@{
    APPDATA         = $env:APPDATA
    LOCALAPPDATA    = $env:LOCALAPPDATA
    XDG_DATA_HOME   = $env:XDG_DATA_HOME
    XDG_CONFIG_HOME = $env:XDG_CONFIG_HOME
    XDG_CACHE_HOME  = $env:XDG_CACHE_HOME
    PAL_CACHE_DIR   = $env:PAL_CACHE_DIR
    PAL_RAW_DATA_DIR = $env:PAL_RAW_DATA_DIR
    GODOT_BIN       = $env:GODOT_BIN
}
Write-Output ($out | ConvertTo-Json -Compress)
'@, $utf8)
        $childOut = Invoke-WithPalIsolatedUserEnv -RepositoryRoot $wtIso -GodotExe $fakeGodotExe35 -ScriptBlock {
            $r = Invoke-PowerShellScript -ScriptPath $probeEnvScript -Arguments @()
            Assert-Equal 0 $r.ExitCode "child env probe must exit 0; stderr=$($r.StdErr)"
            return ($r.StdOut.Trim() | ConvertFrom-Json)
        }
        Assert-Equal $expectedPinnedCache ([string]$childOut.PAL_CACHE_DIR) 'child process must inherit pinned PAL_CACHE_DIR'
        Assert-Equal ([IO.Path]::GetFullPath($fakeRawDir35)) ([string]$childOut.PAL_RAW_DATA_DIR) 'child process must inherit pinned PAL_RAW_DATA_DIR'
        Assert-Equal ([IO.Path]::GetFullPath($fakeGodotExe35)) ([string]$childOut.GODOT_BIN) 'child process must inherit pinned GODOT_BIN'
        Assert-True (([string]$childOut.APPDATA).StartsWith($isoBase, [StringComparison]::OrdinalIgnoreCase)) 'child APPDATA must be isolated inside worktree'
        Assert-True (([string]$childOut.XDG_CACHE_HOME).StartsWith($isoBase, [StringComparison]::OrdinalIgnoreCase)) 'child XDG_CACHE_HOME must be isolated inside worktree'

        # Parent env must be restored cleanly after Invoke-WithPalIsolatedUserEnv exits
        Assert-Equal $null ([Environment]::GetEnvironmentVariable('PAL_CACHE_DIR')) 'parent PAL_CACHE_DIR must be restored to unset after scoped isolation'
        Assert-Equal $prevEnv35['APPDATA'] ([Environment]::GetEnvironmentVariable('APPDATA')) 'parent APPDATA must be restored after scoped isolation'

        # Set-PalDirectoryLink cleanly updates link targets and replaces dangling links without throwing
        $linkTgt1 = Join-Path $workDir 'dirlink-tgt-1'
        $linkTgt2 = Join-Path $workDir 'dirlink-tgt-2'
        $linkPath35 = Join-Path $workDir 'dirlink-node'
        [void][IO.Directory]::CreateDirectory($linkTgt1)
        [void][IO.Directory]::CreateDirectory($linkTgt2)
        [IO.File]::WriteAllText((Join-Path $linkTgt1 'marker.txt'), 'v1', $utf8)
        [IO.File]::WriteAllText((Join-Path $linkTgt2 'marker.txt'), 'v2', $utf8)
        Set-PalDirectoryLink -LinkPath $linkPath35 -TargetPath $linkTgt1
        Assert-Equal 'v1' ([IO.File]::ReadAllText((Join-Path $linkPath35 'marker.txt'), $utf8)) 'Set-PalDirectoryLink must link to initial target'
        Set-PalDirectoryLink -LinkPath $linkPath35 -TargetPath $linkTgt2
        Assert-Equal 'v2' ([IO.File]::ReadAllText((Join-Path $linkPath35 'marker.txt'), $utf8)) 'Set-PalDirectoryLink must retarget existing link'
        Remove-Item -LiteralPath $linkTgt2 -Recurse -Force
        Set-PalDirectoryLink -LinkPath $linkPath35 -TargetPath $linkTgt1
        Assert-Equal 'v1' ([IO.File]::ReadAllText((Join-Path $linkPath35 'marker.txt'), $utf8)) 'Set-PalDirectoryLink must cleanly replace a dangling link'
    } finally {
        foreach ($k in $prevEnv35.Keys) {
            if ($null -eq $prevEnv35[$k]) { Remove-Item -LiteralPath "Env:$k" -ErrorAction SilentlyContinue }
            else { Set-Item -LiteralPath "Env:$k" -Value $prevEnv35[$k] }
        }
    }
    Pass 'Process-level user:// and shader cache env isolation with pre-redirection pinning and export template linking'

    # Case 36: Godot self-contained portable mode (_sc_ / ._sc_) fail-closed diagnostic
    $scDir1 = Join-Path $workDir 'godot-sc-1'
    $scDir2 = Join-Path $workDir 'godot-sc-2'
    $scDirClean = Join-Path $workDir 'godot-clean'
    foreach ($d in @($scDir1, $scDir2, $scDirClean)) {
        [void][IO.Directory]::CreateDirectory($d)
    }
    $scExe1 = Join-Path $scDir1 'godot-mono.console.exe'
    $scExe2 = Join-Path $scDir2 'godot-mono.console.exe'
    $cleanExe = Join-Path $scDirClean 'godot-mono.console.exe'
    [IO.File]::WriteAllText($scExe1, 'fake', $utf8)
    [IO.File]::WriteAllText($scExe2, 'fake', $utf8)
    [IO.File]::WriteAllText($cleanExe, 'fake', $utf8)
    [IO.File]::WriteAllText((Join-Path $scDir1 '_sc_'), '', $utf8)
    [IO.File]::WriteAllText((Join-Path $scDir2 '._sc_'), '', $utf8)

    # Clean install passes self-contained check
    Assert-NotGodotSelfContainedMode -GodotExe $cleanExe

    # _sc_ fails closed
    $sc1Err = ''
    try { Assert-NotGodotSelfContainedMode -GodotExe $scExe1 } catch { $sc1Err = $_.Exception.Message }
    Assert-True ($sc1Err -match 'self-contained' -and $sc1Err -match 'user://') "_sc_ must fail-closed explaining user:// isolation bypass; got: $sc1Err"

    # ._sc_ fails closed
    $sc2Err = ''
    try { Assert-NotGodotSelfContainedMode -GodotExe $scExe2 } catch { $sc2Err = $_.Exception.Message }
    Assert-True ($sc2Err -match 'self-contained' -and $sc2Err -match 'user://') "._sc_ must fail-closed explaining user:// isolation bypass; got: $sc2Err"

    # Resolve-ReadyGodotBinary fails closed on _sc_ before invoking --version
    $readyScErr = ''
    try { [void](Resolve-ReadyGodotBinary -ExplicitPath $scExe1) } catch { $readyScErr = $_.Exception.Message }
    Assert-True ($readyScErr -match 'self-contained' -and $readyScErr -match 'user://') "Resolve-ReadyGodotBinary must fail-closed on self-contained Godot; got: $readyScErr"
    Pass 'Godot self-contained portable mode (_sc_ / ._sc_) fail-closed diagnostic'

    # Case 37: Static guardrails for unified script process guard, user:// isolation wiring, and process privacy / no auto-kill
    $prepareScripts37 = @(Get-ChildItem -LiteralPath (Join-Path $repoRoot 'scripts') -File -Filter 'Prepare-*.ps1' |
        Where-Object { $_.Name -ne 'Prepare-CutsceneVideos.ps1' })
    Assert-True ($prepareScripts37.Count -ge 11) "expected at least 11 Godot-invoking Prepare-*.ps1 scripts; found $($prepareScripts37.Count)"
    foreach ($psFile in $prepareScripts37) {
        $text = [IO.File]::ReadAllText($psFile.FullName, $utf8)
        Assert-True ($text -notmatch '\bGet-Process\b') "$($psFile.Name) must not contain an inline global Get-Process Godot hard block"
        Assert-True ($text -match 'PalCommon\.psm1') "$($psFile.Name) must import PalCommon.psm1"
        Assert-True ($text -match 'Invoke-WithPalEngineSerialLock') "$($psFile.Name) must guard execution with Invoke-WithPalEngineSerialLock"
        Assert-True ($text -match 'Resolve-ReadyGodotBinary') "$($psFile.Name) must resolve Godot via Resolve-ReadyGodotBinary"
        Assert-True ($text -match 'Get-PalIsolatedUserEnv|Invoke-WithPalIsolatedUserEnv') "$($psFile.Name) must apply worktree user:// isolation to Godot"
    }

    $palCommonText37 = [IO.File]::ReadAllText((Join-Path $repoRoot 'scripts/pal/PalCommon.psm1'), $utf8)
    $readyFnMatch = [regex]::Match($palCommonText37, '(?s)function\s+Resolve-ReadyGodotBinary\s*\{.*?\n\}')
    Assert-True $readyFnMatch.Success 'Resolve-ReadyGodotBinary function must exist in PalCommon.psm1'
    Assert-True ($readyFnMatch.Value -notmatch 'Assert-NoRunningGodotProcess') 'Resolve-ReadyGodotBinary must not invoke global Assert-NoRunningGodotProcess hard block'
    Assert-True ($readyFnMatch.Value -match 'Assert-NotGodotSelfContainedMode') 'Resolve-ReadyGodotBinary must enforce Assert-NotGodotSelfContainedMode'

    # Process privacy & no auto-kill red line
    $noProcFnMatch = [regex]::Match($palCommonText37, '(?s)function\s+Assert-NoRunningGodotProcess\s*\{.*?\n\}')
    Assert-True $noProcFnMatch.Success 'Assert-NoRunningGodotProcess helper must remain defined'
    Assert-True ($noProcFnMatch.Value -match 'Select-Object\s+Id,\s*ProcessName') 'Assert-NoRunningGodotProcess must strictly project Id, ProcessName only'
    Assert-True ($noProcFnMatch.Value -notmatch 'CommandLine|MainModule|Stop-Process|taskkill|\.Kill\(') 'Assert-NoRunningGodotProcess must never read command lines or kill processes'

    # Companion scripts & pal.ps1 wiring checks
    $inspectText37 = [IO.File]::ReadAllText((Join-Path $repoRoot 'scripts/Inspect-PalWorld.ps1'), $utf8)
    Assert-True ($inspectText37 -match 'Invoke-WithPalEngineSerialLock[^\r\n]*-RepositoryRoot') 'Inspect-PalWorld.ps1 must pass -RepositoryRoot to worktree lock'
    Assert-True ($inspectText37 -match 'Get-PalIsolatedUserEnv|Invoke-WithPalIsolatedUserEnv') 'Inspect-PalWorld.ps1 must apply isolated user:// env'

    $packText37 = [IO.File]::ReadAllText((Join-Path $repoRoot 'scripts/Pack-ExternalAssets.ps1'), $utf8)
    Assert-True ($packText37 -match 'Invoke-WithPalEngineSerialLock[^\r\n]*-RepositoryRoot') 'Pack-ExternalAssets.ps1 must pass -RepositoryRoot to worktree lock'
    Assert-True ($packText37 -match 'Invoke-WithPalSharedCacheWriteLock') 'Pack-ExternalAssets.ps1 must guard shared output writes with Invoke-WithPalSharedCacheWriteLock'
    Assert-True ($packText37 -match 'Get-PalIsolatedUserEnv|Invoke-WithPalIsolatedUserEnv') 'Pack-ExternalAssets.ps1 must apply isolated user:// env'

    $pkgWin64Text37 = [IO.File]::ReadAllText((Join-Path $repoRoot 'scripts/Package-Win64.ps1'), $utf8)
    Assert-True ($pkgWin64Text37 -match 'Invoke-WithPalEngineSerialLock[^\r\n]*-RepositoryRoot') 'Package-Win64.ps1 must pass -RepositoryRoot to worktree lock'
    Assert-True ($pkgWin64Text37 -match 'LinkExportTemplates') 'Package-Win64.ps1 must preserve host export templates under isolated user:// env'

    $oracleText37 = [IO.File]::ReadAllText((Join-Path $repoRoot 'scripts/Compare-ReferenceOracle.ps1'), $utf8)
    Assert-True ($oracleText37 -match 'Invoke-WithPalEngineSerialLock[^\r\n]*-RepositoryRoot') 'Compare-ReferenceOracle.ps1 must pass -RepositoryRoot to worktree lock'

    $palText37 = [IO.File]::ReadAllText((Join-Path $repoRoot 'pal.ps1'), $utf8)
    $palLockLines = @([regex]::Matches($palText37, '(?m)^[^#\r\n]*Invoke-WithPalEngineSerialLock[^\r\n]*') | ForEach-Object { $_.Value.Trim() })
    Assert-True ($palLockLines.Count -ge 9) "expected at least 9 Invoke-WithPalEngineSerialLock call sites in pal.ps1; got $($palLockLines.Count)"
    foreach ($lockLine in $palLockLines) {
        Assert-True ($lockLine -match '-RepositoryRoot') "pal.ps1 lock call must pass -RepositoryRoot: $lockLine"
    }
    Assert-True ($palText37 -match 'Invoke-WithPalIsolatedUserEnv') 'pal.ps1 must wrap Godot/test child launches in Invoke-WithPalIsolatedUserEnv'
    Pass 'Unified script process guard, user:// isolation wiring, and process privacy / no auto-kill guardrails'

    # Case 38: Global GPU concurrency slot lock pool (default=2, env override, invalid fail-closed, holder diagnostics, headless bypass, clean release)
    $prevGpuLimit38 = $env:PAL_GPU_CONCURRENCY_LIMIT
    $prevGpuDir38 = $env:PAL_GPU_SLOT_LOCK_DIR
    $prevGpuHeld38 = $env:PAL_GPU_SLOT_LOCK_HELD_PATH
    $prevGpuToken38 = $env:PAL_GPU_SLOT_LOCK_TOKEN
    $prevOracleLock38 = $env:PAL_ORACLE_LOCK_PATH
    $prevEngLock38 = $env:PAL_ENGINE_LOCK_PATH
    $gpuLockDir38 = Join-Path $workDir 'gpu-slots-38'
    $oracleLock38 = Join-Path $workDir 'oracle-38.lock'
    $wt38A = Join-Path $workDir 'wt-38-a'
    $wt38B = Join-Path $workDir 'wt-38-b'
    $wt38C = Join-Path $workDir 'wt-38-c'
    foreach ($d in @($gpuLockDir38, $wt38A, $wt38B, $wt38C)) { [void][IO.Directory]::CreateDirectory($d) }
    $commonPathEsc38 = (Join-Path $repoRoot 'scripts/pal/PalCommon.psm1').Replace("'", "''")
    try {
        Remove-Item Env:PAL_GPU_CONCURRENCY_LIMIT -ErrorAction SilentlyContinue
        Remove-Item Env:PAL_GPU_SLOT_LOCK_HELD_PATH -ErrorAction SilentlyContinue
        Remove-Item Env:PAL_GPU_SLOT_LOCK_TOKEN -ErrorAction SilentlyContinue
        Remove-Item Env:PAL_ENGINE_LOCK_PATH -ErrorAction SilentlyContinue
        $env:PAL_GPU_SLOT_LOCK_DIR = $gpuLockDir38
        $env:PAL_ORACLE_LOCK_PATH = $oracleLock38

        # Default limit = 2
        Assert-Equal 2 (Get-PalGpuConcurrencyLimit) 'default PAL_GPU_CONCURRENCY_LIMIT must be 2'

        # Invalid env var values (including > 1024 upper bound) fail-closed; upper bound 1024 accepted
        foreach ($badLim in @('0', '-1', 'abc', '1.5', '1025')) {
            $env:PAL_GPU_CONCURRENCY_LIMIT = $badLim
            $badLimErr = ''
            try { [void](Get-PalGpuConcurrencyLimit) } catch { $badLimErr = $_.Exception.Message }
            Assert-True ($badLimErr -match 'PAL_GPU_CONCURRENCY_LIMIT') "invalid PAL_GPU_CONCURRENCY_LIMIT='$badLim' must fail-closed; got: $badLimErr"
        }
        $env:PAL_GPU_CONCURRENCY_LIMIT = '1024'
        Assert-Equal 1024 (Get-PalGpuConcurrencyLimit) 'PAL_GPU_CONCURRENCY_LIMIT=1024 upper bound must be accepted'
        Remove-Item Env:PAL_GPU_CONCURRENCY_LIMIT -ErrorAction SilentlyContinue

        # Background holder helper script: acquires GPU slot, writes ready file, waits for stop file
        $gpuHolderScript = Join-Path $workDir 'hold-gpu-slot.ps1'
        [IO.File]::WriteAllText($gpuHolderScript, @"
param([string]`$Root, [string]`$Owner, [string]`$ReadyFile, [string]`$StopFile)
Remove-Item Env:PAL_GPU_SLOT_LOCK_HELD_PATH -ErrorAction SilentlyContinue
Remove-Item Env:PAL_GPU_SLOT_LOCK_TOKEN -ErrorAction SilentlyContinue
Import-Module '$commonPathEsc38' -Force
Invoke-WithPalGpuSlotLock -OwnerLabel `$Owner -RepositoryRoot `$Root -ScriptBlock {
    [IO.File]::WriteAllText(`$ReadyFile, 'ready', [Text.UTF8Encoding]::new(`$false))
    while (-not (Test-Path -LiteralPath `$StopFile -PathType Leaf)) {
        Start-Sleep -Milliseconds 30
    }
}
"@, $utf8)

        $gpuTryScript = Join-Path $workDir 'try-gpu-slot.ps1'
        [IO.File]::WriteAllText($gpuTryScript, @"
param([string]`$Root, [string]`$Owner)
Remove-Item Env:PAL_GPU_SLOT_LOCK_HELD_PATH -ErrorAction SilentlyContinue
Remove-Item Env:PAL_GPU_SLOT_LOCK_TOKEN -ErrorAction SilentlyContinue
Import-Module '$commonPathEsc38' -Force
Invoke-WithPalGpuSlotLock -OwnerLabel `$Owner -RepositoryRoot `$Root -ScriptBlock {
    Write-Output 'gpu-slot-acquired'
}
"@, $utf8)

        $readyB = Join-Path $workDir 'gpu-b.ready'
        $stopB = Join-Path $workDir 'gpu-b.stop'
        $procB = $null
        try {
            # Holder 1 (current process, wt38A) acquires slot 0
            Invoke-WithPalGpuSlotLock -OwnerLabel 'gpu-holder-a' -RepositoryRoot $wt38A -ScriptBlock {
                # Holder 2 (separate OS process, wt38B) acquires slot 1 concurrently!
                $procB = Start-Process -FilePath $hostPath -ArgumentList @('-NoProfile', '-NonInteractive', '-File', $gpuHolderScript, '-Root', $wt38B, '-Owner', 'gpu-holder-b', '-ReadyFile', $readyB, '-StopFile', $stopB) -PassThru -NoNewWindow
                $waitUntil = [DateTime]::UtcNow.AddSeconds(15)
                while (-not (Test-Path -LiteralPath $readyB -PathType Leaf) -and [DateTime]::UtcNow -lt $waitUntil) {
                    if ($procB.HasExited) { throw "gpu-holder-b exited early with code $($procB.ExitCode)" }
                    Start-Sleep -Milliseconds 30
                }
                Assert-True (Test-Path -LiteralPath $readyB -PathType Leaf) 'second independent worktree must acquire GPU slot 1 concurrently under default limit=2'

                # 3rd concurrent GPU request (wt38C) MUST fail closed immediately with holder diagnostics for both slots
                $thirdRes = Invoke-PowerShellScript -ScriptPath $gpuTryScript -Arguments @('-Root', $wt38C, '-Owner', 'gpu-contender-c')
                Assert-True ($thirdRes.ExitCode -ne 0) '3rd concurrent GPU request must fail-closed under default limit=2'
                $thirdErr = Normalize-Diag $thirdRes.StdErr
            Assert-True ($thirdErr -match 'All GPU concurrency slots are occupied \(2/2' -and $thirdErr -match 'gpu-holder-a' -and $thirdErr -match 'gpu-holder-b' -and $thirdErr -match 'wt-38-a' -and $thirdErr -match 'wt-38-b' -and $thirdErr -match 'pid=' -and $thirdErr -match 'since=') "3rd GPU request error must list both holders with pid/owner/worktree/since; got: $($thirdRes.StdErr)"

                # Real pal.ps1 test e2e --gpu from an independent process (without inherited token) fails closed on GPU slot contention BEFORE scope validation
                $e2eFullOut = Join-Path $workDir 'e2e-gpu-full-out'
                $prevGpuHeldTmp = $env:PAL_GPU_SLOT_LOCK_HELD_PATH
                $prevGpuTokTmp = $env:PAL_GPU_SLOT_LOCK_TOKEN
                try {
                    Remove-Item Env:PAL_GPU_SLOT_LOCK_HELD_PATH -ErrorAction SilentlyContinue
                    Remove-Item Env:PAL_GPU_SLOT_LOCK_TOKEN -ErrorAction SilentlyContinue
                    $e2eFullRes = Invoke-Pal @('test', 'e2e', '--gpu', '--scope', 'bogus', '--repo-root', $wt38C, '--out', $e2eFullOut)
                    Assert-Equal 1 $e2eFullRes.ExitCode 'pal.ps1 test e2e --gpu must fail-closed when all GPU slots are full'
                    Assert-True ((Normalize-Diag $e2eFullRes.StdErr) -match 'All GPU concurrency slots are occupied') "pal.ps1 test e2e --gpu must report GPU slot contention; got: $($e2eFullRes.StdErr)"
                } finally {
                    if ($null -ne $prevGpuHeldTmp) { $env:PAL_GPU_SLOT_LOCK_HELD_PATH = $prevGpuHeldTmp }
                    if ($null -ne $prevGpuTokTmp) { $env:PAL_GPU_SLOT_LOCK_TOKEN = $prevGpuTokTmp }
                }

                # Headless / worktree engine lock / read-only commands MUST succeed even while all GPU slots are full
                $headlessEngineScript = Join-Path $workDir 'try-headless-engine.ps1'
                [IO.File]::WriteAllText($headlessEngineScript, @"
param([string]`$Root)
Remove-Item Env:PAL_WORKTREE_LOCK_HELD_PATH -ErrorAction SilentlyContinue
Remove-Item Env:PAL_WORKTREE_LOCK_TOKEN -ErrorAction SilentlyContinue
Import-Module '$commonPathEsc38' -Force
Invoke-WithPalEngineSerialLock -OwnerLabel 'headless-game-test' -RepositoryRoot `$Root -ScriptBlock { Write-Output 'headless-ok' }
"@, $utf8)
                $hlRes = Invoke-PowerShellScript -ScriptPath $headlessEngineScript -Arguments @('-Root', $wt38C)
                Assert-Equal 0 $hlRes.ExitCode "headless worktree engine lock must succeed when GPU slots are full; stderr=$($hlRes.StdErr)"
                Assert-True ($hlRes.StdOut -match 'headless-ok') 'headless worktree body must execute when GPU slots are full'

                $statusWhileFullOut = Join-Path $workDir 'status-while-gpu-full'
                $statusWhileFullRes = Invoke-Pal @('assets', 'status', '--out', $statusWhileFullOut)
                Assert-Equal 0 $statusWhileFullRes.ExitCode "assets status must succeed when GPU slots are full; stderr=$($statusWhileFullRes.StdErr)"

                # Release holder B and verify slot 1 becomes available
                [IO.File]::WriteAllText($stopB, 'stop', $utf8)
                Assert-True ($procB.WaitForExit(10000)) 'gpu-holder-b must exit cleanly after stop signal'
                Assert-Equal 0 $procB.ExitCode 'gpu-holder-b must exit 0'

                # With PAL_GPU_CONCURRENCY_LIMIT=1 and holder A still active, 2nd request must fail closed
                $env:PAL_GPU_CONCURRENCY_LIMIT = '1'
                $lim1Res = Invoke-PowerShellScript -ScriptPath $gpuTryScript -Arguments @('-Root', $wt38C, '-Owner', 'gpu-lim1')
                Assert-True ($lim1Res.ExitCode -ne 0) '2nd GPU request must fail-closed when PAL_GPU_CONCURRENCY_LIMIT=1'
                $lim1Err = Normalize-Diag $lim1Res.StdErr
            Assert-True ($lim1Err -match '1/1, PAL_GPU_CONCURRENCY_LIMIT=1' -and $lim1Err -match 'gpu-holder-a') "limit=1 contention must report 1/1 and holder A; got: $($lim1Res.StdErr)"
                Remove-Item Env:PAL_GPU_CONCURRENCY_LIMIT -ErrorAction SilentlyContinue

                # Under default limit=2, now that holder B released, wt38C succeeds cleanly
                $afterBRes = Invoke-PowerShellScript -ScriptPath $gpuTryScript -Arguments @('-Root', $wt38C, '-Owner', 'gpu-after-b')
                Assert-Equal 0 $afterBRes.ExitCode "GPU slot must be reusable immediately after holder B exits; stderr=$($afterBRes.StdErr)"
            }
        } finally {
            if ($null -ne $procB) {
                if (-not $procB.HasExited) {
                    [IO.File]::WriteAllText($stopB, 'stop', $utf8)
                    if (-not $procB.WaitForExit(5000)) { try { $procB.Kill($true) } catch {} }
                }
                $procB.Dispose()
            }
        }

        # Error path releases GPU slot cleanly via try/finally
        $errThrew38 = $false
        try {
            Invoke-WithPalGpuSlotLock -OwnerLabel 'gpu-fail-test' -RepositoryRoot $wt38A -ScriptBlock { throw 'boom-gpu' }
        } catch {
            $errThrew38 = ($_.Exception.Message -eq 'boom-gpu')
        }
        Assert-True $errThrew38 'error inside Invoke-WithPalGpuSlotLock must propagate'
        $afterErrRes = Invoke-PowerShellScript -ScriptPath $gpuTryScript -Arguments @('-Root', $wt38C, '-Owner', 'gpu-after-err')
        Assert-Equal 0 $afterErrRes.ExitCode "GPU slot must be released on exception; stderr=$($afterErrRes.StdErr)"
        Assert-True (-not (Test-Path -LiteralPath ((Get-PalGpuSlotLockPath -SlotIndex 0) + '.owner.json'))) 'GPU slot 0 sidecar must be cleaned on release'
    } finally {
        if ($null -eq $prevGpuLimit38) { Remove-Item Env:PAL_GPU_CONCURRENCY_LIMIT -ErrorAction SilentlyContinue } else { $env:PAL_GPU_CONCURRENCY_LIMIT = $prevGpuLimit38 }
        if ($null -eq $prevGpuDir38) { Remove-Item Env:PAL_GPU_SLOT_LOCK_DIR -ErrorAction SilentlyContinue } else { $env:PAL_GPU_SLOT_LOCK_DIR = $prevGpuDir38 }
        if ($null -eq $prevGpuHeld38) { Remove-Item Env:PAL_GPU_SLOT_LOCK_HELD_PATH -ErrorAction SilentlyContinue } else { $env:PAL_GPU_SLOT_LOCK_HELD_PATH = $prevGpuHeld38 }
        if ($null -eq $prevGpuToken38) { Remove-Item Env:PAL_GPU_SLOT_LOCK_TOKEN -ErrorAction SilentlyContinue } else { $env:PAL_GPU_SLOT_LOCK_TOKEN = $prevGpuToken38 }
        if ($null -eq $prevOracleLock38) { Remove-Item Env:PAL_ORACLE_LOCK_PATH -ErrorAction SilentlyContinue } else { $env:PAL_ORACLE_LOCK_PATH = $prevOracleLock38 }
        if ($null -eq $prevEngLock38) { Remove-Item Env:PAL_ENGINE_LOCK_PATH -ErrorAction SilentlyContinue } else { $env:PAL_ENGINE_LOCK_PATH = $prevEngLock38 }
    }
    Pass 'Global GPU concurrency slot pool (default=2, env override, invalid fail-closed, holder diagnostics, headless bypass, clean release)'

    # Case 39: Global golden frame write lock (exclusive on --update-golden; read-only golden compare runs concurrently)
    $prevGoldenPath39 = $env:PAL_GOLDEN_WRITE_LOCK_PATH
    $prevGoldenHeld39 = $env:PAL_GOLDEN_WRITE_LOCK_HELD_PATH
    $prevGoldenToken39 = $env:PAL_GOLDEN_WRITE_LOCK_TOKEN
    $prevGpuDir39 = $env:PAL_GPU_SLOT_LOCK_DIR
    $prevOracleLock39 = $env:PAL_ORACLE_LOCK_PATH
    $goldenLock39 = Join-Path $workDir 'golden-write-39.lock'
    $gpuDir39 = Join-Path $workDir 'gpu-slots-39'
    $oracleLock39 = Join-Path $workDir 'oracle-39.lock'
    $wt39A = Join-Path $workDir 'wt-39-a'
    $wt39B = Join-Path $workDir 'wt-39-b'
    foreach ($d in @($gpuDir39, $wt39A, $wt39B)) { [void][IO.Directory]::CreateDirectory($d) }
    $commonPathEsc39 = (Join-Path $repoRoot 'scripts/pal/PalCommon.psm1').Replace("'", "''")
    try {
        Remove-Item Env:PAL_GOLDEN_WRITE_LOCK_PATH -ErrorAction SilentlyContinue
        Remove-Item Env:PAL_GOLDEN_WRITE_LOCK_HELD_PATH -ErrorAction SilentlyContinue
        Remove-Item Env:PAL_GOLDEN_WRITE_LOCK_TOKEN -ErrorAction SilentlyContinue
        Assert-True ((Get-PalGoldenWriteLockPath) -match 'godot-pal-golden-write\.lock$') 'default golden write lock path must end with godot-pal-golden-write.lock'

        $env:PAL_GOLDEN_WRITE_LOCK_PATH = $goldenLock39
        $env:PAL_GPU_SLOT_LOCK_DIR = $gpuDir39
        $env:PAL_ORACLE_LOCK_PATH = $oracleLock39

        $goldenContendScript = Join-Path $workDir 'try-golden-lock.ps1'
        [IO.File]::WriteAllText($goldenContendScript, @"
param([string]`$Root)
Remove-Item Env:PAL_GOLDEN_WRITE_LOCK_HELD_PATH -ErrorAction SilentlyContinue
Remove-Item Env:PAL_GOLDEN_WRITE_LOCK_TOKEN -ErrorAction SilentlyContinue
Import-Module '$commonPathEsc39' -Force
Invoke-WithPalGoldenWriteLock -OwnerLabel 'golden-contender' -RepositoryRoot `$Root -ScriptBlock { Write-Output 'golden-ok' }
"@, $utf8)

        Invoke-WithPalGoldenWriteLock -OwnerLabel 'golden-holder-a' -RepositoryRoot $wt39A -ScriptBlock {
            # 2nd concurrent golden writer fails closed immediately with holder diagnostics
            $gContend = Invoke-PowerShellScript -ScriptPath $goldenContendScript -Arguments @('-Root', $wt39B)
            Assert-True ($gContend.ExitCode -ne 0) '2nd concurrent golden frame writer must fail-closed'
            $gContendErr = Normalize-Diag $gContend.StdErr
            Assert-True ($gContendErr -match 'Global golden frame write lock is already held' -and $gContendErr -match 'golden-holder-a' -and $gContendErr -match 'wt-39-a') "golden write contention must report holder; got: $($gContend.StdErr)"

            # pal.ps1 test e2e --gpu --update-golden from another worktree fails closed on golden write lock
            $updOut = Join-Path $workDir 'e2e-upd-golden-contend'
            $prevHeldTmp = $env:PAL_GOLDEN_WRITE_LOCK_HELD_PATH
            $prevTokTmp = $env:PAL_GOLDEN_WRITE_LOCK_TOKEN
            try {
                Remove-Item Env:PAL_GOLDEN_WRITE_LOCK_HELD_PATH -ErrorAction SilentlyContinue
                Remove-Item Env:PAL_GOLDEN_WRITE_LOCK_TOKEN -ErrorAction SilentlyContinue
                $updRes = Invoke-Pal @('test', 'e2e', '--gpu', '--update-golden', '--scope', 'bogus', '--repo-root', $wt39B, '--out', $updOut)
                Assert-Equal 1 $updRes.ExitCode 'concurrent pal.ps1 test e2e --gpu --update-golden must fail-closed'
                Assert-True ((Normalize-Diag $updRes.StdErr) -match 'Global golden frame write lock is already held') "concurrent --update-golden must report golden write lock contention; got: $($updRes.StdErr)"

                # Regular read-only pal.ps1 test e2e --gpu (WITHOUT --update-golden) does NOT acquire golden write lock -> reaches scope check!
                $roOut = Join-Path $workDir 'e2e-readonly-golden'
                $roRes = Invoke-Pal @('test', 'e2e', '--gpu', '--scope', 'bogus', '--repo-root', $wt39B, '--out', $roOut)
                Assert-Equal 1 $roRes.ExitCode 'read-only test e2e --gpu --scope bogus exits 1 on bogus scope'
                $roErr = Normalize-Diag $roRes.StdErr
                Assert-True ($roErr -match 'Unsupported T3 assets scope' -and $roErr -notmatch 'golden frame write lock') "read-only test e2e --gpu must NOT acquire golden write lock; got: $($roRes.StdErr)"
            } finally {
                if ($null -ne $prevHeldTmp) { $env:PAL_GOLDEN_WRITE_LOCK_HELD_PATH = $prevHeldTmp }
                if ($null -ne $prevTokTmp) { $env:PAL_GOLDEN_WRITE_LOCK_TOKEN = $prevTokTmp }
            }
        }

        # After release, golden write lock is cleanly acquirable and sidecar removed
        Assert-True (-not (Test-Path -LiteralPath "$goldenLock39.owner.json")) 'golden write lock sidecar must be cleaned on release'
        $gAfter = Invoke-PowerShellScript -ScriptPath $goldenContendScript -Arguments @('-Root', $wt39B)
        Assert-Equal 0 $gAfter.ExitCode "golden write lock must be acquirable after release; stderr=$($gAfter.StdErr)"

        # Static guard: both --filter and YAML E2E paths explicitly set PAL_E2E_UPDATE_GOLDEN from $UpdateGolden (preventing inherited bypass)
        $palText39 = [IO.File]::ReadAllText((Join-Path $repoRoot 'pal.ps1'), $utf8)
        $updGoldenAssigns = @([regex]::Matches($palText39, "\`$env:PAL_E2E_UPDATE_GOLDEN\s*=\s*if\s*\(\`$UpdateGolden\)"))
        Assert-True ($updGoldenAssigns.Count -ge 2) "pal.ps1 must explicitly set PAL_E2E_UPDATE_GOLDEN from `$UpdateGolden in both --filter and YAML E2E branches; found $($updGoldenAssigns.Count)"
    } finally {
        if ($null -eq $prevGoldenPath39) { Remove-Item Env:PAL_GOLDEN_WRITE_LOCK_PATH -ErrorAction SilentlyContinue } else { $env:PAL_GOLDEN_WRITE_LOCK_PATH = $prevGoldenPath39 }
        if ($null -eq $prevGoldenHeld39) { Remove-Item Env:PAL_GOLDEN_WRITE_LOCK_HELD_PATH -ErrorAction SilentlyContinue } else { $env:PAL_GOLDEN_WRITE_LOCK_HELD_PATH = $prevGoldenHeld39 }
        if ($null -eq $prevGoldenToken39) { Remove-Item Env:PAL_GOLDEN_WRITE_LOCK_TOKEN -ErrorAction SilentlyContinue } else { $env:PAL_GOLDEN_WRITE_LOCK_TOKEN = $prevGoldenToken39 }
        if ($null -eq $prevGpuDir39) { Remove-Item Env:PAL_GPU_SLOT_LOCK_DIR -ErrorAction SilentlyContinue } else { $env:PAL_GPU_SLOT_LOCK_DIR = $prevGpuDir39 }
        if ($null -eq $prevOracleLock39) { Remove-Item Env:PAL_ORACLE_LOCK_PATH -ErrorAction SilentlyContinue } else { $env:PAL_ORACLE_LOCK_PATH = $prevOracleLock39 }
    }
    Pass 'Global golden frame write lock (--update-golden exclusive; read-only golden compare concurrent)'

    # Case 40: Reference Oracle exclusive mutex <-> real GPU E2E bidirectional mutual exclusion & static wiring guardrails
    $prevOracleLock40 = $env:PAL_ORACLE_LOCK_PATH
    $prevOracleHeld40 = $env:PAL_ORACLE_LOCK_HELD_PATH
    $prevOracleToken40 = $env:PAL_ORACLE_LOCK_TOKEN
    $prevOracleDir40 = $env:PAL_REFERENCE_RUNNER_DIR
    $prevGpuDir40 = $env:PAL_GPU_SLOT_LOCK_DIR
    $prevGpuHeld40 = $env:PAL_GPU_SLOT_LOCK_HELD_PATH
    $prevGpuToken40 = $env:PAL_GPU_SLOT_LOCK_TOKEN
    $prevEngLock40 = $env:PAL_ENGINE_LOCK_PATH
    $oracleLock40 = Join-Path $workDir 'oracle-40.lock'
    $gpuDir40 = Join-Path $workDir 'gpu-slots-40'
    $fakeOracleDir40 = Join-Path $workDir 'fake-oracle-40'
    $wt40A = Join-Path $workDir 'wt-40-a'
    $wt40B = Join-Path $workDir 'wt-40-b'
    foreach ($d in @($gpuDir40, $fakeOracleDir40, $wt40A, $wt40B)) { [void][IO.Directory]::CreateDirectory($d) }
    $commonPathEsc40 = (Join-Path $repoRoot 'scripts/pal/PalCommon.psm1').Replace("'", "''")
    try {
        Remove-Item Env:PAL_ORACLE_LOCK_PATH -ErrorAction SilentlyContinue
        Remove-Item Env:PAL_ORACLE_LOCK_HELD_PATH -ErrorAction SilentlyContinue
        Remove-Item Env:PAL_ORACLE_LOCK_TOKEN -ErrorAction SilentlyContinue
        Remove-Item Env:PAL_GPU_SLOT_LOCK_HELD_PATH -ErrorAction SilentlyContinue
        Remove-Item Env:PAL_GPU_SLOT_LOCK_TOKEN -ErrorAction SilentlyContinue
        Remove-Item Env:PAL_ENGINE_LOCK_PATH -ErrorAction SilentlyContinue
        Assert-True ((Get-PalReferenceOracleLockPath) -match 'godot-pal-reference-oracle\.lock$') 'default Reference Oracle lock path must end with godot-pal-reference-oracle.lock'

        $env:PAL_ORACLE_LOCK_PATH = $oracleLock40
        $env:PAL_GPU_SLOT_LOCK_DIR = $gpuDir40
        $env:PAL_REFERENCE_RUNNER_DIR = $fakeOracleDir40

        $tryGpu40 = Join-Path $workDir 'try-gpu-40.ps1'
        [IO.File]::WriteAllText($tryGpu40, @"
param([string]`$Root)
Remove-Item Env:PAL_GPU_SLOT_LOCK_HELD_PATH -ErrorAction SilentlyContinue
Remove-Item Env:PAL_GPU_SLOT_LOCK_TOKEN -ErrorAction SilentlyContinue
Remove-Item Env:PAL_ORACLE_LOCK_HELD_PATH -ErrorAction SilentlyContinue
Remove-Item Env:PAL_ORACLE_LOCK_TOKEN -ErrorAction SilentlyContinue
Import-Module '$commonPathEsc40' -Force
Invoke-WithPalGpuSlotLock -OwnerLabel 'gpu-vs-oracle' -RepositoryRoot `$Root -ScriptBlock { Write-Output 'gpu-ok' }
"@, $utf8)

        $tryOracle40 = Join-Path $workDir 'try-oracle-40.ps1'
        [IO.File]::WriteAllText($tryOracle40, @"
param([string]`$Root)
Remove-Item Env:PAL_GPU_SLOT_LOCK_HELD_PATH -ErrorAction SilentlyContinue
Remove-Item Env:PAL_GPU_SLOT_LOCK_TOKEN -ErrorAction SilentlyContinue
Remove-Item Env:PAL_ORACLE_LOCK_HELD_PATH -ErrorAction SilentlyContinue
Remove-Item Env:PAL_ORACLE_LOCK_TOKEN -ErrorAction SilentlyContinue
Import-Module '$commonPathEsc40' -Force
Invoke-WithPalReferenceOracleLock -OwnerLabel 'oracle-contender' -RepositoryRoot `$Root -ScriptBlock { Write-Output 'oracle-ok' }
"@, $utf8)

        # Direction 1: Oracle held -> blocks real GPU E2E AND 2nd Reference Oracle
        Invoke-WithPalReferenceOracleLock -OwnerLabel 'oracle-holder-a' -RepositoryRoot $wt40A -ScriptBlock {
            $gpuBlocked = Invoke-PowerShellScript -ScriptPath $tryGpu40 -Arguments @('-Root', $wt40B)
            Assert-True ($gpuBlocked.ExitCode -ne 0) 'real GPU slot acquisition must fail-closed while Reference Oracle holds exclusive mutex'
            $gpuBlockedErr = Normalize-Diag $gpuBlocked.StdErr
            Assert-True ($gpuBlockedErr -match 'Reference Oracle exclusive mutex is currently held' -and $gpuBlockedErr -match 'oracle-holder-a' -and $gpuBlockedErr -match 'wt-40-a') "GPU blocked by Oracle must report Oracle holder; got: $($gpuBlocked.StdErr)"

            $prevOH = $env:PAL_ORACLE_LOCK_HELD_PATH
            $prevOT = $env:PAL_ORACLE_LOCK_TOKEN
            try {
                Remove-Item Env:PAL_ORACLE_LOCK_HELD_PATH -ErrorAction SilentlyContinue
                Remove-Item Env:PAL_ORACLE_LOCK_TOKEN -ErrorAction SilentlyContinue
                $e2eBlockedOut = Join-Path $workDir 'e2e-blocked-by-oracle'
                $e2eBlocked = Invoke-Pal @('test', 'e2e', '--gpu', '--scope', 'bogus', '--repo-root', $wt40B, '--out', $e2eBlockedOut)
                Assert-Equal 1 $e2eBlocked.ExitCode 'pal.ps1 test e2e --gpu must fail-closed while Reference Oracle holds exclusive mutex'
                Assert-True ((Normalize-Diag $e2eBlocked.StdErr) -match 'Reference Oracle exclusive mutex') "pal.ps1 test e2e --gpu blocked by Oracle must name Reference Oracle; got: $($e2eBlocked.StdErr)"

                $oracle2Res = Invoke-PowerShellScript -ScriptPath (Join-Path $repoRoot 'scripts/Compare-ReferenceOracle.ps1') -Arguments @('-Action', 'status', '-RepositoryRoot', $wt40B)
                Assert-True ($oracle2Res.ExitCode -ne 0) '2nd concurrent Compare-ReferenceOracle must fail-closed'
                Assert-True ((Normalize-Diag $oracle2Res.StdErr) -match 'Global Reference Oracle exclusive mutex is already held') "2nd Compare-ReferenceOracle must report mutex contention; got: $($oracle2Res.StdErr)"
            } finally {
                if ($null -ne $prevOH) { $env:PAL_ORACLE_LOCK_HELD_PATH = $prevOH }
                if ($null -ne $prevOT) { $env:PAL_ORACLE_LOCK_TOKEN = $prevOT }
            }
        }
        Assert-True (-not (Test-Path -LiteralPath "$oracleLock40.owner.json")) 'Reference Oracle sidecar must be cleaned on release'

        # Direction 2: Real GPU E2E slot held -> blocks Reference Oracle (both helper and Compare-ReferenceOracle.ps1)
        Invoke-WithPalGpuSlotLock -OwnerLabel 'gpu-holder-40' -RepositoryRoot $wt40A -ScriptBlock {
            $oracleBlocked = Invoke-PowerShellScript -ScriptPath $tryOracle40 -Arguments @('-Root', $wt40B)
            Assert-True ($oracleBlocked.ExitCode -ne 0) 'Reference Oracle acquisition must fail-closed while a real GPU E2E slot is held'
            $oracleBlockedErr = Normalize-Diag $oracleBlocked.StdErr
            Assert-True ($oracleBlockedErr -match 'real GPU E2E slot\(s\) currently active' -and $oracleBlockedErr -match 'gpu-holder-40' -and $oracleBlockedErr -match 'wt-40-a') "Oracle blocked by GPU must report active GPU slot holder; got: $($oracleBlocked.StdErr)"

            $prevGH = $env:PAL_GPU_SLOT_LOCK_HELD_PATH
            $prevGT = $env:PAL_GPU_SLOT_LOCK_TOKEN
            try {
                Remove-Item Env:PAL_GPU_SLOT_LOCK_HELD_PATH -ErrorAction SilentlyContinue
                Remove-Item Env:PAL_GPU_SLOT_LOCK_TOKEN -ErrorAction SilentlyContinue
                $scriptOracleBlocked = Invoke-PowerShellScript -ScriptPath (Join-Path $repoRoot 'scripts/Compare-ReferenceOracle.ps1') -Arguments @('-Action', 'status', '-RepositoryRoot', $wt40B)
                Assert-True ($scriptOracleBlocked.ExitCode -ne 0) 'Compare-ReferenceOracle.ps1 must fail-closed while a real GPU E2E slot is held'
                Assert-True ((Normalize-Diag $scriptOracleBlocked.StdErr) -match 'real GPU E2E slot\(s\) currently active') "Compare-ReferenceOracle.ps1 must report active GPU slot; got: $($scriptOracleBlocked.StdErr)"
            } finally {
                if ($null -ne $prevGH) { $env:PAL_GPU_SLOT_LOCK_HELD_PATH = $prevGH }
                if ($null -ne $prevGT) { $env:PAL_GPU_SLOT_LOCK_TOKEN = $prevGT }
            }

            # Failed Oracle acquisition must NOT leak the Oracle lock (2nd GPU slot still succeeds under limit=2!)
            $secondGpuOk = Invoke-PowerShellScript -ScriptPath $tryGpu40 -Arguments @('-Root', $wt40B)
            Assert-Equal 0 $secondGpuOk.ExitCode "failed Oracle acquisition must not leak Oracle lock and block 2nd GPU slot; stderr=$($secondGpuOk.StdErr)"
        }

        # After GPU slot release, Compare-ReferenceOracle.ps1 succeeds cleanly
        $oracleAfterGpu = Invoke-PowerShellScript -ScriptPath (Join-Path $repoRoot 'scripts/Compare-ReferenceOracle.ps1') -Arguments @('-Action', 'status', '-RepositoryRoot', $wt40B)
        Assert-Equal 0 $oracleAfterGpu.ExitCode "Compare-ReferenceOracle.ps1 must succeed after GPU slot release; stderr=$($oracleAfterGpu.StdErr)"
        Assert-True ($oracleAfterGpu.StdOut -match 'outsideRepo=true') 'Compare-ReferenceOracle.ps1 must complete status check after GPU release'

        # Static wiring guardrails: GPU slot & golden write lock wired ONLY in Invoke-E2ETarget; Oracle mutex in Compare-ReferenceOracle.ps1
        $palText40 = [IO.File]::ReadAllText((Join-Path $repoRoot 'pal.ps1'), $utf8)
        $gpuLockCalls = @([regex]::Matches($palText40, '(?m)^[^#\r\n]*Invoke-WithPalGpuSlotLock'))
        $goldenLockCalls = @([regex]::Matches($palText40, '(?m)^[^#\r\n]*Invoke-WithPalGoldenWriteLock'))
        Assert-Equal 1 $gpuLockCalls.Count 'pal.ps1 must call Invoke-WithPalGpuSlotLock in exactly 1 place (Invoke-E2ETarget)'
        Assert-Equal 1 $goldenLockCalls.Count 'pal.ps1 must call Invoke-WithPalGoldenWriteLock in exactly 1 place (Invoke-E2ETarget)'
        Assert-True (([IO.File]::ReadAllText((Join-Path $repoRoot 'scripts/Inspect-PalWorld.ps1'), $utf8)) -notmatch 'GpuSlotLock|GoldenWriteLock') 'Inspect-PalWorld.ps1 must not acquire GPU slot or golden write lock'
        Assert-True (([IO.File]::ReadAllText((Join-Path $repoRoot 'scripts/Compare-ReferenceOracle.ps1'), $utf8)) -match 'Invoke-WithPalReferenceOracleLock[^\r\n]*-RepositoryRoot') 'Compare-ReferenceOracle.ps1 must acquire Invoke-WithPalReferenceOracleLock with -RepositoryRoot'
    } finally {
        if ($null -eq $prevOracleLock40) { Remove-Item Env:PAL_ORACLE_LOCK_PATH -ErrorAction SilentlyContinue } else { $env:PAL_ORACLE_LOCK_PATH = $prevOracleLock40 }
        if ($null -eq $prevOracleHeld40) { Remove-Item Env:PAL_ORACLE_LOCK_HELD_PATH -ErrorAction SilentlyContinue } else { $env:PAL_ORACLE_LOCK_HELD_PATH = $prevOracleHeld40 }
        if ($null -eq $prevOracleToken40) { Remove-Item Env:PAL_ORACLE_LOCK_TOKEN -ErrorAction SilentlyContinue } else { $env:PAL_ORACLE_LOCK_TOKEN = $prevOracleToken40 }
        if ($null -eq $prevOracleDir40) { Remove-Item Env:PAL_REFERENCE_RUNNER_DIR -ErrorAction SilentlyContinue } else { $env:PAL_REFERENCE_RUNNER_DIR = $prevOracleDir40 }
        if ($null -eq $prevGpuDir40) { Remove-Item Env:PAL_GPU_SLOT_LOCK_DIR -ErrorAction SilentlyContinue } else { $env:PAL_GPU_SLOT_LOCK_DIR = $prevGpuDir40 }
        if ($null -eq $prevGpuHeld40) { Remove-Item Env:PAL_GPU_SLOT_LOCK_HELD_PATH -ErrorAction SilentlyContinue } else { $env:PAL_GPU_SLOT_LOCK_HELD_PATH = $prevGpuHeld40 }
        if ($null -eq $prevGpuToken40) { Remove-Item Env:PAL_GPU_SLOT_LOCK_TOKEN -ErrorAction SilentlyContinue } else { $env:PAL_GPU_SLOT_LOCK_TOKEN = $prevGpuToken40 }
        if ($null -eq $prevEngLock40) { Remove-Item Env:PAL_ENGINE_LOCK_PATH -ErrorAction SilentlyContinue } else { $env:PAL_ENGINE_LOCK_PATH = $prevEngLock40 }
    }
    Pass 'Reference Oracle exclusive mutex <-> real GPU E2E bidirectional mutual exclusion and static wiring guardrails'

    # Case 41: External read-only .pck resolution, fail-closed validation, worktree-local auto-detect, and shared-cache backward compatibility (#437)
    Assert-True ($helpRes.StdOut -match '--assets-pck-dir') 'help output must document --assets-pck-dir'

    function Write-SyntheticGdpcPack {
        param(
            [Parameter(Mandatory)][string]$OutPath,
            [Parameter(Mandatory)][hashtable]$Entries
        )
        $ms = [IO.MemoryStream]::new()
        $bw = [IO.BinaryWriter]::new($ms, $utf8, $true)
        try {
            $keys = @($Entries.Keys | Sort-Object)
            $entryRecords = [Collections.Generic.List[hashtable]]::new()
            foreach ($resPath in $keys) {
                $pathBytes = $utf8.GetBytes($resPath)
                $padLen = ($pathBytes.Length + 3) -band (-bnot 3)
                $paddedPath = New-Object byte[] $padLen
                [Array]::Copy($pathBytes, $paddedPath, $pathBytes.Length)
                $dataBytes = if ($Entries[$resPath] -is [byte[]]) { [byte[]]$Entries[$resPath] } else { $utf8.GetBytes([string]$Entries[$resPath]) }
                $md5 = [Security.Cryptography.MD5]::HashData($dataBytes)
                $entryRecords.Add(@{
                    PaddedPath = $paddedPath
                    Data       = $dataBytes
                    Md5        = $md5
                })
            }

            # Header (GDPC v3): magic(4) + ver(4) + major/minor/patch(12) + flags(4) + fileBase(8) + dirOffset(8) + reserved(64) = 104 bytes
            $fileBase = [uint64]104
            $payloadOffset = [uint64]0
            foreach ($rec in $entryRecords) {
                $rec.Offset = $payloadOffset
                $payloadOffset += [uint64]$rec.Data.Length
            }
            $dirOffset = $fileBase + $payloadOffset

            $magicBytes = [Text.Encoding]::ASCII.GetBytes('GDPC')
            $bw.Write($magicBytes, 0, $magicBytes.Length)
            $bw.Write([uint32]3)
            $bw.Write([uint32]4)
            $bw.Write([uint32]7)
            $bw.Write([uint32]2)
            $bw.Write([uint32]0) # packFlags
            $bw.Write($fileBase)
            $bw.Write($dirOffset)
            $reserved = New-Object byte[] 64
            $bw.Write($reserved, 0, $reserved.Length)

            foreach ($rec in $entryRecords) {
                [byte[]]$dataBuf = $rec.Data
                $bw.Write($dataBuf, 0, $dataBuf.Length)
            }

            $bw.Write([uint32]$entryRecords.Count)
            foreach ($rec in $entryRecords) {
                [byte[]]$pathBuf = $rec.PaddedPath
                [byte[]]$md5Buf = $rec.Md5
                $bw.Write([uint32]$pathBuf.Length)
                $bw.Write($pathBuf, 0, $pathBuf.Length)
                $bw.Write([uint64]$rec.Offset)
                $bw.Write([uint64]$rec.Data.Length)
                $bw.Write($md5Buf, 0, $md5Buf.Length)
                $bw.Write([uint32]0) # entryFlags
            }
            $bw.Flush()
            [IO.File]::WriteAllBytes($OutPath, $ms.ToArray())
        } finally {
            $bw.Dispose()
            $ms.Dispose()
        }
    }

    function New-SyntheticManifestTres {
        param([int]$FormatVersion, [string]$PackKind, [string]$Signature = 'raw:sha256-0123456789abcdef + prepare:v4-full')
        return @"
[gd_resource type="Resource" script_class="PalAssetPackManifest" load_steps=2 format=3]

[ext_resource type="Script" path="res://Scripts/Resources/PalAssetPackManifest.cs" id="1_script"]

[resource]
script = ExtResource("1_script")
FormatVersion = $FormatVersion
PackKind = "$PackKind"
PrepareSignature = "$Signature"
"@
    }

    $pckRoot38 = Join-Path $workDir 'pck-38'
    $validPckDir38 = Join-Path $pckRoot38 'valid-packs'
    $missingAudioDir38 = Join-Path $pckRoot38 'missing-audio'
    $badVerDir38 = Join-Path $pckRoot38 'bad-version'
    $wtLocal38 = Join-Path $pckRoot38 'wt-local'
    $wtClean38 = Join-Path $pckRoot38 'wt-clean'
    foreach ($d in @($validPckDir38, $missingAudioDir38, $badVerDir38, (Join-Path $wtLocal38 '.artifacts/asset-packs'), (Join-Path $wtLocal38 'src/Pal.Game/Assets/T3Real'), $wtClean38)) {
        [void][IO.Directory]::CreateDirectory($d)
    }

    # Build valid dual base packs (FormatVersion=2)
    Write-SyntheticGdpcPack -OutPath (Join-Path $validPckDir38 'pal-assets.pck') -Entries @{
        'res://Assets/T3Real/Packs/pal-assets.manifest.tres' = (New-SyntheticManifestTres -FormatVersion 2 -PackKind 'assets')
    }
    Write-SyntheticGdpcPack -OutPath (Join-Path $validPckDir38 'pal-audio.pck') -Entries @{
        'res://Assets/T3Real/Packs/pal-audio.manifest.tres' = (New-SyntheticManifestTres -FormatVersion 2 -PackKind 'audio')
    }

    # Build missing-audio dir
    Copy-Item -LiteralPath (Join-Path $validPckDir38 'pal-assets.pck') -Destination (Join-Path $missingAudioDir38 'pal-assets.pck')

    # Build incompatible FormatVersion=1 dir
    Write-SyntheticGdpcPack -OutPath (Join-Path $badVerDir38 'pal-assets.pck') -Entries @{
        'res://Assets/T3Real/Packs/pal-assets.manifest.tres' = (New-SyntheticManifestTres -FormatVersion 1 -PackKind 'assets')
    }
    Copy-Item -LiteralPath (Join-Path $validPckDir38 'pal-audio.pck') -Destination (Join-Path $badVerDir38 'pal-audio.pck')

    # Populate worktree-local conventional .artifacts/asset-packs
    Copy-Item -LiteralPath (Join-Path $validPckDir38 'pal-assets.pck') -Destination (Join-Path $wtLocal38 '.artifacts/asset-packs/pal-assets.pck')
    Copy-Item -LiteralPath (Join-Path $validPckDir38 'pal-audio.pck') -Destination (Join-Path $wtLocal38 '.artifacts/asset-packs/pal-audio.pck')
    $sentinelPath38 = Join-Path $wtLocal38 'src/Pal.Game/Assets/T3Real/sentinel.txt'
    [IO.File]::WriteAllText($sentinelPath38, 'keep-untouched', $utf8)

    $prevEnvPck38 = $env:PAL_ASSETS_PACK_DIR
    $prevRaw38 = $env:PAL_RAW_DATA_DIR
    $prevGpuLock38 = $env:PAL_GPU_SLOT_LOCK_DIR
    try {
        Remove-Item Env:PAL_ASSETS_PACK_DIR -ErrorAction SilentlyContinue
        Remove-Item Env:PAL_RAW_DATA_DIR -ErrorAction SilentlyContinue
        $env:PAL_GPU_SLOT_LOCK_DIR = Join-Path $pckRoot38 'gpu-slots'

        # 38a. Explicit CLI dir resolves cleanly, extracts PrepareSignature, and maps GoldensDir from raw:sha256-...
        $cfgCli = Resolve-T3ExternalAssetPackConfig -RepositoryRoot $wtClean38 -ExplicitPackDir $validPckDir38 -EnvPackDir $null -Scope 'full'
        Assert-Equal $true $cfgCli.Enabled 'valid explicit --assets-pck-dir must enable external pck mode'
        Assert-Equal 'cli' $cfgCli.Source 'explicit dir source must be cli'
        Assert-Equal ([IO.Path]::GetFullPath($validPckDir38)) $cfgCli.PackDir 'resolved PackDir must match explicit dir'
        Assert-True ($cfgCli.GoldensDir -match 'goldens[\\/]+0123456789abcdef$') "GoldensDir must derive from PrepareSignature raw hash; got: $($cfgCli.GoldensDir)"

        # 38b. PAL_ASSETS_PACK_DIR env var resolves cleanly
        $cfgEnv = Resolve-T3ExternalAssetPackConfig -RepositoryRoot $wtClean38 -EnvPackDir $validPckDir38 -Scope 'default'
        Assert-Equal $true $cfgEnv.Enabled 'valid PAL_ASSETS_PACK_DIR must enable external pck mode'
        Assert-Equal 'env' $cfgEnv.Source 'env dir source must be env'

        # 38c. Worktree-local .artifacts/asset-packs auto-detection when complete dual base pack exists
        $cfgLocal = Resolve-T3ExternalAssetPackConfig -RepositoryRoot $wtLocal38 -EnvPackDir $null -Scope 'default'
        Assert-Equal $true $cfgLocal.Enabled 'complete worktree-local .artifacts/asset-packs must auto-enable external pck mode'
        Assert-Equal 'worktree-local' $cfgLocal.Source 'worktree-local source must be worktree-local'

        # 38d. Clean worktree without explicit dir/env or local packs falls back to shared cache (backward compatible)
        $cfgClean = Resolve-T3ExternalAssetPackConfig -RepositoryRoot $wtClean38 -EnvPackDir $null -Scope 'default'
        Assert-Equal $false $cfgClean.Enabled 'clean worktree without packs must keep shared-cache path'
        Assert-Equal 'shared-cache' $cfgClean.Source 'clean worktree source must be shared-cache'

        # 38e. Incomplete worktree-local dir (only pal-assets.pck) does NOT auto-enable external pck mode
        $wtPartial38 = Join-Path $pckRoot38 'wt-partial'
        [void][IO.Directory]::CreateDirectory((Join-Path $wtPartial38 '.artifacts/asset-packs'))
        Copy-Item -LiteralPath (Join-Path $validPckDir38 'pal-assets.pck') -Destination (Join-Path $wtPartial38 '.artifacts/asset-packs/pal-assets.pck')
        $cfgPartial = Resolve-T3ExternalAssetPackConfig -RepositoryRoot $wtPartial38 -EnvPackDir $null -Scope 'default'
        Assert-Equal $false $cfgPartial.Enabled 'incomplete worktree-local packs must not auto-enable external pck mode'

        # 38f. Front-door test e2e --gpu --assets-pck-dir <valid> skips Initialize-T3Assets (no PAL_RAW_DATA_DIR needed) and preserves src/Pal.Game/Assets/T3Real
        $fakeGodotMissing38 = Join-Path $pckRoot38 'missing-godot-sentinel.exe'
        $skipCacheOut38 = Join-Path $workDir 'e2e-pck-skip-cache-out'
        $skipCacheRes38 = Invoke-Pal @('test', 'e2e', '--gpu', '--repo-root', $wtLocal38, '--assets-pck-dir', $validPckDir38, '--godot-path', $fakeGodotMissing38, '--out', $skipCacheOut38)
        Assert-Equal 1 $skipCacheRes38.ExitCode 'expected exit 1 only from sentinel missing godot binary'
        Assert-True ($skipCacheRes38.StdOut -match 'Using external read-only \.pck asset packs \(cli; shared cache prepare & T3Real link skipped\)') "expected external pck banner; stdout=$($skipCacheRes38.StdOut)"
        Assert-True ((Normalize-Diag $skipCacheRes38.StdErr) -match 'Configured Godot executable not found') "expected failure at Godot resolution after skipping shared cache; stderr=$($skipCacheRes38.StdErr)"
        Assert-True ($skipCacheRes38.StdErr -notmatch 'PAL_RAW_DATA_DIR') 'external pck mode must not require PAL_RAW_DATA_DIR'
        Assert-Equal 'keep-untouched' ([IO.File]::ReadAllText($sentinelPath38, $utf8)) 'external pck mode must not overwrite src/Pal.Game/Assets/T3Real'

        # 38g. Front-door fail-closed: missing explicit --assets-pck-dir
        $missingDir38 = Join-Path $pckRoot38 'does-not-exist'
        $missDirOut38 = Join-Path $workDir 'e2e-pck-missing-dir-out'
        $missDirRes38 = Invoke-Pal @('test', 'e2e', '--gpu', '--repo-root', $wtLocal38, '--assets-pck-dir', $missingDir38, '--out', $missDirOut38)
        Assert-Equal 1 $missDirRes38.ExitCode 'missing explicit --assets-pck-dir must fail-closed with exit 1'
        $missDirErr38 = Normalize-Diag $missDirRes38.StdErr
        Assert-True ($missDirErr38 -match '--assets-pck-dir' -and $missDirErr38 -match 'will not fall back' -and $missDirErr38 -match '\./pal\.ps1 assets pack') "missing dir diagnostic incomplete: $($missDirRes38.StdErr)"

        # 38h. Front-door fail-closed: missing required pal-audio.pck
        $missAudioOut38 = Join-Path $workDir 'e2e-pck-missing-audio-out'
        $missAudioRes38 = Invoke-Pal @('test', 'e2e', '--gpu', '--repo-root', $wtLocal38, '--assets-pck-dir', $missingAudioDir38, '--out', $missAudioOut38)
        Assert-Equal 1 $missAudioRes38.ExitCode 'missing pal-audio.pck must fail-closed with exit 1'
        $missAudioErr38 = Normalize-Diag $missAudioRes38.StdErr
        Assert-True ($missAudioErr38 -match 'pal-audio\.pck' -and $missAudioErr38 -match 'will not fall back') "missing audio diagnostic incomplete: $($missAudioRes38.StdErr)"

        # 38i. Front-door fail-closed: incompatible manifest FormatVersion = 1 (expected 2)
        $badVerOut38 = Join-Path $workDir 'e2e-pck-bad-ver-out'
        $badVerRes38 = Invoke-Pal @('test', 'e2e', '--gpu', '--repo-root', $wtLocal38, '--assets-pck-dir', $badVerDir38, '--out', $badVerOut38)
        Assert-Equal 1 $badVerRes38.ExitCode 'incompatible manifest FormatVersion must fail-closed with exit 1'
        $badVerErr38 = Normalize-Diag $badVerRes38.StdErr
        Assert-True ($badVerErr38 -match 'FormatVersion 1' -and $badVerErr38 -match 'expected 2' -and $badVerErr38 -match '\./pal\.ps1 assets pack') "bad version diagnostic incomplete: $($badVerRes38.StdErr)"

        # 38j. Front-door fail-closed: invalid PAL_ASSETS_PACK_DIR never falls back to worktree-local packs
        $env:PAL_ASSETS_PACK_DIR = $missingDir38
        $badEnvOut38 = Join-Path $workDir 'e2e-pck-bad-env-out'
        $badEnvRes38 = Invoke-Pal @('test', 'e2e', '--gpu', '--repo-root', $wtLocal38, '--out', $badEnvOut38)
        Assert-Equal 1 $badEnvRes38.ExitCode 'invalid PAL_ASSETS_PACK_DIR must fail-closed even when worktree-local packs exist'
        $badEnvErr38 = Normalize-Diag $badEnvRes38.StdErr
        Assert-True ($badEnvErr38 -match 'PAL_ASSETS_PACK_DIR' -and $badEnvErr38 -match 'will not fall back') "bad env diagnostic incomplete: $($badEnvRes38.StdErr)"

        # 38k. Fail-closed on explicit empty --assets-pck-dir "", whitespace PAL_ASSETS_PACK_DIR "   ", and truncated/corrupt GDPC .pck
        $emptyCliErr = ''
        try { [void](Resolve-T3ExternalAssetPackConfig -RepositoryRoot $wtLocal38 -ExplicitPackDir '' -EnvPackDir $null -Scope 'default') } catch { $emptyCliErr = $_.Exception.Message }
        Assert-True ($emptyCliErr -match '--assets-pck-dir cannot be empty' -and $emptyCliErr -match 'will not fall back') "empty ExplicitPackDir must fail-closed; got: $emptyCliErr"

        $emptyCliRes38 = Invoke-Pal @('test', 'e2e', '--gpu', '--repo-root', $wtLocal38, '--assets-pck-dir', '', '--out', (Join-Path $workDir 'e2e-pck-empty-cli-out'))
        Assert-Equal 1 $emptyCliRes38.ExitCode 'CLI --assets-pck-dir "" must fail-closed with exit 1'
        Assert-True ((Normalize-Diag $emptyCliRes38.StdErr) -match '--assets-pck-dir') "CLI empty --assets-pck-dir must mention --assets-pck-dir; stderr=$($emptyCliRes38.StdErr)"

        $env:PAL_ASSETS_PACK_DIR = '   '
        $wsEnvRes38 = Invoke-Pal @('test', 'e2e', '--gpu', '--repo-root', $wtLocal38, '--out', (Join-Path $workDir 'e2e-pck-ws-env-out'))
        Assert-Equal 1 $wsEnvRes38.ExitCode 'whitespace PAL_ASSETS_PACK_DIR must fail-closed with exit 1'
        $wsEnvErr38 = Normalize-Diag $wsEnvRes38.StdErr
        Assert-True ($wsEnvErr38 -match 'PAL_ASSETS_PACK_DIR' -and $wsEnvErr38 -match 'will not fall back') "whitespace PAL_ASSETS_PACK_DIR diagnostic incomplete: $($wsEnvRes38.StdErr)"

        $truncPckPath38 = Join-Path $pckRoot38 'truncated.pck'
        $truncHeader38 = New-Object byte[] 40
        [Array]::Copy([Text.Encoding]::ASCII.GetBytes('GDPC'), 0, $truncHeader38, 0, 4)
        $truncHeader38[4] = 3 # GDPC v3 but only 40 bytes (< 108 minimum)
        [IO.File]::WriteAllBytes($truncPckPath38, $truncHeader38)
        $truncErr = ''
        try { [void](Read-ExternalAssetPackManifest -PackPath $truncPckPath38 -ManifestUri 'res://Assets/T3Real/Packs/pal-assets.manifest.tres') } catch { $truncErr = $_.Exception.Message }
        Assert-True ($truncErr -match 'truncated' -and $truncErr -match 'GDPC v3') "truncated GDPC must emit clean formatted diagnostic; got: $truncErr"

        # 38l. Backward compatibility: no --assets-pck-dir, no PAL_ASSETS_PACK_DIR, no worktree-local packs -> hits existing PAL_RAW_DATA_DIR shared cache path
        Remove-Item Env:PAL_ASSETS_PACK_DIR -ErrorAction SilentlyContinue
        $compatOut38 = Join-Path $workDir 'e2e-pck-compat-out'
        $compatRes38 = Invoke-Pal @('test', 'e2e', '--gpu', '--repo-root', $wtClean38, '--out', $compatOut38)
        Assert-Equal 1 $compatRes38.ExitCode 'shared-cache fallback without PAL_RAW_DATA_DIR must exit 1'
        Assert-True ((Normalize-Diag $compatRes38.StdErr) -match 'PAL_RAW_DATA_DIR is not set') "backward-compatible path must require PAL_RAW_DATA_DIR; stderr=$($compatRes38.StdErr)"
    } finally {
        if ($null -eq $prevEnvPck38) { Remove-Item Env:PAL_ASSETS_PACK_DIR -ErrorAction SilentlyContinue }
        else { $env:PAL_ASSETS_PACK_DIR = $prevEnvPck38 }
        if ($null -eq $prevRaw38) { Remove-Item Env:PAL_RAW_DATA_DIR -ErrorAction SilentlyContinue }
        else { $env:PAL_RAW_DATA_DIR = $prevRaw38 }
        if ($null -eq $prevGpuLock38) { Remove-Item Env:PAL_GPU_SLOT_LOCK_DIR -ErrorAction SilentlyContinue }
        else { $env:PAL_GPU_SLOT_LOCK_DIR = $prevGpuLock38 }
    }
    Pass 'External read-only .pck front-door resolution, fail-closed validation, worktree-local auto-detect, and shared-cache backward compatibility'

    # Case 39: M14-10 Layer C consumed-assets gate (pass on full contract + red-light fail-closed on 0 hits)
    $layerCGate = Join-Path $repoRoot 'scripts/Test-ConsumedAssetsGate.ps1'
    Assert-True (Test-Path -LiteralPath $layerCGate -PathType Leaf) 'Test-ConsumedAssetsGate.ps1 must exist'
    $layerCDir = Join-Path $workDir 'layer-c-gate'
    [void][IO.Directory]::CreateDirectory($layerCDir)
    $goodConsumed = Join-Path $layerCDir 'good-consumed.json'
    [IO.File]::WriteAllText($goodConsumed, (@{
        formatVersion = 1
        categories = @{
            fbp = @{ '2' = 1 }
            uiSlice = @{ '0' = 2; '18' = 3; '40' = 1; '44' = 2; '66' = 4; '69' = 2 }
        }
        uiSpriteSummary = @{
            totalTrackedFrames = 71
            litCount = 6
            litFrames = @(0, 18, 40, 44, 66, 69)
            unlitFrames = @(1, 2)
        }
    } | ConvertTo-Json -Depth 6), [Text.UTF8Encoding]::new($false))
    $goodGateOut = & pwsh -NoProfile -NonInteractive -File $layerCGate -ConsumedJsonPath $goodConsumed -Profile all 2>&1
    Assert-Equal 0 $LASTEXITCODE "Layer C gate must pass when all required contracts have >=1 hit; output: $($goodGateOut -join ' ')"
    Assert-True (($goodGateOut -join "`n") -match 'gpSpriteUI 6/71 lit') 'Layer C gate must print gpSpriteUI coverage summary'

    $badConsumed = Join-Path $layerCDir 'bad-consumed-zero-hit.json'
    [IO.File]::WriteAllText($badConsumed, (@{
        formatVersion = 1
        categories = @{
            fbp = @{ '2' = 1 }
            uiSlice = @{ '0' = 1; '44' = 1 }
        }
        uiSpriteSummary = @{
            totalTrackedFrames = 71
            litCount = 2
            litFrames = @(0, 44)
            unlitFrames = @(18, 40, 66, 69)
        }
    } | ConvertTo-Json -Depth 6), [Text.UTF8Encoding]::new($false))
    $badGateOut = & pwsh -NoProfile -NonInteractive -File $layerCGate -ConsumedJsonPath $badConsumed -Profile all 2>&1
    Assert-Equal 1 $LASTEXITCODE 'Layer C gate must fail closed (exit 1) when any required asset has 0 hits'
    Assert-True (($badGateOut -join "`n") -match 'uiSlice#18') 'Layer C gate failure must name missing asset uiSlice#18'
    Pass 'M14-10 Layer C consumed-assets gate positive pass, gpSpriteUI coverage summary, and 0-hit red-light fail-closed'

    # Case 47: M13-2 retro guardrails (walk_to battle.active deadlock hygiene, pal.ps1 inspect CLI, solve-battle --summary/--batch guard)
    $retroDir = Join-Path $workDir 'retro-47'
    $retroScenarios = Join-Path $retroDir 'tests/Pal.Game.Tests/E2E/Scenarios'
    [void][IO.Directory]::CreateDirectory($retroScenarios)
    $deadlockYaml = Join-Path $retroScenarios 'deadlock-walk.yaml'
    [IO.File]::WriteAllText($deadlockYaml, @"
name: deadlock-walk
version: "1"
steps:
  - action: walk_to
    targetX: 160
    targetY: 112
    autoBattleOnEncounter: true
    battleGoal: win-or-escape
    condition: "worldBattle.active == false"
"@, $utf8)
    $hygieneScript = Join-Path $repoRoot 'scripts/Test-RepoHygiene.ps1'
    $deadlockRes = Invoke-PowerShellScript -ScriptPath $hygieneScript -Arguments @('-RepositoryRoot', $retroDir)
    Assert-True ($deadlockRes.ExitCode -ne 0) 'Test-RepoHygiene must reject walk_to autoBattleOnEncounter with worldBattle.active in condition'
    Assert-True ($deadlockRes.StdErr -match '\[hygiene:e2e-walk-battle-deadlock\]') "Expected deadlock diagnostic; got: $($deadlockRes.StdErr)"

    $inspHelp = Invoke-PowerShellScript -ScriptPath (Join-Path $repoRoot 'pal.ps1') -Arguments @('inspect', '--help')
    Assert-Equal 0 $inspHelp.ExitCode "pal.ps1 inspect --help must exit 0; stderr=$($inspHelp.StdErr)"
    Assert-True ($inspHelp.StdOut -match '--corpus-audit') 'pal.ps1 inspect --help must list --corpus-audit'

    $prevRaw47 = $env:PAL_RAW_DATA_DIR
    try {
        Remove-Item Env:PAL_RAW_DATA_DIR -ErrorAction SilentlyContinue
        $inspMissing = Invoke-PowerShellScript -ScriptPath (Join-Path $repoRoot 'pal.ps1') -Arguments @('inspect', '--scene', '1')
        Assert-Equal 1 $inspMissing.ExitCode 'pal.ps1 inspect without raw MKF dir must fail closed (exit 1)'
    } finally {
        if ($null -eq $prevRaw47) { Remove-Item Env:PAL_RAW_DATA_DIR -ErrorAction SilentlyContinue } else { $env:PAL_RAW_DATA_DIR = $prevRaw47 }
    }

    $sbSummaryBatch = Invoke-PowerShellScript -ScriptPath (Join-Path $repoRoot 'pal.ps1') -Arguments @('solve-battle', '--summary', '--batch', (Join-Path $retroDir 'b.json'), '--out', (Join-Path $retroDir 'out'))
    Assert-Equal 1 $sbSummaryBatch.ExitCode 'pal.ps1 solve-battle --summary --batch must fail closed (exit 1)'
    Pass 'M13-2 retro guardrails: walk_to battle.active deadlock check, pal.ps1 inspect CLI, and solve-battle --summary guard'

    $completed = $true
    Write-Host "PASS PalFrontDoor regression: $passedCount cases."
} finally {
    if ($completed -and -not $EvidenceDirectory -and (Test-Path -LiteralPath $workDir)) {
        Remove-Item -LiteralPath $workDir -Recurse -Force
    } elseif (-not $completed) {
        Write-Host "PalFrontDoor regression failed; evidence retained at $workDir"
    }
}
