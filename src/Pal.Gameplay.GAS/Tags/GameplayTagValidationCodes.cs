namespace Pal.Gameplay.GAS;

/// <summary>
/// Stable diagnostic codes emitted by <see cref="GameplayTagCatalog"/> offline static validators.
/// </summary>
public static class GameplayTagValidationCodes
{
    public const string InvalidSyntax = "GAS_TAG_INVALID_SYNTAX";
    public const string InvalidTag = "GAS_TAG_INVALID";
    public const string DuplicateTag = "GAS_TAG_DUPLICATE";
    public const string UnknownTag = "GAS_TAG_UNKNOWN";
    public const string ImplicitParent = "GAS_TAG_IMPLICIT_PARENT";
    public const string ImplicitParentExactMatch = "GAS_TAG_IMPLICIT_PARENT_EXACT";
    public const string EmptyQueryNode = "GAS_TAG_QUERY_EMPTY_NODE";
    public const string CatalogUnverified = "GAS_TAG_CATALOG_UNVERIFIED";
}