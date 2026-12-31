using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Rpg.Battle.Setup;
using Xunit;

namespace Pal.Rpg.Tests.Battle.Setup;

public sealed class BattleEncounterScriptValidatorTests
{
    [Fact]
    public void Validate_EncounterWithoutBattleScriptsAndNullCatalog_ReturnsEmpty()
    {
        BattleEncounterSpec encounter = CreateEncounterWithRules("enc_no_scripts");

        IReadOnlyList<BattleSetupError> errors = BattleEncounterScriptValidator.Validate(encounter, scriptCatalog: null);

        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_EncounterWithBattleScriptsAndNullCatalog_ReportsCatalogMissingNeverSilentlySkips()
    {
        BattleEncounterSpec encounter = CreateEncounterWithRules(
            "enc_scripts",
            new EncounterDirectorRuleSpec(
                "rule_open",
                EncounterHook.OnBattleStart,
                priority: 10,
                once: true,
                conditions: [],
                actions:
                [
                    new ShowBannerTextActionSpec("banner.start"),
                    new PlayBattleScriptActionSpec("battle.opening", "entry_a"),
                ]),
            new EncounterDirectorRuleSpec(
                "rule_end",
                EncounterHook.OnUnitDefeated,
                priority: 20,
                once: true,
                conditions: [],
                actions:
                [
                    new PlayBattleScriptActionSpec("battle.outro", null),
                ]));

        IReadOnlyList<BattleSetupError> errors = BattleEncounterScriptValidator.Validate(encounter, scriptCatalog: null);

        Assert.Equal(
            [
                new BattleSetupError(
                    BattleSetupErrorCode.BattleScriptCatalogMissing,
                    "Encounter['enc_scripts'].DirectorRules['rule_open'].Actions[1].ScriptId"),
                new BattleSetupError(
                    BattleSetupErrorCode.BattleScriptCatalogMissing,
                    "Encounter['enc_scripts'].DirectorRules['rule_end'].Actions[0].ScriptId"),
            ],
            errors);
        Assert.Throws<NotSupportedException>(() => ((IList<BattleSetupError>)errors).Clear());
    }

    [Fact]
    public void Validate_UnknownScriptIdInvalidEntryNodeAndUnauthorizedCommands_CollectsAllErrorsInOnePass()
    {
        BattleEncounterSpec encounter = CreateEncounterWithRules(
            "enc_bad_scripts",
            new EncounterDirectorRuleSpec(
                "rule_missing",
                EncounterHook.OnBattleStart,
                priority: 10,
                once: true,
                conditions: [],
                actions:
                [
                    new PlayBattleScriptActionSpec("battle.does_not_exist", "start"),
                ]),
            new EncounterDirectorRuleSpec(
                "rule_bad_node_and_cmds",
                EncounterHook.OnRoundStart,
                priority: 15,
                once: true,
                conditions: [],
                actions:
                [
                    new PlayBattleScriptActionSpec("battle.mixed", "missing_node"),
                    new PlayBattleScriptActionSpec("battle.mixed", "   "),
                ]));

        var catalog = new InMemoryBattleScriptCatalog(
            new BattleScriptDescriptor(
                "battle.mixed",
                ["valid_node"],
                [
                    new BattleScriptCommandUsage("show_dialogue", BattleScriptCommandContext.BattleAllowed),
                    new BattleScriptCommandUsage("teleport_map", BattleScriptCommandContext.ExplorationOnly),
                    new BattleScriptCommandUsage("mystery_op", BattleScriptCommandContext.Unknown),
                    new BattleScriptCommandUsage("corrupt_ctx", (BattleScriptCommandContext)99),
                ]));

        IReadOnlyList<BattleSetupError> errors = BattleEncounterScriptValidator.Validate(encounter, catalog);

        Assert.Equal(
            [
                new BattleSetupError(
                    BattleSetupErrorCode.InvalidBattleScriptId,
                    "Encounter['enc_bad_scripts'].DirectorRules['rule_missing'].Actions[0].ScriptId"),
                new BattleSetupError(
                    BattleSetupErrorCode.InvalidBattleScriptEntryNode,
                    "Encounter['enc_bad_scripts'].DirectorRules['rule_bad_node_and_cmds'].Actions[0].EntryNode"),
                new BattleSetupError(
                    BattleSetupErrorCode.UnauthorizedBattleScriptCommand,
                    "Encounter['enc_bad_scripts'].DirectorRules['rule_bad_node_and_cmds'].Actions[0].Commands[1]['teleport_map']"),
                new BattleSetupError(
                    BattleSetupErrorCode.UnauthorizedBattleScriptCommand,
                    "Encounter['enc_bad_scripts'].DirectorRules['rule_bad_node_and_cmds'].Actions[0].Commands[2]['mystery_op']"),
                new BattleSetupError(
                    BattleSetupErrorCode.UnauthorizedBattleScriptCommand,
                    "Encounter['enc_bad_scripts'].DirectorRules['rule_bad_node_and_cmds'].Actions[0].Commands[3]['corrupt_ctx']"),
                new BattleSetupError(
                    BattleSetupErrorCode.InvalidBattleScriptEntryNode,
                    "Encounter['enc_bad_scripts'].DirectorRules['rule_bad_node_and_cmds'].Actions[1].EntryNode"),
                new BattleSetupError(
                    BattleSetupErrorCode.UnauthorizedBattleScriptCommand,
                    "Encounter['enc_bad_scripts'].DirectorRules['rule_bad_node_and_cmds'].Actions[1].Commands[1]['teleport_map']"),
                new BattleSetupError(
                    BattleSetupErrorCode.UnauthorizedBattleScriptCommand,
                    "Encounter['enc_bad_scripts'].DirectorRules['rule_bad_node_and_cmds'].Actions[1].Commands[2]['mystery_op']"),
                new BattleSetupError(
                    BattleSetupErrorCode.UnauthorizedBattleScriptCommand,
                    "Encounter['enc_bad_scripts'].DirectorRules['rule_bad_node_and_cmds'].Actions[1].Commands[3]['corrupt_ctx']"),
            ],
            errors);
    }

    [Fact]
    public void Validate_ValidScriptCatalogWithDefaultAndNamedEntryNodes_ReturnsEmpty()
    {
        BattleEncounterSpec encounter = CreateEncounterWithRules(
            "enc_valid_scripts",
            new EncounterDirectorRuleSpec(
                "rule_open",
                EncounterHook.OnBattleStart,
                priority: 10,
                once: true,
                conditions: [],
                actions:
                [
                    new PlayBattleScriptActionSpec("battle.valid", "intro"),
                    new PlayBattleScriptActionSpec("battle.valid", null),
                ]));

        var catalog = new InMemoryBattleScriptCatalog(
            new BattleScriptDescriptor(
                "battle.valid",
                ["intro", "outro"],
                [
                    new BattleScriptCommandUsage("show_dialogue", BattleScriptCommandContext.BattleAllowed),
                    new BattleScriptCommandUsage("play_cue", BattleScriptCommandContext.BattleAllowed),
                ]));

        IReadOnlyList<BattleSetupError> errors = BattleEncounterScriptValidator.Validate(encounter, catalog);

        Assert.Empty(errors);
    }

    [Fact]
    public void BattleScriptDescriptor_DefensivelyFreezesEntryNodesAndCommands()
    {
        var nodes = new HashSet<string>(StringComparer.Ordinal) { "node_a" };
        var commands = new List<BattleScriptCommandUsage>
        {
            new("show_dialogue", BattleScriptCommandContext.BattleAllowed),
        };

        var descriptor = new BattleScriptDescriptor("battle.frozen", nodes, commands);
        nodes.Clear();
        commands.Clear();

        Assert.Contains("node_a", descriptor.EntryNodes);
        Assert.Single(descriptor.Commands);
        Assert.Throws<NotSupportedException>(() => ((IList<BattleScriptCommandUsage>)descriptor.Commands).Clear());
    }

    [Fact]
    public void ValidateCatalog_CommittedTableData_ValidatesStrongholdGauntletScriptsAcrossWholeCatalog()
    {
        TableDatabase db = BattleSetupTestFixtures.LoadCommittedTableDatabase();
        BattleEncounterCatalogSpec encounterCatalog = db.ToBattleEncounterCatalog();

        // Null script catalog must fail closed for all 3 PlayBattleScriptActionSpec entries on encounter_stronghold_gauntlet
        IReadOnlyList<BattleSetupError> missingCatalogErrors =
            BattleEncounterScriptValidator.Validate(encounterCatalog, scriptCatalog: null);

        Assert.Equal(3, missingCatalogErrors.Count);
        Assert.All(missingCatalogErrors, err => Assert.Equal(BattleSetupErrorCode.BattleScriptCatalogMissing, err.Code));
        Assert.Contains(
            missingCatalogErrors,
            err => err.FieldPath == "Encounter['encounter_stronghold_gauntlet'].DirectorRules['gauntlet_wave0_opening'].Actions[2].ScriptId");
        Assert.Contains(
            missingCatalogErrors,
            err => err.FieldPath == "Encounter['encounter_stronghold_gauntlet'].DirectorRules['gauntlet_wave1_boss_entry'].Actions[1].ScriptId");
        Assert.Contains(
            missingCatalogErrors,
            err => err.FieldPath == "Encounter['encounter_stronghold_gauntlet'].DirectorRules['gauntlet_wave1_chief_defeated_victory'].Actions[1].ScriptId");

        // Valid script catalog passes whole-catalog validation
        var validCatalog = new InMemoryBattleScriptCatalog(
            new BattleScriptDescriptor(
                "battle.stronghold_gauntlet.opening",
                ["wave0_entry"],
                [new BattleScriptCommandUsage("say", BattleScriptCommandContext.BattleAllowed)]),
            new BattleScriptDescriptor(
                "battle.stronghold_gauntlet.wave1_boss",
                [],
                [new BattleScriptCommandUsage("play_sfx", BattleScriptCommandContext.BattleAllowed)]),
            new BattleScriptDescriptor(
                "battle.stronghold_gauntlet.outro",
                ["victory_cutscene"],
                [new BattleScriptCommandUsage("say", BattleScriptCommandContext.BattleAllowed)]));

        Assert.Empty(BattleEncounterScriptValidator.Validate(encounterCatalog, validCatalog));
    }

    [Fact]
    public void ValidateCatalog_MultipleEncounters_OrdersErrorsDeterministicallyByEncounterId()
    {
        BattleEncounterSpec encB = CreateEncounterWithRules(
            "enc_b",
            new EncounterDirectorRuleSpec(
                "r_b",
                EncounterHook.OnBattleStart,
                10,
                true,
                [],
                [new PlayBattleScriptActionSpec("script.missing_b", null)]));
        BattleEncounterSpec encA = CreateEncounterWithRules(
            "enc_a",
            new EncounterDirectorRuleSpec(
                "r_a",
                EncounterHook.OnBattleStart,
                10,
                true,
                [],
                [new PlayBattleScriptActionSpec("script.missing_a", null)]));

        var encounterCatalog = new BattleEncounterCatalogSpec(encounters: [encB, encA]);
        var emptyScriptCatalog = new InMemoryBattleScriptCatalog();

        IReadOnlyList<BattleSetupError> errors = BattleEncounterScriptValidator.Validate(encounterCatalog, emptyScriptCatalog);

        Assert.Equal(
            [
                new BattleSetupError(
                    BattleSetupErrorCode.InvalidBattleScriptId,
                    "Encounter['enc_a'].DirectorRules['r_a'].Actions[0].ScriptId"),
                new BattleSetupError(
                    BattleSetupErrorCode.InvalidBattleScriptId,
                    "Encounter['enc_b'].DirectorRules['r_b'].Actions[0].ScriptId"),
            ],
            errors);
    }

    private static BattleEncounterSpec CreateEncounterWithRules(
        string encounterId,
        params EncounterDirectorRuleSpec[] rules)
        => BattleSetupTestFixtures.CreatePureMemoryEncounter(encounterId: encounterId, rules: rules);
}