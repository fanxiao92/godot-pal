using Pal.Gameplay.TableData;
using Pal.Gameplay.TableData.Generated.battle;

namespace Pal.Rpg.Battle.AI;

/// <summary>
/// Immutable configuration options for <see cref="DeterministicBattleAiProvider"/>.
/// All thresholds and weights use pure integer values for cross-platform determinism.
/// </summary>
public sealed class DeterministicBattleAiOptions
{
    public static AiPolicySpec DefaultFallbackPolicy { get; } = new(
        "ai.builtin.default_basic",
        "ai.builtin.default_basic.name",
        AiArchetype.BasicAttackOnly,
        AiTargetPreference.LowestHp);

    public static AiPolicySpec DefaultPartyAutoPolicy { get; } = new(
        "ai.builtin.default_party_auto",
        "ai.builtin.default_party_auto.name",
        AiArchetype.PriorityRule,
        AiTargetPreference.LowestHp);

    public static DeterministicBattleAiOptions Default { get; } = new();

    /// <summary>Fallback policy when an actor has no ActiveAiPolicyId or an unresolved policy ID.</summary>
    public AiPolicySpec FallbackPolicy { get; init; } = DefaultFallbackPolicy;

    /// <summary>HP percentage threshold (0..100, inclusive) at which PriorityRule triggers healing.</summary>
    public int PriorityHealThresholdPercent { get; init; } = 50;

    /// <summary>HP percentage threshold (0..100, inclusive) at which BossScripted triggers emergency self-heal.</summary>
    public int BossEmergencyHealThresholdPercent { get; init; } = 40;

    /// <summary>HP percentage threshold (0..100, exclusive) below which WeightedAbility / BossScripted consider non-emergency healing.</summary>
    public int RoutineHealCeilingPercent { get; init; } = 75;

    /// <summary>Positive integer weight assigned to basic attack in <see cref="AiArchetype.WeightedAbility"/> when usable abilities exist.</summary>
    public int WeightedBasicAttackWeight { get; init; } = 35;

    /// <summary>Optional flag allowing party units using this provider to consume available healing items when injured.</summary>
    public bool AllowPartyHealingItemUsage { get; init; }

    /// <summary>HP percentage threshold (0..100, inclusive) at which auto-party consumes a healing item if enabled.</summary>
    public int PartyItemHealThresholdPercent { get; init; } = 45;
}
