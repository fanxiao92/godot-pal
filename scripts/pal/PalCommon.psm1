Set-StrictMode -Version Latest

$script:PinnedGodotVersion = '4.7.2.stable.mono.official.ed1daf0bf'
$script:PinnedGodotTemplateVersionDirName = '4.7.2.stable.mono'
$script:PalEngineLockStream = $null
$script:PalEngineLockPathHeld = $null
$script:PalEngineLockDepth = 0
$script:PalEngineLockInherited = $false
$script:PalEngineLockPrevHeldPath = $null
$script:PalEngineLockPrevToken = $null
$script:PalCacheWriteLockStream = $null
$script:PalCacheWriteLockPathHeld = $null
$script:PalCacheWriteLockDepth = 0
$script:PalCacheWriteLockInherited = $false
$script:PalCacheWriteLockPrevHeldPath = $null
$script:PalCacheWriteLockPrevToken = $null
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

function Assert-NotGodotSelfContainedMode {
    param([Parameter(Mandatory)][string]$GodotExe)
    if (Test-GodotSelfContainedMode -GodotExe $GodotExe) {
        throw "Godot self-contained portable mode detected ('_sc_' or '._sc_' next to Godot binary). Self-contained mode bypasses APPDATA/XDG user:// environment variable isolation and cannot be used for cross-worktree concurrency; remove '_sc_' / '._sc_' or use a standard Godot installation."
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
    $godot = Resolve-GodotBinary -ExplicitPath $ExplicitPath
    Assert-NotGodotSelfContainedMode -GodotExe $godot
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

function Get-PalDefaultRepositoryRoot {
    return [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
}

function Get-PalNormalizedPathForComparison {
    param([Parameter(Mandatory)][string]$Path)
    $full = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($Path))
    if ($IsWindows) {
        return $full.ToLowerInvariant()
    }
    return $full
}

function Get-PalWorktreeLockKey {
    param([string]$RepositoryRoot = '')
    $resolvedRoot = if ([string]::IsNullOrWhiteSpace($RepositoryRoot)) {
        Get-PalDefaultRepositoryRoot
    } else {
        $RepositoryRoot
    }
    $normalized = Get-PalNormalizedPathForComparison -Path $resolvedRoot
    $bytes = [Text.Encoding]::UTF8.GetBytes($normalized)
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $hashBytes = $sha.ComputeHash($bytes)
        return ([BitConverter]::ToString($hashBytes).Replace('-', '').ToLowerInvariant()).Substring(0, 16)
    } finally {
        $sha.Dispose()
    }
}

function Get-PalEngineLockPath {
    param([string]$RepositoryRoot = '')
    if (-not [string]::IsNullOrWhiteSpace($env:PAL_ENGINE_LOCK_PATH)) {
        return [IO.Path]::GetFullPath($env:PAL_ENGINE_LOCK_PATH)
    }
    $digest = Get-PalWorktreeLockKey -RepositoryRoot $RepositoryRoot
    return Join-Path ([IO.Path]::GetTempPath()) "godot-pal-worktree-$digest.lock"
}

function Test-PalLockFileIsActivelyHeld {
    param([Parameter(Mandatory)][string]$LockPath)
    try {
        $probe = [IO.FileStream]::new(
            $LockPath,
            [IO.FileMode]::OpenOrCreate,
            [IO.FileAccess]::ReadWrite,
            [IO.FileShare]::None
        )
        $probe.Dispose()
        return $false
    } catch [IO.IOException] {
        return $true
    }
}

function Enter-PalEngineSerialLock {
    param(
        [string]$OwnerLabel = 'pal',
        [string]$RepositoryRoot = ''
    )

    $lockPath = Get-PalEngineLockPath -RepositoryRoot $RepositoryRoot
    $normLockPath = Get-PalNormalizedPathForComparison -Path $lockPath

    if ($script:PalEngineLockDepth -gt 0 -and -not [string]::IsNullOrWhiteSpace($script:PalEngineLockPathHeld)) {
        $heldNorm = Get-PalNormalizedPathForComparison -Path $script:PalEngineLockPathHeld
        if ($heldNorm -ceq $normLockPath) {
            $script:PalEngineLockDepth++
            return
        }
    }

    $parent = Split-Path -Path $lockPath -Parent
    if (-not [string]::IsNullOrWhiteSpace($parent)) {
        [void][IO.Directory]::CreateDirectory($parent)
    }
    $ownerMetaPath = "$lockPath.owner.json"

    # Safe parent -> child worktree lock re-entrancy via inherited token verified against active lock sidecar.
    $inheritedPath = $env:PAL_WORKTREE_LOCK_HELD_PATH
    $inheritedToken = $env:PAL_WORKTREE_LOCK_TOKEN
    if (-not [string]::IsNullOrWhiteSpace($inheritedPath) -and -not [string]::IsNullOrWhiteSpace($inheritedToken)) {
        $inheritedNorm = Get-PalNormalizedPathForComparison -Path $inheritedPath
        if ($inheritedNorm -ceq $normLockPath -and (Test-Path -LiteralPath $ownerMetaPath -PathType Leaf)) {
            $tokenMatched = $false
            try {
                $rawMeta = [IO.File]::ReadAllText($ownerMetaPath, [Text.Encoding]::UTF8) | ConvertFrom-Json
                if ($null -ne $rawMeta -and $rawMeta.PSObject.Properties['token'] -and ([string]$rawMeta.token -ceq $inheritedToken)) {
                    $tokenMatched = $true
                }
            } catch {
                $tokenMatched = $false
            }
            if ($tokenMatched -and (Test-PalLockFileIsActivelyHeld -LockPath $lockPath)) {
                $script:PalEngineLockStream = $null
                $script:PalEngineLockPathHeld = $lockPath
                $script:PalEngineLockDepth = 1
                $script:PalEngineLockInherited = $true
                return
            }
        }
    }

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
                    $holderKey = if ($rawMeta.PSObject.Properties['worktreeKey']) { [string]$rawMeta.worktreeKey } else { '?' }
                    $holderInfo = "pid=$holderPid, owner=$holderOwner, worktreeKey=$holderKey, since=$holderSince"
                }
            } catch {
                # Ignore unreadable sidecar metadata; never probe external process command lines.
            }
        }
        throw "Worktree engine serial lock is already held ($holderInfo); same-worktree Godot, GdUnit, asset prepare, and packaging operations must run serially."
    }

    $worktreeKey = Get-PalWorktreeLockKey -RepositoryRoot $RepositoryRoot
    $token = [guid]::NewGuid().ToString('N')

    $script:PalEngineLockStream = $stream
    $script:PalEngineLockPathHeld = $lockPath
    $script:PalEngineLockDepth = 1
    $script:PalEngineLockInherited = $false
    $script:PalEngineLockPrevHeldPath = $env:PAL_WORKTREE_LOCK_HELD_PATH
    $script:PalEngineLockPrevToken = $env:PAL_WORKTREE_LOCK_TOKEN
    $env:PAL_WORKTREE_LOCK_HELD_PATH = $lockPath
    $env:PAL_WORKTREE_LOCK_TOKEN = $token

    try {
        $meta = [ordered]@{
            pid           = $PID
            owner         = $OwnerLabel
            worktreeKey   = $worktreeKey
            acquiredAtUtc = (Get-Date).ToUniversalTime().ToString('o')
            token         = $token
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

    $wasInherited = $script:PalEngineLockInherited
    $lockPath = $script:PalEngineLockPathHeld
    $stream = $script:PalEngineLockStream
    $prevHeldPath = $script:PalEngineLockPrevHeldPath
    $prevToken = $script:PalEngineLockPrevToken

    $script:PalEngineLockStream = $null
    $script:PalEngineLockPathHeld = $null
    $script:PalEngineLockInherited = $false
    $script:PalEngineLockPrevHeldPath = $null
    $script:PalEngineLockPrevToken = $null

    if ($wasInherited) {
        return
    }

    if ($null -eq $prevHeldPath) { Remove-Item Env:PAL_WORKTREE_LOCK_HELD_PATH -ErrorAction SilentlyContinue }
    else { $env:PAL_WORKTREE_LOCK_HELD_PATH = $prevHeldPath }
    if ($null -eq $prevToken) { Remove-Item Env:PAL_WORKTREE_LOCK_TOKEN -ErrorAction SilentlyContinue }
    else { $env:PAL_WORKTREE_LOCK_TOKEN = $prevToken }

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
        [string]$RepositoryRoot = '',
        [Parameter(Mandatory)][scriptblock]$ScriptBlock
    )
    Enter-PalEngineSerialLock -OwnerLabel $OwnerLabel -RepositoryRoot $RepositoryRoot
    try {
        return (& $ScriptBlock)
    } finally {
        Exit-PalEngineSerialLock
    }
}

function Get-PalSharedCacheWriteLockPath {
    if (-not [string]::IsNullOrWhiteSpace($env:PAL_CACHE_WRITE_LOCK_PATH)) {
        return [IO.Path]::GetFullPath($env:PAL_CACHE_WRITE_LOCK_PATH)
    }
    return Join-Path ([IO.Path]::GetTempPath()) 'godot-pal-shared-cache-write.lock'
}

function Enter-PalSharedCacheWriteLock {
    param([string]$OwnerLabel = 'pal-cache')

    $lockPath = Get-PalSharedCacheWriteLockPath
    $normLockPath = Get-PalNormalizedPathForComparison -Path $lockPath

    if ($script:PalCacheWriteLockDepth -gt 0 -and -not [string]::IsNullOrWhiteSpace($script:PalCacheWriteLockPathHeld)) {
        $heldNorm = Get-PalNormalizedPathForComparison -Path $script:PalCacheWriteLockPathHeld
        if ($heldNorm -ceq $normLockPath) {
            $script:PalCacheWriteLockDepth++
            return
        }
    }

    $parent = Split-Path -Path $lockPath -Parent
    if (-not [string]::IsNullOrWhiteSpace($parent)) {
        [void][IO.Directory]::CreateDirectory($parent)
    }
    $ownerMetaPath = "$lockPath.owner.json"

    $inheritedPath = $env:PAL_CACHE_WRITE_LOCK_HELD_PATH
    $inheritedToken = $env:PAL_CACHE_WRITE_LOCK_TOKEN
    if (-not [string]::IsNullOrWhiteSpace($inheritedPath) -and -not [string]::IsNullOrWhiteSpace($inheritedToken)) {
        $inheritedNorm = Get-PalNormalizedPathForComparison -Path $inheritedPath
        if ($inheritedNorm -ceq $normLockPath -and (Test-Path -LiteralPath $ownerMetaPath -PathType Leaf)) {
            $tokenMatched = $false
            try {
                $rawMeta = [IO.File]::ReadAllText($ownerMetaPath, [Text.Encoding]::UTF8) | ConvertFrom-Json
                if ($null -ne $rawMeta -and $rawMeta.PSObject.Properties['token'] -and ([string]$rawMeta.token -ceq $inheritedToken)) {
                    $tokenMatched = $true
                }
            } catch {
                $tokenMatched = $false
            }
            if ($tokenMatched -and (Test-PalLockFileIsActivelyHeld -LockPath $lockPath)) {
                $script:PalCacheWriteLockStream = $null
                $script:PalCacheWriteLockPathHeld = $lockPath
                $script:PalCacheWriteLockDepth = 1
                $script:PalCacheWriteLockInherited = $true
                return
            }
        }
    }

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
        throw "Global shared cache write lock is already held ($holderInfo); concurrent writes to shared T3 asset cache or shared external pack output are not allowed."
    }

    $token = [guid]::NewGuid().ToString('N')
    $script:PalCacheWriteLockStream = $stream
    $script:PalCacheWriteLockPathHeld = $lockPath
    $script:PalCacheWriteLockDepth = 1
    $script:PalCacheWriteLockInherited = $false
    $script:PalCacheWriteLockPrevHeldPath = $env:PAL_CACHE_WRITE_LOCK_HELD_PATH
    $script:PalCacheWriteLockPrevToken = $env:PAL_CACHE_WRITE_LOCK_TOKEN
    $env:PAL_CACHE_WRITE_LOCK_HELD_PATH = $lockPath
    $env:PAL_CACHE_WRITE_LOCK_TOKEN = $token

    try {
        $meta = [ordered]@{
            pid           = $PID
            owner         = $OwnerLabel
            acquiredAtUtc = (Get-Date).ToUniversalTime().ToString('o')
            token         = $token
        }
        $metaJson = ($meta | ConvertTo-Json -Compress) + "`n"
        [IO.File]::WriteAllText($ownerMetaPath, $metaJson, [Text.UTF8Encoding]::new($false))
    } catch {
        # Sidecar metadata is diagnostic-only; keep the OS file lock authoritative.
    }
}

function Exit-PalSharedCacheWriteLock {
    if ($script:PalCacheWriteLockDepth -le 0) {
        return
    }
    $script:PalCacheWriteLockDepth--
    if ($script:PalCacheWriteLockDepth -gt 0) {
        return
    }

    $wasInherited = $script:PalCacheWriteLockInherited
    $lockPath = $script:PalCacheWriteLockPathHeld
    $stream = $script:PalCacheWriteLockStream
    $prevHeldPath = $script:PalCacheWriteLockPrevHeldPath
    $prevToken = $script:PalCacheWriteLockPrevToken

    $script:PalCacheWriteLockStream = $null
    $script:PalCacheWriteLockPathHeld = $null
    $script:PalCacheWriteLockInherited = $false
    $script:PalCacheWriteLockPrevHeldPath = $null
    $script:PalCacheWriteLockPrevToken = $null

    if ($wasInherited) {
        return
    }

    if ($null -eq $prevHeldPath) { Remove-Item Env:PAL_CACHE_WRITE_LOCK_HELD_PATH -ErrorAction SilentlyContinue }
    else { $env:PAL_CACHE_WRITE_LOCK_HELD_PATH = $prevHeldPath }
    if ($null -eq $prevToken) { Remove-Item Env:PAL_CACHE_WRITE_LOCK_TOKEN -ErrorAction SilentlyContinue }
    else { $env:PAL_CACHE_WRITE_LOCK_TOKEN = $prevToken }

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

function Invoke-WithPalSharedCacheWriteLock {
    param(
        [string]$OwnerLabel = 'pal-cache',
        [Parameter(Mandatory)][scriptblock]$ScriptBlock
    )
    Enter-PalSharedCacheWriteLock -OwnerLabel $OwnerLabel
    try {
        return (& $ScriptBlock)
    } finally {
        Exit-PalSharedCacheWriteLock
    }
}

function Set-PalDirectoryLink {
    param(
        [Parameter(Mandatory)][string]$LinkPath,
        [Parameter(Mandatory)][string]$TargetPath
    )
    $parentDir = Split-Path -Path $LinkPath -Parent
    if (-not [string]::IsNullOrWhiteSpace($parentDir)) {
        [void][IO.Directory]::CreateDirectory($parentDir)
    }
    $fullTarget = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($TargetPath))
    $fullLink = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($LinkPath))
    if ((Get-PalNormalizedPathForComparison -Path $fullLink) -ceq (Get-PalNormalizedPathForComparison -Path $fullTarget)) {
        return
    }
    if ([IO.Directory]::Exists($fullLink) -or [IO.File]::Exists($fullLink)) {
        $attrs = [IO.File]::GetAttributes($fullLink)
        if ($attrs -band [IO.FileAttributes]::ReparsePoint) {
            if ($IsWindows) {
                [IO.Directory]::Delete($fullLink, $false)
            } else {
                [IO.File]::Delete($fullLink)
            }
        } else {
            return
        }
    }
    if ($IsWindows) {
        [void](New-Item -ItemType Junction -Path $fullLink -Target $fullTarget)
    } else {
        [void](New-Item -ItemType SymbolicLink -Path $fullLink -Target $fullTarget)
    }
}

function Get-PalIsolatedUserEnv {
    param(
        [string]$RepositoryRoot = '',
        [string]$GodotExe = '',
        [switch]$LinkExportTemplates,
        [string]$ExplicitExportTemplatesDir = ''
    )

    $resolvedRoot = if ([string]::IsNullOrWhiteSpace($RepositoryRoot)) {
        Get-PalDefaultRepositoryRoot
    } else {
        [IO.Path]::GetFullPath($RepositoryRoot)
    }

    # 1. Materialize pinned values BEFORE redirecting APPDATA / LOCALAPPDATA / XDG_*.
    $pinnedCacheDir = if (-not [string]::IsNullOrWhiteSpace($env:PAL_CACHE_DIR)) {
        [IO.Path]::GetFullPath($env:PAL_CACHE_DIR)
    } elseif ($IsWindows -and -not [string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
        [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'godot-pal-cache'))
    } else {
        $homeDir = [Environment]::GetFolderPath([Environment+SpecialFolder]::UserProfile)
        if ([string]::IsNullOrWhiteSpace($homeDir)) { $homeDir = [IO.Path]::GetTempPath() }
        [IO.Path]::GetFullPath((Join-Path $homeDir '.cache/godot-pal-cache'))
    }

    $pinnedRawDir = if (-not [string]::IsNullOrWhiteSpace($env:PAL_RAW_DATA_DIR)) {
        [IO.Path]::GetFullPath($env:PAL_RAW_DATA_DIR)
    } else {
        ''
    }

    $pinnedGodot = if (-not [string]::IsNullOrWhiteSpace($GodotExe)) {
        [IO.Path]::GetFullPath($GodotExe)
    } elseif (-not [string]::IsNullOrWhiteSpace($env:GODOT_BIN)) {
        [IO.Path]::GetFullPath($env:GODOT_BIN)
    } elseif (-not [string]::IsNullOrWhiteSpace($env:PAL_TEST_GODOT)) {
        [IO.Path]::GetFullPath($env:PAL_TEST_GODOT)
    } else {
        ''
    }

    $hostTemplatesDir = ''
    if ($LinkExportTemplates) {
        if (-not [string]::IsNullOrWhiteSpace($ExplicitExportTemplatesDir)) {
            $hostTemplatesDir = [IO.Path]::GetFullPath($ExplicitExportTemplatesDir)
        } else {
            try {
                $hostTemplatesDir = Resolve-GodotExportTemplateDirectory -GodotExe $pinnedGodot
            } catch {
                $hostTemplatesDir = ''
            }
        }
    }

    # 2. Build worktree-local gitignored user:// & shader cache directories.
    $isoBase = [IO.Path]::GetFullPath((Join-Path $resolvedRoot '.artifacts/pal/user-home'))
    $appDataDir = Join-Path $isoBase 'appdata'
    $localAppDataDir = Join-Path $isoBase 'localappdata'
    $xdgDataDir = Join-Path $isoBase 'xdg-data'
    $xdgConfigDir = Join-Path $isoBase 'xdg-config'
    $xdgCacheDir = Join-Path $isoBase 'xdg-cache'

    foreach ($dir in @($appDataDir, $localAppDataDir, $xdgDataDir, $xdgConfigDir, $xdgCacheDir)) {
        [void][IO.Directory]::CreateDirectory($dir)
    }

    # 3. Preserve read-only access to host-installed Godot export templates when requested (e.g. Package-Win64).
    if ($LinkExportTemplates -and -not [string]::IsNullOrWhiteSpace($hostTemplatesDir) -and (Test-Path -LiteralPath $hostTemplatesDir -PathType Container)) {
        $tplLinkPath = if ($IsWindows) {
            Join-Path $appDataDir "Godot/export_templates/$script:PinnedGodotTemplateVersionDirName"
        } else {
            Join-Path $xdgDataDir "godot/export_templates/$script:PinnedGodotTemplateVersionDirName"
        }
        Set-PalDirectoryLink -LinkPath $tplLinkPath -TargetPath $hostTemplatesDir
    }

    $envMap = [ordered]@{
        PAL_CACHE_DIR   = $pinnedCacheDir
        APPDATA         = $appDataDir
        LOCALAPPDATA    = $localAppDataDir
        XDG_DATA_HOME   = $xdgDataDir
        XDG_CONFIG_HOME = $xdgConfigDir
        XDG_CACHE_HOME  = $xdgCacheDir
    }
    if (-not [string]::IsNullOrWhiteSpace($pinnedRawDir)) {
        $envMap['PAL_RAW_DATA_DIR'] = $pinnedRawDir
    }
    if (-not [string]::IsNullOrWhiteSpace($pinnedGodot)) {
        $envMap['GODOT_BIN'] = $pinnedGodot
        $envMap['PAL_TEST_GODOT'] = $pinnedGodot
    }
    return $envMap
}

function Set-ProcessStartInfoEnvironment {
    param(
        [Parameter(Mandatory)][Diagnostics.ProcessStartInfo]$StartInfo,
        [Parameter(Mandatory)][System.Collections.IDictionary]$EnvMap
    )
    foreach ($k in $EnvMap.Keys) {
        $StartInfo.Environment[[string]$k] = [string]$EnvMap[$k]
    }
}

function Invoke-WithPalIsolatedUserEnv {
    param(
        [string]$RepositoryRoot = '',
        [string]$GodotExe = '',
        [switch]$LinkExportTemplates,
        [string]$ExplicitExportTemplatesDir = '',
        [Parameter(Mandatory)][scriptblock]$ScriptBlock
    )
    $envMap = Get-PalIsolatedUserEnv `
        -RepositoryRoot $RepositoryRoot `
        -GodotExe $GodotExe `
        -LinkExportTemplates:$LinkExportTemplates `
        -ExplicitExportTemplatesDir $ExplicitExportTemplatesDir

    $saved = @{}
    foreach ($k in $envMap.Keys) {
        $saved[$k] = [Environment]::GetEnvironmentVariable([string]$k)
    }
    try {
        foreach ($k in $envMap.Keys) {
            Set-Item -LiteralPath "Env:$k" -Value ([string]$envMap[$k])
        }
        return (& $ScriptBlock)
    } finally {
        foreach ($k in $saved.Keys) {
            if ($null -eq $saved[$k]) {
                Remove-Item -LiteralPath "Env:$k" -ErrorAction SilentlyContinue
            } else {
                Set-Item -LiteralPath "Env:$k" -Value $saved[$k]
            }
        }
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

Export-ModuleMember -Function @(
    'Get-PinnedGodotVersion',
    'Get-PinnedGodotTemplateVersionDirName',
    'Test-GodotSelfContainedMode',
    'Assert-NotGodotSelfContainedMode',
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
    'Get-PalWorktreeLockKey',
    'Get-PalEngineLockPath',
    'Enter-PalEngineSerialLock',
    'Exit-PalEngineSerialLock',
    'Invoke-WithPalEngineSerialLock',
    'Get-PalSharedCacheWriteLockPath',
    'Enter-PalSharedCacheWriteLock',
    'Exit-PalSharedCacheWriteLock',
    'Invoke-WithPalSharedCacheWriteLock',
    'Get-PalIsolatedUserEnv',
    'Set-ProcessStartInfoEnvironment',
    'Invoke-WithPalIsolatedUserEnv',
    'Find-L1EngineLogAnomalies'
)
