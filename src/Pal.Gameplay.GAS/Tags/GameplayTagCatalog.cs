using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Optional, strictly instance-scoped immutable catalog of declared gameplay tags and
/// headless offline static validator for raw tag strings, <see cref="GameplayTag"/> collections,
/// and <see cref="GameplayTagQuery"/> ASTs. Contains zero global or static mutable state.
/// </summary>
public sealed class GameplayTagCatalog
{
    private readonly GameplayTag[] _declaredTags;
    private readonly Dictionary<GameplayTag, GameplayTag> _declaredLookup;
    private readonly HashSet<GameplayTag> _knownOrAncestorTags;

    public GameplayTagCatalog(IEnumerable<GameplayTag> declaredTags)
    {
        ArgumentNullException.ThrowIfNull(declaredTags);

        var report = BuildValidated(
            declaredTags,
            out _declaredTags,
            out _declaredLookup,
            out _knownOrAncestorTags);

        if (report.HasErrors)
        {
            throw new ArgumentException(FormatFirstError(report), nameof(declaredTags));
        }

        DeclaredTags = _declaredTags.Length == 0
            ? ReadOnlyCollection<GameplayTag>.Empty
            : Array.AsReadOnly(_declaredTags);
    }

    public GameplayTagCatalog(IEnumerable<string> declaredTags)
    {
        ArgumentNullException.ThrowIfNull(declaredTags);

        var report = BuildValidated(
            declaredTags,
            out _declaredTags,
            out _declaredLookup,
            out _knownOrAncestorTags);

        if (report.HasErrors)
        {
            throw new ArgumentException(FormatFirstError(report), nameof(declaredTags));
        }

        DeclaredTags = _declaredTags.Length == 0
            ? ReadOnlyCollection<GameplayTag>.Empty
            : Array.AsReadOnly(_declaredTags);
    }

    private GameplayTagCatalog(
        GameplayTag[] declaredTags,
        Dictionary<GameplayTag, GameplayTag> declaredLookup,
        HashSet<GameplayTag> knownOrAncestorTags)
    {
        _declaredTags = declaredTags;
        _declaredLookup = declaredLookup;
        _knownOrAncestorTags = knownOrAncestorTags;
        DeclaredTags = declaredTags.Length == 0
            ? ReadOnlyCollection<GameplayTag>.Empty
            : Array.AsReadOnly(declaredTags);
    }

    public int Count => _declaredTags.Length;

    public IReadOnlyList<GameplayTag> DeclaredTags { get; }

    public bool Contains(GameplayTag tag)
        => tag.IsValid && _declaredLookup.ContainsKey(tag);

    public bool Contains(string? rawTag)
        => GameplayTag.TryParse(rawTag, out var tag) && _declaredLookup.ContainsKey(tag);

    public bool IsKnownOrAncestor(GameplayTag tag)
        => tag.IsValid && _knownOrAncestorTags.Contains(tag);

    public bool TryGetCanonicalTag(GameplayTag tag, out GameplayTag canonicalTag)
    {
        if (!tag.IsValid)
        {
            canonicalTag = default;
            return false;
        }

        return _declaredLookup.TryGetValue(tag, out canonicalTag);
    }

    public GasValidationReport ValidateTag(GameplayTag tag)
        => GameplayTagCatalog.ValidateTag(tag, this);

    public GasValidationReport ValidateTag(string? rawTag)
        => GameplayTagCatalog.ValidateTag(rawTag, this);

    public GasValidationReport ValidateTags(IEnumerable<GameplayTag> tags)
        => GameplayTagCatalog.ValidateTags(tags, this);

    public GasValidationReport ValidateTags(IEnumerable<string?> rawTags)
        => GameplayTagCatalog.ValidateTags(rawTags, this);

    public GasValidationReport ValidateQuery(GameplayTagQuery query)
        => GameplayTagCatalog.ValidateQuery(query, this);

    public static GasValidationReport ValidateDeclarations(IEnumerable<GameplayTag> declaredTags)
    {
        ArgumentNullException.ThrowIfNull(declaredTags);
        return BuildValidated(declaredTags, out _, out _, out _);
    }

    public static GasValidationReport ValidateDeclarations(IEnumerable<string?> rawDeclaredTags)
    {
        ArgumentNullException.ThrowIfNull(rawDeclaredTags);
        return BuildValidated(rawDeclaredTags, out _, out _, out _);
    }

    public static bool TryCreate(
        IEnumerable<GameplayTag> declaredTags,
        out GameplayTagCatalog? catalog,
        out GasValidationReport report)
    {
        ArgumentNullException.ThrowIfNull(declaredTags);

        report = BuildValidated(declaredTags, out var tags, out var lookup, out var known);
        if (report.HasErrors)
        {
            catalog = null;
            return false;
        }

        catalog = new GameplayTagCatalog(tags, lookup, known);
        return true;
    }

    public static bool TryCreate(
        IEnumerable<string?> rawDeclaredTags,
        out GameplayTagCatalog? catalog,
        out GasValidationReport report)
    {
        ArgumentNullException.ThrowIfNull(rawDeclaredTags);

        report = BuildValidated(rawDeclaredTags, out var tags, out var lookup, out var known);
        if (report.HasErrors)
        {
            catalog = null;
            return false;
        }

        catalog = new GameplayTagCatalog(tags, lookup, known);
        return true;
    }

    public static GasValidationReport ValidateTag(GameplayTag tag, GameplayTagCatalog? catalog = null)
    {
        var diagnostics = new List<GasValidationDiagnostic>();
        ValidateTagEntry(tag, "tag", catalog, diagnostics);
        return FinalizeReport(diagnostics, catalog);
    }

    public static GasValidationReport ValidateTag(string? rawTag, GameplayTagCatalog? catalog = null)
    {
        var diagnostics = new List<GasValidationDiagnostic>();
        ValidateRawTagEntry(rawTag, "tag", catalog, diagnostics);
        return FinalizeReport(diagnostics, catalog);
    }

    public static GasValidationReport ValidateTags(
        IEnumerable<GameplayTag> tags,
        GameplayTagCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(tags);

        var diagnostics = new List<GasValidationDiagnostic>();
        var index = 0;
        foreach (var tag in tags)
        {
            ValidateTagEntry(tag, $"tags[{index}]", catalog, diagnostics);
            index++;
        }

        return FinalizeReport(diagnostics, catalog);
    }

    public static GasValidationReport ValidateTags(
        IEnumerable<string?> rawTags,
        GameplayTagCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(rawTags);

        var diagnostics = new List<GasValidationDiagnostic>();
        var index = 0;
        foreach (var rawTag in rawTags)
        {
            ValidateRawTagEntry(rawTag, $"tags[{index}]", catalog, diagnostics);
            index++;
        }

        return FinalizeReport(diagnostics, catalog);
    }

    public static GasValidationReport ValidateQuery(
        GameplayTagQuery query,
        GameplayTagCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(query);

        var diagnostics = new List<GasValidationDiagnostic>();
        ValidateQueryNode(query, FormatNodeSegment(query), catalog, diagnostics);
        return FinalizeReport(diagnostics, catalog);
    }

    private static void ValidateRawTagEntry(
        string? rawTag,
        string fallbackTargetId,
        GameplayTagCatalog? catalog,
        List<GasValidationDiagnostic> diagnostics)
    {
        if (!GameplayTag.TryParse(rawTag, out var parsed))
        {
            var display = FormatRawTagForMessage(rawTag);
            diagnostics.Add(new GasValidationDiagnostic(
                GasValidationSeverity.Error,
                GameplayTagValidationCodes.InvalidSyntax,
                fallbackTargetId,
                $"Tag string {display} is not a valid GameplayTag."));
            return;
        }

        ValidateTagEntry(parsed, fallbackTargetId, catalog, diagnostics);
    }

    private static void ValidateTagEntry(
        GameplayTag tag,
        string fallbackTargetId,
        GameplayTagCatalog? catalog,
        List<GasValidationDiagnostic> diagnostics)
    {
        if (!tag.IsValid)
        {
            diagnostics.Add(new GasValidationDiagnostic(
                GasValidationSeverity.Error,
                GameplayTagValidationCodes.InvalidTag,
                fallbackTargetId,
                "GameplayTag value is invalid (uninitialized/default)."));
            return;
        }

        if (catalog is null)
        {
            return;
        }

        if (catalog.Contains(tag))
        {
            return;
        }

        if (catalog.IsKnownOrAncestor(tag))
        {
            diagnostics.Add(new GasValidationDiagnostic(
                GasValidationSeverity.Warning,
                GameplayTagValidationCodes.ImplicitParent,
                tag.Value,
                $"GameplayTag '{tag.Value}' is not explicitly declared in the catalog; it only exists as an implicit ancestor of declared child tags."));
            return;
        }

        diagnostics.Add(new GasValidationDiagnostic(
            GasValidationSeverity.Error,
            GameplayTagValidationCodes.UnknownTag,
            tag.Value,
            $"GameplayTag '{tag.Value}' is not declared in the supplied GameplayTagCatalog."));
    }

    private static void ValidateQueryNode(
        GameplayTagQuery node,
        string nodePath,
        GameplayTagCatalog? catalog,
        List<GasValidationDiagnostic> diagnostics)
    {
        switch (node.Kind)
        {
            case GameplayTagQueryKind.AllTags:
            case GameplayTagQueryKind.AnyTags:
            case GameplayTagQueryKind.NoTags:
            {
                var tags = node.TagsSpan;
                if (tags.Length == 0)
                {
                    diagnostics.Add(new GasValidationDiagnostic(
                        GasValidationSeverity.Warning,
                        GameplayTagValidationCodes.EmptyQueryNode,
                        nodePath,
                        $"Query leaf '{nodePath}' has no tags."));
                    return;
                }

                for (var i = 0; i < tags.Length; i++)
                {
                    var tag = tags[i];
                    var itemPath = $"{nodePath}[{i}]";
                    if (!tag.IsValid)
                    {
                        diagnostics.Add(new GasValidationDiagnostic(
                            GasValidationSeverity.Error,
                            GameplayTagValidationCodes.InvalidTag,
                            itemPath,
                            $"Query leaf '{itemPath}' references an invalid (default) GameplayTag."));
                        continue;
                    }

                    if (catalog is null || catalog.Contains(tag))
                    {
                        continue;
                    }

                    if (catalog.IsKnownOrAncestor(tag))
                    {
                        if (node.MatchMode == GameplayTagMatchMode.Exact)
                        {
                            diagnostics.Add(new GasValidationDiagnostic(
                                GasValidationSeverity.Warning,
                                GameplayTagValidationCodes.ImplicitParentExactMatch,
                                $"{itemPath}:{tag.Value}",
                                $"Exact-match query leaf '{itemPath}' references undeclared implicit parent tag '{tag.Value}'."));
                        }

                        continue;
                    }

                    diagnostics.Add(new GasValidationDiagnostic(
                        GasValidationSeverity.Error,
                        GameplayTagValidationCodes.UnknownTag,
                        $"{itemPath}:{tag.Value}",
                        $"Query leaf '{itemPath}' references unknown tag '{tag.Value}' not declared in the supplied GameplayTagCatalog."));
                }

                break;
            }

            case GameplayTagQueryKind.And:
            case GameplayTagQueryKind.Or:
            {
                var children = node.ChildrenSpan;
                if (children.Length == 0)
                {
                    diagnostics.Add(new GasValidationDiagnostic(
                        GasValidationSeverity.Warning,
                        GameplayTagValidationCodes.EmptyQueryNode,
                        nodePath,
                        $"Composite query node '{nodePath}' has no child conditions."));
                    return;
                }

                for (var i = 0; i < children.Length; i++)
                {
                    var child = children[i];
                    var childPath = $"{nodePath}[{i}].{FormatNodeSegment(child)}";
                    ValidateQueryNode(child, childPath, catalog, diagnostics);
                }

                break;
            }

            case GameplayTagQueryKind.Not:
            {
                var operand = node.ChildrenSpan[0];
                var operandPath = $"{nodePath}.{FormatNodeSegment(operand)}";
                ValidateQueryNode(operand, operandPath, catalog, diagnostics);
                break;
            }
        }
    }

    private static string FormatNodeSegment(GameplayTagQuery node)
        => node.Kind is GameplayTagQueryKind.AllTags or GameplayTagQueryKind.AnyTags or GameplayTagQueryKind.NoTags
           && node.MatchMode == GameplayTagMatchMode.Exact
            ? $"{node.Kind}[Exact]"
            : node.Kind.ToString();

    private static GasValidationReport FinalizeReport(
        List<GasValidationDiagnostic> diagnostics,
        GameplayTagCatalog? catalog)
    {
        if (catalog is null)
        {
            diagnostics.Add(new GasValidationDiagnostic(
                GasValidationSeverity.Info,
                GameplayTagValidationCodes.CatalogUnverified,
                "GameplayTagCatalog",
                "No GameplayTagCatalog was supplied; syntax and structure were validated, but tag registration was not verified."));
            return new GasValidationReport(diagnostics, isUnverified: true);
        }

        return new GasValidationReport(diagnostics, isUnverified: false);
    }

    private delegate bool DeclarationResolver<in T>(
        T input,
        int index,
        out GameplayTag tag,
        out GasValidationDiagnostic? errorDiagnostic);

    private static GasValidationReport BuildValidated(
        IEnumerable<GameplayTag> declaredTags,
        out GameplayTag[] tags,
        out Dictionary<GameplayTag, GameplayTag> lookup,
        out HashSet<GameplayTag> knownOrAncestors)
        => BuildValidatedCore(declaredTags, TryResolveDeclaredTag, out tags, out lookup, out knownOrAncestors);

    private static GasValidationReport BuildValidated(
        IEnumerable<string?> rawDeclaredTags,
        out GameplayTag[] tags,
        out Dictionary<GameplayTag, GameplayTag> lookup,
        out HashSet<GameplayTag> knownOrAncestors)
        => BuildValidatedCore(rawDeclaredTags, TryResolveRawDeclaredTag, out tags, out lookup, out knownOrAncestors);

    private static GasValidationReport BuildValidatedCore<T>(
        IEnumerable<T> declaredTags,
        DeclarationResolver<T> resolveTag,
        out GameplayTag[] tags,
        out Dictionary<GameplayTag, GameplayTag> lookup,
        out HashSet<GameplayTag> knownOrAncestors)
    {
        var diagnostics = new List<GasValidationDiagnostic>();
        var list = new List<GameplayTag>();
        lookup = new Dictionary<GameplayTag, GameplayTag>();
        knownOrAncestors = new HashSet<GameplayTag>();

        var index = 0;
        foreach (var entry in declaredTags)
        {
            if (!resolveTag(entry, index, out var tag, out var errorDiagnostic))
            {
                diagnostics.Add(errorDiagnostic!);
            }
            else if (lookup.TryGetValue(tag, out var existing))
            {
                diagnostics.Add(new GasValidationDiagnostic(
                    GasValidationSeverity.Error,
                    GameplayTagValidationCodes.DuplicateTag,
                    tag.Value,
                    $"Duplicate GameplayTag declaration '{tag.Value}' conflicts with earlier declaration '{existing.Value}'."));
            }
            else
            {
                list.Add(tag);
                lookup.Add(tag, tag);
                AddHierarchy(knownOrAncestors, tag);
            }

            index++;
        }

        tags = list.Count == 0 ? [] : list.ToArray();
        return new GasValidationReport(diagnostics, isUnverified: false);
    }

    private static bool TryResolveDeclaredTag(
        GameplayTag input,
        int index,
        out GameplayTag tag,
        out GasValidationDiagnostic? errorDiagnostic)
    {
        if (input.IsValid)
        {
            tag = input;
            errorDiagnostic = null;
            return true;
        }

        tag = default;
        errorDiagnostic = new GasValidationDiagnostic(
            GasValidationSeverity.Error,
            GameplayTagValidationCodes.InvalidTag,
            $"declaredTags[{index}]",
            $"Catalog declaration at index {index} is an invalid (default) GameplayTag.");
        return false;
    }

    private static bool TryResolveRawDeclaredTag(
        string? rawTag,
        int index,
        out GameplayTag tag,
        out GasValidationDiagnostic? errorDiagnostic)
    {
        if (GameplayTag.TryParse(rawTag, out tag))
        {
            errorDiagnostic = null;
            return true;
        }

        errorDiagnostic = new GasValidationDiagnostic(
            GasValidationSeverity.Error,
            GameplayTagValidationCodes.InvalidSyntax,
            $"declaredTags[{index}]",
            $"Catalog declaration at index {index} ({FormatRawTagForMessage(rawTag)}) is not a valid GameplayTag.");
        return false;
    }

    private static void AddHierarchy(HashSet<GameplayTag> knownOrAncestors, GameplayTag tag)
    {
        var hierarchy = tag.HierarchySpan;
        for (var i = 0; i < hierarchy.Length; i++)
        {
            knownOrAncestors.Add(hierarchy[i]);
        }
    }

    private static string FormatRawTagForMessage(string? rawTag)
        => rawTag is null ? "<null>" : $"'{rawTag}'";

    private static string FormatFirstError(GasValidationReport report)
    {
        for (var i = 0; i < report.Diagnostics.Count; i++)
        {
            if (report.Diagnostics[i].Severity == GasValidationSeverity.Error)
            {
                return report.Diagnostics[i].Message;
            }
        }

        return "Invalid GameplayTagCatalog declarations.";
    }
}