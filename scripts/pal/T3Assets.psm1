Set-StrictMode -Version Latest

if (-not (Get-Command Resolve-ReadyGodotBinary -ErrorAction SilentlyContinue)) {
    Import-Module (Join-Path $PSScriptRoot 'PalCommon.psm1') -Global
}

$script:T3PrepareVersion = 'v4'
$script:T3PrepareRevision = 2
$script:ExternalPackFormatVersion = 2
$script:ExternalAssetsPackFileName = 'pal-assets.pck'
$script:ExternalAudioPackFileName = 'pal-audio.pck'
$script:ExternalPatchPackPrefix = 'pal-patch-'
$script:ExternalPackManifestUriPrefix = 'res://Assets/T3Real/Packs'
$script:ExternalWorktreeLocalPackRelDir = '.artifacts/asset-packs'
$script:T3DefaultWorldScenes = '1,2,3,4,5,6'
# Default scope covers all 8 WIN95 engine-hardcoded BGMs (Win95AssetBaseline.HardcodedBgmIds: 2,3,4,5,9,17,25,26) plus scenes 1..6 BGMs (6,7,18).
$script:T3DefaultBgmIds = '2,3,4,5,6,7,9,17,18,25,26'
# Default scope covers all 7 WIN95 engine-hardcoded SFXs (Win95AssetBaseline.HardcodedSfxIds: 0,28,29,45,47,78,212) plus smoke SFXs (1..16).
$script:T3DefaultSfxIds = '0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,28,29,45,47,78,212'
# Default scope covers all 3 WIN95 engine-hardcoded RNGs (Win95AssetBaseline.HardcodedRngIds: 6,10,11) plus smoke RNGs (0,1).
$script:T3DefaultCutsceneRngIds = '0,1,6,10,11'
# 'default' delegates directly to Win95AssetBaseline.HardcodedFbpIds (0..4, 59..77) and HardcodedMgoIds (71,73,571,572,635).
$script:T3DefaultCutsceneFbpIds = 'default'
$script:T3DefaultCutsceneMgoIds = 'default'
$script:CoreRawArchives = @(
    'sss.mkf', 'data.mkf', 'map.mkf', 'gop.mkf', 'mgo.mkf',
    'pat.mkf', 'rgm.mkf', 'm_chs.slf', 'm_eng.slf',
    'mus.mkf', 'sounds.mkf'
)
$script:OptionalRawArchives = @(
    'm.msg', 'word.dat', 'abc.mkf', 'f.mkf', 'fbp.mkf', 'fire.mkf', 'ball.mkf', 'rng.mkf'
)

function Resolve-T3PrepareScope {
    param([string]$Scope = 'default')
    $normalized = if ([string]::IsNullOrWhiteSpace($Scope)) { 'default' } else { $Scope.Trim().ToLowerInvariant() }
    switch ($normalized) {
        'default' {
            return [ordered]@{
                Scope                      = 'default'
                VersionTag                 = $script:T3PrepareVersion
                CacheDirSuffix             = "$($script:T3PrepareVersion)-r$($script:T3PrepareRevision)"
                ScenesArg                  = $script:T3DefaultWorldScenes
                BgmIdsArg                  = $script:T3DefaultBgmIds
                SfxIdsArg                  = $script:T3DefaultSfxIds
                CutsceneRngIds             = $script:T3DefaultCutsceneRngIds
                CutsceneFbpIds             = $script:T3DefaultCutsceneFbpIds
                CutsceneMgoIds             = $script:T3DefaultCutsceneMgoIds
                TranscodeVideos            = $false
                IncludeLegacySlices        = $true
                IncludeFullCampaignDomains = $false
            }
        }
        'full' {
            return [ordered]@{
                Scope                      = 'full'
                VersionTag                 = "$($script:T3PrepareVersion)-full"
                CacheDirSuffix             = "$($script:T3PrepareVersion)-full-r$($script:T3PrepareRevision)"
                ScenesArg                  = 'all'
                BgmIdsArg                  = 'all'
                SfxIdsArg                  = 'all'
                CutsceneRngIds             = 'all'
                CutsceneFbpIds             = 'all'
                # Cutscene MGO exports ONLY the 5 cutscene-dedicated sprites (71,73,571,572,635 from Win95AssetBaseline);
                # all world/NPC/party MGO sprites are already exported by the 'world' subdomain without duplication.
                CutsceneMgoIds             = 'default'
                TranscodeVideos            = $true
                # Full scope is a strict superset of default so `assets pack` (default --scope full)
                # includes Scene4, Events, and authored story packages required by canonical T3 E2E scenarios.
                IncludeLegacySlices        = $true
                IncludeFullCampaignDomains = $true
            }
        }
        default {
            throw "Unsupported T3 assets scope '$Scope'. Allowed: default, full."
        }
    }
}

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
        [Parameter(Mandatory)][hashtable]$ScopeInfo,
        [Parameter(Mandatory)][hashtable]$RawFileHashes
    )

    function New-SubdomainHash {
        param([string]$Name, [string[]]$ArchiveNames, [string]$ParamsText)
        $parts = [Collections.Generic.List[string]]::new()
        $parts.Add("name=$Name")
        $parts.Add("scope=$($ScopeInfo.Scope)")
        $parts.Add("rev=$($script:T3PrepareRevision)")
        $parts.Add("params=$ParamsText")
        foreach ($arch in @($ArchiveNames | Sort-Object -Unique)) {
            $entry = if ($RawFileHashes.Contains($arch)) { [string]$RawFileHashes[$arch] } else { "$arch|<absent>" }
            $parts.Add($entry)
        }
        return Get-StringSha256Short -Text ($parts -join "`n")
    }

    $plan = [Collections.Generic.List[hashtable]]::new()

    if ($ScopeInfo.IncludeLegacySlices) {
        $plan.Add([ordered]@{
            Name          = 'scene4'
            Subdir        = 'Scene4'
            MarkerRelPath = 'Scene4/Scenes/Scene.tscn'
            Hash          = New-SubdomainHash -Name 'scene4' -ArchiveNames @('sss.mkf', 'data.mkf', 'map.mkf', 'gop.mkf', 'mgo.mkf', 'pat.mkf') -ParamsText 'scene=4;palette=0;lighting=day'
        })
        $plan.Add([ordered]@{
            Name          = 'events'
            Subdir        = 'Events'
            MarkerRelPath = 'Events/index.json'
            Hash          = New-SubdomainHash -Name 'events' -ArchiveNames @('sss.mkf') -ParamsText 'export-events'
        })
    }

    $plan.Add([ordered]@{
        Name          = 'dialogue'
        Subdir        = 'Dialogue'
        MarkerRelPath = 'Dialogue/Dialogue/Font.tres'
        Hash          = New-SubdomainHash -Name 'dialogue' -ArchiveNames @('m_chs.slf', 'm_eng.slf', 'rgm.mkf', 'data.mkf') -ParamsText 'extract-dialogue-all-portraits'
    })

    if ($ScopeInfo.IncludeLegacySlices) {
        $plan.Add([ordered]@{
            Name          = 'scene4-profiles'
            Subdir        = 'Scene4'
            MarkerRelPath = 'Scene4/NpcInteraction.tres'
            Hash          = New-SubdomainHash -Name 'scene4-profiles' -ArchiveNames @('sss.mkf', 'data.mkf', 'map.mkf', 'gop.mkf', 'mgo.mkf', 'pat.mkf', 'm_chs.slf', 'm_eng.slf', 'rgm.mkf') -ParamsText 'scene4-profiles'
        })
    }

    $plan.Add([ordered]@{
        Name          = 'world'
        Subdir        = 'World'
        MarkerRelPath = 'World/WorldManifest.tres'
        Hash          = New-SubdomainHash -Name 'world' -ArchiveNames @('sss.mkf', 'data.mkf', 'map.mkf', 'gop.mkf', 'mgo.mkf', 'pat.mkf') -ParamsText "scenes=$($ScopeInfo.ScenesArg);palette=0;lighting=day;no-preview"
    })
    $plan.Add([ordered]@{
        Name          = 'audio'
        Subdir        = 'Audio'
        MarkerRelPath = 'Audio/PalAudioManifest.tres'
        Hash          = New-SubdomainHash -Name 'audio' -ArchiveNames @('mus.mkf', 'sounds.mkf') -ParamsText "bgm=$($ScopeInfo.BgmIdsArg);sfx=$($ScopeInfo.SfxIdsArg)"
    })
    $plan.Add([ordered]@{
        Name          = 'cutscenes'
        Subdir        = 'Cutscenes'
        MarkerRelPath = 'Cutscenes/PalCutsceneManifest.tres'
        Hash          = New-SubdomainHash -Name 'cutscenes' -ArchiveNames @('rng.mkf', 'fbp.mkf', 'mgo.mkf') -ParamsText "rng=$($ScopeInfo.CutsceneRngIds);fbp=$($ScopeInfo.CutsceneFbpIds);mgo=$($ScopeInfo.CutsceneMgoIds)"
    })

    if ($ScopeInfo.TranscodeVideos) {
        $plan.Add([ordered]@{
            Name          = 'cutscene-videos'
            Subdir        = 'CutsceneVideos'
            MarkerRelPath = ''
            Hash          = New-SubdomainHash -Name 'cutscene-videos' -ArchiveNames @() -ParamsText 'avi-1..6:yuv420p'
        })
    }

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
    # Unified FighterSprites covers all F.MKF player battle sprites (0..9) and summon god sprites (>=10) in both default and full scopes.
    $plan.Add([ordered]@{
        Name          = 'fighter-sprites'
        Subdir        = 'FighterSprites'
        MarkerRelPath = 'FighterSprites/Sprites'
        Hash          = New-SubdomainHash -Name 'fighter-sprites' -ArchiveNames @('f.mkf', 'pat.mkf') -ParamsText 'mode=f'
    })

    if ($ScopeInfo.IncludeFullCampaignDomains) {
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
    }

    if ($ScopeInfo.IncludeLegacySlices) {
        $plan.Add([ordered]@{
            Name                   = 'story-packages'
            Subdir                 = 'BattleStory'
            ProducedSubdirs        = @('AuthoredStatic', 'DynamicStatic', 'BattleStory', 'LostReloadStory', 'DynamicStory')
            MarkerRelPath          = 'DynamicStory/Story/Story.tres'
            RequiredMarkerRelPaths = @(
                'AuthoredStatic/Scenes/Scene.tscn',
                'DynamicStatic/Scenes/Scene.tscn',
                'DynamicStatic/Exploration.tres',
                'BattleStory/Numbers/BattleContent.tres',
                'BattleStory/Story/Story.tres',
                'BattleStory/Story/Visual.tres',
                'LostReloadStory/Numbers/BattleContent.tres',
                'LostReloadStory/Story/Story.tres',
                'LostReloadStory/Story/Visual.tres',
                'DynamicStory/Numbers/BattleContent.tres',
                'DynamicStory/Story/Story.tres',
                'DynamicStory/Story/Visual.tres'
            )
            Hash                   = New-SubdomainHash -Name 'story-packages' -ArchiveNames @() -ParamsText 'authored-battle-v3'
        })
    }

    return @($plan)
}

function Get-T3SubdomainStampPath {
    param(
        [Parameter(Mandatory)][string]$AssetsDir,
        [Parameter(Mandatory)][string]$SubdomainName
    )
    return Join-Path (Join-Path $AssetsDir '.stamps') "$SubdomainName.json"
}

function Read-T3SubdomainStamp {
    param(
        [Parameter(Mandatory)][string]$AssetsDir,
        [Parameter(Mandatory)][string]$SubdomainName
    )
    $stampPath = Get-T3SubdomainStampPath -AssetsDir $AssetsDir -SubdomainName $SubdomainName
    if (-not (Test-Path -LiteralPath $stampPath -PathType Leaf)) { return $null }
    try {
        return ([IO.File]::ReadAllText($stampPath, [Text.Encoding]::UTF8) | ConvertFrom-Json)
    } catch {
        return $null
    }
}

function Test-T3SubdomainCacheHit {
    param(
        [Parameter(Mandatory)][string]$AssetsDir,
        [Parameter(Mandatory)][hashtable]$Subdomain
    )
    $stamp = Read-T3SubdomainStamp -AssetsDir $AssetsDir -SubdomainName $Subdomain.Name
    if ($null -eq $stamp) { return $false }
    if (-not ($stamp.PSObject.Properties['hash']) -or ([string]$stamp.hash -cne [string]$Subdomain.Hash)) {
        return $false
    }
    if (-not [string]::IsNullOrWhiteSpace($Subdomain.MarkerRelPath)) {
        $markerFull = Join-Path $AssetsDir $Subdomain.MarkerRelPath
        if (-not (Test-Path -LiteralPath $markerFull)) { return $false }
    }
    if ($Subdomain.Contains('RequiredMarkerRelPaths') -and $null -ne $Subdomain.RequiredMarkerRelPaths) {
        foreach ($rel in @($Subdomain.RequiredMarkerRelPaths)) {
            if (-not [string]::IsNullOrWhiteSpace($rel)) {
                $extraFull = Join-Path $AssetsDir $rel
                if (-not (Test-Path -LiteralPath $extraFull)) { return $false }
            }
        }
    }
    if ($Subdomain.Name -ceq 'scene4' -and
        -not (Test-PalNativeImportClosure -NativeOutputRoot (Join-Path $AssetsDir 'Scene4'))) {
        return $false
    }
    return $true
}

function Write-T3SubdomainStamp {
    param(
        [Parameter(Mandatory)][string]$AssetsDir,
        [Parameter(Mandatory)][hashtable]$Subdomain,
        [hashtable]$Extra = $null
    )
    $stampsDir = Join-Path $AssetsDir '.stamps'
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
    $stampPath = Get-T3SubdomainStampPath -AssetsDir $AssetsDir -SubdomainName $Subdomain.Name
    $tmpPath = "$stampPath.tmp.$([guid]::NewGuid().ToString('N'))"
    [IO.File]::WriteAllText($tmpPath, ($payload | ConvertTo-Json -Depth 5) + "`n", [Text.UTF8Encoding]::new($false))
    [IO.File]::Move($tmpPath, $stampPath, $true)
}

function Get-T3CacheInfo {
    param(
        [Parameter(Mandatory)][string]$RepositoryRoot,
        [string]$Scope = 'default',
        [switch]$RequireRawData
    )
    $scopeInfo = Resolve-T3PrepareScope -Scope $Scope
    $cacheRoot = Get-T3CacheRoot
    $worktreeLink = [IO.Path]::GetFullPath((Join-Path $RepositoryRoot 'src/Pal.Game/Assets/T3Real'))
    $rawPresent = -not [string]::IsNullOrWhiteSpace($env:PAL_RAW_DATA_DIR) -and (Test-Path -LiteralPath $env:PAL_RAW_DATA_DIR -PathType Container)
    if ($RequireRawData) {
        $rawDir = Get-T3RawDataDirectory
        $rawHash = Get-T3RawDataHash -RawDataDir $rawDir
    } elseif ($rawPresent) {
        $rawDir = [IO.Path]::GetFullPath($env:PAL_RAW_DATA_DIR)
        $rawHash = Get-T3RawDataHash -RawDataDir $rawDir
    } else {
        return [ordered]@{
            Configured           = $false
            RawHash              = $null
            Scope                = $scopeInfo.Scope
            WorldScenes          = $scopeInfo.ScenesArg
            AudioBgmIds          = $scopeInfo.BgmIdsArg
            AudioSfxIds          = $scopeInfo.SfxIdsArg
            CutsceneRngIds       = $scopeInfo.CutsceneRngIds
            CutsceneFbpIds       = $scopeInfo.CutsceneFbpIds
            CutsceneMgoIds       = $scopeInfo.CutsceneMgoIds
            AudioManifestUri     = 'res://Assets/T3Real/Audio/PalAudioManifest.tres'
            CutsceneManifestUri  = 'res://Assets/T3Real/Cutscenes/PalCutsceneManifest.tres'
            CutsceneVideoDirUri  = 'res://Assets/T3Real/CutsceneVideos'
            FireEffectsDirUri    = 'res://Assets/T3Real/FireEffects'
            EffectSpriteDirUri   = 'res://Assets/T3Real/EffectSprite'
            UiSpriteDirUri       = 'res://Assets/T3Real/UiSprite'
            EnemySpritesDirUri   = 'res://Assets/T3Real/EnemySprites'
            FighterSpritesDirUri = 'res://Assets/T3Real/FighterSprites'
            ItemBitmapsDirUri    = 'res://Assets/T3Real/ItemBitmaps'
            CampaignDataUri      = 'res://Assets/T3Real/CampaignData/PalCampaignData.tres'
            PrepareVersion       = $scopeInfo.VersionTag
            PrepareRevision      = $script:T3PrepareRevision
            CacheKey             = $null
            CacheRoot            = $cacheRoot
            AssetsDir            = $null
            GoldensDir           = $null
            WorktreeLinkDir      = $worktreeLink
            AssetsHit            = $false
            GoldensHit           = $false
            GoldenManifest       = $null
        }
    }

    $assetsDir = Join-Path $cacheRoot "assets/$rawHash-$($scopeInfo.CacheDirSuffix)"
    $goldensDir = Join-Path $cacheRoot "goldens/$rawHash"
    $assetsManifest = Join-Path $assetsDir 'cache-manifest.json'
    $goldenManifest = Join-Path $goldensDir 'golden-manifest.json'
    return [ordered]@{
        Configured           = $true
        RawHash              = $rawHash
        Scope                = $scopeInfo.Scope
        WorldScenes          = $scopeInfo.ScenesArg
        AudioBgmIds          = $scopeInfo.BgmIdsArg
        AudioSfxIds          = $scopeInfo.SfxIdsArg
        CutsceneRngIds       = $scopeInfo.CutsceneRngIds
        CutsceneFbpIds       = $scopeInfo.CutsceneFbpIds
        CutsceneMgoIds       = $scopeInfo.CutsceneMgoIds
        AudioManifestUri     = 'res://Assets/T3Real/Audio/PalAudioManifest.tres'
        CutsceneManifestUri  = 'res://Assets/T3Real/Cutscenes/PalCutsceneManifest.tres'
        CutsceneVideoDirUri  = 'res://Assets/T3Real/CutsceneVideos'
        FireEffectsDirUri    = 'res://Assets/T3Real/FireEffects'
        EffectSpriteDirUri   = 'res://Assets/T3Real/EffectSprite'
        UiSpriteDirUri       = 'res://Assets/T3Real/UiSprite'
        EnemySpritesDirUri   = 'res://Assets/T3Real/EnemySprites'
        FighterSpritesDirUri = 'res://Assets/T3Real/FighterSprites'
        ItemBitmapsDirUri    = 'res://Assets/T3Real/ItemBitmaps'
        CampaignDataUri      = 'res://Assets/T3Real/CampaignData/PalCampaignData.tres'
        PrepareVersion       = $scopeInfo.VersionTag
        PrepareRevision      = $script:T3PrepareRevision
        CacheKey             = "raw:sha256-$rawHash + prepare:$($scopeInfo.VersionTag)"
        CacheRoot            = $cacheRoot
        AssetsDir            = [IO.Path]::GetFullPath($assetsDir)
        GoldensDir           = [IO.Path]::GetFullPath($goldensDir)
        WorktreeLinkDir      = $worktreeLink
        AssetsHit            = (Test-Path -LiteralPath $assetsManifest -PathType Leaf)
        GoldensHit           = (Test-Path -LiteralPath $goldenManifest -PathType Leaf)
        GoldenManifest       = [IO.Path]::GetFullPath($goldenManifest)
    }
}

function Remove-T3WorktreeLinkOrDir {
    param([Parameter(Mandatory)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { return }
    $attrs = [IO.File]::GetAttributes($Path)
    if ($attrs -band [IO.FileAttributes]::ReparsePoint) {
        [IO.Directory]::Delete($Path, $false)
    } else {
        Remove-Item -LiteralPath $Path -Recurse -Force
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

function Set-T3WorktreeLink {
    param(
        [Parameter(Mandatory)][string]$WorktreeLinkDir,
        [Parameter(Mandatory)][string]$CacheAssetsDir
    )
    $parent = Split-Path $WorktreeLinkDir -Parent
    [void][IO.Directory]::CreateDirectory($parent)
    if (Test-Path -LiteralPath $WorktreeLinkDir) {
        $item = Get-Item -LiteralPath $WorktreeLinkDir -Force
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -and $item.Target) {
            $targetFull = [IO.Path]::GetFullPath(([string]@($item.Target)[0]))
            $cmp = if ($IsWindows) { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
            if ($targetFull.Equals($CacheAssetsDir, $cmp)) {
                return 'linked'
            }
        }
        Remove-T3WorktreeLinkOrDir -Path $WorktreeLinkDir
    }
    try {
        if ($IsWindows) {
            [void](New-Item -ItemType Junction -Path $WorktreeLinkDir -Target $CacheAssetsDir -Force)
        } else {
            [void](New-Item -ItemType SymbolicLink -Path $WorktreeLinkDir -Target $CacheAssetsDir -Force)
        }
        return 'linked'
    } catch {
        Copy-DirectoryRecursive -SourceDir $CacheAssetsDir -DestinationDir $WorktreeLinkDir
        return 'copied'
    }
}

function Write-T3Scene4Profiles {
    param(
        [Parameter(Mandatory)][string]$T3RootDir,
        [Parameter(Mandatory)][string]$BundleSha,
        [Parameter(Mandatory)][string]$DataSha
    )
    $utf8 = [Text.UTF8Encoding]::new($false)

    $explorationTres = @"
[gd_resource type="Resource" script_class="PalExplorationProfile" format=3]

[ext_resource type="Script" path="res://Scripts/Resources/PalExplorationStart.cs" id="1"]
[ext_resource type="Script" path="res://Scripts/Resources/PalWalkFramesSource.cs" id="2"]
[ext_resource type="Script" path="res://Scripts/Resources/PalExplorationLeader.cs" id="3"]
[ext_resource type="Script" path="res://Scripts/Resources/PalExplorationProfile.cs" id="4"]

[sub_resource type="Resource" id="s0"]
script = ExtResource("1")
X = 1232
Y = 1336
Direction = 0
Layer = 0
StepPhase = 0

[sub_resource type="Resource" id="s1"]
script = ExtResource("2")
Archive = "data.mkf"
Sha256 = "$DataSha"
Chunk = 3
ByteOffset = 768
RoleId = 0
Field = "rgwWalkFrames"

[sub_resource type="Resource" id="s2"]
script = ExtResource("3")
RoleId = 0
WalkFramesWord = 3
WalkFramesSource = SubResource("s1")

[resource]
script = ExtResource("4")
FormatVersion = 1
SceneId = 4
BundleSha256 = "$BundleSha"
Start = SubResource("s0")
Leader = SubResource("s2")
"@
    $explorationPath = Join-Path $T3RootDir 'Scene4/Exploration.tres'
    [IO.File]::WriteAllText($explorationPath, $explorationTres.Replace("`r`n", "`n"), $utf8)

    $eventsIndexPath = Join-Path $T3RootDir 'Events/index.json'
    $eventsIndex = [IO.File]::ReadAllText($eventsIndexPath, $utf8) | ConvertFrom-Json
    $hashEntries = [Collections.Generic.List[string]]::new()
    $uriPaths = [Collections.Generic.List[object]]::new()
    foreach ($fid in @($eventsIndex.files)) {
        $uriPaths.Add(@{ Uri = "res://Assets/T3Real/Events/$fid.json"; Full = (Join-Path $T3RootDir "Events/$fid.json") })
    }
    $uriPaths.Add(@{ Uri = 'res://Assets/T3Real/Events/index.json'; Full = $eventsIndexPath })
    $uriPaths.Add(@{ Uri = 'res://Assets/T3Real/Scene4/Exploration.tres'; Full = $explorationPath })
    foreach ($dlgFile in @('Font.tres', 'Language.zh-Hans.tres', 'Language.en.tres', 'Portrait-059.tres', 'Prompt-00.tres', 'Prompt-01.tres', 'Prompt-02.tres')) {
        $uriPaths.Add(@{ Uri = "res://Assets/T3Real/Dialogue/Dialogue/$dlgFile"; Full = (Join-Path $T3RootDir "Dialogue/Dialogue/$dlgFile") })
    }
    foreach ($item in $uriPaths) {
        $h = Get-FileSha256Lower -Path $item.Full
        $hashEntries.Add("`"$($item.Uri)`": `"$h`"")
    }
    $dictText = '{' + ($hashEntries -join ', ') + '}'
    $npcTres = @"
[gd_resource type="Resource" script_class="PalNpcInteractionProfile" format=3]

[ext_resource type="Script" path="res://Scripts/Resources/PalNpcInteractionProfile.cs" id="1"]

[resource]
script = ExtResource("1")
FormatVersion = 1
StaticResources = "res://Assets/T3Real/Scene4"
StaticProfile = "res://Assets/T3Real/Scene4/Exploration.tres"
BundleSha256 = "$BundleSha"
EventsIndex = "res://Assets/T3Real/Events/index.json"
DialogueDirectory = "res://Assets/T3Real/Dialogue/Dialogue"
ResourceSha256 = $dictText
"@
    $npcPath = Join-Path $T3RootDir 'Scene4/NpcInteraction.tres'
    [IO.File]::WriteAllText($npcPath, $npcTres.Replace("`r`n", "`n"), $utf8)
}

function Invoke-PrepareT3StoryPackage {
    param(
        [Parameter(Mandatory)][string]$RepositoryRoot,
        [Parameter(Mandatory)][string]$SampleName,
        [Parameter(Mandatory)][string]$TargetSubdir,
        [Parameter(Mandatory)][string]$StaticResourcesUri,
        [string]$StaticProfileUri,
        [Parameter(Mandatory)][string]$T3RootDir,
        [Parameter(Mandatory)][string]$TempRoot,
        [Parameter(Mandatory)][string]$GodotExe
    )
    $utf8 = [Text.UTF8Encoding]::new($false)
    $sampleDir = Join-Path $RepositoryRoot "samples/authored-battle/$SampleName"
    $numbersIn = Join-Path $sampleDir 'Numbers'
    $numbersOut = Join-Path $T3RootDir "$TargetSubdir/Numbers"
    & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-BattleData.ps1') `
        -InputPath $numbersIn -OutputPath $numbersOut -GodotPath $GodotExe | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Prepare-BattleData failed for T3 $SampleName (exit $LASTEXITCODE)." }

    $storyIn = Join-Path $TempRoot "story-$SampleName"
    [void][IO.Directory]::CreateDirectory((Join-Path $storyIn 'events'))
    Copy-DirectoryRecursive -SourceDir (Join-Path $sampleDir 'Story/events') -DestinationDir (Join-Path $storyIn 'events')
    $metaPath = Join-Path $sampleDir 'Story/story-package.json'
    $meta = [IO.File]::ReadAllText($metaPath, $utf8) | ConvertFrom-Json
    $meta.staticResources = $StaticResourcesUri
    if ($StaticProfileUri) { $meta.staticProfile = $StaticProfileUri }
    $meta.battleContentUri = "res://Assets/T3Real/$TargetSubdir/Numbers/BattleContent.tres"
    [IO.File]::WriteAllText((Join-Path $storyIn 'story-package.json'), ($meta | ConvertTo-Json -Depth 12), $utf8)

    $storyOut = Join-Path $T3RootDir "$TargetSubdir/Story"
    & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-StoryPackage.ps1') `
        -InputPath $storyIn -OutputPath $storyOut -GodotPath $GodotExe | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Prepare-StoryPackage failed for T3 $SampleName (exit $LASTEXITCODE)." }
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

function Initialize-T3Assets {
    param(
        [Parameter(Mandatory)][string]$RepositoryRoot,
        [string]$GodotPath = '',
        [string]$Scope = 'default',
        [scriptblock]$BeforeResourceLoad = $null
    )
    $scopeInfo = Resolve-T3PrepareScope -Scope $Scope
    $rawDir = Get-T3RawDataDirectory
    $rawFileHashes = Get-T3RawArchiveMap -RawDataDir $rawDir
    $subdomainPlan = Get-T3SubdomainPlan -ScopeInfo $scopeInfo -RawFileHashes $rawFileHashes

    function Resolve-T3CacheHitState {
        $currentInfo = Get-T3CacheInfo -RepositoryRoot $RepositoryRoot -Scope $scopeInfo.Scope -RequireRawData
        $dirty = [Collections.Generic.List[hashtable]]::new()
        foreach ($sub in $subdomainPlan) {
            if (-not (Test-T3SubdomainCacheHit -AssetsDir $currentInfo.AssetsDir -Subdomain $sub)) {
                $dirty.Add($sub)
            }
        }
        if (@($dirty | Where-Object Name -CEQ 'scene4').Count -ne 0 -and
            @($dirty | Where-Object Name -CEQ 'scene4-profiles').Count -eq 0) {
            foreach ($sub in $subdomainPlan | Where-Object Name -CEQ 'scene4-profiles') { $dirty.Add($sub) }
        }
        if ($currentInfo.AssetsHit -and $dirty.Count -eq 0) {
            $currentInfo['LinkMode'] = Set-T3WorktreeLink -WorktreeLinkDir $currentInfo.WorktreeLinkDir -CacheAssetsDir $currentInfo.AssetsDir
            $currentInfo['PreparedNow'] = $false
            $currentInfo['RebuiltSubdomains'] = @()
            return @{ IsHit = $true; Info = $currentInfo; DirtySubdomains = $dirty }
        }
        return @{ IsHit = $false; Info = $currentInfo; DirtySubdomains = $dirty }
    }

    # The front door supplies its mandatory lint after existing read-only validation,
    # before either a cache link or the first Godot/version/resource operation.
    if ($null -ne $BeforeResourceLoad) { & $BeforeResourceLoad | Out-Host }

    $initialState = Resolve-T3CacheHitState
    [void][IO.Directory]::CreateDirectory($initialState.Info.GoldensDir)
    if ($initialState.IsHit) {
        return $initialState.Info
    }

    return (Invoke-WithPalSharedCacheWriteLock -OwnerLabel 't3-assets-prepare' -ScriptBlock {
    $lockedState = Resolve-T3CacheHitState
    if ($lockedState.IsHit) {
        return $lockedState.Info
    }
    $info = $lockedState.Info
    $dirtySubdomains = $lockedState.DirtySubdomains

    [void][IO.Directory]::CreateDirectory($info.AssetsDir)
    $dirtyNames = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($d in $dirtySubdomains) { [void]$dirtyNames.Add($d.Name) }
    $subByName = @{}
    foreach ($sub in $subdomainPlan) { $subByName[$sub.Name] = $sub }

    $godot = Resolve-ReadyGodotBinary -ExplicitPath $GodotPath
    $extractProj = Join-Path $RepositoryRoot 'tools/Pal.Extract/Pal.Extract.csproj'
    $gameProj = Join-Path $RepositoryRoot 'src/Pal.Game/Pal.Game.csproj'

    Write-Host "==> Building Pal.Extract once for T3 real-asset preparation ($($info.PrepareVersion); dirty=$($dirtyNames.Count)/$($subdomainPlan.Count))"
    & dotnet build $extractProj --configuration Release --nologo --verbosity quiet | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Failed to build Pal.Extract (exit $LASTEXITCODE)." }
    $extractDll = Resolve-PalExtractDll -RepositoryRoot $RepositoryRoot

    Write-Host "==> Building Pal.Game once for T3 native resource preparation ($($info.PrepareVersion))"
    & dotnet build $gameProj --disable-build-servers --nologo --verbosity quiet | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Failed to build Pal.Game (exit $LASTEXITCODE)." }

    $tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('pal-t3-prepare-' + [guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($tempRoot)
    $t3BuildDir = $info.WorktreeLinkDir
    $prevSkipBuild = $env:PAL_PREPARE_SKIP_BUILD
    $rebuilt = [Collections.Generic.List[string]]::new()
    try {
        $env:PAL_PREPARE_SKIP_BUILD = '1'
        # Keep Godot EditorFileSystem from re-scanning 100k+ pre-built native .tres/.res files in T3Real
        # on every GdUnit4 --import invocation; runtime ResourceLoader.Load / FileAccess ignores .gdignore.
        $gdignorePath = Join-Path $info.AssetsDir '.gdignore'
        if (-not (Test-Path -LiteralPath $gdignorePath)) {
            [IO.File]::WriteAllText($gdignorePath, '', [Text.UTF8Encoding]::new($false))
        }

        Remove-T3WorktreeLinkOrDir -Path $t3BuildDir
        [void][IO.Directory]::CreateDirectory($t3BuildDir)

        $refSdlpal = Join-Path $RepositoryRoot 'reference/sdlpal'

        function Ensure-ExtractedEvents {
            if ($null -eq $script:cachedExtEvents) {
                $script:cachedExtEvents = Join-Path $tempRoot 'extract-events'
                Write-Host '==> Exporting real SSS.MKF events from PAL_RAW_DATA_DIR'
                Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('export-events', '--input', $rawDir, '--output', $script:cachedExtEvents)
            }
            return $script:cachedExtEvents
        }
        $script:cachedExtEvents = $null

        function Ensure-ExtractedF {
            if ($null -eq $script:cachedExtF) {
                $script:cachedExtF = Join-Path $tempRoot 'extract-f'
                Write-Host '==> Exporting real F.MKF fighter & summon sprites from PAL_RAW_DATA_DIR'
                Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('export-battle-images', '--input', $rawDir, '--archive', 'f', '--output', $script:cachedExtF)
            }
            return $script:cachedExtF
        }
        $script:cachedExtF = $null

        # 1. Legacy Scene4 (included in default & full scopes)
        if ($dirtyNames.Contains('scene4')) {
            $extScene4 = Join-Path $tempRoot 'extract-scene4'
            Write-Host '==> [scene4] Extracting real Scene 4 / Map 10 from PAL_RAW_DATA_DIR'
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('extract-scene', '--input', $rawDir, '--output', $extScene4, '--scene', '4', '--palette', '0', '--lighting', 'day')
            $scene4Out = Join-Path $t3BuildDir 'Scene4'
            Write-Host '==> [scene4] Preparing native Godot Scene 4 assets'
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-GameScene.ps1') `
                -InputPath $extScene4 -OutputPath $scene4Out -GodotPath $godot | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-GameScene failed for T3 Scene4 (exit $LASTEXITCODE)." }

            $manifestPath = Join-Path $extScene4 'manifest.json'
            $manifest = [IO.File]::ReadAllText($manifestPath, [Text.Encoding]::UTF8) | ConvertFrom-Json
            $dataSource = @($manifest.sources | Where-Object { $_.name -ieq 'data.mkf' }) | Select-Object -First 1
            if (-not $dataSource) { throw 'Scene4 extract manifest is missing data.mkf source entry.' }

            Publish-T3SubdomainDirectory -SourceDir $scene4Out -TargetDir (Join-Path $info.AssetsDir 'Scene4')
            Write-T3SubdomainStamp -AssetsDir $info.AssetsDir -Subdomain $subByName['scene4'] -Extra @{
                bundleSha256 = [string]$manifest.bundleSha256
                dataSha256   = [string]$dataSource.sha256
            }
            $rebuilt.Add('scene4')
        }

        # 2. Legacy Events JSON (included in default & full scopes)
        if ($dirtyNames.Contains('events')) {
            $evDir = Ensure-ExtractedEvents
            Publish-T3SubdomainDirectory -SourceDir $evDir -TargetDir (Join-Path $info.AssetsDir 'Events')
            $script:cachedExtEvents = Join-Path $info.AssetsDir 'Events'
            Write-T3SubdomainStamp -AssetsDir $info.AssetsDir -Subdomain $subByName['events']
            $rebuilt.Add('events')
        }

        # 3. Dialogue (all scopes; includes full RGM.MKF portraits)
        if ($dirtyNames.Contains('dialogue')) {
            $extDialogue = Join-Path $tempRoot 'extract-dialogue'
            Write-Host '==> [dialogue] Extracting real bilingual dialogue & full RGM.MKF portraits'
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('extract-dialogue', '--input', $rawDir, '--reference', $refSdlpal, '--output', $extDialogue)
            $dlgOut = Join-Path $t3BuildDir 'Dialogue'
            Write-Host '==> [dialogue] Preparing native Godot bilingual dialogue assets'
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-DialoguePackage.ps1') `
                -InputPath $extDialogue -OutputPath $dlgOut -GodotPath $godot | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-DialoguePackage failed for T3 Dialogue (exit $LASTEXITCODE)." }
            Publish-T3SubdomainDirectory -SourceDir $dlgOut -TargetDir (Join-Path $info.AssetsDir 'Dialogue')
            Write-T3SubdomainStamp -AssetsDir $info.AssetsDir -Subdomain $subByName['dialogue']
            $rebuilt.Add('dialogue')
        }

        # 4. Legacy Scene4 Profiles (included in default & full scopes; depends on Scene4, Events, Dialogue)
        if ($dirtyNames.Contains('scene4-profiles')) {
            $scene4Stamp = Read-T3SubdomainStamp -AssetsDir $info.AssetsDir -SubdomainName 'scene4'
            if ($null -eq $scene4Stamp -or -not $scene4Stamp.bundleSha256 -or -not $scene4Stamp.dataSha256) {
                throw 'Scene4 stamp metadata is missing bundleSha256/dataSha256.'
            }
            Write-Host '==> [scene4-profiles] Writing Scene4 Exploration.tres and NpcInteraction.tres'
            Write-T3Scene4Profiles -T3RootDir $info.AssetsDir -BundleSha ([string]$scene4Stamp.bundleSha256) -DataSha ([string]$scene4Stamp.dataSha256)
            Write-T3SubdomainStamp -AssetsDir $info.AssetsDir -Subdomain $subByName['scene4-profiles']
            $rebuilt.Add('scene4-profiles')
        }

        # 5. World (default: scenes 1..6; full: --scenes all)
        if ($dirtyNames.Contains('world')) {
            $extWorld = Join-Path $tempRoot 'extract-world'
            $evDir = if ($script:cachedExtEvents) { $script:cachedExtEvents } else { Ensure-ExtractedEvents }
            Write-Host "==> [world] Extracting real multi-scene world bundle (scenes=$($scopeInfo.ScenesArg))"
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('extract-world', '--input', $rawDir, '--output', $extWorld, '--scenes', $scopeInfo.ScenesArg, '--palette', '0', '--lighting', 'day', '--no-preview')
            $worldOut = Join-Path $t3BuildDir 'World'
            $worldTimeout = if ($scopeInfo.Scope -eq 'full') { '3600' } else { '300' }
            Write-Host "==> [world] Preparing native Godot multi-scene world assets ($($info.PrepareVersion), timeout=${worldTimeout}s)"
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-World.ps1') `
                -InputPath $extWorld -OutputPath $worldOut -EventsPath $evDir -GodotPath $godot -TimeoutSeconds $worldTimeout | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-World failed for T3 World (exit $LASTEXITCODE)." }
            Publish-T3SubdomainDirectory -SourceDir $worldOut -TargetDir (Join-Path $info.AssetsDir 'World')
            Write-T3SubdomainStamp -AssetsDir $info.AssetsDir -Subdomain $subByName['world']
            $rebuilt.Add('world')
        }

        # 6. Audio (default: subset; full: all/all)
        if ($dirtyNames.Contains('audio')) {
            $extAudio = Join-Path $tempRoot 'extract-audio'
            Write-Host "==> [audio] Exporting real audio bundle (bgm=$($scopeInfo.BgmIdsArg), sfx=$($scopeInfo.SfxIdsArg))"
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('export-audio', '--input', $rawDir, '--output', $extAudio, '--bgm-ids', $scopeInfo.BgmIdsArg, '--sfx-ids', $scopeInfo.SfxIdsArg)
            $audioOut = Join-Path $t3BuildDir 'Audio'
            $audioTimeout = if ($scopeInfo.Scope -eq 'full') { '600' } else { '180' }
            Write-Host "==> [audio] Preparing native Godot audio assets ($($info.PrepareVersion))"
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-Audio.ps1') `
                -InputPath $extAudio -OutputPath $audioOut -GodotPath $godot -TimeoutSeconds $audioTimeout | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-Audio failed for T3 Audio (exit $LASTEXITCODE)." }
            Publish-T3SubdomainDirectory -SourceDir $audioOut -TargetDir (Join-Path $info.AssetsDir 'Audio')
            Write-T3SubdomainStamp -AssetsDir $info.AssetsDir -Subdomain $subByName['audio']
            $rebuilt.Add('audio')
        }

        # 7. Cutscenes (default: subset; full: rng=all, fbp=all, mgo=default)
        if ($dirtyNames.Contains('cutscenes')) {
            $extCutscenes = Join-Path $tempRoot 'extract-cutscenes'
            Write-Host "==> [cutscenes] Exporting real cutscene bundle (rng=$($scopeInfo.CutsceneRngIds), fbp=$($scopeInfo.CutsceneFbpIds), mgo=$($scopeInfo.CutsceneMgoIds))"
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('export-cutscenes', '--input', $rawDir, '--output', $extCutscenes, '--rng-ids', $scopeInfo.CutsceneRngIds, '--fbp-ids', $scopeInfo.CutsceneFbpIds, '--mgo-ids', $scopeInfo.CutsceneMgoIds)
            $cutscenesOut = Join-Path $t3BuildDir 'Cutscenes'
            $cutsceneTimeout = if ($scopeInfo.Scope -eq 'full') { '600' } else { '180' }
            Write-Host "==> [cutscenes] Preparing native Godot cutscene assets ($($info.PrepareVersion))"
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-Cutscenes.ps1') `
                -InputPath $extCutscenes -OutputPath $cutscenesOut -GodotPath $godot -TimeoutSeconds $cutsceneTimeout | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-Cutscenes failed for T3 Cutscenes (exit $LASTEXITCODE)." }
            Publish-T3SubdomainDirectory -SourceDir $cutscenesOut -TargetDir (Join-Path $info.AssetsDir 'Cutscenes')
            Write-T3SubdomainStamp -AssetsDir $info.AssetsDir -Subdomain $subByName['cutscenes']
            $rebuilt.Add('cutscenes')
        }

        # 8. Optional Cutscene Videos (full scope only)
        if ($dirtyNames.Contains('cutscene-videos')) {
            $videoOut = Join-Path $t3BuildDir 'CutsceneVideos'
            Write-Host "==> [cutscene-videos] Optional AVI->OGV transcode ($($info.PrepareVersion); silent skip if ffmpeg/AVI absent)"
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-CutsceneVideos.ps1') `
                -AviInputPath $rawDir -OutputPath $videoOut -TimeoutSeconds 180 | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-CutsceneVideos failed for T3 CutsceneVideos (exit $LASTEXITCODE)." }
            if (Test-Path -LiteralPath $videoOut -PathType Container) {
                Publish-T3SubdomainDirectory -SourceDir $videoOut -TargetDir (Join-Path $info.AssetsDir 'CutsceneVideos')
            } else {
                [void][IO.Directory]::CreateDirectory((Join-Path $info.AssetsDir 'CutsceneVideos'))
            }
            Write-T3SubdomainStamp -AssetsDir $info.AssetsDir -Subdomain $subByName['cutscene-videos']
            $rebuilt.Add('cutscene-videos')
        }

        # 9. FireEffects (FIRE.MKF)
        if ($dirtyNames.Contains('fire-effects')) {
            $extFire = Join-Path $tempRoot 'extract-fire'
            Write-Host '==> [fire-effects] Exporting and preparing FIRE.MKF spell VFX'
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('export-battle-images', '--input', $rawDir, '--archive', 'fire', '--output', $extFire)
            $fireOut = Join-Path $t3BuildDir 'FireEffects'
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-FireEffects.ps1') `
                -InputPath $extFire -OutputPath $fireOut -Mode fire -GodotPath $godot -TimeoutSeconds 300 | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-FireEffects (-Mode fire) failed for T3 FireEffects (exit $LASTEXITCODE)." }
            Publish-T3SubdomainDirectory -SourceDir $fireOut -TargetDir (Join-Path $info.AssetsDir 'FireEffects')
            Write-T3SubdomainStamp -AssetsDir $info.AssetsDir -Subdomain $subByName['fire-effects']
            $rebuilt.Add('fire-effects')
        }

        # 10. EffectSprite (DATA.MKF chunk 10)
        if ($dirtyNames.Contains('effect-sprite')) {
            $extEffect = Join-Path $tempRoot 'extract-effect'
            Write-Host '==> [effect-sprite] Exporting and preparing DATA.MKF chunk 10 lpEffectSprite'
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('export-battle-images', '--input', $rawDir, '--archive', 'effect', '--output', $extEffect)
            $effectOut = Join-Path $t3BuildDir 'EffectSprite'
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-FireEffects.ps1') `
                -InputPath $extEffect -OutputPath $effectOut -Mode effect -GodotPath $godot -TimeoutSeconds 120 | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-FireEffects (-Mode effect) failed for T3 EffectSprite (exit $LASTEXITCODE)." }
            Publish-T3SubdomainDirectory -SourceDir $effectOut -TargetDir (Join-Path $info.AssetsDir 'EffectSprite')
            Write-T3SubdomainStamp -AssetsDir $info.AssetsDir -Subdomain $subByName['effect-sprite']
            $rebuilt.Add('effect-sprite')
        }

        # 10b. UiSprite (DATA.MKF chunk 9 gpSpriteUI)
        if ($dirtyNames.Contains('ui-sprite')) {
            $extUi = Join-Path $tempRoot 'extract-ui'
            Write-Host '==> [ui-sprite] Exporting and preparing DATA.MKF chunk 9 gpSpriteUI'
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('export-battle-images', '--input', $rawDir, '--archive', 'ui', '--output', $extUi)
            $uiOut = Join-Path $t3BuildDir 'UiSprite'
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-FireEffects.ps1') `
                -InputPath $extUi -OutputPath $uiOut -Mode ui -GodotPath $godot -TimeoutSeconds 120 | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-FireEffects (-Mode ui) failed for T3 UiSprite (exit $LASTEXITCODE)." }
            Publish-T3SubdomainDirectory -SourceDir $uiOut -TargetDir (Join-Path $info.AssetsDir 'UiSprite')
            Write-T3SubdomainStamp -AssetsDir $info.AssetsDir -Subdomain $subByName['ui-sprite']
            $rebuilt.Add('ui-sprite')
        }

        # 11. Unified FighterSprites (F.MKF 0..18: player battle sprites 0..9 + summon god sprites >= 10)
        if ($dirtyNames.Contains('fighter-sprites')) {
            $fDir = Ensure-ExtractedF
            $fighterOut = Join-Path $t3BuildDir 'FighterSprites'
            Write-Host '==> [fighter-sprites] Preparing F.MKF full fighter & summon sprites (0..9 + >=10)'
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-FireEffects.ps1') `
                -InputPath $fDir -OutputPath $fighterOut -Mode f -GodotPath $godot -TimeoutSeconds 300 | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-FireEffects (-Mode f) failed for T3 FighterSprites (exit $LASTEXITCODE)." }
            Publish-T3SubdomainDirectory -SourceDir $fighterOut -TargetDir (Join-Path $info.AssetsDir 'FighterSprites')
            Write-T3SubdomainStamp -AssetsDir $info.AssetsDir -Subdomain $subByName['fighter-sprites']
            $rebuilt.Add('fighter-sprites')
        }

        # 12. Full Campaign Domains: EnemySprites (ABC.MKF), ItemBitmaps (BALL.MKF), CampaignData
        if ($dirtyNames.Contains('enemy-sprites')) {
            $extAbc = Join-Path $tempRoot 'extract-abc'
            Write-Host '==> [enemy-sprites] Exporting and preparing ABC.MKF enemy battle sprites'
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('export-battle-images', '--input', $rawDir, '--archive', 'abc', '--output', $extAbc)
            $abcOut = Join-Path $t3BuildDir 'EnemySprites'
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-FireEffects.ps1') `
                -InputPath $extAbc -OutputPath $abcOut -Mode abc -GodotPath $godot -TimeoutSeconds 600 | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-FireEffects (-Mode abc) failed for T3 EnemySprites (exit $LASTEXITCODE)." }
            Publish-T3SubdomainDirectory -SourceDir $abcOut -TargetDir (Join-Path $info.AssetsDir 'EnemySprites')
            Write-T3SubdomainStamp -AssetsDir $info.AssetsDir -Subdomain $subByName['enemy-sprites']
            $rebuilt.Add('enemy-sprites')
        }

        if ($dirtyNames.Contains('item-bitmaps')) {
            $extBall = Join-Path $tempRoot 'extract-ball'
            Write-Host '==> [item-bitmaps] Exporting and preparing BALL.MKF item bitmaps'
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('export-battle-images', '--input', $rawDir, '--archive', 'ball', '--output', $extBall)
            $ballOut = Join-Path $t3BuildDir 'ItemBitmaps'
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-ItemBitmaps.ps1') `
                -InputPath $extBall -OutputPath $ballOut -GodotPath $godot -TimeoutSeconds 600 | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-ItemBitmaps failed for T3 ItemBitmaps (exit $LASTEXITCODE)." }
            Publish-T3SubdomainDirectory -SourceDir $ballOut -TargetDir (Join-Path $info.AssetsDir 'ItemBitmaps')
            Write-T3SubdomainStamp -AssetsDir $info.AssetsDir -Subdomain $subByName['item-bitmaps']
            $rebuilt.Add('item-bitmaps')
        }

        if ($dirtyNames.Contains('campaign-data')) {
            $extCampaign = Join-Path $tempRoot 'extract-campaign-data'
            Write-Host '==> [campaign-data] Exporting and preparing PalCampaignData.tres'
            Invoke-PalExtractBuilt -ExtractDll $extractDll -ExtractProj $extractProj -ExtractArgs @('export-campaign-data', '--input', $rawDir, '--output', $extCampaign)
            $campaignOut = Join-Path $t3BuildDir 'CampaignData'
            & pwsh -NoProfile -NonInteractive -File (Join-Path $RepositoryRoot 'scripts/Prepare-CampaignData.ps1') `
                -InputPath $extCampaign -OutputPath $campaignOut -GodotPath $godot -TimeoutSeconds 180 | Out-Host
            if ($LASTEXITCODE -ne 0) { throw "Prepare-CampaignData failed for T3 CampaignData (exit $LASTEXITCODE)." }
            Publish-T3SubdomainDirectory -SourceDir $campaignOut -TargetDir (Join-Path $info.AssetsDir 'CampaignData')
            Write-T3SubdomainStamp -AssetsDir $info.AssetsDir -Subdomain $subByName['campaign-data']
            $rebuilt.Add('campaign-data')
        }

        # 13. Legacy Authored Story Packages (included in default & full scopes)
        if ($dirtyNames.Contains('story-packages')) {
            $authoredStaticDst = Join-Path $t3BuildDir 'AuthoredStatic/Scenes'
            [void][IO.Directory]::CreateDirectory($authoredStaticDst)
            [IO.File]::Copy(
                (Join-Path $RepositoryRoot 'src/Pal.Game/Samples/AuthoredBattle/Static/Scenes/Scene.tscn'),
                (Join-Path $authoredStaticDst 'Scene.tscn'),
                $true
            )
            $dynamicStaticSrc = Join-Path $RepositoryRoot 'samples/authored-battle/Dynamic/Static'
            Copy-DirectoryRecursive -SourceDir $dynamicStaticSrc -DestinationDir (Join-Path $t3BuildDir 'DynamicStatic')

            Write-Host '==> [story-packages] Preparing T3 story packages (BattleStory, LostReloadStory, DynamicStory)'
            Invoke-PrepareT3StoryPackage -RepositoryRoot $RepositoryRoot -SampleName 'PartyWin' -TargetSubdir 'BattleStory' `
                -StaticResourcesUri 'res://Assets/T3Real/AuthoredStatic' -StaticProfileUri 'res://Samples/AuthoredBattle/Static/Exploration.tres' `
                -T3RootDir $t3BuildDir -TempRoot $tempRoot -GodotExe $godot
            Invoke-PrepareT3StoryPackage -RepositoryRoot $RepositoryRoot -SampleName 'LostReload' -TargetSubdir 'LostReloadStory' `
                -StaticResourcesUri 'res://Assets/T3Real/AuthoredStatic' -StaticProfileUri 'res://Samples/AuthoredBattle/Static/Exploration.tres' `
                -T3RootDir $t3BuildDir -TempRoot $tempRoot -GodotExe $godot
            Invoke-PrepareT3StoryPackage -RepositoryRoot $RepositoryRoot -SampleName 'Dynamic' -TargetSubdir 'DynamicStory' `
                -StaticResourcesUri 'res://Assets/T3Real/DynamicStatic' -StaticProfileUri 'res://Assets/T3Real/DynamicStatic/Exploration.tres' `
                -T3RootDir $t3BuildDir -TempRoot $tempRoot -GodotExe $godot

            foreach ($legacyDir in @('AuthoredStatic', 'DynamicStatic', 'BattleStory', 'LostReloadStory', 'DynamicStory')) {
                Publish-T3SubdomainDirectory -SourceDir (Join-Path $t3BuildDir $legacyDir) -TargetDir (Join-Path $info.AssetsDir $legacyDir)
            }
            Write-T3SubdomainStamp -AssetsDir $info.AssetsDir -Subdomain $subByName['story-packages']
            $rebuilt.Add('story-packages')
        }

        # Atomically finalize cache-manifest.json directly in AssetsDir (zero full-tree double-copy)
        $subdomainHashes = [ordered]@{}
        foreach ($sub in $subdomainPlan) {
            $subdomainHashes[$sub.Name] = $sub.Hash
        }
        $cacheManifest = [ordered]@{
            formatVersion    = 4
            prepareRevision  = $script:T3PrepareRevision
            rawHash          = $info.RawHash
            scope            = $scopeInfo.Scope
            worldScenes      = $scopeInfo.ScenesArg
            audioBgmIds      = $scopeInfo.BgmIdsArg
            audioSfxIds      = $scopeInfo.SfxIdsArg
            cutsceneRngIds   = $scopeInfo.CutsceneRngIds
            cutsceneFbpIds   = $scopeInfo.CutsceneFbpIds
            cutsceneMgoIds   = $scopeInfo.CutsceneMgoIds
            cutsceneManifest = $info.CutsceneManifestUri
            fireEffectsDir   = $info.FireEffectsDirUri
            effectSpriteDir   = $info.EffectSpriteDirUri
            uiSpriteDir       = $info.UiSpriteDirUri
            enemySpritesDir   = $info.EnemySpritesDirUri
            fighterSpritesDir = $info.FighterSpritesDirUri
            itemBitmapsDir   = $info.ItemBitmapsDirUri
            campaignDataUri  = $info.CampaignDataUri
            subdomains       = $subdomainHashes
            prepareVersion   = $info.PrepareVersion
            cacheKey         = $info.CacheKey
            createdAtUtc     = [DateTime]::UtcNow.ToString('O')
        }
        $manifestPath = Join-Path $info.AssetsDir 'cache-manifest.json'
        $manifestTmp = "$manifestPath.tmp.$([guid]::NewGuid().ToString('N'))"
        [IO.File]::WriteAllText(
            $manifestTmp,
            ($cacheManifest | ConvertTo-Json -Depth 6) + "`n",
            [Text.UTF8Encoding]::new($false)
        )
        [IO.File]::Move($manifestTmp, $manifestPath, $true)

        # Keep Godot EditorFileSystem from re-scanning 100k+ pre-built native .tres/.res files in T3Real
        # on every GdUnit4 --import invocation; runtime ResourceLoader.Load / FileAccess ignores .gdignore.
        $gdignorePath = Join-Path $info.AssetsDir '.gdignore'
        if (-not (Test-Path -LiteralPath $gdignorePath)) {
            [IO.File]::WriteAllText($gdignorePath, '', [Text.UTF8Encoding]::new($false))
        }

        Remove-T3WorktreeLinkOrDir -Path $t3BuildDir
        $linkMode = Set-T3WorktreeLink -WorktreeLinkDir $info.WorktreeLinkDir -CacheAssetsDir $info.AssetsDir
        $info['AssetsHit'] = $true
        $info['LinkMode'] = $linkMode
        $info['PreparedNow'] = ($rebuilt.Count -gt 0)
        $info['RebuiltSubdomains'] = @($rebuilt)
        return $info
    } finally {
        if ($null -eq $prevSkipBuild) { Remove-Item Env:PAL_PREPARE_SKIP_BUILD -ErrorAction SilentlyContinue }
        else { $env:PAL_PREPARE_SKIP_BUILD = $prevSkipBuild }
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

            # Minimum header + fileCount: v2 = 96 + 4 = 100 bytes; v3/v4 = 104 + 4 = 108 bytes.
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
                # Need pathLen + offset(8) + size(8) + md5(16) + flags(4) = pathLen + 36 bytes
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
                    $hasVer = $false
                    $fmtVer = $null
                    if ($manifestText -match '(?m)^\s*FormatVersion\s*=\s*(-?\d+)\s*$') {
                        $hasVer = $true
                        $fmtVer = [int]$Matches[1]
                    }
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
                        HasFormatVersion = $hasVer
                        FormatVersion    = $fmtVer
                        PackKind         = $packKind
                        PrepareSignature = $prepSig
                    }
                }
            }

            return [ordered]@{
                Found            = $false
                HasFormatVersion = $false
                FormatVersion    = $null
                PackKind         = ''
                PrepareSignature = ''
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
    $noFallback = if ($IsExplicit) { ' Explicit override is fail-closed and will not fall back to shared asset cache or loose files.' } else { '' }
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
            ExpectedKind = $null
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
        if (-not $manifest.HasFormatVersion -or [int]$manifest.FormatVersion -ne $script:ExternalPackFormatVersion) {
            $gotVer = if ($manifest.HasFormatVersion) { [string]$manifest.FormatVersion } else { '<missing>' }
            throw "External asset pack '$($packFile.Name)' has unsupported manifest FormatVersion $gotVer (expected $($script:ExternalPackFormatVersion)).$noFallback Re-run ``./pal.ps1 assets pack`` to regenerate compatible asset packs."
        }
        if ($null -ne $entry.ExpectedKind -and ($manifest.PackKind -ine [string]$entry.ExpectedKind)) {
            throw "External asset pack '$($packFile.Name)' has mismatched PackKind '$($manifest.PackKind)' (expected '$($entry.ExpectedKind)').$noFallback Re-run ``./pal.ps1 assets pack`` to regenerate compatible asset packs."
        }
        if ($entry.ExpectedKind -eq 'assets' -and -not [string]::IsNullOrWhiteSpace($manifest.PrepareSignature)) {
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
        [AllowNull()][object]$EnvPackDir = $null,
        [string]$Scope = 'default'
    )
    $scopeInfo = Resolve-T3PrepareScope -Scope $Scope
    $effectiveEnv = if ($PSBoundParameters.ContainsKey('EnvPackDir')) { $EnvPackDir } else { $env:PAL_ASSETS_PACK_DIR }

    $source = $null
    $resolvedDir = $null
    $isExplicit = $false
    $sourceLabel = ''

    if ($null -ne $ExplicitPackDir) {
        $trimmed = ([string]$ExplicitPackDir).Trim()
        if ($trimmed.Length -eq 0) {
            throw "External asset packs: --assets-pck-dir cannot be empty. Explicit override is fail-closed and will not fall back to shared asset cache or loose files. Generate them locally with ``./pal.ps1 assets pack``."
        }
        $source = 'cli'
        $sourceLabel = 'CLI --assets-pck-dir'
        $resolvedDir = Resolve-PathUnderRoot -Root $RepositoryRoot -Path $trimmed
        $isExplicit = $true
    } elseif ($null -ne $effectiveEnv -and ([string]$effectiveEnv).Length -gt 0) {
        $trimmed = ([string]$effectiveEnv).Trim()
        if ($trimmed.Length -eq 0) {
            throw "External asset packs: PAL_ASSETS_PACK_DIR cannot be empty. Explicit override is fail-closed and will not fall back to shared asset cache or loose files. Generate them locally with ``./pal.ps1 assets pack``."
        }
        $source = 'env'
        $sourceLabel = 'environment variable PAL_ASSETS_PACK_DIR'
        $resolvedDir = Resolve-PathUnderRoot -Root $RepositoryRoot -Path $trimmed
        $isExplicit = $true
    } else {
        $localDir = [IO.Path]::GetFullPath((Join-Path $RepositoryRoot $script:ExternalWorktreeLocalPackRelDir))
        $hasAssets = [IO.File]::Exists((Join-Path $localDir $script:ExternalAssetsPackFileName))
        $hasAudio = [IO.File]::Exists((Join-Path $localDir $script:ExternalAudioPackFileName))
        if ([IO.Directory]::Exists($localDir) -and $hasAssets -and $hasAudio) {
            $source = 'worktree-local'
            $sourceLabel = "worktree-local directory ($($script:ExternalWorktreeLocalPackRelDir))"
            $resolvedDir = $localDir
            $isExplicit = $false
        }
    }

    if ($null -eq $source) {
        return [ordered]@{
            Enabled = $false
            Source  = 'shared-cache'
            PackDir = $null
            Scope   = $scopeInfo.Scope
        }
    }

    $validated = Test-ExternalAssetPackDirectory -PackDir $resolvedDir -SourceLabel $sourceLabel -IsExplicit:$isExplicit

    $cacheRoot = Get-T3CacheRoot
    $goldensDir = $null
    if (-not [string]::IsNullOrWhiteSpace($validated.PrepareSignature) -and $validated.PrepareSignature -match 'raw:sha256-([0-9a-fA-F]+)') {
        $goldensDir = [IO.Path]::GetFullPath((Join-Path $cacheRoot "goldens/$($Matches[1].ToLowerInvariant())"))
    } elseif (-not [string]::IsNullOrWhiteSpace($env:PAL_RAW_DATA_DIR) -and (Test-Path -LiteralPath $env:PAL_RAW_DATA_DIR -PathType Container)) {
        try {
            $rawHash = Get-T3RawDataHash -RawDataDir ([IO.Path]::GetFullPath($env:PAL_RAW_DATA_DIR))
            $goldensDir = [IO.Path]::GetFullPath((Join-Path $cacheRoot "goldens/$rawHash"))
        } catch {
            $goldensDir = $null
        }
    }
    if ([string]::IsNullOrWhiteSpace($goldensDir)) {
        $goldensDir = [IO.Path]::GetFullPath((Join-Path $cacheRoot 'goldens/external-pck'))
    }

    $cacheKey = if (-not [string]::IsNullOrWhiteSpace($validated.PrepareSignature)) {
        "pck:$($validated.PrepareSignature)"
    } else {
        "pck:external ($($scopeInfo.VersionTag))"
    }

    return [ordered]@{
        Enabled             = $true
        Source              = $source
        PackDir             = $validated.PackDir
        Packs               = $validated.Packs
        PrepareSignature    = $validated.PrepareSignature
        Scope               = $scopeInfo.Scope
        CacheKey            = $cacheKey
        GoldensDir          = $goldensDir
        AudioManifestUri    = 'res://Assets/T3Real/Audio/PalAudioManifest.tres'
        CutsceneManifestUri = 'res://Assets/T3Real/Cutscenes/PalCutsceneManifest.tres'
        CampaignDataUri     = 'res://Assets/T3Real/CampaignData/PalCampaignData.tres'
    }
}

Export-ModuleMember -Function @(
    'Resolve-T3PrepareScope',
    'Get-T3CacheRoot',
    'Get-T3RawDataDirectory',
    'Get-T3RawArchiveMap',
    'Get-T3RawDataHash',
    'Get-T3SubdomainPlan',
    'Test-T3SubdomainCacheHit',
    'Write-T3SubdomainStamp',
    'Publish-T3SubdomainDirectory',
    'Get-T3CacheInfo',
    'Initialize-T3Assets',
    'Read-ExternalAssetPackManifest',
    'Test-ExternalAssetPackDirectory',
    'Resolve-T3ExternalAssetPackConfig'
)
