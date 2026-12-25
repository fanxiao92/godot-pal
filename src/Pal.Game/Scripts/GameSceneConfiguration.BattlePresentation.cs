#if DEBUG
using System;
using System.IO;
using Pal.Game.Resources;

namespace Pal.Game;

/// <summary>Only diagnostic files are JSON. All visual bindings remain native resources.</summary>
public sealed record BattlePresentationSelection(string? SetupPath, string? FixedDataPath, string PlanPath,
    string? NativeWorldMetadata = null);

public sealed partial class GameSceneConfiguration
{
    /// <summary>Returns a copy of this configuration with <see cref="BattleExportDirectory"/> validated and set.</summary>
    public GameSceneConfiguration WithBattleExportDirectory(string directory)
    {
        string validated = Battle.BattleSetupExporter.ValidateDirectory(directory);
        return new GameSceneConfiguration(AssetRootUri, TitleMenu, Language, SaveDirectory, SettingsPath, BattleSeed, PlatformOverride)
        {
            MovementMode = MovementMode,
            BattleExportDirectory = validated,
            BattlePresentation = BattlePresentation,
        };
    }

    /// <summary>Creates a DEBUG-only battle presentation diagnostic configuration rooted at <paramref name="assetRootUri"/>.</summary>
    public static GameSceneConfiguration CreateBattlePresentation(
        BattlePresentationSelection selection,
        string assetRootUri = DefaultAssetRootUri,
        string language = "zh-Hans",
        string? battleExportDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(selection);
        string normalizedRoot = ValidateAssetRootUri(assetRootUri);
        ValidateCommonOptions(language, "user://saves", DesktopSettingsStorage.DefaultPath);

        if (string.IsNullOrWhiteSpace(selection.PlanPath))
            throw new InvalidDataException("Battle presentation requires PlanPath.");

        bool native = selection.SetupPath is null && selection.FixedDataPath is null;
        if (!native && (string.IsNullOrWhiteSpace(selection.SetupPath) || string.IsNullOrWhiteSpace(selection.FixedDataPath)))
            throw new InvalidDataException("Battle presentation requires both SetupPath and FixedDataPath, or neither for native-template mode.");
        if (!native && selection.NativeWorldMetadata is not null)
            throw new InvalidDataException("Battle presentation setup and native-template inputs are mutually exclusive.");

        string? resolvedMetadata = selection.NativeWorldMetadata;
        if (native)
        {
            resolvedMetadata ??= $"{normalizedRoot}/World/WorldManifest.res";
            NativeContentDependencies.ValidateDomainUri(resolvedMetadata);
        }

        string? validatedExport = battleExportDirectory is not null
            ? Battle.BattleSetupExporter.ValidateDirectory(battleExportDirectory)
            : null;

        return new GameSceneConfiguration(
            normalizedRoot,
            titleMenu: false,
            language: language,
            saveDirectory: "user://saves",
            settingsPath: DesktopSettingsStorage.DefaultPath,
            battleSeed: null,
            platformOverride: null)
        {
            BattlePresentation = native
                ? new BattlePresentationSelection(null, null, selection.PlanPath, resolvedMetadata)
                : selection,
            BattleExportDirectory = validatedExport,
        };
    }
}
#endif
