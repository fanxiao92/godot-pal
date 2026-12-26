namespace Pal.Gameplay.GAS;

/// <summary>
/// Canonical diagnostic codes emitted by <see cref="AttributeSetValidator"/>.
/// </summary>
public static class AttributeValidationCodes
{
    public const string NullDefinition = "GAS_ATTR_NULL_DEFINITION";

    public const string InvalidAttributeId = "GAS_ATTR_INVALID_ID";

    public const string DuplicateAttributeId = "GAS_ATTR_DUPLICATE_ID";

    public const string NonFiniteValue = "GAS_ATTR_NON_FINITE_VALUE";

    public const string InvalidBounds = "GAS_ATTR_INVALID_BOUNDS";

    public const string InvalidMaxAttributeId = "GAS_ATTR_INVALID_MAX_ATTRIBUTE_ID";

    public const string MissingMaxAttribute = "GAS_ATTR_MISSING_MAX_ATTRIBUTE";

    public const string DependencyCycle = "GAS_ATTR_DEPENDENCY_CYCLE";
}