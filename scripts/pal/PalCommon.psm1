Set-StrictMode -Version Latest

$script:PinnedGodotVersion = '4.7.2.stable.mono.official.ed1daf0bf'
$script:PinnedGodotTemplateVersionDirName = '4.7.2.stable.mono'
$script:PalEngineLockStream = $null
$script:PalEngineLockPathHeld = $null
$script:PalEngineLockDepth = 0
$script:RequiredGodotExportTemplateFiles = @(
    'version.txt',
    'windows_release_x86_64.exe',
    'windows_debug_x86_64.exe',
    'windows_release_x86_64_console.exe',
    'windows_debug_x86_64_console.exe'
)

function Get-PinnedGodotVersion {
    return $script:PinnedGodotVersion
}

function Get-PinnedGodotTemplateVersionDirName {
    return $script:PinnedGodotTemplateVersionDirName
}

function Test-GodotSelfContainedMode {
    param([string]$GodotExe = '')
    if ([string]::IsNullOrWhiteSpace($GodotExe)) { return $false }
    $godotDir = Split-Path -Path $GodotExe -Parent
    if ([string]::IsNullOrWhiteSpace($godotDir)) { return $false }
    return (Test-Path -LiteralPath (Join-Path $godotDir '_sc_') -PathType Leaf) -or
        (Test-Path -LiteralPath (Join-Path $godotDir '._sc_') -PathType Leaf)
}

function Resolve-GodotExportTemplateDirectory {
    param([string]$GodotExe = '')
    if (Test-GodotSelfContainedMode -GodotExe $GodotExe) {
        $godotDir = Split-Path -Path $GodotExe -Parent
        return [IO.Path]::GetFullPath((Join-Path $godotDir "editor_data/export_templates/$script:PinnedGodotTemplateVersionDirName"))
    }
    if ($IsWindows) {
        if ([string]::IsNullOrWhiteSpace($env:APPDATA)) {
            throw 'APPDATA environment variable is not set; pass destination explicitly or run `./pal.ps1 godot install-templates`.'
        }
        return [IO.Path]::GetFullPath((Join-Path $env:APPDATA "Godot/export_templates/$script:PinnedGodotTemplateVersionDirName"))
    }
    if ($IsLinux) {
        $xdgData = if (-not [string]::IsNullOrWhiteSpace($env:XDG_DATA_HOME)) { $env:XDG_DATA_HOME } else { Join-Path $HOME '.local/share' }
        return [IO.Path]::GetFullPath((Join-Path $xdgData "godot/export_templates/$script:PinnedGodotTemplateVersionDirName"))
    }
    if ($IsMacOS) {
        return [IO.Path]::GetFullPath((Join-Path $HOME "Library/Application Support/Godot/export_templates/$script:PinnedGodotTemplateVersionDirName"))
    }
    throw 'Unsupported OS for default Godot export templates directory; pass destination explicitly.'
}

function Test-CompleteGodotExportTemplates {
    param([Parameter(Mandatory)][string]$DirPath)
    if (-not (Test-Path -LiteralPath $DirPath -PathType Container)) {
        return $false
    }
    foreach ($marker in $script:RequiredGodotExportTemplateFiles) {
        $markerPath = Join-Path $DirPath $marker
        if (-not (Test-Path -LiteralPath $markerPath -PathType Leaf)) {
            return $false
        }
    }
    $versionText = ([IO.File]::ReadAllText((Join-Path $DirPath 'version.txt'), [Text.Encoding]::UTF8)).Trim()
    if ($versionText -cne $script:PinnedGodotTemplateVersionDirName) {
        return $false
    }
    return $true
}

function Assert-SafePackageVersion {
    param(
        [Parameter(Mandatory)][string]$Version,
        [string]$OptionName = '--version'
    )
    $trimmed = $Version.Trim()
    if ($trimmed -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]*$' -or $trimmed.Contains('..')) {
        throw "Invalid $OptionName '$trimmed'. Expected a safe version token matching ^[A-Za-z0-9][A-Za-z0-9._-]*$ without '..'."
    }
    return $trimmed
}

function Resolve-PathUnderRoot {
    param(
        [Parameter(Mandatory)][string]$Root,
        [Parameter(Mandatory)][string]$Path
    )
    if ([IO.Path]::IsPathRooted($Path)) { return [IO.Path]::GetFullPath($Path) }
    return [IO.Path]::GetFullPath((Join-Path $Root $Path))
}

function Read-SafeXmlDocument {
    param([Parameter(Mandatory)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "XML file not found: $Path"
    }
    $settings = [Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
    $reader = [Xml.XmlReader]::Create($Path, $settings)
    try {
        $xml = [xml]::new()
        $xml.Load($reader)
        return $xml
    } finally {
        $reader.Dispose()
    }
}

function Resolve-GodotBinary {
    param([string]$ExplicitPath)
    $candidate = $ExplicitPath
    if (-not $candidate) { $candidate = $env:GODOT_BIN }
    if (-not $candidate) { $candidate = $env:PAL_TEST_GODOT }
    if ($candidate) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return [IO.Path]::GetFullPath($candidate)
        }
        $cmd = Get-Command $candidate -ErrorAction SilentlyContinue
        if ($cmd) { return $cmd.Source }
        throw "Configured Godot executable not found: $candidate"
    }
    foreach ($name in @('godot-mono.console.exe', 'godot-mono.exe', 'godot-mono', 'godot')) {
        $cmd = Get-Command $name -ErrorAction SilentlyContinue
        if ($cmd) { return $cmd.Source }
    }
    throw 'Godot executable not found. Pass --godot-path/-GodotPath, set GODOT_BIN, or run `./pal.ps1 godot install`.'
}

function Assert-NoRunningGodotProcess {
    # Cross-platform process check: strictly PID and ProcessName only.
    $procs = @(Get-Process -Name 'godot*' -ErrorAction SilentlyContinue | Select-Object Id, ProcessName)
    if ($procs.Count -gt 0) {
        $list = ($procs | ForEach-Object { "$($_.ProcessName)($($_.Id))" }) -join ', '
        throw "Existing Godot process detected ($list); stop and confirm ownership before starting Godot."
    }
}

function Assert-PinnedGodotVersion {
    param([Parameter(Mandatory)][string]$GodotExe)
    $ver = (& $GodotExe --version 2>&1 | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or $ver -ne $script:PinnedGodotVersion) {
        throw "Godot version mismatch: expected '$($script:PinnedGodotVersion)', got '$ver' (exit $LASTEXITCODE)."
    }
    return $ver
}

function Resolve-ReadyGodotBinary {
    param([string]$ExplicitPath)
    Assert-NoRunningGodotProcess
    $godot = Resolve-GodotBinary -ExplicitPath $ExplicitPath
    [void](Assert-PinnedGodotVersion -GodotExe $godot)
    return $godot
}

function New-RunSummaryObject {
    param(
        [Parameter(Mandatory)][string]$Command,
        [Parameter(Mandatory)][string]$Status,
        [AllowNull()][string]$ErrorMsg = $null,
        [double]$DurationSec = 0.0,
        [int]$Total = 0,
        [int]$Passed = 0,
        [int]$Failed = 0,
        [int]$Skipped = 0,
        [AllowEmptyCollection()][string[]]$TrxFiles = @(),
        [AllowEmptyCollection()][string[]]$CoverageFiles = @(),
        [AllowEmptyCollection()][object[]]$Coverage = @(),
        [AllowNull()][object]$E2E = $null,
        [AllowEmptyCollection()][object[]]$Steps = @(),
        [Parameter(Mandatory)][string]$ArtifactsDir
    )
    $obj = [ordered]@{
        command       = $Command
        status        = $Status
        errorMsg      = $ErrorMsg
        durationSec   = [Math]::Round($DurationSec, 2)
        counts        = [ordered]@{
            total   = $Total
            passed  = $Passed
            failed  = $Failed
            skipped = $Skipped
        }
        steps         = @($Steps)
        trxFiles      = @($TrxFiles)
        coverageFiles = @($CoverageFiles)
        coverage      = @($Coverage)
        artifactsDir  = $ArtifactsDir
    }
    if ($null -ne $E2E) {
        $obj['e2e'] = $E2E
    }
    return $obj
}

function Get-PalEngineLockPath {
    if (-not [string]::IsNullOrWhiteSpace($env:PAL_ENGINE_LOCK_PATH)) {
        return [IO.Path]::GetFullPath($env:PAL_ENGINE_LOCK_PATH)
    }
    return Join-Path ([IO.Path]::GetTempPath()) 'godot-pal-engine-serial.lock'
}

function Enter-PalEngineSerialLock {
    param([string]$OwnerLabel = 'pal')

    if ($script:PalEngineLockDepth -gt 0 -and $null -ne $script:PalEngineLockStream) {
        $script:PalEngineLockDepth++
        return
    }

    $lockPath = Get-PalEngineLockPath
    $parent = Split-Path -Path $lockPath -Parent
    if (-not [string]::IsNullOrWhiteSpace($parent)) {
        [void][IO.Directory]::CreateDirectory($parent)
    }
    $ownerMetaPath = "$lockPath.owner.json"

    try {
        $stream = [IO.FileStream]::new(
            $lockPath,
            [IO.FileMode]::OpenOrCreate,
            [IO.FileAccess]::ReadWrite,
            [IO.FileShare]::None
        )
    } catch [IO.IOException] {
        $holderInfo = 'another active process'
        if (Test-Path -LiteralPath $ownerMetaPath -PathType Leaf) {
            try {
                $rawMeta = [IO.File]::ReadAllText($ownerMetaPath, [Text.Encoding]::UTF8) | ConvertFrom-Json
                if ($null -ne $rawMeta) {
                    $holderPid = if ($rawMeta.PSObject.Properties['pid']) { [string]$rawMeta.pid } else { '?' }
                    $holderOwner = if ($rawMeta.PSObject.Properties['owner']) { [string]$rawMeta.owner } else { 'unknown' }
                    $holderSince = if ($rawMeta.PSObject.Properties['acquiredAtUtc']) { [string]$rawMeta.acquiredAtUtc } else { '?' }
                    $holderInfo = "pid=$holderPid, owner=$holderOwner, since=$holderSince"
                }
            } catch {
                # Ignore unreadable sidecar metadata; never probe external process command lines.
            }
        }
        throw "Global engine serial lock is already held ($holderInfo); local Godot, GdUnit, asset prepare, and Reference Oracle operations must run strictly serially."
    }

    $script:PalEngineLockStream = $stream
    $script:PalEngineLockPathHeld = $lockPath
    $script:PalEngineLockDepth = 1

    try {
        $meta = [ordered]@{
            pid           = $PID
            owner         = $OwnerLabel
            acquiredAtUtc = (Get-Date).ToUniversalTime().ToString('o')
        }
        $metaJson = ($meta | ConvertTo-Json -Compress) + "`n"
        [IO.File]::WriteAllText($ownerMetaPath, $metaJson, [Text.UTF8Encoding]::new($false))
    } catch {
        # Sidecar metadata is diagnostic-only; keep the OS file lock authoritative.
    }
}

function Exit-PalEngineSerialLock {
    if ($script:PalEngineLockDepth -le 0) {
        return
    }
    $script:PalEngineLockDepth--
    if ($script:PalEngineLockDepth -gt 0) {
        return
    }

    $lockPath = $script:PalEngineLockPathHeld
    $stream = $script:PalEngineLockStream
    $script:PalEngineLockStream = $null
    $script:PalEngineLockPathHeld = $null

    if ($null -ne $stream) {
        try { $stream.Dispose() } catch { }
    }
    if (-not [string]::IsNullOrWhiteSpace($lockPath)) {
        $ownerMetaPath = "$lockPath.owner.json"
        if (Test-Path -LiteralPath $ownerMetaPath -PathType Leaf) {
            try { Remove-Item -LiteralPath $ownerMetaPath -Force -ErrorAction SilentlyContinue } catch { }
        }
    }
}

function Invoke-WithPalEngineSerialLock {
    param(
        [string]$OwnerLabel = 'pal',
        [Parameter(Mandatory)][scriptblock]$ScriptBlock
    )
    Enter-PalEngineSerialLock -OwnerLabel $OwnerLabel
    try {
        return (& $ScriptBlock)
    } finally {
        Exit-PalEngineSerialLock
    }
}

function Find-L1EngineLogAnomalies {
    param([AllowEmptyString()][AllowNull()][string]$LogText)

    if ([string]::IsNullOrWhiteSpace($LogText)) {
        return @()
    }

    $patterns = @(
        'SCRIPT ERROR:',
        'SHADER ERROR:',
        'Shader compilation failed',
        'Failed to compile shader',
        'Failed loading resource:',
        'PAL_WORLD_LOAD_FAILED:',
        'WorldLoadFailureTerminal=true',
        'Main failed in '
    )
    $found = [Collections.Generic.List[string]]::new()
    $lines = $LogText -split "`r?`n"
    foreach ($line in $lines) {
        $trimmed = $line.Trim()
        if ([string]::IsNullOrWhiteSpace($trimmed)) { continue }
        foreach ($pat in $patterns) {
            if ($trimmed.IndexOf($pat, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                $found.Add($trimmed)
                break
            }
        }
        if ($found.Count -ge 20) { break }
    }
    return @($found)
}

function Get-PalDeclaredImportPaths {
    param([Parameter(Mandatory)][string]$NativeOutputRoot)
    $root = (Resolve-Path -LiteralPath $NativeOutputRoot).ProviderPath
    $references = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($sidecar in [IO.Directory]::EnumerateFiles($root, '*.import', [IO.SearchOption]::AllDirectories)) {
        $section = ''
        $uris = [Collections.Generic.List[string]]::new()
        foreach ($line in [IO.File]::ReadAllLines($sidecar)) {
            if ($line -match '^\s*\[([^\]]+)\]\s*$') { $section = $Matches[1]; continue }
            if ($section -ceq 'remap' -and $line -match '^\s*path(?:\.[^=\s]+)?\s*=') {
                if ($line -notmatch '^\s*path(?:\.[^=\s]+)?\s*=\s*"([^"]+)"\s*$') {
                    throw [IO.InvalidDataException]::new('Native import remap must declare a quoted resource URI.')
                }
                $uris.Add($Matches[1])
            } elseif ($section -ceq 'deps' -and $line -match '^\s*dest_files\s*=') {
                foreach ($match in [regex]::Matches($line, '"([^"]+)"')) { $uris.Add($match.Groups[1].Value) }
            }
        }
        if ($uris.Count -eq 0) { throw [IO.InvalidDataException]::new('Native import sidecar has no declared imported resource.') }
        foreach ($uri in $uris) {
            if (-not $uri.StartsWith('res://.godot/imported/', [StringComparison]::Ordinal)) {
                throw [IO.InvalidDataException]::new('Native import dependency must be under res://.godot/imported/.')
            }
            $relative = $uri.Substring('res://'.Length)
            if (-not $relative.EndsWith('.ctex', [StringComparison]::Ordinal) -or
                $relative.Contains('\') -or $relative.Contains(':') -or [Uri]::UnescapeDataString($relative) -cne $relative -or
                @($relative.Split('/') | Where-Object { [string]::IsNullOrWhiteSpace($_) -or $_ -in @('.', '..') }).Count -ne 0) {
                throw [IO.InvalidDataException]::new('Native import dependency must have a canonical relative path.')
            }
            [void]$references.Add($relative)
        }
    }
    foreach ($relative in @($references | Sort-Object -CaseSensitive)) { $relative }
}

function Test-PalNativeImportClosure {
    param([Parameter(Mandatory)][string]$NativeOutputRoot)
    if (-not (Test-Path -LiteralPath $NativeOutputRoot -PathType Container)) { return $false }
    try {
        $root = (Resolve-Path -LiteralPath $NativeOutputRoot).ProviderPath
        foreach ($relative in @(Get-PalDeclaredImportPaths -NativeOutputRoot $root)) {
            if (-not [IO.File]::Exists([IO.Path]::GetFullPath($relative, $root))) { return $false }
        }
        return $true
    } catch [IO.InvalidDataException] { return $false }
}

Export-ModuleMember -Function @(
    'Get-PalDeclaredImportPaths',
    'Test-PalNativeImportClosure',
    'Get-PinnedGodotVersion',
    'Get-PinnedGodotTemplateVersionDirName',
    'Test-GodotSelfContainedMode',
    'Resolve-GodotExportTemplateDirectory',
    'Test-CompleteGodotExportTemplates',
    'Assert-SafePackageVersion',
    'Resolve-PathUnderRoot',
    'Read-SafeXmlDocument',
    'Resolve-GodotBinary',
    'Assert-NoRunningGodotProcess',
    'Assert-PinnedGodotVersion',
    'Resolve-ReadyGodotBinary',
    'New-RunSummaryObject',
    'Get-PalEngineLockPath',
    'Enter-PalEngineSerialLock',
    'Exit-PalEngineSerialLock',
    'Invoke-WithPalEngineSerialLock',
    'Find-L1EngineLogAnomalies'
)
