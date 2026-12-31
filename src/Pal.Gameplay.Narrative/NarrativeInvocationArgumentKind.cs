namespace Pal.Gameplay.Narrative;

/// <summary>
/// Syntactic kind of an argument extracted from a Yarn command or query invocation.
/// </summary>
public enum NarrativeInvocationArgumentKind
{
    BoolLiteral = 0,
    IntLiteral = 1,
    FloatLiteral = 2,
    StringLiteral = 3,
    DynamicBinding = 4,
    Expression = 5,
}
