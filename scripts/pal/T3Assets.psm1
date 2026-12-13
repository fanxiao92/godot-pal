Set-StrictMode -Version Latest

if (-not (Get-Command Resolve-ReadyGodotBinary -ErrorAction SilentlyContinue)) {
    Import-Module (Join-Path $PSScriptRoot 'PalCommon.psm1') -Global
}

$script:ExternalAssetsPackFileName = 'pal-assets.pck'
$script:ExternalAudioPackFileName = 'pal-audio.pck'
$script:ExternalPatchPackPrefix = 'pal-patch-'
$script:ExternalPackManifestUriPrefix = 'res://Assets/Pal/Packs'
$script:ExternalWorktreeLocalPackRelDir = '.artifacts/asset-packs'
$script:CoreRawArchives = @(
    'sss.mkf', 'data.mkf', 'map.mkf', 'gop.mkf', 'mgo.mkf',
    'pat.mkf', 'rgm.mkf', 'm_chs.slf', 'm_eng.slf',
    'mus.mkf', 'sounds.mkf'
)
$script:OptionalRawArchives = @(
    'm.msg', 'word.dat', 'abc.mkf', 'f.mkf', 'fbp.mkf', 'fire.mkf', 'ball.mkf', 'rng.mkf'
)

function Get-T3CacheRoot {
    if (-not [string]::IsNullOrWhiteSpace($env:PAL_CACHE_DIR)) {
        return [IO.Path]::GetFullPath($env:PAL_CACHE_DIR)
    }
    if ($IsWindows -and -not [string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
        return [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'godot-pal-cache'))
    }
    $homeDir = [Environment]::GetFolderPath([Environment+SpecialFolder]::UserProfile)
    if ([string]::IsNullOrWhiteSpace($homeDir)) { $homeDir = [IO.Path]::GetTempPath() }
    return [IO.Path]::GetFullPath((Join-Path $homeDir '.cache/godot-pal-cache'))
}

function Get-T3RawDataDirectory {
    $rawDir = $env:PAL_RAW_DATA_DIR
    if ([string]::IsNullOrWhiteSpace($rawDir)) {
        throw 'PAL_RAW_DATA_DIR is not set. Set PAL_RAW_DATA_DIR to the local directory containing original PAL game archives (SSS.MKF, DATA.MKF, MAP.MKF, GOP.MKF, MGO.MKF, PAT.MKF, RGM.MKF, m_chs.slf, m_eng.slf).'
    }
    $full = [IO.Path]::GetFullPath($rawDir)
    if (-not (Test-Path -LiteralPath $full -PathType Container)) {
        throw 'PAL_RAW_DATA_DIR does not point to an existing directory.'
    }
    return $full
}

function Get-FileSha256Lower {
    param([Parameter(Mandatory)][string]$Path)
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Get-StringSha256Short {
    param([Parameter(Mandatory)][string]$Text)
    $payload = [Text.Encoding]::UTF8.GetBytes($Text)
    $sha = [Security.Cryptography.SHA256]::HashData($payload)
    return ([Convert]::ToHexString($sha).ToLowerInvariant()).Substring(0, 16)
}

function Get-T3RawArchiveMap {
    param([Parameter(Mandatory)][string]$RawDataDir)
    $byLower = @{}
    foreach ($file in @(Get-ChildItem -LiteralPath $RawDataDir -File)) {
        $byLower[$file.Name.ToLowerInvariant()] = $file
    }
    $missing = @($script:CoreRawArchives | Where-Object { -not $byLower.ContainsKey($_) })
    if ($missing.Count -gt 0) {
        throw "PAL_RAW_DATA_DIR is missing required archive(s): $($missing -join ', ')."
    }
    $hashes = [ordered]@{}
    foreach ($name in @($script:CoreRawArchives + $script:OptionalRawArchives | Sort-Object -Unique)) {
        if ($byLower.ContainsKey($name)) {
            $fi = $byLower[$name]
            $h = Get-FileSha256Lower -Path $fi.FullName
            $hashes[$name] = "$name|$($fi.Length)|$h"
        }
    }
    return $hashes
}

function Get-T3CutsceneAviFingerprint {
    param([string]$RawDataDir = '')
    if ([string]::IsNullOrWhiteSpace($RawDataDir) -or -not (Test-Path -LiteralPath $RawDataDir -PathType Container)) {
        return 'avi:none'
    }
    $searchDirs = @($RawDataDir)
    $aviSubdir = Get-ChildItem -LiteralPath $RawDataDir -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -ieq 'avi' } | Select-Object -First 1
    if ($aviSubdir) { $searchDirs += $aviSubdir.FullName }

    $parts = [Collections.Generic.List[string]]::new()
    foreach ($name in @('1.avi', '2.avi', '3.avi', '4.avi', '5.avi', '6.avi')) {
        $match = $null
        foreach ($dir in $searchDirs) {
            $match = Get-ChildItem -LiteralPath $dir -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -ieq $name } | Select-Object -First 1
            if ($match) { break }
        }
        if ($match) {
            $h = Get-FileSha256Lower -Path $match.FullName
            $parts.Add("$name|$($match.Length)|$h")
        }
    }
    if ($parts.Count -eq 0) { return 'avi:none' }
    return ($parts -join ';')
}

function Get-T3RawDataHash {
    param([Parameter(Mandatory)][string]$RawDataDir)
    $hashes = Get-T3RawArchiveMap -RawDataDir $RawDataDir
    $lines = [Collections.Generic.List[string]]::new()
    foreach ($k in $hashes.Keys) {
        $lines.Add([string]$hashes[$k])
    }
    return Get-StringSha256Short -Text ($lines -join "`n")
}

function Get-T3SubdomainPlan {
    param(
        [Parameter(Mandatory)][hashtable]$RawFileHashes,
        [string]$AviFingerprint = 'avi:none'
    )

    function New-SubdomainHash {
        param([string]$Name, [string[]]$ArchiveNames, [string]$ParamsText)
        $parts = [Collections.Generic.List[string]]::new()
        $parts.Add("name=$Name")
        $parts.Add("root=res://Assets/Pal")
        $parts.Add("params=$ParamsText")
        foreach ($arch in @($ArchiveNames | Sort-Object -Unique)) {
            $entry = if ($RawFileHashes.Contains($arch)) { [string]$RawFileHashes[$arch] } else { "$arch|<absent>" }
            $parts.Add($entry)
        }
        return Get-StringSha256Short -Text ($parts -join "`n")
    }

    $plan = [Collections.Generic.List[hashtable]]::new()

    $plan.Add([ordered]@{
        Name          = 'dialogue'
        Subdir        = 'Dialogue'
        MarkerRelPath = 'Dialogue/Dialogue/Font.tres'
        Hash          = New-SubdomainHash -Name 'dialogue' -ArchiveNames @('m_chs.slf', 'm_eng.slf', 'rgm.mkf', 'data.mkf') -ParamsText 'extract-dialogue-all-portraits'
    })

    $plan.Add([ordered]@{
        Name          = 'world'
        Subdir        = 'World'
        MarkerRelPath = 'World/WorldManifest.tres'
        Hash          = New-SubdomainHash -Name 'world' -ArchiveNames @('sss.mkf', 'data.mkf', 'map.mkf', 'gop.mkf', 'mgo.mkf', 'pat.mkf') -ParamsText 'scenes=all;palette=0;lighting=day;no-preview'
    })

    $plan.Add([ordered]@{
        Name          = 'audio'
        Subdir        = 'Audio'
        MarkerRelPath = 'Audio/PalAudioManifest.tres'
        Hash          = New-SubdomainHash -Name 'audio' -ArchiveNames @('mus.mkf', 'sounds.mkf') -ParamsText 'bgm=all;sfx=all;fmt=2'
    })

    $plan.Add([ordered]@{
        Name          = 'cutscenes'
        Subdir        = 'Cutscenes'
        MarkerRelPath = 'Cutscenes/PalCutsceneManifest.tres'
        Hash          = New-SubdomainHash -Name 'cutscenes' -ArchiveNames @('rng.mkf', 'fbp.mkf', 'mgo.mkf') -ParamsText 'rng=all;fbp=all;mgo=default'
    })

    $plan.Add([ordered]@{
        Name          = 'cutscene-videos'
        Subdir        = 'CutsceneVideos'
        MarkerRelPath = ''
        Hash          = New-SubdomainHash -Name 'cutscene-videos' -ArchiveNames @() -ParamsText "avi-1..6:yuv420p;$AviFingerprint"
    })

    $plan.Add([ordered]@{
        Name          = 'fire-effects'
        Subdir        = 'FireEffects'
        MarkerRelPath = 'FireEffects/Sprites'
        Hash          = New-SubdomainHash -Name 'fire-effects' -ArchiveNames @('fire.mkf', 'pat.mkf') -ParamsText 'mode=fire'
    })

    $plan.Add([ordered]@{
        Name          = 'effect-sprite'
        Subdir        = 'EffectSprite'
        MarkerRelPath = 'EffectSprite/Sprites/10.res'
        Hash          = New-SubdomainHash -Name 'effect-sprite' -ArchiveNames @('data.mkf', 'pat.mkf') -ParamsText 'mode=effect'
    })

    $plan.Add([ordered]@{
        Name          = 'ui-sprite'
        Subdir        = 'UiSprite'
        MarkerRelPath = 'UiSprite/Sprites/9.res'
        Hash          = New-SubdomainHash -Name 'ui-sprite' -ArchiveNames @('data.mkf', 'pat.mkf') -ParamsText 'mode=ui'
    })

    $plan.Add([ordered]@{
        Name          = 'fighter-sprites'
        Subdir        = 'FighterSprites'
        MarkerRelPath = 'FighterSprites/Sprites'
        Hash          = New-SubdomainHash -Name 'fighter-sprites' -ArchiveNames @('f.mkf', 'pat.mkf') -ParamsText 'mode=f'
    })

    $plan.Add([ordered]@{
        Name          = 'enemy-sprites'
        Subdir        = 'EnemySprites'
        MarkerRelPath = 'EnemySprites/Sprites'
        Hash          = New-SubdomainHash -Name 'enemy-sprites' -ArchiveNames @('abc.mkf', 'pat.mkf') -ParamsText 'mode=abc'
    })

    $plan.Add([ordered]@{
        Name          = 'item-bitmaps'
        Subdir        = 'ItemBitmaps'
        MarkerRelPath = 'ItemBitmaps/Sprites'
        Hash          = New-SubdomainHash -Name 'item-bitmaps' -ArchiveNames @('ball.mkf', 'pat.mkf') -ParamsText 'archive=ball'
    })

    $plan.Add([ordered]@{
        Name          = 'campaign-data'
        Subdir        = 'CampaignData'
        MarkerRelPath = 'CampaignData/PalCampaignData.tres'
        Hash          = New-SubdomainHash -Name 'campaign-data' -ArchiveNames @('sss.mkf', 'data.mkf', 'm_chs.slf', 'm_eng.slf', 'word.dat') -ParamsText 'export-campaign-data'
    })

    return @($plan)
}

function Get-T3SubdomainStampPath {
    param(
        [Parameter(Mandatory)][string]$StagingDir,
        [Parameter(Mandatory)][string]$SubdomainName
    )
    return Join-Path (Join-Path $StagingDir '.stamps') "$SubdomainName.json"
}

function Read-T3SubdomainStamp {
    param(
        [Parameter(Mandatory)][string]$StagingDir,
        [Parameter(Mandatory)][string]$SubdomainName
    )
    $stampPath = Get-T3SubdomainStampPath -StagingDir $StagingDir -SubdomainName $SubdomainName
    if (-not (Test-Path -LiteralPath $stampPath -PathType Leaf)) { return $null }
    try {
        return ([IO.File]::ReadAllText($stampPath, [Text.Encoding]::UTF8) | ConvertFrom-Json)
    } catch {
        return $null
    }
}

function Test-T3SubdomainCacheHit {
    param(
        [Parameter(Mandatory)][string]$StagingDir,
        [Parameter(Mandatory)][hashtable]$Subdomain
    )
    $stamp = Read-T3SubdomainStamp -StagingDir $StagingDir -SubdomainName $Subdomain.Name
    if ($null -eq $stamp) { return $false }
    if (-not ($stamp.PSObject.Properties['hash']) -or ([string]$stamp.hash -cne [string]$Subdomain.Hash)) {
        return $false
    }
    if (-not [string]::IsNullOrWhiteSpace($Subdomain.MarkerRelPath)) {
        $markerFull = Join-Path $StagingDir $Subdomain.MarkerRelPath
        if (-not (Test-Path -LiteralPath $markerFull)) { return $false }
    }
    return $true
}

function Write-T3SubdomainStamp {
    param(
        [Parameter(Mandatory)][string]$StagingDir,
        [Parameter(Mandatory)][hashtable]$Subdomain,
        [hashtable]$Extra = $null
    )
    $stampsDir = Join-Path $StagingDir '.stamps'
    [void][IO.Directory]::CreateDirectory($stampsDir)
    $payload = [ordered]@{
        name         = $Subdomain.Name
        subdir       = $Subdomain.Subdir
        hash         = $Subdomain.Hash
        updatedAtUtc = [DateTime]::UtcNow.ToString('O')
    }
    if ($null -ne $Extra) {
        foreach ($k in $Extra.Keys) {
            $payload[$k] = $Extra[$k]
        }
    }
    $stampPath = Get-T3SubdomainStampPath -StagingDir $StagingDir -SubdomainName $Subdomain.Name
    $tmpPath = "$stampPath.tmp.$([guid]::NewGuid().ToString('N'))"
    [IO.File]::WriteAllText($tmpPath, ($payload | ConvertTo-Json -Depth 5) + "`n", [Text.UTF8Encoding]::new($false))
    [IO.File]::Move($tmpPath, $stampPath, $true)
}

function Get-T3StagingInfo {
    param(
        [Parameter(Mandatory)][string]$RepositoryRoot,
        [switch]$RequireRawData
    )
    $cacheRoot = Get-T3CacheRoot
    $rawPresent = -not [string]::IsNullOrWhiteSpace($env:PAL_RAW_DATA_DIR) -and (Test-Path -LiteralPath $env:PAL_RAW_DATA_DIR -PathType Container)
    if ($RequireRawData) {
        $rawDir = Get-T3RawDataDirectory
        $rawHash = Get-T3RawDataHash -RawDataDir $rawDir
    } elseif ($rawPresent) {
        $rawDir = [IO.Path]::GetFullPath($env:PAL_RAW_DATA_DIR)
        $rawHash = Get-T3RawDataHash -RawDataDir $rawDir
    } else {
        return [ordered]@{
            Configured       = $false
            RawHash          = $null
            PrepareSignature = $null
            CacheRoot        = $cacheRoot
            StagingDir       = $null
            GoldensDir       = $null
            StagingHit       = $false
            GoldensHit       = $false
            GoldenManifest   = $null
        }
    }

    $stagingDir = Join-Path $cacheRoot "staging/$rawHash"
    $goldensDir = Join-Path $cacheRoot "goldens/$rawHash"
    $stagingManifest = Join-Path $stagingDir 'cache-manifest.json'
    $goldenManifest = Join-Path $goldensDir 'golden-manifest.json'
    return [ordered]@{
        Configured       = $true
        RawHash          = $rawHash
        PrepareSignature = "raw:sha256-$rawHash"
        CacheRoot        = $cacheRoot
        StagingDir       = [IO.Path]::GetFullPath($stagingDir)
        GoldensDir       = [IO.Path]::GetFullPath($goldensDir)
        StagingHit       = (Test-Path -LiteralPath $stagingManifest -PathType Leaf)
        GoldensHit       = (Test-Path -LiteralPath $goldenManifest -PathType Leaf)
        GoldenManifest   = [IO.Path]::GetFullPath($goldenManifest)
    }
}

function Copy-DirectoryRecursive {
    param(
        [Parameter(Mandatory)][string]$SourceDir,
        [Parameter(Mandatory)][string]$DestinationDir
    )
    [void][IO.Directory]::CreateDirectory($DestinationDir)
    foreach ($file in [IO.Directory]::EnumerateFiles($SourceDir, '*', [IO.SearchOption]::AllDirectories)) {
        $rel = [IO.Path]::GetRelativePath($SourceDir, $file)
        $dst = Join-Path $DestinationDir $rel
        [void][IO.Directory]::CreateDirectory((Split-Path $dst -Parent))
        [IO.File]::Copy($file, $dst, $true)
    }
}

function Publish-T3SubdomainDirectory {
    param(
        [Parameter(Mandatory)][string]$SourceDir,
        [Parameter(Mandatory)][string]$TargetDir
    )
    $parent = Split-Path $TargetDir -Parent
    [void][IO.Directory]::CreateDirectory($parent)
    $stage = Join-Path $parent ('.stage-' + (Split-Path $TargetDir -Leaf) + '-' + [guid]::NewGuid().ToString('N'))
    $movedDirectly = $false
    try {
        [IO.Directory]::Move($SourceDir, $stage)
        $movedDirectly = $true
    } catch {
        Copy-DirectoryRecursive -SourceDir $SourceDir -DestinationDir $stage
    }
    if (Test-Path -LiteralPath $TargetDir) {
        Remove-Item -LiteralPath $TargetDir -Recurse -Force
    }
    [IO.Directory]::Move($stage, $TargetDir)
    if (-not $movedDirectly -and (Test-Path -LiteralPath $SourceDir)) {
        Remove-Item -LiteralPath $SourceDir -Recurse -Force
    }
}

function Resolve-PalExtractDll {
    param([Parameter(Mandatory)][string]$RepositoryRoot)
    $binRelease = Join-Path $RepositoryRoot 'tools/Pal.Extract/bin/Release'
    if (Test-Path -LiteralPath $binRelease -PathType Container) {
        $dll = Get-ChildItem -LiteralPath $binRelease -Recurse -Filter 'Pal.Extract.dll' -File -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
        if ($dll) { return $dll.FullName }
    }
    return $null
}

function Invoke-PalExtractBuilt {
    param(
        [string]$ExtractDll,
        [Parameter(Mandatory)][string]$ExtractProj,
        [Parameter(Mandatory)][string[]]$ExtractArgs
    )
    if ($ExtractDll) {
        & dotnet $ExtractDll @ExtractArgs | Out-Host
    } else {
        & dotnet run --no-build --project $ExtractProj --configuration Release -- @ExtractArgs | Out-Host
    }
    if ($LASTEXITCODE -ne 0) {
        throw "pal-extract $($ExtractArgs[0]) failed (exit $LASTEXITCODE)."
    }
}

function Initialize-T3Staging {
    param(
        [Parameter(Mandatory)][string]$RepositoryRoot,
        [string]$GodotPath = '',
        [scriptblock]$BeforeResourceLoad = $null
    )
    $rawDir = Get-T3RawDataDirectory
    $rawFileHashes = Get-T3RawArchiveMap -RawDataDir $rawDir
    $aviFingerprint = Get-T3CutsceneAviFingerprint -RawDataDir $rawDir
    $subdomainPlan = Get-T3SubdomainPlan -RawFileHashes $rawFileHashes -AviFingerprint $aviFingerprint

    function Resolve-StagingHitState {
        $currentInfo = Get-T3StagingInfo -RepositoryRoot $RepositoryRoot -RequireRawData
        $dirty = [Collections.Generic.List[hashtable]]::new()
        foreach ($sub in $subdomainPlan) {
            if (-not (Test-T3SubdomainCacheHit -StagingDir $currentInfo.StagingDir -Subdomain $sub)) {
                $dirty.Add($sub)
            }
        }
        if ($currentInfo.StagingHit -and $dirty.Count -eq 0) {
            $cvStamp = Read-T3SubdomainStamp -StagingDir $currentInfo.StagingDir -SubdomainName 'cutscene-videos'
            $cvSummary = if ($null -ne $cvStamp -and $cvStamp.PSObject.Properties['videoStatus']) { [string]$cvStamp.videoStatus } else { 'cached' }
            $currentInfo['PreparedNow'] = $false
            $currentInfo['RebuiltSubdomains'] = @()
            $currentInfo['CutsceneVideosStatus'] = $cvSummary
            return @{ IsHit = $true; Info = $currentInfo; DirtySubdomains = $dirty }
        }
        return @{ IsHit = $false; Info = $currentInfo; DirtySubdomains = $dirty }
    }

    if ($null -ne $BeforeResourceLoad) { & $BeforeResourceLoad | Out-Host }

    $initialState = Resolve-StagingHitState
    if ($initialState.IsHit) {
        return $initialState.Info
    }

    return (Invoke-WithPalSharedCacheWriteLock -OwnerLabel 't3-staging-prepare' -ScriptBlock {
    $lockedState = Resolve-StagingHitState
    if ($lockedState.IsHit) {
        return $lockedState.Info
    }
    $info = $lockedState.Info
    $dirtySubdomains = $lockedState.DirtySubdomains

    [void][IO.Directory]::CreateDirectory($info.StagingDir)
    $dirtyNames = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($d in $dirtySubdomains) { [void]$dirtyNames.Add($d.Name) }
    $subByName = @{}
    foreach ($sub in $subdomainPlan) { $subByName[$sub.Name] = $sub }

    $godot = Resolve-ReadyGodotBinary -ExplicitPath $GodotPath
    $extractProj = Join-Path $RepositoryRoot 'tools/Pal.Extract/Pal.Extract.csproj'
    $gameProj = Join-Path $RepositoryRoot 'src/Pal.Game/Pal.Game.csproj'

    Write-Host "==> Building Pal.Extract once for canonical asset staging (dirty=$($dirtyNames.Count)/$($subdomainPlan.Count))"
    & dotnet build $extractProj --configuration Release --nologo --verbosity quiet | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Failed to build Pal.Extract (exit $LASTEXITCODE)." }
    $extractDll = Resolve-PalExtractDll -RepositoryRoot $RepositoryRoot

    Write-Host '==> Building Pal.Game once for canonical native resource staging'
    & dotnet build $gameProj --disable-build-servers --nologo --verbosity quiet | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Failed to build Pal.Game (exit $LASTEXITCODE)." }

    $tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('pal-staging-work-' + [guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($tempRoot)
    # Transient Godot build path so Prepare-*.ps1 embeds canonical res://Assets/Pal/... URIs;
    # always removed in finally (zero loose files or junctions ever remain in the worktree).
    $transientPalDir = [IO.Path]::GetFullPath((Join-Path $RepositoryRoot 'src/Pal.Game/Assets/Pal'))
    $prevSkipBuild = $env:PAL_PREPARE_SKIP_BUILD
    $rebuilt = [Collections.Generic.List[string]]::new()
    $videoStatus = 'cached'
    try {
        $env:PAL_PREPARE_SKIP_BUILD = '1'
        $gdignorePath = Join-Path $info.StagingDir '.gdignore'
        if (-not (Test-Path -LiteralPath $gdignorePath)) {
            [IO.File]::WriteAllText($gdignorePath, '', [Text.UTF8Encoding]::new($false))
        }

        if (Test-Path -LiteralPath $transientPalDir) {
            Remove-Item -LiteralPath $transientPalDir -Recurse -Force
        }
        [void][IO.Directory]::CreateDirectory($transientPalDir)

        $refSdlpal = Join-Path $RepositoryRoot 'reference/sdlpal'

        # 1. Dialogue
        if ($dirtyNames.Contains('dialogue')) {
            $extDialogue = Join-Path $tempRoot 'extract-dialogue'
            Write-Host '==> [dialogue] Extracting real bilingual dialogue & full RGM.MKF portraits'
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('extract-dialogue', '--input', $rawDir, '--reference', $refSdlpal, '--output', $extDialogue)
            $dlgOut = Join-Path $transientPalDir 'Dialogue'
            Write-Host '==> [dialogue] Preparing native Godot bilingual dialogue assets'
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-DialoguePackage.ps1') `
                -InputPath $extDialogue -OutputPath $dlgOut -GodotPath $godot | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-DialoguePackage failed for Dialogue (exit $LASTEXITCODE)." }
            Publish-T3SubdomainDirectory -SourceDir $dlgOut -TargetDir (Join-Path $info.StagingDir 'Dialogue')
            Write-T3SubdomainStamp -StagingDir $info.StagingDir -Subdomain $subByName['dialogue']
            $rebuilt.Add('dialogue')
        }

        # 2. World (all scenes)
        if ($dirtyNames.Contains('world')) {
            $extEvents = Join-Path $tempRoot 'extract-events'
            Write-Host '==> [world] Exporting real SSS.MKF events from PAL_RAW_DATA_DIR'
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('export-events', '--input', $rawDir, '--output', $extEvents)
            $extWorld = Join-Path $tempRoot 'extract-world'
            Write-Host '==> [world] Extracting real multi-scene world bundle (scenes=all)'
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('extract-world', '--input', $rawDir, '--output', $extWorld, '--scenes', 'all', '--palette', '0', '--lighting', 'day', '--no-preview')
            $worldOut = Join-Path $transientPalDir 'World'
            Write-Host '==> [world] Preparing native Godot multi-scene world assets (timeout=3600s)'
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-World.ps1') `
                -InputPath $extWorld -OutputPath $worldOut -EventsPath $extEvents -GodotPath $godot -TimeoutSeconds 3600 | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-World failed for World (exit $LASTEXITCODE)." }
            Publish-T3SubdomainDirectory -SourceDir $worldOut -TargetDir (Join-Path $info.StagingDir 'World')
            Write-T3SubdomainStamp -StagingDir $info.StagingDir -Subdomain $subByName['world']
            $rebuilt.Add('world')
        }

        # 3. Audio (all BGM + all SFX)
        if ($dirtyNames.Contains('audio')) {
            $extAudio = Join-Path $tempRoot 'extract-audio'
            Write-Host '==> [audio] Exporting real audio bundle (bgm=all, sfx=all)'
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('export-audio', '--input', $rawDir, '--output', $extAudio, '--bgm-ids', 'all', '--sfx-ids', 'all')
            $audioOut = Join-Path $transientPalDir 'Audio'
            Write-Host '==> [audio] Preparing native Godot audio assets'
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-Audio.ps1') `
                -InputPath $extAudio -OutputPath $audioOut -GodotPath $godot -TimeoutSeconds 600 | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-Audio failed for Audio (exit $LASTEXITCODE)." }
            Publish-T3SubdomainDirectory -SourceDir $audioOut -TargetDir (Join-Path $info.StagingDir 'Audio')
            Write-T3SubdomainStamp -StagingDir $info.StagingDir -Subdomain $subByName['audio']
            $rebuilt.Add('audio')
        }

        # 4. Cutscenes (rng=all, fbp=all, mgo=default)
        if ($dirtyNames.Contains('cutscenes')) {
            $extCutscenes = Join-Path $tempRoot 'extract-cutscenes'
            Write-Host '==> [cutscenes] Exporting real cutscene bundle (rng=all, fbp=all, mgo=default)'
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('export-cutscenes', '--input', $rawDir, '--output', $extCutscenes, '--rng-ids', 'all', '--fbp-ids', 'all', '--mgo-ids', 'default')
            $cutscenesOut = Join-Path $transientPalDir 'Cutscenes'
            Write-Host '==> [cutscenes] Preparing native Godot cutscene assets'
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-Cutscenes.ps1') `
                -InputPath $extCutscenes -OutputPath $cutscenesOut -GodotPath $godot -TimeoutSeconds 600 | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-Cutscenes failed for Cutscenes (exit $LASTEXITCODE)." }
            Publish-T3SubdomainDirectory -SourceDir $cutscenesOut -TargetDir (Join-Path $info.StagingDir 'Cutscenes')
            Write-T3SubdomainStamp -StagingDir $info.StagingDir -Subdomain $subByName['cutscenes']
            $rebuilt.Add('cutscenes')
        }

        # 5. Conditional CutsceneVideos (scans 1..6.avi first; fail-closed if AVIs present and ffmpeg missing/fails; legal skip if no AVIs)
        if ($dirtyNames.Contains('cutscene-videos')) {
            $videoOut = Join-Path $tempRoot 'CutsceneVideos'
            Write-Host '==> [cutscene-videos] Conditional AVI->OGV transcode (fail-closed if 1..6.avi present and ffmpeg fails; legal skip if absent)'
            $videoLines = @(& pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-CutsceneVideos.ps1') `
                -AviInputPath $rawDir -OutputPath $videoOut -TimeoutSeconds 180)
            $videoExit = $LASTEXITCODE
            foreach ($vl in $videoLines) { Write-Host $vl }
            if ($videoExit -ne 0) { throw "Prepare-CutsceneVideos failed (exit $videoExit)." }
            $markerLine = ($videoLines | Where-Object { $_ -like 'PAL_PREPARE_CUTSCENE_VIDEOS:*' } | Select-Object -Last 1)
            $videoStatus = if ($markerLine) { $markerLine.Substring('PAL_PREPARE_CUTSCENE_VIDEOS:'.Length) } else { 'unknown' }
            $targetVideoDir = Join-Path $info.StagingDir 'CutsceneVideos'
            if (Test-Path -LiteralPath $videoOut -PathType Container) {
                Publish-T3SubdomainDirectory -SourceDir $videoOut -TargetDir $targetVideoDir
            } else {
                if (Test-Path -LiteralPath $targetVideoDir) {
                    Remove-Item -LiteralPath $targetVideoDir -Recurse -Force
                }
                [void][IO.Directory]::CreateDirectory($targetVideoDir)
            }
            Write-T3SubdomainStamp -StagingDir $info.StagingDir -Subdomain $subByName['cutscene-videos'] -Extra @{ videoStatus = $videoStatus }
            $rebuilt.Add('cutscene-videos')
        }

        # 6. FireEffects (FIRE.MKF)
        if ($dirtyNames.Contains('fire-effects')) {
            $extFire = Join-Path $tempRoot 'extract-fire'
            Write-Host '==> [fire-effects] Exporting and preparing FIRE.MKF spell VFX'
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('export-battle-images', '--input', $rawDir, '--archive', 'fire', '--output', $extFire)
            $fireOut = Join-Path $transientPalDir 'FireEffects'
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-FireEffects.ps1') `
                -InputPath $extFire -OutputPath $fireOut -Mode fire -GodotPath $godot -TimeoutSeconds 300 | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-FireEffects (-Mode fire) failed (exit $LASTEXITCODE)." }
            Publish-T3SubdomainDirectory -SourceDir $fireOut -TargetDir (Join-Path $info.StagingDir 'FireEffects')
            Write-T3SubdomainStamp -StagingDir $info.StagingDir -Subdomain $subByName['fire-effects']
            $rebuilt.Add('fire-effects')
        }

        # 7. EffectSprite (DATA.MKF chunk 10)
        if ($dirtyNames.Contains('effect-sprite')) {
            $extEffect = Join-Path $tempRoot 'extract-effect'
            Write-Host '==> [effect-sprite] Exporting and preparing DATA.MKF chunk 10 lpEffectSprite'
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('export-battle-images', '--input', $rawDir, '--archive', 'effect', '--output', $extEffect)
            $effectOut = Join-Path $transientPalDir 'EffectSprite'
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-FireEffects.ps1') `
                -InputPath $extEffect -OutputPath $effectOut -Mode effect -GodotPath $godot -TimeoutSeconds 120 | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-FireEffects (-Mode effect) failed (exit $LASTEXITCODE)." }
            Publish-T3SubdomainDirectory -SourceDir $effectOut -TargetDir (Join-Path $info.StagingDir 'EffectSprite')
            Write-T3SubdomainStamp -StagingDir $info.StagingDir -Subdomain $subByName['effect-sprite']
            $rebuilt.Add('effect-sprite')
        }

        # 8. UiSprite (DATA.MKF chunk 9)
        if ($dirtyNames.Contains('ui-sprite')) {
            $extUi = Join-Path $tempRoot 'extract-ui'
            Write-Host '==> [ui-sprite] Exporting and preparing DATA.MKF chunk 9 gpSpriteUI'
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('export-battle-images', '--input', $rawDir, '--archive', 'ui', '--output', $extUi)
            $uiOut = Join-Path $transientPalDir 'UiSprite'
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-FireEffects.ps1') `
                -InputPath $extUi -OutputPath $uiOut -Mode ui -GodotPath $godot -TimeoutSeconds 120 | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-FireEffects (-Mode ui) failed (exit $LASTEXITCODE)." }
            Publish-T3SubdomainDirectory -SourceDir $uiOut -TargetDir (Join-Path $info.StagingDir 'UiSprite')
            Write-T3SubdomainStamp -StagingDir $info.StagingDir -Subdomain $subByName['ui-sprite']
            $rebuilt.Add('ui-sprite')
        }

        # 9. FighterSprites (F.MKF)
        if ($dirtyNames.Contains('fighter-sprites')) {
            $extF = Join-Path $tempRoot 'extract-f'
            Write-Host '==> [fighter-sprites] Exporting and preparing F.MKF fighter & summon sprites'
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('export-battle-images', '--input', $rawDir, '--archive', 'f', '--output', $extF)
            $fighterOut = Join-Path $transientPalDir 'FighterSprites'
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-FireEffects.ps1') `
                -InputPath $extF -OutputPath $fighterOut -Mode f -GodotPath $godot -TimeoutSeconds 300 | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-FireEffects (-Mode f) failed (exit $LASTEXITCODE)." }
            Publish-T3SubdomainDirectory -SourceDir $fighterOut -TargetDir (Join-Path $info.StagingDir 'FighterSprites')
            Write-T3SubdomainStamp -StagingDir $info.StagingDir -Subdomain $subByName['fighter-sprites']
            $rebuilt.Add('fighter-sprites')
        }

        # 10. EnemySprites (ABC.MKF)
        if ($dirtyNames.Contains('enemy-sprites')) {
            $extAbc = Join-Path $tempRoot 'extract-abc'
            Write-Host '==> [enemy-sprites] Exporting and preparing ABC.MKF enemy battle sprites'
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('export-battle-images', '--input', $rawDir, '--archive', 'abc', '--output', $extAbc)
            $abcOut = Join-Path $transientPalDir 'EnemySprites'
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-FireEffects.ps1') `
                -InputPath $extAbc -OutputPath $abcOut -Mode abc -GodotPath $godot -TimeoutSeconds 600 | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-FireEffects (-Mode abc) failed (exit $LASTEXITCODE)." }
            Publish-T3SubdomainDirectory -SourceDir $abcOut -TargetDir (Join-Path $info.StagingDir 'EnemySprites')
            Write-T3SubdomainStamp -StagingDir $info.StagingDir -Subdomain $subByName['enemy-sprites']
            $rebuilt.Add('enemy-sprites')
        }

        # 11. ItemBitmaps (BALL.MKF)
        if ($dirtyNames.Contains('item-bitmaps')) {
            $extBall = Join-Path $tempRoot 'extract-ball'
            Write-Host '==> [item-bitmaps] Exporting and preparing BALL.MKF item bitmaps'
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('export-battle-images', '--input', $rawDir, '--archive', 'ball', '--output', $extBall)
            $ballOut = Join-Path $transientPalDir 'ItemBitmaps'
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-ItemBitmaps.ps1') `
                -InputPath $extBall -OutputPath $ballOut -GodotPath $godot -TimeoutSeconds 600 | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-ItemBitmaps failed (exit $LASTEXITCODE)." }
            Publish-T3SubdomainDirectory -SourceDir $ballOut -TargetDir (Join-Path $info.StagingDir 'ItemBitmaps')
            Write-T3SubdomainStamp -StagingDir $info.StagingDir -Subdomain $subByName['item-bitmaps']
            $rebuilt.Add('item-bitmaps')
        }

        # 12. CampaignData
        if ($dirtyNames.Contains('campaign-data')) {
            $extCampaign = Join-Path $tempRoot 'extract-campaign-data'
            Write-Host '==> [campaign-data] Exporting and preparing PalCampaignData.tres'
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('export-campaign-data', '--input', $rawDir, '--output', $extCampaign)
            $campaignOut = Join-Path $transientPalDir 'CampaignData'
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-CampaignData.ps1') `
                -InputPath $extCampaign -OutputPath $campaignOut -GodotPath $godot -TimeoutSeconds 180 | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-CampaignData failed (exit $LASTEXITCODE)." }
            Publish-T3SubdomainDirectory -SourceDir $campaignOut -TargetDir (Join-Path $info.StagingDir 'CampaignData')
            Write-T3SubdomainStamp -StagingDir $info.StagingDir -Subdomain $subByName['campaign-data']
            $rebuilt.Add('campaign-data')
        }

        $subdomainHashes = [ordered]@{}
        foreach ($sub in $subdomainPlan) {
            $subdomainHashes[$sub.Name] = $sub.Hash
        }
        $cacheManifest = [ordered]@{
            rawHash          = $info.RawHash
            prepareSignature = $info.PrepareSignature
            assetRootUri     = 'res://Assets/Pal'
            subdomains       = $subdomainHashes
            createdAtUtc     = [DateTime]::UtcNow.ToString('O')
        }
        $manifestPath = Join-Path $info.StagingDir 'cache-manifest.json'
        $manifestTmp = "$manifestPath.tmp.$([guid]::NewGuid().ToString('N'))"
        [IO.File]::WriteAllText(
            $manifestTmp,
            ($cacheManifest | ConvertTo-Json -Depth 6) + "`n",
            [Text.UTF8Encoding]::new($false)
        )
        [IO.File]::Move($manifestTmp, $manifestPath, $true)

        $info['StagingHit'] = $true
        $info['PreparedNow'] = ($rebuilt.Count -gt 0)
        $info['RebuiltSubdomains'] = @($rebuilt)
        $info['CutsceneVideosStatus'] = $videoStatus
        return $info
    } finally {
        if ($null -eq $prevSkipBuild) { Remove-Item Env:PAL_PREPARE_SKIP_BUILD -ErrorAction SilentlyContinue }
        else { $env:PAL_PREPARE_SKIP_BUILD = $prevSkipBuild }
        if (Test-Path -LiteralPath $transientPalDir) {
            Remove-Item -LiteralPath $transientPalDir -Recurse -Force -ErrorAction SilentlyContinue
        }
        if (Test-Path -LiteralPath $tempRoot) {
            Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
    }) # end Invoke-WithPalSharedCacheWriteLock
}

function Read-ExternalAssetPackManifest {
    param(
        [Parameter(Mandatory)][string]$PackPath,
        [Parameter(Mandatory)][string]$ManifestUri
    )
    $packName = [IO.Path]::GetFileName($PackPath)
    $maxFileCount = [uint32]1000000
    $maxManifestBytes = [uint64](16 * 1024 * 1024)

    $fs = [IO.File]::Open($PackPath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        $br = [IO.BinaryReader]::new($fs, [Text.Encoding]::UTF8, $true)
        try {
            $fileLen = $fs.Length
            $fileLenU64 = [uint64]$fileLen
            if ($fileLen -lt 24) {
                throw "External asset pack '$packName' is truncated or invalid (not a valid GDPC .pck file). Re-run ``./pal.ps1 assets pack`` to regenerate compatible asset packs."
            }

            $magicBytes = $br.ReadBytes(4)
            if ($magicBytes.Length -ne 4) {
                throw "External asset pack '$packName' is truncated while reading GDPC header. Re-run ``./pal.ps1 assets pack``."
            }
            $magic = [Text.Encoding]::ASCII.GetString($magicBytes)
            if ($magic -cne 'GDPC') {
                throw "External asset pack '$packName' has invalid GDPC magic '$magic'. Re-run ``./pal.ps1 assets pack`` to regenerate compatible asset packs."
            }

            $gdpcVersion = $br.ReadUInt32()
            if ($gdpcVersion -notin @([uint32]2, [uint32]3, [uint32]4)) {
                throw "External asset pack '$packName' has unsupported GDPC container format version $gdpcVersion. Re-run ``./pal.ps1 assets pack`` to regenerate compatible asset packs."
            }

            $minHeaderAndCount = if ($gdpcVersion -ge 3) { [int64]108 } else { [int64]100 }
            if ($fileLen -lt $minHeaderAndCount) {
                throw "External asset pack '$packName' is truncated (length $fileLen < minimum GDPC v$gdpcVersion header size $minHeaderAndCount). Re-run ``./pal.ps1 assets pack``."
            }

            [void]$br.ReadUInt32() # major
            [void]$br.ReadUInt32() # minor
            [void]$br.ReadUInt32() # patch
            $packFlags = $br.ReadUInt32()
            if (($packFlags -band [uint32]1) -ne 0) {
                throw "External asset pack '$packName' has an encrypted directory, which is unsupported. Re-run ``./pal.ps1 assets pack``."
            }

            $fileBaseU64 = $br.ReadUInt64()
            if ($fileBaseU64 -gt $fileLenU64) {
                throw "External asset pack '$packName' has an out-of-range file_base ($fileBaseU64 > $fileLenU64). Re-run ``./pal.ps1 assets pack``."
            }
            $dirOffsetU64 = if ($gdpcVersion -ge 3) { $br.ReadUInt64() } else { [uint64]0 }
            [void]$fs.Seek(16 * 4, [IO.SeekOrigin]::Current) # reserved[16]

            if ($gdpcVersion -ge 3) {
                if ($dirOffsetU64 -ge $fileLenU64 -or ($fileLenU64 - $dirOffsetU64) -lt [uint64]4) {
                    throw "External asset pack '$packName' has an out-of-range directory offset ($dirOffsetU64). Re-run ``./pal.ps1 assets pack``."
                }
                [void]$fs.Seek([int64]$dirOffsetU64, [IO.SeekOrigin]::Begin)
            } elseif (($fileLen - $fs.Position) -lt 4) {
                throw "External asset pack '$packName' is truncated before directory file count. Re-run ``./pal.ps1 assets pack``."
            }

            $fileCount = $br.ReadUInt32()
            if ($fileCount -gt $maxFileCount) {
                throw "External asset pack '$packName' has an unreasonable directory entry count ($fileCount > $maxFileCount). Re-run ``./pal.ps1 assets pack``."
            }

            for ([uint32]$i = 0; $i -lt $fileCount; $i++) {
                if (($fileLen - $fs.Position) -lt 4) {
                    throw "External asset pack '$packName' is truncated in directory entry $i (path length). Re-run ``./pal.ps1 assets pack``."
                }
                $pathLenU32 = $br.ReadUInt32()
                if ($pathLenU32 -eq 0 -or $pathLenU32 -gt [uint32]65536) {
                    throw "External asset pack '$packName' has corrupt directory entry path length ($pathLenU32)."
                }
                $pathLen = [int]$pathLenU32
                if (($fileLen - $fs.Position) -lt ([int64]$pathLen + 36)) {
                    throw "External asset pack '$packName' is truncated in directory entry $i. Re-run ``./pal.ps1 assets pack``."
                }
                $pathBytes = $br.ReadBytes($pathLen)
                if ($pathBytes.Length -ne $pathLen) {
                    throw "External asset pack '$packName' is truncated while reading path in directory entry $i."
                }
                $rawPath = [Text.Encoding]::UTF8.GetString($pathBytes).TrimEnd([char]0)
                $normPath = if ($rawPath.StartsWith('res://', [StringComparison]::Ordinal)) { $rawPath } else { "res://$rawPath" }
                $entryOffsetU64 = $br.ReadUInt64()
                $entrySizeU64 = $br.ReadUInt64()
                $md5Bytes = $br.ReadBytes(16)
                if ($md5Bytes.Length -ne 16) {
                    throw "External asset pack '$packName' is truncated while reading MD5 in directory entry $i."
                }
                $entryFlags = $br.ReadUInt32()

                if ($normPath.Equals($ManifestUri, [StringComparison]::OrdinalIgnoreCase)) {
                    if (($entryFlags -band [uint32]1) -ne 0) {
                        throw "External asset pack '$packName' has an encrypted manifest '$ManifestUri', which is unsupported."
                    }
                    if ($entryOffsetU64 -gt ($fileLenU64 - $fileBaseU64)) {
                        throw "External asset pack '$packName' has corrupt manifest offset for '$ManifestUri'."
                    }
                    $absOffset = [int64]($fileBaseU64 + $entryOffsetU64)
                    $remainingFromOffset = [uint64]($fileLen - $absOffset)
                    if ($entrySizeU64 -gt $remainingFromOffset -or $entrySizeU64 -gt $maxManifestBytes) {
                        throw "External asset pack '$packName' has corrupt manifest bounds for '$ManifestUri'."
                    }
                    $manifestLen = [int]$entrySizeU64
                    [void]$fs.Seek($absOffset, [IO.SeekOrigin]::Begin)
                    $manifestBytes = $br.ReadBytes($manifestLen)
                    if ($manifestBytes.Length -ne $manifestLen) {
                        throw "External asset pack '$packName' is truncated while reading manifest '$ManifestUri'."
                    }
                    $manifestText = [Text.Encoding]::UTF8.GetString($manifestBytes)
                    $packKind = ''
                    if ($manifestText -match '(?m)^\s*PackKind\s*=\s*"([^"]*)"\s*$') {
                        $packKind = [string]$Matches[1]
                    }
                    $prepSig = ''
                    if ($manifestText -match '(?m)^\s*PrepareSignature\s*=\s*"([^"]*)"\s*$') {
                        $prepSig = [string]$Matches[1]
                    }
                    return [ordered]@{
                        Found            = $true
                        PackKind         = $packKind
                        PrepareSignature = $prepSig
                        FileCount        = [int]$fileCount
                    }
                }
            }

            return [ordered]@{
                Found            = $false
                PackKind         = ''
                PrepareSignature = ''
                FileCount        = [int]$fileCount
            }
        } finally {
            $br.Dispose()
        }
    } finally {
        $fs.Dispose()
    }
}

function Test-ExternalAssetPackDirectory {
    param(
        [Parameter(Mandatory)][string]$PackDir,
        [Parameter(Mandatory)][string]$SourceLabel,
        [switch]$IsExplicit
    )
    $noFallback = if ($IsExplicit) { ' Explicit override is fail-closed and will not fall back.' } else { '' }
    $hint = "Place $($script:ExternalAssetsPackFileName) and $($script:ExternalAudioPackFileName) in '$PackDir', or specify PAL_ASSETS_PACK_DIR / --assets-pck-dir <dir>. Generate them locally with ``./pal.ps1 assets pack``."

    if (-not [IO.Directory]::Exists($PackDir)) {
        throw "External asset pack directory from $SourceLabel does not exist: '$PackDir'.$noFallback $hint"
    }

    $topFiles = @(Get-ChildItem -LiteralPath $PackDir -File -ErrorAction SilentlyContinue)
    $assetsFile = $topFiles | Where-Object { $_.Name -ieq $script:ExternalAssetsPackFileName } | Select-Object -First 1
    $audioFile = $topFiles | Where-Object { $_.Name -ieq $script:ExternalAudioPackFileName } | Select-Object -First 1

    $missing = [Collections.Generic.List[string]]::new()
    if ($null -eq $assetsFile) { $missing.Add($script:ExternalAssetsPackFileName) }
    if ($null -eq $audioFile) { $missing.Add($script:ExternalAudioPackFileName) }
    if ($missing.Count -gt 0) {
        throw "Missing required external asset pack(s) in $SourceLabel ('$PackDir'): $($missing -join ', ').$noFallback $hint"
    }

    $packsToCheck = [Collections.Generic.List[hashtable]]::new()
    $packsToCheck.Add(@{
        File         = $assetsFile
        ManifestUri  = "$($script:ExternalPackManifestUriPrefix)/pal-assets.manifest.tres"
        Required     = $true
        ExpectedKind = 'assets'
    })
    $packsToCheck.Add(@{
        File         = $audioFile
        ManifestUri  = "$($script:ExternalPackManifestUriPrefix)/pal-audio.manifest.tres"
        Required     = $true
        ExpectedKind = 'audio'
    })

    $patchFiles = @($topFiles | Where-Object {
        $_.Name.Length -gt ($script:ExternalPatchPackPrefix.Length + 4) `
            -and $_.Name.StartsWith($script:ExternalPatchPackPrefix, [StringComparison]::OrdinalIgnoreCase) `
            -and $_.Name.EndsWith('.pck', [StringComparison]::OrdinalIgnoreCase)
    } | Sort-Object -Property @{ Expression = { $_.Name.ToLowerInvariant() } }, @{ Expression = { $_.Name } })

    foreach ($pf in $patchFiles) {
        $stem = [IO.Path]::GetFileNameWithoutExtension($pf.Name)
        $packsToCheck.Add(@{
            File         = $pf
            ManifestUri  = "$($script:ExternalPackManifestUriPrefix)/$stem.manifest.tres"
            Required     = $false
            ExpectedKind = 'patch'
        })
    }

    $prepareSignature = ''
    $validatedNames = [Collections.Generic.List[string]]::new()
    foreach ($entry in $packsToCheck) {
        $packFile = $entry.File
        $manifest = Read-ExternalAssetPackManifest -PackPath $packFile.FullName -ManifestUri $entry.ManifestUri
        if (-not $manifest.Found) {
            if ($entry.Required) {
                throw "Required external asset pack '$($packFile.Name)' is missing native manifest '$($entry.ManifestUri)'.$noFallback Re-run ``./pal.ps1 assets pack`` to regenerate compatible asset packs."
            }
            $validatedNames.Add($packFile.Name)
            continue
        }
        if ($null -ne $entry.ExpectedKind -and ($manifest.PackKind -ine [string]$entry.ExpectedKind)) {
            throw "External asset pack '$($packFile.Name)' has mismatched PackKind '$($manifest.PackKind)' (expected '$($entry.ExpectedKind)').$noFallback Re-run ``./pal.ps1 assets pack`` to regenerate compatible asset packs."
        }
        if ([string]::IsNullOrWhiteSpace($manifest.PrepareSignature)) {
            throw "External asset pack '$($packFile.Name)' has an empty PrepareSignature in '$($entry.ManifestUri)'.$noFallback Re-run ``./pal.ps1 assets pack`` to regenerate compatible asset packs."
        }
        if ($entry.ExpectedKind -eq 'assets') {
            $prepareSignature = $manifest.PrepareSignature
        }
        $validatedNames.Add($packFile.Name)
    }

    return [ordered]@{
        PackDir          = $PackDir
        Packs            = @($validatedNames)
        PrepareSignature = $prepareSignature
    }
}

function Resolve-T3ExternalAssetPackConfig {
    param(
        [Parameter(Mandatory)][string]$RepositoryRoot,
        [AllowNull()][object]$ExplicitPackDir = $null,
        [AllowNull()][object]$EnvPackDir = $null
    )
    $effectiveEnv = if ($PSBoundParameters.ContainsKey('EnvPackDir')) { $EnvPackDir } else { $env:PAL_ASSETS_PACK_DIR }

    $source = $null
    $resolvedDir = $null
    $isExplicit = $false
    $sourceLabel = ''

    if ($null -ne $ExplicitPackDir) {
        $trimmed = ([string]$ExplicitPackDir).Trim()
        if ($trimmed.Length -eq 0) {
            throw "External asset packs: --assets-pck-dir cannot be empty. Explicit override is fail-closed and will not fall back. Generate them locally with ``./pal.ps1 assets pack``."
        }
        $source = 'cli'
        $sourceLabel = 'CLI --assets-pck-dir'
        $resolvedDir = Resolve-PathUnderRoot -Root $RepositoryRoot -Path $trimmed
        $isExplicit = $true
    } elseif ($null -ne $effectiveEnv -and ([string]$effectiveEnv).Length -gt 0) {
        $trimmed = ([string]$effectiveEnv).Trim()
        if ($trimmed.Length -eq 0) {
            throw "External asset packs: PAL_ASSETS_PACK_DIR cannot be empty. Explicit override is fail-closed and will not fall back. Generate them locally with ``./pal.ps1 assets pack``."
        }
        $source = 'env'
        $sourceLabel = 'environment variable PAL_ASSETS_PACK_DIR'
        $resolvedDir = Resolve-PathUnderRoot -Root $RepositoryRoot -Path $trimmed
        $isExplicit = $true
    } else {
        $source = 'worktree-local'
        $sourceLabel = "worktree-local directory ($($script:ExternalWorktreeLocalPackRelDir))"
        $resolvedDir = [IO.Path]::GetFullPath((Join-Path $RepositoryRoot $script:ExternalWorktreeLocalPackRelDir))
        $isExplicit = $false
    }

    $validated = Test-ExternalAssetPackDirectory -PackDir $resolvedDir -SourceLabel $sourceLabel -IsExplicit:$isExplicit

    $cacheRoot = Get-T3CacheRoot
    $goldenKey = if ($validated.PrepareSignature -match 'raw:sha256-([0-9a-fA-F]+)') {
        $Matches[1].ToLowerInvariant()
    } else {
        Get-StringSha256Short -Text $validated.PrepareSignature
    }
    $goldensDir = [IO.Path]::GetFullPath((Join-Path $cacheRoot "goldens/$goldenKey"))
    $goldenManifest = [IO.Path]::GetFullPath((Join-Path $goldensDir 'golden-manifest.json'))

    return [ordered]@{
        Enabled             = $true
        Source              = $source
        PackDir             = $validated.PackDir
        Packs               = $validated.Packs
        PrepareSignature    = $validated.PrepareSignature
        CacheKey            = "pck:$($validated.PrepareSignature)"
        GoldensDir          = $goldensDir
        GoldensHit          = (Test-Path -LiteralPath $goldenManifest -PathType Leaf)
        AudioManifestUri    = 'res://Assets/Pal/Audio/PalAudioManifest.tres'
        CutsceneManifestUri = 'res://Assets/Pal/Cutscenes/PalCutsceneManifest.tres'
        CampaignDataUri     = 'res://Assets/Pal/CampaignData/PalCampaignData.tres'
    }
}

Export-ModuleMember -Function @(
    'Get-T3CacheRoot',
    'Get-T3RawDataDirectory',
    'Get-T3RawArchiveMap',
    'Get-T3CutsceneAviFingerprint',
    'Get-T3RawDataHash',
    'Get-T3SubdomainPlan',
    'Test-T3SubdomainCacheHit',
    'Write-T3SubdomainStamp',
    'Publish-T3SubdomainDirectory',
    'Get-T3StagingInfo',
    'Initialize-T3Staging',
    'Read-ExternalAssetPackManifest',
    'Test-ExternalAssetPackDirectory',
    'Resolve-T3ExternalAssetPackConfig'
)
