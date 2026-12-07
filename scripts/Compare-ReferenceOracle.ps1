# Local thin wrapper for out-of-repo Reference Oracle (PAL_REFERENCE_RUNNER_DIR) comparison & L4 bundle prep (ADR-0012 / M12-5 #379).
# - Strictly enforces PAL_REFERENCE_RUNNER_DIR is outside the repository root (never reference/sdlpal/).
# - Acquires worktree engine serial lock + global Reference Oracle exclusive mutex (strictly mutually exclusive with all real GPU E2E slots).
# - Writes all comparison manifests & review templates strictly under gitignored .artifacts/.
[CmdletBinding()]
param(
    [ValidateSet('status', 'sync-save', 'compose-review')]
    [string]$Action = 'status',
    [string]$BundleManifest = '',
    [string]$RpgSourcePath = '',
    [string]$TargetRpgName = '1.rpg',
    [string]$OutDir = '',
    [string]$RepositoryRoot = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)

$repoRoot = if (-not [string]::IsNullOrWhiteSpace($RepositoryRoot)) {
    [IO.Path]::GetFullPath($RepositoryRoot)
} else {
    [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
}

Import-Module (Join-Path $PSScriptRoot 'pal/PalCommon.psm1') -Force

function Test-PathInside {
    param([string]$Child, [string]$Parent)
    $cmp = if ($IsWindows) { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
    $c = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Child))
    $p = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Parent))
    return $c.Equals($p, $cmp) -or $c.StartsWith($p + [IO.Path]::DirectorySeparatorChar, $cmp)
}

function Assert-ValidOutOfRepoOracleDir {
    param([string]$RepoRootPath)
    $oracleDir = $env:PAL_REFERENCE_RUNNER_DIR
    if ([string]::IsNullOrWhiteSpace($oracleDir)) {
        throw 'PAL_REFERENCE_RUNNER_DIR is not set. Configure an out-of-repo Reference Oracle directory before running local Oracle comparison.'
    }
    $fullOracle = [IO.Path]::GetFullPath($oracleDir)
    if (Test-PathInside -Child $fullOracle -Parent $RepoRootPath) {
        throw 'PAL_REFERENCE_RUNNER_DIR must reside strictly OUTSIDE the repository root (reference/sdlpal/ is read-only and never executed).'
    }
    if (-not (Test-Path -LiteralPath $fullOracle -PathType Container)) {
        throw 'PAL_REFERENCE_RUNNER_DIR directory does not exist (private path omitted).'
    }
    return $fullOracle
}

$resolvedOut = if (-not [string]::IsNullOrWhiteSpace($OutDir)) {
    Resolve-PathUnderRoot -Root $repoRoot -Path $OutDir
} else {
    Join-Path $repoRoot '.artifacts/oracle-review'
}
$artifactsRoot = Join-Path $repoRoot '.artifacts'
if (-not (Test-PathInside -Child $resolvedOut -Parent $artifactsRoot)) {
    throw 'Compare-ReferenceOracle -OutDir must reside under gitignored .artifacts/.'
}

Invoke-WithPalEngineSerialLock -OwnerLabel "reference-oracle-$Action" -RepositoryRoot $repoRoot -ScriptBlock {
Invoke-WithPalReferenceOracleLock -OwnerLabel "reference-oracle-$Action" -RepositoryRoot $repoRoot -ScriptBlock {
    switch ($Action) {
        'status' {
            $oracleDir = Assert-ValidOutOfRepoOracleDir -RepoRootPath $repoRoot
            $hasExe = @(Get-ChildItem -LiteralPath $oracleDir -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -match 'sdlpal' }).Count -gt 0
            Write-Output "Reference Oracle ready: configured=true; outsideRepo=true; runnerBinaryDetected=$hasExe (private path omitted)"
        }
        'sync-save' {
            $oracleDir = Assert-ValidOutOfRepoOracleDir -RepoRootPath $repoRoot
            if ([string]::IsNullOrWhiteSpace($RpgSourcePath) -or -not (Test-Path -LiteralPath $RpgSourcePath -PathType Leaf)) {
                throw 'sync-save requires an existing -RpgSourcePath (.RPG save anchor).'
            }
            if ($TargetRpgName -notmatch '^[1-5]\.rpg$') {
                throw "TargetRpgName must match ^[1-5]\.rpg$, got '$TargetRpgName'."
            }
            Copy-Item -LiteralPath $RpgSourcePath -Destination (Join-Path $oracleDir $TargetRpgName) -Force
            Write-Output "Reference Oracle save anchor synced to slot '$TargetRpgName' (private path omitted)."
        }
        'compose-review' {
            $oracleDir = Assert-ValidOutOfRepoOracleDir -RepoRootPath $repoRoot
            if ([string]::IsNullOrWhiteSpace($BundleManifest) -or -not (Test-Path -LiteralPath $BundleManifest -PathType Leaf)) {
                throw 'compose-review requires an existing -BundleManifest (checkpoint-manifest.json).'
            }
            [void][IO.Directory]::CreateDirectory($resolvedOut)
            $bundle = [IO.File]::ReadAllText($BundleManifest, [Text.Encoding]::UTF8) | ConvertFrom-Json
            $anchors = [Collections.Generic.List[object]]::new()
            foreach ($cp in @($bundle.Checkpoints)) {
                $anchors.Add([ordered]@{
                    anchorId       = [string]$cp.CheckpointId
                    segment        = [string]$cp.SegmentName
                    frameName      = [string]$cp.FrameName
                    godotFramePath = [string]$cp.ScreenshotPath
                    visual         = 'pending'
                    state          = 'pending'
                    audio          = 'pending'
                    verdict        = 'pending'
                })
            }
            $template = [ordered]@{
                schemaVersion  = 1
                bundleManifest = (([IO.Path]::GetRelativePath($repoRoot, [IO.Path]::GetFullPath($BundleManifest))) -replace '\\', '/')
                commitSha      = if ($bundle.PSObject.Properties['CommitSha']) { [string]$bundle.CommitSha } else { '' }
                reviewedAtUtc  = (Get-Date).ToUniversalTime().ToString('o')
                anchorsChecked = @($anchors)
                findings       = @()
                summary        = [ordered]@{
                    p0Count     = 0
                    p1Count     = 0
                    p2Count     = 0
                    exemptCount = 0
                    p0P1Zeroed  = $true
                }
            }
            $outFile = Join-Path $resolvedOut 'l4-review-template.json'
            [IO.File]::WriteAllText($outFile, (($template | ConvertTo-Json -Depth 10) + "`n"), [Text.UTF8Encoding]::new($false))
            Write-Output "L4 review template written to .artifacts ($(@($anchors).Count) checkpoint(s))."
        }
    }
}
}
