namespace Pal.Gameplay.GAS;

/// <summary>
/// Stable diagnostic codes emitted by <see cref="GasDefinitionRegistry.Validate"/>.
/// </summary>
public static class GasDefinitionValidationCodes
{
    public const string AttributeSchemaUnverified = "GAS_DEF_ATTRIBUTE_SCHEMA_UNVERIFIED";
    public const string UnknownAttribute = "GAS_DEF_UNKNOWN_ATTRIBUTE";
    public const string InvalidModifierSpec = "GAS_DEF_INVALID_MODIFIER_SPEC";
    public const string InvalidChangeSpec = "GAS_DEF_INVALID_CHANGE_SPEC";
    public const string InvalidDurationSteps = "GAS_DEF_INVALID_DURATION_STEPS";
    public const string InfiniteEffectHasDurationSteps = "GAS_DEF_INFINITE_EFFECT_HAS_DURATION_STEPS";
    public const string NonInstantEffectHasInstantChanges = "GAS_DEF_NON_INSTANT_HAS_INSTANT_CHANGES";
    public const string InstantEffectDisallowedField = "GAS_DEF_INSTANT_DISALLOWED_FIELD";
    public const string EmptyInstantEffect = "GAS_DEF_EMPTY_INSTANT_EFFECT";
    public const string InvalidPeriodSteps = "GAS_DEF_INVALID_PERIOD_STEPS";
    public const string EmptyPeriodicChanges = "GAS_DEF_EMPTY_PERIODIC_CHANGES";
    public const string InvalidMaxStacks = "GAS_DEF_INVALID_MAX_STACKS";
    public const string InvalidEffectReference = "GAS_DEF_INVALID_EFFECT_REFERENCE";
    public const string UnknownEffectReference = "GAS_DEF_UNKNOWN_EFFECT_REFERENCE";
    public const string CooldownEffectMustBeDuration = "GAS_DEF_COOLDOWN_MUST_BE_DURATION";
    public const string InvalidCostAttributeId = "GAS_DEF_INVALID_COST_ATTRIBUTE_ID";
    public const string InvalidCostAmount = "GAS_DEF_INVALID_COST_AMOUNT";
    public const string DuplicateCostAttribute = "GAS_DEF_DUPLICATE_COST_ATTRIBUTE";
}
