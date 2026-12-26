using System.Collections.ObjectModel;
using System.Text;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable pure-data boolean expression AST evaluated against <see cref="GameplayTagSet"/> instances.
/// Supports leaf conditions (<see cref="GameplayTagQueryKind.AllTags"/>, <see cref="GameplayTagQueryKind.AnyTags"/>,
/// <see cref="GameplayTagQueryKind.NoTags"/>) with independent hierarchical or exact matching per node,
/// and boolean combinators (<see cref="GameplayTagQueryKind.And"/>, <see cref="GameplayTagQueryKind.Or"/>,
/// <see cref="GameplayTagQueryKind.Not"/>). Prebuilt instances are allocation-free on evaluation and safely
/// reusable across multiple tag sets and turns.
/// </summary>
public sealed class GameplayTagQuery : IEquatable<GameplayTagQuery>
{
    private readonly GameplayTag[] _tags;
    private readonly GameplayTagQuery[] _children;
    private readonly int _hashCode;

    private GameplayTagQuery(
        GameplayTagQueryKind kind,
        GameplayTagMatchMode matchMode,
        GameplayTag[] tags,
        GameplayTagQuery[] children)
    {
        Kind = kind;
        MatchMode = matchMode;
        _tags = tags;
        _children = children;
        Tags = tags.Length == 0 ? ReadOnlyCollection<GameplayTag>.Empty : Array.AsReadOnly(tags);
        Children = children.Length == 0 ? ReadOnlyCollection<GameplayTagQuery>.Empty : Array.AsReadOnly(children);
        _hashCode = ComputeHashCode(kind, matchMode, tags, children);
    }

    public GameplayTagQueryKind Kind { get; }

    public GameplayTagMatchMode MatchMode { get; }

    public IReadOnlyList<GameplayTag> Tags { get; }

    public IReadOnlyList<GameplayTagQuery> Children { get; }

    internal ReadOnlySpan<GameplayTag> TagsSpan => _tags;

    internal ReadOnlySpan<GameplayTagQuery> ChildrenSpan => _children;

    public static GameplayTagQuery AllTags(params GameplayTag[] tags)
        => CreateLeaf(GameplayTagQueryKind.AllTags, GameplayTagMatchMode.Hierarchical, tags);

    public static GameplayTagQuery AllTags(GameplayTagMatchMode matchMode, params GameplayTag[] tags)
        => CreateLeaf(GameplayTagQueryKind.AllTags, matchMode, tags);

    public static GameplayTagQuery AllTags(
        IEnumerable<GameplayTag> tags,
        GameplayTagMatchMode matchMode = GameplayTagMatchMode.Hierarchical)
        => CreateLeaf(GameplayTagQueryKind.AllTags, matchMode, tags);

    public static GameplayTagQuery AllTagsExact(params GameplayTag[] tags)
        => CreateLeaf(GameplayTagQueryKind.AllTags, GameplayTagMatchMode.Exact, tags);

    public static GameplayTagQuery AllTagsExact(IEnumerable<GameplayTag> tags)
        => CreateLeaf(GameplayTagQueryKind.AllTags, GameplayTagMatchMode.Exact, tags);

    public static GameplayTagQuery AnyTags(params GameplayTag[] tags)
        => CreateLeaf(GameplayTagQueryKind.AnyTags, GameplayTagMatchMode.Hierarchical, tags);

    public static GameplayTagQuery AnyTags(GameplayTagMatchMode matchMode, params GameplayTag[] tags)
        => CreateLeaf(GameplayTagQueryKind.AnyTags, matchMode, tags);

    public static GameplayTagQuery AnyTags(
        IEnumerable<GameplayTag> tags,
        GameplayTagMatchMode matchMode = GameplayTagMatchMode.Hierarchical)
        => CreateLeaf(GameplayTagQueryKind.AnyTags, matchMode, tags);

    public static GameplayTagQuery AnyTagsExact(params GameplayTag[] tags)
        => CreateLeaf(GameplayTagQueryKind.AnyTags, GameplayTagMatchMode.Exact, tags);

    public static GameplayTagQuery AnyTagsExact(IEnumerable<GameplayTag> tags)
        => CreateLeaf(GameplayTagQueryKind.AnyTags, GameplayTagMatchMode.Exact, tags);

    public static GameplayTagQuery NoTags(params GameplayTag[] tags)
        => CreateLeaf(GameplayTagQueryKind.NoTags, GameplayTagMatchMode.Hierarchical, tags);

    public static GameplayTagQuery NoTags(GameplayTagMatchMode matchMode, params GameplayTag[] tags)
        => CreateLeaf(GameplayTagQueryKind.NoTags, matchMode, tags);

    public static GameplayTagQuery NoTags(
        IEnumerable<GameplayTag> tags,
        GameplayTagMatchMode matchMode = GameplayTagMatchMode.Hierarchical)
        => CreateLeaf(GameplayTagQueryKind.NoTags, matchMode, tags);

    public static GameplayTagQuery NoTagsExact(params GameplayTag[] tags)
        => CreateLeaf(GameplayTagQueryKind.NoTags, GameplayTagMatchMode.Exact, tags);

    public static GameplayTagQuery NoTagsExact(IEnumerable<GameplayTag> tags)
        => CreateLeaf(GameplayTagQueryKind.NoTags, GameplayTagMatchMode.Exact, tags);

    public static GameplayTagQuery And(params GameplayTagQuery[] children)
        => CreateComposite(GameplayTagQueryKind.And, children);

    public static GameplayTagQuery And(IEnumerable<GameplayTagQuery> children)
        => CreateComposite(GameplayTagQueryKind.And, children);

    public static GameplayTagQuery Or(params GameplayTagQuery[] children)
        => CreateComposite(GameplayTagQueryKind.Or, children);

    public static GameplayTagQuery Or(IEnumerable<GameplayTagQuery> children)
        => CreateComposite(GameplayTagQueryKind.Or, children);

    public static GameplayTagQuery Not(GameplayTagQuery operand)
    {
        ArgumentNullException.ThrowIfNull(operand);
        return new GameplayTagQuery(
            GameplayTagQueryKind.Not,
            GameplayTagMatchMode.Hierarchical,
            [],
            [operand]);
    }

    public bool Matches(GameplayTagSet tagSet)
    {
        ArgumentNullException.ThrowIfNull(tagSet);
        return EvaluateCore(tagSet);
    }

    public bool MatchesTags(ReadOnlySpan<GameplayTag> tags)
        => EvaluateCore(tags);

    public bool MatchesTags(IEnumerable<GameplayTag> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);

        if (tags is GameplayTag[] array)
        {
            return EvaluateCore(array.AsSpan());
        }

        if (tags is IReadOnlyList<GameplayTag> list)
        {
            return EvaluateCore(list);
        }

        var copy = CopyTags(tags);
        return EvaluateCore(copy.AsSpan());
    }

    public bool Equals(GameplayTagQuery? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (_hashCode != other._hashCode
            || Kind != other.Kind
            || MatchMode != other.MatchMode
            || _tags.Length != other._tags.Length
            || _children.Length != other._children.Length)
        {
            return false;
        }

        for (var i = 0; i < _tags.Length; i++)
        {
            if (!_tags[i].Equals(other._tags[i]))
            {
                return false;
            }
        }

        for (var i = 0; i < _children.Length; i++)
        {
            if (!_children[i].Equals(other._children[i]))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is GameplayTagQuery other && Equals(other);

    public override int GetHashCode() => _hashCode;

    public override string ToString()
    {
        var sb = new StringBuilder();
        AppendExpression(sb);
        return sb.ToString();
    }

    private bool EvaluateCore(GameplayTagSet tagSet)
    {
        switch (Kind)
        {
            case GameplayTagQueryKind.AllTags:
                return MatchMode == GameplayTagMatchMode.Exact
                    ? tagSet.HasAllExact(_tags)
                    : tagSet.HasAll(_tags);

            case GameplayTagQueryKind.AnyTags:
                return MatchMode == GameplayTagMatchMode.Exact
                    ? tagSet.HasAnyExact(_tags)
                    : tagSet.HasAny(_tags);

            case GameplayTagQueryKind.NoTags:
                return MatchMode == GameplayTagMatchMode.Exact
                    ? tagSet.HasNoneExact(_tags)
                    : tagSet.HasNone(_tags);

            case GameplayTagQueryKind.And:
                for (var i = 0; i < _children.Length; i++)
                {
                    if (!_children[i].EvaluateCore(tagSet))
                    {
                        return false;
                    }
                }

                return true;

            case GameplayTagQueryKind.Or:
                for (var i = 0; i < _children.Length; i++)
                {
                    if (_children[i].EvaluateCore(tagSet))
                    {
                        return true;
                    }
                }

                return false;

            case GameplayTagQueryKind.Not:
                return !_children[0].EvaluateCore(tagSet);

            default:
                throw new InvalidOperationException($"Unsupported GameplayTagQueryKind '{Kind}'.");
        }
    }

    private bool EvaluateCore(ReadOnlySpan<GameplayTag> tags)
    {
        switch (Kind)
        {
            case GameplayTagQueryKind.AllTags:
                return HasAll(tags, _tags, MatchMode == GameplayTagMatchMode.Exact);

            case GameplayTagQueryKind.AnyTags:
                return HasAny(tags, _tags, MatchMode == GameplayTagMatchMode.Exact);

            case GameplayTagQueryKind.NoTags:
                return !HasAny(tags, _tags, MatchMode == GameplayTagMatchMode.Exact);

            case GameplayTagQueryKind.And:
                for (var i = 0; i < _children.Length; i++)
                {
                    if (!_children[i].EvaluateCore(tags))
                    {
                        return false;
                    }
                }

                return true;

            case GameplayTagQueryKind.Or:
                for (var i = 0; i < _children.Length; i++)
                {
                    if (_children[i].EvaluateCore(tags))
                    {
                        return true;
                    }
                }

                return false;

            case GameplayTagQueryKind.Not:
                return !_children[0].EvaluateCore(tags);

            default:
                throw new InvalidOperationException($"Unsupported GameplayTagQueryKind '{Kind}'.");
        }
    }

    private bool EvaluateCore(IReadOnlyList<GameplayTag> tags)
    {
        switch (Kind)
        {
            case GameplayTagQueryKind.AllTags:
                return HasAll(tags, _tags, MatchMode == GameplayTagMatchMode.Exact);

            case GameplayTagQueryKind.AnyTags:
                return HasAny(tags, _tags, MatchMode == GameplayTagMatchMode.Exact);

            case GameplayTagQueryKind.NoTags:
                return !HasAny(tags, _tags, MatchMode == GameplayTagMatchMode.Exact);

            case GameplayTagQueryKind.And:
                for (var i = 0; i < _children.Length; i++)
                {
                    if (!_children[i].EvaluateCore(tags))
                    {
                        return false;
                    }
                }

                return true;

            case GameplayTagQueryKind.Or:
                for (var i = 0; i < _children.Length; i++)
                {
                    if (_children[i].EvaluateCore(tags))
                    {
                        return true;
                    }
                }

                return false;

            case GameplayTagQueryKind.Not:
                return !_children[0].EvaluateCore(tags);

            default:
                throw new InvalidOperationException($"Unsupported GameplayTagQueryKind '{Kind}'.");
        }
    }

    private static bool ContainsMatch(ReadOnlySpan<GameplayTag> candidates, GameplayTag required, bool exact)
    {
        if (!required.IsValid)
        {
            return false;
        }

        for (var i = 0; i < candidates.Length; i++)
        {
            var candidate = candidates[i];
            if (exact ? candidate.MatchesExact(required) : candidate.Matches(required))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsMatch(IReadOnlyList<GameplayTag> candidates, GameplayTag required, bool exact)
    {
        if (!required.IsValid)
        {
            return false;
        }

        var count = candidates.Count;
        for (var i = 0; i < count; i++)
        {
            var candidate = candidates[i];
            if (exact ? candidate.MatchesExact(required) : candidate.Matches(required))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasAll(ReadOnlySpan<GameplayTag> candidates, GameplayTag[] required, bool exact)
    {
        for (var i = 0; i < required.Length; i++)
        {
            if (!ContainsMatch(candidates, required[i], exact))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasAll(IReadOnlyList<GameplayTag> candidates, GameplayTag[] required, bool exact)
    {
        for (var i = 0; i < required.Length; i++)
        {
            if (!ContainsMatch(candidates, required[i], exact))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasAny(ReadOnlySpan<GameplayTag> candidates, GameplayTag[] required, bool exact)
    {
        for (var i = 0; i < required.Length; i++)
        {
            if (ContainsMatch(candidates, required[i], exact))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasAny(IReadOnlyList<GameplayTag> candidates, GameplayTag[] required, bool exact)
    {
        for (var i = 0; i < required.Length; i++)
        {
            if (ContainsMatch(candidates, required[i], exact))
            {
                return true;
            }
        }

        return false;
    }

    private void AppendExpression(StringBuilder sb)
    {
        sb.Append(Kind);
        if (Kind is GameplayTagQueryKind.AllTags or GameplayTagQueryKind.AnyTags or GameplayTagQueryKind.NoTags)
        {
            if (MatchMode == GameplayTagMatchMode.Exact)
            {
                sb.Append("[Exact]");
            }

            sb.Append('(');
            for (var i = 0; i < _tags.Length; i++)
            {
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(_tags[i].ToString());
            }

            sb.Append(')');
            return;
        }

        sb.Append('(');
        for (var i = 0; i < _children.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            _children[i].AppendExpression(sb);
        }

        sb.Append(')');
    }

    private static GameplayTagQuery CreateLeaf(
        GameplayTagQueryKind kind,
        GameplayTagMatchMode matchMode,
        GameplayTag[] tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        ValidateMatchMode(matchMode);

        var copy = tags.Length == 0 ? [] : (GameplayTag[])tags.Clone();
        return new GameplayTagQuery(kind, matchMode, copy, []);
    }

    private static GameplayTagQuery CreateLeaf(
        GameplayTagQueryKind kind,
        GameplayTagMatchMode matchMode,
        IEnumerable<GameplayTag> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        ValidateMatchMode(matchMode);

        var copy = CopyTags(tags);
        return new GameplayTagQuery(kind, matchMode, copy, []);
    }

    private static GameplayTagQuery CreateComposite(
        GameplayTagQueryKind kind,
        IEnumerable<GameplayTagQuery> children)
    {
        ArgumentNullException.ThrowIfNull(children);

        var list = children is ICollection<GameplayTagQuery> collection
            ? new List<GameplayTagQuery>(collection.Count)
            : new List<GameplayTagQuery>();
        var index = 0;
        foreach (var child in children)
        {
            if (child is null)
            {
                throw new ArgumentException($"Child query at index {index} cannot be null.", nameof(children));
            }

            list.Add(child);
            index++;
        }

        return new GameplayTagQuery(
            kind,
            GameplayTagMatchMode.Hierarchical,
            [],
            list.Count == 0 ? [] : list.ToArray());
    }

    private static GameplayTag[] CopyTags(IEnumerable<GameplayTag> tags)
    {
        if (tags is GameplayTag[] array)
        {
            return array.Length == 0 ? [] : (GameplayTag[])array.Clone();
        }

        var list = new List<GameplayTag>();
        foreach (var tag in tags)
        {
            list.Add(tag);
        }

        return list.Count == 0 ? [] : list.ToArray();
    }

    private static void ValidateMatchMode(GameplayTagMatchMode matchMode)
    {
        if (!Enum.IsDefined(matchMode))
        {
            throw new ArgumentException(
                "MatchMode must be a defined GameplayTagMatchMode.",
                nameof(matchMode));
        }
    }

    private static int ComputeHashCode(
        GameplayTagQueryKind kind,
        GameplayTagMatchMode matchMode,
        GameplayTag[] tags,
        GameplayTagQuery[] children)
    {
        var hash = new HashCode();
        hash.Add(kind);
        hash.Add(matchMode);
        for (var i = 0; i < tags.Length; i++)
        {
            hash.Add(tags[i]);
        }

        for (var i = 0; i < children.Length; i++)
        {
            hash.Add(children[i]);
        }

        return hash.ToHashCode();
    }
}