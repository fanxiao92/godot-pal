using System.Collections.ObjectModel;
using Pal.Gameplay.TableData.Generated.battle;

namespace Pal.Gameplay.TableData;

/// <summary>Explicit semantic partition between deterministic state-mutating logic actions and pure presentation actions.</summary>
public enum EncounterActionKind
{
    Logic = 0,
    Presentation = 1,
}

/// <summary>Immutable weighted item drop entry inside a <see cref="LootPoolSpec"/>.</summary>
public sealed record LootDropEntrySpec(
    string ItemId,
    int Weight,
    int MinQuantity,
    int MaxQuantity);

/// <summary>Immutable, read-only loot pool projection.</summary>
public sealed class LootPoolSpec
{
    internal LootPoolSpec(
        string lootPoolId,
        string nameKey,
        int rollCount,
        int guaranteedGold,
        IReadOnlyList<LootDropEntrySpec> entries,
        int totalWeight)
    {
        LootPoolId = lootPoolId;
        NameKey = nameKey;
        RollCount = rollCount;
        GuaranteedGold = guaranteedGold;
        Entries = entries;
        TotalWeight = totalWeight;
    }

    public string LootPoolId { get; }

    public string NameKey { get; }

    public int RollCount { get; }

    public int GuaranteedGold { get; }

    public IReadOnlyList<LootDropEntrySpec> Entries { get; }

    public int TotalWeight { get; }
}

/// <summary>Immutable declarative enemy AI policy projection.</summary>
public sealed record AiPolicySpec(
    string PolicyId,
    string NameKey,
    AiArchetype Archetype,
    AiTargetPreference TargetPreference);

/// <summary>Immutable, read-only enemy specification projected for Battle Setup.</summary>
public sealed class BattleEnemySpec
{
    internal BattleEnemySpec(
        string enemyId,
        string nameKey,
        EnemyRank rank,
        int level,
        string attributeSetId,
        int maxHp,
        int maxMp,
        int atk,
        int def,
        int spd,
        int expReward,
        int goldReward,
        IReadOnlyList<string> abilityIds,
        LootPoolSpec? lootPool,
        string? hitCueId,
        string spriteResPath,
        string portraitResPath,
        AiPolicySpec defaultAiPolicy)
    {
        EnemyId = enemyId;
        NameKey = nameKey;
        Rank = rank;
        Level = level;
        AttributeSetId = attributeSetId;
        MaxHp = maxHp;
        MaxMp = maxMp;
        Atk = atk;
        Def = def;
        Spd = spd;
        ExpReward = expReward;
        GoldReward = goldReward;
        AbilityIds = abilityIds;
        LootPool = lootPool;
        HitCueId = hitCueId;
        SpriteResPath = spriteResPath;
        PortraitResPath = portraitResPath;
        DefaultAiPolicy = defaultAiPolicy;
    }

    public string EnemyId { get; }

    public string NameKey { get; }

    public EnemyRank Rank { get; }

    public int Level { get; }

    public string AttributeSetId { get; }

    public int MaxHp { get; }

    public int MaxMp { get; }

    public int Atk { get; }

    public int Def { get; }

    public int Spd { get; }

    public int ExpReward { get; }

    public int GoldReward { get; }

    public IReadOnlyList<string> AbilityIds { get; }

    public LootPoolSpec? LootPool { get; }

    public string? HitCueId { get; }

    public string SpriteResPath { get; }

    public string PortraitResPath { get; }

    public AiPolicySpec DefaultAiPolicy { get; }
}

/// <summary>Immutable enemy slot placement inside an <see cref="EncounterWaveSpec"/>.</summary>
public sealed record EncounterEnemyPlacementSpec(
    int SlotIndex,
    BattleEnemySpec Enemy,
    int EffectiveLevel,
    AiPolicySpec EffectiveAiPolicy);

/// <summary>Immutable ordered encounter wave projection inside a <see cref="BattleEncounterSpec"/>.</summary>
public sealed class EncounterWaveSpec
{
    internal EncounterWaveSpec(
        int waveIndex,
        IReadOnlyList<EncounterEnemyPlacementSpec> enemies,
        string? introBannerTextKey,
        string? introCueId)
    {
        WaveIndex = waveIndex;
        Enemies = enemies;
        IntroBannerTextKey = introBannerTextKey;
        IntroCueId = introCueId;
    }

    public int WaveIndex { get; }

    public IReadOnlyList<EncounterEnemyPlacementSpec> Enemies { get; }

    public string? IntroBannerTextKey { get; }

    public string? IntroCueId { get; }
}

/// <summary>Immutable pure-state condition evaluated by an EncounterDirector hook rule.</summary>
public abstract record EncounterConditionSpec;

public sealed record RoundAtLeastConditionSpec(int MinRound) : EncounterConditionSpec;

public sealed record HpRatioBelowConditionSpec(string? EnemyId, int ThresholdPercent) : EncounterConditionSpec;

public sealed record UnitHasTagConditionSpec(EncounterTargetScope TargetScope, string TagId) : EncounterConditionSpec;

public sealed record AliveEnemyCountAtMostConditionSpec(int MaxAliveEnemies) : EncounterConditionSpec;

public sealed record TargetEnemyDefeatedConditionSpec(string EnemyId) : EncounterConditionSpec;

public sealed record ActionUsesAbilityConditionSpec(string AbilityId) : EncounterConditionSpec;

public sealed record WaveIndexIsConditionSpec(int WaveIndex) : EncounterConditionSpec;

/// <summary>Immutable EncounterDirector rule action with explicit logic-vs-presentation discrimination.</summary>
public abstract record EncounterActionSpec
{
    public abstract EncounterActionKind Kind { get; }
}

/// <summary>Base record for deterministic battle state-mutating actions.</summary>
public abstract record EncounterLogicActionSpec : EncounterActionSpec
{
    public sealed override EncounterActionKind Kind => EncounterActionKind.Logic;
}

public sealed record ApplyEffectActionSpec(
    EncounterTargetScope TargetScope,
    string EffectId) : EncounterLogicActionSpec;

public sealed record RemoveEffectActionSpec(
    EncounterTargetScope TargetScope,
    string EffectId) : EncounterLogicActionSpec;

public sealed record GrantTagActionSpec(
    EncounterTargetScope TargetScope,
    string TagId) : EncounterLogicActionSpec;

public sealed record RemoveTagActionSpec(
    EncounterTargetScope TargetScope,
    string TagId) : EncounterLogicActionSpec;

public sealed record QueueAbilityActionSpec(
    string CasterEnemyId,
    string AbilityId,
    EncounterTargetScope TargetScope) : EncounterLogicActionSpec;

public sealed record SpawnReinforcementActionSpec(
    string EnemyId,
    int FormationSlot) : EncounterLogicActionSpec;

public sealed record GrantBonusItemActionSpec(
    string ItemId,
    int Quantity) : EncounterLogicActionSpec;

public sealed record SwapBonusLootPoolActionSpec(
    string LootPoolId) : EncounterLogicActionSpec;

public sealed record SwitchAiPolicyActionSpec(
    EncounterTargetScope TargetScope,
    string? EnemyId,
    string AiPolicyId) : EncounterLogicActionSpec;

public sealed record ForceBattleOutcomeActionSpec(
    EncounterForcedOutcome Outcome) : EncounterLogicActionSpec;

/// <summary>Base record for pure audiovisual presentation actions that do not alter battle state.</summary>
public abstract record EncounterPresentationActionSpec : EncounterActionSpec
{
    public sealed override EncounterActionKind Kind => EncounterActionKind.Presentation;
}

public sealed record PlayCueActionSpec(
    string CueId,
    EncounterTargetScope TargetScope) : EncounterPresentationActionSpec;

public sealed record ShowBannerTextActionSpec(
    string TextKey) : EncounterPresentationActionSpec;

public sealed record ChangeBgmActionSpec(
    string BgmCueId) : EncounterPresentationActionSpec;

public sealed record PlayBattleScriptActionSpec(
    string ScriptId,
    string? EntryNode) : EncounterPresentationActionSpec;

/// <summary>Immutable EncounterDirector rule projected for one deterministic battle hook.</summary>
public sealed class EncounterDirectorRuleSpec
{
    internal EncounterDirectorRuleSpec(
        string ruleId,
        EncounterHook hook,
        int priority,
        bool once,
        IReadOnlyList<EncounterConditionSpec> conditions,
        IReadOnlyList<EncounterActionSpec> actions,
        IReadOnlyList<EncounterLogicActionSpec> logicActions,
        IReadOnlyList<EncounterPresentationActionSpec> presentationActions)
    {
        RuleId = ruleId;
        Hook = hook;
        Priority = priority;
        Once = once;
        Conditions = conditions;
        Actions = actions;
        LogicActions = logicActions;
        PresentationActions = presentationActions;
    }

    public string RuleId { get; }

    public EncounterHook Hook { get; }

    public int Priority { get; }

    public bool Once { get; }

    public IReadOnlyList<EncounterConditionSpec> Conditions { get; }

    public IReadOnlyList<EncounterActionSpec> Actions { get; }

    public IReadOnlyList<EncounterLogicActionSpec> LogicActions { get; }

    public IReadOnlyList<EncounterPresentationActionSpec> PresentationActions { get; }
}

/// <summary>
/// Immutable, read-only Battle Encounter specification ready for Battle Setup construction
/// (no runtime battle execution or turn scheduling logic).
/// </summary>
public sealed class BattleEncounterSpec
{
    private static readonly IReadOnlyList<EncounterDirectorRuleSpec> EmptyRules =
        new ReadOnlyCollection<EncounterDirectorRuleSpec>(Array.Empty<EncounterDirectorRuleSpec>());

    private readonly IReadOnlyDictionary<EncounterHook, IReadOnlyList<EncounterDirectorRuleSpec>> _rulesByHook;

    internal BattleEncounterSpec(
        string encounterId,
        string nameKey,
        string descKey,
        bool canEscape,
        int recommendedLevel,
        string backdropResPath,
        string? bgmCueId,
        LootPoolSpec? bonusLootPool,
        IReadOnlyList<string> battlefieldRuleTags,
        IReadOnlyList<EncounterWaveSpec> waves,
        IReadOnlyList<EncounterDirectorRuleSpec> directorRules,
        Dictionary<EncounterHook, IReadOnlyList<EncounterDirectorRuleSpec>> rulesByHook)
    {
        EncounterId = encounterId;
        NameKey = nameKey;
        DescKey = descKey;
        CanEscape = canEscape;
        RecommendedLevel = recommendedLevel;
        BackdropResPath = backdropResPath;
        BgmCueId = bgmCueId;
        BonusLootPool = bonusLootPool;
        BattlefieldRuleTags = battlefieldRuleTags;
        Waves = waves;
        DirectorRules = directorRules;
        _rulesByHook = new ReadOnlyDictionary<EncounterHook, IReadOnlyList<EncounterDirectorRuleSpec>>(rulesByHook);
    }

    public string EncounterId { get; }

    public string NameKey { get; }

    public string DescKey { get; }

    public bool CanEscape { get; }

    public int RecommendedLevel { get; }

    public string BackdropResPath { get; }

    public string? BgmCueId { get; }

    public LootPoolSpec? BonusLootPool { get; }

    public IReadOnlyList<string> BattlefieldRuleTags { get; }

    public IReadOnlyList<EncounterWaveSpec> Waves { get; }

    public IReadOnlyList<EncounterDirectorRuleSpec> DirectorRules { get; }

    public IReadOnlyList<EncounterDirectorRuleSpec> GetRulesForHook(EncounterHook hook)
    {
        if (!Enum.IsDefined(hook))
        {
            throw new ArgumentOutOfRangeException(nameof(hook), hook, "Undefined EncounterHook value.");
        }

        return _rulesByHook.TryGetValue(hook, out IReadOnlyList<EncounterDirectorRuleSpec>? rules)
            ? rules
            : EmptyRules;
    }
}

/// <summary>Immutable, offline-validated catalog of projected AI policies, enemies, loot pools, and battle encounters.</summary>
public sealed class BattleEncounterCatalogSpec
{
    private readonly IReadOnlyDictionary<string, AiPolicySpec> _aiPolicies;
    private readonly IReadOnlyDictionary<string, LootPoolSpec> _lootPools;
    private readonly IReadOnlyDictionary<string, BattleEnemySpec> _enemies;
    private readonly IReadOnlyDictionary<string, BattleEncounterSpec> _encounters;

    internal BattleEncounterCatalogSpec(
        Dictionary<string, AiPolicySpec> aiPolicies,
        Dictionary<string, LootPoolSpec> lootPools,
        Dictionary<string, BattleEnemySpec> enemies,
        Dictionary<string, BattleEncounterSpec> encounters)
    {
        _aiPolicies = new ReadOnlyDictionary<string, AiPolicySpec>(aiPolicies);
        _lootPools = new ReadOnlyDictionary<string, LootPoolSpec>(lootPools);
        _enemies = new ReadOnlyDictionary<string, BattleEnemySpec>(enemies);
        _encounters = new ReadOnlyDictionary<string, BattleEncounterSpec>(encounters);

        AiPolicies = _aiPolicies;
        LootPools = _lootPools;
        Enemies = _enemies;
        Encounters = _encounters;
    }

    public IReadOnlyDictionary<string, AiPolicySpec> AiPolicies { get; }

    public IReadOnlyDictionary<string, LootPoolSpec> LootPools { get; }

    public IReadOnlyDictionary<string, BattleEnemySpec> Enemies { get; }

    public IReadOnlyDictionary<string, BattleEncounterSpec> Encounters { get; }

    public AiPolicySpec GetAiPolicy(string policyId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(policyId);

        if (_aiPolicies.TryGetValue(policyId, out AiPolicySpec? policy))
        {
            return policy;
        }

        throw new KeyNotFoundException($"AI policy '{policyId}' does not exist in battle.TbAiPolicy.");
    }

    public LootPoolSpec GetLootPool(string lootPoolId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(lootPoolId);

        if (_lootPools.TryGetValue(lootPoolId, out LootPoolSpec? pool))
        {
            return pool;
        }

        throw new KeyNotFoundException($"Loot pool '{lootPoolId}' does not exist in battle.TbLootPool.");
    }

    public BattleEnemySpec GetEnemy(string enemyId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(enemyId);

        if (_enemies.TryGetValue(enemyId, out BattleEnemySpec? enemy))
        {
            return enemy;
        }

        throw new KeyNotFoundException($"Enemy '{enemyId}' does not exist in battle.TbEnemy.");
    }

    public BattleEncounterSpec GetEncounter(string encounterId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(encounterId);

        if (_encounters.TryGetValue(encounterId, out BattleEncounterSpec? encounter))
        {
            return encounter;
        }

        throw new KeyNotFoundException($"Encounter '{encounterId}' does not exist in battle.TbEncounter.");
    }
}
