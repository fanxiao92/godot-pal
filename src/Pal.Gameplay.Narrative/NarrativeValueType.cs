namespace Pal.Gameplay.Narrative;

/// <summary>
/// Strongly typed parameter or dynamic-binding type: either a <see cref="NarrativeScalarType"/>
/// or a specific host-declared <see cref="NarrativeReferenceDomainId"/>.
/// </summary>
public readonly struct NarrativeValueType : IEquatable<NarrativeValueType>
{
    private readonly byte _kind;
    private readonly NarrativeScalarType _scalarType;
    private readonly NarrativeReferenceDomainId _referenceDomain;

    private const byte KindInvalid = 0;
    private const byte KindScalar = 1;
    private const byte KindReference = 2;

    private NarrativeValueType(NarrativeScalarType scalarType)
    {
        if (!Enum.IsDefined(scalarType))
        {
            throw new ArgumentException("Scalar type must be a defined NarrativeScalarType.", nameof(scalarType));
        }

        _kind = KindScalar;
        _scalarType = scalarType;
        _referenceDomain = default;
    }

    private NarrativeValueType(NarrativeReferenceDomainId referenceDomain)
    {
        if (!referenceDomain.IsValid)
        {
            throw new ArgumentException("Reference domain id must be valid.", nameof(referenceDomain));
        }

        _kind = KindReference;
        _scalarType = default;
        _referenceDomain = referenceDomain;
    }

    public static NarrativeValueType Invalid => default;

    public static NarrativeValueType Bool => new(NarrativeScalarType.Bool);

    public static NarrativeValueType Int => new(NarrativeScalarType.Int);

    public static NarrativeValueType Float => new(NarrativeScalarType.Float);

    public static NarrativeValueType String => new(NarrativeScalarType.String);

    public static NarrativeValueType FromScalar(NarrativeScalarType scalarType) => new(scalarType);

    public static NarrativeValueType Reference(NarrativeReferenceDomainId domainId) => new(domainId);

    public bool IsValid => _kind is KindScalar or KindReference;

    public bool IsScalar => _kind == KindScalar;

    public bool IsReferenceDomain => _kind == KindReference;

    public NarrativeScalarType? ScalarType => _kind == KindScalar ? _scalarType : null;

    public NarrativeReferenceDomainId ReferenceDomain => _kind == KindReference ? _referenceDomain : NarrativeReferenceDomainId.Invalid;

    /// <summary>
    /// Returns <see langword="true"/> when a value of this type can satisfy a parameter expecting <paramref name="targetType"/>.
    /// Exact type equality is required, plus lossless numeric widening from <see cref="Int"/> to <see cref="Float"/>.
    /// </summary>
    public bool IsAssignableTo(NarrativeValueType targetType)
    {
        if (!IsValid || !targetType.IsValid)
        {
            return false;
        }

        if (Equals(targetType))
        {
            return true;
        }

        return _kind == KindScalar
            && targetType._kind == KindScalar
            && _scalarType == NarrativeScalarType.Int
            && targetType._scalarType == NarrativeScalarType.Float;
    }

    public bool Equals(NarrativeValueType other) =>
        _kind == other._kind
        && _scalarType == other._scalarType
        && _referenceDomain == other._referenceDomain;

    public override bool Equals(object? obj) => obj is NarrativeValueType other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(_kind, _scalarType, _referenceDomain);

    public static bool operator ==(NarrativeValueType left, NarrativeValueType right) => left.Equals(right);

    public static bool operator !=(NarrativeValueType left, NarrativeValueType right) => !left.Equals(right);

    public override string ToString() => _kind switch
    {
        KindScalar => _scalarType.ToString(),
        KindReference => $"Ref<{_referenceDomain.Value}>",
        _ => "<invalid>",
    };
}
