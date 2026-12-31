namespace Pal.Gameplay.Narrative;

/// <summary>
/// Shared internal syntax and protocol constants/helpers used across compilation, static validation,
/// metadata export, and runtime command/binding resolution.
/// </summary>
internal static class NarrativeSyntaxHelpers
{
    public const string TitleHeaderKey = "title";
    public const string ContextHeaderKey = "context";
    public const string TagsHeaderKey = "tags";
    public const string WhenHeaderKey = "when";
    public const string UnskippableTag = "unskippable";

    public static bool IsValidVariableReference(string token)
    {
        if (string.IsNullOrEmpty(token) || token.Length < 2 || token[0] != '$')
        {
            return false;
        }

        return IsValidVariableIdentifier(token.AsSpan(1));
    }

    public static bool IsValidVariableIdentifier(ReadOnlySpan<char> name)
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

    public static char UnescapeChar(char escaped) => escaped switch
    {
        'n' => '\n',
        'r' => '\r',
        't' => '\t',
        '"' => '"',
        '\\' => '\\',
        _ => escaped,
    };
}
