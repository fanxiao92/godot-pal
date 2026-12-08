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
    Assert-True ($helpRes.StdOut -match 'test affected' -and $helpRes.StdOut -match 'ci\s+dotnet' -and $helpRes.StdOut -match 'godot install' -and $helpRes.StdOut -match 'assets prepare' -and $helpRes.StdOut -match 'report') 'help output must list all 5 top-level commands'
    Pass 'help lists all 5 top-level commands'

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
    Assert-SetEqual @('core-unit', 'extract-unit', 'extract-integration', 'prepare', 'game:Smoke') $selCore.Targets 'Pal.Core only -> Core/Extract/Prepare + game:Smoke'
    Pass 'affected selection: Pal.Core only -> Core/Extract/Prepare + game:Smoke'

    $selExtract = Resolve-AffectedSelection -RepositoryRoot $repoRoot -ChangedFiles @('tools/Pal.Extract/Program.cs')
    Assert-Equal 'targeted' $selExtract.Mode 'Pal.Extract -> targeted'
    Assert-SetEqual @('extract-unit', 'extract-integration', 'prepare') $selExtract.Targets 'Pal.Extract -> extract-unit, extract-integration, prepare'
    Pass 'affected selection: Pal.Extract -> extract-unit, extract-integration, prepare'

    $selLra = Resolve-AffectedSelection -RepositoryRoot $repoRoot -ChangedFiles @('tools/long-running-agent/policy.ts')
    Assert-Equal 'targeted' $selLra.Mode 'LRA -> targeted'
    Assert-SetEqual @('lra') $selLra.Targets 'LRA -> lra'
    Pass 'affected selection: LRA -> lra target'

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
    Assert-SetEqual @('unmapped/random.txt') $selUnknown.UnmatchedFiles 'unmatched path must be reported'
    Pass 'affected selection: unknown path safely falls back to full'

    $selForceAll = Resolve-AffectedSelection -RepositoryRoot $repoRoot -ChangedFiles @('docs/README.md') -ForceAll
    Assert-Equal 'full' $selForceAll.Mode '--all must override pure docs to full'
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
    Assert-Equal 'v4-r1' $defScope.CacheDirSuffix 'default T3 prepare scope must salt cache dir to v4-r1 for ADR-0011 compressed cache'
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
    Assert-Equal 'v4-full-r1' $fullScope.CacheDirSuffix 'full T3 prepare scope must salt cache dir to v4-full-r1'
    Assert-Equal $false $fullScope.IncludeLegacySlices 'full T3 prepare scope must skip legacy Scene4 and authored battle slices'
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
    Assert-True ('scene4' -notin $fullPlanNames -and 'story-packages' -notin $fullPlanNames) 'full plan must skip legacy scene4 and story-packages'
    Assert-True ('summon-sprites' -notin $fullPlanNames) 'full plan must omit deprecated summon-sprites subdomain'
    Assert-True ('world' -in $fullPlanNames -and 'dialogue' -in $fullPlanNames -and 'audio' -in $fullPlanNames -and 'cutscenes' -in $fullPlanNames -and 'enemy-sprites' -in $fullPlanNames -and 'fighter-sprites' -in $fullPlanNames -and 'item-bitmaps' -in $fullPlanNames -and 'campaign-data' -in $fullPlanNames) 'full plan must include all campaign domains'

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

    # Verify test e2e forwards --scope to T3 scope validation
    $e2eScopeOut = Join-Path $workDir 'e2e-bad-scope-out'
    $e2eScopeRes = Invoke-Pal @('test', 'e2e', '--gpu', '--scope', 'bogus', '--out', $e2eScopeOut)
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

    # Case 22: check-ledger passes when synced and detects drift on an isolated copy (never mutates tracked repo files)
    $ledgerRes = Invoke-Pal @('test', 'check-ledger')
    Assert-Equal 0 $ledgerRes.ExitCode "check-ledger on synced repo must exit 0; stderr=$($ledgerRes.Stderr)"
    Import-Module (Join-Path $repoRoot 'scripts/pal/CapabilityLedger.psm1') -Force
    $tamperedLedger = Join-Path $workDir 'tampered-capabilities-ledger.md'
    $origLedgerText = [IO.File]::ReadAllText((Join-Path $repoRoot 'docs/generated/capabilities-ledger.md'), $utf8)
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
    [void][IO.Directory]::CreateDirectory((Join-Path $syncRepo '.agents/skills/verify'))
    [IO.File]::WriteAllText((Join-Path $syncRepo '.agents/skills/verify/SKILL.md'), "# verify`n", $utf8)
    $syncScript = Join-Path $repoRoot 'scripts/Sync-AgentSkills.ps1'
    & pwsh -NoProfile -NonInteractive -File $syncScript -RepositoryRoot $syncRepo | Out-Null
    Assert-Equal 0 $LASTEXITCODE 'first Sync-AgentSkills.ps1 run must exit 0'
    Assert-True (Test-Path -LiteralPath (Join-Path $syncRepo '.claude/skills/verify/SKILL.md') -PathType Leaf) 'bridged .claude/skills/verify/SKILL.md must be readable'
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
        Assert-True ($staleAllRes.StdErr -match 'world' -and $staleAllRes.StdErr -match 'audio' -and $staleAllRes.StdErr -match '\./pal\.ps1 assets prepare --scope full') "default --only all missing subdomains error must name both world and audio and prepare command; got: $($staleAllRes.StdErr)"

        $staleOut = Join-Path $workDir 'assets-pack-stale'
        $staleRes = Invoke-Pal @('assets', 'pack', '--only', 'audio', '--out', $staleOut)
        Assert-Equal 1 $staleRes.ExitCode 'assets pack with missing required subdomain must exit 1'
        Assert-True ($staleRes.StdErr -match 'audio' -and $staleRes.StdErr -notmatch '\bworld\b' -and $staleRes.StdErr -match '\./pal\.ps1 assets prepare --scope full') "missing audio subdomain error must name audio (not world) and prepare command; got: $($staleRes.StdErr)"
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

    # Case 32: M12-1 cross-process global engine serial lock & L1 engine anomaly scanner
    $prevLockEnv = $env:PAL_ENGINE_LOCK_PATH
    $testLockPath = Join-Path $workDir 'm12-serial-test.lock'
    try {
        $env:PAL_ENGINE_LOCK_PATH = $testLockPath
        # Same-process re-entrancy succeeds and releases cleanly
        $reentrantVal = Invoke-WithPalEngineSerialLock -OwnerLabel 'outer-test' -ScriptBlock {
            Invoke-WithPalEngineSerialLock -OwnerLabel 'inner-test' -ScriptBlock { 'ok-reentrant' }
        }
        Assert-Equal 'ok-reentrant' $reentrantVal 'same-process re-entrant engine lock must succeed'
        Assert-True (-not (Test-Path -LiteralPath "$testLockPath.owner.json")) 'owner metadata sidecar must be removed after lock release'

        # Cross-process contention must fail-closed with sanitized diagnostic
        $contendScript = Join-Path $workDir 'try-lock.ps1'
        $commonPathEsc = (Join-Path $repoRoot 'scripts/pal/PalCommon.psm1').Replace("'", "''")
        [IO.File]::WriteAllText($contendScript, "Import-Module '$commonPathEsc' -Force; Enter-PalEngineSerialLock -OwnerLabel 'contender'; Exit-PalEngineSerialLock`n", $utf8)
        Invoke-WithPalEngineSerialLock -OwnerLabel 'holder-test' -ScriptBlock {
            $contendRes = Invoke-PowerShellScript -ScriptPath $contendScript -Arguments @()
            Assert-True ($contendRes.ExitCode -ne 0) 'contending process must fail-closed when global engine lock is held'
            Assert-True ($contendRes.StdErr -match 'Global engine serial lock is already held' -and $contendRes.StdErr -match 'holder-test') "lock contention error must report sanitized owner; got: $($contendRes.StdErr)"
        }
        # After release, child process can acquire cleanly
        $afterRelRes = Invoke-PowerShellScript -ScriptPath $contendScript -Arguments @()
        Assert-Equal 0 $afterRelRes.ExitCode "child process must acquire lock after release; stderr=$($afterRelRes.StdErr)"

        # L1 engine/script anomaly scanner
        Assert-Equal 0 (@(Find-L1EngineLogAnomalies -LogText "PAL_GAME_READY:Core ready`nPassed! 10/10")).Count 'clean log must yield 0 L1 anomalies'
        $dirtyLog = "INFO ok`nERROR: SCRIPT ERROR: NullReferenceException`nShader compilation failed: pal_final_lut`nFailed loading resource: res://missing.tres`nWorldLoadFailureTerminal=true"
        $foundAnoms = @(Find-L1EngineLogAnomalies -LogText $dirtyLog)
        Assert-Equal 4 $foundAnoms.Count "dirty log must yield 4 L1 anomalies; got $($foundAnoms.Count)"
    } finally {
        if ($null -eq $prevLockEnv) { Remove-Item Env:PAL_ENGINE_LOCK_PATH -ErrorAction SilentlyContinue }
        else { $env:PAL_ENGINE_LOCK_PATH = $prevLockEnv }
    }
    Pass 'M12-1 cross-process global engine serial lock and L1 engine anomaly scanner'

    # Case 33: M12-5 Reference Oracle out-of-repo boundary, serial lock, and L4ReviewContract schema/sanitization
    Import-Module (Join-Path $repoRoot 'scripts/pal/L4ReviewContract.psm1') -Force
    $oracleScript = Join-Path $repoRoot 'scripts/Compare-ReferenceOracle.ps1'
    $prevOracleDir = $env:PAL_REFERENCE_RUNNER_DIR
    $prevLockEnv33 = $env:PAL_ENGINE_LOCK_PATH
    try {
        $env:PAL_ENGINE_LOCK_PATH = Join-Path $workDir 'm12-oracle-test.lock'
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
    }
    Pass 'M12-5 out-of-repo Reference Oracle boundary, serial lock, and L4ReviewContract validation'

    # Case 34: M14-8 Layer A assets audit (--scope full|default), sanitization, fail-closed, and prepare --scope full auto-audit hook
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

        $evObj = [byte[]]::new(32)
        [Buffers.Binary.BinaryPrimitives]::WriteUInt16LittleEndian($evObj.AsSpan(16), [uint16]10)
        $scenes = [byte[]]::new(24)
        [Buffers.Binary.BinaryPrimitives]::WriteUInt16LittleEndian($scenes.AsSpan(0), [uint16]1)
        [Buffers.Binary.BinaryPrimitives]::WriteUInt16LittleEndian($scenes.AsSpan(8), [uint16]2)
        [Buffers.Binary.BinaryPrimitives]::WriteUInt16LittleEndian($scenes.AsSpan(14), [uint16]1)
        [Buffers.Binary.BinaryPrimitives]::WriteUInt16LittleEndian($scenes.AsSpan(22), [uint16]1)
        $objs = [byte[]]::new(15 * 14)
        $scripts = [byte[]]::new(16)
        [Buffers.Binary.BinaryPrimitives]::WriteUInt16LittleEndian($scripts.AsSpan(0), [uint16]0x0099)
        [Buffers.Binary.BinaryPrimitives]::WriteUInt16LittleEndian($scripts.AsSpan(2), [uint16]1)
        [Buffers.Binary.BinaryPrimitives]::WriteUInt16LittleEndian($scripts.AsSpan(4), [uint16]50)
        [Buffers.Binary.BinaryPrimitives]::WriteUInt16LittleEndian($scripts.AsSpan(8), [uint16]0x0034)
        Write-SynthMkf -Dir $auditRaw -Name 'SSS.MKF' -Chunks @($evObj, $scenes, $objs, [byte[]]@(1, 2), $scripts)

        $roles = [byte[]]::new(900)
        for ($r = 0; $r -lt 6; $r++) {
            [Buffers.Binary.BinaryPrimitives]::WriteUInt16LittleEndian($roles.AsSpan((1 * 6 + $r) * 2), [uint16]$r)
            [Buffers.Binary.BinaryPrimitives]::WriteUInt16LittleEndian($roles.AsSpan((2 * 6 + $r) * 2), [uint16]($r + 1))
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

    $completed = $true
    Write-Host "PASS PalFrontDoor regression: $passedCount cases."
} finally {
    if ($completed -and -not $EvidenceDirectory -and (Test-Path -LiteralPath $workDir)) {
        Remove-Item -LiteralPath $workDir -Recurse -Force
    } elseif (-not $completed) {
        Write-Host "PalFrontDoor regression failed; evidence retained at $workDir"
    }
}
