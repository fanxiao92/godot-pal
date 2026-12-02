# Download and install pinned official Godot 4.7.2-stable .NET export templates into the 4.7.2.stable.mono directory.
# Statically pins the official SHA512 checksum (never fetches checksums dynamically at runtime) and skips idempotently when already installed.
[CmdletBinding()]
param(
    [string]$Destination = '',
    [string]$ArchivePath = '',
    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
Import-Module (Join-Path $repoRoot 'scripts/pal/PalCommon.psm1') -Force

# Pinned from the official 4.7.2-stable SHA512-SUMS.txt, never fetched alongside each run.
$script:TemplateVersionDirName = Get-PinnedGodotTemplateVersionDirName
$script:TemplateAssetName = 'Godot_v4.7.2-stable_mono_export_templates.tpz'
$script:TemplateSha512 = 'bb5c41d72370ed743660361f6228006f808ab04ca33abdc545d740b044f3fe057f32ae8cb7873a1bc86ddcd82ae683b9f6dfdfe4179852f2c0f1acde2ff6bd5a'
$script:TemplateUrl = "https://github.com/godotengine/godot-builds/releases/download/4.7.2-stable/$script:TemplateAssetName"

$targetDir = if ([string]::IsNullOrWhiteSpace($Destination)) {
    Resolve-GodotExportTemplateDirectory
} else {
    [IO.Path]::GetFullPath($Destination)
}

if (-not $Force -and (Test-CompleteGodotExportTemplates -DirPath $targetDir)) {
    Write-Host "Godot export templates ($script:TemplateVersionDirName) already installed and complete; skipping download."
    $targetDir
    return
}

$stagingDir = Join-Path ([IO.Path]::GetTempPath()) ('godot-export-templates-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($stagingDir)

try {
    $tpzFile = ''
    if (-not [string]::IsNullOrWhiteSpace($ArchivePath)) {
        $resolvedArchive = [IO.Path]::GetFullPath($ArchivePath)
        if (-not (Test-Path -LiteralPath $resolvedArchive -PathType Leaf)) {
            throw "Provided export templates archive does not exist: $resolvedArchive"
        }
        $tpzFile = $resolvedArchive
    } else {
        $tpzFile = Join-Path $stagingDir $script:TemplateAssetName
        Write-Host "Downloading $script:TemplateUrl"
        Invoke-WebRequest -Uri $script:TemplateUrl -OutFile $tpzFile
    }

    $actualHash = (Get-FileHash -LiteralPath $tpzFile -Algorithm SHA512).Hash
    if ($actualHash -ine $script:TemplateSha512) {
        throw "Godot export templates archive SHA512 does not match the pinned official checksum."
    }
    Write-Host "Verified official Godot export templates archive ($script:TemplateVersionDirName): $script:TemplateSha512"

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $extractRoot = Join-Path $stagingDir 'extracted'
    [void][IO.Directory]::CreateDirectory($extractRoot)
    [IO.Compression.ZipFile]::ExtractToDirectory($tpzFile, $extractRoot)

    $templatesSource = Join-Path $extractRoot 'templates'
    if (-not (Test-Path -LiteralPath $templatesSource -PathType Container)) {
        $templatesSource = $extractRoot
    }

    if (-not (Test-CompleteGodotExportTemplates -DirPath $templatesSource)) {
        throw "Extracted export templates archive is incomplete or version.txt does not match '$script:TemplateVersionDirName'."
    }

    $parentDir = Split-Path -Path $targetDir -Parent
    if (-not [string]::IsNullOrWhiteSpace($parentDir)) {
        [void][IO.Directory]::CreateDirectory($parentDir)
    }

    $siblingStaging = "$targetDir.staging-" + [guid]::NewGuid().ToString('N')
    $backupDir = "$targetDir.bak-" + [guid]::NewGuid().ToString('N')
    [void][IO.Directory]::CreateDirectory($siblingStaging)
    try {
        foreach ($item in @(Get-ChildItem -LiteralPath $templatesSource -Force)) {
            Copy-Item -LiteralPath $item.FullName -Destination (Join-Path $siblingStaging $item.Name) -Recurse -Force
        }
        if (-not (Test-CompleteGodotExportTemplates -DirPath $siblingStaging)) {
            throw "Staged export templates directory failed completeness verification: $siblingStaging"
        }

        $movedExisting = $false
        try {
            if (Test-Path -LiteralPath $targetDir) {
                Move-Item -LiteralPath $targetDir -Destination $backupDir
                $movedExisting = $true
            }
            Move-Item -LiteralPath $siblingStaging -Destination $targetDir
        } catch {
            if ($movedExisting -and -not (Test-Path -LiteralPath $targetDir) -and (Test-Path -LiteralPath $backupDir)) {
                Move-Item -LiteralPath $backupDir -Destination $targetDir -ErrorAction SilentlyContinue
            }
            throw
        } finally {
            if ($movedExisting -and (Test-Path -LiteralPath $backupDir)) {
                Remove-Item -LiteralPath $backupDir -Recurse -Force -ErrorAction SilentlyContinue
            }
        }
    } finally {
        if (Test-Path -LiteralPath $siblingStaging) {
            Remove-Item -LiteralPath $siblingStaging -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    if (-not (Test-CompleteGodotExportTemplates -DirPath $targetDir)) {
        throw "Installed export templates directory failed completeness verification: $targetDir"
    }

    Write-Host "Installed Godot export templates ($script:TemplateVersionDirName) to $targetDir"
    $targetDir
} finally {
    if (Test-Path -LiteralPath $stagingDir) {
        Remove-Item -LiteralPath $stagingDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
