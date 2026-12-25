using System.Collections.ObjectModel;

namespace Pal.Gameplay.GAS;

/// <summary>
/// Immutable dot-separated hierarchical gameplay tag value type (for example,
/// <c>Status.Debuff.Poison</c> or <c>Input.Block.Exploration</c>).
/// Equality and ordering use culture-independent <see cref="StringComparer.OrdinalIgnoreCase"/>
/// while preserving the original canonical spelling for display and diagnostics.
/// </summary>
public readonly struct GameplayTag : IEquatable<GameplayTag>, IComparable<GameplayTag>
{
    private readonly TagData? _data;

    public GameplayTag(string value)
    {
        if (!TryBuildData(value, out var data, out var error))
        {
            throw new ArgumentException(error, nameof(value));
        }

        _data = data;
    }

    private GameplayTag(TagData data)
    {
        _data = data;
    }

    public static GameplayTag Invalid => default;

    public bool IsValid => _data is not null;

    public string Value => _data?.Value ?? string.Empty;

    public int Depth => _data?.HierarchyArray.Length ?? 0;

    public GameplayTag? Parent => _data?.Parent;

    public IReadOnlyList<string> Segments => _data?.Segments ?? ReadOnlyCollection<string>.Empty;

    /// <summary>
    /// Ancestor tags ordered from root to immediate parent (empty for depth-1 or invalid tags).
    /// </summary>
    public IReadOnlyList<GameplayTag> Ancestors => _data?.Ancestors ?? ReadOnlyCollection<GameplayTag>.Empty;

    /// <summary>
    /// Full hierarchy chain ordered from root to this tag inclusive (empty for invalid tags).
    /// </summary>
    public IReadOnlyList<GameplayTag> Hierarchy => _data?.Hierarchy ?? ReadOnlyCollection<GameplayTag>.Empty;

    internal ReadOnlySpan<GameplayTag> HierarchySpan => _data is null ? default : _data.HierarchyArray;

    public static GameplayTag Parse(string value) => new(value);

    public static bool TryParse(string? value, out GameplayTag tag)
    {
        if (TryBuildData(value, out var data, out _))
        {
            tag = new GameplayTag(data!);
            return true;
        }

        tag = default;
        return false;
    }

    public static bool IsValidTagString(string? value)
        => TryValidateSegments(value, out _, out _);

    /// <summary>
    /// Returns <see langword="true"/> when this tag equals <paramref name="parent"/> or is a descendant of it.
    /// Returns <see langword="false"/> if either tag is invalid.
    /// </summary>
    public bool Matches(GameplayTag parent)
    {
        if (_data is null || parent._data is null)
        {
            return false;
        }

        var parentDepth = parent._data.HierarchyArray.Length;
        if (_data.HierarchyArray.Length < parentDepth)
        {
            return false;
        }

        return _data.HierarchyArray[parentDepth - 1].Equals(parent);
    }

    /// <summary>
    /// Returns <see langword="true"/> when both tags are valid and match identically (case-insensitively).
    /// </summary>
    public bool MatchesExact(GameplayTag other)
        => _data is not null && other._data is not null && Equals(other);

    public bool Equals(GameplayTag other)
    {
        if (_data is null)
        {
            return other._data is null;
        }

        if (other._data is null)
        {
            return false;
        }

        if (ReferenceEquals(_data, other._data))
        {
            return true;
        }

        return _data.HashCode == other._data.HashCode
            && StringComparer.OrdinalIgnoreCase.Equals(_data.Value, other._data.Value);
    }

    public override bool Equals(object? obj) => obj is GameplayTag other && Equals(other);

    public override int GetHashCode() => _data?.HashCode ?? 0;

    public int CompareTo(GameplayTag other)
    {
        if (_data is null)
        {
            return other._data is null ? 0 : -1;
        }

        if (other._data is null)
        {
            return 1;
        }

        return StringComparer.OrdinalIgnoreCase.Compare(_data.Value, other._data.Value);
    }

    public static bool operator ==(GameplayTag left, GameplayTag right) => left.Equals(right);

    public static bool operator !=(GameplayTag left, GameplayTag right) => !left.Equals(right);

    public static bool operator <(GameplayTag left, GameplayTag right) => left.CompareTo(right) < 0;

    public static bool operator <=(GameplayTag left, GameplayTag right) => left.CompareTo(right) <= 0;

    public static bool operator >(GameplayTag left, GameplayTag right) => left.CompareTo(right) > 0;

    public static bool operator >=(GameplayTag left, GameplayTag right) => left.CompareTo(right) >= 0;

    public override string ToString() => _data?.Value ?? "<invalid>";

    private static bool TryBuildData(string? value, out TagData? data, out string? error)
    {
        if (!TryValidateSegments(value, out var segmentCount, out error))
        {
            data = null;
            return false;
        }

        var text = value!;
        var allSegments = new string[segmentCount];
        var segmentEndIndices = new int[segmentCount];

        var segIndex = 0;
        var segStart = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '.')
            {
                allSegments[segIndex] = text.Substring(segStart, i - segStart);
                segmentEndIndices[segIndex] = i;
                segIndex++;
                segStart = i + 1;
            }
        }

        allSegments[segIndex] = text.Substring(segStart, text.Length - segStart);
        segmentEndIndices[segIndex] = text.Length;

        var fullHierarchy = new GameplayTag[segmentCount];
        TagData? currentData = null;

        for (var depthIndex = 0; depthIndex < segmentCount; depthIndex++)
        {
            var depth = depthIndex + 1;
            var tagText = depthIndex == segmentCount - 1
                ? text
                : text.Substring(0, segmentEndIndices[depthIndex]);

            var nodeSegments = depthIndex == segmentCount - 1
                ? allSegments
                : allSegments[..depth];

            var nodeAncestors = depthIndex == 0
                ? []
                : fullHierarchy[..depthIndex];

            var nodeHierarchy = new GameplayTag[depth];
            for (var j = 0; j < depthIndex; j++)
            {
                nodeHierarchy[j] = fullHierarchy[j];
            }

            var parent = depthIndex == 0 ? (GameplayTag?)null : fullHierarchy[depthIndex - 1];
            currentData = new TagData(tagText, parent, nodeSegments, nodeAncestors, nodeHierarchy);
            var tag = new GameplayTag(currentData);
            nodeHierarchy[depthIndex] = tag;
            fullHierarchy[depthIndex] = tag;
        }

        data = currentData;
        return true;
    }

    private static bool TryValidateSegments(string? value, out int segmentCount, out string? error)
    {
        segmentCount = 0;

        if (string.IsNullOrEmpty(value))
        {
            error = "GameplayTag cannot be null or empty.";
            return false;
        }

        if (value[0] == '.' || value[^1] == '.')
        {
            error = $"GameplayTag '{value}' cannot start or end with a dot.";
            return false;
        }

        var currentSegmentLength = 0;
        var count = 1;

        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (ch == '.')
            {
                if (currentSegmentLength == 0)
                {
                    error = $"GameplayTag '{value}' cannot contain consecutive dots or empty segments.";
                    return false;
                }

                currentSegmentLength = 0;
                count++;
                continue;
            }

            if (!IsAllowedSegmentChar(ch))
            {
                error = $"GameplayTag '{value}' contains invalid character '{ch}'. Only ASCII letters, digits, '_', '-', and '.' separators are allowed.";
                return false;
            }

            currentSegmentLength++;
        }

        if (currentSegmentLength == 0)
        {
            error = $"GameplayTag '{value}' cannot end with an empty segment.";
            return false;
        }

        segmentCount = count;
        error = null;
        return true;
    }

    private static bool IsAllowedSegmentChar(char ch)
        => char.IsAsciiLetterOrDigit(ch) || ch == '_' || ch == '-';

    private sealed class TagData
    {
        public TagData(
            string value,
            GameplayTag? parent,
            string[] segments,
            GameplayTag[] ancestors,
            GameplayTag[] hierarchy)
        {
            Value = value;
            HashCode = StringComparer.OrdinalIgnoreCase.GetHashCode(value);
            Parent = parent;
            Segments = Array.AsReadOnly(segments);
            Ancestors = ancestors.Length == 0 ? ReadOnlyCollection<GameplayTag>.Empty : Array.AsReadOnly(ancestors);
            HierarchyArray = hierarchy;
            Hierarchy = Array.AsReadOnly(hierarchy);
        }

        public string Value { get; }

        public int HashCode { get; }

        public GameplayTag? Parent { get; }

        public IReadOnlyList<string> Segments { get; }

        public IReadOnlyList<GameplayTag> Ancestors { get; }

        public GameplayTag[] HierarchyArray { get; }

        public IReadOnlyList<GameplayTag> Hierarchy { get; }
    }
}