#nullable enable

namespace Pal.Gameplay.GAS.Godot;

/// <summary>
/// Canonical Layer-1 diagnostic codes emitted by <see cref="GasResourceValidator"/> for
/// Godot Resource structure, directory boundaries, and mapping errors.
/// Layer-2 static diagnostics preserve their original pure .NET codes from
/// <see cref="AttributeValidationCodes"/>, <see cref="GameplayTagValidationCodes"/>,
/// and <see cref="GasDefinitionValidationCodes"/>.
/// </summary>
public static class GasResourceValidationCodes
{
    public const string InvalidRootDirectory = "GAS_RES_INVALID_ROOT_DIRECTORY";
    public const string MissingRootDirectory = "GAS_RES_MISSING_ROOT_DIRECTORY";
    public const string MissingAttributeSet = "GAS_RES_MISSING_ATTRIBUTE_SET";
    public const string ResourceLoadFailed = "GAS_RES_LOAD_FAILED";
    public const string NullReference = "GAS_RES_NULL_REFERENCE";
    public const string ExternalEffectReference = "GAS_RES_EXTERNAL_EFFECT_REFERENCE";
    public const string InvalidResourceId = "GAS_RES_INVALID_ID";
    public const string DuplicateEffectId = "GAS_RES_DUPLICATE_EFFECT_ID";
    public const string DuplicateAbilityId = "GAS_RES_DUPLICATE_ABILITY_ID";
    public const string CyclicTagQuery = "GAS_RES_CYCLIC_TAG_QUERY";
    public const string InvalidTagQueryKind = "GAS_RES_INVALID_TAG_QUERY_KIND";
    public const string InvalidTagQueryMatchMode = "GAS_RES_INVALID_TAG_QUERY_MATCH_MODE";
    public const string InvalidTagQueryNotArity = "GAS_RES_INVALID_TAG_QUERY_NOT_ARITY";
    public const string InvalidEnumValue = "GAS_RES_INVALID_ENUM_VALUE";
    public const string NonFiniteNumber = "GAS_RES_NON_FINITE_NUMBER";
    public const string EmptyParameterKey = "GAS_RES_EMPTY_PARAMETER_KEY";
    public const string InvalidAttributeId = "GAS_RES_INVALID_ATTRIBUTE_ID";
}
