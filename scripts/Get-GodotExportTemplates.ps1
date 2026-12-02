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

# Pinned from the official 4.7.2-stable SHA512-SUMS.txt, never fetched alongside each run.
$script:TemplateVersionDirName = '4.7.2.stable.mono'
$script:TemplateAssetName = 'Godot_v4.7.2-stable_mono_export_templates.tpz'
$script:TemplateSha512 = 'bb5c41d72370ed743660361f6228006f808ab04ca33abdc545d740b044f3fe057f32ae8cb7873a1bc86ddcd82ae683b9f6dfdfe4179852f2c0f1acde2ff6bd5a'
$script:TemplateUrl = "https://github.com/godotengine/godot-builds/releases/download/4.7.2-stable/$script:TemplateAssetName"
$script:RequiredMarkerFiles = @(
    'version.txt',
    'windows_release_x86_64.exe',
    'windows_debug_x86_64.exe',
    'windows_release_x86_64_console.exe',
    'windows_debug_x86_64_console.exe'
)

function Resolve-DefaultTemplateDirectory {
    if ($IsWindows) {
        if ([string]::IsNullOrWhiteSpace($env:APPDATA)) {
            throw 'APPDATA environment variable is not set; pass -Destination explicitly.'
        }
        return [IO.Path]::GetFullPath((Join-Path $env:APPDATA "Godot/export_templates/$script:TemplateVersionDirName"))
    }
    if ($IsLinux) {
        $xdgData = if (-not [string]::IsNullOrWhiteSpace($env:XDG_DATA_HOME)) {
            $env:XDG_DATA_HOME
        } else {
            Join-Path $HOME '.local/share'
        }
        return [IO.Path]::GetFullPath((Join-Path $xdgData "godot/export_templates/$script:TemplateVersionDirName"))
    }
    if ($IsMacOS) {
        return [IO.Path]::GetFullPath((Join-Path $HOME "Library/Application Support/Godot/export_templates/$script:TemplateVersionDirName"))
    }
    throw 'Unsupported OS for default Godot export templates directory; pass -Destination explicitly.'
}

function Test-CompleteTemplateDirectory {
    param([Parameter(Mandatory)][string]$DirPath)
    if (-not (Test-Path -LiteralPath $DirPath -PathType Container)) {
        return $false
    }
    foreach ($marker in $script:RequiredMarkerFiles) {
        $markerPath = Join-Path $DirPath $marker
        if (-not (Test-Path -LiteralPath $markerPath -PathType Leaf)) {
            return $false
        }
    }
    $versionText = ([IO.File]::ReadAllText((Join-Path $DirPath 'version.txt'), [Text.Encoding]::UTF8)).Trim()
    if ($versionText -cne $script:TemplateVersionDirName) {
        return $false
    }
    return $true
}

$targetDir = if ([string]::IsNullOrWhiteSpace($Destination)) {
    Resolve-DefaultTemplateDirectory
} else {
    [IO.Path]::GetFullPath($Destination)
}

if (-not $Force -and (Test-CompleteTemplateDirectory -DirPath $targetDir)) {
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

    if (-not (Test-CompleteTemplateDirectory -DirPath $templatesSource)) {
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
        if (-not (Test-CompleteTemplateDirectory -DirPath $siblingStaging)) {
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

    if (-not (Test-CompleteTemplateDirectory -DirPath $targetDir)) {
        throw "Installed export templates directory failed completeness verification: $targetDir"
    }

    Write-Host "Installed Godot export templates ($script:TemplateVersionDirName) to $targetDir"
    $targetDir
} finally {
    if (Test-Path -LiteralPath $stagingDir) {
        Remove-Item -LiteralPath $stagingDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
