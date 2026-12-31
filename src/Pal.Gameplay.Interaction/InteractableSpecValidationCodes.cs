namespace Pal.Gameplay.Interaction;

/// <summary>
/// Stable diagnostic codes emitted by <see cref="InteractableSpecValidator"/>.
/// </summary>
public static class InteractableSpecValidationCodes
{
    public const string NullSpec = "INT_SPEC_NULL_SPEC";
    public const string InvalidInteractableId = "INT_SPEC_INVALID_INTERACTABLE_ID";
    public const string NullOption = "INT_SPEC_NULL_OPTION";
    public const string InvalidOptionId = "INT_SPEC_INVALID_OPTION_ID";
    public const string DuplicateOptionId = "INT_SPEC_DUPLICATE_OPTION_ID";
    public const string EmptyAllowedSources = "INT_SPEC_EMPTY_ALLOWED_SOURCES";
    public const string InvalidAllowedSources = "INT_SPEC_INVALID_ALLOWED_SOURCES";
    public const string InvalidCompletionMode = "INT_SPEC_INVALID_COMPLETION_MODE";
    public const string InvalidDefaultOptionId = "INT_SPEC_INVALID_DEFAULT_OPTION_ID";
    public const string UnknownDefaultOptionReference = "INT_SPEC_UNKNOWN_DEFAULT_OPTION_REFERENCE";
}