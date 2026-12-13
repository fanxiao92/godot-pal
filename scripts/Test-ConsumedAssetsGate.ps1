<#
.SYNOPSIS
    Layer C runtime asset consumption gate for T3 E2E runs (#421 / M14-10).
    Validates sanitized consumed-assets.json against required asset contracts
    (any expected asset with 0 hits fails closed with exit 1) and prints a
    sanitized coverage summary including gpSpriteUI lit/unlit frames.
#>
param(
    [Parameter(Mandatory)][string]$ConsumedJsonPath,
    [ValidateSet('title', 'battle', 'menu', 'all', 'summary', 'custom')][string]$Profile = 'all',
    [string[]]$Profiles = @(),
    [string]$ContractJsonPath = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $ConsumedJsonPath -PathType Leaf)) {
    Write-Error "Consumed assets report missing: $ConsumedJsonPath"
    exit 1
}

$rawText = [IO.File]::ReadAllText($ConsumedJsonPath, [Text.Encoding]::UTF8)

# Sanitization guard: reject any machine-local absolute paths in consumed-assets.json
if ($rawText -match '[A-Za-z]:\\' -or $rawText -match '/Users/' -or $rawText -match '/home/') {
    Write-Error "Sanitization violation: consumed-assets.json must not contain machine-local absolute paths."
    exit 1
}

$doc = $rawText | ConvertFrom-Json
if ([int]$doc.formatVersion -ne 1) {
    Write-Error "Unsupported consumed-assets.json formatVersion: $($doc.formatVersion)"
    exit 1
}

function Get-HitCount {
    param([object]$Categories, [string]$Category, [int]$AssetId)
    if ($null -eq $Categories) { return 0 }
    $catProp = $Categories.PSObject.Properties[$Category]
    if ($null -eq $catProp -or $null -eq $catProp.Value) { return 0 }
    $idProp = $catProp.Value.PSObject.Properties[[string]$AssetId]
    if ($null -eq $idProp) { return 0 }
    return [int]$idProp.Value
}

$required = New-Object System.Collections.Generic.List[object]

$effectiveProfileLabel = $Profile
if (-not [string]::IsNullOrWhiteSpace($ContractJsonPath)) {
    if (-not (Test-Path -LiteralPath $ContractJsonPath -PathType Leaf)) {
        Write-Error "Custom contract JSON not found: $ContractJsonPath"
        exit 1
    }
    $contractDoc = ([IO.File]::ReadAllText($ContractJsonPath, [Text.Encoding]::UTF8)) | ConvertFrom-Json
    foreach ($req in @($contractDoc.required)) {
        $required.Add([pscustomobject]@{
            category = [string]$req.category
            id       = [int]$req.id
            minHits  = if ($req.PSObject.Properties['minHits']) { [int]$req.minHits } else { 1 }
        })
    }
} elseif ($Profiles.Count -gt 0 -or $Profile -ne 'summary') {
    $rawList = if ($Profiles.Count -gt 0) { @($Profiles) } elseif ($Profile -eq 'all') { @('title', 'battle', 'menu') } else { @($Profile) }
    $expanded = New-Object System.Collections.Generic.List[string]
    foreach ($item in $rawList) {
        foreach ($token in @($item -split ',' | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })) {
            if ($token -eq 'all') {
                foreach ($d in @('title', 'battle', 'menu')) {
                    if (-not $expanded.Contains($d)) { $expanded.Add($d) }
                }
            } elseif ($token -in @('title', 'battle', 'menu')) {
                if (-not $expanded.Contains($token)) { $expanded.Add($token) }
            } else {
                Write-Error "Unsupported Layer C consumed-assets profile: '$token'. Expected one of: title, battle, menu, all."
                exit 1
            }
        }
    }
    if ($expanded.Count -eq 0) {
        Write-Error "Layer C consumed-assets gate requires at least one domain profile (title, battle, menu)."
        exit 1
    }
    $effectiveProfileLabel = if ($expanded.Count -eq 3) { 'all' } else { ($expanded -join '+') }
    foreach ($p in $expanded) {
        switch ($p) {
            'title' {
                $required.Add([pscustomobject]@{ category = 'fbp'; id = 2; minHits = 1 })
                $required.Add([pscustomobject]@{ category = 'uiSlice'; id = 44; minHits = 1 })
            }
            'battle' {
                $required.Add([pscustomobject]@{ category = 'uiSlice'; id = 18; minHits = 1 })
                $required.Add([pscustomobject]@{ category = 'uiSlice'; id = 40; minHits = 1 })
                $required.Add([pscustomobject]@{ category = 'uiSlice'; id = 66; minHits = 1 })
            }
            'menu' {
                $required.Add([pscustomobject]@{ category = 'uiSlice'; id = 0; minHits = 1 })
                $required.Add([pscustomobject]@{ category = 'uiSlice'; id = 69; minHits = 1 })
            }
        }
    }
}

$failures = New-Object System.Collections.Generic.List[string]
foreach ($req in $required) {
    $hits = Get-HitCount -Categories $doc.categories -Category $req.category -AssetId $req.id
    if ($hits -lt $req.minHits) {
        $failures.Add("$($req.category)#$($req.id) (hits=$hits, required>=$($req.minHits))")
    }
}

$litCount = if ($doc.uiSpriteSummary) { [int]$doc.uiSpriteSummary.litCount } else { 0 }
$totalTracked = if ($doc.uiSpriteSummary) { [int]$doc.uiSpriteSummary.totalTrackedFrames } else { 71 }
$unlitFrames = if ($doc.uiSpriteSummary -and $doc.uiSpriteSummary.unlitFrames) { @($doc.uiSpriteSummary.unlitFrames) } else { @() }

Write-Host "Layer C Consumed Assets Coverage: gpSpriteUI $litCount/$totalTracked lit; unlit=[$($unlitFrames -join ',')]"

if ($failures.Count -gt 0) {
    Write-Error "Layer C consumed-assets gate FAILED (profile=$effectiveProfileLabel): missing required hits: $($failures -join ', ')"
    exit 1
}

Write-Host "PASS Layer C consumed-assets gate (profile=$effectiveProfileLabel, checked=$($required.Count) required asset contracts)."
exit 0
