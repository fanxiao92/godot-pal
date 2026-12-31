using System.Text.RegularExpressions;

namespace Pal.Build.Testing;

internal sealed record GameRegressionSet(string Id, string[] RelatedChecks, string[] GameClasses);

internal sealed record GameRegressionSelection(GameRegressionSet[] Sets)
{
    public string[] RelatedChecks => Union(Sets.SelectMany(set => set.RelatedChecks));
    public string[] GameClasses => Union(Sets.SelectMany(set => set.GameClasses));

    private static string[] Union(IEnumerable<string> values) =>
        values.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
}

// Business IDs are not TestCategory names. The planner owns path risk and scheduling of RelatedChecks;
// the Game entry point runs only the union of GameClasses, never a second copy of those checks.
internal static class GameRegressionSets
{
    private static GameRegressionSet Game(string id, string[] checks, params string[] classes) =>
        new(id, checks, classes.Select(name => "Pal.Game.Tests." + name).ToArray());

    private static readonly GameRegressionSet[] Catalog =
    [
        Game("Smoke", ["core-unit"],
            "TitleDefaultLaunchAndResetTests", "WorldInputAndDialogueBoundaryTests", "WorldTouchAndMenuTests",
            "WorldDialogueHandoffTests", "WorldMenuAndConfirmTests", "WorldMenuInputOwnershipTests",
            "WorldCampaignHostTests", "WorldBattleVictoryHandoffTests", "WorldMovementSaveTests"),
        Game("Menu", ["core-unit"],
            "WorldMenuAndConfirmTests", "WorldMenuInputOwnershipTests", "WorldTouchAndMenuTests",
            "WorldMenuPartyChangeTests", "WorldMenuScriptReturnTests", "WorldSaveMenuShopBoundaryTests",
            "WorldInventorySelectionTests", "DesktopSettingsAndAudioMenuTests", "FullscreenAndKeyConsistencyTests",
            "RouteCUiFoundationTests", "Mobile.MobileDirectTouchUiTests", "Mobile.MobileExplorationHudTests",
            "Mobile.MobileSettingsPanelTests"),
        Game("Inventory", ["core-unit", "prepare"],
            "WorldInventorySelectionTests", "WorldMenuAndConfirmTests", "WorldMenuPartyChangeTests",
            "WorldScriptEquipmentHandoffTests", "WorldSetPartyEquipmentTests", "WorldSaveMenuShopBoundaryTests",
            "WorldMenuScriptReturnTests", "PrepareItemBitmapsTests", "RouteCUiFoundationTests"),
        Game("Shop", ["core-unit"],
            "WorldCampaignHostTests", "WorldMenuScriptReturnTests", "WorldMenuInputOwnershipTests",
            "WorldSaveMenuShopBoundaryTests", "WorldInventorySelectionTests", "WorldMenuPartyChangeTests",
            "WorldNestedAutoWaitTests", "RouteCUiFoundationTests", "Mobile.MobileDirectTouchUiTests"),
        Game("Dialogue", ["core-unit", "prepare"],
            "DialogueDisplayFixtureTests", "WorldDialogueHandoffTests", "WorldInputAndDialogueBoundaryTests",
            "WorldMenuPartyChangeTests", "Rg8PaletteAndDialogueLifecycleTests", "RouteCUiFoundationTests",
            "Mobile.MobileDirectTouchUiTests"),
        Game("Exploration", ["core-unit", "prepare"],
            "MainSceneTests", "PalMapSceneTests", "ViewportTests", "MultiSceneWorldHostTests",
            "WorldChaseBlockerTests", "WorldCommittedTerrainTests", "WorldEntryTimingTests", "WorldEventOperandTests",
            "WorldImmediateMapReloadTests", "WorldInputAndDialogueBoundaryTests", "WorldMovementSaveTests",
            "WorldPartyFidelityTests", "WorldSceneEntryTests", "WorldSceneRevisitTests", "WorldTouchAndMenuTests",
            "WorldWindowRecoveryTests", "Mobile.MobileExplorationHudTests"),
        Game("Battle", ["core-unit", "prepare"],
            "BattleActionPresentationTests", "BattleDirectIntentAndPcCrossTests", "BattlePresentationModeTests",
            "CombatScriptBattleViewTests", "CooperativeStoryTests", "NativeBattleContentTests", "NativeBattleVisualProfileTests",
            "PrepareFireEffectsTests", "SceneAndBattleResourceLifecycleTests", "SpellVfxBattleViewTests",
            "WorldBattleCommandsTests", "WorldBattleDynamicEnemyTests", "WorldBattleEffectBindingTests",
            "WorldBattleFeedbackBoundaryTests", "WorldBattleHostBoundaryTests", "WorldBattleOrdinaryActionTests",
            "WorldBattleRoundEndPoisonTests", "WorldBattleScriptResultTests", "WorldBattleSingleTargetDamageTests",
            "WorldBattleTurnStartScriptTests", "WorldBattleVictoryHandoffTests", "WorldBattleVisualClosureTests",
            "WorldCampaignHostTests", "WorldMenuScriptReturnTests", "WorldRngHandoffTests",
            "RouteCUiFoundationTests", "Mobile.MobileBattleHudTests"),
        Game("Mobile", ["core-unit"],
            "BattleDirectIntentAndPcCrossTests", "Mobile.MobileBattleHudTests", "Mobile.MobileDirectTouchUiTests",
            "Mobile.MobileExplorationHudTests", "Mobile.MobileLifecycleTests", "Mobile.MobilePlatformAndScalingTests",
            "Mobile.MobileSettingsPanelTests"),
        Game("Audio", ["core-unit", "prepare"],
            "AudioPipelineAndHostTests", "BoundedAudioAndCutsceneCacheTests", "DesktopSettingsAndAudioMenuTests",
            "CutsceneTitleAndEndingTests", "TitleDefaultLaunchAndResetTests", "Mobile.MobileSettingsPanelTests"),
        Game("SaveLoad", ["core-unit"],
            "PlayerSavePublicationTests", "MultiSceneWorldHostTests", "WorldMovementSaveTests", "WorldSaveCountTests",
            "WorldSaveMenuShopBoundaryTests", "WorldScriptWordSaveTests", "WorldLoadObjectFrameTests", "WorldLoadRandomTests",
            "WorldLostReloadTests", "WorldMenuInputOwnershipTests", "WorldBattleVictoryHandoffTests", "WorldSceneRevisitTests"),
        new("Extract", ["extract-unit", "extract-integration"], []),
        new("BattleSolver", ["solver-unit", "solver-integration"], []),
        new("GAS", ["gas-unit"], []),
        new("GameplayInventory", ["inventory-unit"], []),
        new("GameplayInteraction", ["interaction-unit"], []),
        new("Narrative", ["narrative-unit"], []),
        new("TableData", ["tabledata-unit"], []),
        new("Rpg", ["rpg-unit"], []),
    ];

    // Some adapters omit TestCategory in TRX. Only accept the repository's unambiguous single-suite
    // form at the clean reference commit. Source supplies labels, never test identities or counts.
    internal static string[]? DeclaredCategories(string root, string type)
    {
        const string prefix = "Pal.Game.Tests.";
        if (!type.StartsWith(prefix, StringComparison.Ordinal) || !Catalog.Any(set => set.GameClasses.Contains(type))) return null;
        var file = Path.Combine(root, "tests", "Pal.Game.Tests", "Tests", type[prefix.Length..].Replace('.', Path.DirectorySeparatorChar) + ".cs");
        if (!File.Exists(file)) return null;
        string source;
        try
        {
            source = File.ReadAllText(file).ReplaceLineEndings("\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        var split = type.LastIndexOf('.');
        if (!source.Contains($"\nnamespace {type[..split]};\n", StringComparison.Ordinal) ||
            Regex.IsMatch(source, @"(?m)^\s*#(if|elif|else)\b") || Regex.Count(source, @"\bTestSuite\b") != 1) return null;
        var header = Regex.Match(source,
            "(?m)^\\[TestSuite, RequireGodotRuntime(?:, GodotExceptionMonitor)?\\]\\n" +
            "(?<attributes>(?:\\[TestCategory\\(\"\\w+\"\\)(?:, TestCategory\\(\"\\w+\"\\))*\\]\\n)+)" +
            "public (?:sealed )?class " + Regex.Escape(type[(split + 1)..]) + "\\n\\{");
        if (!header.Success) return null;
        var categories = Regex.Matches(header.Groups["attributes"].Value, "TestCategory\\(\"(\\w+)\"\\)")
            .Select(match => match.Groups[1].Value).ToArray();
        return categories.Length == Regex.Count(source, @"\bTestCategory\b") ? categories : null;
    }

    internal static bool MatchesRepository(IEnumerable<string> required, IEnumerable<string> checks,
        IReadOnlyDictionary<string, string[]?> publicSuites)
    {
        var ids = Catalog.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var related = checks.Where(c => !c.StartsWith("game:", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
        return ids.Count == Catalog.Length && ids.SetEquals(required) && Catalog.All(set =>
            set.RelatedChecks.Length > 0 && set.RelatedChecks.Distinct().Count() == set.RelatedChecks.Length &&
            set.RelatedChecks.All(related.Contains) && (set.Id is "Extract" or "BattleSolver" or "GAS" or "GameplayInventory" or "GameplayInteraction" or "Narrative" or "TableData" or "Rpg") == (set.GameClasses.Length == 0) &&
            set.GameClasses.Distinct().Count() == set.GameClasses.Length &&
            set.GameClasses.All(type => publicSuites.TryGetValue(type, out var labels) && labels is { Length: > 0 }));
    }

    internal static bool HasGameClasses(string id) =>
        Catalog.Any(set => set.Id == id && set.GameClasses.Length > 0);

    internal static GameRegressionSelection Expand(IEnumerable<string> ids)
    {
        var requested = ids.ToHashSet(StringComparer.Ordinal);
        var selected = Catalog.Where(set => requested.Contains(set.Id)).ToArray();
        if (selected.Length != requested.Count)
            throw new InvalidDataException("Unknown business regression set ID.");
        return new(selected);
    }
}
