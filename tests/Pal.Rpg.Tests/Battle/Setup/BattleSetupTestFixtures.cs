using System.Diagnostics.CodeAnalysis;
using Pal.Gameplay.GAS;
using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;
using Pal.Rpg.Battle.Setup;

namespace Pal.Rpg.Tests.Battle.Setup;

internal static class BattleSetupTestFixtures
{
    internal static AbilitySystemDefinition CreateBasicGasDefinition()
    {
        var attributes = new AttributeSetDefinition(
            [
                new AttributeDefinition("HP", defaultBaseValue: 100),
                new AttributeDefinition("MP", defaultBaseValue: 50),
            ]);
        return new AbilitySystemDefinition(attributes);
    }

    internal static BattlePartyMemberSetup CreateValidMember(string unitId = "hero_1", int slot = 0)
        => new(unitId, $"{unitId}.name", slot, CreateBasicGasDefinition(), GasRuntimeStateSnapshot.Empty);

    internal static BattleEnemySpec CreateDummyEnemy(
        string enemyId = "enemy_slime",
        string nameKey = "enemy.slime.name",
        int level = 1,
        int maxHp = 50,
        int atk = 10,
        int def = 5,
        int spd = 8,
        int expReward = 10,
        int goldReward = 5,
        string spriteResPath = "res://enemies/slime.tres",
        string portraitResPath = "res://portraits/slime.tres")
    {
        var aiPolicy = new AiPolicySpec("ai_basic", "ai.basic.name", AiArchetype.BasicAttackOnly, AiTargetPreference.LowestHp);
        return new BattleEnemySpec(
            enemyId,
            nameKey,
            EnemyRank.Normal,
            level: level,
            attributeSetId: "default",
            maxHp: maxHp,
            maxMp: 0,
            atk: atk,
            def: def,
            spd: spd,
            expReward: expReward,
            goldReward: goldReward,
            abilityIds: [],
            lootPool: null,
            hitCueId: null,
            spriteResPath: spriteResPath,
            portraitResPath: portraitResPath,
            defaultAiPolicy: aiPolicy);
    }

    internal static BattleEncounterSpec CreatePureMemoryEncounter(
        string encounterId = "enc_valid",
        bool canEscape = true,
        int effectiveLevelOverride = 1,
        IEnumerable<string>? battlefieldRuleTags = null,
        IEnumerable<EncounterDirectorRuleSpec>? rules = null,
        BattleEnemySpec? enemy = null)
    {
        BattleEnemySpec resolvedEnemy = enemy ?? CreateDummyEnemy();
        var wave = new EncounterWaveSpec(
            0,
            [new EncounterEnemyPlacementSpec(0, resolvedEnemy, effectiveLevelOverride, resolvedEnemy.DefaultAiPolicy)]);
        return new BattleEncounterSpec(
            encounterId,
            "enc.name",
            "enc.desc",
            canEscape: canEscape,
            recommendedLevel: resolvedEnemy.Level,
            backdropResPath: "res://backdrops/forest.tres",
            bgmCueId: null,
            bonusLootPool: null,
            battlefieldRuleTags: battlefieldRuleTags,
            waves: [wave],
            directorRules: rules);
    }

    internal static TableDatabase LoadCommittedTableDatabase()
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
}

internal sealed class InMemoryBattleScriptCatalog : IBattleScriptCatalog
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
