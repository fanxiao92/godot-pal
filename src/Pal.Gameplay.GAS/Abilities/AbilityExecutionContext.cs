namespace Pal.Gameplay.GAS;

/// <summary>
/// Read-only execution context delivered synchronously to a game-side
/// <see cref="AbilityExecutionCallback"/> or <see cref="IAbilityExecutionHandler"/> after an
/// ability crosses its commit boundary.
/// </summary>
public sealed class AbilityExecutionContext
{
    public AbilityExecutionContext(
        AbilityDefinition ability,
        GrantSource executionSource,
        AbilityActivationContext activationContext,
        GameplayTagSet casterTags,
        AttributeSet casterAttributes,
        AbilitySystem? caster = null,
        EffectContainer? casterEffects = null)
    {
        ArgumentNullException.ThrowIfNull(ability);
        ArgumentNullException.ThrowIfNull(activationContext);
        ArgumentNullException.ThrowIfNull(casterTags);
        ArgumentNullException.ThrowIfNull(casterAttributes);

        if (!executionSource.IsValid)
        {
            throw new ArgumentException(
                "Execution source must be a valid GrantSource.",
                nameof(executionSource));
        }

        Ability = ability;
        ExecutionSource = executionSource;
        ActivationContext = activationContext;
        CasterTags = casterTags;
        CasterAttributes = casterAttributes;
        Caster = caster;
        CasterEffects = casterEffects ?? caster?.Effects;
    }

    public AbilityDefinition Ability { get; }

    public GrantSource ExecutionSource { get; }

    public AbilityActivationContext ActivationContext { get; }

    public GameplayTagSet CasterTags { get; }

    public AttributeSet CasterAttributes { get; }

    public AbilitySystem? Caster { get; }

    public EffectContainer? CasterEffects { get; }

    public IReadOnlyList<AbilitySystem> Targets => ActivationContext.Targets;

    public IReadOnlyDictionary<string, double> Parameters => ActivationContext.Parameters;

    public object? UserContext => ActivationContext.UserContext;
}
