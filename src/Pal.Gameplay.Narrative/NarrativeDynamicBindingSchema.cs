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
        if (trimmed.Length < 2 || trimmed[0] != '$' || !IsValidVariableIdentifier(trimmed.AsSpan(1)))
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

    private static bool IsValidVariableIdentifier(ReadOnlySpan<char> name)
    {
        if (name.IsEmpty || !(char.IsLetter(name[0]) || name[0] == '_'))
        {
            return false;
        }

        for (var i = 1; i < name.Length; i++)
        {
            var c = name[i];
            if (!(char.IsLetterOrDigit(c) || c == '_'))
            {
                return false;
            }
        }

        return true;
    }
}
