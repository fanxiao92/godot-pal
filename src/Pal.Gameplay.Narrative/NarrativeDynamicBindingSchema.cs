namespace Pal.Gameplay.Narrative;

/// <summary>
/// Immutable schema contract for a built-in runtime-resolved dynamic binding variable
/// (for example <c>$self</c> or <c>$party_leader</c>) with a declared static type.
/// </summary>
public sealed record NarrativeDynamicBindingSchema
{
    public NarrativeDynamicBindingSchema(string variableName, NarrativeValueType valueType)
    {
        if (string.IsNullOrWhiteSpace(variableName))
        {
            throw new ArgumentException("Dynamic binding variable name cannot be null or whitespace.", nameof(variableName));
        }

        var trimmed = variableName.Trim();
        if (!NarrativeSyntaxHelpers.IsValidVariableReference(trimmed))
        {
            throw new ArgumentException(
                $"Dynamic binding variable name '{variableName}' must start with '$' followed by a valid identifier.",
                nameof(variableName));
        }

        if (!valueType.IsValid)
        {
            throw new ArgumentException("Dynamic binding value type must be valid.", nameof(valueType));
        }

        VariableName = trimmed;
        ValueType = valueType;
    }

    public string VariableName { get; }

    public NarrativeValueType ValueType { get; }
}
