using System;
using System.IO;
using Pal.Core;
using Pal.Core.Exploration;
using Pal.Core.Settings;
using Pal.Game.Resources;

namespace Pal.Game;

/// <summary>Validated, immutable pure-C# campaign configuration shared by <see cref="GameStartup"/>
/// and embedded/test hosts (ADR-0017). Contains zero CLI argument parsing; all 12 domain URIs
/// are deterministically derived from the single required <see cref="AssetRootUri"/>.</summary>
public sealed partial class GameSceneConfiguration
{
    public const string DefaultAssetRootUri = ExternalAssetPackPolicy.CanonicalAssetRootUri;

#if DEBUG
    /// <summary>Explicit local diagnostic export, restricted to a repository .artifacts directory.</summary>
    public string? BattleExportDirectory { get; private init; }
    /// <summary>Local setup-only presentation selection. Absent from Release/ExportRelease.</summary>
    public BattlePresentationSelection? BattlePresentation { get; private init; }
#endif

    private GameSceneConfiguration(
        string assetRootUri,
        bool titleMenu,
        string language,
        string saveDirectory,
        string settingsPath,
        ulong? battleSeed,
        RuntimePlatform? platformOverride)
    {
        AssetRootUri = assetRootUri;
        TitleMenu = titleMenu;
        Language = language;
        SaveDirectory = saveDirectory;
        SettingsPath = settingsPath;
        BattleSeed = battleSeed;
        PlatformOverride = platformOverride;
    }

    /// <summary>Canonical formal 98柔情版 Intro &amp; Title Menu configuration rooted at <c>res://Assets</c>.</summary>
    public static GameSceneConfiguration Default => Create();

    /// <summary>Single required Godot <c>res://</c> virtual root for all 12 campaign asset domains
    /// (always <c>res://Assets</c> in formal runtime).</summary>
    public string AssetRootUri { get; }

    // 12 deterministically derived domain URIs (11 required + 1 conditional CutsceneVideos)
    public string WorldManifest => $"{AssetRootUri}/World/WorldManifest.tres";
    public string WorldDialogueDirectory => $"{AssetRootUri}/Dialogue/Dialogue";
    public string AudioManifest => $"{AssetRootUri}/Audio/PalAudioManifest.tres";
    public string CutsceneManifest => $"{AssetRootUri}/Cutscenes/PalCutsceneManifest.tres";
    public string VideoDirectory => $"{AssetRootUri}/CutsceneVideos";
    public string CampaignData => $"{AssetRootUri}/CampaignData/PalCampaignData.tres";
    public string BattleEnemySprites => $"{AssetRootUri}/EnemySprites";
    public string BattleFighterSprites => $"{AssetRootUri}/FighterSprites";
    public string BattleFireSprites => $"{AssetRootUri}/FireEffects";
    public string BattleEffectSprites => $"{AssetRootUri}/EffectSprite";
    public string BattleUiSprites => $"{AssetRootUri}/UiSprite";
    public string ItemBitmaps => $"{AssetRootUri}/ItemBitmaps";

    /// <summary>When true, starts at the WIN95 intro sequence and Title Main Menu;
    /// when false (E2E/test direct entry), enters New Game Scene 1 directly.</summary>
    public bool TitleMenu { get; }

    /// <summary>Selected UI/dialogue language (<c>"zh-Hans"</c> or <c>"en"</c>).</summary>
    public string Language { get; }

    /// <summary>Controlled <c>user://</c> namespace for the five manual save slots (default <c>user://saves</c>).</summary>
    public string SaveDirectory { get; }

    /// <summary>Controlled <c>user://*.json</c> file path for atomic desktop settings (default <c>user://settings.json</c>).</summary>
    public string SettingsPath { get; }

    /// <summary>Optional deterministic RNG seed for battle tests.</summary>
    public ulong? BattleSeed { get; }

    /// <summary>Optional code-level runtime platform selection; null resolves from the host OS.</summary>
    public RuntimePlatform? PlatformOverride { get; }

    internal const ExplorationMovementMode DefaultMovementMode = ExplorationMovementMode.Smooth;
    public ExplorationMovementMode MovementMode { get; private init; } = DefaultMovementMode;

    /// <summary>Creates a validated <see cref="GameSceneConfiguration"/> rooted at <paramref name="assetRootUri"/>.</summary>
    public static GameSceneConfiguration Create(
        string assetRootUri = DefaultAssetRootUri,
        bool titleMenu = true,
        string language = "zh-Hans",
        string saveDirectory = "user://saves",
        string settingsPath = DesktopSettingsStorage.DefaultPath,
        ulong? battleSeed = null,
        RuntimePlatform? platformOverride = null,
        ExplorationMovementMode movementMode = DefaultMovementMode)
    {
        if (!Enum.IsDefined(movementMode)) throw new ArgumentOutOfRangeException(nameof(movementMode));
        string normalizedRoot = ValidateAssetRootUri(assetRootUri);
        ValidateCommonOptions(language, saveDirectory, settingsPath);
        return new GameSceneConfiguration(
            normalizedRoot,
            titleMenu,
            language,
            saveDirectory,
            settingsPath,
            battleSeed,
            platformOverride) { MovementMode = movementMode };
    }

    private static string ValidateAssetRootUri(string assetRootUri)
    {
        if (string.IsNullOrWhiteSpace(assetRootUri))
            throw new InvalidDataException("AssetRootUri is required.");
        string normalized = assetRootUri.Trim().TrimEnd('/');
        NativeContentDependencies.ValidateUri(normalized);
        return normalized;
    }

    private static void ValidateCommonOptions(string language, string saveDirectory, string settingsPath)
    {
        if (language is not ("zh-Hans" or "en"))
            throw new InvalidDataException("Story language must be zh-Hans or en");
        if (!PlayerSaveStorage.IsValidNamespace(saveDirectory))
            throw new InvalidDataException("Save directory must be a controlled relative user:// namespace");
        if (!DesktopSettingsStorage.IsValidSettingsPath(settingsPath))
            throw new InvalidDataException("Settings path must be a controlled relative user://*.json file");
    }
}
