namespace Pal.Gameplay.GAS;

/// <summary>
/// AST node kind of an immutable <see cref="GameplayTagQuery"/> expression.
/// </summary>
public enum GameplayTagQueryKind
{
    AllTags = 0,
    AnyTags = 1,
    NoTags = 2,
    And = 3,
    Or = 4,
    Not = 5,
}