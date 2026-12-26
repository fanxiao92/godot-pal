namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable per-effect application outcome recorded when an activated ability applies one of its
/// declarative <see cref="AbilityDefinition.SelfEffects"/> or <see cref="AbilityDefinition.TargetEffects"/>.
/// </summary>
public readonly record struct AbilityEffectOutcome(string EffectId, EffectApplyResult Result)
{
    public bool IsSuccess => Result.IsSuccess;

    public bool IsFailure => Result.IsFailure;
}
