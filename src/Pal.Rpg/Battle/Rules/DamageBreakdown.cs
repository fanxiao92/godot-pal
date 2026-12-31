namespace Pal.Rpg.Battle.Rules;

/// <summary>Physical vs magical damage pipeline classification.</summary>
public enum BattleDamageKind
{
    Physical = 0,
    Magical = 1,
}

/// <summary>Canonical Release 2.0 battle elemental and poison damage dimensions.</summary>
public enum BattleElement
{
    None = 0,
    Wind = 1,
    Thunder = 2,
    Water = 3,
    Fire = 4,
    Earth = 5,
    Poison = 6,
}

/// <summary>Immutable integer basis-point configuration for battle combat formulas.</summary>
public sealed record BattleFormulaOptions
{
    public static BattleFormulaOptions Default { get; } = new();

    public int BaseHitChanceBps { get; init; } = 9_500;

    public int MinHitChanceBps { get; init; } = 5_000;

    public int SpeedHitFactorBps { get; init; } = 50;

    public int BaseCritChanceBps { get; init; } = 500;

    public int SpeedCritFactorBps { get; init; } = 25;

    public int CritMultiplierBps { get; init; } = 15_000;

    public int VarianceMinBps { get; init; } = 9_500;

    public int VarianceMaxBps { get; init; } = 10_500;

    public int DefendMultiplierBps { get; init; } = 5_000;

    public int WeaknessMultiplierBps { get; init; } = 15_000;

    public int TagResistMultiplierBps { get; init; } = 5_000;

    public int HealMagScaleBps { get; init; } = 5_000;

    public int BaseEscapeChanceBps { get; init; } = 5_000;

    public int EscapeStatFactorBps { get; init; } = 150;

    public int MinEscapeChanceBps { get; init; } = 1_000;

    public int MaxEscapeChanceBps { get; init; } = 9_500;
}

/// <summary>Immutable input bundle for deterministic integer basis-point damage resolution.</summary>
public readonly record struct BattleDamageRequest(
    BattleDamageKind DamageKind,
    BattleElement Element,
    int AttackerPower,
    int SkillBasePower,
    int AttackerSpd,
    int DefenderDefense,
    int DefenderSpd,
    int ElementResistancePercent,
    bool HasElementImmuneTag,
    bool HasElementWeaknessTag,
    bool HasElementResistTag,
    bool TargetIsDefending);

/// <summary>Immutable, fully inspectable integer breakdown of a single resolved hit or miss.</summary>
public sealed record DamageBreakdown(
    BattleDamageKind DamageKind,
    BattleElement Element,
    int AttackerPower,
    int SkillBasePower,
    int DefenderDefense,
    int BaseDamage,
    int HitChanceBps,
    int HitRollBps,
    bool IsHit,
    int CritChanceBps,
    int CritRollBps,
    bool IsCritical,
    int CritMultiplierBps,
    int VarianceBps,
    int AttributeResistancePercent,
    int AttributeResistanceMultiplierBps,
    int TagElementOverrideBps,
    int CombinedElementMultiplierBps,
    bool IsImmune,
    bool TargetWasDefending,
    int DefendMultiplierBps,
    int FinalDamage);

/// <summary>Immutable result of a deterministic battle escape attempt.</summary>
public sealed record BattleEscapeResult(
    bool Succeeded,
    int ChanceBps,
    int RollBps,
    string? FailureReason);
