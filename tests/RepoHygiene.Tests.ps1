[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot -Parent
$scriptPath = Join-Path $repoRoot 'scripts/Test-RepoHygiene.ps1'
$utf8 = [Text.UTF8Encoding]::new($false)
$workDir = Join-Path ([IO.Path]::GetTempPath()) ("repo-hygiene-tests-" + [guid]::NewGuid().ToString('N'))
$count = 0

function Put([string]$Rel, [string]$Text) {
    $full = Join-Path $workDir $Rel
    [void][IO.Directory]::CreateDirectory((Split-Path $full -Parent))
    [IO.File]::WriteAllText($full, $Text, $utf8)
}

function Reset-Fixture {
    if (Test-Path -LiteralPath $workDir) { Remove-Item -LiteralPath $workDir -Recurse -Force }
    [void][IO.Directory]::CreateDirectory($workDir)
    Put 'README.md' "# Root`n`nSee [Docs](docs/README.md) and [Arch](ARCHITECTURE.md#overview).`n"
    Put 'AGENTS.md' "# Agents`n`nSee [Docs](docs/README.md).`n"
    Put 'ARCHITECTURE.md' "# Architecture`n`n## Overview`n`nDetails.`n"
    Put 'docs/README.md' "# Docs`n`n- [Guide](design/guide.md#section-one)`n- [Archive](archive/README.md)`n"
    Put 'docs/design/guide.md' "# Guide`n`n## Section One`n`nSee [self](#section-one).`n"
    Put 'docs/archive/README.md' "# Archive Index`n"
    Put 'docs/archive/design/old.md' "# Old Archived Doc`n"
}

function Check([string]$Name, [int]$ExpectedExit, [string]$ExpectedPattern) {
    $output = & pwsh -NoProfile -NonInteractive -File $scriptPath -RepositoryRoot $workDir -AllDocs 2>&1
    $code = $LASTEXITCODE
    $joined = ($output | ForEach-Object { [string]$_ }) -join "`n"
    if ($code -ne $ExpectedExit) {
        throw "FAIL [$Name]: expected exit $ExpectedExit, got $code. Output:`n$joined"
    }
    if ($ExpectedPattern -and $joined -notmatch $ExpectedPattern) {
        throw "FAIL [$Name]: expected pattern '$ExpectedPattern' not found. Output:`n$joined"
    }
    $script:count++
    Write-Host "PASS $Name"
}

try {
    Reset-Fixture
    Check 'valid links, valid cross/self anchors, and exempted archive doc pass' 0 'PASS repo-hygiene'

    Reset-Fixture
    Put 'docs/README.md' "# Docs`n`n- [Guide](design/guide.md#missing-anchor)`n- [Archive](archive/README.md)`n"
    Check 'broken cross-doc #anchor rejected' 1 '\[hygiene:broken-anchor\]'

    Reset-Fixture
    Put 'docs/design/guide.md' "# Guide`n`n## Section One`n`nSee [bad](#nonexistent).`n"
    Check 'broken intra-doc #anchor rejected' 1 '\[hygiene:broken-anchor\]'

    Reset-Fixture
    Put 'docs/design/orphan.md' "# Orphan`n`nNobody links here.`n"
    Check 'orphan active doc rejected' 1 '\[hygiene:orphan-doc\]'

    Reset-Fixture
    Put 'docs/design/guide.md' "# Guide`n`n## Section One`n`n``````markdown`n[fake](missing.md#bad)`n```````n"
    Check 'links inside fenced code blocks ignored' 0 'PASS repo-hygiene'

    Reset-Fixture
    Put 'data/raw/README.md' "# Raw`n`nSee [Broken](../../README.md#nonexistent-heading).`n"
    Check 'non-docs markdown broken anchor rejected' 1 '\[hygiene:broken-anchor\]'

    Reset-Fixture
    Put 'data/raw/README.md' "# Raw`n`nPath: C:/Users/alice/scoop/godot.exe`n"
    Check 'machine-specific personal path in markdown rejected' 1 '\[hygiene:private-path\]'

    Reset-Fixture
    Put 'scripts/Test-M0.ps1' "# retired`n"
    Check 'retired legacy script rejected' 1 '\[hygiene:retired-script\]'

    Reset-Fixture
    Put 'scripts/CheckProc.ps1' "Get-CimInstance Win32_Process`n"
    Check 'external process CommandLine/Win32_Process scraping rejected' 1 '\[hygiene:process-privacy\]'

    Reset-Fixture
    Put 'tests/unit.runsettings' "<RunSettings><RunConfiguration><TreatNoTestsAsError>false</TreatNoTestsAsError></RunConfiguration></RunSettings>`n"
    Check 'weakened unit.runsettings rejected' 1 '\[hygiene:runsettings-strict\]'

    Reset-Fixture
    Put 'tests/Pal.Game.Tests/Tests/BadObserver.tscn' "[gd_scene load_steps=2 format=3]`n[ext_resource type=`"Script`" path=`"res://Tests/BadObserver.cs`" id=`"1`"]`n[node name=`"Bad`" type=`"Node`"]`nscript = ExtResource(`"1`")`n"
    Put 'tests/Pal.Game.Tests/Tests/BadObserver.cs' "namespace Pal.Game.Tests; public class BadObserver {}"
    Put 'tests/Pal.Game.Tests/Tests/BadObserver.cs.uid' "uid://1234"
    Check 'standalone observer missing EnsureMounted rejected' 1 '\[hygiene:observer-mount\]'

    foreach ($retiredDir in @('samples', 'src/Pal.Game/Samples', 'src/Pal.Core/Legacy', 'tests/Pal.Game.Tests/Tests/Fixtures')) {
        Reset-Fixture
        [void][IO.Directory]::CreateDirectory((Join-Path $workDir $retiredDir))
        Check "retired directory $retiredDir rejected" 1 '\[hygiene:retired-dir\]'
    }

    foreach ($retiredPrep in @('Prepare-BattleContext.ps1', 'Prepare-BattleData.ps1', 'Prepare-GameScene.ps1', 'Prepare-StoryPackage.ps1')) {
        Reset-Fixture
        Put "scripts/$retiredPrep" "# retired`n"
        Check "retired prepare script $retiredPrep rejected" 1 '\[hygiene:retired-script\]'
    }

    foreach ($retiredLit in @('Assets/T3Real', 'IncludeLegacySlices', 'MountNativeImports', '--story-profile', '--dynamic-profile', '--world-manifest', 'assets prepare')) {
        Reset-Fixture
        Put 'src/Pal.Game/Scripts/Leak.cs' "namespace Pal.Game; class Leak { const string X = `"$retiredLit`"; }`n"
        Put 'src/Pal.Game/Scripts/Leak.cs.uid' "uid://1234"
        Check "retired contract literal $retiredLit rejected" 1 '\[hygiene:retired-literal\]'
    }

    Reset-Fixture
    Put '.agents/skills/sample/SKILL.md' "# Sample`nRun ./pal.ps1 assets prepare`n"
    Check 'retired literal inside .agents/skills rejected' 1 '\[hygiene:retired-literal\]'
} finally {
    if (Test-Path -LiteralPath $workDir) { Remove-Item -LiteralPath $workDir -Recurse -Force }
}

Write-Host "PASS RepoHygiene regression: $count cases."
