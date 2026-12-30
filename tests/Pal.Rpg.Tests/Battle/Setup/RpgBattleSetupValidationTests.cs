using System.Diagnostics.CodeAnalysis;
using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Rpg.Battle.Setup;
using Xunit;

namespace Pal.Rpg.Tests.Battle.Setup;

public sealed class RpgBattleSetupValidationTests
{
    [Fact]
    public void Validate_EmptyParty_ReportsEmptyPartyError()
    {
        var setup = new RpgBattleSetup(
            partyMembers: [],
            itemStock: [],
            encounter: CreateValidEncounter(),
            battleSeed: 1UL);

        IReadOnlyList<BattleSetupError> errors = setup.Validate();

        Assert.Equal([new BattleSetupError(BattleSetupErrorCode.EmptyParty, "PartyMembers")], errors);
        Assert.Throws<NotSupportedException>(() => ((IList<BattleSetupError>)errors).Clear());
    }

    [Fact]
    public void Validate_InvalidPartyMembers_CollectsAllUnitIdSlotDefinitionAndSnapshotErrors()
    {
        AbilitySystemDefinition gasDef = CreateGasDefinition();
        var unknownAttributeSnapshot = new GasRuntimeStateSnapshot(
            attributeBaseValues: [new AttributeBaseValueSnapshot("UNKNOWN_ATTR", 10)]);
        var unknownAbilitySnapshot = new GasRuntimeStateSnapshot(
            abilityGrants: [new AbilityGrantSnapshot("ability_not_registered", new GrantSource("test"))]);
        var nonFiniteSnapshot = new GasRuntimeStateSnapshot(
            attributeBaseValues: [new AttributeBaseValueSnapshot("HP", double.NaN)]);

        var setup = new RpgBattleSetup(
            partyMembers:
            [
                null!,
                new BattlePartyMemberSetup("   ", "n1", FormationSlot: -1, AbilitySystemDefinition: null, GasRuntimeStateSnapshot: null),
                new BattlePartyMemberSetup("hero_a", "n2", FormationSlot: 0, gasDef, unknownAttributeSnapshot),
                new BattlePartyMemberSetup("hero_a", "n3", FormationSlot: 0, gasDef, unknownAbilitySnapshot),
                new BattlePartyMemberSetup("hero_b", "n4", FormationSlot: 1, gasDef, nonFiniteSnapshot),
            ],
            itemStock: [],
            encounter: CreateValidEncounter(),
            battleSeed: 2UL);

        IReadOnlyList<BattleSetupError> errors = setup.Validate();

        Assert.Equal(
            [
                new BattleSetupError(BattleSetupErrorCode.NullPartyMemberEntry, "PartyMembers[0]"),
                new BattleSetupError(BattleSetupErrorCode.EmptyPartyMemberUnitId, "PartyMembers[1].UnitId"),
                new BattleSetupError(BattleSetupErrorCode.NegativePartyFormationSlot, "PartyMembers[1].FormationSlot"),
                new BattleSetupError(BattleSetupErrorCode.MissingAbilitySystemDefinition, "PartyMembers[1].AbilitySystemDefinition"),
                new BattleSetupError(BattleSetupErrorCode.MissingGasRuntimeStateSnapshot, "PartyMembers[1].GasRuntimeStateSnapshot"),
                new BattleSetupError(BattleSetupErrorCode.IncompatibleGasRuntimeStateSnapshot, "PartyMembers[2].GasRuntimeStateSnapshot"),
                new BattleSetupError(BattleSetupErrorCode.DuplicatePartyMemberUnitId, "PartyMembers[3].UnitId"),
                new BattleSetupError(BattleSetupErrorCode.DuplicatePartyFormationSlot, "PartyMembers[3].FormationSlot"),
                new BattleSetupError(BattleSetupErrorCode.IncompatibleGasRuntimeStateSnapshot, "PartyMembers[3].GasRuntimeStateSnapshot"),
                new BattleSetupError(BattleSetupErrorCode.IncompatibleGasRuntimeStateSnapshot, "PartyMembers[4].GasRuntimeStateSnapshot"),
            ],
            errors);
    }

    [Fact]
    public void Validate_InvalidItemStockEntries_CollectsNullEmptyDuplicateNonPositiveAndNonBattleUsableErrors()
    {
        var setup = new RpgBattleSetup(
            partyMembers: [CreateValidMember()],
            itemStock:
            [
                null!,
                new BattleItemStockEntry("", Quantity: 0, IsBattleUsable: false),
                new BattleItemStockEntry("item_herb", Quantity: 3, IsBattleUsable: true, UseEffectId: "effect_heal"),
                new BattleItemStockEntry("item_herb", Quantity: -2, IsBattleUsable: false),
            ],
            encounter: CreateValidEncounter(),
            battleSeed: 3UL);

        IReadOnlyList<BattleSetupError> errors = setup.Validate();

        Assert.Equal(
            [
                new BattleSetupError(BattleSetupErrorCode.NullItemStockEntry, "ItemStock[0]"),
                new BattleSetupError(BattleSetupErrorCode.EmptyItemId, "ItemStock[1].ItemId"),
                new BattleSetupError(BattleSetupErrorCode.NonPositiveItemQuantity, "ItemStock[1].Quantity"),
                new BattleSetupError(BattleSetupErrorCode.ItemNotBattleUsable, "ItemStock[1].IsBattleUsable"),
                new BattleSetupError(BattleSetupErrorCode.DuplicateItemId, "ItemStock[3].ItemId"),
                new BattleSetupError(BattleSetupErrorCode.NonPositiveItemQuantity, "ItemStock[3].Quantity"),
                new BattleSetupError(BattleSetupErrorCode.ItemNotBattleUsable, "ItemStock[3].IsBattleUsable"),
            ],
            errors);
    }

    [Fact]
    public void Validate_NullEncounter_ReportsMissingEncounter()
    {
        var setup = new RpgBattleSetup(
            partyMembers: [CreateValidMember()],
            itemStock: [],
            encounter: null,
            battleSeed: 4UL);

        IReadOnlyList<BattleSetupError> errors = setup.Validate();

        Assert.Equal([new BattleSetupError(BattleSetupErrorCode.MissingEncounter, "Encounter")], errors);
    }

    [Fact]
    public void Validate_InvalidEncounterWavesAndSlots_CollectsAllWaveCountIndexEmptyAndSlotErrors()
    {
        BattleEnemySpec enemy = CreateDummyEnemy();
        AiPolicySpec ai = enemy.DefaultAiPolicy;

        // Empty waves
        var emptyWavesEncounter = new BattleEncounterSpec(
            "enc_empty_waves", "n", "d", true, 1, "res://b.tres", null, null, [], waves: []);
        Assert.Equal(
            [new BattleSetupError(BattleSetupErrorCode.InvalidEncounterWaveCount, "Encounter.Waves")],
            new RpgBattleSetup([CreateValidMember()], [], emptyWavesEncounter, 5UL).Validate());

        // > 10 waves (11 waves)
        var elevenWaves = Enumerable.Range(0, 11)
            .Select(w => new EncounterWaveSpec(w, [new EncounterEnemyPlacementSpec(0, enemy, 1, ai)]))
            .ToArray();
        var tooManyWavesEncounter = new BattleEncounterSpec(
            "enc_too_many_waves", "n", "d", true, 1, "res://b.tres", null, null, [], waves: elevenWaves);
        Assert.Equal(
            [new BattleSetupError(BattleSetupErrorCode.InvalidEncounterWaveCount, "Encounter.Waves")],
            new RpgBattleSetup([CreateValidMember()], [], tooManyWavesEncounter, 6UL).Validate());

        // Detailed wave anomalies in a single encounter
        var malformedEncounter = new BattleEncounterSpec(
            "enc_malformed",
            "n",
            "d",
            canEscape: true,
            recommendedLevel: 1,
            backdropResPath: "res://b.tres",
            bgmCueId: null,
            bonusLootPool: null,
            battlefieldRuleTags: [],
            waves:
            [
                null!,
                new EncounterWaveSpec(waveIndex: 2, enemies: []),
                new EncounterWaveSpec(
                    waveIndex: 2,
                    enemies:
                    [
                        null!,
                        new EncounterEnemyPlacementSpec(-1, enemy, 1, ai),
                        new EncounterEnemyPlacementSpec(6, enemy, 1, ai),
                        new EncounterEnemyPlacementSpec(2, enemy, 1, ai),
                        new EncounterEnemyPlacementSpec(2, enemy, 1, ai),
                    ]),
            ]);

        IReadOnlyList<BattleSetupError> errors = new RpgBattleSetup([CreateValidMember()], [], malformedEncounter, 7UL).Validate();

        Assert.Equal(
            [
                new BattleSetupError(BattleSetupErrorCode.NullEncounterWaveEntry, "Encounter.Waves[0]"),
                new BattleSetupError(BattleSetupErrorCode.NonContiguousEncounterWaveIndex, "Encounter.Waves[1].WaveIndex"),
                new BattleSetupError(BattleSetupErrorCode.EmptyEncounterWave, "Encounter.Waves[1].Enemies"),
                new BattleSetupError(BattleSetupErrorCode.NullEncounterEnemyEntry, "Encounter.Waves[2].Enemies[0]"),
                new BattleSetupError(BattleSetupErrorCode.InvalidEncounterEnemySlot, "Encounter.Waves[2].Enemies[1].SlotIndex"),
                new BattleSetupError(BattleSetupErrorCode.InvalidEncounterEnemySlot, "Encounter.Waves[2].Enemies[2].SlotIndex"),
                new BattleSetupError(BattleSetupErrorCode.DuplicateEncounterEnemySlot, "Encounter.Waves[2].Enemies[4].SlotIndex"),
            ],
            errors);
    }

    [Fact]
    public void Validate_BattlefieldRuleTagPrefixDuplicatesAndEscapeContradictions_ReportsExactLocations()
    {
        BattleEncounterSpec canEscapeEncounter = CreateValidEncounter(
            canEscape: true,
            battlefieldRuleTags: ["Battle.Rule.BossEncounter"]);

        var setup = new RpgBattleSetup(
            partyMembers: [CreateValidMember()],
            itemStock: [],
            encounter: canEscapeEncounter,
            battleSeed: 8UL,
            additionalBattlefieldRuleTags:
            [
                "   ",
                "State.Buff.Focus",
                "Battle.Rule.",
                "Battle.Rule..Invalid",
                "Battle.Rule.BossEncounter",
                "Battle.Rule.NoItem",
                "Battle.Rule.NoItem",
                "Battle.Rule.NoEscape",
            ]);

        IReadOnlyList<BattleSetupError> errors = setup.Validate();

        Assert.Equal(
            [
                new BattleSetupError(BattleSetupErrorCode.InvalidBattlefieldRuleTag, "AdditionalBattlefieldRuleTags[0]"),
                new BattleSetupError(BattleSetupErrorCode.InvalidBattlefieldRuleTag, "AdditionalBattlefieldRuleTags[1]"),
                new BattleSetupError(BattleSetupErrorCode.InvalidBattlefieldRuleTag, "AdditionalBattlefieldRuleTags[2]"),
                new BattleSetupError(BattleSetupErrorCode.InvalidBattlefieldRuleTag, "AdditionalBattlefieldRuleTags[3]"),
                new BattleSetupError(BattleSetupErrorCode.DuplicateBattlefieldRuleTag, "AdditionalBattlefieldRuleTags[4]"),
                new BattleSetupError(BattleSetupErrorCode.DuplicateBattlefieldRuleTag, "AdditionalBattlefieldRuleTags[6]"),
                new BattleSetupError(BattleSetupErrorCode.ContradictoryEscapeRuleTag, "AdditionalBattlefieldRuleTags[7]"),
            ],
            errors);

        // Non-escapable encounter adding Battle.Rule.NoEscape is valid when not already present on the encounter
        BattleEncounterSpec noEscapeEncounter = CreateValidEncounter(canEscape: false, battlefieldRuleTags: []);
        var validNoEscapeSetup = new RpgBattleSetup(
            [CreateValidMember()],
            [],
            noEscapeEncounter,
            battleSeed: 9UL,
            additionalBattlefieldRuleTags: ["Battle.Rule.NoEscape"]);
        Assert.Empty(validNoEscapeSetup.Validate());

        // Encounter itself having CanEscape == true and Battle.Rule.NoEscape in pure memory is also caught
        BattleEncounterSpec contradictoryEncounter = CreateValidEncounter(
            canEscape: true,
            battlefieldRuleTags: ["Battle.Rule.NoEscape"]);
        Assert.Equal(
            [new BattleSetupError(BattleSetupErrorCode.ContradictoryEscapeRuleTag, "Encounter.BattlefieldRuleTags[0]")],
            new RpgBattleSetup([CreateValidMember()], [], contradictoryEncounter, 10UL).Validate());
    }

    [Fact]
    public void Validate_SinglePassCollectsPartyItemEncounterRuleTagAndScriptErrorsTogether()
    {
        BattleEncounterSpec encounter = CreateValidEncounter(
            canEscape: true,
            battlefieldRuleTags: [],
            rules:
            [
                new EncounterDirectorRuleSpec(
                    "rule_cutscene",
                    EncounterHook.OnBattleStart,
                    10,
                    true,
                    [],
                    [new PlayBattleScriptActionSpec("battle.intro", "start")]),
            ]);

        var setup = new RpgBattleSetup(
            partyMembers: [],
            itemStock: [new BattleItemStockEntry("item_bad", Quantity: 0, IsBattleUsable: false)],
            encounter: encounter,
            battleSeed: 11UL,
            additionalBattlefieldRuleTags: ["Battle.Rule.NoEscape"]);

        IReadOnlyList<BattleSetupError> errors = setup.Validate(scriptCatalog: null);

        Assert.Equal(
            [
                new BattleSetupError(BattleSetupErrorCode.EmptyParty, "PartyMembers"),
                new BattleSetupError(BattleSetupErrorCode.NonPositiveItemQuantity, "ItemStock[0].Quantity"),
                new BattleSetupError(BattleSetupErrorCode.ItemNotBattleUsable, "ItemStock[0].IsBattleUsable"),
                new BattleSetupError(BattleSetupErrorCode.ContradictoryEscapeRuleTag, "AdditionalBattlefieldRuleTags[0]"),
                new BattleSetupError(
                    BattleSetupErrorCode.BattleScriptCatalogMissing,
                    "Encounter['enc_valid'].DirectorRules['rule_cutscene'].Actions[0].ScriptId"),
            ],
            errors);
    }

    [Fact]
    public void Validate_CommittedStrongholdGauntlet_RequiresAndPassesValidBattleScriptCatalog()
    {
        TableDatabase db = LoadCommittedTableDatabase();
        BattleEncounterSpec gauntlet = db.ToBattleEncounterSpec("encounter_stronghold_gauntlet");

        var setup = new RpgBattleSetup(
            partyMembers: [CreateValidMember()],
            itemStock: [new BattleItemStockEntry("item_healing_herb", 2, IsBattleUsable: true, UseEffectId: "effect_heal_pulse")],
            encounter: gauntlet,
            battleSeed: 99UL);

        IReadOnlyList<BattleSetupError> missingErrors = setup.Validate();
        Assert.Equal(3, missingErrors.Count);
        Assert.All(missingErrors, e => Assert.Equal(BattleSetupErrorCode.BattleScriptCatalogMissing, e.Code));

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

        Assert.Empty(setup.Validate(validCatalog));
    }

    private static AbilitySystemDefinition CreateGasDefinition()
    {
        var attrs = new AttributeSetDefinition(
            [
                new AttributeDefinition("HP", defaultBaseValue: 100),
                new AttributeDefinition("MP", defaultBaseValue: 50),
            ]);
        return new AbilitySystemDefinition(attrs);
    }

    private static BattlePartyMemberSetup CreateValidMember(string unitId = "hero_1", int slot = 0)
        => new(unitId, $"{unitId}.name", slot, CreateGasDefinition(), GasRuntimeStateSnapshot.Empty);

    private static BattleEnemySpec CreateDummyEnemy()
    {
        var ai = new AiPolicySpec("ai_basic", "ai.basic", AiArchetype.BasicAttackOnly, AiTargetPreference.LowestHp);
        return new BattleEnemySpec(
            "enemy_slime",
            "enemy.slime",
            EnemyRank.Normal,
            level: 1,
            attributeSetId: "default",
            maxHp: 50,
            maxMp: 0,
            atk: 10,
            def: 5,
            spd: 8,
            expReward: 10,
            goldReward: 5,
            abilityIds: [],
            lootPool: null,
            hitCueId: null,
            spriteResPath: "res://enemies/slime.tres",
            portraitResPath: "res://portraits/slime.tres",
            defaultAiPolicy: ai);
    }

    private static BattleEncounterSpec CreateValidEncounter(
        bool canEscape = true,
        IEnumerable<string>? battlefieldRuleTags = null,
        IEnumerable<EncounterDirectorRuleSpec>? rules = null)
    {
        BattleEnemySpec enemy = CreateDummyEnemy();
        var wave = new EncounterWaveSpec(0, [new EncounterEnemyPlacementSpec(0, enemy, 1, enemy.DefaultAiPolicy)]);
        return new BattleEncounterSpec(
            "enc_valid",
            "enc.name",
            "enc.desc",
            canEscape: canEscape,
            recommendedLevel: 1,
            backdropResPath: "res://backdrops/forest.tres",
            bgmCueId: null,
            bonusLootPool: null,
            battlefieldRuleTags: battlefieldRuleTags,
            waves: [wave],
            directorRules: rules);
    }

    private static TableDatabase LoadCommittedTableDatabase()
    {
        string? dir = AppContext.BaseDirectory;
        for (int i = 0; i < 12 && !string.IsNullOrEmpty(dir); i++)
        {
            string candidate = Path.Combine(dir, "tabledata", "output", "json");
            try
            {
                return TableDataLoader.LoadFromDirectory(candidate);
            }
            catch (TableDataLoadException)
            {
                dir = Path.GetDirectoryName(dir);
            }
        }

        throw new InvalidOperationException("Unable to locate committed tabledata/output/json directory.");
    }

    private sealed class InMemoryBattleScriptCatalog : IBattleScriptCatalog
    {
        private readonly Dictionary<string, BattleScriptDescriptor> _scripts;

        public InMemoryBattleScriptCatalog(params BattleScriptDescriptor[] descriptors)
        {
            _scripts = new Dictionary<string, BattleScriptDescriptor>(StringComparer.Ordinal);
            foreach (BattleScriptDescriptor descriptor in descriptors)
            {
                _scripts[descriptor.ScriptId] = descriptor;
            }
        }

        public bool TryGetScript(string scriptId, [NotNullWhen(true)] out BattleScriptDescriptor? descriptor)
            => _scripts.TryGetValue(scriptId, out descriptor);
    }
}