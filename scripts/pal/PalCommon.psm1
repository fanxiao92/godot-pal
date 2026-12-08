Set-StrictMode -Version Latest

$script:PinnedGodotVersion = '4.7.2.stable.mono.official.ed1daf0bf'
$script:PinnedGodotTemplateVersionDirName = '4.7.2.stable.mono'

function New-PalFileLockState {
    param(
        [Parameter(Mandatory)][string]$Name,
        [Parameter(Mandatory)][string]$HeldPathEnvVar,
        [Parameter(Mandatory)][string]$TokenEnvVar,
        [Parameter(Mandatory)][string]$ContentionMessageTemplate
    )
    return @{
        Name                      = $Name
        HeldPathEnvVar            = $HeldPathEnvVar
        TokenEnvVar               = $TokenEnvVar
        ContentionMessageTemplate = $ContentionMessageTemplate
        Stream                    = $null
        PathHeld                  = $null
        Depth                     = 0
        Inherited                 = $false
        PrevHeldPath              = $null
        PrevToken                 = $null
    }
}

$script:PalFileLocks = @{
    engine          = New-PalFileLockState `
        -Name 'Worktree engine serial lock' `
        -HeldPathEnvVar 'PAL_WORKTREE_LOCK_HELD_PATH' `
        -TokenEnvVar 'PAL_WORKTREE_LOCK_TOKEN' `
        -ContentionMessageTemplate 'Worktree engine serial lock is already held ({0}); same-worktree Godot, GdUnit, asset prepare, and packaging operations must run serially.'
    cacheWrite      = New-PalFileLockState `
        -Name 'Global shared cache write lock' `
        -HeldPathEnvVar 'PAL_CACHE_WRITE_LOCK_HELD_PATH' `
        -TokenEnvVar 'PAL_CACHE_WRITE_LOCK_TOKEN' `
        -ContentionMessageTemplate 'Global shared cache write lock is already held ({0}); concurrent writes to shared T3 asset cache or shared external pack output are not allowed.'
    gpuSlot         = New-PalFileLockState `
        -Name 'Global GPU concurrency slot lock' `
        -HeldPathEnvVar 'PAL_GPU_SLOT_LOCK_HELD_PATH' `
        -TokenEnvVar 'PAL_GPU_SLOT_LOCK_TOKEN' `
        -ContentionMessageTemplate 'Global GPU concurrency slot lock is already held ({0}).'
    goldenWrite     = New-PalFileLockState `
        -Name 'Global golden frame write lock' `
        -HeldPathEnvVar 'PAL_GOLDEN_WRITE_LOCK_HELD_PATH' `
        -TokenEnvVar 'PAL_GOLDEN_WRITE_LOCK_TOKEN' `
        -ContentionMessageTemplate 'Global golden frame write lock is already held ({0}); concurrent --update-golden runs across worktrees are not allowed.'
    referenceOracle = New-PalFileLockState `
        -Name 'Global Reference Oracle exclusive mutex' `
        -HeldPathEnvVar 'PAL_ORACLE_LOCK_HELD_PATH' `
        -TokenEnvVar 'PAL_ORACLE_LOCK_TOKEN' `
        -ContentionMessageTemplate 'Global Reference Oracle exclusive mutex is already held ({0}); concurrent Reference Oracle runs are not allowed.'
}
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

function Get-PalWorktreeDisplayName {
    param([string]$RepositoryRoot = '')
    $resolvedRoot = if ([string]::IsNullOrWhiteSpace($RepositoryRoot)) {
        Get-PalDefaultRepositoryRoot
    } else {
        $RepositoryRoot
    }
    $trimmed = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($resolvedRoot))
    $leaf = [IO.Path]::GetFileName($trimmed)
    if ([string]::IsNullOrWhiteSpace($leaf)) { return 'repo' }
    return $leaf
}

function Format-PalLockHolderInfo {
    param([Parameter(Mandatory)][string]$LockPath)
    $ownerMetaPath = "$LockPath.owner.json"
    $holderInfo = 'another active process'
    if (Test-Path -LiteralPath $ownerMetaPath -PathType Leaf) {
        try {
            $rawMeta = [IO.File]::ReadAllText($ownerMetaPath, [Text.Encoding]::UTF8) | ConvertFrom-Json
            if ($null -ne $rawMeta) {
                $holderPid = if ($rawMeta.PSObject.Properties['pid']) { [string]$rawMeta.pid } else { '?' }
                $holderOwner = if ($rawMeta.PSObject.Properties['owner']) { [string]$rawMeta.owner } else { 'unknown' }
                $holderSince = if ($rawMeta.PSObject.Properties['acquiredAtUtc']) { [string]$rawMeta.acquiredAtUtc } else { '?' }
                $parts = [Collections.Generic.List[string]]::new()
                if ($rawMeta.PSObject.Properties['slot']) {
                    $parts.Add("slot=$([string]$rawMeta.slot)")
                }
                $parts.Add("pid=$holderPid")
                $parts.Add("owner=$holderOwner")
                if ($rawMeta.PSObject.Properties['worktree'] -and -not [string]::IsNullOrWhiteSpace([string]$rawMeta.worktree)) {
                    $parts.Add("worktree=$([string]$rawMeta.worktree)")
                }
                if ($rawMeta.PSObject.Properties['worktreeKey']) {
                    $parts.Add("worktreeKey=$([string]$rawMeta.worktreeKey)")
                }
                $parts.Add("since=$holderSince")
                $holderInfo = ($parts -join ', ')
            }
        } catch {
            # Ignore unreadable sidecar metadata; never probe external process command lines.
        }
    }
    return $holderInfo
}

function Try-EnterPalInheritedFileLock {
    param(
        [Parameter(Mandatory)][hashtable]$LockState,
        [AllowEmptyString()][string]$ExpectedLockPath = '',
        [AllowEmptyString()][string]$ExpectedDirectory = ''
    )
    $inheritedPath = [Environment]::GetEnvironmentVariable($LockState.HeldPathEnvVar)
    $inheritedToken = [Environment]::GetEnvironmentVariable($LockState.TokenEnvVar)
    if ([string]::IsNullOrWhiteSpace($inheritedPath) -or [string]::IsNullOrWhiteSpace($inheritedToken)) {
        return $false
    }
    $inheritedNorm = Get-PalNormalizedPathForComparison -Path $inheritedPath
    if (-not [string]::IsNullOrWhiteSpace($ExpectedLockPath)) {
        $expectedNorm = Get-PalNormalizedPathForComparison -Path $ExpectedLockPath
        if ($inheritedNorm -cne $expectedNorm) {
            return $false
        }
    } elseif (-not [string]::IsNullOrWhiteSpace($ExpectedDirectory)) {
        $parentDir = Split-Path -Path $inheritedPath -Parent
        if ([string]::IsNullOrWhiteSpace($parentDir)) { return $false }
        $parentNorm = Get-PalNormalizedPathForComparison -Path $parentDir
        $expectedDirNorm = Get-PalNormalizedPathForComparison -Path $ExpectedDirectory
        if ($parentNorm -cne $expectedDirNorm) {
            return $false
        }
    }
    $ownerMetaPath = "$inheritedPath.owner.json"
    if (-not (Test-Path -LiteralPath $ownerMetaPath -PathType Leaf)) {
        return $false
    }
    $tokenMatched = $false
    try {
        $rawMeta = [IO.File]::ReadAllText($ownerMetaPath, [Text.Encoding]::UTF8) | ConvertFrom-Json
        if ($null -ne $rawMeta -and $rawMeta.PSObject.Properties['token'] -and ([string]$rawMeta.token -ceq $inheritedToken)) {
            $tokenMatched = $true
        }
    } catch {
        $tokenMatched = $false
    }
    if ($tokenMatched -and (Test-PalLockFileIsActivelyHeld -LockPath $inheritedPath)) {
        $LockState.Stream = $null
        $LockState.PathHeld = $inheritedPath
        $LockState.Depth = 1
        $LockState.Inherited = $true
        return $true
    }
    return $false
}

function Complete-PalManagedFileLockAcquire {
    param(
        [Parameter(Mandatory)][hashtable]$LockState,
        [Parameter(Mandatory)][IO.FileStream]$Stream,
        [Parameter(Mandatory)][string]$LockPath,
        [Parameter(Mandatory)][string]$OwnerLabel,
        [hashtable]$ExtraMeta = $null
    )
    $token = [guid]::NewGuid().ToString('N')
    $LockState.Stream = $Stream
    $LockState.PathHeld = $LockPath
    $LockState.Depth = 1
    $LockState.Inherited = $false
    $LockState.PrevHeldPath = [Environment]::GetEnvironmentVariable($LockState.HeldPathEnvVar)
    $LockState.PrevToken = [Environment]::GetEnvironmentVariable($LockState.TokenEnvVar)
    Set-Item -LiteralPath "Env:$($LockState.HeldPathEnvVar)" -Value $LockPath
    Set-Item -LiteralPath "Env:$($LockState.TokenEnvVar)" -Value $token

    $ownerMetaPath = "$LockPath.owner.json"
    try {
        $meta = [ordered]@{
            pid   = $PID
            owner = $OwnerLabel
        }
        if ($null -ne $ExtraMeta) {
            foreach ($k in $ExtraMeta.Keys) {
                $meta[$k] = $ExtraMeta[$k]
            }
        }
        $meta['acquiredAtUtc'] = (Get-Date).ToUniversalTime().ToString('o')
        $meta['token'] = $token
        $metaJson = ($meta | ConvertTo-Json -Compress) + "`n"
        [IO.File]::WriteAllText($ownerMetaPath, $metaJson, [Text.UTF8Encoding]::new($false))
    } catch {
        # Sidecar metadata is diagnostic-only; keep the OS file lock authoritative.
    }
}

function Enter-PalManagedFileLock {
    param(
        [Parameter(Mandatory)][hashtable]$LockState,
        [Parameter(Mandatory)][string]$LockPath,
        [Parameter(Mandatory)][string]$OwnerLabel,
        [hashtable]$ExtraMeta = $null
    )

    $normLockPath = Get-PalNormalizedPathForComparison -Path $LockPath

    if ($LockState.Depth -gt 0 -and -not [string]::IsNullOrWhiteSpace($LockState.PathHeld)) {
        $heldNorm = Get-PalNormalizedPathForComparison -Path $LockState.PathHeld
        if ($heldNorm -ceq $normLockPath) {
            $LockState.Depth++
            return
        }
        throw "$($LockState.Name) is already held in this process for '$($LockState.PathHeld)'; nested acquisition for a different lock path '$LockPath' is not allowed."
    }

    $parent = Split-Path -Path $LockPath -Parent
    if (-not [string]::IsNullOrWhiteSpace($parent)) {
        [void][IO.Directory]::CreateDirectory($parent)
    }

    # Safe parent -> child lock re-entrancy via inherited token verified against active lock sidecar.
    if (Try-EnterPalInheritedFileLock -LockState $LockState -ExpectedLockPath $LockPath) {
        return
    }

    try {
        $stream = [IO.FileStream]::new(
            $LockPath,
            [IO.FileMode]::OpenOrCreate,
            [IO.FileAccess]::ReadWrite,
            [IO.FileShare]::None
        )
    } catch [IO.IOException] {
        $holderInfo = Format-PalLockHolderInfo -LockPath $LockPath
        throw ($LockState.ContentionMessageTemplate -f $holderInfo)
    }

    Complete-PalManagedFileLockAcquire `
        -LockState $LockState `
        -Stream $stream `
        -LockPath $LockPath `
        -OwnerLabel $OwnerLabel `
        -ExtraMeta $ExtraMeta
}

function Exit-PalManagedFileLock {
    param([Parameter(Mandatory)][hashtable]$LockState)
    if ($LockState.Depth -le 0) {
        return
    }
    $LockState.Depth--
    if ($LockState.Depth -gt 0) {
        return
    }

    $wasInherited = $LockState.Inherited
    $lockPath = $LockState.PathHeld
    $stream = $LockState.Stream
    $prevHeldPath = $LockState.PrevHeldPath
    $prevToken = $LockState.PrevToken

    $LockState.Stream = $null
    $LockState.PathHeld = $null
    $LockState.Inherited = $false
    $LockState.PrevHeldPath = $null
    $LockState.PrevToken = $null

    if ($wasInherited) {
        return
    }

    if ($null -eq $prevHeldPath) { Remove-Item -LiteralPath "Env:$($LockState.HeldPathEnvVar)" -ErrorAction SilentlyContinue }
    else { Set-Item -LiteralPath "Env:$($LockState.HeldPathEnvVar)" -Value $prevHeldPath }
    if ($null -eq $prevToken) { Remove-Item -LiteralPath "Env:$($LockState.TokenEnvVar)" -ErrorAction SilentlyContinue }
    else { Set-Item -LiteralPath "Env:$($LockState.TokenEnvVar)" -Value $prevToken }

    if (-not [string]::IsNullOrWhiteSpace($lockPath)) {
        $ownerMetaPath = "$lockPath.owner.json"
        if (Test-Path -LiteralPath $ownerMetaPath -PathType Leaf) {
            try { Remove-Item -LiteralPath $ownerMetaPath -Force -ErrorAction SilentlyContinue } catch { }
        }
    }
    if ($null -ne $stream) {
        try { $stream.Dispose() } catch { }
    }
}

function Enter-PalEngineSerialLock {
    param(
        [string]$OwnerLabel = 'pal',
        [string]$RepositoryRoot = ''
    )
    $lockPath = Get-PalEngineLockPath -RepositoryRoot $RepositoryRoot
    $worktreeKey = Get-PalWorktreeLockKey -RepositoryRoot $RepositoryRoot
    Enter-PalManagedFileLock `
        -LockState $script:PalFileLocks['engine'] `
        -LockPath $lockPath `
        -OwnerLabel $OwnerLabel `
        -ExtraMeta ([ordered]@{ worktreeKey = $worktreeKey })
}

function Exit-PalEngineSerialLock {
    Exit-PalManagedFileLock -LockState $script:PalFileLocks['engine']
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
    Enter-PalManagedFileLock `
        -LockState $script:PalFileLocks['cacheWrite'] `
        -LockPath $lockPath `
        -OwnerLabel $OwnerLabel
}

function Exit-PalSharedCacheWriteLock {
    Exit-PalManagedFileLock -LockState $script:PalFileLocks['cacheWrite']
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

function Get-PalGpuConcurrencyLimit {
    $raw = [Environment]::GetEnvironmentVariable('PAL_GPU_CONCURRENCY_LIMIT')
    if ([string]::IsNullOrWhiteSpace($raw)) {
        return 2
    }
    $trimmed = $raw.Trim()
    $parsed = 0
    if ($trimmed -notmatch '^\d+$' -or -not [int]::TryParse($trimmed, [ref]$parsed) -or $parsed -lt 1 -or $parsed -gt 1024) {
        throw "Invalid PAL_GPU_CONCURRENCY_LIMIT='$raw'; expected an integer between 1 and 1024."
    }
    return $parsed
}

function Get-PalGpuSlotLockDirectory {
    if (-not [string]::IsNullOrWhiteSpace($env:PAL_GPU_SLOT_LOCK_DIR)) {
        return [IO.Path]::GetFullPath($env:PAL_GPU_SLOT_LOCK_DIR)
    }
    return [IO.Path]::GetTempPath()
}

function Get-PalGpuSlotLockPath {
    param([Parameter(Mandatory)][ValidateRange(0, 1024)][int]$SlotIndex)
    return Join-Path (Get-PalGpuSlotLockDirectory) "godot-pal-gpu-slot-$SlotIndex.lock"
}

function Get-PalGpuPoolCoordLockPath {
    return Join-Path (Get-PalGpuSlotLockDirectory) 'godot-pal-gpu-pool.coord.lock'
}

function Invoke-WithPalGpuPoolCoordLock {
    param([Parameter(Mandatory)][scriptblock]$ScriptBlock)
    $coordPath = Get-PalGpuPoolCoordLockPath
    $parent = Split-Path -Path $coordPath -Parent
    if (-not [string]::IsNullOrWhiteSpace($parent)) {
        [void][IO.Directory]::CreateDirectory($parent)
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(5)
    $coordStream = $null
    while ($null -eq $coordStream) {
        try {
            $coordStream = [IO.FileStream]::new(
                $coordPath,
                [IO.FileMode]::OpenOrCreate,
                [IO.FileAccess]::ReadWrite,
                [IO.FileShare]::None
            )
        } catch [IO.IOException] {
            if ([DateTime]::UtcNow -ge $deadline) {
                throw "Timed out waiting for GPU/Oracle lock pool coordinator ($coordPath)."
            }
            Start-Sleep -Milliseconds 20
        }
    }
    try {
        return (& $ScriptBlock)
    } finally {
        try { $coordStream.Dispose() } catch { }
    }
}

function Get-PalActiveGpuSlotHolders {
    param([int]$MinSlotCount = 0)
    $lockDir = Get-PalGpuSlotLockDirectory
    $slotPaths = [Collections.Generic.SortedDictionary[int, string]]::new()
    for ($i = 0; $i -lt $MinSlotCount; $i++) {
        $slotPaths[$i] = Get-PalGpuSlotLockPath -SlotIndex $i
    }
    if (Test-Path -LiteralPath $lockDir -PathType Container) {
        foreach ($f in @(Get-ChildItem -LiteralPath $lockDir -File -Filter 'godot-pal-gpu-slot-*.lock' -ErrorAction SilentlyContinue)) {
            if ($f.Name -match '^godot-pal-gpu-slot-(\d+)\.lock$') {
                $idx = 0
                if ([int]::TryParse($Matches[1], [ref]$idx)) {
                    $slotPaths[$idx] = $f.FullName
                }
            }
        }
    }
    $active = [Collections.Generic.List[object]]::new()
    foreach ($kv in $slotPaths.GetEnumerator()) {
        $p = $kv.Value
        if (-not (Test-Path -LiteralPath $p -PathType Leaf)) { continue }
        if (Test-PalLockFileIsActivelyHeld -LockPath $p) {
            $active.Add([ordered]@{
                SlotIndex = $kv.Key
                LockPath  = $p
                Info      = Format-PalLockHolderInfo -LockPath $p
            })
        }
    }
    return @($active)
}

function Get-PalGoldenWriteLockPath {
    if (-not [string]::IsNullOrWhiteSpace($env:PAL_GOLDEN_WRITE_LOCK_PATH)) {
        return [IO.Path]::GetFullPath($env:PAL_GOLDEN_WRITE_LOCK_PATH)
    }
    return Join-Path ([IO.Path]::GetTempPath()) 'godot-pal-golden-write.lock'
}

function Enter-PalGoldenWriteLock {
    param(
        [string]$OwnerLabel = 'pal-golden-write',
        [string]$RepositoryRoot = ''
    )
    $lockPath = Get-PalGoldenWriteLockPath
    $worktreeKey = Get-PalWorktreeLockKey -RepositoryRoot $RepositoryRoot
    $worktreeName = Get-PalWorktreeDisplayName -RepositoryRoot $RepositoryRoot
    Enter-PalManagedFileLock `
        -LockState $script:PalFileLocks['goldenWrite'] `
        -LockPath $lockPath `
        -OwnerLabel $OwnerLabel `
        -ExtraMeta ([ordered]@{ worktree = $worktreeName; worktreeKey = $worktreeKey })
}

function Exit-PalGoldenWriteLock {
    Exit-PalManagedFileLock -LockState $script:PalFileLocks['goldenWrite']
}

function Invoke-WithPalGoldenWriteLock {
    param(
        [string]$OwnerLabel = 'pal-golden-write',
        [string]$RepositoryRoot = '',
        [Parameter(Mandatory)][scriptblock]$ScriptBlock
    )
    Enter-PalGoldenWriteLock -OwnerLabel $OwnerLabel -RepositoryRoot $RepositoryRoot
    try {
        return (& $ScriptBlock)
    } finally {
        Exit-PalGoldenWriteLock
    }
}

function Get-PalReferenceOracleLockPath {
    if (-not [string]::IsNullOrWhiteSpace($env:PAL_ORACLE_LOCK_PATH)) {
        return [IO.Path]::GetFullPath($env:PAL_ORACLE_LOCK_PATH)
    }
    return Join-Path ([IO.Path]::GetTempPath()) 'godot-pal-reference-oracle.lock'
}

function Format-PalGpuSlotHoldersSummary {
    param([AllowEmptyCollection()][object[]]$Holders)
    if ($null -eq $Holders -or $Holders.Count -eq 0) {
        return 'another active process'
    }
    return (($Holders | ForEach-Object { "[slot $($_.SlotIndex): $($_.Info)]" }) -join '; ')
}

function Format-PalGpuBlockedByOracleMessage {
    param([Parameter(Mandatory)][string]$OracleLockPath)
    $oracleInfo = Format-PalLockHolderInfo -LockPath $OracleLockPath
    return "Cannot acquire GPU concurrency slot: Reference Oracle exclusive mutex is currently held ($oracleInfo); real GPU E2E and Reference Oracle are mutually exclusive."
}

function Enter-PalGpuSlotLock {
    param(
        [string]$OwnerLabel = 'test-e2e',
        [string]$RepositoryRoot = ''
    )
    $limit = Get-PalGpuConcurrencyLimit
    $lockState = $script:PalFileLocks['gpuSlot']
    $lockDir = Get-PalGpuSlotLockDirectory

    if ($lockState.Depth -gt 0 -and -not [string]::IsNullOrWhiteSpace($lockState.PathHeld)) {
        $heldParent = Split-Path -Path $lockState.PathHeld -Parent
        if ((Get-PalNormalizedPathForComparison -Path $heldParent) -ceq (Get-PalNormalizedPathForComparison -Path $lockDir)) {
            $lockState.Depth++
            return
        }
        throw "$($lockState.Name) is already held in this process for '$($lockState.PathHeld)'; nested acquisition in a different lock directory '$lockDir' is not allowed."
    }

    if (Try-EnterPalInheritedFileLock -LockState $lockState -ExpectedDirectory $lockDir) {
        return
    }

    if ($script:PalFileLocks['referenceOracle'].Depth -gt 0 -and -not [string]::IsNullOrWhiteSpace($script:PalFileLocks['referenceOracle'].PathHeld)) {
        throw (Format-PalGpuBlockedByOracleMessage -OracleLockPath $script:PalFileLocks['referenceOracle'].PathHeld)
    }

    $worktreeKey = Get-PalWorktreeLockKey -RepositoryRoot $RepositoryRoot
    $worktreeName = Get-PalWorktreeDisplayName -RepositoryRoot $RepositoryRoot

    Invoke-WithPalGpuPoolCoordLock -ScriptBlock {
        [void][IO.Directory]::CreateDirectory($lockDir)

        $oracleLockPath = Get-PalReferenceOracleLockPath
        if ((Test-Path -LiteralPath $oracleLockPath -PathType Leaf) -and (Test-PalLockFileIsActivelyHeld -LockPath $oracleLockPath)) {
            throw (Format-PalGpuBlockedByOracleMessage -OracleLockPath $oracleLockPath)
        }

        $activeHolders = @(Get-PalActiveGpuSlotHolders -MinSlotCount $limit)
        if ($activeHolders.Count -ge $limit) {
            $holdersText = Format-PalGpuSlotHoldersSummary -Holders $activeHolders
            throw "All GPU concurrency slots are occupied ($($activeHolders.Count)/$limit, PAL_GPU_CONCURRENCY_LIMIT=$limit). Current holders: $holdersText"
        }

        for ($slotIdx = 0; $slotIdx -lt $limit; $slotIdx++) {
            $slotPath = Get-PalGpuSlotLockPath -SlotIndex $slotIdx
            $stream = $null
            try {
                $stream = [IO.FileStream]::new(
                    $slotPath,
                    [IO.FileMode]::OpenOrCreate,
                    [IO.FileAccess]::ReadWrite,
                    [IO.FileShare]::None
                )
            } catch [IO.IOException] {
                $stream = $null
            }
            if ($null -ne $stream) {
                try {
                    Complete-PalManagedFileLockAcquire `
                        -LockState $lockState `
                        -Stream $stream `
                        -LockPath $slotPath `
                        -OwnerLabel $OwnerLabel `
                        -ExtraMeta ([ordered]@{
                            slot        = $slotIdx
                            worktree    = $worktreeName
                            worktreeKey = $worktreeKey
                        })
                } catch {
                    try { $stream.Dispose() } catch { }
                    throw
                }
                return
            }
        }

        $fallbackHolders = @(Get-PalActiveGpuSlotHolders -MinSlotCount $limit)
        $fallbackText = Format-PalGpuSlotHoldersSummary -Holders $fallbackHolders
        throw "All GPU concurrency slots are occupied ($($fallbackHolders.Count)/$limit, PAL_GPU_CONCURRENCY_LIMIT=$limit). Current holders: $fallbackText"
    }
}

function Exit-PalGpuSlotLock {
    Exit-PalManagedFileLock -LockState $script:PalFileLocks['gpuSlot']
}

function Invoke-WithPalGpuSlotLock {
    param(
        [string]$OwnerLabel = 'test-e2e',
        [string]$RepositoryRoot = '',
        [Parameter(Mandatory)][scriptblock]$ScriptBlock
    )
    Enter-PalGpuSlotLock -OwnerLabel $OwnerLabel -RepositoryRoot $RepositoryRoot
    try {
        return (& $ScriptBlock)
    } finally {
        Exit-PalGpuSlotLock
    }
}

function Enter-PalReferenceOracleLock {
    param(
        [string]$OwnerLabel = 'reference-oracle',
        [string]$RepositoryRoot = ''
    )
    $lockState = $script:PalFileLocks['referenceOracle']
    $oracleLockPath = Get-PalReferenceOracleLockPath
    $normOraclePath = Get-PalNormalizedPathForComparison -Path $oracleLockPath

    if ($lockState.Depth -gt 0 -and -not [string]::IsNullOrWhiteSpace($lockState.PathHeld)) {
        $heldNorm = Get-PalNormalizedPathForComparison -Path $lockState.PathHeld
        if ($heldNorm -ceq $normOraclePath) {
            $lockState.Depth++
            return
        }
        throw "$($lockState.Name) is already held in this process for '$($lockState.PathHeld)'; nested acquisition for a different lock path '$oracleLockPath' is not allowed."
    }

    if (Try-EnterPalInheritedFileLock -LockState $lockState -ExpectedLockPath $oracleLockPath) {
        return
    }

    if ($script:PalFileLocks['gpuSlot'].Depth -gt 0 -and -not [string]::IsNullOrWhiteSpace($script:PalFileLocks['gpuSlot'].PathHeld)) {
        $gpuInfo = Format-PalLockHolderInfo -LockPath $script:PalFileLocks['gpuSlot'].PathHeld
        throw "Cannot acquire Reference Oracle exclusive mutex: real GPU E2E slot is currently active ($gpuInfo); Reference Oracle and real GPU E2E are mutually exclusive."
    }

    $worktreeKey = Get-PalWorktreeLockKey -RepositoryRoot $RepositoryRoot
    $worktreeName = Get-PalWorktreeDisplayName -RepositoryRoot $RepositoryRoot

    Invoke-WithPalGpuPoolCoordLock -ScriptBlock {
        $activeGpu = @(Get-PalActiveGpuSlotHolders)
        if ($activeGpu.Count -gt 0) {
            $holdersText = Format-PalGpuSlotHoldersSummary -Holders $activeGpu
            throw "Cannot acquire Reference Oracle exclusive mutex: $($activeGpu.Count) real GPU E2E slot(s) currently active. Current holders: $holdersText. Reference Oracle and real GPU E2E are mutually exclusive."
        }

        $parent = Split-Path -Path $oracleLockPath -Parent
        if (-not [string]::IsNullOrWhiteSpace($parent)) {
            [void][IO.Directory]::CreateDirectory($parent)
        }
        try {
            $oracleStream = [IO.FileStream]::new(
                $oracleLockPath,
                [IO.FileMode]::OpenOrCreate,
                [IO.FileAccess]::ReadWrite,
                [IO.FileShare]::None
            )
        } catch [IO.IOException] {
            $holderInfo = Format-PalLockHolderInfo -LockPath $oracleLockPath
            throw ($lockState.ContentionMessageTemplate -f $holderInfo)
        }

        try {
            Complete-PalManagedFileLockAcquire `
                -LockState $lockState `
                -Stream $oracleStream `
                -LockPath $oracleLockPath `
                -OwnerLabel $OwnerLabel `
                -ExtraMeta ([ordered]@{
                    worktree    = $worktreeName
                    worktreeKey = $worktreeKey
                })
        } catch {
            try { $oracleStream.Dispose() } catch { }
            throw
        }
    }
}

function Exit-PalReferenceOracleLock {
    Exit-PalManagedFileLock -LockState $script:PalFileLocks['referenceOracle']
}

function Invoke-WithPalReferenceOracleLock {
    param(
        [string]$OwnerLabel = 'reference-oracle',
        [string]$RepositoryRoot = '',
        [Parameter(Mandatory)][scriptblock]$ScriptBlock
    )
    Enter-PalReferenceOracleLock -OwnerLabel $OwnerLabel -RepositoryRoot $RepositoryRoot
    try {
        return (& $ScriptBlock)
    } finally {
        Exit-PalReferenceOracleLock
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

    $dirInfo = [IO.DirectoryInfo]::new($fullLink)
    $fileInfo = [IO.FileInfo]::new($fullLink)
    $isLink = ($null -ne $fileInfo.LinkTarget) -or ($null -ne $dirInfo.LinkTarget)
    $existsOnDisk = [IO.Directory]::Exists($fullLink) -or [IO.File]::Exists($fullLink)
    if (-not $isLink -and $existsOnDisk) {
        try {
            $attrs = [IO.File]::GetAttributes($fullLink)
            $isLink = [bool]($attrs -band [IO.FileAttributes]::ReparsePoint)
        } catch {
            $isLink = $false
        }
    }
    if ($isLink) {
        if ($IsWindows) {
            $isDirLink = [IO.Directory]::Exists($fullLink)
            if (-not $isDirLink) {
                try {
                    $isDirLink = [bool](([IO.File]::GetAttributes($fullLink)) -band [IO.FileAttributes]::Directory)
                } catch {
                    $isDirLink = $false
                }
            }
            if ($isDirLink) {
                [IO.Directory]::Delete($fullLink, $false)
            } else {
                [IO.File]::Delete($fullLink)
            }
        } else {
            [IO.File]::Delete($fullLink)
        }
    } elseif ($existsOnDisk) {
        return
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
    'Get-PalGpuConcurrencyLimit',
    'Get-PalGpuSlotLockDirectory',
    'Get-PalGpuSlotLockPath',
    'Enter-PalGpuSlotLock',
    'Exit-PalGpuSlotLock',
    'Invoke-WithPalGpuSlotLock',
    'Get-PalGoldenWriteLockPath',
    'Enter-PalGoldenWriteLock',
    'Exit-PalGoldenWriteLock',
    'Invoke-WithPalGoldenWriteLock',
    'Get-PalReferenceOracleLockPath',
    'Enter-PalReferenceOracleLock',
    'Exit-PalReferenceOracleLock',
    'Invoke-WithPalReferenceOracleLock',
    'Set-PalDirectoryLink',
    'Get-PalIsolatedUserEnv',
    'Set-ProcessStartInfoEnvironment',
    'Invoke-WithPalIsolatedUserEnv',
    'Find-L1EngineLogAnomalies'
)
